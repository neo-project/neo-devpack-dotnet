// Copyright (C) 2015-2026 The Neo Project.
//
// IrDataFlow.Transfer.cs file belongs to the neo project and is free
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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

public static partial class IrDataFlow
{
    private static void ExecuteInstruction(
        IrInstruction instruction,
        bool returnsValue,
        List<IrStackValue> stack,
        IrSlotValue[] locals,
        IrSlotValue[] args,
        int[] localGen,
        int[] argGen,
        ref bool isDynamic,
        ref int minDepth,
        ref int? topSavedDepth,
        ref ImmutableDictionary<int, int> savedDepths,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap,
        Func<int, int, int> allocateStableId)
    {
        bool wasDynamic = isDynamic;
        int preCount = stack.Count;
        int ordinal = 0;
        int AllocateNext() => allocateStableId(instruction.Index, ordinal++);
        ExecuteInstructionCore(
            instruction,
            returnsValue,
            stack,
            locals,
            args,
            localGen,
            argGen,
            ref isDynamic,
            ref topSavedDepth,
            ref savedDepths,
            consumedMap,
            producedMap,
            AllocateNext);

        if (!isDynamic)
        {
            minDepth = stack.Count;
        }
        else
        {
            int baseMin = wasDynamic ? minDepth : preCount;
            OpCode op = instruction.OpCode;
            if (op is OpCode.INITSLOT or OpCode.CLEAR)
            {
                minDepth = 0;
            }
            else if (op == OpCode.UNPACK)
            {
                minDepth = Math.Max(1, baseMin);
            }
            else if (op is OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP)
            {
                minDepth = 1;
            }
            else if (op is OpCode.CALL or OpCode.CALL_L or OpCode.CALLT or OpCode.SYSCALL or OpCode.CALLA)
            {
                if (instruction.CallSignature is { } sig)
                {
                    int pops = op == OpCode.CALLA ? 1 + sig.ArgumentCount : sig.ArgumentCount;
                    minDepth = Math.Max(0, baseMin - pops) + (sig.ReturnsValue ? 1 : 0);
                }
                else
                {
                    minDepth = 0;
                }
            }
            else if (IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect eff))
            {
                minDepth = eff.ClearsStack ? 0 : Math.Max(0, baseMin - eff.PopCount) + eff.PushCount;
            }
            else
            {
                minDepth = 0;
            }
        }

        savedDepths = PruneSavedDepthsAbove(savedDepths, minDepth);
    }

    private static void ExecuteInstructionCore(
        IrInstruction instruction,
        bool returnsValue,
        List<IrStackValue> stack,
        IrSlotValue[] locals,
        IrSlotValue[] args,
        int[] localGen,
        int[] argGen,
        ref bool isDynamic,
        ref int? topSavedDepth,
        ref ImmutableDictionary<int, int> savedDepths,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap,
        Func<int> allocateId)
    {
        OpCode op = instruction.OpCode;
        int defIdx = instruction.Index;
        int? previousSavedDepth = topSavedDepth;
        topSavedDepth = null;

        IrStackValue Fresh(IrValueKind kind, BigInteger? intConst = null, bool? boolConst = null, IrIntRange? intRange = null)
        {
            if (kind == IrValueKind.Integer && !intConst.HasValue && intRange is { IsConstant: true } exactRange)
            {
                intConst = exactRange.Min;
                intRange = null;
            }
            return new IrStackValue(allocateId(), kind, intConst, boolConst, DefiningInstructionIndex: defIdx, IntRange: intRange);
        }

        IrStackValue PopOne()
        {
            if (stack.Count > 0)
            {
                IrStackValue top = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                return top;
            }
            return new IrStackValue(allocateId(), IrValueKind.Unknown);
        }

        if (op == OpCode.INITSLOT)
        {
            List<IrStackValue> initConsumed = [.. stack];
            stack.Clear();
            consumedMap[defIdx] = initConsumed;
            producedMap[defIdx] = [];
            return;
        }

        if (op == OpCode.RET)
        {
            consumedMap[defIdx] = returnsValue && !isDynamic && stack.Count >= 1
                ? [stack[^1]]
                : [];
            producedMap[defIdx] = [];
            return;
        }

        if (op == OpCode.CLEAR)
        {
            List<IrStackValue> clearConsumed = [.. stack];
            stack.Clear();
            isDynamic = false;
            consumedMap[defIdx] = clearConsumed;
            producedMap[defIdx] = [];
            return;
        }

        if (op == OpCode.DEPTH)
        {
            // EvaluationStack is shared across call frames on NeoVM, so DEPTH's absolute runtime
            // integer value depends on the caller's stack depth and must not carry an IntConstant.
            // Track only the relative stack depth for matching compiler depth-restore loops.
            if (!isDynamic)
                topSavedDepth = stack.Count;
            IrStackValue val = Fresh(IrValueKind.Integer, intConst: null);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (IrOpStackEffect.TryDecodePushInteger(op, instruction.Operand.Span, out BigInteger pushedInt))
        {
            IrStackValue val = Fresh(IrValueKind.Integer, intConst: pushedInt);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op is OpCode.PUSHT or OpCode.PUSHF)
        {
            IrStackValue val = Fresh(IrValueKind.Boolean, boolConst: op == OpCode.PUSHT);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op == OpCode.PUSHNULL)
        {
            IrStackValue val = Fresh(IrValueKind.Null);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op == OpCode.PUSHA)
        {
            IrStackValue val = Fresh(IrValueKind.Pointer) with { PointerTarget = instruction.TargetFunction };
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op is OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4)
        {
            IrByteStringConstant? bsConst = IrOpStackEffect.TryDecodePushData(op, instruction.Operand, out ReadOnlyMemory<byte> payload) &&
                payload.Length <= (int)ExecutionEngineLimits.Default.MaxItemSize
                ? new IrByteStringConstant(payload)
                : null;
            IrStackValue val = Fresh(IrValueKind.ByteString) with { ByteStringConstant = bsConst };
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var slotKind, out bool isStore, out int slotIndex))
        {
            if (isStore)
            {
                IrStackValue stored = PopOne();
                if (slotKind == IrSlotKind.Local)
                {
                    if (slotIndex >= 0 && slotIndex < locals.Length)
                    {
                        locals[slotIndex] = IrSlotValue.FromStackValue(stored);
                        localGen[slotIndex]++;
                    }
                    savedDepths = previousSavedDepth is int sd
                        ? savedDepths.SetItem(slotIndex, sd)
                        : savedDepths.Remove(slotIndex);
                }
                else if (slotKind == IrSlotKind.Argument && slotIndex >= 0 && slotIndex < args.Length)
                {
                    args[slotIndex] = IrSlotValue.FromStackValue(stored);
                    argGen[slotIndex]++;
                }

                consumedMap[defIdx] = [stored];
                producedMap[defIdx] = [];
            }
            else
            {
                IrSlotValue loadedSlot = slotKind switch
                {
                    IrSlotKind.Local when slotIndex >= 0 && slotIndex < locals.Length => locals[slotIndex],
                    IrSlotKind.Argument when slotIndex >= 0 && slotIndex < args.Length => args[slotIndex],
                    _ => IrSlotValue.Unknown,
                };
                IrSlotRef? sourceSlot = slotKind switch
                {
                    IrSlotKind.Local when slotIndex >= 0 && slotIndex < localGen.Length => new IrSlotRef(IrSlotKind.Local, slotIndex, localGen[slotIndex]),
                    IrSlotKind.Argument when slotIndex >= 0 && slotIndex < argGen.Length => new IrSlotRef(IrSlotKind.Argument, slotIndex, argGen[slotIndex]),
                    _ => null,
                };
                IrStackValue loaded = new(
                    allocateId(),
                    loadedSlot.Kind,
                    loadedSlot.IntConstant,
                    loadedSlot.BoolConstant,
                    DefiningInstructionIndex: defIdx,
                    IntRange: loadedSlot.IntRange,
                    KnownNonNull: loadedSlot.KnownNonNull)
                {
                    ByteStringConstant = loadedSlot.ByteStringConstant,
                    PointerTarget = loadedSlot.PointerTarget,
                    LoadedStaticSlot = slotKind == IrSlotKind.Static ? slotIndex : null,
                    ObjectVtableSlotsMask = loadedSlot.ObjectVtableSlotsMask,
                    SourceSlot = sourceSlot,
                };
                stack.Add(loaded);
                consumedMap[defIdx] = [];
                producedMap[defIdx] = [loaded];
            }
            return;
        }

        // Stack permutations preserve existing SSA value identities where appropriate.
        switch (op)
        {
            case OpCode.DUP:
                {
                    IrStackValue a = PopOne();
                    stack.Add(a);
                    stack.Add(a);
                    consumedMap[defIdx] = [a];
                    producedMap[defIdx] = [a, a];
                    return;
                }
            case OpCode.OVER:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(a);
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [a, b, a];
                    return;
                }
            case OpCode.SWAP:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [b, a];
                    return;
                }
            case OpCode.TUCK:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    stack.Add(a);
                    stack.Add(b);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [b, a, b];
                    return;
                }
            case OpCode.NIP:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [b];
                    return;
                }
            case OpCode.ROT:
                {
                    IrStackValue c = PopOne();
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    stack.Add(c);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b, c];
                    producedMap[defIdx] = [b, c, a];
                    return;
                }
            case OpCode.REVERSE3:
                {
                    IrStackValue c = PopOne();
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(c);
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b, c];
                    producedMap[defIdx] = [c, b, a];
                    return;
                }
            case OpCode.REVERSE4:
                {
                    IrStackValue d = PopOne();
                    IrStackValue c = PopOne();
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(d);
                    stack.Add(c);
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b, c, d];
                    producedMap[defIdx] = [d, c, b, a];
                    return;
                }
        }

        // Calls and variable-count operations
        if (op is OpCode.CALL or OpCode.CALL_L or OpCode.CALLT or OpCode.SYSCALL or OpCode.CALLA)
        {
            bool invalidatesReceiverProvenance = op == OpCode.CALLT || (op == OpCode.SYSCALL && IsExternalExecutionSyscall(instruction));
            if (instruction.CallSignature is { } sig)
            {
                int popCount = op == OpCode.CALLA ? 1 + sig.ArgumentCount : sig.ArgumentCount;
                IrStackValue[] argsConsumed = PopMany(stack, popCount, allocateId);
                consumedMap[defIdx] = argsConsumed;
                if (sig.ReturnsValue)
                {
                    IrStackValue ret = Fresh(sig.ReturnValueKind);
                    stack.Add(ret);
                    producedMap[defIdx] = [ret];
                }
                else
                {
                    producedMap[defIdx] = [];
                }
            }
            else
            {
                List<IrStackValue> consumed = [.. stack];
                if (op == OpCode.CALLA && consumed.Count == 0)
                    consumed.Add(PopOne());
                isDynamic = true;
                stack.Clear();
                consumedMap[defIdx] = consumed;
                producedMap[defIdx] = [];
            }

            if (invalidatesReceiverProvenance)
                ClearObjectVtableProvenance(stack, locals, args);

            return;
        }

        if (op is OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP)
        {
            IrStackValue countVal = PopOne();
            IrValueKind resultKind = op switch
            {
                OpCode.PACK => IrValueKind.Array,
                OpCode.PACKSTRUCT => IrValueKind.Struct,
                _ => IrValueKind.Map,
            };

            if (countVal.IntConstant is { } count && count >= 0 && count <= 1024)
            {
                int itemCount = op == OpCode.PACKMAP ? 2 * (int)count : (int)count;
                IrStackValue[] items = PopMany(stack, itemCount, allocateId);
                // NeoVM PACK/PACKSTRUCT pops elements top-down into index 0..count-1, so items[0]
                // (the bottom-most element of the packed slice) lands at index count-1 (the vtable slot).
                ulong vtableMask = op is OpCode.PACK or OpCode.PACKSTRUCT &&
                    itemCount >= 1 &&
                    items[0].LoadedStaticSlot is int s &&
                    s >= 0 && s < 64
                    ? (1UL << s)
                    : 0;
                IrStackValue packed = Fresh(resultKind) with { ObjectVtableSlotsMask = vtableMask };
                stack.Add(packed);
                consumedMap[defIdx] = [.. items, countVal];
                producedMap[defIdx] = [packed];
            }
            else
            {
                List<IrStackValue> consumed = [.. stack, countVal];
                isDynamic = true;
                stack.Clear();
                IrStackValue packed = Fresh(resultKind);
                stack.Add(packed);
                consumedMap[defIdx] = consumed;
                producedMap[defIdx] = [packed];
            }
            return;
        }

        if (op == OpCode.PICK)
        {
            IrStackValue indexVal = PopOne();
            if (indexVal.IntConstant is { } idx && idx >= 0 && idx < stack.Count)
            {
                IrStackValue picked = stack[stack.Count - 1 - (int)idx];
                stack.Add(picked);
                consumedMap[defIdx] = [picked, indexVal];
                producedMap[defIdx] = [picked];
            }
            else
            {
                List<IrStackValue> consumed = [.. stack, indexVal];
                IrStackValue picked = Fresh(IrValueKind.Unknown);
                stack.Add(picked);
                consumedMap[defIdx] = consumed;
                producedMap[defIdx] = [picked];
            }
            return;
        }

        if (op is OpCode.ROLL or OpCode.XDROP or OpCode.REVERSEN)
        {
            if (isDynamic || stack.Count < 1)
            {
                IrStackValue topDyn = PopOne();
                List<IrStackValue> consumedDyn = [.. stack, topDyn];
                isDynamic = true;
                stack.Clear();
                consumedMap[defIdx] = consumedDyn;
                producedMap[defIdx] = [];
                return;
            }

            IrStackValue countVal = PopOne();
            if (countVal.IntConstant is { } nBig && nBig >= 0)
            {
                if (op == OpCode.ROLL && nBig < stack.Count)
                {
                    int n = (int)nBig;
                    int pos = stack.Count - 1 - n;
                    IrStackValue rolled = stack[pos];
                    if (n == 0)
                    {
                        consumedMap[defIdx] = [countVal];
                        producedMap[defIdx] = [];
                    }
                    else
                    {
                        IrStackValue[] slice = stack.GetRange(pos, n + 1).ToArray();
                        stack.RemoveAt(pos);
                        stack.Add(rolled);
                        IrStackValue[] outSlice = stack.GetRange(pos, n + 1).ToArray();
                        consumedMap[defIdx] = [.. slice, countVal];
                        producedMap[defIdx] = outSlice;
                    }
                    return;
                }
                if (op == OpCode.XDROP && nBig < stack.Count)
                {
                    int n = (int)nBig;
                    int pos = stack.Count - 1 - n;
                    IrStackValue dropped = stack[pos];
                    stack.RemoveAt(pos);
                    consumedMap[defIdx] = [dropped, countVal];
                    producedMap[defIdx] = [];
                    return;
                }
                if (op == OpCode.REVERSEN && nBig <= stack.Count)
                {
                    int n = (int)nBig;
                    if (n <= 1)
                    {
                        consumedMap[defIdx] = [countVal];
                        producedMap[defIdx] = [];
                    }
                    else
                    {
                        int start = stack.Count - n;
                        IrStackValue[] before = stack.GetRange(start, n).ToArray();
                        stack.Reverse(start, n);
                        IrStackValue[] after = stack.GetRange(start, n).ToArray();
                        consumedMap[defIdx] = [.. before, countVal];
                        producedMap[defIdx] = after;
                    }
                    return;
                }

                // Out-of-bounds constant index faults at runtime.
                List<IrStackValue> oobConsumed = [.. stack, countVal];
                isDynamic = true;
                stack.Clear();
                consumedMap[defIdx] = oobConsumed;
                producedMap[defIdx] = [];
                return;
            }

            // Non-constant count/index still has a fixed static stack-height delta:
            // ROLL and REVERSEN are net -1 (count popped), XDROP is net -2 (count + target popped).
            if (op == OpCode.XDROP)
            {
                if (stack.Count < 1)
                {
                    isDynamic = true;
                    stack.Clear();
                    consumedMap[defIdx] = [countVal];
                    producedMap[defIdx] = [];
                    return;
                }
                IrStackValue extra = PopOne();
                consumedMap[defIdx] = [.. stack, extra, countVal];
            }
            else if (op == OpCode.ROLL && stack.Count < 1)
            {
                isDynamic = true;
                stack.Clear();
                consumedMap[defIdx] = [countVal];
                producedMap[defIdx] = [];
                return;
            }
            else
            {
                consumedMap[defIdx] = [.. stack, countVal];
            }

            IrStackValue[] replaced = new IrStackValue[stack.Count];
            for (int r = 0; r < stack.Count; r++)
            {
                IrStackValue freshUnknown = Fresh(IrValueKind.Unknown);
                stack[r] = freshUnknown;
                replaced[r] = freshUnknown;
            }
            producedMap[defIdx] = replaced;
            return;
        }

        if (op == OpCode.UNPACK)
        {
            IrStackValue top = PopOne();
            List<IrStackValue> consumed = [.. stack, top];
            isDynamic = true;
            stack.Clear();
            consumedMap[defIdx] = consumed;
            producedMap[defIdx] = [];
            return;
        }

        if (!IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect effect))
        {
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [];
            return;
        }

        IrStackValue[] inputs = PopMany(stack, effect.PopCount, allocateId);
        consumedMap[defIdx] = inputs;

        if (effect.PushCount == 0)
        {
            producedMap[defIdx] = [];
            return;
        }

        IrStackValue result = EvaluateResultValue(instruction, inputs, Fresh);
        stack.Add(result);
        producedMap[defIdx] = [result];
    }

    private static IrStackValue[] PopMany(List<IrStackValue> stack, int count, Func<int> allocateId)
    {
        if (count <= 0)
            return [];

        IrStackValue[] result = new IrStackValue[count];
        for (int i = count - 1; i >= 0; i--)
        {
            if (stack.Count > 0)
            {
                result[i] = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                result[i] = new IrStackValue(allocateId(), IrValueKind.Unknown);
            }
        }
        return result;
    }

    internal static bool IsExternalExecutionSyscall(IrInstruction ins)
    {
        if (ins.InteropMethodName is "System.Contract.Call" or "System.Runtime.LoadScript")
            return true;
        if (ins.Operand.Length < 4)
            return true;
        uint hash = BinaryPrimitives.ReadUInt32LittleEndian(ins.Operand.Span);
        return hash == ApplicationEngine.System_Contract_Call.Hash ||
               hash == ApplicationEngine.System_Runtime_LoadScript.Hash ||
               !ApplicationEngine.Services.ContainsKey(hash);
    }

    private static void ClearObjectVtableProvenance(List<IrStackValue> stack, IrSlotValue[] locals, IrSlotValue[] args)
    {
        for (int i = 0; i < stack.Count; i++)
        {
            if (stack[i].ObjectVtableSlotsMask != 0)
                stack[i] = stack[i] with { ObjectVtableSlotsMask = 0 };
        }
        for (int i = 0; i < locals.Length; i++)
        {
            if (locals[i].ObjectVtableSlotsMask != 0)
                locals[i] = locals[i] with { ObjectVtableSlotsMask = 0 };
        }
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].ObjectVtableSlotsMask != 0)
                args[i] = args[i] with { ObjectVtableSlotsMask = 0 };
        }
    }

}
