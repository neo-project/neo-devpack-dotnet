// Copyright (C) 2015-2026 The Neo Project.
//
// IrStackVerifier.ExceptionFlow.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

public static partial class IrStackVerifier
{
    private static bool VerifyFinallyRegion(
        IrFunction function,
        IrBasicBlock finallyEntry,
        ImmutableDictionary<int, int> entrySavedDepths,
        Dictionary<int, bool> finallyCompletesNormally,
        List<IrVerificationDiagnostic> diagnostics)
    {
        Dictionary<int, StackState> entryStates = new()
        {
            [finallyEntry.Id] = StackState.Exact(0, slotsInitialized: function.HasInitSlot),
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
                    AddDiagnostic(diagnostics, function, block, block.Instructions[0],
                        $"Stack depth {state.Depth} is below saved depth {restoredDepth} in stack-restoration loop.");
                    continue;
                }

                PropagateEdge(
                    function,
                    block,
                    block.Terminator,
                    resumeBlockId,
                    StackState.Exact(restoredDepth, state.ActiveFinallyIds, state.SavedDepths, state.SlotsInitialized, state.IsAbsoluteRestoredDepth),
                    entryStates,
                    worklist,
                    diagnostics);
                continue;
            }

            if (TryMatchDepthRestoreLoop(function, block, entrySavedDepths, out int absRestoredDepth, out int absResumeBlockId, out int absDropBlockId))
            {
                // MethodConvert restores to function-entry absolute depth inside finally on throwing paths;
                // mark the resumed state so reaching ENDFINALLY afterward is rejected.
                verifiedRestoreDropBlocks.Add(absDropBlockId);
                PropagateEdge(
                    function,
                    block,
                    block.Terminator,
                    absResumeBlockId,
                    StackState.Exact(absRestoredDepth, state.ActiveFinallyIds, state.SavedDepths, state.SlotsInitialized, isAbsoluteRestoredDepth: true),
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
                if (state.IsAbsoluteRestoredDepth)
                {
                    AddDiagnostic(diagnostics, function, block, term,
                        "Cannot reach ENDFINALLY after restoring to function-entry absolute stack depth.");
                }
                if (!state.ActiveFinallyIds.IsEmpty)
                {
                    AddDiagnostic(diagnostics, function, block, term,
                        "ENDFINALLY executed with an unclosed inner TRY scope.");
                }
                reachedEndFinally = true;
                if ((!state.IsLowerBound && state.Depth != 0) ||
                    (state.IsLowerBound && state.Depth > 0))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    AddDiagnostic(diagnostics, function, block, term,
                        $"Expected net evaluation stack delta 0 at ENDFINALLY, but found {foundDesc}.");
                }
                continue;
            }

            if (term.OpCode == OpCode.RET)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    "RET is not permitted inside a finally handler.");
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
            bool hasCatch = false;
            int? finallyId = null;
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind == IrEdgeKind.TryCatch)
                    hasCatch = true;
                else if (edge.Kind == IrEdgeKind.TryFinally)
                    finallyId = edge.TargetBlockId;
            }

            if (!hasCatch && !finallyId.HasValue)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    "TRY instruction must specify at least a catch or finally handler.");
                return;
            }

            if (term.BranchTargetOffset.HasValue && term.BranchTargetOffset.Value != 0 && !hasCatch)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"TRY catch target offset 0x{term.BranchTargetOffset.Value:X4} could not be resolved.");
                return;
            }

            if (term.SecondaryBranchTargetOffset.HasValue && term.SecondaryBranchTargetOffset.Value != 0 && !finallyId.HasValue)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"TRY finally target offset 0x{term.SecondaryBranchTargetOffset.Value:X4} could not be resolved.");
                return;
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
                            StackState.AtLeast(
                                1,
                                nestedFinallyIds,
                                FilterCatchSavedDepths(function, block, state.SavedDepths),
                                state.SlotsInitialized,
                                state.IsAbsoluteRestoredDepth),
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
                AddDiagnostic(diagnostics, function, block, term,
                    "ENDTRY encountered with an empty exception-handler stack.");
                return;
            }

            ImmutableStack<int?> afterEndTry = state.ActiveFinallyIds.Pop(out int? exitedFinallyId);

            if (exitedFinallyId is int fid && finallyCompletesNormally.TryGetValue(fid, out bool canComplete) && !canComplete)
            {
                // The associated finally handler unconditionally throws or aborts, so ENDTRY never resumes at endPointer.
                return;
            }

            bool sawResume = false;
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind == IrEdgeKind.EndTryResume)
                {
                    sawResume = true;
                    PropagateEdge(function, block, term, edge.TargetBlockId, state.WithFinallyStack(afterEndTry), entryStates, worklist, diagnostics);
                }
            }
            if (!sawResume)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    "ENDTRY resume target could not be resolved.");
            }
            return;
        }

        if (IrOpStackEffect.IsConditionalBranch(term.OpCode))
        {
            bool hasTrue = false;
            bool hasFalse = false;
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind == IrEdgeKind.ConditionalTrue) hasTrue = true;
                else if (edge.Kind == IrEdgeKind.ConditionalFalse) hasFalse = true;
            }
            if (!hasTrue || !hasFalse)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"Conditional branch {term.OpCode} is missing a resolved branch target edge.");
                return;
            }
        }
        else if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode))
        {
            if (term.TargetFunction is null && !block.OutgoingEdges.Any(static e => e.Kind == IrEdgeKind.UnconditionalBranch))
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"Unconditional branch {term.OpCode} target could not be resolved.");
                return;
            }
        }
        else if (!IrOpStackEffect.TerminatesFallThrough(term.OpCode))
        {
            if (!block.OutgoingEdges.Any(static e => e.Kind == IrEdgeKind.FallThrough))
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"Control falls off the end of function '{function.Name}' without a terminator.");
                return;
            }
        }

        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
        {
            if (edge.Kind == IrEdgeKind.TryFinally)
                continue;

            if (function.BlocksById.TryGetValue(edge.TargetBlockId, out IrBasicBlock? targetBlock) &&
                targetBlock.IsFinallyHandlerEntry)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"Control cannot jump or fall into finally handler bb{edge.TargetBlockId} except via exception/ENDTRY unwinding.");
                continue;
            }

            PropagateEdge(function, block, term, edge.TargetBlockId, state, entryStates, worklist, diagnostics);
        }
    }

    private static ImmutableDictionary<int, int> FilterCatchSavedDepths(
        IrFunction function,
        IrBasicBlock tryBlock,
        ImmutableDictionary<int, int> savedDepths)
    {
        if (savedDepths.IsEmpty)
            return savedDepths;

        Queue<(int BlockId, int Nesting)> queue = new();
        HashSet<(int BlockId, int Nesting)> visited = [];
        foreach (IrControlFlowEdge edge in tryBlock.OutgoingEdges)
        {
            if (edge.Kind == IrEdgeKind.FallThrough && visited.Add((edge.TargetBlockId, 1)))
                queue.Enqueue((edge.TargetBlockId, 1));
        }

        ImmutableDictionary<int, int>.Builder? builder = null;
        while (queue.TryDequeue(out var item))
        {
            if (!function.BlocksById.TryGetValue(item.BlockId, out IrBasicBlock? b))
                continue;

            foreach (IrInstruction ins in b.Instructions)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var k, out bool isSt, out int slot) &&
                    k == IrSlotKind.Local && isSt && savedDepths.ContainsKey(slot))
                {
                    builder ??= savedDepths.ToBuilder();
                    builder.Remove(slot);
                }
            }

            OpCode termOp = b.Terminator.OpCode;
            if (IrOpStackEffect.IsTry(termOp))
            {
                foreach (IrControlFlowEdge e in b.OutgoingEdges)
                {
                    int nextNesting = e.Kind == IrEdgeKind.TryFinally ? item.Nesting : item.Nesting + 1;
                    if (visited.Add((e.TargetBlockId, nextNesting)))
                        queue.Enqueue((e.TargetBlockId, nextNesting));
                }
                continue;
            }

            if (IrOpStackEffect.IsEndTry(termOp))
            {
                if (item.Nesting > 1)
                {
                    foreach (IrControlFlowEdge e in b.OutgoingEdges)
                    {
                        if (e.Kind == IrEdgeKind.EndTryResume && visited.Add((e.TargetBlockId, item.Nesting - 1)))
                            queue.Enqueue((e.TargetBlockId, item.Nesting - 1));
                    }
                }
                continue;
            }

            foreach (IrControlFlowEdge e in b.OutgoingEdges)
            {
                if (visited.Add((e.TargetBlockId, item.Nesting)))
                    queue.Enqueue((e.TargetBlockId, item.Nesting));
            }
        }

        return builder is null ? savedDepths : builder.ToImmutable();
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
            AddDiagnostic(diagnostics, function, sourceBlock, sourceInstruction,
                $"Control-flow edge targets missing block bb{targetBlockId}.");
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
            AddDiagnostic(diagnostics, function, sourceBlock, sourceInstruction,
                $"Inconsistent active exception-handler stack at join block bb{targetBlockId}.");
            return;
        }

        if (existing.SlotsInitialized != incoming.SlotsInitialized)
        {
            AddDiagnostic(diagnostics, function, sourceBlock, sourceInstruction,
                $"Inconsistent INITSLOT state at join block bb{targetBlockId}.");
            return;
        }

        bool mergedAbsRestored = existing.IsAbsoluteRestoredDepth || incoming.IsAbsoluteRestoredDepth;
        ImmutableDictionary<int, int> mergedSavedDepths = IntersectSavedDepths(existing.SavedDepths, incoming.SavedDepths);
        bool savedDepthsChanged = mergedSavedDepths.Count != existing.SavedDepths.Count;

        if (!existing.IsLowerBound && !incoming.IsLowerBound)
        {
            if (existing.Depth != incoming.Depth)
            {
                AddDiagnostic(diagnostics, function, sourceBlock, sourceInstruction,
                    $"Inconsistent stack depth at join block bb{targetBlockId}: expected {existing.Depth}, but incoming edge has {incoming.Depth}.");
                return;
            }

            bool changed = savedDepthsChanged || mergedAbsRestored != existing.IsAbsoluteRestoredDepth;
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
                    mergedSavedDepth,
                    existing.SlotsInitialized,
                    mergedAbsRestored);
                worklist.Enqueue(targetBlockId);
            }
            return;
        }

        if (existing.IsLowerBound != incoming.IsLowerBound)
        {
            int exactDepth = existing.IsLowerBound ? incoming.Depth : existing.Depth;
            int lowerDepth = existing.IsLowerBound ? existing.Depth : incoming.Depth;
            if (lowerDepth > exactDepth)
            {
                AddDiagnostic(diagnostics, function, sourceBlock, sourceInstruction,
                    $"Inconsistent stack depth at join block bb{targetBlockId}: exact {exactDepth} is incompatible with at least {lowerDepth}.");
                return;
            }
        }

        int minDepth = Math.Min(existing.Depth, incoming.Depth);
        if (!existing.IsLowerBound || minDepth < existing.Depth || savedDepthsChanged || mergedAbsRestored != existing.IsAbsoluteRestoredDepth)
        {
            entryStates[targetBlockId] = StackState.AtLeast(
                minDepth,
                existing.ActiveFinallyIds,
                mergedSavedDepths,
                existing.SlotsInitialized,
                mergedAbsRestored);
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

}
