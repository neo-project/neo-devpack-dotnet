// Copyright (C) 2015-2026 The Neo Project.
//
// IrOpCodeCostModel.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.IR;

/// <summary>
/// Represents the static execution cost of a NeoVM instruction sequence across both
/// pre-Huyao (<see cref="ApplicationEngine.OpCodePriceTable"/> in datoshi) and Huyao hardfork
/// base weights (in picoGAS), breaking ties by encoded byte size and instruction count.
/// </summary>
public readonly record struct IrSequenceCost(
    long GasPrice,
    long HuyaoWeight,
    int ByteSize,
    int InstructionCount) : IComparable<IrSequenceCost>
{
    public static IrSequenceCost Zero => default;

    public static IrSequenceCost operator +(IrSequenceCost left, IrSequenceCost right)
        => new(
            left.GasPrice + right.GasPrice,
            left.HuyaoWeight + right.HuyaoWeight,
            left.ByteSize + right.ByteSize,
            left.InstructionCount + right.InstructionCount);

    public static IrSequenceCost operator -(IrSequenceCost left, IrSequenceCost right)
        => new(
            left.GasPrice - right.GasPrice,
            left.HuyaoWeight - right.HuyaoWeight,
            left.ByteSize - right.ByteSize,
            left.InstructionCount - right.InstructionCount);

    public int CompareTo(IrSequenceCost other)
    {
        int cmp = HuyaoWeight.CompareTo(other.HuyaoWeight);
        if (cmp != 0)
            return cmp;
        cmp = GasPrice.CompareTo(other.GasPrice);
        if (cmp != 0)
            return cmp;
        cmp = ByteSize.CompareTo(other.ByteSize);
        if (cmp != 0)
            return cmp;
        return InstructionCount.CompareTo(other.InstructionCount);
    }

    public bool IsStrictlyCheaperThan(IrSequenceCost current, int maxExtraBytes = 0)
        => ByteSize <= current.ByteSize + maxExtraBytes &&
           GasPrice <= current.GasPrice &&
           HuyaoWeight <= current.HuyaoWeight &&
           (GasPrice < current.GasPrice ||
            HuyaoWeight < current.HuyaoWeight ||
            ByteSize < current.ByteSize ||
            InstructionCount < current.InstructionCount);
}

/// <summary>
/// Dual-era NeoVM opcode-price cost model backed by <see cref="ApplicationEngine.OpCodePriceTable"/>
/// and the Huyao hardfork base opcode weights. Used by price-guided IR optimization passes and
/// comparison reporting to select the cheapest semantically equivalent bytecode sequence without
/// regressing either pricing era.
/// </summary>
public static class IrOpCodeCostModel
{
    private const long HuyaoConvertBufferWeight = 3417;
    private const long HuyaoConvertArrayWeight = 3218;
    private const long HuyaoInitSlotPerSlotWeight = 160;

    private static readonly long[] HuyaoBaseWeights = BuildHuyaoBaseWeights();

    public static long GetOpCodePrice(OpCode opCode)
        => ApplicationEngine.OpCodePriceTable[(byte)opCode];

    // Without stack information CONVERT uses the generic base weight. The VM
    // selects the specialized price from both types, never from the target alone.
    internal static IrSequenceCost GetConversionCost(IrValueKind source, StackItemType target)
    {
        long weight = (source, target) switch
        {
            (IrValueKind.ByteString, StackItemType.Buffer) or
            (IrValueKind.Buffer, StackItemType.ByteString) => HuyaoConvertBufferWeight,
            (IrValueKind.Array, StackItemType.Struct) or
            (IrValueKind.Struct, StackItemType.Array) => HuyaoConvertArrayWeight,
            _ => GetHuyaoBaseWeight(OpCode.CONVERT),
        };
        return new(GetOpCodePrice(OpCode.CONVERT), weight, 2, 1);
    }

    public static long GetHuyaoBaseWeight(OpCode opCode, ReadOnlySpan<byte> operand = default)
    {
        long baseWeight = HuyaoBaseWeights[(byte)opCode];
        if (opCode == OpCode.INITSLOT && operand.Length >= 2)
            return baseWeight + HuyaoInitSlotPerSlotWeight * (operand[0] + operand[1]);
        if (opCode == OpCode.INITSSLOT && operand.Length >= 1)
            return baseWeight + HuyaoInitSlotPerSlotWeight * operand[0];
        return baseWeight;
    }

    public static IrSequenceCost GetInstructionCost(OpCode opCode, int operandLength = 0)
        => new(GetOpCodePrice(opCode), GetHuyaoBaseWeight(opCode), 1 + operandLength, 1);

    public static IrSequenceCost GetInstructionCost(OpCode opCode, ReadOnlySpan<byte> operand)
        => new(GetOpCodePrice(opCode), GetHuyaoBaseWeight(opCode, operand), 1 + operand.Length, 1);

    public static IrSequenceCost GetInstructionCost(IrInstruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        ReadOnlySpan<byte> operand = instruction.Operand.Span;
        return new(GetOpCodePrice(instruction.OpCode), GetHuyaoBaseWeight(instruction.OpCode, operand), 1 + operand.Length, 1);
    }

    public static IrSequenceCost MeasureSequence(ReadOnlySpan<IrInstruction> instructions)
    {
        long gas = 0;
        long huyao = 0;
        int bytes = 0;
        for (int i = 0; i < instructions.Length; i++)
        {
            IrInstruction ins = instructions[i];
            ReadOnlySpan<byte> operand = ins.Operand.Span;
            gas += GetOpCodePrice(ins.OpCode);
            huyao += GetHuyaoBaseWeight(ins.OpCode, operand);
            bytes += 1 + operand.Length;
        }
        return new IrSequenceCost(gas, huyao, bytes, instructions.Length);
    }

    public static IrSequenceCost MeasureSequence(IReadOnlyList<IrInstruction> instructions)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        long gas = 0;
        long huyao = 0;
        int bytes = 0;
        for (int i = 0; i < instructions.Count; i++)
        {
            IrInstruction ins = instructions[i];
            ReadOnlySpan<byte> operand = ins.Operand.Span;
            gas += GetOpCodePrice(ins.OpCode);
            huyao += GetHuyaoBaseWeight(ins.OpCode, operand);
            bytes += 1 + operand.Length;
        }
        return new IrSequenceCost(gas, huyao, bytes, instructions.Count);
    }

    public static IrSequenceCost MeasureFunction(IrFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        long gas = 0;
        long huyao = 0;
        int bytes = 0;
        int count = 0;
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            IrSequenceCost blockCost = MeasureSequence(block.Instructions);
            gas += blockCost.GasPrice;
            huyao += blockCost.HuyaoWeight;
            bytes += blockCost.ByteSize;
            count += blockCost.InstructionCount;
        }
        return new IrSequenceCost(gas, huyao, bytes, count);
    }

    public static IrSequenceCost MeasureModule(IrModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        long gas = 0;
        long huyao = 0;
        int bytes = 0;
        int count = 0;
        foreach (IrFunction function in module.Functions)
        {
            IrSequenceCost fnCost = MeasureFunction(function);
            gas += fnCost.GasPrice;
            huyao += fnCost.HuyaoWeight;
            bytes += fnCost.ByteSize;
            count += fnCost.InstructionCount;
        }
        return new IrSequenceCost(gas, huyao, bytes, count);
    }

    public static long EstimateCallOverheadGas(IrFunction callee)
    {
        ArgumentNullException.ThrowIfNull(callee);
        return GetOpCodePrice(OpCode.CALL) + (callee.HasInitSlot ? GetOpCodePrice(OpCode.INITSLOT) : 0);
    }

    public static T SelectCheapest<T>(ReadOnlySpan<(T Candidate, IrSequenceCost Cost)> candidates)
    {
        if (candidates.IsEmpty)
            throw new ArgumentException("At least one candidate must be supplied.", nameof(candidates));

        int bestIndex = 0;
        IrSequenceCost bestCost = candidates[0].Cost;
        for (int i = 1; i < candidates.Length; i++)
        {
            if (candidates[i].Cost.CompareTo(bestCost) < 0)
            {
                bestIndex = i;
                bestCost = candidates[i].Cost;
            }
        }
        return candidates[bestIndex].Candidate;
    }

    private static long[] BuildHuyaoBaseWeights()
    {
        long[] w = new long[256];

        w[(byte)OpCode.PUSHINT8] = 2798;
        w[(byte)OpCode.PUSHINT16] = 2845;
        w[(byte)OpCode.PUSHINT32] = 2851;
        w[(byte)OpCode.PUSHINT64] = 2908;
        w[(byte)OpCode.PUSHINT128] = 3002;
        w[(byte)OpCode.PUSHINT256] = 3317;
        w[(byte)OpCode.PUSHT] = 1082;
        w[(byte)OpCode.PUSHF] = 1082;
        w[(byte)OpCode.PUSHA] = 2439;
        w[(byte)OpCode.PUSHNULL] = 1082;
        w[(byte)OpCode.PUSHDATA1] = 1685;
        w[(byte)OpCode.PUSHDATA2] = 1685;
        w[(byte)OpCode.PUSHDATA4] = 1685;
        for (int op = (int)OpCode.PUSHM1; op <= (int)OpCode.PUSH16; op++)
            w[op] = 2187;

        w[(byte)OpCode.NOP] = 1000;
        w[(byte)OpCode.JMP] = 1058;
        w[(byte)OpCode.JMP_L] = 1058;
        w[(byte)OpCode.JMPIF] = 1211;
        w[(byte)OpCode.JMPIF_L] = 1211;
        w[(byte)OpCode.JMPIFNOT] = 1211;
        w[(byte)OpCode.JMPIFNOT_L] = 1211;
        for (int op = (int)OpCode.JMPEQ; op <= (int)OpCode.JMPLE_L; op++)
            w[op] = 1569;

        w[(byte)OpCode.CALL] = 2451;
        w[(byte)OpCode.CALL_L] = 2451;
        w[(byte)OpCode.CALLA] = 2927;
        w[(byte)OpCode.CALLT] = 2_205_000;
        w[(byte)OpCode.TRY] = 1753;
        w[(byte)OpCode.TRY_L] = 1753;
        w[(byte)OpCode.ENDTRY] = 1127;
        w[(byte)OpCode.ENDTRY_L] = 1127;
        w[(byte)OpCode.ENDFINALLY] = 1137;
        w[(byte)OpCode.RET] = 1085;
        w[(byte)OpCode.THROW] = 1742;
        w[(byte)OpCode.ASSERT] = 1847;
        w[(byte)OpCode.ASSERTMSG] = 1847;
        w[(byte)OpCode.ABORT] = 0;
        w[(byte)OpCode.ABORTMSG] = 0;
        w[(byte)OpCode.SYSCALL] = 0;

        w[(byte)OpCode.DEPTH] = 2053;
        w[(byte)OpCode.DROP] = 1486;
        w[(byte)OpCode.NIP] = 1486;
        w[(byte)OpCode.XDROP] = 1791;
        w[(byte)OpCode.CLEAR] = 1515;
        w[(byte)OpCode.DUP] = 1166;
        w[(byte)OpCode.OVER] = 1183;
        w[(byte)OpCode.PICK] = 1418;
        w[(byte)OpCode.TUCK] = 1379;
        w[(byte)OpCode.SWAP] = 1041;
        w[(byte)OpCode.ROT] = 1920;
        w[(byte)OpCode.ROLL] = 1910;
        w[(byte)OpCode.REVERSE3] = 1759;
        w[(byte)OpCode.REVERSE4] = 1778;
        w[(byte)OpCode.REVERSEN] = 1702;

        w[(byte)OpCode.INITSSLOT] = 1702;
        w[(byte)OpCode.INITSLOT] = 1702;
        for (int op = (int)OpCode.LDSFLD0; op <= (int)OpCode.LDSFLD; op++)
            w[op] = 1103;
        for (int op = (int)OpCode.LDLOC0; op <= (int)OpCode.LDLOC; op++)
            w[op] = 1103;
        for (int op = (int)OpCode.LDARG0; op <= (int)OpCode.LDARG; op++)
            w[op] = 1103;
        for (int op = (int)OpCode.STSFLD0; op <= (int)OpCode.STSFLD; op++)
            w[op] = 1599;
        for (int op = (int)OpCode.STLOC0; op <= (int)OpCode.STLOC; op++)
            w[op] = 1599;
        for (int op = (int)OpCode.STARG0; op <= (int)OpCode.STARG; op++)
            w[op] = 1599;

        w[(byte)OpCode.NEWBUFFER] = 2507;
        w[(byte)OpCode.MEMCPY] = 3514;
        w[(byte)OpCode.CAT] = 2706;
        w[(byte)OpCode.SUBSTR] = 2908;
        w[(byte)OpCode.LEFT] = 2908;
        w[(byte)OpCode.RIGHT] = 2908;

        w[(byte)OpCode.INVERT] = 3122;
        w[(byte)OpCode.AND] = 2967;
        w[(byte)OpCode.OR] = 3044;
        w[(byte)OpCode.XOR] = 3120;
        w[(byte)OpCode.EQUAL] = 1610;
        w[(byte)OpCode.NOTEQUAL] = 1610;
        w[(byte)OpCode.SIGN] = 2520;
        w[(byte)OpCode.ABS] = 2745;
        w[(byte)OpCode.NEGATE] = 2822;
        w[(byte)OpCode.INC] = 3099;
        w[(byte)OpCode.DEC] = 3053;
        w[(byte)OpCode.ADD] = 3153;
        w[(byte)OpCode.SUB] = 3233;
        w[(byte)OpCode.MUL] = 3541;
        w[(byte)OpCode.DIV] = 6459;
        w[(byte)OpCode.MOD] = 6522;
        w[(byte)OpCode.POW] = 8277;
        w[(byte)OpCode.SQRT] = 33802;
        w[(byte)OpCode.MODMUL] = 8136;
        w[(byte)OpCode.MODPOW] = 1648443;
        w[(byte)OpCode.SHL] = 3711;
        w[(byte)OpCode.SHR] = 4315;
        w[(byte)OpCode.NOT] = 1262;
        w[(byte)OpCode.BOOLAND] = 1444;
        w[(byte)OpCode.BOOLOR] = 1476;
        w[(byte)OpCode.NZ] = 1253;
        w[(byte)OpCode.NUMEQUAL] = 1627;
        w[(byte)OpCode.NUMNOTEQUAL] = 1627;
        w[(byte)OpCode.LT] = 1662;
        w[(byte)OpCode.LE] = 1662;
        w[(byte)OpCode.GT] = 1662;
        w[(byte)OpCode.GE] = 1662;
        w[(byte)OpCode.MIN] = 1725;
        w[(byte)OpCode.MAX] = 1725;
        w[(byte)OpCode.WITHIN] = 2519;

        w[(byte)OpCode.PACKMAP] = 3481;
        w[(byte)OpCode.PACKSTRUCT] = 2649;
        w[(byte)OpCode.PACK] = 2649;
        w[(byte)OpCode.UNPACK] = 2604;
        w[(byte)OpCode.NEWARRAY0] = 1774;
        w[(byte)OpCode.NEWARRAY] = 2718;
        w[(byte)OpCode.NEWARRAY_T] = 2718;
        w[(byte)OpCode.NEWSTRUCT0] = 1774;
        w[(byte)OpCode.NEWSTRUCT] = 2718;
        w[(byte)OpCode.NEWMAP] = 2720;

        w[(byte)OpCode.SIZE] = 2693;
        w[(byte)OpCode.HASKEY] = 2575;
        w[(byte)OpCode.KEYS] = 2039;
        w[(byte)OpCode.VALUES] = 4758;
        w[(byte)OpCode.PICKITEM] = 2751;
        w[(byte)OpCode.APPEND] = 2715;
        w[(byte)OpCode.SETITEM] = 2390;
        w[(byte)OpCode.REVERSEITEMS] = 1690;
        w[(byte)OpCode.REMOVE] = 1991;
        w[(byte)OpCode.CLEARITEMS] = 1455;
        w[(byte)OpCode.POPITEM] = 3078;

        w[(byte)OpCode.ISNULL] = 1236;
        w[(byte)OpCode.ISTYPE] = 1154;
        w[(byte)OpCode.CONVERT] = 1610;

        return w;
    }
}
