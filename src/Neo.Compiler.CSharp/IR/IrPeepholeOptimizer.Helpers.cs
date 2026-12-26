// Copyright (C) 2015-2026 The Neo Project.
//
// IrPeepholeOptimizer.Helpers.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.IR;

internal static partial class IrPeepholeOptimizer
{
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

        if (prevIsOriginal && prev.OpCode is OpCode.EQUAL or OpCode.NOTEQUAL)
        {
            var consumed = flow.GetConsumedValues(prev);
            if (consumed is [{ Kind: var eqL }, { Kind: var eqR }] &&
                ((eqL == IrValueKind.Integer && eqR == IrValueKind.Integer) ||
                 (eqL == IrValueKind.Boolean && eqR == IrValueKind.Boolean)))
            {
                bool eq = (prev.OpCode == OpCode.EQUAL) == jumpIfTrue;
                fused = eq ? (isLong ? OpCode.JMPEQ_L : OpCode.JMPEQ) : (isLong ? OpCode.JMPNE_L : OpCode.JMPNE);
                return true;
            }
        }

        // LT/LE/GT/GE return false on Null whereas JMPLT/JMPLE/JMPGT/JMPGE fault on Null,
        // so fuse them only when Stack-SSA proves both inputs are non-null Integer/Boolean.
        if (prevIsOriginal && prev.OpCode is OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE)
        {
            var consumed = flow.GetConsumedValues(prev);
            if (consumed is [{ Kind: var lk }, { Kind: var rk }] &&
                IrOptimizer.IsNonFaultingIntegerKind(lk) && IrOptimizer.IsNonFaultingIntegerKind(rk))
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

    internal static bool IsReorderablePurePush(OpCode opCode)
        => opCode != OpCode.DEPTH && IrOpStackEffect.IsPureSinglePushProducer(opCode);

}
