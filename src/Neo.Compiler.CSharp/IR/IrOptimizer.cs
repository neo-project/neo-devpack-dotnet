// Copyright (C) 2015-2026 The Neo Project.
//
// IrOptimizer.cs file belongs to the neo project and is free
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
/// Multi-pass optimizing transformer over <see cref="IrModule"/> and <see cref="IrFunction"/> CFGs.
/// Performs interprocedural dead-function elimination, small leaf-function inlining, interprocedural
/// argument/return type and constant propagation, Stack-SSA type-driven conversion and branch folding,
/// algebraic/stack peepholes, CFG jump threading/coalescing, backward live-local dead-store elimination,
/// and local-slot compaction.
/// </summary>
public static class IrOptimizer
{
    private const int MaxInlineReplacementBytes = 5;
    private const int MaxSingleCallerInlineInstructions = 16;

    internal sealed class MutableBlock
    {
        public int Id;
        public List<IrInstruction> Instructions = [];
        public int? PrimaryTargetBlockId;
        public int? SecondaryTargetBlockId;
        public int? FallThroughBlockId;
        public bool IsCatchEntry;
        public bool IsFinallyEntry;
    }

    public static (IrModule Module, IrOptimizationReport Report) Optimize(
        IrModule module,
        int maxIterations = 4,
        bool enableInlining = true)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (maxIterations < 1)
            maxIterations = 1;

        IrOptimizationReport totalReport = default;
        IReadOnlyList<IrFunction> workingFunctions = module.Functions;

        // Pass 1: Interprocedural unreachable function elimination (only when module defines root exports/initializers).
        bool hasExplicitRoots = workingFunctions.Any(static f => f.IsExported || f.Kind == IrFunctionKind.StaticInitializer);
        if (hasExplicitRoots)
        {
            IrCallGraph initialGraph = module.BuildCallGraph();
            if (initialGraph.UnreachableFunctions.Count > 0)
            {
                workingFunctions = initialGraph.ReachableFunctions;
                totalReport += new IrOptimizationReport(initialGraph.UnreachableFunctions.Count, 0, 0, 0, 0, 0, 0, 0, 0);
            }
        }

        // Work on cloned functions whenever module-level rewrites run so the caller's input IrModule
        // is never mutated in-place (preserving reuse and defensive verifier rollback).
        IrModule workingModule = new(
            module.ContractName,
            module.StaticSlotCount,
            workingFunctions,
            module.StaticFields,
            module.MethodTokens)
        {
            StaticSlotRemap = module.StaticSlotRemap,
        };

        // Pass 1b: Propagate read-only literal static fields, sort hot static slots into 1-byte 0..6,
        // and remove empty _initialize when all static slots are eliminated.
        if (hasExplicitRoots)
        {
            (workingModule, IrOptimizationReport staticPropReport) = PropagateReadOnlyStaticFields(workingModule);
            totalReport += staticPropReport;
            workingFunctions = workingModule.Functions;
        }

        // Pass 2: Closed-world monomorphic CALLA devirtualization (before inlining to unlock direct-call inlining).
        {
            (workingModule, IrOptimizationReport devirtReport) = IrDevirtualizer.Devirtualize(workingModule);
            totalReport += devirtReport;
            workingFunctions = workingModule.Functions;
        }

        // Pass 3: Single-block leaf inlining + multi-block single-caller private-helper CFG inlining.
        if (enableInlining)
        {
            (workingModule, IrOptimizationReport inlineReport) = InlineLeafFunctions(workingModule);
            totalReport += inlineReport;
            (workingModule, IrOptimizationReport multiInlineReport) = IrInliner.InlineMultiBlockPrivateHelpers(workingModule);
            totalReport += multiInlineReport;
            workingFunctions = workingModule.Functions;
        }

        // Pass 4: Interprocedural private-helper argument/return summaries (sound only when module roots are known).
        Dictionary<IrFunction, IrSlotValue[]>? seedArgsByFunction = null;
        if (hasExplicitRoots)
        {
            (workingModule, seedArgsByFunction) = ComputeInterproceduralSummaries(workingModule);
            workingFunctions = workingModule.Functions;
        }

        // Re-run devirtualization after inlining and interprocedural summaries (inlining can expose
        // direct PUSHA -> CALLA flows inside callers, and seeded arguments expose monomorphic helpers).
        {
            (workingModule, IrOptimizationReport seededDevirt) = IrDevirtualizer.Devirtualize(workingModule, seedArgsByFunction);
            if (seededDevirt.HasChanges)
            {
                totalReport += seededDevirt;
                if (enableInlining)
                {
                    (workingModule, IrOptimizationReport postDevirtLeaf) = InlineLeafFunctions(workingModule);
                    totalReport += postDevirtLeaf;
                    (workingModule, IrOptimizationReport postDevirtMulti) = IrInliner.InlineMultiBlockPrivateHelpers(workingModule);
                    totalReport += postDevirtMulti;
                }
                workingFunctions = workingModule.Functions;
                if (hasExplicitRoots)
                {
                    (workingModule, seedArgsByFunction) = ComputeInterproceduralSummaries(workingModule);
                    workingFunctions = workingModule.Functions;
                }
            }
        }

        HashSet<int>? readOnlyStaticSlots = hasExplicitRoots ? CollectReadOnlyStaticSlots(workingModule) : null;

        IrCallGraph workingGraph = workingModule.BuildCallGraph();
        HashSet<IrFunction> noReturnFunctions = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in workingFunctions)
        {
            if (workingGraph.IsNoReturn(fn))
                noReturnFunctions.Add(fn);
        }

        Dictionary<IrFunction, IrFunction> functionRemap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> optimizedFunctions = new(workingFunctions.Count);
        bool anyFunctionRebuilt = false;

        foreach (IrFunction fn in workingFunctions)
        {
            IReadOnlyList<IrSlotValue>? seedArgs = seedArgsByFunction is not null && seedArgsByFunction.TryGetValue(fn, out var seeded)
                ? seeded
                : null;
            (IrFunction optFn, IrOptimizationReport fnReport) = OptimizeFunctionCore(
                fn,
                maxIterations,
                seedArgs,
                noReturnFunctions,
                fn.Kind == IrFunctionKind.StaticInitializer ? null : readOnlyStaticSlots);
            optimizedFunctions.Add(optFn);
            functionRemap[fn] = optFn;
            if (!ReferenceEquals(optFn, fn))
                anyFunctionRebuilt = true;
            totalReport += fnReport;
        }

        if (anyFunctionRebuilt)
        {
            for (int i = 0; i < optimizedFunctions.Count; i++)
            {
                if (ReferenceEquals(optimizedFunctions[i], workingFunctions[i]))
                {
                    IrFunction cloned = CloneFunction(optimizedFunctions[i]);
                    optimizedFunctions[i] = cloned;
                    functionRemap[workingFunctions[i]] = cloned;
                }
            }

            RemapTargetFunctions(optimizedFunctions, functionRemap);
        }

        IrModule currentModule = new(
            workingModule.ContractName,
            workingModule.StaticSlotCount,
            optimizedFunctions,
            workingModule.StaticFields,
            workingModule.MethodTokens)
        {
            StaticSlotRemap = workingModule.StaticSlotRemap,
        };

        // Pass 5: Cold-path outlining (LLVM MachineOutliner style) for repeated guard slow paths.
        {
            (currentModule, IrOptimizationReport outlineReport) = IrOutliner.OutlineColdRegions(currentModule);
            totalReport += outlineReport;
        }

        // Pass 6: Final interprocedural sweep in case inlining or constant branch folding eliminated the last call to a helper.
        if (hasExplicitRoots)
        {
            IrCallGraph postGraph = currentModule.BuildCallGraph();
            if (postGraph.UnreachableFunctions.Count > 0)
            {
                totalReport += new IrOptimizationReport(postGraph.UnreachableFunctions.Count, 0, 0, 0, 0, 0, 0, 0, 0);
                currentModule = new IrModule(
                    currentModule.ContractName,
                    currentModule.StaticSlotCount,
                    postGraph.ReachableFunctions,
                    currentModule.StaticFields,
                    currentModule.MethodTokens)
                {
                    StaticSlotRemap = currentModule.StaticSlotRemap,
                };
            }
        }

        IReadOnlyList<IrVerificationDiagnostic> verification = IrStackVerifier.Verify(currentModule);
        if (verification.Count > 0)
        {
            // Defensive safety net: never return an IR module that violates stack or slot invariants.
            return (module, default);
        }

        return (currentModule, totalReport);
    }

    public static (IrFunction Function, IrOptimizationReport Report) OptimizeFunction(IrFunction function, int maxIterations = 4)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (maxIterations < 1)
            maxIterations = 1;

        (IrFunction optimized, IrOptimizationReport report) = OptimizeFunctionCore(
            function,
            maxIterations,
            seedArguments: null,
            noReturnFunctions: null,
            readOnlyStaticSlots: null);
        if (!ReferenceEquals(optimized, function))
        {
            int baselineStaticSlots = InferBaselineStaticSlotCount(function);
            if (IrStackVerifier.Verify(optimized, baselineStaticSlots).Count > 0)
                return (function, default);
        }

        return (optimized, report);
    }

    private static (IrModule Module, IrOptimizationReport Report) PropagateReadOnlyStaticFields(IrModule module)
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

        if (initFn is null || initFn.BasicBlocks.Count != 1)
            return (module, default);

        IrCallGraph callGraph = module.BuildCallGraph();
        if (callGraph.CallersOf(initFn).Count > 0 || callGraph.IsAddressTaken(initFn))
            return (module, default);

        IReadOnlyList<IrInstruction> initIns = initFn.BasicBlocks[0].Instructions;
        if (initIns.Count < 2 || initIns[0].OpCode != OpCode.INITSSLOT || initIns[0].Operand.Length < 1)
            return (module, default);

        int totalStaticSlots = initIns[0].Operand.Span[0];
        if (totalStaticSlots <= 0)
            return (module, default);

        // Ensure no other INITSSLOT exists in the module.
        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (ins.OpCode == OpCode.INITSSLOT && !ReferenceEquals(ins, initIns[0]))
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
        bool sawCallBefore = false;

        for (int i = 1; i < initIns.Count; i++)
        {
            IrInstruction ins = initIns[i];
            if (ins.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL)
            {
                sawCallBefore = true;
                continue;
            }

            if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                kind == IrSlotKind.Static && slot >= 0 && slot < totalStaticSlots)
            {
                if (isStore)
                {
                    writesInInit[slot]++;
                    if (!sawCallBefore && i >= 2 && IrOpStackEffect.IsImmutableLiteralPush(initIns[i - 1].OpCode))
                    {
                        candidateInits[slot] = (i - 1, initIns[i - 1]);
                    }
                }
                else
                {
                    readsInInit[slot]++;
                }
            }
        }

        Dictionary<int, IrInstruction> slotsToInline = [];
        HashSet<int> initIndicesToRemove = [];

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
                initIndicesToRemove.Add(litIdx);
                initIndicesToRemove.Add(litIdx + 1);
            }
        }

        // Determine surviving static slots and access counts across the module to also reorder
        // the hottest static slots into 1-byte LDSFLD0..6 / STSFLD0..6 encodings.
        bool[] survivingSlotUsed = new bool[totalStaticSlots];
        int[] survivingAccessCounts = new int[totalStaticSlots];
        for (int i = 1; i < initIns.Count; i++)
        {
            if (initIndicesToRemove.Contains(i))
                continue;
            if (IrOpStackEffect.TryDecodeSlotAccess(initIns[i].OpCode, initIns[i].Operand.Span, out var kind, out _, out int slot) &&
                kind == IrSlotKind.Static && slot >= 0 && slot < totalStaticSlots)
            {
                survivingSlotUsed[slot] = true;
                survivingAccessCounts[slot]++;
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
        int functionsRemoved = 0;
        Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> updatedFunctions = new(module.Functions.Count);

        foreach (IrFunction fn in module.Functions)
        {
            if (ReferenceEquals(fn, initFn))
            {
                List<IrInstruction> newInitBody = [];
                if (newStaticSlotCount > 0)
                {
                    newInitBody.Add(initIns[0].CloneWith(operand: new byte[] { (byte)newStaticSlotCount }));
                }
                else
                {
                    instructionsEliminated++;
                }

                for (int i = 1; i < initIns.Count; i++)
                {
                    if (initIndicesToRemove.Contains(i))
                    {
                        instructionsEliminated++;
                        continue;
                    }

                    IrInstruction cur = initIns[i];
                    if (IrOpStackEffect.TryDecodeSlotAccess(cur.OpCode, cur.Operand.Span, out var kind, out bool isStore, out int slot) &&
                        kind == IrSlotKind.Static && staticSlotRemap.TryGetValue((byte)slot, out byte mapped))
                    {
                        (OpCode encOp, ReadOnlyMemory<byte> encOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Static, isStore, mapped);
                        newInitBody.Add(cur.CloneWith(opCode: encOp, operand: encOpnd));
                    }
                    else
                    {
                        newInitBody.Add(cur);
                    }
                }

                IrInstruction[] remainingNonNops = newInitBody.Where(static i => i.OpCode != OpCode.NOP).ToArray();
                if (newStaticSlotCount == 0 && remainingNonNops.Length == 1 && remainingNonNops[0].OpCode == OpCode.RET)
                {
                    functionsRemoved++;
                    instructionsEliminated++;
                    continue;
                }

                MutableBlock mb = new() { Id = 0, Instructions = newInitBody };
                IrFunction rebuiltInit = RebuildFunction(initFn, [mb], initFn.HasInitSlot, initFn.LocalSlotCount, initFn.Locals);
                updatedFunctions.Add(rebuiltInit);
                remap[initFn] = rebuiltInit;
                continue;
            }

            List<MutableBlock> blocks = ToMutableBlocks(fn);
            bool fnChanged = false;
            foreach (MutableBlock block in blocks)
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
                        fnChanged = true;
                        continue;
                    }

                    if (staticSlotRemap.TryGetValue((byte)slot, out byte mapped) && mapped != slot)
                    {
                        (OpCode encOp, ReadOnlyMemory<byte> encOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Static, isStore, mapped);
                        block.Instructions[i] = cur.CloneWith(opCode: encOp, operand: encOpnd);
                        fnChanged = true;
                    }
                }
            }

            if (fnChanged)
            {
                IrFunction rebuilt = RebuildFunction(fn, blocks, fn.HasInitSlot, fn.LocalSlotCount, fn.Locals);
                updatedFunctions.Add(rebuilt);
                remap[fn] = rebuilt;
            }
            else
            {
                IrFunction cloned = CloneFunction(fn);
                updatedFunctions.Add(cloned);
                remap[fn] = cloned;
            }
        }

        RemapTargetFunctions(updatedFunctions, remap);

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
            InstructionsEliminated: Math.Max(instructionsEliminated, slotsToInline.Count == 0 && canImproveHotStaticEncoding ? 1 : 0),
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        return (updatedModule, report);
    }

    private static HashSet<int> CollectReadOnlyStaticSlots(IrModule module)
    {
        HashSet<int> writtenOutsideInit = [];
        HashSet<int> allSeen = [];
        foreach (IrFunction fn in module.Functions)
        {
            bool isInit = fn.Kind == IrFunctionKind.StaticInitializer;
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

    private static (IrModule Module, IrOptimizationReport Report) InlineLeafFunctions(IrModule module)
    {
        IrCallGraph callGraph = module.BuildCallGraph();

        // Count direct CALL/CALL_L sites and record tail-jump targets across the module.
        Dictionary<IrFunction, int> directCallCounts = new(ReferenceEqualityComparer.Instance);
        HashSet<IrFunction> tailJumpTargets = new(ReferenceEqualityComparer.Instance);

        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (ins.TargetFunction is not { } target)
                        continue;

                    if (IrOpStackEffect.IsDirectCall(ins.OpCode))
                    {
                        directCallCounts[target] = directCallCounts.GetValueOrDefault(target) + 1;
                    }
                    else if (IrOpStackEffect.IsUnconditionalBranch(ins.OpCode))
                    {
                        tailJumpTargets.Add(target);
                    }
                }
            }
        }

        // Identify inlinable single-block leaf functions and precompute their inline instruction templates.
        Dictionary<IrFunction, List<IrInstruction>> inlineTemplates = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction candidate in module.Functions)
        {
            if (candidate.Kind == IrFunctionKind.StaticInitializer ||
                callGraph.IsRecursive(candidate) ||
                candidate.BasicBlocks.Count != 1 ||
                candidate.LocalSlotCount != 0)
            {
                continue;
            }

            int callCount = directCallCounts.GetValueOrDefault(candidate);
            if (callCount == 0)
                continue;

            bool isSingleCallerPrivate =
                !candidate.IsExported &&
                !callGraph.IsAddressTaken(candidate) &&
                !tailJumpTargets.Contains(candidate) &&
                callCount == 1;

            if (TryBuildLeafInlineTemplate(candidate, isSingleCallerPrivate, out List<IrInstruction>? template))
                inlineTemplates[candidate] = template!;
        }

        if (inlineTemplates.Count == 0)
            return (module, default);

        int callsInlined = 0;
        Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> updatedFunctions = new(module.Functions.Count);
        bool anyChanged = false;

        foreach (IrFunction fn in module.Functions)
        {
            bool fnModified = false;
            List<MutableBlock> blocks = ToMutableBlocks(fn);

            foreach (MutableBlock block in blocks)
            {
                List<IrInstruction> src = block.Instructions;
                List<IrInstruction>? dst = null;

                for (int i = 0; i < src.Count; i++)
                {
                    IrInstruction ins = src[i];
                    if (IrOpStackEffect.IsDirectCall(ins.OpCode) &&
                        ins.TargetFunction is { } callee &&
                        !ReferenceEquals(callee, fn) &&
                        inlineTemplates.TryGetValue(callee, out List<IrInstruction>? template))
                    {
                        dst ??= new List<IrInstruction>(src.Count + template.Count);
                        if (dst.Count == 0 && i > 0)
                        {
                            for (int k = 0; k < i; k++)
                                dst.Add(src[k]);
                        }

                        foreach (IrInstruction tmpl in template)
                        {
                            dst.Add(tmpl.CloneWith(offset: ins.Offset, sourceLocation: ins.SourceLocation, overrideSourceLocation: true));
                        }

                        callsInlined++;
                        fnModified = true;
                        continue;
                    }

                    dst?.Add(ins);
                }

                if (dst is not null)
                {
                    if (dst.Count == 0)
                        dst.Add(new IrInstruction(0, src[0].Offset, OpCode.NOP) { SourceLocation = src[0].SourceLocation });
                    block.Instructions = dst;
                }
            }

            if (fnModified)
            {
                IrFunction rebuilt = RebuildFunction(fn, blocks, fn.HasInitSlot, fn.LocalSlotCount, fn.Locals);
                updatedFunctions.Add(rebuilt);
                remap[fn] = rebuilt;
                anyChanged = true;
            }
            else
            {
                updatedFunctions.Add(fn);
                remap[fn] = fn;
            }
        }

        if (!anyChanged)
            return (module, default);

        for (int i = 0; i < updatedFunctions.Count; i++)
        {
            if (ReferenceEquals(updatedFunctions[i], module.Functions[i]))
            {
                IrFunction cloned = CloneFunction(updatedFunctions[i]);
                updatedFunctions[i] = cloned;
                remap[module.Functions[i]] = cloned;
            }
        }

        RemapTargetFunctions(updatedFunctions, remap);

        IrModule updatedModule = new(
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
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: 0,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0,
            CallsInlined: callsInlined);

        return (updatedModule, report);
    }

    private static bool TryBuildLeafInlineTemplate(
        IrFunction callee,
        bool isSingleCallerPrivate,
        out List<IrInstruction>? template)
    {
        template = null;
        if (callee.EntryStackDepth != callee.ParameterSlotCount)
            return false;
        IReadOnlyList<IrInstruction> instructions = callee.BasicBlocks[0].Instructions;
        if (instructions.Count == 0 || instructions[^1].OpCode != OpCode.RET)
            return false;

        int start = 0;
        if (callee.HasInitSlot)
        {
            if (instructions[0].OpCode != OpCode.INITSLOT)
                return false;
            start = 1;
        }

        int bodyLength = instructions.Count - 1 - start;
        if (bodyLength < 0 || bodyLength > MaxSingleCallerInlineInstructions)
            return false;

        List<IrInstruction> body = new(bodyLength);
        for (int i = start; i < instructions.Count - 1; i++)
        {
            IrInstruction ins = instructions[i];
            if (ins.OpCode == OpCode.NOP)
                continue;
            if (!IsLeafInlineAllowedOp(ins.OpCode))
                return false;
            body.Add(ins);
        }

        List<IrInstruction> result;
        if (!callee.HasInitSlot)
        {
            // No INITSLOT: callee consumes arguments directly from the evaluation stack.
            foreach (IrInstruction ins in body)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out _, out _) &&
                    kind is IrSlotKind.Local or IrSlotKind.Argument)
                {
                    return false;
                }
            }
            result = body;
        }
        else if (callee.ParameterSlotCount == 0)
        {
            foreach (IrInstruction ins in body)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out _, out _) &&
                    kind is IrSlotKind.Local or IrSlotKind.Argument)
                {
                    return false;
                }
            }
            result = body;
        }
        else if (callee.ParameterSlotCount == 1)
        {
            List<int> argPositions = [];
            for (int i = 0; i < body.Count; i++)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(body[i].OpCode, body[i].Operand.Span, out var kind, out bool isStore, out int slot))
                {
                    if (kind == IrSlotKind.Local || (kind == IrSlotKind.Argument && (isStore || slot != 0)))
                        return false;
                    if (kind == IrSlotKind.Argument)
                        argPositions.Add(i);
                }
            }

            if (argPositions.Count == 0)
            {
                result = [new IrInstruction(0, 0, OpCode.DROP), .. body];
            }
            else if (argPositions.Count == 1 && argPositions[0] == 0)
            {
                result = body[1..];
            }
            else if (argPositions.Count == 2 && argPositions[0] == 0 && argPositions[1] == 1)
            {
                result = [new IrInstruction(0, 0, OpCode.DUP), .. body[2..]];
            }
            else if (argPositions.Count == 1 && argPositions[0] == 1 && IsReorderablePurePush(body[0].OpCode))
            {
                result = [body[0], new IrInstruction(0, 0, OpCode.SWAP), .. body[2..]];
            }
            else
            {
                return false;
            }
        }
        else if (callee.ParameterSlotCount == 2)
        {
            // Caller leaves [arg1, arg0] on the evaluation stack (arg0 on top).
            List<(int Pos, int Slot)> argReads = [];
            for (int i = 0; i < body.Count; i++)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(body[i].OpCode, body[i].Operand.Span, out var kind, out bool isStore, out int slot))
                {
                    if (kind == IrSlotKind.Local || (kind == IrSlotKind.Argument && (isStore || slot is < 0 or > 1)))
                        return false;
                    if (kind == IrSlotKind.Argument)
                        argReads.Add((i, slot));
                }
            }

            if (argReads.Count == 2 && argReads[0] == (0, 1) && argReads[1] == (1, 0))
            {
                result = body[2..];
            }
            else if (argReads.Count == 2 && argReads[0] == (0, 0) && argReads[1] == (1, 1))
            {
                result = [new IrInstruction(0, 0, OpCode.SWAP), .. body[2..]];
            }
            else
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        int replacementBytes = 0;
        foreach (IrInstruction ins in result)
            replacementBytes += 1 + ins.Operand.Length;

        if (!isSingleCallerPrivate && replacementBytes > MaxInlineReplacementBytes)
            return false;

        if (result.Count > MaxSingleCallerInlineInstructions)
            return false;

        template = result;
        return true;
    }

    private static bool IsLeafInlineAllowedOp(OpCode op)
    {
        if (IrOpStackEffect.IsConditionalBranch(op) ||
            IrOpStackEffect.IsUnconditionalBranch(op) ||
            IrOpStackEffect.IsDirectCall(op) ||
            IrOpStackEffect.IsTry(op) ||
            IrOpStackEffect.IsEndTry(op))
        {
            return false;
        }

        return op switch
        {
            OpCode.INITSLOT or OpCode.INITSSLOT or OpCode.RET or OpCode.ENDFINALLY or
            OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG or OpCode.ASSERT or OpCode.ASSERTMSG or
            OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL or OpCode.PUSHA or
            OpCode.DEPTH or OpCode.CLEAR or
            OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP or OpCode.UNPACK or
            OpCode.PICK or OpCode.ROLL or OpCode.XDROP or OpCode.REVERSEN => false,
            _ => IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect eff) && !eff.IsDynamic,
        };
    }

    private static (IrModule Module, Dictionary<IrFunction, IrSlotValue[]> SeedArgs) ComputeInterproceduralSummaries(IrModule module)
    {
        IrCallGraph callGraph = module.BuildCallGraph();

        // Exclude functions reachable through tail-jumps (e.g. ABI forwarders jumping to the
        // underlying method with untrusted external arguments) from private argument seeding.
        HashSet<IrFunction> tailJumpTargets = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (IrOpStackEffect.IsUnconditionalBranch(ins.OpCode) && ins.TargetFunction is { } target)
                        tailJumpTargets.Add(target);
                }
            }
        }

        HashSet<IrFunction> argSeedEligible = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in callGraph.ReachableFunctions)
        {
            if (!fn.IsExported &&
                fn.Kind != IrFunctionKind.StaticInitializer &&
                !callGraph.IsAddressTaken(fn) &&
                !callGraph.IsRecursive(fn) &&
                !tailJumpTargets.Contains(fn) &&
                fn.ParameterSlotCount > 0 &&
                fn.EntryStackDepth == fn.ParameterSlotCount)
            {
                argSeedEligible.Add(fn);
            }
        }

        // Step A (bottom-up post-order): refine ReturnValueKind for non-recursive reachable helpers
        // whose Roslyn return type was Unknown (e.g. object / interface helpers returning concrete types).
        Dictionary<IrFunction, IrValueKind> refinedReturns = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in callGraph.PostOrderFunctions)
        {
            if (!fn.ReturnsValue || fn.ReturnValueKind != IrValueKind.Unknown || callGraph.IsRecursive(fn))
                continue;

            IrFunctionDataFlow fnFlow = fn.AnalyzeDataFlow();
            IrValueKind inferred = fnFlow.InferReturnValueKind();
            if (inferred != IrValueKind.Unknown)
                refinedReturns[fn] = inferred;
        }

        IrModule workingModule = module;
        if (refinedReturns.Count > 0)
        {
            Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
            List<IrFunction> clonedFunctions = new(module.Functions.Count);
            foreach (IrFunction fn in module.Functions)
            {
                IrValueKind updatedRetKind = refinedReturns.TryGetValue(fn, out IrValueKind r) ? r : fn.ReturnValueKind;
                IrFunction cloned = CloneFunction(fn, overrideReturnValueKind: updatedRetKind);
                clonedFunctions.Add(cloned);
                remap[fn] = cloned;
            }

            foreach (IrFunction fn in clonedFunctions)
            {
                foreach (IrBasicBlock block in fn.BasicBlocks)
                {
                    foreach (IrInstruction ins in block.Instructions)
                    {
                        if (ins.TargetFunction is { } oldTarget && remap.TryGetValue(oldTarget, out IrFunction? newTarget))
                        {
                            ins.TargetFunction = newTarget;
                            if (ins.CallSignature is { } sig && newTarget.ReturnValueKind != IrValueKind.Unknown && sig.ReturnValueKind == IrValueKind.Unknown)
                            {
                                ins.CallSignature = sig with { ReturnValueKind = newTarget.ReturnValueKind };
                            }
                        }
                    }
                }
            }

            workingModule = new IrModule(
                module.ContractName,
                module.StaticSlotCount,
                clonedFunctions,
                module.StaticFields,
                module.MethodTokens)
            {
                StaticSlotRemap = module.StaticSlotRemap,
            };

            callGraph = workingModule.BuildCallGraph();
            HashSet<IrFunction> remappedEligible = new(ReferenceEqualityComparer.Instance);
            foreach (IrFunction oldEligible in argSeedEligible)
            {
                if (remap.TryGetValue(oldEligible, out IrFunction? newEligible))
                    remappedEligible.Add(newEligible);
            }
            argSeedEligible = remappedEligible;
        }

        // Step B (top-down reverse post-order): meet call-site argument summaries into eligible private helpers.
        Dictionary<IrFunction, IrSlotValue[]> accumulatedArgs = new(ReferenceEqualityComparer.Instance);
        HashSet<IrFunction> poisoned = new(ReferenceEqualityComparer.Instance);

        for (int i = callGraph.PostOrderFunctions.Count - 1; i >= 0; i--)
        {
            IrFunction caller = callGraph.PostOrderFunctions[i];
            IReadOnlyList<IrSlotValue>? callerSeed = !poisoned.Contains(caller) && accumulatedArgs.TryGetValue(caller, out var acc)
                ? acc
                : null;
            IrFunctionDataFlow callerFlow = IrDataFlow.Analyze(caller, callerSeed);

            foreach (IrBasicBlock block in caller.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (!IrOpStackEffect.IsDirectCall(ins.OpCode) ||
                        ins.TargetFunction is not { } callee ||
                        !argSeedEligible.Contains(callee) ||
                        poisoned.Contains(callee))
                    {
                        continue;
                    }

                    if (!callerFlow.IsInstructionReachable(ins))
                        continue;

                    var consumed = callerFlow.GetConsumedValues(ins);
                    int paramCount = callee.ParameterSlotCount;
                    if (consumed.Count != paramCount)
                    {
                        poisoned.Add(callee);
                        accumulatedArgs.Remove(callee);
                        continue;
                    }

                    if (!accumulatedArgs.TryGetValue(callee, out IrSlotValue[]? summary))
                    {
                        summary = new IrSlotValue[paramCount];
                        for (int p = 0; p < paramCount; p++)
                        {
                            // NeoVM calling convention places arg0 at the top of the call's consumed slice.
                            summary[p] = IrSlotValue.FromStackValue(consumed[paramCount - 1 - p]);
                        }
                        accumulatedArgs[callee] = summary;
                    }
                    else
                    {
                        for (int p = 0; p < paramCount; p++)
                        {
                            summary[p] = summary[p].Meet(IrSlotValue.FromStackValue(consumed[paramCount - 1 - p]));
                        }
                    }
                }
            }
        }

        // Keep only non-trivial summaries (at least one parameter with known kind, range, non-null, or constant).
        Dictionary<IrFunction, IrSlotValue[]> seedArgs = new(ReferenceEqualityComparer.Instance);
        foreach (var (fn, summary) in accumulatedArgs)
        {
            if (poisoned.Contains(fn))
                continue;
            if (summary.Any(static s => s.Kind != IrValueKind.Unknown || s.KnownNonNull))
                seedArgs[fn] = summary;
        }

        return (workingModule, seedArgs);
    }

    private static (IrFunction Function, IrOptimizationReport Report) OptimizeFunctionCore(
        IrFunction function,
        int maxIterations,
        IReadOnlyList<IrSlotValue>? seedArguments,
        HashSet<IrFunction>? noReturnFunctions,
        IReadOnlySet<int>? readOnlyStaticSlots)
    {
        IrFunction current = function;
        IrOptimizationReport total = default;
        IrFunctionDataFlow? cachedFlow = null;

        IrFunctionDataFlow GetFlow(IrFunction fn)
        {
            if (cachedFlow is not null && ReferenceEquals(cachedFlow.Function, fn))
                return cachedFlow;
            cachedFlow = IrDataFlow.Analyze(fn, seedArguments);
            return cachedFlow;
        }

        for (int iter = 0; iter < maxIterations; iter++)
        {
            IrFunction iterStart = current;
            IrOptimizationReport iterReport = default;

            (current, IrOptimizationReport peepReport) = OptimizeBlockInstructions(current, GetFlow);
            iterReport += peepReport;

            IrDominatorTree domTree = IrDominatorTree.Build(current);
            IrLoopInfo loopInfo = IrLoopInfo.Build(current, domTree);
            (current, IrOptimizationReport gvnReport) = IrGvn.Run(current, GetFlow(current), domTree, loopInfo, readOnlyStaticSlots);
            iterReport += gvnReport;

            (current, IrOptimizationReport cfgReport) = SimplifyControlFlow(current, GetFlow, noReturnFunctions);
            iterReport += cfgReport;

            (current, IrOptimizationReport tailReport) = IrTailMerger.Merge(current, GetFlow(current));
            iterReport += tailReport;

            (current, IrOptimizationReport deadStoreReport) = EliminateDeadLocalStores(current, GetFlow);
            iterReport += deadStoreReport;

            IrDominatorTree allocDom = IrDominatorTree.Build(current);
            IrLoopInfo allocLoops = IrLoopInfo.Build(current, allocDom);
            (current, IrOptimizationReport slotReport) = IrSlotAllocator.Allocate(current, GetFlow(current), allocLoops);
            iterReport += slotReport;

            total += iterReport;
            if (!iterReport.HasChanges && ReferenceEquals(current, iterStart))
                break;
        }

        return (current, total);
    }

    private static int InferBaselineStaticSlotCount(IrFunction function)
    {
        int count = 0;
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction instruction in block.Instructions)
            {
                if (instruction.OpCode == OpCode.INITSSLOT && instruction.Operand.Length >= 1)
                {
                    count = Math.Max(count, instruction.Operand.Span[0]);
                }
                else if (IrOpStackEffect.TryDecodeSlotAccess(instruction.OpCode, instruction.Operand.Span, out var kind, out _, out int slot) &&
                    kind == IrSlotKind.Static && slot >= 0)
                {
                    count = Math.Max(count, slot + 1);
                }
            }
        }
        return count;
    }

    private static (IrFunction Function, IrOptimizationReport Report) OptimizeBlockInstructions(
        IrFunction function,
        Func<IrFunction, IrFunctionDataFlow> getFlow)
    {
        IrFunctionDataFlow flow = getFlow(function);
        int[] localReadCounts = CountLocalReads(function);
        List<MutableBlock> blocks = ToMutableBlocks(function);

        int instructionsEliminated = 0;
        int conversionsRemoved = 0;
        int branchesSimplified = 0;
        bool rewritten = false;

        foreach (MutableBlock block in blocks)
        {
            List<IrInstruction> src = block.Instructions;
            List<IrInstruction> dst = new(src.Count);
            HashSet<IrInstruction> originalSet = new(src, ReferenceEqualityComparer.Instance);

            for (int i = 0; i < src.Count; i++)
            {
                IrInstruction ins = src[i];
                OpCode op = ins.OpCode;

                // Strip interior NOPs.
                if (op == OpCode.NOP && (src.Count > 1 || dst.Count > 0))
                {
                    instructionsEliminated++;
                    continue;
                }

                // DataFlow-driven constant materialization for LDLOC/LDARG when no larger than the load itself.
                if (IrOpStackEffect.TryDecodeSlotAccess(op, ins.Operand.Span, out var loadSlotKind, out bool isLoadStore, out _) &&
                    !isLoadStore &&
                    loadSlotKind is IrSlotKind.Local or IrSlotKind.Argument &&
                    flow.GetProducedValues(ins) is [var producedVal])
                {
                    int loadByteSize = 1 + ins.Operand.Length;
                    if (producedVal.Kind == IrValueKind.Null)
                    {
                        dst.Add(ins.CloneWith(opCode: OpCode.PUSHNULL, operand: ReadOnlyMemory<byte>.Empty));
                        rewritten = true;
                        continue;
                    }
                    if (producedVal.Kind == IrValueKind.Boolean && producedVal.BoolConstant is bool constBool)
                    {
                        dst.Add(ins.CloneWith(opCode: constBool ? OpCode.PUSHT : OpCode.PUSHF, operand: ReadOnlyMemory<byte>.Empty));
                        rewritten = true;
                        continue;
                    }
                    if (producedVal.Kind == IrValueKind.Integer &&
                        producedVal.IntConstant is BigInteger constInt &&
                        IrOpStackEffect.TryEncodePushInteger(constInt, out OpCode matPushOp, out ReadOnlyMemory<byte> matOperand) &&
                        1 + matOperand.Length <= loadByteSize)
                    {
                        dst.Add(ins.CloneWith(opCode: matPushOp, operand: matOperand));
                        rewritten = true;
                        continue;
                    }
                }

                // Type-proven redundant CONVERT / NZ elimination.
                if (op == OpCode.CONVERT && ins.Operand.Length >= 1)
                {
                    IrValueKind targetKind = IrValueKindExtensions.FromStackItemType((StackItemType)ins.Operand.Span[0]);
                    var consumed = flow.GetConsumedValues(ins);
                    if (targetKind is IrValueKind.Boolean or IrValueKind.Integer or IrValueKind.ByteString &&
                        consumed is [{ Kind: var inputKind }] && inputKind == targetKind)
                    {
                        conversionsRemoved++;
                        instructionsEliminated++;
                        continue;
                    }
                }
                else if (op == OpCode.NZ && flow.GetConsumedValues(ins) is [{ Kind: IrValueKind.Boolean }])
                {
                    conversionsRemoved++;
                    instructionsEliminated++;
                    continue;
                }

                // DataFlow-driven ISNULL folding when input NeoVM nullability is statically known.
                if (op == OpCode.ISNULL &&
                    flow.GetConsumedValues(ins) is [var isNullVal] &&
                    (isNullVal.Kind == IrValueKind.Null || isNullVal.IsKnownNonNull))
                {
                    OpCode boolOp = isNullVal.Kind == IrValueKind.Null ? OpCode.PUSHT : OpCode.PUSHF;
                    if (dst.Count >= 1 && CanDropPureProducer(dst[^1].OpCode))
                    {
                        dst[^1] = dst[^1].CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated++;
                        continue;
                    }
                    if (i + 1 < src.Count && IrOpStackEffect.IsSinglePredicateBranch(src[i + 1].OpCode))
                    {
                        dst.Add(ins.CloneWith(opCode: OpCode.DROP, operand: ReadOnlyMemory<byte>.Empty));
                        dst.Add(ins.CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty));
                        rewritten = true;
                        continue;
                    }
                }

                // DataFlow-driven SIZE constant folding on pure producer.
                if (op == OpCode.SIZE &&
                    dst.Count >= 1 &&
                    CanDropPureProducer(dst[^1].OpCode) &&
                    flow.GetProducedValues(ins) is [{ IntConstant: { } foldedSize }] &&
                    IrOpStackEffect.TryEncodePushInteger(foldedSize, out OpCode sizePushOp, out ReadOnlyMemory<byte> sizePushOperand))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: sizePushOp, operand: sizePushOperand);
                    instructionsEliminated++;
                    continue;
                }

                // DataFlow-driven ByteString EQUAL/NOTEQUAL and range-proven comparison folding on pure producers.
                if (op is OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE &&
                    dst.Count >= 2 &&
                    CanDropPureProducer(dst[^2].OpCode) &&
                    CanDropPureProducer(dst[^1].OpCode))
                {
                    if (op is OpCode.EQUAL or OpCode.NOTEQUAL &&
                        IrOpStackEffect.TryDecodePushData(dst[^2].OpCode, dst[^2].Operand, out ReadOnlyMemory<byte> leftData) &&
                        IrOpStackEffect.TryDecodePushData(dst[^1].OpCode, dst[^1].Operand, out ReadOnlyMemory<byte> rightData))
                    {
                        bool eq = leftData.Span.SequenceEqual(rightData.Span);
                        bool cmpResult = op == OpCode.EQUAL ? eq : !eq;
                        IrInstruction first = dst[^2];
                        dst.RemoveAt(dst.Count - 1);
                        dst[^1] = first.CloneWith(
                            opCode: cmpResult ? OpCode.PUSHT : OpCode.PUSHF,
                            operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated += 2;
                        continue;
                    }

                    if (flow.GetProducedValues(ins) is [{ BoolConstant: bool dataFlowCmpBool }] &&
                        flow.GetConsumedValues(ins) is [var cmpL, var cmpR] &&
                        ((op is OpCode.EQUAL or OpCode.NOTEQUAL) ||
                         (IsNonFaultingIntegerKind(cmpL.Kind) && IsNonFaultingIntegerKind(cmpR.Kind))))
                    {
                        IrInstruction first = dst[^2];
                        dst.RemoveAt(dst.Count - 1);
                        dst[^1] = first.CloneWith(
                            opCode: dataFlowCmpBool ? OpCode.PUSHT : OpCode.PUSHF,
                            operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated += 2;
                        continue;
                    }
                }

                // DataFlow-driven ISTYPE folding when input NeoVM kind is statically known.
                if (op == OpCode.ISTYPE &&
                    ins.Operand.Length >= 1 &&
                    (StackItemType)ins.Operand.Span[0] != StackItemType.Any &&
                    flow.GetConsumedValues(ins) is [{ Kind: var isTypeKind }] &&
                    isTypeKind != IrValueKind.Unknown)
                {
                    StackItemType targetType = (StackItemType)ins.Operand.Span[0];
                    bool matched = isTypeKind != IrValueKind.Null &&
                        isTypeKind == IrValueKindExtensions.FromStackItemType(targetType);
                    OpCode boolOp = matched ? OpCode.PUSHT : OpCode.PUSHF;
                    if (dst.Count >= 1 && CanDropPureProducer(dst[^1].OpCode))
                    {
                        dst[^1] = dst[^1].CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated++;
                        continue;
                    }
                    dst.Add(ins.CloneWith(opCode: OpCode.DROP, operand: ReadOnlyMemory<byte>.Empty));
                    dst.Add(ins.CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty));
                    rewritten = true;
                    continue;
                }

                // Peephole combinations against already-emitted instructions in dst.
                if (dst.Count >= 1)
                {
                    IrInstruction prev = dst[^1];

                    // NOT followed by JMPIF/JMPIFNOT at end of block -> invert branch condition.
                    if (prev.OpCode == OpCode.NOT && i == src.Count - 1 &&
                        IrOpStackEffect.IsSinglePredicateBranch(op) &&
                        IrOpStackEffect.TryInvertConditionalBranch(op, out OpCode invertedBranch))
                    {
                        dst[^1] = ins.CloneWith(opCode: invertedBranch);
                        branchesSimplified++;
                        instructionsEliminated++;
                        continue;
                    }

                    // Fuse numeric comparisons with trailing JMPIF/JMPIFNOT.
                    if (i == src.Count - 1 &&
                        IrOpStackEffect.IsSinglePredicateBranch(op) &&
                        TryFuseComparisonBranch(prev, op, flow, originalSet.Contains(prev), out OpCode fusedBranch))
                    {
                        dst[^1] = ins.CloneWith(opCode: fusedBranch);
                        branchesSimplified++;
                        instructionsEliminated++;
                        continue;
                    }

                    // NOT; NOT on proven Boolean -> cancel both.
                    if (op == OpCode.NOT && prev.OpCode == OpCode.NOT &&
                        originalSet.Contains(prev) &&
                        flow.GetConsumedValues(prev) is [{ Kind: IrValueKind.Boolean }])
                    {
                        dst.RemoveAt(dst.Count - 1);
                        instructionsEliminated += 2;
                        continue;
                    }

                    // EQUAL/NOTEQUAL/NUMEQUAL/NUMNOTEQUAL; NOT -> inverted equality op.
                    if (op == OpCode.NOT && prev.OpCode is OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL)
                    {
                        OpCode invertedEq = prev.OpCode switch
                        {
                            OpCode.EQUAL => OpCode.NOTEQUAL,
                            OpCode.NOTEQUAL => OpCode.EQUAL,
                            OpCode.NUMEQUAL => OpCode.NUMNOTEQUAL,
                            _ => OpCode.NUMEQUAL,
                        };
                        dst[^1] = prev.CloneWith(opCode: invertedEq);
                        instructionsEliminated++;
                        continue;
                    }

                    // Boolean literal + NOT -> inverted Boolean literal.
                    if (op == OpCode.NOT && prev.OpCode is OpCode.PUSHT or OpCode.PUSHF)
                    {
                        dst[^1] = prev.CloneWith(opCode: prev.OpCode == OpCode.PUSHT ? OpCode.PUSHF : OpCode.PUSHT);
                        instructionsEliminated++;
                        continue;
                    }

                    // PUSHNULL; EQUAL -> ISNULL, PUSHNULL; NOTEQUAL -> ISNULL; NOT.
                    if (prev.OpCode == OpCode.PUSHNULL && op is OpCode.EQUAL or OpCode.NOTEQUAL)
                    {
                        dst[^1] = prev.CloneWith(opCode: OpCode.ISNULL, operand: ReadOnlyMemory<byte>.Empty);
                        if (op == OpCode.NOTEQUAL)
                        {
                            dst.Add(ins.CloneWith(opCode: OpCode.NOT, operand: ReadOnlyMemory<byte>.Empty));
                            rewritten = true;
                        }
                        else
                        {
                            instructionsEliminated++;
                        }
                        continue;
                    }

                    // Stack permutation simplifications.
                    if (op == OpCode.SWAP)
                    {
                        if (prev.OpCode == OpCode.SWAP)
                        {
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (prev.OpCode == OpCode.DUP)
                        {
                            // DUP; SWAP -> DUP.
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            IsReorderablePurePush(dst[^2].OpCode) &&
                            IsReorderablePurePush(dst[^1].OpCode))
                        {
                            (dst[^2], dst[^1]) = (dst[^1], dst[^2]);
                            instructionsEliminated++;
                            continue;
                        }
                    }

                    if (op == OpCode.OVER && prev.OpCode == OpCode.SWAP)
                    {
                        dst[^1] = ins.CloneWith(opCode: OpCode.TUCK);
                        instructionsEliminated++;
                        continue;
                    }

                    if (op == OpCode.TUCK && prev.OpCode == OpCode.SWAP)
                    {
                        dst[^1] = ins.CloneWith(opCode: OpCode.OVER);
                        instructionsEliminated++;
                        continue;
                    }

                    // DROP cancellations and stack-op fusions.
                    if (op == OpCode.DROP)
                    {
                        if (CanDropPureProducer(prev.OpCode))
                        {
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (prev.OpCode == OpCode.ISNULL ||
                            (prev.OpCode == OpCode.SIZE &&
                             originalSet.Contains(prev) &&
                             flow.GetConsumedValues(prev) is [{ Kind: var sizeDropKind }] &&
                             IsNonFaultingSizeKind(sizeDropKind)))
                        {
                            // Pure non-faulting 1->1 op whose result is discarded -> drop its input directly.
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated++;
                            if (dst.Count >= 1 && CanDropPureProducer(dst[^1].OpCode))
                            {
                                dst.RemoveAt(dst.Count - 1);
                                instructionsEliminated += 2;
                            }
                            else
                            {
                                dst.Add(ins);
                            }
                            continue;
                        }
                        if (prev.OpCode == OpCode.SWAP)
                        {
                            dst[^1] = ins.CloneWith(opCode: OpCode.NIP);
                            instructionsEliminated++;
                            continue;
                        }
                        if (prev.OpCode == OpCode.TUCK)
                        {
                            dst[^1] = ins.CloneWith(opCode: OpCode.SWAP);
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            dst[^2].OpCode == OpCode.DUP &&
                            IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out _, out bool midIsStore, out _) &&
                            midIsStore)
                        {
                            // DUP; STLOC/STARG/STSFLD; DROP -> STLOC/STARG/STSFLD.
                            dst.RemoveAt(dst.Count - 2);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (dst.Count >= 3 &&
                            IsReorderablePurePush(dst[^3].OpCode) &&
                            dst[^2].OpCode == OpCode.SWAP &&
                            IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out _, out bool swapStore, out _) &&
                            swapStore)
                        {
                            // PurePush; SWAP; STLOC/STARG/STSFLD; DROP -> STLOC/STARG/STSFLD.
                            dst.RemoveRange(dst.Count - 3, 2);
                            instructionsEliminated += 3;
                            continue;
                        }
                        if (dst.Count >= 3 &&
                            dst[^3].OpCode == OpCode.DUP &&
                            dst[^2].OpCode is OpCode.INC or OpCode.DEC or OpCode.NEGATE or OpCode.INVERT or OpCode.ABS or OpCode.SIGN or OpCode.NOT or OpCode.NZ &&
                            IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out _, out bool postIncStore, out _) &&
                            postIncStore)
                        {
                            // Post-increment/decrement statement pattern: DUP; INC/DEC; STLOC/STARG/STSFLD; DROP -> INC/DEC; STLOC/STARG/STSFLD.
                            dst.RemoveAt(dst.Count - 3);
                            instructionsEliminated += 2;
                            continue;
                        }
                    }

                    // Intra-block STLOC k; LDLOC k -> DUP; STLOC k ONLY when it either eliminates the sole read
                    // of slot k (exposing the whole slot for compaction) or replaces a 2-byte LDLOC (slot >= 7).
                    if (IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out var prevKind, out bool prevStore, out int prevSlot) &&
                        prevKind == IrSlotKind.Local && prevStore &&
                        IrOpStackEffect.TryDecodeSlotAccess(op, ins.Operand.Span, out var curKind, out bool curStore, out int curSlot) &&
                        curKind == IrSlotKind.Local && !curStore && prevSlot == curSlot)
                    {
                        bool worthForwarding = prevSlot >= 7 ||
                            (prevSlot >= 0 && prevSlot < localReadCounts.Length && localReadCounts[prevSlot] == 1);
                        bool precededByDupOrDepth = dst.Count >= 2 && dst[^2].OpCode is OpCode.DUP or OpCode.DEPTH;
                        if (worthForwarding && !precededByDupOrDepth)
                        {
                            dst.RemoveAt(dst.Count - 1);
                            dst.Add(new IrInstruction(0, prev.Offset, OpCode.DUP) { SourceLocation = prev.SourceLocation });
                            dst.Add(prev);
                            rewritten = true;
                            continue;
                        }
                    }

                    // Constant unary folding, empty collection opcodes, and binary/algebraic folding on integer push.
                    if (IrOpStackEffect.TryDecodePushInteger(prev.OpCode, prev.Operand.Span, out BigInteger unaryConst))
                    {
                        if (unaryConst.IsZero)
                        {
                            OpCode? emptyCollectionOp = op switch
                            {
                                OpCode.PACK or OpCode.NEWARRAY => OpCode.NEWARRAY0,
                                OpCode.PACKSTRUCT or OpCode.NEWSTRUCT => OpCode.NEWSTRUCT0,
                                OpCode.PACKMAP => OpCode.NEWMAP,
                                _ => null,
                            };
                            if (emptyCollectionOp.HasValue)
                            {
                                dst[^1] = prev.CloneWith(opCode: emptyCollectionOp.Value, operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated++;
                                continue;
                            }

                            if (op == OpCode.NUMNOTEQUAL)
                            {
                                dst[^1] = prev.CloneWith(opCode: OpCode.NZ, operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated++;
                                continue;
                            }
                            if (op == OpCode.NUMEQUAL && i + 1 < src.Count && src[i + 1].OpCode == OpCode.NOT)
                            {
                                // PUSH0; NUMEQUAL; NOT -> NZ.
                                dst[^1] = prev.CloneWith(opCode: OpCode.NZ, operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated += 2;
                                i++;
                                continue;
                            }
                        }

                        if (op == OpCode.NZ)
                        {
                            dst[^1] = prev.CloneWith(
                                opCode: unaryConst != BigInteger.Zero ? OpCode.PUSHT : OpCode.PUSHF,
                                operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }

                        BigInteger? foldedUnary = op switch
                        {
                            OpCode.INC => unaryConst + 1,
                            OpCode.DEC => unaryConst - 1,
                            OpCode.NEGATE => -unaryConst,
                            OpCode.ABS => BigInteger.Abs(unaryConst),
                            OpCode.SIGN => unaryConst.Sign,
                            OpCode.INVERT => ~unaryConst,
                            OpCode.SIZE => IrOpStackEffect.GetSignedIntegerByteSize(unaryConst),
                            _ => null,
                        };

                        if (foldedUnary.HasValue &&
                            IrOpStackEffect.TryEncodePushInteger(foldedUnary.Value, out OpCode newPushOp, out ReadOnlyMemory<byte> newOperand))
                        {
                            dst[^1] = prev.CloneWith(opCode: newPushOp, operand: newOperand);
                            instructionsEliminated++;
                            continue;
                        }

                        // Constant binary folding when dst has two trailing integer constants.
                        if (dst.Count >= 2 &&
                            IrOpStackEffect.TryDecodePushInteger(dst[^2].OpCode, dst[^2].Operand.Span, out BigInteger leftConst))
                        {
                            bool? foldedCmp = op switch
                            {
                                OpCode.NUMEQUAL or OpCode.EQUAL => leftConst == unaryConst,
                                OpCode.NUMNOTEQUAL or OpCode.NOTEQUAL => leftConst != unaryConst,
                                OpCode.LT => leftConst < unaryConst,
                                OpCode.LE => leftConst <= unaryConst,
                                OpCode.GT => leftConst > unaryConst,
                                OpCode.GE => leftConst >= unaryConst,
                                _ => null,
                            };

                            if (foldedCmp.HasValue)
                            {
                                IrInstruction first = dst[^2];
                                dst.RemoveAt(dst.Count - 1);
                                dst[^1] = first.CloneWith(
                                    opCode: foldedCmp.Value ? OpCode.PUSHT : OpCode.PUSHF,
                                    operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated++;
                                continue;
                            }

                            BigInteger? foldedBin = op switch
                            {
                                OpCode.ADD => leftConst + unaryConst,
                                OpCode.SUB => leftConst - unaryConst,
                                OpCode.MUL when leftConst.GetByteCount() + unaryConst.GetByteCount() <= 30 => leftConst * unaryConst,
                                OpCode.DIV when !unaryConst.IsZero => BigInteger.Divide(leftConst, unaryConst),
                                OpCode.MOD when !unaryConst.IsZero => BigInteger.Remainder(leftConst, unaryConst),
                                OpCode.AND => leftConst & unaryConst,
                                OpCode.OR => leftConst | unaryConst,
                                OpCode.XOR => leftConst ^ unaryConst,
                                OpCode.MIN => BigInteger.Min(leftConst, unaryConst),
                                OpCode.MAX => BigInteger.Max(leftConst, unaryConst),
                                OpCode.SHL when unaryConst >= BigInteger.Zero && unaryConst <= 256 => leftConst << (int)unaryConst,
                                OpCode.SHR when unaryConst >= BigInteger.Zero && unaryConst <= 256 => leftConst >> (int)unaryConst,
                                _ => null,
                            };

                            if (foldedBin.HasValue &&
                                IrOpStackEffect.TryEncodePushInteger(foldedBin.Value, out OpCode binPushOp, out ReadOnlyMemory<byte> binOperand))
                            {
                                IrInstruction first = dst[^2];
                                dst.RemoveAt(dst.Count - 1);
                                dst[^1] = first.CloneWith(opCode: binPushOp, operand: binOperand);
                                instructionsEliminated++;
                                continue;
                            }
                        }

                        // Unconditionally sound NeoVM strength reductions (equivalent across all stack item types).
                        if (unaryConst == BigInteger.One && op is OpCode.ADD or OpCode.SUB)
                        {
                            dst[^1] = ins.CloneWith(
                                opCode: op == OpCode.ADD ? OpCode.INC : OpCode.DEC,
                                operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }
                        if (unaryConst == BigInteger.MinusOne && op is OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.XOR)
                        {
                            OpCode reducedOp = op switch
                            {
                                OpCode.ADD => OpCode.DEC,
                                OpCode.SUB => OpCode.INC,
                                OpCode.MUL => OpCode.NEGATE,
                                _ => OpCode.INVERT,
                            };
                            dst[^1] = ins.CloneWith(opCode: reducedOp, operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }

                        // Type-safe algebraic identities on proven Integer left operand.
                        var binInputs = flow.GetConsumedValues(ins);
                        if (binInputs.Count == 2 && binInputs[0].Kind == IrValueKind.Integer)
                        {
                            if (unaryConst == BigInteger.Zero && op is OpCode.ADD or OpCode.SUB or OpCode.OR or OpCode.XOR or OpCode.SHL or OpCode.SHR)
                            {
                                dst.RemoveAt(dst.Count - 1);
                                instructionsEliminated += 2;
                                continue;
                            }
                            if (unaryConst == BigInteger.One && op == OpCode.MUL)
                            {
                                dst.RemoveAt(dst.Count - 1);
                                instructionsEliminated += 2;
                                continue;
                            }
                        }
                    }
                }

                dst.Add(ins);
            }

            if (dst.Count == 0)
            {
                dst.Add(new IrInstruction(0, src[0].Offset, OpCode.NOP) { SourceLocation = src[0].LocationOrNull() });
                if (instructionsEliminated > 0)
                    instructionsEliminated--;
            }

            block.Instructions = dst;
        }

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: branchesSimplified,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: conversionsRemoved,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        if (!rewritten && !report.HasChanges)
            return (function, default);

        return (RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    private static (IrFunction Function, IrOptimizationReport Report) SimplifyControlFlow(
        IrFunction function,
        Func<IrFunction, IrFunctionDataFlow> getFlow,
        HashSet<IrFunction>? noReturnFunctions)
    {
        List<MutableBlock> blocks = ToMutableBlocks(function);
        Dictionary<int, MutableBlock> byId = blocks.ToDictionary(static b => b.Id);

        int branchesSimplified = 0;
        int instructionsEliminated = 0;
        IrFunctionDataFlow? flow = null;

        // 0. Prune unreachable sequential instructions after direct calls to interprocedurally proven NoReturn helpers.
        if (noReturnFunctions is { Count: > 0 })
        {
            foreach (MutableBlock block in blocks)
            {
                for (int i = 0; i < block.Instructions.Count; i++)
                {
                    IrInstruction ins = block.Instructions[i];
                    if (!IrOpStackEffect.IsDirectCall(ins.OpCode) ||
                        ins.TargetFunction is not { } callee ||
                        !noReturnFunctions.Contains(callee))
                    {
                        continue;
                    }

                    int tailCount = block.Instructions.Count - 1 - i;
                    bool hasOutgoing = block.PrimaryTargetBlockId is not null ||
                        block.SecondaryTargetBlockId is not null ||
                        block.FallThroughBlockId is not null;
                    bool alreadyTerminated = tailCount == 1 && !hasOutgoing &&
                        block.Instructions[^1].OpCode is OpCode.ABORT or OpCode.RET or OpCode.THROW;

                    if (alreadyTerminated)
                        break;

                    if (tailCount > 0)
                        block.Instructions.RemoveRange(i + 1, tailCount);
                    block.Instructions.Add(new IrInstruction(0, ins.Offset, OpCode.ABORT) { SourceLocation = ins.SourceLocation });
                    block.PrimaryTargetBlockId = null;
                    block.SecondaryTargetBlockId = null;
                    block.FallThroughBlockId = null;
                    if (tailCount > 1)
                        instructionsEliminated += tailCount - 1;
                    branchesSimplified++;
                    break;
                }
            }
        }

        // 1. Fold constant conditional branches (literal, Stack-SSA, or interval range) & identical-target branches.
        foreach (MutableBlock block in blocks)
        {
            if (block.Instructions.Count == 0)
                continue;

            IrInstruction term = block.Instructions[^1];
            OpCode op = term.OpCode;

            if (IrOpStackEffect.IsSinglePredicateBranch(op) &&
                block.PrimaryTargetBlockId is int takenId &&
                block.FallThroughBlockId is int fallId)
            {
                if (block.Instructions.Count >= 2 && TryGetConstantBoolean(block.Instructions[^2], out bool constTruth))
                {
                    bool takeJump = (op is OpCode.JMPIF or OpCode.JMPIF_L) ? constTruth : !constTruth;
                    int chosenTarget = takeJump ? takenId : fallId;
                    IrInstruction removedConst = block.Instructions[^2];
                    block.Instructions.RemoveRange(block.Instructions.Count - 2, 2);
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0)
                    {
                        SourceLocation = term.SourceLocation ?? removedConst.SourceLocation,
                    });
                    block.PrimaryTargetBlockId = chosenTarget;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    instructionsEliminated++;
                    continue;
                }

                flow ??= getFlow(function);
                var consumed = flow.GetConsumedValues(term);
                if (consumed is [var condVal] && condVal.TryGetTruthiness(out bool flowTruth))
                {
                    bool takeJump = (op is OpCode.JMPIF or OpCode.JMPIF_L) ? flowTruth : !flowTruth;
                    int chosenTarget = takeJump ? takenId : fallId;
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = chosenTarget;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }

                if (takenId == fallId && consumed is [{ Kind: var condKind }] && IsNonFaultingBooleanKind(condKind))
                {
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = takenId;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }
            }
            else if (IrOpStackEffect.IsRelationalBranch(op) &&
                block.PrimaryTargetBlockId is int relTaken &&
                block.FallThroughBlockId is int relFall)
            {
                flow ??= getFlow(function);
                var consumed = flow.GetConsumedValues(term);
                if (consumed is [{ Kind: var leftRelKind, EffectiveIntRange: { } leftRange }, { Kind: var rightRelKind, EffectiveIntRange: { } rightRange }] &&
                    IsNonFaultingIntegerKind(leftRelKind) && IsNonFaultingIntegerKind(rightRelKind) &&
                    IrDataFlow.TryEvaluateRelationalComparison(op, leftRange, rightRange) is bool taken)
                {
                    int chosenTarget = taken ? relTaken : relFall;
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.DROP));
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = chosenTarget;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }

                if (relTaken == relFall &&
                    consumed is [{ Kind: var leftKind }, { Kind: var rightKind }] &&
                    IsNonFaultingIntegerKind(leftKind) && IsNonFaultingIntegerKind(rightKind))
                {
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.DROP));
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = relTaken;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }
            }
        }

        // 2. Jump threading through single-JMP trampoline blocks (excluding catch/finally entries).
        int ResolveThreadedTarget(int targetId)
        {
            int cur = targetId;
            HashSet<int> visited = [cur];
            for (int hop = 0; hop < 8; hop++)
            {
                if (!byId.TryGetValue(cur, out MutableBlock? candidate))
                    break;
                if (candidate.IsCatchEntry || candidate.IsFinallyEntry)
                    break;

                IrInstruction[] nonNop = candidate.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
                if (nonNop.Length == 1 &&
                    IrOpStackEffect.IsUnconditionalBranch(nonNop[0].OpCode) &&
                    nonNop[0].TargetFunction is null &&
                    candidate.PrimaryTargetBlockId is int nextId &&
                    visited.Add(nextId))
                {
                    cur = nextId;
                }
                else
                {
                    break;
                }
            }
            return cur;
        }

        foreach (MutableBlock block in blocks)
        {
            IrInstruction term = block.Instructions[^1];
            if ((IrOpStackEffect.IsUnconditionalBranch(term.OpCode) ||
                 IrOpStackEffect.IsConditionalBranch(term.OpCode) ||
                 IrOpStackEffect.IsEndTry(term.OpCode)) &&
                term.TargetFunction is null &&
                block.PrimaryTargetBlockId is int primaryId)
            {
                int threaded = ResolveThreadedTarget(primaryId);
                if (threaded != primaryId)
                {
                    block.PrimaryTargetBlockId = threaded;
                    branchesSimplified++;
                }
            }
        }

        // 3. Prune unreachable blocks from entry (traversing normal, branch, catch, finally, and endtry resume edges).
        HashSet<int> reachableIds = [];
        Queue<int> queue = new();
        reachableIds.Add(blocks[0].Id);
        queue.Enqueue(blocks[0].Id);

        while (queue.TryDequeue(out int bid))
        {
            if (!byId.TryGetValue(bid, out MutableBlock? b))
                continue;

            void Enqueue(int? target)
            {
                if (target is int tid && byId.ContainsKey(tid) && reachableIds.Add(tid))
                    queue.Enqueue(tid);
            }

            Enqueue(b.PrimaryTargetBlockId);
            Enqueue(b.SecondaryTargetBlockId);
            Enqueue(b.FallThroughBlockId);
        }

        int unreachableBlocksRemoved = blocks.Count - reachableIds.Count;
        if (unreachableBlocksRemoved > 0)
        {
            blocks = blocks.Where(b => reachableIds.Contains(b.Id)).ToList();
        }

        // 4. Strip redundant unconditional jumps to the immediately adjacent block (before JMP-to-RET folding
        // so jumping to an immediately following RET block falls through cleanly instead of duplicating RET).
        for (int i = 0; i + 1 < blocks.Count; i++)
        {
            MutableBlock cur = blocks[i];
            MutableBlock next = blocks[i + 1];
            IrInstruction term = cur.Instructions[^1];
            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is null &&
                cur.PrimaryTargetBlockId == next.Id &&
                cur.Instructions.Count > 1)
            {
                cur.Instructions.RemoveAt(cur.Instructions.Count - 1);
                cur.PrimaryTargetBlockId = null;
                cur.FallThroughBlockId = next.Id;
                branchesSimplified++;
                instructionsEliminated++;
            }
        }

        // 4b. Replace remaining non-adjacent unconditional JMPs to single-RET blocks with RET directly.
        foreach (MutableBlock block in blocks)
        {
            IrInstruction term = block.Instructions[^1];
            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is null &&
                block.PrimaryTargetBlockId is int targetId &&
                byId.TryGetValue(targetId, out MutableBlock? targetBlock) &&
                !targetBlock.IsCatchEntry && !targetBlock.IsFinallyEntry)
            {
                IrInstruction[] nonNop = targetBlock.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
                if (nonNop.Length == 1 && nonNop[0].OpCode == OpCode.RET)
                {
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.RET)
                    {
                        SourceLocation = term.SourceLocation ?? nonNop[0].SourceLocation,
                    };
                    block.PrimaryTargetBlockId = null;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                }
            }
        }

        // 4c. Collapse adjacent duplicate RET when a block ends in RET right before a single-RET block (no TRY scopes).
        bool functionHasTry = blocks.Any(static b => b.Instructions.Any(static i => IrOpStackEffect.IsTry(i.OpCode)));
        if (!functionHasTry)
        {
            for (int i = 0; i + 1 < blocks.Count; i++)
            {
                MutableBlock cur = blocks[i];
                MutableBlock next = blocks[i + 1];
                if (cur.Instructions.Count <= 1 ||
                    cur.Instructions[^1].OpCode != OpCode.RET ||
                    IrOpStackEffect.SplitsBasicBlockAfter(cur.Instructions[^2].OpCode) ||
                    next.IsCatchEntry || next.IsFinallyEntry)
                {
                    continue;
                }

                IrInstruction[] nextNonNop = next.Instructions.Where(static ins => ins.OpCode != OpCode.NOP).ToArray();
                if (nextNonNop.Length == 1 && nextNonNop[0].OpCode == OpCode.RET)
                {
                    cur.Instructions.RemoveAt(cur.Instructions.Count - 1);
                    cur.PrimaryTargetBlockId = null;
                    cur.FallThroughBlockId = next.Id;
                    instructionsEliminated++;
                }
            }
        }

        // 5. Coalesce linear single-predecessor block chains (preserving handler entries and RestoreMethodStackDepth loops).
        Dictionary<int, int> predCounts = blocks.ToDictionary(static b => b.Id, static _ => 0);
        foreach (MutableBlock b in blocks)
        {
            HashSet<int> distinctTargets = [];
            if (b.PrimaryTargetBlockId is int t1 && predCounts.ContainsKey(t1)) distinctTargets.Add(t1);
            if (b.SecondaryTargetBlockId is int t2 && predCounts.ContainsKey(t2)) distinctTargets.Add(t2);
            if (b.FallThroughBlockId is int t3 && predCounts.ContainsKey(t3)) distinctTargets.Add(t3);
            foreach (int t in distinctTargets)
                predCounts[t]++;
        }

        int blocksCoalesced = 0;
        int idx = 0;
        while (idx + 1 < blocks.Count)
        {
            MutableBlock cur = blocks[idx];
            MutableBlock next = blocks[idx + 1];

            IrInstruction curTerm = cur.Instructions[^1];
            bool singleEdgeToNext =
                cur.SecondaryTargetBlockId is null &&
                !IrOpStackEffect.IsTry(curTerm.OpCode) &&
                !IrOpStackEffect.IsEndTry(curTerm.OpCode) &&
                !IrOpStackEffect.IsConditionalBranch(curTerm.OpCode) &&
                curTerm.TargetFunction is null &&
                ((cur.PrimaryTargetBlockId is null && cur.FallThroughBlockId == next.Id) ||
                 (IrOpStackEffect.IsUnconditionalBranch(curTerm.OpCode) && cur.PrimaryTargetBlockId == next.Id && cur.FallThroughBlockId is null));

            if (singleEdgeToNext &&
                predCounts.TryGetValue(next.Id, out int preds) && preds == 1 &&
                !next.IsCatchEntry && !next.IsFinallyEntry &&
                !LooksLikeDepthRestoreHeader(next))
            {
                if (IrOpStackEffect.IsUnconditionalBranch(curTerm.OpCode))
                {
                    cur.Instructions.RemoveAt(cur.Instructions.Count - 1);
                    instructionsEliminated++;
                }

                foreach (IrInstruction nextIns in next.Instructions)
                {
                    if (nextIns.OpCode == OpCode.NOP && cur.Instructions.Count > 0)
                    {
                        instructionsEliminated++;
                        continue;
                    }
                    cur.Instructions.Add(nextIns);
                }

                if (cur.Instructions.Count == 0)
                    cur.Instructions.Add(new IrInstruction(0, 0, OpCode.NOP));

                cur.PrimaryTargetBlockId = next.PrimaryTargetBlockId;
                cur.SecondaryTargetBlockId = next.SecondaryTargetBlockId;
                cur.FallThroughBlockId = next.FallThroughBlockId;

                blocks.RemoveAt(idx + 1);
                blocksCoalesced++;
                continue;
            }

            idx++;
        }

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: unreachableBlocksRemoved,
            BlocksCoalesced: blocksCoalesced,
            BranchesSimplified: branchesSimplified,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        if (!report.HasChanges)
            return (function, default);

        return (RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    private static (IrFunction Function, IrOptimizationReport Report) EliminateDeadLocalStores(
        IrFunction function,
        Func<IrFunction, IrFunctionDataFlow> getFlow)
    {
        if (!function.HasInitSlot || function.LocalSlotCount <= 0 || function.LocalSlotCount > 64)
            return (function, default);

        int slotCount = function.LocalSlotCount;
        ulong allLocalsMask = slotCount == 64 ? ulong.MaxValue : ((1UL << slotCount) - 1UL);
        bool hasExceptionHandling = HasExceptionHandling(function);
        IrFunctionDataFlow flow = getFlow(function);

        Dictionary<int, ulong> liveIn = function.BasicBlocks.ToDictionary(static b => b.Id, static _ => 0UL);
        Queue<int> worklist = new();
        HashSet<int> queued = [];
        foreach (IrBasicBlock b in function.BasicBlocks)
        {
            if (queued.Add(b.Id))
                worklist.Enqueue(b.Id);
        }

        int budget = Math.Max(128, function.BasicBlocks.Count * 32);
        while (worklist.TryDequeue(out int blockId) && budget-- > 0)
        {
            queued.Remove(blockId);
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            ulong live = ComputeBlockLiveOut(block, liveIn, allLocalsMask, hasExceptionHandling);
            for (int i = block.Instructions.Count - 1; i >= 0; i--)
            {
                live = TransferLivenessBackward(block.Instructions[i], live, slotCount, allLocalsMask, flow, hasExceptionHandling);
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

        // If liveness did not converge within budget, skip rewriting conservatively.
        if (worklist.Count > 0)
            return (function, default);

        List<MutableBlock> mutableBlocks = ToMutableBlocks(function);
        int deadStores = 0;

        for (int bIdx = 0; bIdx < function.BasicBlocks.Count; bIdx++)
        {
            IrBasicBlock origBlock = function.BasicBlocks[bIdx];
            MutableBlock mb = mutableBlocks[bIdx];
            ulong live = ComputeBlockLiveOut(origBlock, liveIn, allLocalsMask, hasExceptionHandling);

            for (int i = origBlock.Instructions.Count - 1; i >= 0; i--)
            {
                IrInstruction ins = origBlock.Instructions[i];
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && isStore && slot >= 0 && slot < slotCount)
                {
                    ulong bit = 1UL << slot;
                    if ((live & bit) == 0)
                    {
                        mb.Instructions[i] = new IrInstruction(0, ins.Offset, OpCode.DROP) { SourceLocation = ins.SourceLocation };
                        deadStores++;
                    }
                    live &= ~bit;
                    continue;
                }

                live = TransferLivenessBackward(ins, live, slotCount, allLocalsMask, flow, hasExceptionHandling);
            }
        }

        if (deadStores == 0)
            return (function, default);

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: 0,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: deadStores,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        return (RebuildFunction(function, mutableBlocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    internal static bool HasExceptionHandling(IrFunction function)
    {
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            if (block.IsCatchHandlerEntry || block.IsFinallyHandlerEntry)
                return true;
            foreach (IrInstruction ins in block.Instructions)
            {
                if (IrOpStackEffect.IsTry(ins.OpCode) ||
                    ins.OpCode is OpCode.ENDTRY or OpCode.ENDTRY_L or OpCode.ENDFINALLY)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static ulong ComputeBlockLiveOut(
        IrBasicBlock block,
        Dictionary<int, ulong> liveIn,
        ulong allLocalsMask,
        bool hasExceptionHandling = true)
    {
        if (block.OutgoingEdges.Count == 0)
        {
            if (block.Terminator.OpCode == OpCode.RET)
                return 0UL;
            if (!hasExceptionHandling && block.Terminator.OpCode is OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG)
                return 0UL;
            return allLocalsMask;
        }

        ulong live = 0UL;
        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
        {
            if (edge.Kind is IrEdgeKind.TryCatch or IrEdgeKind.TryFinally or IrEdgeKind.EndTryResume)
                return allLocalsMask;
            if (liveIn.TryGetValue(edge.TargetBlockId, out ulong targetLive))
                live |= targetLive;
        }
        return live;
    }

    internal static ulong TransferLivenessBackward(
        IrInstruction ins,
        ulong live,
        int slotCount,
        ulong allLocalsMask,
        IrFunctionDataFlow flow,
        bool hasExceptionHandling = true)
    {
        if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot))
        {
            if (kind == IrSlotKind.Local && slot >= 0 && slot < slotCount)
            {
                ulong bit = 1UL << slot;
                return isStore ? (live & ~bit) : (live | bit);
            }
            return live;
        }

        // Without local try/catch/finally handlers in this function, NeoVM local slots are strictly
        // frame-private and any uncaught fault or exception unwinds out of the frame without reading locals.
        if (!hasExceptionHandling)
            return live;

        if (IsLivenessPreservingNonFaulting(ins, flow))
            return live;

        // Inside a function with exception handlers, conservatively treat calls, throws, aborts,
        // asserts, exception barriers, and potentially-faulting instructions as observing all local slots.
        return allLocalsMask;
    }

    private static bool IsLivenessPreservingNonFaulting(IrInstruction ins, IrFunctionDataFlow flow)
    {
        OpCode op = ins.OpCode;
        if (op is OpCode.NOP or OpCode.RET or OpCode.INITSLOT or
            OpCode.JMP or OpCode.JMP_L or
            OpCode.DUP or OpCode.DROP or OpCode.SWAP or OpCode.OVER or OpCode.NIP or
            OpCode.ROT or OpCode.TUCK or OpCode.REVERSE3 or OpCode.REVERSE4 or
            OpCode.ISNULL)
        {
            return true;
        }

        if (IrOpStackEffect.IsPureSinglePushProducer(op))
            return true;

        if (IrOpStackEffect.IsSinglePredicateBranch(op) || op == OpCode.NOT)
        {
            return flow.GetConsumedValues(ins) is [{ Kind: var k }] && IsNonFaultingBooleanKind(k);
        }

        if (IrOpStackEffect.IsRelationalBranch(op))
        {
            return flow.GetConsumedValues(ins) is [{ Kind: var lk }, { Kind: var rk }] &&
                IsNonFaultingIntegerKind(lk) && IsNonFaultingIntegerKind(rk);
        }

        return false;
    }

    private static int[] CountLocalReads(IrFunction function)
    {
        int count = Math.Max(0, function.LocalSlotCount);
        int[] reads = new int[count];
        if (count == 0)
            return reads;

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction ins in block.Instructions)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && !isStore && slot >= 0 && slot < count)
                {
                    reads[slot]++;
                }
            }
        }
        return reads;
    }

    private static bool TryFuseComparisonBranch(
        IrInstruction prev,
        OpCode branchOp,
        IrFunctionDataFlow flow,
        bool prevIsOriginal,
        out OpCode fused)
    {
        bool jumpIfTrue = branchOp is OpCode.JMPIF or OpCode.JMPIF_L;
        bool isLong = branchOp is OpCode.JMPIF_L or OpCode.JMPIFNOT_L;

        if (prev.OpCode is OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL)
        {
            bool eq = (prev.OpCode == OpCode.NUMEQUAL) == jumpIfTrue;
            fused = eq ? (isLong ? OpCode.JMPEQ_L : OpCode.JMPEQ) : (isLong ? OpCode.JMPNE_L : OpCode.JMPNE);
            return true;
        }

        // LT/LE/GT/GE return false on Null whereas JMPLT/JMPLE/JMPGT/JMPGE fault on Null,
        // so fuse them only when Stack-SSA proves both inputs are non-null Integer/Boolean.
        if (prevIsOriginal && prev.OpCode is OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE)
        {
            var consumed = flow.GetConsumedValues(prev);
            if (consumed is [{ Kind: var lk }, { Kind: var rk }] &&
                IsNonFaultingIntegerKind(lk) && IsNonFaultingIntegerKind(rk))
            {
                fused = (prev.OpCode, jumpIfTrue, isLong) switch
                {
                    (OpCode.LT, true, false) or (OpCode.GE, false, false) => OpCode.JMPLT,
                    (OpCode.LT, true, true) or (OpCode.GE, false, true) => OpCode.JMPLT_L,
                    (OpCode.LE, true, false) or (OpCode.GT, false, false) => OpCode.JMPLE,
                    (OpCode.LE, true, true) or (OpCode.GT, false, true) => OpCode.JMPLE_L,
                    (OpCode.GT, true, false) or (OpCode.LE, false, false) => OpCode.JMPGT,
                    (OpCode.GT, true, true) or (OpCode.LE, false, true) => OpCode.JMPGT_L,
                    (OpCode.GE, true, false) or (OpCode.LT, false, false) => OpCode.JMPGE,
                    _ => OpCode.JMPGE_L,
                };
                return true;
            }
        }

        fused = OpCode.NOP;
        return false;
    }

    private static bool CanDropPureProducer(OpCode opCode)
        => opCode is OpCode.DUP or OpCode.OVER || IrOpStackEffect.IsPureSinglePushProducer(opCode);

    private static bool IsReorderablePurePush(OpCode opCode)
        => opCode != OpCode.DEPTH && IrOpStackEffect.IsPureSinglePushProducer(opCode);

    private static bool TryGetConstantBoolean(IrInstruction instruction, out bool value)
    {
        if (instruction.OpCode == OpCode.PUSHT)
        {
            value = true;
            return true;
        }
        if (instruction.OpCode is OpCode.PUSHF or OpCode.PUSHNULL)
        {
            value = false;
            return true;
        }
        if (IrOpStackEffect.TryDecodePushInteger(instruction.OpCode, instruction.Operand.Span, out BigInteger intVal))
        {
            value = intVal != BigInteger.Zero;
            return true;
        }
        value = false;
        return false;
    }

    private static bool LooksLikeDepthRestoreHeader(MutableBlock block)
    {
        IrInstruction[] nonNop = block.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        return nonNop.Length == 3 &&
               nonNop[0].OpCode == OpCode.DEPTH &&
               nonNop[2].OpCode is OpCode.JMPLE or OpCode.JMPLE_L;
    }

    internal static List<MutableBlock> ToMutableBlocks(IrFunction function)
    {
        List<MutableBlock> result = new(function.BasicBlocks.Count);
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            MutableBlock mb = new()
            {
                Id = block.Id,
                Instructions = [.. block.Instructions],
                IsCatchEntry = block.IsCatchHandlerEntry,
                IsFinallyEntry = block.IsFinallyHandlerEntry,
            };

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                switch (edge.Kind)
                {
                    case IrEdgeKind.ConditionalTrue:
                    case IrEdgeKind.UnconditionalBranch:
                    case IrEdgeKind.TryCatch:
                    case IrEdgeKind.EndTryResume:
                        mb.PrimaryTargetBlockId = edge.TargetBlockId;
                        break;
                    case IrEdgeKind.TryFinally:
                        mb.SecondaryTargetBlockId = edge.TargetBlockId;
                        break;
                    case IrEdgeKind.ConditionalFalse:
                    case IrEdgeKind.FallThrough:
                        mb.FallThroughBlockId = edge.TargetBlockId;
                        break;
                }
            }

            result.Add(mb);
        }
        return result;
    }

    private static bool IsNonFaultingBooleanKind(IrValueKind kind) => kind is
        IrValueKind.Boolean or
        IrValueKind.Integer or
        IrValueKind.Null or
        IrValueKind.Array or
        IrValueKind.Struct or
        IrValueKind.Map or
        IrValueKind.Pointer or
        IrValueKind.InteropInterface;

    private static bool IsNonFaultingIntegerKind(IrValueKind kind) => kind is
        IrValueKind.Integer or
        IrValueKind.Boolean;

    private static bool IsNonFaultingSizeKind(IrValueKind kind) => kind is
        IrValueKind.Integer or
        IrValueKind.ByteString or
        IrValueKind.Buffer or
        IrValueKind.Array or
        IrValueKind.Struct or
        IrValueKind.Map;

    internal static void RemapTargetFunctions(
        List<IrFunction> functions,
        Dictionary<IrFunction, IrFunction> functionRemap)
    {
        foreach (IrFunction fn in functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction instruction in block.Instructions)
                {
                    if (instruction.TargetFunction is { } oldTarget &&
                        functionRemap.TryGetValue(oldTarget, out IrFunction? newTarget))
                    {
                        instruction.TargetFunction = newTarget;
                    }
                }
            }
        }
    }

    internal static IrFunction CloneFunction(IrFunction function, IrValueKind? overrideReturnValueKind = null)
    {
        List<IrBasicBlock> clonedBlocks = new(function.BasicBlocks.Count);
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            IrInstruction[] clonedInstructions = new IrInstruction[block.Instructions.Count];
            for (int i = 0; i < block.Instructions.Count; i++)
                clonedInstructions[i] = block.Instructions[i].CloneWith();

            IrBasicBlock clonedBlock = new(
                block.Id,
                block.StartOffset,
                block.EndOffset,
                clonedInstructions,
                block.IsEntryBlock)
            {
                IsCatchHandlerEntry = block.IsCatchHandlerEntry,
                IsFinallyHandlerEntry = block.IsFinallyHandlerEntry,
            };
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
                clonedBlock.AddEdge(edge);

            clonedBlocks.Add(clonedBlock);
        }

        return new IrFunction(
            function.Name,
            function.Kind,
            function.EntryOffset,
            function.HasInitSlot,
            function.LocalSlotCount,
            function.ParameterSlotCount,
            function.EntryStackDepth,
            function.ReturnsValue,
            function.ReturnType,
            clonedBlocks,
            function.Parameters,
            function.Locals,
            function.AbiName,
            function.IsExported,
            function.IsSafe)
        {
            SourceMethod = function.SourceMethod,
            ReturnValueKind = overrideReturnValueKind ?? function.ReturnValueKind,
            LocalSlotRemap = function.LocalSlotRemap,
        };
    }

    internal static IrFunction RebuildFunction(
        IrFunction template,
        List<MutableBlock> mutableBlocks,
        bool hasInitSlot,
        int localSlotCount,
        IReadOnlyList<IrSlotDescriptor> locals,
        IReadOnlyDictionary<byte, byte>? localSlotRemap = null)
    {
        // Assign contiguous new block IDs (0..N-1) and deterministic monotonic synthetic offsets.
        Dictionary<int, int> oldIdToNewId = [];
        int[] blockStartOffsets = new int[mutableBlocks.Count];
        int runningInstrCount = 0;

        for (int i = 0; i < mutableBlocks.Count; i++)
        {
            oldIdToNewId[mutableBlocks[i].Id] = i;
            blockStartOffsets[i] = template.EntryOffset + runningInstrCount * 8;
            runningInstrCount += Math.Max(1, mutableBlocks[i].Instructions.Count);
        }

        List<IrBasicBlock> newBlocks = new(mutableBlocks.Count);
        int globalIndex = 0;

        for (int i = 0; i < mutableBlocks.Count; i++)
        {
            MutableBlock mb = mutableBlocks[i];
            int blockBaseOffset = blockStartOffsets[i];
            List<IrInstruction> blockInstructions = new(mb.Instructions.Count);

            for (int j = 0; j < mb.Instructions.Count; j++)
            {
                IrInstruction src = mb.Instructions[j];
                int syntheticOffset = blockBaseOffset + j * 8;
                bool isTerminator = j == mb.Instructions.Count - 1;

                int? primaryOffset = src.BranchTargetOffset;
                int? secondaryOffset = src.SecondaryBranchTargetOffset;
                bool clearPrimary = false;
                bool clearSecondary = false;

                if (isTerminator && src.TargetFunction is null && !IrOpStackEffect.IsDirectCall(src.OpCode) && src.OpCode != OpCode.PUSHA)
                {
                    if (mb.PrimaryTargetBlockId is int pOld && oldIdToNewId.TryGetValue(pOld, out int pNew))
                        primaryOffset = blockStartOffsets[pNew];
                    else
                        clearPrimary = true;

                    if (mb.SecondaryTargetBlockId is int sOld && oldIdToNewId.TryGetValue(sOld, out int sNew))
                        secondaryOffset = blockStartOffsets[sNew];
                    else
                        clearSecondary = true;
                }

                blockInstructions.Add(src.CloneWith(
                    index: globalIndex++,
                    offset: syntheticOffset,
                    branchTargetOffset: primaryOffset,
                    clearBranchTarget: clearPrimary,
                    secondaryBranchTargetOffset: secondaryOffset,
                    clearSecondaryBranchTarget: clearSecondary));
            }

            IrBasicBlock created = new(
                id: i,
                startOffset: blockInstructions[0].Offset,
                endOffset: blockInstructions[^1].Offset,
                instructions: blockInstructions,
                isEntryBlock: i == 0)
            {
                IsCatchHandlerEntry = mb.IsCatchEntry,
                IsFinallyHandlerEntry = mb.IsFinallyEntry,
            };
            newBlocks.Add(created);
        }

        IrBuilder.WireBlockEdges(newBlocks);

        return new IrFunction(
            template.Name,
            template.Kind,
            template.EntryOffset,
            hasInitSlot,
            localSlotCount,
            template.ParameterSlotCount,
            template.EntryStackDepth,
            template.ReturnsValue,
            template.ReturnType,
            newBlocks,
            template.Parameters,
            locals,
            template.AbiName,
            template.IsExported,
            template.IsSafe)
        {
            SourceMethod = template.SourceMethod,
            ReturnValueKind = template.ReturnValueKind,
            LocalSlotRemap = localSlotRemap ?? template.LocalSlotRemap,
        };
    }

    private static LocationInformation? LocationOrNull(this IrInstruction instruction)
        => instruction.SourceLocation;
}
