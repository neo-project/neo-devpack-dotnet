// Copyright (C) 2015-2026 The Neo Project.
//
// ScalarInlining.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using Neo.VM;
using System.Collections.Generic;
using System.Linq;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer;

/// <summary>
/// Remove the call frame of a straight-line scalar helper when the operands
/// already reside on the caller's stack. Arithmetic still executes in the VM.
/// </summary>
internal static class ScalarInlining
{
    // Budget against a short CALL even when layout has not relaxed CALL_L yet.
    private const int ByteBudget = 2;

    public static Dictionary<Instruction, List<OpCode>> FindCalls(List<List<Instruction>> blocks,
        Dictionary<Instruction, Instruction> targets)
    {
        var byEntry = blocks.ToDictionary(block => block[0]);
        Dictionary<Instruction, List<OpCode>> replacements = [];
        foreach (var caller in blocks)
        {
            var call = caller[^1];
            if (call.OpCode is not (OpCode.CALL or OpCode.CALL_L)) continue;
            var entry = targets[call];
            if (entry.OpCode != OpCode.INITSLOT || entry.Operand.Span[0] != 0) continue;
            int count = entry.Operand.Span[1];
            if (count is not (1 or 2) || caller.Count <= count) continue;
            if (!HasDynamicInputs(caller, count)) continue;
            var body = byEntry[entry];
            if (body.Count < count + 3 || body.Count > count + 2 + ByteBudget || body[^1].OpCode != OpCode.RET)
                continue;
            var plan = BuildPlan(body, count);
            if (plan is not null && CostsLess(call, body, plan))
                replacements.Add(call, plan);
        }
        return replacements;
    }

    private static bool HasDynamicInputs(List<Instruction> caller, int count)
    {
        // Each input must be pushed in this block. No branch or ABI entry
        // can reach the call with a different number of operands.
        bool dynamicInput = false;
        for (int i = caller.Count - 1 - count; i < caller.Count - 1; i++)
        {
            var op = caller[i].OpCode;
            if (loadArguments.Contains(op) || loadLocalVariables.Contains(op)) dynamicInput = true;
            else if (!pushConstInt.Contains(op) && !pushInt.Contains(op) && !pushBool.Contains(op)) return false;
        }
        return dynamicInput;
    }

    private static List<OpCode>? BuildPlan(List<Instruction> body, int count)
    {
        List<OpCode> plan = new(ByteBudget);
        // INITSLOT pops argument zero first. Reproduce the exact order of
        // the original loads, including for division and comparisons.
        if (count == 1)
        {
            if (!Loads(body[1], 0)) return null;
        }
        else if (Loads(body[1], 0) && Loads(body[2], 1))
            plan.Add(OpCode.SWAP);
        else if (!Loads(body[1], 1) || !Loads(body[2], 0))
            return null;

        int depth = count;
        for (int i = count + 1; i < body.Count - 1; i++)
        {
            if (plan.Count >= ByteBudget) return null;
            var op = body[i].OpCode;
            if (count == 1 && i == 2 && Loads(body[i], 0)) op = OpCode.DUP;
            if (op == OpCode.DUP || pushConstInt.Contains(op) || pushBool.Contains(op))
                depth++;
            else if (op is OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD
                or OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL
                or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE)
            {
                if (depth < 2) return null;
                depth--;
            }
            else if (op is not (OpCode.NEGATE or OpCode.ABS or OpCode.INVERT or OpCode.INC
                or OpCode.DEC or OpCode.NZ or OpCode.NOT or OpCode.ISNULL))
                return null;
            plan.Add(op);
        }
        return depth == 1 ? plan : null;
    }

    private static bool Loads(Instruction input, byte argument) =>
        loadArguments.Contains(input.OpCode) && SlotIndex(input) == argument;

    private static bool CostsLess(Instruction call, List<Instruction> body, List<OpCode> plan)
    {
        var prices = ApplicationEngine.OpCodePriceTable;
        long before = prices[(byte)call.OpCode];
        foreach (var instruction in body) before += prices[(byte)instruction.OpCode];
        long after = 0;
        foreach (var op in plan) after += prices[(byte)op];
        return after < before;
    }
}
