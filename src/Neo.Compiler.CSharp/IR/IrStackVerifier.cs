// Copyright (C) 2015-2026 The Neo Project.
//
// IrStackVerifier.cs file belongs to the neo project and is free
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
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Abstract evaluation-stack height, constant-count, exception-scope, and slot-bounds verifier over <see cref="IrModule"/> CFGs.
/// </summary>
public static class IrStackVerifier
{
    private readonly struct StackState
    {
        public StackState(
            int depth,
            bool isLowerBound,
            ImmutableArray<BigInteger?> values,
            ImmutableStack<int?> activeFinallyIds,
            ImmutableDictionary<int, int> savedDepths,
            int? topSavedDepth = null)
        {
            Depth = depth;
            IsLowerBound = isLowerBound;
            Values = values;
            ActiveFinallyIds = activeFinallyIds;
            SavedDepths = savedDepths;
            TopSavedDepth = topSavedDepth;
        }

        public int Depth { get; }
        public bool IsLowerBound { get; }
        public ImmutableArray<BigInteger?> Values { get; }
        public ImmutableStack<int?> ActiveFinallyIds { get; }
        public ImmutableDictionary<int, int> SavedDepths { get; }
        public int? TopSavedDepth { get; }

        public static StackState Exact(
            int depth,
            ImmutableStack<int?>? activeFinallyIds = null,
            ImmutableDictionary<int, int>? savedDepths = null)
        {
            var builder = ImmutableArray.CreateBuilder<BigInteger?>(depth);
            for (int i = 0; i < depth; i++)
                builder.Add(null);
            return new StackState(
                depth,
                isLowerBound: false,
                builder.MoveToImmutable(),
                activeFinallyIds ?? ImmutableStack<int?>.Empty,
                savedDepths ?? ImmutableDictionary<int, int>.Empty);
        }

        public static StackState AtLeast(
            int minDepth,
            ImmutableStack<int?>? activeFinallyIds = null,
            ImmutableDictionary<int, int>? savedDepths = null)
            => new(
                Math.Max(0, minDepth),
                isLowerBound: true,
                ImmutableArray<BigInteger?>.Empty,
                activeFinallyIds ?? ImmutableStack<int?>.Empty,
                savedDepths ?? ImmutableDictionary<int, int>.Empty);

        public StackState WithFinallyStack(ImmutableStack<int?> finallyIds)
            => new(Depth, IsLowerBound, Values, finallyIds, SavedDepths, TopSavedDepth);

        public StackState WithSavedDepths(ImmutableDictionary<int, int> savedDepths)
            => new(Depth, IsLowerBound, Values, ActiveFinallyIds, savedDepths, TopSavedDepth);

        public BigInteger? PeekConstant(int distanceFromTop = 0)
        {
            if (IsLowerBound) return null;
            int idx = Values.Length - 1 - distanceFromTop;
            return idx >= 0 && idx < Values.Length ? Values[idx] : null;
        }

        public StackState PopAndPush(int popCount, int pushCount, BigInteger? pushedConstant = null, int? pushedSavedDepth = null)
        {
            if (IsLowerBound)
            {
                int nextMinDepth = Math.Max(0, Depth - popCount) + pushCount;
                return new StackState(nextMinDepth, isLowerBound: true, ImmutableArray<BigInteger?>.Empty, ActiveFinallyIds, SavedDepths);
            }

            int kept = Values.Length - popCount;
            var builder = ImmutableArray.CreateBuilder<BigInteger?>(kept + pushCount);
            for (int i = 0; i < kept; i++)
                builder.Add(Values[i]);
            for (int i = 0; i < pushCount; i++)
                builder.Add(i == pushCount - 1 ? pushedConstant : null);

            return new StackState(
                Depth - popCount + pushCount,
                isLowerBound: false,
                builder.MoveToImmutable(),
                ActiveFinallyIds,
                SavedDepths,
                pushCount > 0 ? pushedSavedDepth : null);
        }

        public StackState WithPermutedValues(ImmutableArray<BigInteger?> newValues)
            => new(newValues.Length, isLowerBound: false, newValues, ActiveFinallyIds, SavedDepths);
    }

    public static IReadOnlyList<IrVerificationDiagnostic> Verify(IrModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        List<IrVerificationDiagnostic> diagnostics = [];
        foreach (IrFunction function in module.Functions)
        {
            VerifyFunction(module, function, diagnostics);
        }
        return diagnostics;
    }

    public static IReadOnlyList<IrVerificationDiagnostic> Verify(IrFunction function, int staticSlotCount = 0)
    {
        ArgumentNullException.ThrowIfNull(function);
        IrModule singleModule = new("SingleFunctionModule", staticSlotCount, [function]);
        return Verify(singleModule);
    }

    private static void VerifyFunction(IrModule module, IrFunction function, List<IrVerificationDiagnostic> diagnostics)
    {
        // Step 1: Verify slot bounds across all blocks.
        int effectiveStaticSlots = module.StaticSlotCount;
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction instruction in block.Instructions)
            {
                if (instruction.OpCode == OpCode.INITSSLOT && instruction.Operand.Length >= 1)
                {
                    effectiveStaticSlots = Math.Max(effectiveStaticSlots, instruction.Operand.Span[0]);
                }
            }
        }

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction instruction in block.Instructions)
            {
                ValidateSlotBounds(function, block, instruction, effectiveStaticSlots, diagnostics);
            }
        }

        // Step 2: Verify finally subgraphs from relative stack depth 0 using fixed-point completion
        // analysis so arbitrarily nested try/finally blocks resolve independent of block ID ordering.
        ImmutableDictionary<int, int> entrySavedDepths = ExtractEntrySavedDepths(function);
        List<IrBasicBlock> finallyEntries = function.BasicBlocks.Where(static b => b.IsFinallyHandlerEntry).ToList();
        Dictionary<int, bool> finallyCompletesNormally = [];
        foreach (IrBasicBlock entry in finallyEntries)
            finallyCompletesNormally[entry.Id] = false;

        if (finallyEntries.Count > 0)
        {
            List<IrVerificationDiagnostic> scratchDiagnostics = [];
            for (int pass = 0; pass <= finallyEntries.Count; pass++)
            {
                bool changed = false;
                foreach (IrBasicBlock entry in finallyEntries)
                {
                    if (finallyCompletesNormally[entry.Id])
                        continue;

                    scratchDiagnostics.Clear();
                    if (VerifyFinallyRegion(function, entry, entrySavedDepths, finallyCompletesNormally, scratchDiagnostics))
                    {
                        finallyCompletesNormally[entry.Id] = true;
                        changed = true;
                    }
                }
                if (!changed)
                    break;
            }

            foreach (IrBasicBlock entry in finallyEntries)
            {
                VerifyFinallyRegion(function, entry, entrySavedDepths, finallyCompletesNormally, diagnostics);
            }
        }

        // Step 3: Forward abstract interpretation from function entry across normal, conditional, and exception edges.
        Dictionary<int, StackState> entryStates = [];
        Queue<int> worklist = new();
        HashSet<int> verifiedRestoreDropBlocks = [];

        entryStates[function.EntryBlock.Id] = StackState.Exact(function.EntryStackDepth);
        worklist.Enqueue(function.EntryBlock.Id);

        while (worklist.TryDequeue(out int blockId))
        {
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            StackState state = entryStates[blockId];

            if (TryMatchDepthRestoreLoop(function, block, state.SavedDepths, out int restoredDepth, out int resumeBlockId, out int dropBlockId))
            {
                verifiedRestoreDropBlocks.Add(dropBlockId);
                if (!state.IsLowerBound && state.Depth < restoredDepth)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        block.StartOffset,
                        block.Instructions[0].OpCode,
                        $"Stack depth {state.Depth} is below saved depth {restoredDepth} in stack-restoration loop."));
                    continue;
                }

                PropagateEdge(
                    function,
                    block,
                    block.Terminator,
                    resumeBlockId,
                    StackState.Exact(restoredDepth, state.ActiveFinallyIds, state.SavedDepths),
                    entryStates,
                    worklist,
                    diagnostics);
                continue;
            }

            if (verifiedRestoreDropBlocks.Contains(blockId))
                continue;

            if (!ExecuteBlock(function, block, ref state, isFinallyRelativePass: false, diagnostics))
                continue;

            IrInstruction term = block.Terminator;
            if (term.OpCode == OpCode.RET)
            {
                int expectedReturnDepth = function.ReturnsValue ? 1 : 0;
                if ((!state.IsLowerBound && state.Depth != expectedReturnDepth) ||
                    (state.IsLowerBound && state.Depth > expectedReturnDepth))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        term.Offset,
                        term.OpCode,
                        $"Expected evaluation stack depth {expectedReturnDepth} at RET, but found {foundDesc}."));
                }
                continue;
            }

            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is { } tailTarget &&
                block.OutgoingEdges.Count == 0)
            {
                if ((!state.IsLowerBound && state.Depth != tailTarget.EntryStackDepth) ||
                    (state.IsLowerBound && state.Depth > tailTarget.EntryStackDepth))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        term.Offset,
                        term.OpCode,
                        $"Expected evaluation stack depth {tailTarget.EntryStackDepth} for tail jump to '{tailTarget.Name}', but found {foundDesc}."));
                }
                continue;
            }

            DispatchBlockOutgoingEdges(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics);
        }
    }

    private static ImmutableDictionary<int, int> ExtractEntrySavedDepths(IrFunction function)
    {
        ImmutableDictionary<int, int>.Builder savedDepths = ImmutableDictionary.CreateBuilder<int, int>();
        int depth = function.EntryStackDepth;
        int? topSavedDepth = null;

        foreach (IrInstruction instruction in function.EntryBlock.Instructions)
        {
            OpCode op = instruction.OpCode;
            if (op == OpCode.INITSLOT)
            {
                depth = 0;
                topSavedDepth = null;
                continue;
            }

            if (op == OpCode.DEPTH)
            {
                topSavedDepth = depth;
                depth++;
                continue;
            }

            if (IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var kind, out bool isStore, out int slotIdx) &&
                kind == IrSlotKind.Local && isStore)
            {
                if (depth < 1)
                    break;
                if (topSavedDepth is int sd)
                    savedDepths[slotIdx] = sd;
                else
                    savedDepths.Remove(slotIdx);
                depth--;
                topSavedDepth = null;
                continue;
            }

            topSavedDepth = null;
            if (IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect effect) && !effect.IsDynamic)
            {
                if (effect.ClearsStack)
                {
                    depth = 0;
                    continue;
                }
                if (depth < effect.PopCount)
                    break;
                depth = depth - effect.PopCount + effect.PushCount;
                continue;
            }

            break;
        }

        return savedDepths.ToImmutable();
    }

    private static bool VerifyFinallyRegion(
        IrFunction function,
        IrBasicBlock finallyEntry,
        ImmutableDictionary<int, int> entrySavedDepths,
        Dictionary<int, bool> finallyCompletesNormally,
        List<IrVerificationDiagnostic> diagnostics)
    {
        Dictionary<int, StackState> entryStates = new()
        {
            [finallyEntry.Id] = StackState.Exact(0, savedDepths: entrySavedDepths),
        };
        HashSet<int> verifiedRestoreDropBlocks = [];
        Queue<int> worklist = new();
        worklist.Enqueue(finallyEntry.Id);
        bool reachedEndFinally = false;

        while (worklist.TryDequeue(out int blockId))
        {
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            StackState state = entryStates[blockId];

            if (TryMatchDepthRestoreLoop(function, block, state.SavedDepths, out int restoredDepth, out int resumeBlockId, out int dropBlockId))
            {
                verifiedRestoreDropBlocks.Add(dropBlockId);
                if (!state.IsLowerBound && state.Depth < restoredDepth)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        block.StartOffset,
                        block.Instructions[0].OpCode,
                        $"Stack depth {state.Depth} is below saved depth {restoredDepth} in stack-restoration loop."));
                    continue;
                }

                PropagateEdge(
                    function,
                    block,
                    block.Terminator,
                    resumeBlockId,
                    StackState.Exact(restoredDepth, state.ActiveFinallyIds, state.SavedDepths),
                    entryStates,
                    worklist,
                    diagnostics);
                continue;
            }

            if (verifiedRestoreDropBlocks.Contains(blockId))
                continue;

            if (!ExecuteBlock(function, block, ref state, isFinallyRelativePass: true, diagnostics))
                continue;

            IrInstruction term = block.Terminator;
            if (term.OpCode == OpCode.ENDFINALLY)
            {
                reachedEndFinally = true;
                if ((!state.IsLowerBound && state.Depth != 0) ||
                    (state.IsLowerBound && state.Depth > 0))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        term.Offset,
                        term.OpCode,
                        $"Expected net evaluation stack delta 0 at ENDFINALLY, but found {foundDesc}."));
                }
                continue;
            }

            DispatchBlockOutgoingEdges(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics);
        }

        return reachedEndFinally;
    }

    private static void DispatchBlockOutgoingEdges(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction term,
        StackState state,
        Dictionary<int, bool> finallyCompletesNormally,
        Dictionary<int, StackState> entryStates,
        Queue<int> worklist,
        List<IrVerificationDiagnostic> diagnostics)
    {
        if (IrOpStackEffect.IsTry(term.OpCode))
        {
            int? finallyId = null;
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind == IrEdgeKind.TryFinally)
                {
                    finallyId = edge.TargetBlockId;
                    break;
                }
            }

            ImmutableStack<int?> nestedFinallyIds = state.ActiveFinallyIds.Push(finallyId);
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                switch (edge.Kind)
                {
                    case IrEdgeKind.TryFinally:
                        break;
                    case IrEdgeKind.TryCatch:
                        PropagateEdge(
                            function,
                            block,
                            term,
                            edge.TargetBlockId,
                            StackState.AtLeast(state.Depth + 1, nestedFinallyIds, state.SavedDepths),
                            entryStates,
                            worklist,
                            diagnostics);
                        break;
                    default:
                        PropagateEdge(
                            function,
                            block,
                            term,
                            edge.TargetBlockId,
                            state.WithFinallyStack(nestedFinallyIds),
                            entryStates,
                            worklist,
                            diagnostics);
                        break;
                }
            }
            return;
        }

        if (IrOpStackEffect.IsEndTry(term.OpCode))
        {
            if (state.ActiveFinallyIds.IsEmpty)
            {
                diagnostics.Add(new IrVerificationDiagnostic(
                    function.Name,
                    block.Id,
                    term.Offset,
                    term.OpCode,
                    "ENDTRY encountered with an empty exception-handler stack."));
                return;
            }

            ImmutableStack<int?> afterEndTry = state.ActiveFinallyIds.Pop(out int? exitedFinallyId);

            if (exitedFinallyId is int fid && finallyCompletesNormally.TryGetValue(fid, out bool canComplete) && !canComplete)
            {
                // The associated finally handler unconditionally throws or aborts, so ENDTRY never resumes at endPointer.
                return;
            }

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind == IrEdgeKind.EndTryResume)
                {
                    PropagateEdge(function, block, term, edge.TargetBlockId, state.WithFinallyStack(afterEndTry), entryStates, worklist, diagnostics);
                }
            }
            return;
        }

        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
        {
            if (edge.Kind == IrEdgeKind.TryFinally)
                continue;

            PropagateEdge(function, block, term, edge.TargetBlockId, state, entryStates, worklist, diagnostics);
        }
    }

    private static bool ExecuteBlock(
        IrFunction function,
        IrBasicBlock block,
        ref StackState state,
        bool isFinallyRelativePass,
        List<IrVerificationDiagnostic> diagnostics)
    {
        foreach (IrInstruction instruction in block.Instructions)
        {
            OpCode op = instruction.OpCode;

            if (op == OpCode.INITSLOT)
            {
                if (instruction.Operand.Length < 2)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(function.Name, block.Id, instruction.Offset, op, "Malformed INITSLOT operand."));
                    return false;
                }

                int paramCount = instruction.Operand.Span[1];
                if ((!state.IsLowerBound && state.Depth != paramCount) ||
                    (state.IsLowerBound && state.Depth > paramCount))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        instruction.Offset,
                        op,
                        $"INITSLOT expects {paramCount} argument item(s) on entry stack, but found {foundDesc}."));
                    return false;
                }

                state = StackState.Exact(0, state.ActiveFinallyIds, state.SavedDepths);
                continue;
            }

            if (op == OpCode.DEPTH)
            {
                // Inside a finally handler, runtime DEPTH includes outer caller stack items,
                // so never fold DEPTH to a constant there; still record relative saved depth for restore loops.
                int? constDepth = !isFinallyRelativePass && !state.IsLowerBound ? state.Depth : null;
                int? savedDepth = state.IsLowerBound ? null : state.Depth;
                state = state.PopAndPush(0, 1, pushedConstant: constDepth, pushedSavedDepth: savedDepth);
                continue;
            }

            if (IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var slotKind, out bool isStore, out int slotIdx) &&
                slotKind == IrSlotKind.Local && isStore)
            {
                if (!state.IsLowerBound && state.Depth < 1)
                {
                    ReportUnderflow(function, block, instruction, 1, state.Depth, isFinallyRelativePass, diagnostics);
                    return false;
                }

                ImmutableDictionary<int, int> nextSavedDepths = state.TopSavedDepth is int savedDepth
                    ? state.SavedDepths.SetItem(slotIdx, savedDepth)
                    : state.SavedDepths.Remove(slotIdx);

                state = state.WithSavedDepths(nextSavedDepths).PopAndPush(1, 0);
                continue;
            }

            if (IrOpStackEffect.TryDecodePushInteger(op, instruction.Operand.Span, out BigInteger pushedInt))
            {
                state = state.PopAndPush(0, 1, pushedConstant: pushedInt);
                continue;
            }

            // Exact constant-preserving stack permutations and constant arithmetic
            if (!state.IsLowerBound && TryExecuteExactPermutationOrArithmetic(function, block, instruction, ref state, isFinallyRelativePass, diagnostics, out bool faulted))
            {
                if (faulted)
                    return false;
                continue;
            }

            if (!TryResolveDynamicOrStaticEffect(function, block, instruction, state, isFinallyRelativePass, out IrStackEffect effect, out int? lowerBoundDepth, out bool clearConstants, diagnostics))
                return false;

            if (effect.ClearsStack)
            {
                state = StackState.Exact(0, state.ActiveFinallyIds, state.SavedDepths);
                continue;
            }

            if (!state.IsLowerBound && state.Depth < effect.PopCount)
            {
                ReportUnderflow(function, block, instruction, effect.PopCount, state.Depth, isFinallyRelativePass, diagnostics);
                return false;
            }

            if (lowerBoundDepth is int minDepth)
            {
                state = StackState.AtLeast(minDepth, state.ActiveFinallyIds, state.SavedDepths);
            }
            else if (clearConstants && !state.IsLowerBound)
            {
                state = StackState.Exact(state.Depth - effect.PopCount + effect.PushCount, state.ActiveFinallyIds, state.SavedDepths);
            }
            else
            {
                state = state.PopAndPush(effect.PopCount, effect.PushCount);
            }
        }

        return true;
    }

    private static BigInteger? CheckedNeoVmInteger(BigInteger value)
        => IrOpStackEffect.FitsNeoVmInteger(value) ? value : null;

    private static bool TryExecuteExactPermutationOrArithmetic(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        ref StackState state,
        bool isFinallyRelativePass,
        List<IrVerificationDiagnostic> diagnostics,
        out bool faulted)
    {
        faulted = false;
        OpCode op = instruction.OpCode;
        var vals = state.Values;

        switch (op)
        {
            case OpCode.DUP:
                if (state.Depth < 1) { ReportUnderflow(function, block, instruction, 1, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                state = state.PopAndPush(0, 1, pushedConstant: vals[^1]);
                return true;

            case OpCode.OVER:
                if (state.Depth < 2) { ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                state = state.PopAndPush(0, 1, pushedConstant: vals[^2]);
                return true;

            case OpCode.SWAP:
                if (state.Depth < 2) { ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                {
                    var b = vals.ToBuilder();
                    (b[^2], b[^1]) = (b[^1], b[^2]);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.TUCK:
                if (state.Depth < 2) { ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                {
                    var b = vals.ToBuilder();
                    BigInteger? top = b[^1];
                    b.Insert(b.Count - 2, top);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.NIP:
                if (state.Depth < 2) { ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                {
                    var b = vals.ToBuilder();
                    b.RemoveAt(b.Count - 2);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.ROT:
                if (state.Depth < 3) { ReportUnderflow(function, block, instruction, 3, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                {
                    var b = vals.ToBuilder();
                    BigInteger? third = b[^3];
                    b.RemoveAt(b.Count - 3);
                    b.Add(third);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.REVERSE3:
                if (state.Depth < 3) { ReportUnderflow(function, block, instruction, 3, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                {
                    var b = vals.ToBuilder();
                    (b[^3], b[^1]) = (b[^1], b[^3]);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.REVERSE4:
                if (state.Depth < 4) { ReportUnderflow(function, block, instruction, 4, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                {
                    var b = vals.ToBuilder();
                    (b[^4], b[^1]) = (b[^1], b[^4]);
                    (b[^3], b[^2]) = (b[^2], b[^3]);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.PICK when state.Depth >= 1 && vals[^1] is { } pickIdx:
                {
                    if (pickIdx < 0 || pickIdx > int.MaxValue - 2)
                    {
                        diagnostics.Add(new IrVerificationDiagnostic(
                            function.Name,
                            block.Id,
                            instruction.Offset,
                            op,
                            $"Invalid stack index {pickIdx} for {op}."));
                        faulted = true;
                        return true;
                    }
                    int n = (int)pickIdx;
                    if (state.Depth < n + 2)
                    {
                        ReportUnderflow(function, block, instruction, n + 2, state.Depth, isFinallyRelativePass, diagnostics);
                        faulted = true;
                        return true;
                    }
                    var b = vals.ToBuilder();
                    b.RemoveAt(b.Count - 1);
                    BigInteger? picked = b[b.Count - 1 - n];
                    b.Add(picked);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.ROLL when state.Depth >= 1 && vals[^1] is { } rollIdx:
                {
                    if (rollIdx < 0 || rollIdx > int.MaxValue - 2)
                    {
                        diagnostics.Add(new IrVerificationDiagnostic(
                            function.Name,
                            block.Id,
                            instruction.Offset,
                            op,
                            $"Invalid stack index {rollIdx} for {op}."));
                        faulted = true;
                        return true;
                    }
                    int n = (int)rollIdx;
                    if (state.Depth < n + 2)
                    {
                        ReportUnderflow(function, block, instruction, n + 2, state.Depth, isFinallyRelativePass, diagnostics);
                        faulted = true;
                        return true;
                    }
                    var b = vals.ToBuilder();
                    b.RemoveAt(b.Count - 1);
                    int targetPos = b.Count - 1 - n;
                    BigInteger? rolled = b[targetPos];
                    b.RemoveAt(targetPos);
                    b.Add(rolled);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.XDROP when state.Depth >= 1 && vals[^1] is { } dropIdx:
                {
                    if (dropIdx < 0 || dropIdx > int.MaxValue - 2)
                    {
                        diagnostics.Add(new IrVerificationDiagnostic(
                            function.Name,
                            block.Id,
                            instruction.Offset,
                            op,
                            $"Invalid stack index {dropIdx} for {op}."));
                        faulted = true;
                        return true;
                    }
                    int n = (int)dropIdx;
                    if (state.Depth < n + 2)
                    {
                        ReportUnderflow(function, block, instruction, n + 2, state.Depth, isFinallyRelativePass, diagnostics);
                        faulted = true;
                        return true;
                    }
                    var b = vals.ToBuilder();
                    b.RemoveAt(b.Count - 1);
                    b.RemoveAt(b.Count - 1 - n);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.REVERSEN when state.Depth >= 1 && vals[^1] is { } revCount:
                {
                    if (revCount < 0 || revCount > int.MaxValue - 1)
                    {
                        diagnostics.Add(new IrVerificationDiagnostic(
                            function.Name,
                            block.Id,
                            instruction.Offset,
                            op,
                            $"Invalid count {revCount} for {op}."));
                        faulted = true;
                        return true;
                    }
                    int n = (int)revCount;
                    if (state.Depth < n + 1)
                    {
                        ReportUnderflow(function, block, instruction, n + 1, state.Depth, isFinallyRelativePass, diagnostics);
                        faulted = true;
                        return true;
                    }
                    var b = vals.ToBuilder();
                    b.RemoveAt(b.Count - 1);
                    int start = b.Count - n;
                    for (int lo = start, hi = b.Count - 1; lo < hi; lo++, hi--)
                        (b[lo], b[hi]) = (b[hi], b[lo]);
                    state = state.WithPermutedValues(b.ToImmutable());
                    return true;
                }

            case OpCode.INC:
                if (state.Depth < 1) { ReportUnderflow(function, block, instruction, 1, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                state = state.PopAndPush(1, 1, vals[^1].HasValue ? CheckedNeoVmInteger(vals[^1]!.Value + 1) : null);
                return true;

            case OpCode.DEC:
                if (state.Depth < 1) { ReportUnderflow(function, block, instruction, 1, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                state = state.PopAndPush(1, 1, vals[^1].HasValue ? CheckedNeoVmInteger(vals[^1]!.Value - 1) : null);
                return true;

            case OpCode.NEGATE:
                if (state.Depth < 1) { ReportUnderflow(function, block, instruction, 1, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                state = state.PopAndPush(1, 1, vals[^1].HasValue ? CheckedNeoVmInteger(-vals[^1]!.Value) : null);
                return true;

            case OpCode.ADD:
                if (state.Depth < 2) { ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                state = state.PopAndPush(2, 1, vals[^2].HasValue && vals[^1].HasValue ? CheckedNeoVmInteger(vals[^2]!.Value + vals[^1]!.Value) : null);
                return true;

            case OpCode.SUB:
                if (state.Depth < 2) { ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics); faulted = true; return true; }
                state = state.PopAndPush(2, 1, vals[^2].HasValue && vals[^1].HasValue ? CheckedNeoVmInteger(vals[^2]!.Value - vals[^1]!.Value) : null);
                return true;

            default:
                return false;
        }
    }

    private static bool TryResolveDynamicOrStaticEffect(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        StackState state,
        bool isFinallyRelativePass,
        out IrStackEffect effect,
        out int? lowerBoundDepth,
        out bool clearConstants,
        List<IrVerificationDiagnostic> diagnostics)
    {
        lowerBoundDepth = null;
        clearConstants = false;
        OpCode op = instruction.OpCode;

        if (IrOpStackEffect.TryGetStaticEffect(op, out effect) && !effect.IsDynamic)
            return true;

        switch (op)
        {
            case OpCode.CALL:
            case OpCode.CALL_L:
            case OpCode.CALLT:
            case OpCode.SYSCALL:
                if (instruction.CallSignature is { } directSig)
                {
                    effect = new IrStackEffect(directSig.ArgumentCount, directSig.ReturnsValue ? 1 : 0);
                    return true;
                }
                diagnostics.Add(new IrVerificationDiagnostic(
                    function.Name,
                    block.Id,
                    instruction.Offset,
                    op,
                    $"Missing call signature metadata for {op}."));
                return false;

            case OpCode.CALLA:
                if (instruction.CallSignature is { } indirectSig)
                {
                    effect = new IrStackEffect(1 + indirectSig.ArgumentCount, indirectSig.ReturnsValue ? 1 : 0);
                    return true;
                }
                effect = new IrStackEffect(1, 0);
                // An unannotated CALLA can consume arbitrary arguments beneath the function pointer.
                lowerBoundDepth = 0;
                return true;

            case OpCode.PACK:
            case OpCode.PACKSTRUCT:
                if (!state.IsLowerBound && state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 1);
                    return true;
                }
                if (state.PeekConstant(0) is { } packCount)
                {
                    if (packCount < 0 || packCount > int.MaxValue - 1)
                    {
                        diagnostics.Add(new IrVerificationDiagnostic(
                            function.Name,
                            block.Id,
                            instruction.Offset,
                            op,
                            $"Invalid count {packCount} for {op}."));
                        effect = default;
                        return false;
                    }
                    effect = new IrStackEffect(1 + (int)packCount, 1);
                    return true;
                }
                effect = new IrStackEffect(1, 1);
                // A dynamic PACK consumes an unknown number of items and pushes 1 packed collection.
                lowerBoundDepth = 1;
                return true;

            case OpCode.PACKMAP:
                if (!state.IsLowerBound && state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 1);
                    return true;
                }
                if (state.PeekConstant(0) is { } pairCount)
                {
                    if (pairCount < 0 || pairCount > (int.MaxValue - 1) / 2)
                    {
                        diagnostics.Add(new IrVerificationDiagnostic(
                            function.Name,
                            block.Id,
                            instruction.Offset,
                            op,
                            $"Invalid pair count {pairCount} for {op}."));
                        effect = default;
                        return false;
                    }
                    effect = new IrStackEffect(1 + 2 * (int)pairCount, 1);
                    return true;
                }
                effect = new IrStackEffect(1, 1);
                lowerBoundDepth = 1;
                return true;

            case OpCode.PICK:
                if (!state.IsLowerBound && state.Depth < 2)
                {
                    ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics);
                    effect = default;
                    return false;
                }
                effect = new IrStackEffect(1, 1);
                return true;

            case OpCode.ROLL:
                effect = new IrStackEffect(2, 1);
                clearConstants = true;
                return true;

            case OpCode.XDROP:
                effect = new IrStackEffect(2, 0);
                clearConstants = true;
                return true;

            case OpCode.REVERSEN:
                if (!state.IsLowerBound && state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 0);
                    return true;
                }
                if (state.PeekConstant(0) is { } revCount)
                {
                    if (revCount < 0 || revCount > int.MaxValue - 1)
                    {
                        diagnostics.Add(new IrVerificationDiagnostic(
                            function.Name,
                            block.Id,
                            instruction.Offset,
                            op,
                            $"Invalid count {revCount} for {op}."));
                        effect = default;
                        return false;
                    }
                    int required = 1 + (int)revCount;
                    effect = new IrStackEffect(required, (int)revCount);
                    clearConstants = true;
                    return true;
                }
                effect = new IrStackEffect(1, 0);
                clearConstants = true;
                return true;

            case OpCode.UNPACK:
                effect = new IrStackEffect(1, 1);
                lowerBoundDepth = Math.Max(1, state.Depth);
                return true;

            default:
                diagnostics.Add(new IrVerificationDiagnostic(
                    function.Name,
                    block.Id,
                    instruction.Offset,
                    op,
                    $"Unrecognized NeoVM opcode {op}."));
                return false;
        }
    }

    private static ImmutableDictionary<int, int> IntersectSavedDepths(
        ImmutableDictionary<int, int> left,
        ImmutableDictionary<int, int> right)
    {
        if (left.Count == 0 || right.Count == 0)
            return ImmutableDictionary<int, int>.Empty;

        ImmutableDictionary<int, int>.Builder? builder = null;
        foreach (var (slot, depth) in left)
        {
            if (!right.TryGetValue(slot, out int otherDepth) || otherDepth != depth)
            {
                builder ??= left.ToBuilder();
                builder.Remove(slot);
            }
        }

        return builder is null ? left : builder.ToImmutable();
    }

    private static bool FinallyStacksEqual(ImmutableStack<int?> left, ImmutableStack<int?> right)
    {
        if (ReferenceEquals(left, right))
            return true;

        ImmutableStack<int?> a = left;
        ImmutableStack<int?> b = right;
        while (!a.IsEmpty && !b.IsEmpty)
        {
            if (a.Peek() != b.Peek())
                return false;
            a = a.Pop();
            b = b.Pop();
        }
        return a.IsEmpty && b.IsEmpty;
    }

    private static void PropagateEdge(
        IrFunction function,
        IrBasicBlock sourceBlock,
        IrInstruction sourceInstruction,
        int targetBlockId,
        StackState incoming,
        Dictionary<int, StackState> entryStates,
        Queue<int> worklist,
        List<IrVerificationDiagnostic> diagnostics)
    {
        if (!function.BlocksById.ContainsKey(targetBlockId))
        {
            diagnostics.Add(new IrVerificationDiagnostic(
                function.Name,
                sourceBlock.Id,
                sourceInstruction.Offset,
                sourceInstruction.OpCode,
                $"Control-flow edge targets missing block bb{targetBlockId}."));
            return;
        }

        if (!entryStates.TryGetValue(targetBlockId, out StackState existing))
        {
            entryStates[targetBlockId] = incoming;
            worklist.Enqueue(targetBlockId);
            return;
        }

        if (!FinallyStacksEqual(existing.ActiveFinallyIds, incoming.ActiveFinallyIds))
        {
            diagnostics.Add(new IrVerificationDiagnostic(
                function.Name,
                sourceBlock.Id,
                sourceInstruction.Offset,
                sourceInstruction.OpCode,
                $"Inconsistent active exception-handler stack at join block bb{targetBlockId}."));
            return;
        }

        ImmutableDictionary<int, int> mergedSavedDepths = IntersectSavedDepths(existing.SavedDepths, incoming.SavedDepths);
        bool savedDepthsChanged = mergedSavedDepths.Count != existing.SavedDepths.Count;

        if (!existing.IsLowerBound && !incoming.IsLowerBound)
        {
            if (existing.Depth != incoming.Depth)
            {
                diagnostics.Add(new IrVerificationDiagnostic(
                    function.Name,
                    sourceBlock.Id,
                    sourceInstruction.Offset,
                    sourceInstruction.OpCode,
                    $"Inconsistent stack depth at join block bb{targetBlockId}: expected {existing.Depth}, but incoming edge has {incoming.Depth}."));
                return;
            }

            bool changed = savedDepthsChanged;
            var builder = existing.Values.ToBuilder();
            for (int i = 0; i < builder.Count; i++)
            {
                if (builder[i].HasValue && builder[i] != incoming.Values[i])
                {
                    builder[i] = null;
                    changed = true;
                }
            }

            int? mergedSavedDepth = existing.TopSavedDepth == incoming.TopSavedDepth ? existing.TopSavedDepth : null;
            if (existing.TopSavedDepth != mergedSavedDepth)
                changed = true;

            if (changed)
            {
                entryStates[targetBlockId] = new StackState(
                    existing.Depth,
                    isLowerBound: false,
                    builder.ToImmutable(),
                    existing.ActiveFinallyIds,
                    mergedSavedDepths,
                    mergedSavedDepth);
                worklist.Enqueue(targetBlockId);
            }
            return;
        }

        int minDepth = Math.Min(existing.Depth, incoming.Depth);
        if (!existing.IsLowerBound || minDepth < existing.Depth || savedDepthsChanged)
        {
            entryStates[targetBlockId] = StackState.AtLeast(minDepth, existing.ActiveFinallyIds, mergedSavedDepths);
            worklist.Enqueue(targetBlockId);
        }
    }

    private static bool TryMatchDepthRestoreLoop(
        IrFunction function,
        IrBasicBlock block,
        IReadOnlyDictionary<int, int> savedDepthBySlot,
        out int restoredDepth,
        out int resumeBlockId,
        out int dropBlockId)
    {
        restoredDepth = 0;
        resumeBlockId = -1;
        dropBlockId = -1;

        IReadOnlyList<IrInstruction> nonNops = block.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        if (nonNops.Count != 3 || nonNops[0].OpCode != OpCode.DEPTH)
            return false;

        if (!IrOpStackEffect.TryDecodeSlotAccess(nonNops[1].OpCode, nonNops[1].Operand.Span, out var kind, out bool isStore, out int slotIndex) ||
            kind != IrSlotKind.Local || isStore)
            return false;

        if (nonNops[2].OpCode is not (OpCode.JMPLE or OpCode.JMPLE_L) || !savedDepthBySlot.TryGetValue(slotIndex, out restoredDepth))
            return false;

        IrControlFlowEdge? taken = null;
        IrControlFlowEdge? fallthrough = null;
        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
        {
            if (edge.Kind == IrEdgeKind.ConditionalTrue)
                taken = edge;
            else if (edge.Kind == IrEdgeKind.ConditionalFalse)
                fallthrough = edge;
        }

        if (taken is null || fallthrough is null || !function.BlocksById.TryGetValue(fallthrough.Value.TargetBlockId, out IrBasicBlock? dropCandidate))
            return false;

        if (dropCandidate.PredecessorBlockIds.Count != 1 || dropCandidate.PredecessorBlockIds[0] != block.Id)
            return false;

        IReadOnlyList<IrInstruction> dropNonNops = dropCandidate.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        if (dropNonNops.Count != 2 || dropNonNops[0].OpCode != OpCode.DROP || !IrOpStackEffect.IsUnconditionalBranch(dropNonNops[1].OpCode))
            return false;

        if (dropCandidate.OutgoingEdges.Count != 1 || dropCandidate.OutgoingEdges[0].TargetBlockId != block.Id)
            return false;

        resumeBlockId = taken.Value.TargetBlockId;
        dropBlockId = dropCandidate.Id;
        return true;
    }

    private static void ValidateSlotBounds(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        int effectiveStaticSlots,
        List<IrVerificationDiagnostic> diagnostics)
    {
        if (!IrOpStackEffect.TryDecodeSlotAccess(instruction.OpCode, instruction.Operand.Span, out var kind, out _, out int slotIndex))
            return;

        switch (kind)
        {
            case IrSlotKind.Local:
                if (!function.HasInitSlot || slotIndex < 0 || slotIndex >= function.LocalSlotCount)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        instruction.Offset,
                        instruction.OpCode,
                        $"Local slot index {slotIndex} is out of bounds (hasInitSlot={function.HasInitSlot}, localSlots={function.LocalSlotCount})."));
                }
                break;

            case IrSlotKind.Argument:
                if (!function.HasInitSlot || slotIndex < 0 || slotIndex >= function.ParameterSlotCount)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        instruction.Offset,
                        instruction.OpCode,
                        $"Argument slot index {slotIndex} is out of bounds (hasInitSlot={function.HasInitSlot}, parameterSlots={function.ParameterSlotCount})."));
                }
                break;

            case IrSlotKind.Static:
                if (slotIndex < 0 || slotIndex >= effectiveStaticSlots)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        instruction.Offset,
                        instruction.OpCode,
                        $"Static slot index {slotIndex} is out of bounds (staticSlots={effectiveStaticSlots})."));
                }
                break;
        }
    }

    private static void ReportUnderflow(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        int required,
        int actual,
        bool isFinallyRelativePass,
        List<IrVerificationDiagnostic> diagnostics)
    {
        string scope = isFinallyRelativePass ? "finally-relative evaluation stack" : "evaluation stack";
        diagnostics.Add(new IrVerificationDiagnostic(
            function.Name,
            block.Id,
            instruction.Offset,
            instruction.OpCode,
            $"Stack underflow on {scope}: {instruction.OpCode} requires {required} item(s), but only {actual} available."));
    }
}
