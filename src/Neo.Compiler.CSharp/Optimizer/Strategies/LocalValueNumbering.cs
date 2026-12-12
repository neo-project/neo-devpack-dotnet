// Copyright (C) 2015-2026 The Neo Project.
//
// LocalValueNumbering.cs file belongs to the neo project and is free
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
/// Numbers expression trees in evaluation order. Only reuse an immutable result
/// that is still on the stack, without introducing slots or moving instructions.
/// </summary>
internal static class LocalValueNumbering
{
    private readonly record struct Expression(OpCode Code, int Left = 0, int Right = 0, BigInteger Operand = default);
    private readonly record struct Value(int Number, int Start);

    public static Dictionary<Instruction, (int Length, OpCode Code)> FindReplacements(List<List<Instruction>> blocks)
    {
        Dictionary<Instruction, (int, OpCode)> replacements = [];
        Dictionary<Expression, int> numbers = [];
        List<Value> stack = [];
        foreach (var block in blocks)
        {
            if (block.Count < 4) continue;
            numbers.Clear();
            stack.Clear();

            for (int i = 0; i < block.Count; i++)
            {
                var instruction = block[i];
                var code = instruction.OpCode;
                if (loadArguments.Contains(code) || loadLocalVariables.Contains(code) || loadStaticFields.Contains(code)
                    || pushConstInt.Contains(code) || pushBool.Contains(code) || pushInt.Contains(code) || code == OpCode.PUSHNULL)
                {
                    stack.Add(new Value(Number(new Expression(code, Operand: new BigInteger(instruction.Operand.Span))), i));
                    continue;
                }

                int arity = code switch
                {
                    OpCode.NEGATE or OpCode.ABS or OpCode.INC or OpCode.DEC or OpCode.INVERT or
                    OpCode.NOT or OpCode.NZ or OpCode.ISNULL or OpCode.SIGN => 1,
                    OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD or
                    OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.BOOLAND or OpCode.BOOLOR or
                    OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL or OpCode.LT or OpCode.LE or OpCode.GT or
                    OpCode.GE or OpCode.PICKITEM => 2,
                    _ => 0
                };
                if (arity == 0 || stack.Count < arity)
                {
                    // Calls, writes, stack manipulation and unknown inputs break availability.
                    stack.Clear();
                    continue;
                }

                var left = stack[^arity];
                int number = Number(new Expression(code, left.Number, arity == 2 ? stack[^1].Number : 0));
                stack.RemoveRange(stack.Count - arity, arity);

                // Each operand produced exactly one value from a contiguous span.
                // After popping them this is the stack at the start of that span.
                // Field reads can participate, but never duplicate a mutable result.
                if (code != OpCode.PICKITEM)
                {
                    if (stack.Count >= 1 && stack[^1].Number == number)
                        replacements[block[left.Start]] = (i - left.Start + 1, OpCode.DUP);
                    else if (stack.Count >= 2 && stack[^2].Number == number)
                        replacements[block[left.Start]] = (i - left.Start + 1, OpCode.OVER);
                }
                stack.Add(new Value(number, left.Start));
            }
        }
        return replacements;

        int Number(Expression expression)
        {
            if (!numbers.TryGetValue(expression, out int number))
                numbers.Add(expression, number = numbers.Count + 1);
            return number;
        }
    }
}
