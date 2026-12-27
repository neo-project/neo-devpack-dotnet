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

        long gasBefore = IrOpCodeCostModel.MeasureModule(module).GasPrice;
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
            (workingModule, IrOptimizationReport staticPropReport) = IrStaticFieldOptimizer.PropagateReadOnlyFields(workingModule);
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
            (workingModule, IrOptimizationReport inlineReport) = IrLeafInliner.InlineLeafFunctions(workingModule);
            totalReport += inlineReport;
            (workingModule, IrOptimizationReport multiInlineReport) = IrInliner.Inline(workingModule);
            totalReport += multiInlineReport;
            workingFunctions = workingModule.Functions;
        }

        // Pass 4: Interprocedural private-helper argument/return summaries (sound only when module roots are known).
        Dictionary<IrFunction, IrSlotValue[]>? seedArgsByFunction = null;
        if (hasExplicitRoots)
        {
            (workingModule, seedArgsByFunction) = IrInterproceduralSummary.Compute(workingModule);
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
                    (workingModule, IrOptimizationReport postDevirtLeaf) = IrLeafInliner.InlineLeafFunctions(workingModule);
                    totalReport += postDevirtLeaf;
                    (workingModule, IrOptimizationReport postDevirtMulti) = IrInliner.Inline(workingModule);
                    totalReport += postDevirtMulti;
                }
                workingFunctions = workingModule.Functions;
                if (hasExplicitRoots)
                {
                    (workingModule, seedArgsByFunction) = IrInterproceduralSummary.Compute(workingModule);
                    workingFunctions = workingModule.Functions;
                }
            }
        }

        HashSet<int>? readOnlyStaticSlots = hasExplicitRoots ? IrStaticFieldOptimizer.CollectReadOnlyStaticSlots(workingModule) : null;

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

        // Pass 4b: Re-run leaf inlining after per-function optimization so helpers that shrank to
        // 0 locals / single-block / within budget (e.g. after dead-store, INITSLOT, or CFG cleanup)
        // are inlined as well, then clean up callers that received inlined instructions.
        if (enableInlining)
        {
            (IrModule postLeafModule, IrOptimizationReport postLeafReport) =
                IrLeafInliner.InlineLeafFunctions(currentModule, out HashSet<IrFunction> modifiedCallers);
            if (postLeafReport.HasChanges)
            {
                totalReport += postLeafReport;
                IrCallGraph postLeafGraph = postLeafModule.BuildCallGraph();
                HashSet<IrFunction> postNoReturn = new(ReferenceEqualityComparer.Instance);
                foreach (IrFunction fn in postLeafModule.Functions)
                {
                    if (postLeafGraph.IsNoReturn(fn))
                        postNoReturn.Add(fn);
                }

                HashSet<int>? postReadOnlyStaticSlots = hasExplicitRoots
                    ? IrStaticFieldOptimizer.CollectReadOnlyStaticSlots(postLeafModule)
                    : null;

                Dictionary<IrFunction, IrFunction> postRemap = new(ReferenceEqualityComparer.Instance);
                List<IrFunction> cleanedFunctions = new(postLeafModule.Functions.Count);
                bool anyCleaned = false;
                int cleanupIterations = Math.Min(maxIterations, 2);

                foreach (IrFunction fn in postLeafModule.Functions)
                {
                    if (modifiedCallers.Contains(fn))
                    {
                        (IrFunction optCaller, IrOptimizationReport callerReport) = OptimizeFunctionCore(
                            fn,
                            cleanupIterations,
                            seedArguments: null,
                            postNoReturn,
                            fn.Kind == IrFunctionKind.StaticInitializer ? null : postReadOnlyStaticSlots);
                        cleanedFunctions.Add(optCaller);
                        postRemap[fn] = optCaller;
                        if (!ReferenceEquals(optCaller, fn))
                            anyCleaned = true;
                        totalReport += callerReport;
                    }
                    else
                    {
                        cleanedFunctions.Add(fn);
                        postRemap[fn] = fn;
                    }
                }

                if (anyCleaned)
                {
                    for (int i = 0; i < cleanedFunctions.Count; i++)
                    {
                        if (ReferenceEquals(cleanedFunctions[i], postLeafModule.Functions[i]))
                        {
                            IrFunction cloned = CloneFunction(cleanedFunctions[i]);
                            cleanedFunctions[i] = cloned;
                            postRemap[postLeafModule.Functions[i]] = cloned;
                        }
                    }

                    RemapTargetFunctions(cleanedFunctions, postRemap);
                    currentModule = new IrModule(
                        postLeafModule.ContractName,
                        postLeafModule.StaticSlotCount,
                        cleanedFunctions,
                        postLeafModule.StaticFields,
                        postLeafModule.MethodTokens)
                    {
                        StaticSlotRemap = postLeafModule.StaticSlotRemap,
                    };
                }
                else
                {
                    currentModule = postLeafModule;
                }
            }
        }

        // Pass 5: Cold-path outlining (LLVM MachineOutliner style) for repeated guard slow paths.
        {
            (currentModule, IrOptimizationReport outlineReport) = IrOutliner.OutlineColdRegions(currentModule);
            totalReport += outlineReport;
        }

        // Pass 6: Final interprocedural sweep in case inlining or constant branch folding eliminated the last call to a helper,
        // and prune any empty StaticInitializer ([RET]) left behind after INITSSLOT and INITSLOT removal.
        if (hasExplicitRoots)
        {
            IrCallGraph postGraph = currentModule.BuildCallGraph();
            List<IrFunction> surviving = postGraph.ReachableFunctions.ToList();
            int removedFunctions = postGraph.UnreachableFunctions.Count;
            int newStaticSlotCount = currentModule.StaticSlotCount;

            bool anyStaticAccessOutsideInit = surviving.Any(static f =>
                f.Kind != IrFunctionKind.StaticInitializer &&
                f.BasicBlocks.Any(static b => b.Instructions.Any(static ins =>
                    IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var k, out _, out _) &&
                    k == IrSlotKind.Static)));

            if (!anyStaticAccessOutsideInit)
            {
                int emptyInitIdx = surviving.FindIndex(f =>
                    f.Kind == IrFunctionKind.StaticInitializer &&
                    postGraph.CallersOf(f).Count == 0 &&
                    !postGraph.IsAddressTaken(f) &&
                    f.BasicBlocks.Count == 1 &&
                    f.BasicBlocks[0].Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray() is [{ OpCode: OpCode.RET }]);
                if (emptyInitIdx >= 0)
                {
                    surviving.RemoveAt(emptyInitIdx);
                    removedFunctions++;
                    newStaticSlotCount = 0;
                }
            }

            if (removedFunctions > 0)
            {
                totalReport += new IrOptimizationReport(removedFunctions, 0, 0, 0, 0, 0, 0, 0, 0);
                currentModule = new IrModule(
                    currentModule.ContractName,
                    newStaticSlotCount,
                    surviving,
                    newStaticSlotCount == 0 ? [] : currentModule.StaticFields,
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
            return (module, new IrOptimizationReport(
                0, 0, 0, 0, 0, 0, 0, 0, 0,
                RolledBackOnVerificationFailure: true,
                OpcodeGasBefore: gasBefore,
                OpcodeGasAfter: gasBefore));
        }

        long gasAfter = IrOpCodeCostModel.MeasureModule(currentModule).GasPrice;
        return (currentModule, totalReport with { OpcodeGasBefore = gasBefore, OpcodeGasAfter = gasAfter });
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
            int baselineStaticSlots = InferStaticSlotCount(function);
            if (IrStackVerifier.Verify(optimized, baselineStaticSlots).Count > 0)
                return (function, new IrOptimizationReport(0, 0, 0, 0, 0, 0, 0, 0, 0, RolledBackOnVerificationFailure: true));
        }

        return (optimized, report);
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

            (current, IrOptimizationReport peepReport) = IrPeepholeOptimizer.OptimizeBlockInstructions(current, GetFlow);
            iterReport += peepReport;

            (current, IrOptimizationReport priceReport) = IrPriceGuidedRewriter.RewriteCheapest(current, GetFlow);
            iterReport += priceReport;
            if (priceReport.HasChanges)
            {
                (current, IrOptimizationReport postPricePeep) = IrPeepholeOptimizer.OptimizeBlockInstructions(current, GetFlow);
                iterReport += postPricePeep;
            }

            IrDominatorTree domTree = IrDominatorTree.Build(current);
            IrLoopInfo loopInfo = IrLoopInfo.Build(current, domTree);
            (current, IrOptimizationReport gvnReport) = IrGvn.Run(current, GetFlow(current), domTree, loopInfo, readOnlyStaticSlots);
            iterReport += gvnReport;

            (current, IrOptimizationReport cfgReport) = IrControlFlowSimplifier.SimplifyControlFlow(current, GetFlow, noReturnFunctions);
            iterReport += cfgReport;

            (current, IrOptimizationReport tailReport) = IrTailMerger.Merge(current, GetFlow(current));
            iterReport += tailReport;

            (current, IrOptimizationReport deadStoreReport) = IrDeadStoreEliminator.EliminateDeadLocalStores(current, GetFlow);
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

    private static int InferStaticSlotCount(IrFunction function)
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

    internal static bool IsNonFaultingBooleanKind(IrValueKind kind) => kind is
        IrValueKind.Boolean or
        IrValueKind.Integer or
        IrValueKind.Null or
        IrValueKind.Array or
        IrValueKind.Struct or
        IrValueKind.Map or
        IrValueKind.Pointer or
        IrValueKind.InteropInterface;

    internal static bool IsNonFaultingIntegerKind(IrValueKind kind) => kind is
        IrValueKind.Integer or
        IrValueKind.Boolean;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="value"/> is statically guaranteed non-null
    /// and convertible via NeoVM <c>GetInteger()</c> without faulting (either <c>Integer</c>/<c>Boolean</c>,
    /// or an <c>Unknown</c> value that already succeeded a numeric check and carries a proven <see cref="IrIntRange"/>).
    /// </summary>
    internal static bool IsNonFaultingNumeric(IrStackValue value)
        => IsNonFaultingIntegerKind(value.Kind) || value.IntRange.HasValue;

    internal static bool IsNonFaultingSizeKind(IrValueKind kind) => kind is
        IrValueKind.Integer or
        IrValueKind.ByteString or
        IrValueKind.Buffer or
        IrValueKind.Array or
        IrValueKind.Struct or
        IrValueKind.Map;

    internal static bool CanEqualNullWithoutFault(IrStackValue leftOperand) => leftOperand.Kind switch
    {
        IrValueKind.Null or
        IrValueKind.Boolean or
        IrValueKind.Integer or
        IrValueKind.Array or
        IrValueKind.Struct or
        IrValueKind.Map or
        IrValueKind.Buffer or
        IrValueKind.Pointer or
        IrValueKind.InteropInterface => true,
        IrValueKind.ByteString => leftOperand.ByteStringConstant is { } bs &&
            bs.Bytes.Length <= (int)ExecutionEngineLimits.Default.MaxComparableSize,
        _ => false,
    };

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
        // Materialize an explicit JMP_L whenever a non-branching block's logical FallThroughBlockId
        // is no longer physically adjacent, preventing silent control-flow corruption.
        for (int i = 0; i < mutableBlocks.Count; i++)
        {
            MutableBlock mb = mutableBlocks[i];
            if (mb.FallThroughBlockId is int ftId &&
                (i + 1 >= mutableBlocks.Count || mutableBlocks[i + 1].Id != ftId) &&
                mb.Instructions.Count > 0 &&
                !IrOpStackEffect.TerminatesFallThrough(mb.Instructions[^1].OpCode) &&
                !IrOpStackEffect.IsConditionalBranch(mb.Instructions[^1].OpCode) &&
                !IrOpStackEffect.IsTry(mb.Instructions[^1].OpCode))
            {
                IrInstruction anchor = mb.Instructions[^1];
                mb.Instructions.Add(new IrInstruction(0, anchor.Offset, OpCode.JMP_L, branchTargetOffset: 0)
                {
                    SourceLocation = anchor.SourceLocation,
                });
                mb.PrimaryTargetBlockId = ftId;
                mb.FallThroughBlockId = null;
            }
        }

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

                if (isTerminator && src.TargetFunction is { } targetFn && IrOpStackEffect.IsUnconditionalBranch(src.OpCode))
                {
                    primaryOffset = targetFn.EntryOffset;
                    clearSecondary = true;
                }
                else if (isTerminator && src.TargetFunction is null && !IrOpStackEffect.IsDirectCall(src.OpCode) && src.OpCode != OpCode.PUSHA)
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

    internal static LocationInformation? LocationOrNull(this IrInstruction instruction)
        => instruction.SourceLocation;
}
