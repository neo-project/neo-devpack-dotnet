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
        Dictionary<int, int> matchedDropByHeader = [];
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
                matchedDropByHeader[blockId] = dropBlockId;
                verifiedRestoreDropBlocks.Add(dropBlockId);
                if (!state.IsDynamicArity && state.Depth < restoredDepth)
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
                    StackState.Exact(restoredDepth, state.ActiveTryScopes, state.SavedDepths, state.SlotsInitialized, state.IsAbsoluteRestoredDepth),
                    entryStates,
                    worklist,
                    diagnostics);
                continue;
            }

            if (TryMatchDepthRestoreLoop(function, block, entrySavedDepths, out int absRestoredDepth, out int absResumeBlockId, out int absDropBlockId))
            {
                // MethodConvert restores to function-entry absolute depth inside finally on throwing paths;
                // mark the resumed state so reaching ENDFINALLY afterward is rejected.
                matchedDropByHeader[blockId] = absDropBlockId;
                verifiedRestoreDropBlocks.Add(absDropBlockId);
                PropagateEdge(
                    function,
                    block,
                    block.Terminator,
                    absResumeBlockId,
                    StackState.Exact(absRestoredDepth, state.ActiveTryScopes, state.SavedDepths, state.SlotsInitialized, isAbsoluteRestoredDepth: true),
                    entryStates,
                    worklist,
                    diagnostics);
                continue;
            }

            if (matchedDropByHeader.Remove(blockId, out int prevDropId))
            {
                verifiedRestoreDropBlocks.Remove(prevDropId);
                if (entryStates.ContainsKey(prevDropId))
                    worklist.Enqueue(prevDropId);
            }

            if (verifiedRestoreDropBlocks.Contains(blockId))
                continue;

            if (!ExecuteBlock(function, block, ref state, isFinallyRelativePass: true, finallyCompletesNormally, entryStates, worklist, diagnostics))
                continue;

            IrInstruction term = block.Terminator;
            if (term.OpCode == OpCode.ENDFINALLY)
            {
                if (state.IsAbsoluteRestoredDepth)
                {
                    AddDiagnostic(diagnostics, function, block, term,
                        "Cannot reach ENDFINALLY after restoring to function-entry absolute stack depth.");
                }
                if (!state.ActiveTryScopes.IsEmpty)
                {
                    AddDiagnostic(diagnostics, function, block, term,
                        "ENDFINALLY executed with an unclosed inner TRY scope.");
                }
                reachedEndFinally = true;
                if ((!state.IsDynamicArity && state.Depth != 0) ||
                    (state.IsDynamicArity && state.Depth > 0))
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

            DispatchBlockOutgoingEdges(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics, finallyEntry.Id);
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
        List<IrVerificationDiagnostic> diagnostics,
        int? activeFinallyEntryId = null)
    {
        if (IrOpStackEffect.IsTry(term.OpCode))
        {
            int? catchId = null;
            int? finallyId = null;
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind == IrEdgeKind.TryCatch)
                    catchId = edge.TargetBlockId;
                else if (edge.Kind == IrEdgeKind.TryFinally)
                    finallyId = edge.TargetBlockId;
            }

            if (!catchId.HasValue && !finallyId.HasValue)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    "TRY instruction must specify at least a catch or finally handler.");
                return;
            }

            if (term.BranchTargetOffset.HasValue && term.BranchTargetOffset.Value != 0 && !catchId.HasValue)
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

            if (catchId is int targetCatch && !function.BlocksById.ContainsKey(targetCatch))
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"Control-flow edge targets missing block bb{targetCatch}.");
                return;
            }

            ImmutableHashSet<int> catchIds = catchId is int cid
                ? ImmutableHashSet.Create(cid)
                : ImmutableHashSet<int>.Empty;
            ImmutableStack<ActiveTryScope> nestedScopes = state.ActiveTryScopes.Push(
                new ActiveTryScope(catchIds, CanUnwindPastCatch: !catchId.HasValue, finallyId));
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind is IrEdgeKind.TryFinally or IrEdgeKind.TryCatch)
                    continue;

                PropagateEdge(
                    function,
                    block,
                    term,
                    edge.TargetBlockId,
                    state.WithTryScopes(nestedScopes),
                    entryStates,
                    worklist,
                    diagnostics);
            }
            return;
        }

        if (IrOpStackEffect.IsEndTry(term.OpCode))
        {
            if (state.ActiveTryScopes.IsEmpty)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    "ENDTRY encountered with an empty exception-handler stack.");
                return;
            }

            SeedUnvisitedEnclosingCatch(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics);

            ImmutableStack<ActiveTryScope> afterEndTry = state.ActiveTryScopes.Pop(out ActiveTryScope exitedScope);

            if (exitedScope.FinallyId is int fid && finallyCompletesNormally.TryGetValue(fid, out bool canComplete) && !canComplete)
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
                    PropagateEdge(function, block, term, edge.TargetBlockId, state.WithTryScopes(afterEndTry), entryStates, worklist, diagnostics);
                }
            }
            if (!sawResume)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    "ENDTRY resume target could not be resolved.");
            }
            return;
        }

        if (IrOpStackEffect.TerminatesFallThrough(term.OpCode))
            SeedUnvisitedEnclosingCatch(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics);

        bool? branchTaken = null;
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
            branchTaken = IrOpStackEffect.GetLiteralBranchTaken(block.Instructions);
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

            // A loop at the start of a finally handler can branch back to its own entry.
            // PropagateEdge still checks the stack depth and nested scopes at that join.
            if (function.BlocksById.TryGetValue(edge.TargetBlockId, out IrBasicBlock? targetBlock) &&
                targetBlock.IsFinallyHandlerEntry && targetBlock.Id != activeFinallyEntryId)
            {
                AddDiagnostic(diagnostics, function, block, term,
                    $"Control cannot jump or fall into finally handler bb{edge.TargetBlockId} except via exception/ENDTRY unwinding.");
                continue;
            }

            // Validate both targets, but only join stack states from feasible edges.
            if (targetBlock is not null &&
                (branchTaken == true && edge.Kind == IrEdgeKind.ConditionalFalse ||
                 branchTaken == false && edge.Kind == IrEdgeKind.ConditionalTrue))
                continue;

            PropagateEdge(function, block, term, edge.TargetBlockId, state, entryStates, worklist, diagnostics);
        }
    }

    private static void SeedUnvisitedEnclosingCatch(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction term,
        StackState state,
        Dictionary<int, bool> finallyCompletesNormally,
        Dictionary<int, StackState> entryStates,
        Queue<int> worklist,
        List<IrVerificationDiagnostic> diagnostics)
        => PropagateEnclosingCatches(
            function,
            block,
            term,
            state,
            postPopDepth: state.Depth,
            onlyUnvisited: true,
            finallyCompletesNormally,
            entryStates,
            worklist,
            diagnostics);

    private static void PropagateEnclosingCatches(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        StackState state,
        int postPopDepth,
        bool onlyUnvisited,
        Dictionary<int, bool> finallyCompletesNormally,
        Dictionary<int, StackState> entryStates,
        Queue<int> worklist,
        List<IrVerificationDiagnostic> diagnostics)
    {
        ImmutableStack<ActiveTryScope> cur = state.ActiveTryScopes;
        ImmutableDictionary<int, int> curSaved = IrDataFlow.PruneSavedDepthsAbove(state.SavedDepths, postPopDepth);
        while (!cur.IsEmpty)
        {
            cur = cur.Pop(out ActiveTryScope scope);
            foreach (int cid in scope.CatchBlockIds)
            {
                if (onlyUnvisited && entryStates.ContainsKey(cid))
                    continue;

                ImmutableStack<ActiveTryScope> catchScopes = cur.Push(
                    new ActiveTryScope(ImmutableHashSet<int>.Empty, CanUnwindPastCatch: true, scope.FinallyId));
                PropagateEdge(
                    function,
                    block,
                    instruction,
                    cid,
                    StackState.AtLeast(
                        postPopDepth + 1,
                        catchScopes,
                        curSaved,
                        state.SlotsInitialized,
                        state.IsAbsoluteRestoredDepth,
                        isDynamicArity: state.IsDynamicArity),
                    entryStates,
                    worklist,
                    diagnostics);
            }

            if (!scope.CanUnwindPastCatch)
                break;

            if (scope.FinallyId is int fid)
            {
                if (finallyCompletesNormally.TryGetValue(fid, out bool canComplete) && !canComplete)
                    break;
                curSaved = StripLocalsWrittenInFinally(function, fid, curSaved);
            }
        }
    }

    private static ImmutableDictionary<int, int> StripLocalsWrittenInFinally(
        IrFunction function,
        int finallyEntryBlockId,
        ImmutableDictionary<int, int> savedDepths)
    {
        if (savedDepths.IsEmpty)
            return savedDepths;

        Queue<int> queue = new();
        HashSet<int> visited = [];
        if (visited.Add(finallyEntryBlockId))
            queue.Enqueue(finallyEntryBlockId);

        ImmutableDictionary<int, int>.Builder? builder = null;
        while (queue.TryDequeue(out int bid))
        {
            if (!function.BlocksById.TryGetValue(bid, out IrBasicBlock? b))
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

            if (b.Terminator.OpCode == OpCode.ENDFINALLY)
                continue;

            foreach (IrControlFlowEdge e in b.OutgoingEdges)
            {
                if (visited.Add(e.TargetBlockId))
                    queue.Enqueue(e.TargetBlockId);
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

    private static bool TryMergeTryScopes(
        ImmutableStack<ActiveTryScope> existing,
        ImmutableStack<ActiveTryScope> incoming,
        out ImmutableStack<ActiveTryScope> merged,
        out bool changed)
    {
        merged = existing;
        changed = false;
        if (ReferenceEquals(existing, incoming))
            return true;

        List<ActiveTryScope> frames = [];
        ImmutableStack<ActiveTryScope> a = existing;
        ImmutableStack<ActiveTryScope> b = incoming;
        while (!a.IsEmpty && !b.IsEmpty)
        {
            a = a.Pop(out ActiveTryScope sa);
            b = b.Pop(out ActiveTryScope sb);
            if (sa.FinallyId != sb.FinallyId)
                return false;

            ImmutableHashSet<int> unionCatches = sa.CatchBlockIds;
            foreach (int cid in sb.CatchBlockIds)
                unionCatches = unionCatches.Add(cid);

            bool unionUnwind = sa.CanUnwindPastCatch || sb.CanUnwindPastCatch;
            if (unionCatches.Count != sa.CatchBlockIds.Count || unionUnwind != sa.CanUnwindPastCatch)
                changed = true;

            frames.Add(new ActiveTryScope(unionCatches, unionUnwind, sa.FinallyId));
        }

        if (!a.IsEmpty || !b.IsEmpty)
            return false;

        if (changed)
        {
            ImmutableStack<ActiveTryScope> rebuilt = ImmutableStack<ActiveTryScope>.Empty;
            for (int i = frames.Count - 1; i >= 0; i--)
                rebuilt = rebuilt.Push(frames[i]);
            merged = rebuilt;
        }

        return true;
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

        if (!TryMergeTryScopes(existing.ActiveTryScopes, incoming.ActiveTryScopes, out ImmutableStack<ActiveTryScope> mergedScopes, out bool scopesChanged))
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
        bool mergedDynamicArity = existing.IsDynamicArity || incoming.IsDynamicArity;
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

            bool changed = scopesChanged || savedDepthsChanged || mergedAbsRestored != existing.IsAbsoluteRestoredDepth;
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
                    mergedScopes,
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
        ImmutableDictionary<int, int> prunedSaved = IrDataFlow.PruneSavedDepthsAbove(mergedSavedDepths, minDepth);
        bool prunedSavedChanged = prunedSaved.Count != existing.SavedDepths.Count;
        if (!existing.IsLowerBound ||
            scopesChanged ||
            minDepth < existing.Depth ||
            prunedSavedChanged ||
            mergedAbsRestored != existing.IsAbsoluteRestoredDepth ||
            mergedDynamicArity != existing.IsDynamicArity)
        {
            entryStates[targetBlockId] = StackState.AtLeast(
                minDepth,
                mergedScopes,
                prunedSaved,
                existing.SlotsInitialized,
                mergedAbsRestored,
                isDynamicArity: mergedDynamicArity);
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
