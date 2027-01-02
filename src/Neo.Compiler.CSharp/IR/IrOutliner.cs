// Copyright (C) 2015-2027 The Neo Project.
//
// IrOutliner.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.ControlFlow;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Neo.Compiler.IR;

/// <summary>
/// LLVM <c>MachineOutliner</c>-inspired cold-path outlining pass over an <see cref="IrModule"/>.
/// Identifies repeated pure stack-only cold slow-path regions (such as signed/unsigned integer
/// overflow wraparound guards entered via <c>SIZE; PUSHk; JMPLE/JMPLT</c>), synthesizes a single
/// shared <c>INITSLOT</c>-free <see cref="IrFunctionKind.OutlinedHelper"/> per distinct fingerprint,
/// and replaces each cold slow path with a compact direct <c>CALL</c>, saving substantial bytecode
/// with zero hot-path GAS overhead.
/// </summary>
internal static partial class IrOutliner
{
    private const int MinColdRegionBytes = 10;
    private const int EstimatedCallSiteBytes = 5; // Conservative upper bound (CALL_L); CompressJumps shrinks nearby calls to 2 bytes.

    private sealed class ColdRegionCandidate
    {
        public required IrFunction Function;
        public required int EntryBlockId;
        public int? SecondBlockId;
        public required int MergeBlockId;
        public required int InputDepth;
        public required int OutputDepth;
        public required int ByteSize;
        public required string Fingerprint;
        public required List<IrInstruction> EntryInstructions;
        public List<IrInstruction>? SecondInstructions;
    }

    public static (IrModule Module, IrOptimizationReport Report) OutlineColdRegions(IrModule module)
    {
        List<ColdRegionCandidate> candidates = [];

        foreach (IrFunction fn in module.Functions)
        {
            if (fn.Kind is IrFunctionKind.StaticInitializer or IrFunctionKind.OutlinedHelper)
                continue;
            CollectColdRegionCandidates(fn, candidates);
        }

        if (candidates.Count < 2)
            return (module, default);

        // Group identical cold regions by canonical structural fingerprint.
        List<IGrouping<string, ColdRegionCandidate>> profitableGroups = candidates
            .GroupBy(static c => c.Fingerprint, StringComparer.Ordinal)
            .Where(static g =>
            {
                int count = g.Count();
                int bytes = g.First().ByteSize;
                // Strictly profitable even under worst-case 5-byte CALL_L encoding.
                return count >= 2 && count * (bytes - EstimatedCallSiteBytes) > bytes + 1;
            })
            .OrderByDescending(static g => g.Count() * g.First().ByteSize)
            .ThenBy(static g => g.Key, StringComparer.Ordinal)
            .ToList();

        if (profitableGroups.Count == 0)
            return (module, default);

        int maxEntryOffset = module.Functions.Count == 0 ? 0 : module.Functions.Max(static f => f.EntryOffset);
        int nextHelperOffset = maxEntryOffset + 4096;
        int helperCounter = 0;
        const string HelperPrefix = "__neoir_cold_";
        foreach (IrFunction existingFn in module.Functions)
        {
            if (existingFn.Name.StartsWith(HelperPrefix, StringComparison.Ordinal) &&
                int.TryParse(existingFn.Name.AsSpan(HelperPrefix.Length), out int existingIdx) &&
                existingIdx >= helperCounter)
            {
                helperCounter = existingIdx + 1;
            }
        }

        Dictionary<string, IrFunction> helperByFingerprint = new(StringComparer.Ordinal);
        List<IrFunction> synthesizedHelpers = [];

        foreach (var group in profitableGroups)
        {
            ColdRegionCandidate exemplar = group.First();
            IrFunction? helper = BuildOutlinedHelper(
                $"__neoir_cold_{helperCounter++}",
                nextHelperOffset,
                exemplar);
            if (helper is null)
                continue;

            // Verify the synthesized helper passes IrStackVerifier independently before committing.
            if (IrStackVerifier.Verify(helper).Count > 0)
                continue;

            nextHelperOffset += 1024;
            helperByFingerprint[group.Key] = helper;
            synthesizedHelpers.Add(helper);
        }

        if (synthesizedHelpers.Count == 0)
            return (module, default);

        Dictionary<IrFunction, List<ColdRegionCandidate>> candidatesByFunction = new(ReferenceEqualityComparer.Instance);
        foreach (var group in profitableGroups)
        {
            if (!helperByFingerprint.ContainsKey(group.Key))
                continue;
            foreach (ColdRegionCandidate cand in group)
            {
                if (!candidatesByFunction.TryGetValue(cand.Function, out var list))
                {
                    list = [];
                    candidatesByFunction[cand.Function] = list;
                }
                list.Add(cand);
            }
        }

        Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> updatedFunctions = new(module.Functions.Count + synthesizedHelpers.Count);
        int instructionsEliminated = 0;
        int blocksRemoved = 0;
        int outlinedSites = 0;

        foreach (IrFunction fn in module.Functions)
        {
            if (!candidatesByFunction.TryGetValue(fn, out var fnCands) || fnCands.Count == 0)
            {
                IrFunction cloned = IrOptimizer.CloneFunction(fn);
                updatedFunctions.Add(cloned);
                remap[fn] = cloned;
                continue;
            }

            List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(fn);
            Dictionary<int, int> blockIndexById = new(blocks.Count);
            for (int i = 0; i < blocks.Count; i++)
                blockIndexById[blocks[i].Id] = i;

            HashSet<int> touchedBlockIds = [];
            HashSet<int> removedBlockIds = [];

            foreach (ColdRegionCandidate cand in fnCands)
            {
                if (touchedBlockIds.Contains(cand.EntryBlockId) ||
                    (cand.SecondBlockId is int sId && touchedBlockIds.Contains(sId)))
                {
                    continue;
                }

                if (!blockIndexById.TryGetValue(cand.EntryBlockId, out int entryIdx))
                    continue;

                IrFunction helper = helperByFingerprint[cand.Fingerprint];
                IrOptimizer.MutableBlock entryMb = blocks[entryIdx];

                int origInstrCount = entryMb.Instructions.Count;
                if (cand.SecondBlockId is int secId && blockIndexById.TryGetValue(secId, out int secIdx))
                {
                    origInstrCount += blocks[secIdx].Instructions.Count;
                    removedBlockIds.Add(secId);
                    touchedBlockIds.Add(secId);
                    blocksRemoved++;
                }
                touchedBlockIds.Add(cand.EntryBlockId);

                IrInstruction anchor = entryMb.Instructions[0];
                IrCallSignature callSig = new(helper.EntryStackDepth, helper.ReturnsValue, helper.ReturnValueKind);
                IrInstruction callIns = new(
                    0,
                    anchor.Offset,
                    OpCode.CALL_L,
                    branchTargetOffset: helper.EntryOffset,
                    callSignature: callSig)
                {
                    TargetFunction = helper,
                    SourceLocation = anchor.SourceLocation,
                };

                // Check whether the next surviving block immediately after entryMb is MergeBlockId
                // so CALL_L falls straight through with 0 extra jump bytes.
                int nextSurvivingIdx = entryIdx + 1;
                while (nextSurvivingIdx < blocks.Count && removedBlockIds.Contains(blocks[nextSurvivingIdx].Id))
                    nextSurvivingIdx++;

                bool fallsThroughToMerge = nextSurvivingIdx < blocks.Count && blocks[nextSurvivingIdx].Id == cand.MergeBlockId;
                if (fallsThroughToMerge)
                {
                    entryMb.Instructions = [callIns];
                    entryMb.PrimaryTargetBlockId = null;
                    entryMb.SecondaryTargetBlockId = null;
                    entryMb.FallThroughBlockId = cand.MergeBlockId;
                    instructionsEliminated += Math.Max(0, origInstrCount - 1);
                }
                else
                {
                    entryMb.Instructions =
                    [
                        callIns,
                        new IrInstruction(0, anchor.Offset, OpCode.JMP_L, branchTargetOffset: 0) { SourceLocation = anchor.SourceLocation },
                    ];
                    entryMb.PrimaryTargetBlockId = cand.MergeBlockId;
                    entryMb.SecondaryTargetBlockId = null;
                    entryMb.FallThroughBlockId = null;
                    instructionsEliminated += Math.Max(0, origInstrCount - 2);
                }

                outlinedSites++;
            }

            if (removedBlockIds.Count > 0)
                blocks = blocks.Where(b => !removedBlockIds.Contains(b.Id)).ToList();

            IrFunction rebuilt = IrOptimizer.RebuildFunction(fn, blocks, fn.HasInitSlot, fn.LocalSlotCount, fn.Locals);
            updatedFunctions.Add(rebuilt);
            remap[fn] = rebuilt;
        }

        if (outlinedSites == 0)
            return (module, default);

        foreach (IrFunction helper in synthesizedHelpers)
        {
            updatedFunctions.Add(helper);
            remap[helper] = helper;
        }

        IrOptimizer.RemapTargetFunctions(updatedFunctions, remap);

        IrModule updated = new(
            module.ContractName,
            module.StaticSlotCount,
            updatedFunctions,
            module.StaticFields,
            module.MethodTokens)
        {
            StaticSlotRemap = module.StaticSlotRemap,
        };

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: blocksRemoved,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        return (updated, report);
    }

}
