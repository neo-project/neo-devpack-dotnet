// Copyright (C) 2015-2026 The Neo Project.
//
// ArrayLengths.cs file belongs to the neo project and is free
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
/// Track the length of freshly allocated arrays within a structural block.
/// Every copy of the same array refers to one mutable length fact.
/// </summary>
internal static class ArrayLengths
{
    private sealed class Allocation(int length)
    {
        public int Length = length;
    }

    private readonly record struct Value(Allocation? Array, int? Integer = null);

    public static Dictionary<Instruction, OpCode> FindReads(List<List<Instruction>> blocks)
    {
        Dictionary<Instruction, OpCode> reads = [];
        Dictionary<byte, Value> locals = [];
        List<Value> stack = [];
        foreach (var block in blocks)
        {
            Forget();
            for (int i = 0; i < block.Count; i++)
            {
                var instruction = block[i];
                var op = instruction.OpCode;
                if (op == OpCode.NOP) continue;
                if (op >= OpCode.PUSH0 && op <= OpCode.PUSH16)
                    stack.Add(new Value(null, op - OpCode.PUSH0));
                else if (pushConst.Contains(op) || loadArguments.Contains(op) || loadStaticFields.Contains(op))
                    stack.Add(default);
                else if (loadLocalVariables.Contains(op))
                    stack.Add(locals.GetValueOrDefault(SlotIndex(instruction)));
                else if (storeLocalVariables.Contains(op))
                    locals[SlotIndex(instruction)] = Pop();
                else if (op == OpCode.NEWARRAY0)
                    stack.Add(new Value(new Allocation(0)));
                else if (op is OpCode.NEWARRAY or OpCode.NEWARRAY_T)
                    stack.Add(new Value(new Allocation(Pop().Integer ?? -1)));
                else if (op == OpCode.PACK && Pop().Integer is int count && count <= 16)
                {
                    for (int n = 0; n < count; n++) Pop();
                    stack.Add(new Value(new Allocation(count)));
                }
                else if (op == OpCode.DUP && stack.Count > 0)
                    stack.Add(stack[^1]);
                else if (op == OpCode.OVER && stack.Count >= 2)
                    stack.Add(stack[^2]);
                else if (op == OpCode.SWAP && stack.Count >= 2)
                    (stack[^1], stack[^2]) = (stack[^2], stack[^1]);
                else if (op == OpCode.DROP)
                    Pop();
                else if (op == OpCode.SETITEM)
                {
                    // A successful indexed update cannot resize an array.
                    Pop();
                    Pop();
                    Pop();
                }
                else if (op is OpCode.APPEND or OpCode.CLEARITEMS)
                {
                    if (op == OpCode.APPEND) Pop();
                    var target = Pop().Array;
                    if (target is null) Forget();
                    else if (op == OpCode.CLEARITEMS) target.Length = 0;
                    else if (target.Length >= 0) target.Length++;
                }
                else if (op == OpCode.SIZE)
                {
                    int length = Pop().Array?.Length ?? -1;
                    // Only remove an adjacent local read. Allocation, mutation
                    // and any potential faults in their operands stay in place.
                    if (length is >= 0 and <= 16 && i > 0 && loadLocalVariables.Contains(block[i - 1].OpCode))
                        reads.Add(block[i - 1], OpCode.PUSH0 + (byte)length);
                    stack.Add(length >= 0 ? new Value(null, length) : default);
                }
                else
                {
                    // Calls, escapes and unmodeled effects may expose another
                    // reference to the allocation or change the stack layout.
                    Forget();
                }
            }
        }
        return reads;

        Value Pop()
        {
            if (stack.Count == 0) return default;
            var value = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return value;
        }

        void Forget()
        {
            locals.Clear();
            stack.Clear();
        }
    }
}
