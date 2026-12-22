// Copyright (C) 2015-2026 The Neo Project.
//
// IrStackVerifier.Execution.cs file belongs to the neo project and is free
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
    private static bool ExecuteBlock(
        IrFunction function,
        IrBasicBlock block,
        ref StackState state,
        bool isFinallyRelativePass,
        Dictionary<int, bool> finallyCompletesNormally,
        Dictionary<int, StackState> entryStates,
        Queue<int> worklist,
        List<IrVerificationDiagnostic> diagnostics)
    {
        for (int instrIndex = 0; instrIndex < block.Instructions.Count; instrIndex++)
        {
            IrInstruction instruction = block.Instructions[instrIndex];
            OpCode op = instruction.OpCode;

            if (instrIndex < block.Instructions.Count - 1 && IrOpStackEffect.SplitsBasicBlockAfter(op))
            {
                AddDiagnostic(diagnostics, function, block, instruction,
                    $"Block-terminating instruction {op} cannot appear before the end of basic block bb{block.Id}.");
                return false;
            }

            if (op == OpCode.ENDFINALLY && !isFinallyRelativePass)
            {
                AddDiagnostic(diagnostics, function, block, instruction,
                    "ENDFINALLY executed outside a finally handler.");
                return false;
            }

            if (op == OpCode.INITSLOT)
            {
                if (instruction.Operand.Length != 2)
                {
                    AddDiagnostic(diagnostics, function, block, instruction, "Malformed INITSLOT operand.");
                    return false;
                }

                int localCount = instruction.Operand.Span[0];
                int paramCount = instruction.Operand.Span[1];
                if (localCount == 0 && paramCount == 0)
                {
                    AddDiagnostic(diagnostics, function, block, instruction, "INITSLOT 0, 0 is invalid on NeoVM.");
                    return false;
                }
                if (state.SlotsInitialized)
                {
                    AddDiagnostic(diagnostics, function, block, instruction, "Duplicate INITSLOT execution in the same invocation frame.");
                    return false;
                }
                if (!function.HasInitSlot || localCount != function.LocalSlotCount || paramCount != function.ParameterSlotCount)
                {
                    AddDiagnostic(diagnostics, function, block, instruction,
                        $"INITSLOT ({localCount}, {paramCount}) does not match function slot descriptor (hasInitSlot={function.HasInitSlot}, locals={function.LocalSlotCount}, params={function.ParameterSlotCount}).");
                    return false;
                }

                if ((!state.IsDynamicArity && state.Depth != paramCount) ||
                    (state.IsDynamicArity && state.Depth > paramCount))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    AddDiagnostic(diagnostics, function, block, instruction,
                        $"INITSLOT expects {paramCount} argument item(s) on entry stack, but found {foundDesc}.");
                    return false;
                }

                state = StackState.Exact(0, state.ActiveTryScopes, state.SavedDepths, slotsInitialized: true, isAbsoluteRestoredDepth: state.IsAbsoluteRestoredDepth);
                continue;
            }

            if (op is OpCode.LDLOC or OpCode.STLOC or OpCode.LDARG or OpCode.STARG or OpCode.LDSFLD or OpCode.STSFLD &&
                instruction.Operand.Length != 1)
            {
                AddDiagnostic(diagnostics, function, block, instruction, $"Malformed operand length {instruction.Operand.Length} for {op}.");
                return false;
            }

            if (function.HasInitSlot &&
                !state.SlotsInitialized &&
                IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var initCheckKind, out _, out _) &&
                initCheckKind is IrSlotKind.Local or IrSlotKind.Argument)
            {
                AddDiagnostic(diagnostics, function, block, instruction, $"Slot accessed before INITSLOT by {op}.");
                return false;
            }

            if (op is OpCode.ISTYPE or OpCode.CONVERT or OpCode.NEWARRAY_T)
            {
                if (instruction.Operand.Length != 1)
                {
                    AddDiagnostic(diagnostics, function, block, instruction, $"Malformed operand length {instruction.Operand.Length} for {op}.");
                    return false;
                }
                StackItemType targetType = (StackItemType)instruction.Operand.Span[0];
                bool validType = op switch
                {
                    OpCode.ISTYPE or OpCode.CONVERT => targetType != StackItemType.Any && Enum.IsDefined(typeof(StackItemType), targetType),
                    _ => Enum.IsDefined(typeof(StackItemType), targetType),
                };
                if (!validType)
                {
                    AddDiagnostic(diagnostics, function, block, instruction, $"Invalid StackItemType 0x{(byte)targetType:X2} for {op}.");
                    return false;
                }
            }

            if (op is >= OpCode.PUSHINT8 and <= OpCode.PUSHINT256)
            {
                int expectedLen = 1 << (op - OpCode.PUSHINT8);
                if (instruction.Operand.Length != expectedLen)
                {
                    AddDiagnostic(diagnostics, function, block, instruction, $"Malformed operand length {instruction.Operand.Length} for {op} (expected {expectedLen}).");
                    return false;
                }
            }

            if (op is OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4 &&
                !IrOpStackEffect.TryDecodePushData(op, instruction.Operand, out _))
            {
                AddDiagnostic(diagnostics, function, block, instruction, $"Malformed {op} length-prefixed payload.");
                return false;
            }

            if (op == OpCode.DEPTH)
            {
                // NeoVM shares EvaluationStack across intra-contract CALL/CALLA frames and finally handlers,
                // so never fold DEPTH to a compile-time constant; track only relative saved depth for restore loops.
                int? savedDepth = state.IsLowerBound ? null : state.Depth;
                state = state.PopAndPush(0, 1, pushedConstant: null, pushedSavedDepth: savedDepth);
                continue;
            }

            if (IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var slotKind, out bool isStore, out int slotIdx) &&
                slotKind == IrSlotKind.Local && isStore)
            {
                if (!state.IsDynamicArity && state.Depth < 1)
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
            if (!state.IsLowerBound && TryExecStackOrMath(function, block, instruction, ref state, isFinallyRelativePass, diagnostics, out bool faulted))
            {
                if (faulted)
                    return false;
                continue;
            }

            if (!TryResolveStackEffect(function, block, instruction, state, isFinallyRelativePass, out IrStackEffect effect, out int? lowerBoundDepth, out bool clearConstants, diagnostics))
                return false;

            if (effect.ClearsStack)
            {
                state = StackState.Exact(0, state.ActiveTryScopes, state.SavedDepths, state.SlotsInitialized, state.IsAbsoluteRestoredDepth);
                continue;
            }

            if (!state.IsDynamicArity && state.Depth < effect.PopCount)
            {
                ReportUnderflow(function, block, instruction, effect.PopCount, state.Depth, isFinallyRelativePass, diagnostics);
                return false;
            }

            if (CanInvokeCatchHandler(op))
            {
                int postPop = Math.Max(0, state.Depth - effect.PopCount);
                PropagateEnclosingCatches(
                    function,
                    block,
                    instruction,
                    state,
                    postPop,
                    onlyUnvisited: false,
                    finallyCompletesNormally,
                    entryStates,
                    worklist,
                    diagnostics);
            }

            if (lowerBoundDepth is int minDepth)
            {
                ImmutableDictionary<int, int> postPopSaved = IrDataFlow.PruneSavedDepthsAbove(state.SavedDepths, Math.Max(0, state.Depth - effect.PopCount));
                state = StackState.AtLeast(minDepth, state.ActiveTryScopes, postPopSaved, state.SlotsInitialized, state.IsAbsoluteRestoredDepth, isDynamicArity: true);
            }
            else if (clearConstants && !state.IsLowerBound)
            {
                ImmutableDictionary<int, int> postPopSaved = IrDataFlow.PruneSavedDepthsAbove(state.SavedDepths, Math.Max(0, state.Depth - effect.PopCount));
                state = StackState.Exact(state.Depth - effect.PopCount + effect.PushCount, state.ActiveTryScopes, postPopSaved, state.SlotsInitialized, state.IsAbsoluteRestoredDepth);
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

    private static bool TryExecStackOrMath(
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
                        AddDiagnostic(diagnostics, function, block, instruction, $"Invalid stack index {pickIdx} for {op}.");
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
                        AddDiagnostic(diagnostics, function, block, instruction, $"Invalid stack index {rollIdx} for {op}.");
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
                        AddDiagnostic(diagnostics, function, block, instruction, $"Invalid stack index {dropIdx} for {op}.");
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
                        AddDiagnostic(diagnostics, function, block, instruction, $"Invalid count {revCount} for {op}.");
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

    private static bool TryResolveStackEffect(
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
                if (instruction.CallSignature is { } callSig)
                {
                    if (instruction.TargetFunction is { } callTarget &&
                        (callSig.ArgumentCount != callTarget.EntryStackDepth || callSig.ReturnsValue != callTarget.ReturnsValue))
                    {
                        AddDiagnostic(diagnostics, function, block, instruction,
                            $"Call signature mismatch for {op} targeting '{callTarget.Name}' (sig={callSig.ArgumentCount}/ret={callSig.ReturnsValue}, target={callTarget.EntryStackDepth}/ret={callTarget.ReturnsValue}).");
                        return false;
                    }
                    effect = new IrStackEffect(callSig.ArgumentCount, callSig.ReturnsValue ? 1 : 0);
                    return true;
                }
                AddDiagnostic(diagnostics, function, block, instruction, $"Missing call signature metadata for {op}.");
                return false;

            case OpCode.CALLT:
            case OpCode.SYSCALL:
                if (instruction.CallSignature is { } directSig)
                {
                    effect = new IrStackEffect(directSig.ArgumentCount, directSig.ReturnsValue ? 1 : 0);
                    return true;
                }
                AddDiagnostic(diagnostics, function, block, instruction, $"Missing call signature metadata for {op}.");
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
                if (!state.IsDynamicArity && state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 1);
                    return true;
                }
                if (state.PeekConstant(0) is { } packCount)
                {
                    if (packCount < 0 || packCount > int.MaxValue - 1)
                    {
                        AddDiagnostic(diagnostics, function, block, instruction, $"Invalid count {packCount} for {op}.");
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
                if (!state.IsDynamicArity && state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 1);
                    return true;
                }
                if (state.PeekConstant(0) is { } pairCount)
                {
                    if (pairCount < 0 || pairCount > (int.MaxValue - 1) / 2)
                    {
                        AddDiagnostic(diagnostics, function, block, instruction, $"Invalid pair count {pairCount} for {op}.");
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
                if (!state.IsDynamicArity && state.Depth < 2)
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
                if (!state.IsDynamicArity && state.Depth < 1)
                {
                    effect = new IrStackEffect(1, 0);
                    return true;
                }
                if (state.PeekConstant(0) is { } revCount)
                {
                    if (revCount < 0 || revCount > int.MaxValue - 1)
                    {
                        AddDiagnostic(diagnostics, function, block, instruction, $"Invalid count {revCount} for {op}.");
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
                AddDiagnostic(diagnostics, function, block, instruction, $"Unrecognized NeoVM opcode {op}.");
                return false;
        }
    }

    private static bool CanInvokeCatchHandler(OpCode op) =>
        op is OpCode.THROW or OpCode.PICKITEM or OpCode.SETITEM or
        OpCode.CALL or OpCode.CALL_L or OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL or OpCode.ENDFINALLY;

}
