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
/// Abstract evaluation-stack height, constant-count, and slot-bounds verifier over <see cref="IrModule"/> CFGs.
/// </summary>
public static class IrStackVerifier
{
    private readonly struct StackState
    {
        public StackState(int depth, bool isLowerBound, ImmutableArray<BigInteger?> values, int? topSavedDepth = null)
        {
            Depth = depth;
            IsLowerBound = isLowerBound;
            Values = values;
            TopSavedDepth = topSavedDepth;
        }

        public int Depth { get; }
        public bool IsLowerBound { get; }
        public ImmutableArray<BigInteger?> Values { get; }
        public int? TopSavedDepth { get; }

        public static StackState Exact(int depth)
        {
            var builder = ImmutableArray.CreateBuilder<BigInteger?>(depth);
            for (int i = 0; i < depth; i++)
                builder.Add(null);
            return new StackState(depth, isLowerBound: false, builder.MoveToImmutable());
        }

        public static StackState AtLeast(int minDepth)
            => new(minDepth, isLowerBound: true, ImmutableArray<BigInteger?>.Empty);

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
                return new StackState(Depth - popCount + pushCount, isLowerBound: true, ImmutableArray<BigInteger?>.Empty);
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
                pushCount > 0 ? pushedSavedDepth : null);
        }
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
        // Step 1: Verify slot bounds across all blocks (catches invalid slot indices even in handlers/helpers).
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

        // Step 2: Verify finally subgraphs from relative stack depth 0 (must never underflow below entry or leak items at ENDFINALLY).
        Dictionary<int, bool> finallyCompletesNormally = [];
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            if (block.IsFinallyHandlerEntry)
            {
                finallyCompletesNormally[block.Id] = VerifyFinallyRegion(function, block, diagnostics);
            }
        }

        // Step 3: Forward abstract interpretation from function entry across normal, conditional, and exception edges.
        Dictionary<int, StackState> entryStates = [];
        Dictionary<int, int> savedDepthBySlot = [];
        Queue<int> worklist = new();
        HashSet<int> verifiedRestoreDropBlocks = [];

        entryStates[function.EntryBlock.Id] = StackState.Exact(function.EntryStackDepth);
        worklist.Enqueue(function.EntryBlock.Id);

        while (worklist.TryDequeue(out int blockId))
        {
            IrBasicBlock block = function.BlocksById[blockId];
            StackState state = entryStates[blockId];

            if (TryMatchDepthRestoreLoop(function, block, savedDepthBySlot, out int restoredDepth, out int resumeBlockId, out int dropBlockId))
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

                PropagateEdge(function, block, block.Terminator, resumeBlockId, StackState.Exact(restoredDepth), entryStates, worklist, diagnostics);
                continue;
            }

            if (verifiedRestoreDropBlocks.Contains(blockId))
                continue;

            if (!ExecuteBlock(function, block, ref state, savedDepthBySlot, isFinallyRelativePass: false, diagnostics))
                continue;

            IrInstruction term = block.Terminator;
            if (term.OpCode == OpCode.RET)
            {
                int expectedReturnDepth = function.ReturnsValue ? 1 : 0;
                if (!state.IsLowerBound && state.Depth != expectedReturnDepth)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        term.Offset,
                        term.OpCode,
                        $"Expected evaluation stack depth {expectedReturnDepth} at RET, but found {state.Depth}."));
                }
                continue;
            }

            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is { } tailTarget &&
                block.OutgoingEdges.Count == 0)
            {
                if (!state.IsLowerBound && state.Depth != tailTarget.EntryStackDepth)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        term.Offset,
                        term.OpCode,
                        $"Expected evaluation stack depth {tailTarget.EntryStackDepth} for tail jump to '{tailTarget.Name}', but found {state.Depth}."));
                }
                continue;
            }

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                switch (edge.Kind)
                {
                    case IrEdgeKind.TryFinally:
                        // Verified independently in Step 2 from relative stack depth 0.
                        break;

                    case IrEdgeKind.TryCatch:
                        // NeoVM pushes the uncaught exception value onto whatever >= state.Depth items were live on entry to TRY.
                        StackState catchState = StackState.AtLeast(state.Depth + 1);
                        PropagateEdge(function, block, term, edge.TargetBlockId, catchState, entryStates, worklist, diagnostics);
                        break;

                    default:
                        PropagateEdge(function, block, term, edge.TargetBlockId, state, entryStates, worklist, diagnostics);
                        break;
                }
            }
        }
    }

    private static bool VerifyFinallyRegion(
        IrFunction function,
        IrBasicBlock finallyEntry,
        List<IrVerificationDiagnostic> diagnostics)
    {
        Dictionary<int, StackState> entryStates = new()
        {
            [finallyEntry.Id] = StackState.Exact(0),
        };
        Dictionary<int, int> savedDepthBySlot = [];
        HashSet<int> verifiedRestoreDropBlocks = [];
        Queue<int> worklist = new();
        worklist.Enqueue(finallyEntry.Id);
        bool reachedEndFinally = false;

        while (worklist.TryDequeue(out int blockId))
        {
            IrBasicBlock block = function.BlocksById[blockId];
            StackState state = entryStates[blockId];

            if (TryMatchDepthRestoreLoop(function, block, savedDepthBySlot, out int restoredDepth, out int resumeBlockId, out int dropBlockId))
            {
                verifiedRestoreDropBlocks.Add(dropBlockId);
                PropagateEdge(function, block, block.Terminator, resumeBlockId, StackState.Exact(restoredDepth), entryStates, worklist, diagnostics);
                continue;
            }

            if (verifiedRestoreDropBlocks.Contains(blockId))
                continue;

            if (!ExecuteBlock(function, block, ref state, savedDepthBySlot, isFinallyRelativePass: true, diagnostics))
                continue;

            IrInstruction term = block.Terminator;
            if (term.OpCode == OpCode.ENDFINALLY)
            {
                reachedEndFinally = true;
                if (!state.IsLowerBound && state.Depth != 0)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        term.Offset,
                        term.OpCode,
                        $"Expected net evaluation stack delta 0 at ENDFINALLY, but found {state.Depth}."));
                }
                continue;
            }

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.Kind == IrEdgeKind.TryFinally)
                    continue;

                StackState nextState = edge.Kind == IrEdgeKind.TryCatch
                    ? StackState.AtLeast(state.Depth + 1)
                    : state;
                PropagateEdge(function, block, term, edge.TargetBlockId, nextState, entryStates, worklist, diagnostics);
            }
        }

        return reachedEndFinally;
    }

    private static bool ExecuteBlock(
        IrFunction function,
        IrBasicBlock block,
        ref StackState state,
        Dictionary<int, int> savedDepthBySlot,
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
                if (!state.IsLowerBound && state.Depth != paramCount)
                {
                    diagnostics.Add(new IrVerificationDiagnostic(
                        function.Name,
                        block.Id,
                        instruction.Offset,
                        op,
                        $"INITSLOT expects {paramCount} argument item(s) on entry stack, but found {state.Depth}."));
                    return false;
                }

                state = StackState.Exact(0);
                continue;
            }

            if (op == OpCode.DEPTH)
            {
                int? saved = state.IsLowerBound ? null : state.Depth;
                state = state.PopAndPush(0, 1, pushedConstant: null, pushedSavedDepth: saved);
                continue;
            }

            if (IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var slotKind, out bool isStore, out int slotIdx) &&
                slotKind == IrSlotKind.Local && isStore)
            {
                if (state.Depth < 1)
                {
                    ReportUnderflow(function, block, instruction, 1, state.Depth, isFinallyRelativePass, diagnostics);
                    return false;
                }

                if (state.TopSavedDepth is int savedDepth)
                {
                    savedDepthBySlot[slotIdx] = savedDepth;
                }

                state = state.PopAndPush(1, 0);
                continue;
            }

            if (IrOpStackEffect.TryDecodePushInteger(op, instruction.Operand.Span, out BigInteger pushedInt))
            {
                state = state.PopAndPush(0, 1, pushedConstant: pushedInt);
                continue;
            }

            if (op == OpCode.DUP)
            {
                if (state.Depth < 1)
                {
                    ReportUnderflow(function, block, instruction, 1, state.Depth, isFinallyRelativePass, diagnostics);
                    return false;
                }
                BigInteger? top = state.PeekConstant(0);
                state = state.PopAndPush(0, 1, pushedConstant: top);
                continue;
            }

            if (op == OpCode.OVER)
            {
                if (state.Depth < 2)
                {
                    ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics);
                    return false;
                }
                BigInteger? second = state.PeekConstant(1);
                state = state.PopAndPush(0, 1, pushedConstant: second);
                continue;
            }

            if (op == OpCode.SWAP && !state.IsLowerBound)
            {
                if (state.Depth < 2)
                {
                    ReportUnderflow(function, block, instruction, 2, state.Depth, isFinallyRelativePass, diagnostics);
                    return false;
                }
                BigInteger? a = state.PeekConstant(1);
                BigInteger? b = state.PeekConstant(0);
                state = state.PopAndPush(2, 1, pushedConstant: b).PopAndPush(0, 1, pushedConstant: a);
                continue;
            }

            if (!TryResolveDynamicOrStaticEffect(function, block, instruction, state, out IrStackEffect effect, out bool makeLowerBound, diagnostics))
                return false;

            if (effect.ClearsStack)
            {
                state = StackState.Exact(0);
                continue;
            }

            if (state.Depth < effect.PopCount)
            {
                ReportUnderflow(function, block, instruction, effect.PopCount, state.Depth, isFinallyRelativePass, diagnostics);
                return false;
            }

            if (makeLowerBound)
            {
                state = StackState.AtLeast(Math.Max(0, state.Depth - effect.PopCount + effect.PushCount));
            }
            else
            {
                state = state.PopAndPush(effect.PopCount, effect.PushCount);
            }
        }

        return true;
    }

    private static bool TryResolveDynamicOrStaticEffect(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        StackState state,
        out IrStackEffect effect,
        out bool makeLowerBound,
        List<IrVerificationDiagnostic> diagnostics)
    {
        makeLowerBound = false;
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
                    // CALLA pops the target Pointer on top plus ArgumentCount arguments beneath it.
                    effect = new IrStackEffect(1 + indirectSig.ArgumentCount, indirectSig.ReturnsValue ? 1 : 0);
                    return true;
                }
                if (state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 0);
                    return true;
                }
                effect = new IrStackEffect(1, 0);
                makeLowerBound = true;
                return true;

            case OpCode.PACK:
            case OpCode.PACKSTRUCT:
                if (state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 1);
                    return true;
                }
                if (state.PeekConstant(0) is { } packCount && packCount >= 0 && packCount <= int.MaxValue - 1)
                {
                    effect = new IrStackEffect(1 + (int)packCount, 1);
                    return true;
                }
                effect = new IrStackEffect(1, 1);
                makeLowerBound = true;
                return true;

            case OpCode.PACKMAP:
                if (state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 1);
                    return true;
                }
                if (state.PeekConstant(0) is { } pairCount && pairCount >= 0 && pairCount <= (int.MaxValue - 1) / 2)
                {
                    effect = new IrStackEffect(1 + 2 * (int)pairCount, 1);
                    return true;
                }
                effect = new IrStackEffect(1, 1);
                makeLowerBound = true;
                return true;

            case OpCode.PICK:
                if (state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 1);
                    return true;
                }
                if (state.PeekConstant(0) is { } pickIndex && pickIndex >= 0 && pickIndex <= int.MaxValue - 2)
                {
                    int required = 2 + (int)pickIndex;
                    effect = new IrStackEffect(required, required);
                    return true;
                }
                effect = new IrStackEffect(2, 2);
                return true;

            case OpCode.ROLL:
                if (state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 0);
                    return true;
                }
                if (state.PeekConstant(0) is { } rollIndex && rollIndex >= 0 && rollIndex <= int.MaxValue - 2)
                {
                    int required = 2 + (int)rollIndex;
                    effect = new IrStackEffect(required, required - 1);
                    return true;
                }
                effect = new IrStackEffect(1, 0);
                return true;

            case OpCode.XDROP:
                if (state.Depth < 1)
                {
                    effect = new IrStackEffect(2, 0);
                    return true;
                }
                if (state.PeekConstant(0) is { } dropIndex && dropIndex >= 0 && dropIndex <= int.MaxValue - 2)
                {
                    int required = 2 + (int)dropIndex;
                    effect = new IrStackEffect(required, required - 2);
                    return true;
                }
                effect = new IrStackEffect(2, 0);
                return true;

            case OpCode.REVERSEN:
                if (state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 0);
                    return true;
                }
                if (state.PeekConstant(0) is { } revCount && revCount >= 0 && revCount <= int.MaxValue - 1)
                {
                    int required = 1 + (int)revCount;
                    effect = new IrStackEffect(required, (int)revCount);
                    return true;
                }
                effect = new IrStackEffect(1, 0);
                return true;

            case OpCode.UNPACK:
                effect = new IrStackEffect(1, 1);
                makeLowerBound = true;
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
        if (!entryStates.TryGetValue(targetBlockId, out StackState existing))
        {
            entryStates[targetBlockId] = incoming;
            worklist.Enqueue(targetBlockId);
            return;
        }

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

            bool changed = false;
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
                entryStates[targetBlockId] = new StackState(existing.Depth, isLowerBound: false, builder.MoveToImmutable(), mergedSavedDepth);
                worklist.Enqueue(targetBlockId);
            }
            return;
        }

        int minDepth = Math.Min(existing.Depth, incoming.Depth);
        if (!existing.IsLowerBound || minDepth < existing.Depth)
        {
            entryStates[targetBlockId] = StackState.AtLeast(minDepth);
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
        if (nonNops.Count != 3)
            return false;

        if (nonNops[0].OpCode != OpCode.DEPTH)
            return false;

        if (!IrOpStackEffect.TryDecodeSlotAccess(nonNops[1].OpCode, nonNops[1].Operand.Span, out var kind, out bool isStore, out int slotIndex) ||
            kind != IrSlotKind.Local || isStore)
            return false;

        if (nonNops[2].OpCode is not (OpCode.JMPLE or OpCode.JMPLE_L))
            return false;

        if (!savedDepthBySlot.TryGetValue(slotIndex, out restoredDepth))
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

        if (taken is null || fallthrough is null)
            return false;

        if (!function.BlocksById.TryGetValue(fallthrough.Value.TargetBlockId, out IrBasicBlock? dropCandidate))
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
