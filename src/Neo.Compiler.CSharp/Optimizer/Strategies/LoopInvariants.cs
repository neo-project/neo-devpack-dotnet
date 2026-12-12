// Copyright (C) 2015-2026 The Neo Project.
//
// LoopInvariants.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System.Collections.Generic;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer;

/// <summary>
/// Splits an invariant assignment off the front of a single-block loop.
/// External entries still evaluate the assignment at its original location.
/// Only the loop's own back edge skips it on later iterations.
/// </summary>
internal static class LoopInvariants
{
    public static bool CanSkipAssignment(List<Instruction> loop)
    {
        if (loop.Count < 6 || !IsInput(loop[0]) || !IsInput(loop[1]) || !IsBinary(loop[2].OpCode)
            || !storeLocalVariables.Contains(loop[3].OpCode)) return false;

        var branch = loop[^1].OpCode;
        if (!conditionalJump.Contains(branch) && !conditionalJump_L.Contains(branch)) return false;
        int destination = SlotIndex(loop[3]);
        int left = Local(loop[0]);
        int right = Local(loop[1]);
        if (destination == left || destination == right) return false;

        // Restrict the body to known stack effects and immutable scalar work.
        // No calls, indirect writes, argument updates or other control transfers.
        int depth = 0;
        for (int i = 4; i < loop.Count - 1; i++)
        {
            var instruction = loop[i];
            var op = instruction.OpCode;
            if (IsInput(instruction)) depth++;
            else if (storeLocalVariables.Contains(op))
            {
                int written = SlotIndex(instruction);
                if (written == destination || written == left || written == right || depth < 1) return false;
                depth--;
            }
            else if (IsBinary(op))
            {
                if (depth < 2) return false;
                depth--;
            }
            else if (op == OpCode.DUP && depth > 0) depth++;
            else if (op == OpCode.DROP && depth > 0) depth--;
            else if (depth == 0 || op is not (OpCode.INC or OpCode.DEC or OpCode.NEGATE or OpCode.ABS or OpCode.NZ or OpCode.NOT))
                return false;
        }

        // Every trip must restore the stack depth at entry.
        int consumed = branch is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L ? 1 : 2;
        return depth == consumed;
    }

    private static int Local(Instruction instruction) =>
        loadLocalVariables.Contains(instruction.OpCode) ? SlotIndex(instruction) : -1;

    private static bool IsInput(Instruction instruction) => loadArguments.Contains(instruction.OpCode)
        || loadLocalVariables.Contains(instruction.OpCode) || pushInt.Contains(instruction.OpCode)
        || pushConstInt.Contains(instruction.OpCode) || pushBool.Contains(instruction.OpCode);

    private static bool IsBinary(OpCode op) => op is OpCode.ADD or OpCode.SUB or OpCode.MUL
        or OpCode.DIV or OpCode.MOD or OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.NUMEQUAL
        or OpCode.NUMNOTEQUAL or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE;
}
