// Copyright (C) 2015-2026 The Neo Project.
//
// IrSlotAllocator.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.IR;

/// <summary>
/// Interference-graph local-slot allocator with Chaitin-Briggs move coalescing and loop-depth-weighted
/// greedy graph coloring. Safely merges non-overlapping local live ranges into shared physical NeoVM
/// local slots, eliminates coalesced self-copies (<c>LDLOC a; STLOC b</c>), packs the hottest slots
/// into 1-byte <c>LDLOC0..6</c>/<c>STLOC0..6</c> encodings, and removes unused <c>INITSLOT 0, 0</c>.
/// </summary>
internal static class IrSlotAllocator
{
    public static (IrFunction Function, IrOptimizationReport Report) Allocate(
        IrFunction function,
        IrFunctionDataFlow flow,
        IrLoopInfo loopInfo)
    {
        if (!function.HasInitSlot)
            return (function, default);

        if (function.LocalSlotCount == 0 && function.ParameterSlotCount == 0)
        {
            List<IrOptimizer.MutableBlock> stripBlocks = IrOptimizer.ToMutableBlocks(function);
            int removed = 0;
            foreach (IrOptimizer.MutableBlock b in stripBlocks)
            {
                LocationInformation? anchorLoc = b.Instructions.FirstOrDefault()?.SourceLocation;
                int prevCount = b.Instructions.Count;
                b.Instructions.RemoveAll(static ins => ins.OpCode == OpCode.INITSLOT);
                removed += prevCount - b.Instructions.Count;
                if (b.Instructions.Count == 0)
                    b.Instructions.Add(new IrInstruction(0, function.EntryOffset, OpCode.NOP) { SourceLocation = anchorLoc });
            }
            if (removed == 0)
                return (function, default);
            IrOptimizationReport stripReport = new(0, 0, 0, 0, removed, 0, 0, 0, removed);
            return (IrOptimizer.RebuildFunction(function, stripBlocks, hasInitSlot: false, localSlotCount: 0, locals: []), stripReport);
        }

        if (function.LocalSlotCount <= 0)
            return (function, default);

        int slotCount = function.LocalSlotCount;

        // Collect read/write counts and loop-depth-weighted access frequencies.
        int[] readCounts = new int[slotCount];
        int[] writeCounts = new int[slotCount];
        long[] weightedAccesses = new long[slotCount];

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            int depth = Math.Min(loopInfo.GetLoopDepth(block.Id), 3);
            long weight = depth switch
            {
                0 => 1,
                1 => 10,
                2 => 100,
                _ => 1000,
            };

            foreach (IrInstruction ins in block.Instructions)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && slot >= 0 && slot < slotCount)
                {
                    if (isStore)
                        writeCounts[slot]++;
                    else
                        readCounts[slot]++;
                    weightedAccesses[slot] += weight;
                }
            }
        }

        int deadStores = 0;
        List<int> liveSlots = [];
        for (int s = 0; s < slotCount; s++)
        {
            if (readCounts[s] > 0)
                liveSlots.Add(s);
            else if (writeCounts[s] > 0)
                deadStores += writeCounts[s];
        }

        Dictionary<int, byte> slotRemap;
        int coalescedMoves = 0;

        // Interference graph coloring works over up to 64 local slots using fast ulong liveness bitmasks.
        if (slotCount <= 64 && liveSlots.Count > 1 &&
            TryComputeInterferenceGraph(function, flow, slotCount, out ulong[] interference, out List<(int Src, int Dst, long Weight)> movePairs, loopInfo))
        {
            slotRemap = ColorAndCoalesce(slotCount, liveSlots, weightedAccesses, interference, movePairs);
        }
        else
        {
            slotRemap = CompactByWeight(slotCount, liveSlots, readCounts, writeCounts, weightedAccesses);
        }

        int newLocalCount = slotRemap.Count == 0 ? 0 : slotRemap.Values.Max() + 1;
        bool eliminateInitSlot = newLocalCount == 0 && function.ParameterSlotCount == 0;
        int slotsCompacted = slotCount - newLocalCount;
        bool mappingChanged = slotRemap.Any(static kv => kv.Key != kv.Value);

        // Check whether any LDLOC src; STLOC dst pair becomes a redundant self-copy under slotRemap.
        bool hasSelfCopy = false;
        if (slotRemap.Count > 0)
        {
            foreach (IrBasicBlock block in function.BasicBlocks)
            {
                for (int i = 0; i + 1 < block.Instructions.Count; i++)
                {
                    if (IsLocalToLocalMove(block.Instructions[i], block.Instructions[i + 1], slotCount, out int srcSlot, out int dstSlot) &&
                        slotRemap.TryGetValue(srcSlot, out byte sc) &&
                        slotRemap.TryGetValue(dstSlot, out byte dc) &&
                        sc == dc)
                    {
                        hasSelfCopy = true;
                        break;
                    }
                }
                if (hasSelfCopy)
                    break;
            }
        }

        if (deadStores == 0 && slotsCompacted == 0 && !mappingChanged && !eliminateInitSlot && !hasSelfCopy)
            return (function, default);

        List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(function);
        int initSlotsEliminated = 0;
        int instructionsEliminated = 0;

        foreach (IrOptimizer.MutableBlock block in blocks)
        {
            List<IrInstruction> src = block.Instructions;
            List<IrInstruction> updated = new(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                IrInstruction ins = src[i];
                if (ins.OpCode == OpCode.INITSLOT)
                {
                    if (eliminateInitSlot)
                    {
                        initSlotsEliminated++;
                        instructionsEliminated++;
                        continue;
                    }
                    updated.Add(ins.CloneWith(operand: new byte[] { (byte)newLocalCount, (byte)function.ParameterSlotCount }));
                    continue;
                }

                // Coalesced self-copy: LDLOC a; STLOC b where color(a) == color(b) -> delete both!
                if (i + 1 < src.Count &&
                    IsLocalToLocalMove(ins, src[i + 1], slotCount, out int mvSrc, out int mvDst) &&
                    slotRemap.TryGetValue(mvSrc, out byte srcColor) &&
                    slotRemap.TryGetValue(mvDst, out byte dstColor) &&
                    srcColor == dstColor)
                {
                    coalescedMoves++;
                    instructionsEliminated += 2;
                    i++;
                    continue;
                }

                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && slot >= 0 && slot < slotCount)
                {
                    if (!slotRemap.TryGetValue(slot, out byte mappedSlot))
                    {
                        updated.Add(new IrInstruction(0, ins.Offset, OpCode.DROP) { SourceLocation = ins.SourceLocation });
                        continue;
                    }

                    (OpCode encodedOp, ReadOnlyMemory<byte> encodedOperand) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore, mappedSlot);
                    updated.Add(ins.CloneWith(opCode: encodedOp, operand: encodedOperand));
                    continue;
                }

                updated.Add(ins);
            }

            if (updated.Count == 0)
                updated.Add(new IrInstruction(0, src[0].Offset, OpCode.NOP) { SourceLocation = src[0].SourceLocation });

            block.Instructions = updated;
        }

        Dictionary<byte, byte> composedLocalRemap = [];
        if (function.LocalSlotRemap is { } previousRemap)
        {
            foreach (var (origSlot, prevSlot) in previousRemap)
            {
                if (slotRemap.TryGetValue(prevSlot, out byte newSlot))
                    composedLocalRemap[origSlot] = newSlot;
            }
        }
        else
        {
            foreach (var (oldSlot, newSlot) in slotRemap)
                composedLocalRemap[(byte)oldSlot] = newSlot;
        }

        List<IrSlotDescriptor> remappedLocals = [];
        foreach (IrSlotDescriptor desc in function.Locals)
        {
            if (slotRemap.TryGetValue(desc.Index, out byte mapped))
                remappedLocals.Add(new IrSlotDescriptor(desc.Name, mapped, desc.ParameterType));
        }

        IrFunction rebuilt = IrOptimizer.RebuildFunction(
            function,
            blocks,
            hasInitSlot: !eliminateInitSlot,
            localSlotCount: newLocalCount,
            locals: remappedLocals,
            localSlotRemap: composedLocalRemap);

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: deadStores,
            LocalSlotsCompacted: slotsCompacted,
            InitSlotsEliminated: initSlotsEliminated,
            InstructionsRewritten: mappingChanged && deadStores == 0 && slotsCompacted == 0 && instructionsEliminated == 0 && initSlotsEliminated == 0 ? 1 : 0);

        return (rebuilt, report);
    }

    private static bool TryComputeInterferenceGraph(
        IrFunction function,
        IrFunctionDataFlow flow,
        int slotCount,
        out ulong[] interference,
        out List<(int Src, int Dst, long Weight)> movePairs,
        IrLoopInfo loopInfo)
    {
        interference = new ulong[slotCount];
        movePairs = [];

        ulong allLocalsMask = slotCount == 64 ? ulong.MaxValue : ((1UL << slotCount) - 1UL);
        bool hasExceptionHandling = IrDeadStoreEliminator.HasExceptionHandling(function);
        Dictionary<int, ulong> liveIn = function.BasicBlocks.ToDictionary(static b => b.Id, static _ => 0UL);
        Queue<int> worklist = new();
        HashSet<int> queued = [];

        foreach (IrBasicBlock b in function.BasicBlocks)
        {
            if (queued.Add(b.Id))
                worklist.Enqueue(b.Id);
        }

        int budget = Math.Max(128, function.BasicBlocks.Count * 32);
        while (budget > 0 && worklist.TryDequeue(out int blockId))
        {
            budget--;
            queued.Remove(blockId);
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            ulong live = IrDeadStoreEliminator.ComputeBlockLiveOut(block, liveIn, allLocalsMask, hasExceptionHandling);
            for (int i = block.Instructions.Count - 1; i >= 0; i--)
            {
                live = IrDeadStoreEliminator.TransferLivenessBackward(block.Instructions[i], live, slotCount, allLocalsMask, flow, hasExceptionHandling);
            }

            if (live != liveIn[blockId])
            {
                liveIn[blockId] = live;
                foreach (int predId in block.PredecessorBlockIds)
                {
                    if (queued.Add(predId))
                        worklist.Enqueue(predId);
                }
            }
        }

        if (worklist.Count > 0)
            return false;

        // Every local live at function entry (relying on INITSLOT Null default) is simultaneously live at entry,
        // so all entry-live locals mutually interfere.
        AddCliqueInterference(interference, liveIn[function.EntryBlock.Id], slotCount);

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            int depth = Math.Min(loopInfo.GetLoopDepth(block.Id), 3);
            long weight = depth switch { 0 => 1, 1 => 10, 2 => 100, _ => 1000 };

            ulong live = IrDeadStoreEliminator.ComputeBlockLiveOut(block, liveIn, allLocalsMask, hasExceptionHandling);
            for (int i = block.Instructions.Count - 1; i >= 0; i--)
            {
                IrInstruction ins = block.Instructions[i];
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && isStore && slot >= 0 && slot < slotCount)
                {
                    int moveSrc = -1;
                    if (i > 0 && IsLocalToLocalMove(block.Instructions[i - 1], ins, slotCount, out int candidateSrc, out _))
                    {
                        moveSrc = candidateSrc;
                        if (moveSrc != slot)
                            movePairs.Add((moveSrc, slot, weight));
                    }

                    // A definition of `slot` interferes with every other local live immediately after the store,
                    // except `moveSrc` when this store is a direct copy `slot = moveSrc` (Appel & George rule).
                    ulong interfering = live & ~(1UL << slot);
                    if (moveSrc >= 0)
                        interfering &= ~(1UL << moveSrc);

                    AddStarInterference(interference, slot, interfering, slotCount);
                    live &= ~(1UL << slot);
                    continue;
                }

                // Exception-boundary / non-local-preserving instructions conservatively observe live locals;
                // transfer backward liveness identically to DSE.
                live = IrDeadStoreEliminator.TransferLivenessBackward(ins, live, slotCount, allLocalsMask, flow, hasExceptionHandling);
            }
        }

        return true;
    }

    private static Dictionary<int, byte> ColorAndCoalesce(
        int slotCount,
        List<int> liveSlots,
        long[] weightedAccesses,
        ulong[] interference,
        List<(int Src, int Dst, long Weight)> movePairs)
    {
        bool[] isLive = new bool[slotCount];
        foreach (int s in liveSlots)
            isLive[s] = true;

        // Union-find for non-interfering move coalescing.
        int[] parent = new int[slotCount];
        ulong[] classMembers = new ulong[slotCount];
        ulong[] classInterference = new ulong[slotCount];
        long[] classWeight = new long[slotCount];

        for (int s = 0; s < slotCount; s++)
        {
            parent[s] = s;
            classMembers[s] = 1UL << s;
            classInterference[s] = interference[s];
            classWeight[s] = weightedAccesses[s];
        }

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        // Coalesce highest-weight non-interfering move pairs first.
        foreach (var (src, dst, _) in movePairs.OrderByDescending(static m => m.Weight))
        {
            if (!isLive[src] || !isLive[dst])
                continue;
            int rSrc = Find(src);
            int rDst = Find(dst);
            if (rSrc == rDst)
                continue;

            if ((classInterference[rSrc] & classMembers[rDst]) != 0 ||
                (classInterference[rDst] & classMembers[rSrc]) != 0)
            {
                continue;
            }

            parent[rDst] = rSrc;
            classMembers[rSrc] |= classMembers[rDst];
            classInterference[rSrc] |= classInterference[rDst];
            classWeight[rSrc] += classWeight[rDst];
        }

        // Collect distinct color classes ordered by descending loop-weighted access frequency so
        // the hottest local classes receive 1-byte LDLOC0..6 / STLOC0..6 indices.
        List<int> classes = liveSlots.Select(Find).Distinct()
            .OrderByDescending(c => classWeight[c])
            .ThenBy(static c => c)
            .ToList();

        Dictionary<int, byte> colorOfClass = new(classes.Count);
        foreach (int cls in classes)
        {
            ulong usedColors = 0UL;
            ulong neighbors = classInterference[cls];
            for (int n = 0; n < slotCount; n++)
            {
                if ((neighbors & (1UL << n)) == 0 || !isLive[n])
                    continue;
                int neighborCls = Find(n);
                if (colorOfClass.TryGetValue(neighborCls, out byte nc) && nc < 64)
                    usedColors |= 1UL << nc;
            }

            byte chosen = 0;
            while (chosen < 64 && (usedColors & (1UL << chosen)) != 0)
                chosen++;
            colorOfClass[cls] = chosen;
        }

        Dictionary<int, byte> result = new(liveSlots.Count);
        foreach (int s in liveSlots)
            result[s] = colorOfClass[Find(s)];

        // Only keep renumbering when it actually compacts slots, coalesces a move, or improves
        // wide (>= 7) vs compact (0..6) encoding weight.
        int newSlotCount = result.Count == 0 ? 0 : result.Values.Max() + 1;
        bool reducedSlots = newSlotCount < slotCount;
        bool coalescedAny = classes.Count < liveSlots.Count;
        bool improvedHotEncoding = false;
        if (!reducedSlots && !coalescedAny)
        {
            long oldWideWeight = 0;
            long newWideWeight = 0;
            foreach (int s in liveSlots)
            {
                if (s >= 7) oldWideWeight += weightedAccesses[s];
                if (result[s] >= 7) newWideWeight += weightedAccesses[s];
            }
            improvedHotEncoding = newWideWeight < oldWideWeight;
        }

        if (!reducedSlots && !coalescedAny && !improvedHotEncoding)
        {
            result.Clear();
            foreach (int s in liveSlots)
                result[s] = (byte)s;
        }

        return result;
    }

    private static Dictionary<int, byte> CompactByWeight(
        int slotCount,
        List<int> liveSlots,
        int[] readCounts,
        int[] writeCounts,
        long[] weightedAccesses)
    {
        bool canImproveHotEncoding = liveSlots.Count < slotCount ||
            liveSlots.Any(s => s >= 7 && liveSlots.Any(low => low < 7 && weightedAccesses[s] > weightedAccesses[low]));

        Dictionary<int, byte> remap = new(liveSlots.Count);
        if (canImproveHotEncoding)
        {
            int[] ordered = liveSlots
                .OrderByDescending(s => weightedAccesses[s])
                .ThenByDescending(s => readCounts[s] + writeCounts[s])
                .ThenBy(static s => s)
                .ToArray();
            for (int newIdx = 0; newIdx < ordered.Length; newIdx++)
                remap[ordered[newIdx]] = (byte)newIdx;
        }
        else
        {
            foreach (int s in liveSlots)
                remap[s] = (byte)s;
        }
        return remap;
    }

    private static bool IsLocalToLocalMove(IrInstruction loadIns, IrInstruction storeIns, int slotCount, out int srcSlot, out int dstSlot)
    {
        srcSlot = -1;
        dstSlot = -1;
        if (IrOpStackEffect.TryDecodeSlotAccess(loadIns.OpCode, loadIns.Operand.Span, out var srcKind, out bool srcIsStore, out int s) &&
            srcKind == IrSlotKind.Local && !srcIsStore && s >= 0 && s < slotCount &&
            IrOpStackEffect.TryDecodeSlotAccess(storeIns.OpCode, storeIns.Operand.Span, out var dstKind, out bool dstIsStore, out int d) &&
            dstKind == IrSlotKind.Local && dstIsStore && d >= 0 && d < slotCount)
        {
            srcSlot = s;
            dstSlot = d;
            return true;
        }
        return false;
    }

    private static void AddStarInterference(ulong[] interference, int node, ulong mask, int slotCount)
    {
        if (mask == 0UL)
            return;
        interference[node] |= mask;
        ulong bit = 1UL << node;
        for (int other = 0; other < slotCount; other++)
        {
            if ((mask & (1UL << other)) != 0)
                interference[other] |= bit;
        }
    }

    private static void AddCliqueInterference(ulong[] interference, ulong mask, int slotCount)
    {
        if (mask == 0UL)
            return;
        for (int i = 0; i < slotCount; i++)
        {
            ulong bit = 1UL << i;
            if ((mask & bit) != 0)
                interference[i] |= mask & ~bit;
        }
    }
}
