// Copyright (C) 2015-2026 The Neo Project.
//
// AvailableExpressions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System.Collections.Generic;
using System.Numerics;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer;

/// <summary>
/// Tracks ordered scalar expressions held in local slots. A fact reaching a
/// join must have the same expression and destination on every path.
/// </summary>
internal static class AvailableExpressions
{
    private readonly record struct Expression(int Left, int Right, OpCode Operation, BigInteger Literal = default);

    public static Dictionary<Instruction, byte> Find(List<List<Instruction>> blocks,
        Dictionary<Instruction, HashSet<Instruction>> incoming, HashSet<Instruction> entries)
    {
        Dictionary<Instruction, byte> matches = [];
        Dictionary<Instruction, Dictionary<Expression, byte>> outgoing = [];
        Dictionary<Expression, byte> available = [];
        bool fallThrough = true;
        foreach (var block in blocks)
        {
            if (!fallThrough) available.Clear();
            if (entries.Contains(block[0]))
                available.Clear();
            else if (incoming.TryGetValue(block[0], out var sources))
            {
                // A back edge, handler or indirect entry has no forward facts.
                // Include the fall-through path even when it has no facts.
                bool initialized = fallThrough;
                foreach (var source in sources)
                {
                    if (!outgoing.TryGetValue(source, out var other))
                    {
                        available.Clear();
                        break;
                    }
                    if (!initialized)
                    {
                        available = new(other);
                        initialized = true;
                        continue;
                    }
                    foreach (var (key, slot) in available)
                        if (!other.TryGetValue(key, out var value) || value != slot)
                            available.Remove(key);
                }
            }

            for (int i = 0; i < block.Count; i++)
            {
                var instruction = block[i];
                var op = instruction.OpCode;
                if (IsScalar(op))
                {
                    if (available.Count != 0 && i >= 2 && TryExpression(block, i, out var expression)
                        && available.TryGetValue(expression, out var slot))
                        matches.Add(block[i - 2], slot);
                }
                else if (storeLocalVariables.Contains(op))
                {
                    byte written = SlotIndex(instruction);
                    foreach (var (key, slot) in available)
                        if (slot == written || key.Left == written || key.Right == written)
                            available.Remove(key);

                    if (i >= 3 && TryExpression(block, i - 1, out var stored)
                        && stored.Left != written && stored.Right != written)
                        available[stored] = written;
                }
                else if (!IsLoad(op) && !pushConstInt.Contains(op) && !pushInt.Contains(op)
                    && !pushBool.Contains(op) && op is not (OpCode.NOP or OpCode.DROP or OpCode.DUP)
                    && !conditionalJump.Contains(op) && !conditionalJump_L.Contains(op) && !unconditionalJump.Contains(op))
                {
                    // Calls, argument writes, mutations and unmodeled operations
                    // may invalidate an operand or the local holding its result.
                    available.Clear();
                }
            }

            var exit = block[^1];
            fallThrough = !unconditionalJump.Contains(exit.OpCode) && exit.OpCode is not
                (OpCode.RET or OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG or OpCode.ENDFINALLY or OpCode.ENDTRY or OpCode.ENDTRY_L);
            if (available.Count > 0 && (conditionalJump.Contains(exit.OpCode) || conditionalJump_L.Contains(exit.OpCode)
                || unconditionalJump.Contains(exit.OpCode)))
                outgoing.Add(exit, new(available));
        }
        return matches;
    }

    private static bool IsScalar(OpCode op) => op is OpCode.ADD or OpCode.SUB or OpCode.MUL
        or OpCode.DIV or OpCode.MOD or OpCode.AND or OpCode.OR or OpCode.XOR
        or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL;

    private static bool IsLoad(OpCode op) => loadArguments.Contains(op) || loadLocalVariables.Contains(op);

    private static bool TryExpression(List<Instruction> block, int end, out Expression result)
    {
        result = default;
        var op = block[end].OpCode;
        if (!IsScalar(op)) return false;
        var left = block[end - 2];
        var right = block[end - 1];
        bool leftLoad = IsLoad(left.OpCode);
        bool rightLoad = IsLoad(right.OpCode);
        if (leftLoad && rightLoad)
            result = new(Input(left), Input(right), op);
        else if (leftLoad != rightLoad && ConstantFold.TryGetPushedInteger(leftLoad ? right : left, out var value))
            result = leftLoad ? new(Input(left), -1, op, value) : new(-1, Input(right), op, value);
        else
            return false;
        return true;

        // Locals and arguments occupy disjoint ranges. Only the literal
        // operand uses -1, so a slot write cannot invalidate a literal.
        static int Input(Instruction load) => SlotIndex(load) + (loadArguments.Contains(load.OpCode) ? 256 : 0);
    }
}
