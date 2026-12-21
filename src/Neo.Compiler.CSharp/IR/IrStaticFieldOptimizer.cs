// Copyright (C) 2015-2026 The Neo Project.
//
// IrStaticFieldOptimizer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Read-only static-field constant propagation, hot-frequency static-slot reordering
/// into 1-byte <c>LDSFLD0..6</c>/<c>STSFLD0..6</c>, and empty <c>_initialize</c> elimination.
/// </summary>
internal static class IrStaticFieldOptimizer
{
    public static (IrModule Module, IrOptimizationReport Report) PropagateReadOnlyFields(IrModule module)
    {
        IrFunction? initFn = null;
        foreach (IrFunction fn in module.Functions)
        {
            if (fn.Kind == IrFunctionKind.StaticInitializer)
            {
                if (initFn is not null)
                    return (module, default);
                initFn = fn;
            }
        }

        if (initFn is null || initFn.EntryBlock.PredecessorBlockIds.Count > 0)
            return (module, default);

        IrCallGraph callGraph = module.BuildCallGraph();
        if (callGraph.CallersOf(initFn).Count > 0 || callGraph.IsAddressTaken(initFn))
            return (module, default);

        IReadOnlyList<IrInstruction> initEntryIns = initFn.EntryBlock.Instructions;
        if (initEntryIns.Count < 2 || initEntryIns[0].OpCode != OpCode.INITSSLOT || initEntryIns[0].Operand.Length != 1)
            return (module, default);

        int totalStaticSlots = initEntryIns[0].Operand.Span[0];
        if (totalStaticSlots <= 0)
            return (module, default);

        // Ensure no other INITSSLOT exists in the module.
        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (ins.OpCode == OpCode.INITSSLOT && !ReferenceEquals(ins, initEntryIns[0]))
                        return (module, default);
                }
            }
        }

        int[] readsOutside = new int[totalStaticSlots];
        bool[] writtenOutside = new bool[totalStaticSlots];
        foreach (IrFunction fn in module.Functions)
        {
            if (ReferenceEquals(fn, initFn))
                continue;
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                        kind == IrSlotKind.Static && slot >= 0 && slot < totalStaticSlots)
                    {
                        if (isStore)
                            writtenOutside[slot] = true;
                        else
                            readsOutside[slot]++;
                    }
                }
            }
        }

        int[] readsInInit = new int[totalStaticSlots];
        int[] writesInInit = new int[totalStaticSlots];
        Dictionary<int, (int LiteralIndex, IrInstruction LiteralIns)> candidateInits = [];
        bool sawCallOrControlFlowBefore = false;

        foreach (IrBasicBlock initBlock in initFn.BasicBlocks)
        {
            bool isEntry = ReferenceEquals(initBlock, initFn.EntryBlock);
            var bIns = initBlock.Instructions;
            for (int i = isEntry ? 1 : 0; i < bIns.Count; i++)
            {
                IrInstruction ins = bIns[i];
                if (ins.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL ||
                    IrOpStackEffect.IsConditionalBranch(ins.OpCode) ||
                    IrOpStackEffect.IsUnconditionalBranch(ins.OpCode) ||
                    IrOpStackEffect.IsTry(ins.OpCode))
                {
                    if (isEntry)
                        sawCallOrControlFlowBefore = true;
                    continue;
                }

                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Static && slot >= 0 && slot < totalStaticSlots)
                {
                    if (isStore)
                    {
                        writesInInit[slot]++;
                        if (isEntry && !sawCallOrControlFlowBefore && i >= 2 && IrOpStackEffect.IsImmutableLiteralPush(bIns[i - 1].OpCode))
                        {
                            candidateInits[slot] = (i - 1, bIns[i - 1]);
                        }
                    }
                    else
                    {
                        readsInInit[slot]++;
                    }
                }
            }
        }

        Dictionary<int, IrInstruction> slotsToInline = [];
        HashSet<int> initEntryIndicesToRemove = [];

        foreach (var (slot, (litIdx, litIns)) in candidateInits)
        {
            if (writtenOutside[slot] || writesInInit[slot] != 1 || readsInInit[slot] != 0)
                continue;

            int reads = readsOutside[slot];
            int literalBytes = 1 + litIns.Operand.Length;
            int slotAccessBytes = slot <= 6 ? 1 : 2;
            if (reads == 0 || reads * literalBytes <= literalBytes + slotAccessBytes + reads * slotAccessBytes)
            {
                slotsToInline[slot] = litIns;
                initEntryIndicesToRemove.Add(litIdx);
                initEntryIndicesToRemove.Add(litIdx + 1);
            }
        }

        // Determine surviving static slots and access counts across the module to also reorder
        // the hottest static slots into 1-byte LDSFLD0..6 / STSFLD0..6 encodings.
        bool[] survivingSlotUsed = new bool[totalStaticSlots];
        int[] survivingAccessCounts = new int[totalStaticSlots];
        foreach (IrBasicBlock initBlock in initFn.BasicBlocks)
        {
            bool isEntry = ReferenceEquals(initBlock, initFn.EntryBlock);
            var bIns = initBlock.Instructions;
            for (int i = isEntry ? 1 : 0; i < bIns.Count; i++)
            {
                if (isEntry && initEntryIndicesToRemove.Contains(i))
                    continue;
                if (IrOpStackEffect.TryDecodeSlotAccess(bIns[i].OpCode, bIns[i].Operand.Span, out var kind, out _, out int slot) &&
                    kind == IrSlotKind.Static && slot >= 0 && slot < totalStaticSlots)
                {
                    survivingSlotUsed[slot] = true;
                    survivingAccessCounts[slot]++;
                }
            }
        }
        foreach (IrFunction fn in module.Functions)
        {
            if (ReferenceEquals(fn, initFn))
                continue;
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out _, out int slot) &&
                        kind == IrSlotKind.Static && slot >= 0 && slot < totalStaticSlots &&
                        !slotsToInline.ContainsKey(slot))
                    {
                        survivingSlotUsed[slot] = true;
                        survivingAccessCounts[slot]++;
                    }
                }
            }
        }

        List<int> survivingList = [];
        for (int s = 0; s < totalStaticSlots; s++)
        {
            if (survivingSlotUsed[s])
                survivingList.Add(s);
        }

        bool canImproveHotStaticEncoding = survivingList.Count < totalStaticSlots ||
            survivingList.Any(s => s >= 7 && survivingList.Any(low => low < 7 && survivingAccessCounts[s] > survivingAccessCounts[low]));

        if (slotsToInline.Count == 0 && !canImproveHotStaticEncoding)
            return (module, default);

        Dictionary<byte, byte> staticSlotRemap = [];
        int[] orderedSurviving = canImproveHotStaticEncoding
            ? survivingList.OrderByDescending(s => survivingAccessCounts[s]).ThenBy(static s => s).ToArray()
            : survivingList.ToArray();
        for (int newIdx = 0; newIdx < orderedSurviving.Length; newIdx++)
            staticSlotRemap[(byte)orderedSurviving[newIdx]] = (byte)newIdx;
        int newStaticSlotCount = orderedSurviving.Length;

        int instructionsEliminated = 0;
        int instructionsRewritten = 0;
        int functionsRemoved = 0;
        Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> updatedFunctions = new(module.Functions.Count);

        foreach (IrFunction fn in module.Functions)
        {
            if (ReferenceEquals(fn, initFn))
            {
                List<IrOptimizer.MutableBlock> initBlocks = IrOptimizer.ToMutableBlocks(initFn);
                for (int bIdx = 0; bIdx < initBlocks.Count; bIdx++)
                {
                    bool isEntry = bIdx == 0;
                    List<IrInstruction> oldIns = initBlocks[bIdx].Instructions;
                    List<IrInstruction> newBody = new(oldIns.Count);

                    if (isEntry)
                    {
                        if (newStaticSlotCount > 0)
                            newBody.Add(oldIns[0].CloneWith(operand: new byte[] { (byte)newStaticSlotCount }));
                        else
                            instructionsEliminated++;
                    }

                    for (int i = isEntry ? 1 : 0; i < oldIns.Count; i++)
                    {
                        if (isEntry && initEntryIndicesToRemove.Contains(i))
                        {
                            instructionsEliminated++;
                            continue;
                        }

                        IrInstruction cur = oldIns[i];
                        if (IrOpStackEffect.TryDecodeSlotAccess(cur.OpCode, cur.Operand.Span, out var kind, out bool isStore, out int slot) &&
                            kind == IrSlotKind.Static && staticSlotRemap.TryGetValue((byte)slot, out byte mapped))
                        {
                            (OpCode encOp, ReadOnlyMemory<byte> encOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Static, isStore, mapped);
                            if (mapped != slot)
                                instructionsRewritten++;
                            newBody.Add(cur.CloneWith(opCode: encOp, operand: encOpnd));
                        }
                        else
                        {
                            newBody.Add(cur);
                        }
                    }

                    if (newBody.Count == 0)
                        newBody.Add(new IrInstruction(0, oldIns[0].Offset, OpCode.NOP) { SourceLocation = oldIns[0].SourceLocation });

                    initBlocks[bIdx].Instructions = newBody;
                }

                if (newStaticSlotCount == 0 &&
                    initBlocks.Count == 1 &&
                    initBlocks[0].Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray() is [{ OpCode: OpCode.RET }])
                {
                    functionsRemoved++;
                    instructionsEliminated++;
                    continue;
                }

                IrFunction rebuiltInit = IrOptimizer.RebuildFunction(initFn, initBlocks, initFn.HasInitSlot, initFn.LocalSlotCount, initFn.Locals);
                updatedFunctions.Add(rebuiltInit);
                remap[initFn] = rebuiltInit;
                continue;
            }

            List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(fn);
            bool fnChanged = false;
            foreach (IrOptimizer.MutableBlock block in blocks)
            {
                for (int i = 0; i < block.Instructions.Count; i++)
                {
                    IrInstruction cur = block.Instructions[i];
                    if (!IrOpStackEffect.TryDecodeSlotAccess(cur.OpCode, cur.Operand.Span, out var kind, out bool isStore, out int slot) ||
                        kind != IrSlotKind.Static)
                    {
                        continue;
                    }

                    if (!isStore && slotsToInline.TryGetValue(slot, out IrInstruction? litIns))
                    {
                        block.Instructions[i] = litIns.CloneWith(offset: cur.Offset, sourceLocation: cur.SourceLocation, overrideSourceLocation: true);
                        instructionsRewritten++;
                        fnChanged = true;
                        continue;
                    }

                    if (staticSlotRemap.TryGetValue((byte)slot, out byte mapped) && mapped != slot)
                    {
                        (OpCode encOp, ReadOnlyMemory<byte> encOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Static, isStore, mapped);
                        block.Instructions[i] = cur.CloneWith(opCode: encOp, operand: encOpnd);
                        instructionsRewritten++;
                        fnChanged = true;
                    }
                }
            }

            if (fnChanged)
            {
                IrFunction rebuilt = IrOptimizer.RebuildFunction(fn, blocks, fn.HasInitSlot, fn.LocalSlotCount, fn.Locals);
                updatedFunctions.Add(rebuilt);
                remap[fn] = rebuilt;
            }
            else
            {
                IrFunction cloned = IrOptimizer.CloneFunction(fn);
                updatedFunctions.Add(cloned);
                remap[fn] = cloned;
            }
        }

        IrOptimizer.RemapTargetFunctions(updatedFunctions, remap);

        Dictionary<byte, byte> composedStaticRemap = [];
        if (module.StaticSlotRemap is { } prevStaticRemap)
        {
            foreach (var (origSlot, prevSlot) in prevStaticRemap)
            {
                if (staticSlotRemap.TryGetValue(prevSlot, out byte newSlot))
                    composedStaticRemap[origSlot] = newSlot;
            }
        }
        else
        {
            foreach (var (oldSlot, newSlot) in staticSlotRemap)
                composedStaticRemap[oldSlot] = newSlot;
        }

        List<IrSlotDescriptor> remappedFields = [];
        foreach (IrSlotDescriptor field in module.StaticFields)
        {
            if (staticSlotRemap.TryGetValue(field.Index, out byte mapped))
                remappedFields.Add(new IrSlotDescriptor(field.Name, mapped, field.ParameterType));
        }

        IrModule updatedModule = new(
            module.ContractName,
            newStaticSlotCount,
            updatedFunctions,
            remappedFields,
            module.MethodTokens)
        {
            StaticSlotRemap = composedStaticRemap,
        };

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: functionsRemoved,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0,
            InstructionsRewritten: instructionsRewritten > 0 || (slotsToInline.Count == 0 && canImproveHotStaticEncoding)
                ? Math.Max(instructionsRewritten, 1)
                : 0);

        return (updatedModule, report);
    }

    public static HashSet<int> CollectReadOnlyStaticSlots(IrModule module)
    {
        IrFunction? validInit = null;
        int initCount = 0;
        foreach (IrFunction fn in module.Functions)
        {
            if (fn.Kind == IrFunctionKind.StaticInitializer)
            {
                initCount++;
                validInit = fn;
            }
        }

        if (initCount == 1 && validInit is not null)
        {
            IrCallGraph cg = module.BuildCallGraph();
            if (cg.CallersOf(validInit).Count > 0 || cg.IsAddressTaken(validInit) || validInit.EntryBlock.PredecessorBlockIds.Count > 0)
                validInit = null;
        }
        else
        {
            validInit = null;
        }

        HashSet<int> writtenOutsideInit = [];
        HashSet<int> allSeen = [];
        foreach (IrFunction fn in module.Functions)
        {
            bool isInit = ReferenceEquals(fn, validInit);
            foreach (IrBasicBlock b in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in b.Instructions)
                {
                    if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                        kind == IrSlotKind.Static && slot >= 0)
                    {
                        allSeen.Add(slot);
                        if (!isInit && isStore)
                            writtenOutsideInit.Add(slot);
                    }
                }
            }
        }
        allSeen.ExceptWith(writtenOutsideInit);
        return allSeen;
    }

}
