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
/// Splits an invariant assignment off the front of a single-entry loop.
/// External entries still evaluate the assignment at its original location.
/// Only the loop's own back edge skips it on later iterations.
/// </summary>
internal static class LoopInvariants
{
    public static Dictionary<Instruction, Instruction> FindRedirects(List<Instruction> code,
        Dictionary<Instruction, int> indices, Dictionary<Instruction, Instruction> targets,
        Dictionary<Instruction, HashSet<Instruction>> incoming, HashSet<Instruction> entries)
    {
        Dictionary<Instruction, Instruction> redirects = [];
        // Nested candidates can revisit the same instructions and incoming
        // edges. Limit total work even on deeply nested or overlapping regions.
        long budget = 32L * code.Count;
        for (int end = 0; end < code.Count && budget > 0; end++)
        {
            if (!targets.TryGetValue(code[end], out var head) || !IsConditional(code[end].OpCode))
                continue;
            int start = indices[head];
            if (CanSkipAssignment(start, end))
                redirects.Add(code[end], code[start + 4]);
        }
        return redirects;

        bool CanSkipAssignment(int start, int end)
        {
            if (end - start < 5 || !IsInput(code[start]) || !IsInput(code[start + 1]) ||
                !IsBinary(code[start + 2].OpCode) || !storeLocalVariables.Contains(code[start + 3].OpCode))
                return false;

            int destination = SlotIndex(code[start + 3]);
            int left = Local(code[start]);
            int right = Local(code[start + 1]);
            if (destination == left || destination == right) return false;

            budget -= end - start + 1;
            if (budget < 0) return false;

            // The header must dominate every internal instruction, including
            // the latch. A handler, call or ABI entry could bypass the store.
            for (int i = start + 1; i <= end; i++)
            {
                if (entries.Contains(code[i])) return false;
                if (!incoming.TryGetValue(code[i], out var sources)) continue;
                if (i < start + 4) return false;
                foreach (var source in sources)
                    if (--budget < 0 || indices[source] < start + 4 || indices[source] > end) return false;
            }

            // Each instruction has one stack height. A nested back edge must
            // agree with its already visited target, so no iteration is needed.
            int?[] heights = new int?[end - start + 1];
            heights[4] = 0;
            for (int i = start + 4; i <= end; i++)
            {
                if (heights[i - start] is not int depth) return false;
                var instruction = code[i];
                var op = instruction.OpCode;
                if (IsConditional(op) || unconditionalJump.Contains(op))
                {
                    bool conditional = IsConditional(op);
                    if (conditional)
                        depth -= op is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L ? 1 : 2;
                    if (i == end) return depth == 0;
                    int target = indices[targets[instruction]];
                    if (target < start + 4 || target > end || target == i) return false;
                    if (target < i && (!conditional || depth != 0)) return false;
                    if (!Merge(target, depth)) return false;
                    if (!conditional) continue;
                }
                else if (IsInput(instruction)) depth++;
                else if (storeLocalVariables.Contains(op))
                {
                    int written = SlotIndex(instruction);
                    if (written == destination || written == left || written == right) return false;
                    depth--;
                }
                else if (IsBinary(op))
                {
                    if (depth < 2) return false;
                    depth--;
                }
                else if (op == OpCode.DUP && depth > 0) depth++;
                else if (op == OpCode.DROP) depth--;
                else if (op != OpCode.NOP && (depth == 0 ||
                    op is not (OpCode.INC or OpCode.DEC or OpCode.NEGATE or OpCode.ABS or OpCode.NZ or OpCode.NOT)))
                    return false;
                if (!Merge(i + 1, depth)) return false;
            }
            return false;

            bool Merge(int index, int depth)
            {
                if (depth < 0) return false;
                ref int? previous = ref heights[index - start];
                previous ??= depth;
                return previous == depth;
            }
        }
    }

    private static bool IsConditional(OpCode op) => conditionalJump.Contains(op) || conditionalJump_L.Contains(op);

    private static int Local(Instruction instruction) =>
        loadLocalVariables.Contains(instruction.OpCode) ? SlotIndex(instruction) : -1;

    private static bool IsInput(Instruction instruction) => loadArguments.Contains(instruction.OpCode)
        || loadLocalVariables.Contains(instruction.OpCode) || pushInt.Contains(instruction.OpCode)
        || pushConstInt.Contains(instruction.OpCode) || pushBool.Contains(instruction.OpCode);

    private static bool IsBinary(OpCode op) => op is OpCode.ADD or OpCode.SUB or OpCode.MUL
        or OpCode.DIV or OpCode.MOD or OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.NUMEQUAL
        or OpCode.NUMNOTEQUAL or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE;
}
