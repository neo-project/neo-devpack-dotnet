// Copyright (C) 2015-2026 The Neo Project.
//
// IrPriceGuidedRewriter.Conversions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography.ECC;
using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;

namespace Neo.Compiler.IR;

internal static partial class IrPriceGuidedRewriter
{
    private static bool TryRewriteConvert(
        int srcIndex,
        List<IrInstruction> src,
        IrOptimizer.MutableBlock block,
        IrInstruction ins,
        List<IrInstruction> dst,
        IrFunctionDataFlow flow,
        Dictionary<int, IrInstruction> defByIndex,
        Dictionary<int, HashSet<IrInstruction>> origBlockSets,
        int[] localWrites,
        List<(int BlockId, IrInstruction LoadIns)>[] localReadsBySlot,
        HashSet<int> elidedConvertValueIds,
        ref int conversionsRemoved,
        ref int instructionsEliminated,
        ref int instructionsRewritten)
    {
        if (ConsumesElidedConvert(ins, flow, elidedConvertValueIds))
            return false;

        StackItemType targetType = (StackItemType)ins.Operand.Span[0];
        if (!Enum.IsDefined(typeof(StackItemType), targetType) ||
            targetType is StackItemType.Any or StackItemType.Pointer)
        {
            return false;
        }

        if (flow.GetConsumedValues(ins) is not [var input])
            return false;

        IrSequenceCost convCost = IrOpCodeCostModel.GetInstructionCost(ins);

        // 1. Null.ConvertTo returns Null unchanged for every defined non-Any target type.
        if (input.Kind == IrValueKind.Null)
        {
            conversionsRemoved++;
            instructionsEliminated++;
            return true;
        }

        // 2. Identity CONVERT for all 8 concrete StackItemTypes (StackItem.ConvertTo returns this when type == Type).
        IrValueKind targetKind = IrValueKindExtensions.FromStackItemType(targetType);
        if (targetKind != IrValueKind.Unknown && input.Kind == targetKind)
        {
            conversionsRemoved++;
            instructionsEliminated++;
            return true;
        }

        // 3. Compile-time constant / pure-producer CONVERT folding.
        if (dst.Count >= 1 && CanDropPureProducer(dst[^1].OpCode))
        {
            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(dst[^1]) + convCost;

            if (targetType == StackItemType.Integer && dst[^1].OpCode is OpCode.PUSHT or OpCode.PUSHF)
            {
                OpCode intOp = dst[^1].OpCode == OpCode.PUSHT ? OpCode.PUSH1 : OpCode.PUSH0;
                if (IrOpCodeCostModel.GetInstructionCost(intOp).IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: intOp, operand: ReadOnlyMemory<byte>.Empty);
                    conversionsRemoved++;
                    instructionsEliminated++;
                    return true;
                }
            }

            if (targetType == StackItemType.ByteString && dst[^1].OpCode is OpCode.PUSHT or OpCode.PUSHF)
            {
                byte[] boolBytes = [0x01, dst[^1].OpCode == OpCode.PUSHT ? (byte)1 : (byte)0];
                if (IrOpCodeCostModel.GetInstructionCost(OpCode.PUSHDATA1, boolBytes).IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: OpCode.PUSHDATA1, operand: boolBytes);
                    conversionsRemoved++;
                    instructionsEliminated++;
                    return true;
                }
            }

            if (targetType == StackItemType.ByteString &&
                IrOpStackEffect.TryDecodePushInteger(dst[^1].OpCode, dst[^1].Operand.Span, out BigInteger intConst))
            {
                byte[] raw = intConst.IsZero ? [] : intConst.ToByteArray();
                if (raw.Length <= byte.MaxValue)
                {
                    byte[] pdOpnd = new byte[1 + raw.Length];
                    pdOpnd[0] = (byte)raw.Length;
                    raw.CopyTo(pdOpnd.AsSpan(1));
                    if (IrOpCodeCostModel.GetInstructionCost(OpCode.PUSHDATA1, pdOpnd).IsStrictlyCheaperThan(curCost))
                    {
                        dst[^1] = dst[^1].CloneWith(opCode: OpCode.PUSHDATA1, operand: pdOpnd);
                        conversionsRemoved++;
                        instructionsEliminated++;
                        return true;
                    }
                }
            }

            if (targetType == StackItemType.Integer &&
                IrOpStackEffect.TryDecodePushData(dst[^1].OpCode, dst[^1].Operand, out ReadOnlyMemory<byte> bsPayload) &&
                bsPayload.Length <= Integer.MaxSize)
            {
                BigInteger parsed = new(bsPayload.Span);
                if (IrOpStackEffect.TryEncodePushInteger(parsed, out OpCode pushOp, out ReadOnlyMemory<byte> pushOpnd) &&
                    IrOpCodeCostModel.GetInstructionCost(pushOp, pushOpnd.Span).IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: pushOp, operand: pushOpnd);
                    conversionsRemoved++;
                    instructionsEliminated++;
                    return true;
                }
            }

            if (targetType == StackItemType.Boolean && TryGetBoolTruthiness(input, out bool truthVal))
            {
                OpCode boolOp = truthVal ? OpCode.PUSHT : OpCode.PUSHF;
                if (IrOpCodeCostModel.GetInstructionCost(boolOp).IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty);
                    conversionsRemoved++;
                    instructionsEliminated++;
                    return true;
                }
            }
        }

        // 4. Consumer-driven CONVERT Boolean elimination (0 GAS in both eras, -2 B).
        if (targetType == StackItemType.Boolean &&
            flow.GetProducedValues(ins) is [var boolConvOut])
        {
            bool nonFaultingBool =
                IrOptimizer.IsNonFaultingBooleanKind(input.Kind) ||
                input.Kind == IrValueKind.Buffer ||
                (input.Kind == IrValueKind.ByteString && input.ByteStringConstant is { } bs && bs.Bytes.Length <= Integer.MaxSize);

            if (nonFaultingBool &&
                AllBlockUsesValid(origBlockSets[block.Id], boolConvOut.Id, flow, IsBoolConsumer))
            {
                MarkElidedConvert(boolConvOut.Id, flow, localWrites, localReadsBySlot, elidedConvertValueIds);
                conversionsRemoved++;
                instructionsEliminated++;
                return true;
            }

            // Possibly-faulting input: only elide when the sole consumer immediately pops it.
            if (!nonFaultingBool &&
                srcIndex + 1 < src.Count &&
                !flow.HasPhiUse(boolConvOut.Id) &&
                flow.GetUses(boolConvOut.Id) is [var nextBoolIns] &&
                ReferenceEquals(nextBoolIns, src[srcIndex + 1]) &&
                (nextBoolIns.OpCode is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L or OpCode.NOT or OpCode.ASSERT ||
                 (nextBoolIns.OpCode is OpCode.BOOLAND or OpCode.BOOLOR &&
                  flow.GetConsumedValues(nextBoolIns) is [var b0, var b1] &&
                  b1.Id == boolConvOut.Id && b0.Id != boolConvOut.Id)))
            {
                MarkElidedConvert(boolConvOut.Id, flow, localWrites, localReadsBySlot, elidedConvertValueIds);
                conversionsRemoved++;
                instructionsEliminated++;
                return true;
            }
        }

        // 5. Surviving Integer -> CONVERT Boolean -> NZ (cheaper in both eras, -1 B).
        if (targetType == StackItemType.Boolean && input.Kind == IrValueKind.Integer)
        {
            IrSequenceCost nzCost = IrOpCodeCostModel.GetInstructionCost(OpCode.NZ);
            if (nzCost.IsStrictlyCheaperThan(convCost))
            {
                dst.Add(ins.CloneWith(opCode: OpCode.NZ, operand: ReadOnlyMemory<byte>.Empty));
                conversionsRemoved++;
                instructionsRewritten++;
                return true;
            }
        }

        // 6. Consumer-driven CONVERT Integer elimination (never on Buffer, which lacks GetInteger()).
        if (targetType == StackItemType.Integer &&
            flow.GetProducedValues(ins) is [var intConvOut])
        {
            if (input.Kind == IrValueKind.Boolean &&
                AllBlockUsesValid(origBlockSets[block.Id], intConvOut.Id, flow, IsBoolToIntConsumer))
            {
                MarkElidedConvert(intConvOut.Id, flow, localWrites, localReadsBySlot, elidedConvertValueIds);
                conversionsRemoved++;
                instructionsEliminated++;
                return true;
            }

            if (input.Kind == IrValueKind.ByteString &&
                srcIndex + 1 < src.Count &&
                !flow.HasPhiUse(intConvOut.Id) &&
                flow.GetUses(intConvOut.Id) is [var nextIntIns] &&
                ReferenceEquals(nextIntIns, src[srcIndex + 1]) &&
                IsByteStringIntConsumer(nextIntIns, intConvOut.Id, flow))
            {
                MarkElidedConvert(intConvOut.Id, flow, localWrites, localReadsBySlot, elidedConvertValueIds);
                conversionsRemoved++;
                instructionsEliminated++;
                return true;
            }
        }

        // 7. Unaliased Buffer -> CONVERT ByteString and read-only ByteString -> CONVERT Buffer elision.
        bool isElidableBufferToByteString =
            targetType == StackItemType.ByteString &&
            input.Kind == IrValueKind.Buffer &&
            input.DefiningInstructionIndex is int defIdx &&
            defByIndex.TryGetValue(defIdx, out var defIns) &&
            IsFreshBufferProducer(defIns, flow, elidedConvertValueIds) &&
            !flow.HasPhiUse(input.Id) &&
            flow.GetUses(input.Id).Count == 1;

        bool isElidableByteStringToBuffer =
            targetType == StackItemType.Buffer &&
            input.Kind == IrValueKind.ByteString;

        if ((isElidableBufferToByteString || isElidableByteStringToBuffer) &&
            flow.GetProducedValues(ins) is [var spanOut] &&
            (AllBlockUsesValid(origBlockSets[block.Id], spanOut.Id, flow, IsReadOnlyByteConsumer) ||
             AllLocalReadsValid(block.Id, spanOut.Id, flow, origBlockSets, localWrites, localReadsBySlot, IsReadOnlyByteConsumer)))
        {
            MarkElidedConvert(spanOut.Id, flow, localWrites, localReadsBySlot, elidedConvertValueIds);
            conversionsRemoved++;
            instructionsEliminated++;
            return true;
        }

        return false;
    }

    private static bool IsFreshBufferProducer(
        IrInstruction defIns,
        IrFunctionDataFlow flow,
        HashSet<int> elidedConvertValueIds)
    {
        if (defIns.OpCode is OpCode.CAT or OpCode.SUBSTR or OpCode.LEFT or OpCode.RIGHT or OpCode.NEWBUFFER)
            return true;

        // Buffer.ConvertTo(Buffer) returns the existing mutable instance rather than allocating;
        // only conversions from proven NeoVM PrimitiveType inputs allocate a brand-new Buffer.
        if (defIns.OpCode == OpCode.CONVERT &&
            !ConsumesElidedConvert(defIns, flow, elidedConvertValueIds) &&
            flow.GetConsumedValues(defIns) is [var src] &&
            src.Kind is IrValueKind.Boolean or IrValueKind.Integer or IrValueKind.ByteString)
        {
            return true;
        }

        return false;
    }

    private static bool ConsumesElidedConvert(
        IrInstruction ins,
        IrFunctionDataFlow flow,
        HashSet<int> elidedConvertValueIds)
    {
        if (elidedConvertValueIds.Count == 0)
            return false;

        foreach (IrStackValue v in flow.GetConsumedValues(ins))
        {
            if (elidedConvertValueIds.Contains(v.Id))
                return true;
        }
        return false;
    }

    private static void MarkElidedConvert(
        int valueId,
        IrFunctionDataFlow flow,
        int[] localWrites,
        List<(int BlockId, IrInstruction LoadIns)>[] localReadsBySlot,
        HashSet<int> elidedConvertValueIds)
    {
        elidedConvertValueIds.Add(valueId);
        if (localWrites.Length > 0 &&
            flow.GetUses(valueId) is [var stIns] &&
            IrOpStackEffect.TryDecodeSlotAccess(stIns.OpCode, stIns.Operand.Span, out var sk, out bool isSt, out int slot) &&
            sk == IrSlotKind.Local && isSt && slot >= 0 && slot < localWrites.Length && localWrites[slot] == 1)
        {
            foreach (var (_, ldIns) in localReadsBySlot[slot])
            {
                if (flow.GetProducedValues(ldIns) is [var ldVal])
                    elidedConvertValueIds.Add(ldVal.Id);
            }
        }
    }

    private static bool TryGetBoolTruthiness(IrStackValue input, out bool truthVal)
    {
        switch (input.Kind)
        {
            case IrValueKind.Array:
            case IrValueKind.Struct:
            case IrValueKind.Map:
            case IrValueKind.Buffer:
            case IrValueKind.Pointer:
            case IrValueKind.InteropInterface:
                truthVal = true;
                return true;
            case IrValueKind.ByteString when input.ByteStringConstant is { } bs && bs.Bytes.Length <= Integer.MaxSize:
                truthVal = bs.Bytes.Span.ContainsAnyExcept((byte)0);
                return true;
            default:
                truthVal = false;
                return false;
        }
    }

    private static bool AllBlockUsesValid(
        HashSet<IrInstruction> blockSet,
        int valueId,
        IrFunctionDataFlow flow,
        Func<IrInstruction, int, IrFunctionDataFlow, bool> isValidConsumer)
    {
        if (flow.HasPhiUse(valueId))
            return false;

        IReadOnlyList<IrInstruction> uses = flow.GetUses(valueId);
        if (uses.Count == 0)
            return false;

        int netConsumed = 0;
        bool sawRealConsumer = false;
        HashSet<IrInstruction> seenInstructions = new(ReferenceEqualityComparer.Instance);

        foreach (IrInstruction u in uses)
        {
            if (!seenInstructions.Add(u))
                continue;
            if (!blockSet.Contains(u))
                return false;

            int pops = 0;
            foreach (IrStackValue v in flow.GetConsumedValues(u))
            {
                if (v.Id == valueId)
                    pops++;
            }
            if (pops <= 0)
                return false;

            int pushes = 0;
            foreach (IrStackValue v in flow.GetProducedValues(u))
            {
                if (v.Id == valueId)
                    pushes++;
            }

            netConsumed += pops - pushes;

            if (u.OpCode is OpCode.DUP or OpCode.OVER or OpCode.SWAP or OpCode.TUCK or OpCode.ROT or OpCode.REVERSE3 or OpCode.REVERSE4 or OpCode.NIP)
                continue;

            if (pushes != 0 || !isValidConsumer(u, valueId, flow))
                return false;

            sawRealConsumer = true;
        }

        return sawRealConsumer && netConsumed == 1;
    }

    private static bool AllLocalReadsValid(
        int defBlockId,
        int valueId,
        IrFunctionDataFlow flow,
        Dictionary<int, HashSet<IrInstruction>> origBlockSets,
        int[] localWrites,
        List<(int BlockId, IrInstruction LoadIns)>[] localReadsBySlot,
        Func<IrInstruction, int, IrFunctionDataFlow, bool> isValidConsumer)
    {
        if (localWrites.Length == 0 || flow.HasPhiUse(valueId))
            return false;

        if (flow.GetUses(valueId) is not [var stIns] || !origBlockSets[defBlockId].Contains(stIns))
            return false;

        if (!IrOpStackEffect.TryDecodeSlotAccess(stIns.OpCode, stIns.Operand.Span, out var sk, out bool isSt, out int slot) ||
            sk != IrSlotKind.Local || !isSt || slot < 0 || slot >= localWrites.Length || localWrites[slot] != 1)
        {
            return false;
        }

        var reads = localReadsBySlot[slot];
        if (reads.Count == 0)
            return false;

        foreach (var (readBlockId, ldIns) in reads)
        {
            if (flow.GetProducedValues(ldIns) is not [var ldVal])
                return false;
            if (!AllBlockUsesValid(origBlockSets[readBlockId], ldVal.Id, flow, isValidConsumer))
                return false;
        }

        return true;
    }

    private static bool IsBoolConsumer(IrInstruction u, int valueId, IrFunctionDataFlow flow)
    {
        if (u.OpCode is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L or
            OpCode.NOT or OpCode.BOOLAND or OpCode.BOOLOR or OpCode.ASSERT or OpCode.DROP)
        {
            return true;
        }

        if (u.OpCode == OpCode.ASSERTMSG)
            return flow.GetConsumedValues(u) is [var cond, var msg] && cond.Id == valueId && msg.Id != valueId;

        if (u.OpCode == OpCode.SYSCALL)
            return AllSyscallParamsMatch(u, valueId, flow, static p => !p.IsArray && p.Type == typeof(bool));

        return false;
    }

    private static bool IsBoolToIntConsumer(IrInstruction u, int valueId, IrFunctionDataFlow flow)
    {
        if (u.OpCode is OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD or
            OpCode.POW or OpCode.SQRT or OpCode.MODMUL or OpCode.MODPOW or
            OpCode.SHL or OpCode.SHR or OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.INVERT or
            OpCode.INC or OpCode.DEC or OpCode.NEGATE or OpCode.ABS or OpCode.SIGN or OpCode.NZ or
            OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE or
            OpCode.MIN or OpCode.MAX or OpCode.WITHIN or
            OpCode.JMPEQ or OpCode.JMPEQ_L or OpCode.JMPNE or OpCode.JMPNE_L or
            OpCode.JMPLT or OpCode.JMPLT_L or OpCode.JMPLE or OpCode.JMPLE_L or
            OpCode.JMPGT or OpCode.JMPGT_L or OpCode.JMPGE or OpCode.JMPGE_L or
            OpCode.NEWARRAY or OpCode.NEWARRAY_T or OpCode.NEWSTRUCT or OpCode.NEWBUFFER or OpCode.DROP)
        {
            return true;
        }

        if (u.OpCode == OpCode.SYSCALL)
        {
            return AllSyscallParamsMatch(u, valueId, flow, static p =>
                !p.IsArray && IsInteropIntegerType(p.IsEnum ? p.Type.GetEnumUnderlyingType() : p.Type));
        }

        return false;
    }

    private static bool IsByteStringIntConsumer(IrInstruction u, int valueId, IrFunctionDataFlow flow)
    {
        if (u.OpCode is OpCode.INC or OpCode.DEC or OpCode.NEGATE or OpCode.ABS or OpCode.SIGN or
            OpCode.INVERT or OpCode.NZ or OpCode.SQRT or
            OpCode.NEWARRAY or OpCode.NEWARRAY_T or OpCode.NEWSTRUCT or OpCode.NEWBUFFER)
        {
            return true;
        }

        if (u.OpCode is OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD or
            OpCode.AND or OpCode.OR or OpCode.XOR or
            OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL or OpCode.MIN or OpCode.MAX or
            OpCode.JMPEQ or OpCode.JMPEQ_L or OpCode.JMPNE or OpCode.JMPNE_L or
            OpCode.JMPLT or OpCode.JMPLT_L or OpCode.JMPLE or OpCode.JMPLE_L or
            OpCode.JMPGT or OpCode.JMPGT_L or OpCode.JMPGE or OpCode.JMPGE_L)
        {
            return flow.GetConsumedValues(u) is [var i0, var i1] && i1.Id == valueId && i0.Id != valueId;
        }

        return false;
    }

    private static bool IsReadOnlyByteConsumer(IrInstruction u, int valueId, IrFunctionDataFlow flow)
    {
        if (u.OpCode is OpCode.CAT or OpCode.SIZE or OpCode.ISNULL or OpCode.DROP or OpCode.ABORTMSG)
            return true;

        if (u.OpCode == OpCode.ASSERTMSG)
            return flow.GetConsumedValues(u) is [var cond, var msg] && msg.Id == valueId && cond.Id != valueId;

        if (u.OpCode is OpCode.SUBSTR or OpCode.LEFT or OpCode.RIGHT)
            return MatchesOnlyOperandAt(flow.GetConsumedValues(u), valueId, requiredIndex: 0);

        if (u.OpCode == OpCode.MEMCPY)
            return MatchesOnlyOperandAt(flow.GetConsumedValues(u), valueId, requiredIndex: 2);

        if (u.OpCode == OpCode.SYSCALL)
        {
            return AllSyscallParamsMatch(u, valueId, flow, static p =>
                !p.IsArray &&
                (p.Type == typeof(byte[]) ||
                 p.Type == typeof(ReadOnlyMemory<byte>) ||
                 p.Type == typeof(string) ||
                 p.Type == typeof(UInt160) ||
                 p.Type == typeof(UInt256) ||
                 p.Type == typeof(ECPoint)));
        }

        return false;
    }

    private static bool MatchesOnlyOperandAt(IReadOnlyList<IrStackValue> consumed, int valueId, int requiredIndex)
    {
        if (consumed.Count <= requiredIndex || consumed[requiredIndex].Id != valueId)
            return false;
        for (int k = 0; k < consumed.Count; k++)
        {
            if (k != requiredIndex && consumed[k].Id == valueId)
                return false;
        }
        return true;
    }

    private static bool AllSyscallParamsMatch(
        IrInstruction u,
        int valueId,
        IrFunctionDataFlow flow,
        Func<InteropParameterDescriptor, bool> predicate)
    {
        if (u.Operand.Length < 4)
            return false;
        uint hash = BinaryPrimitives.ReadUInt32LittleEndian(u.Operand.Span);
        if (!ApplicationEngine.Services.TryGetValue(hash, out InteropDescriptor? desc))
            return false;

        IReadOnlyList<IrStackValue> consumed = flow.GetConsumedValues(u);
        int paramCount = desc.Parameters.Count;
        if (consumed.Count != paramCount)
            return false;

        bool matched = false;
        for (int k = 0; k < paramCount; k++)
        {
            if (consumed[k].Id != valueId)
                continue;
            matched = true;
            InteropParameterDescriptor param = desc.Parameters[paramCount - 1 - k];
            if (!predicate(param))
                return false;
        }
        return matched;
    }

    private static bool IsInteropIntegerType(Type type) =>
        type == typeof(sbyte) ||
        type == typeof(byte) ||
        type == typeof(short) ||
        type == typeof(ushort) ||
        type == typeof(int) ||
        type == typeof(uint) ||
        type == typeof(long) ||
        type == typeof(ulong) ||
        type == typeof(BigInteger);
}
