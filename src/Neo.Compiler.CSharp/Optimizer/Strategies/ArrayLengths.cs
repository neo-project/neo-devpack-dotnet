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
/// Track the length of freshly allocated arrays across forward control flow.
/// Every copy of the same array refers to one mutable length fact.
/// </summary>
internal static class ArrayLengths
{
    private sealed class Allocation(Instruction site, int length)
    {
        public Instruction Site { get; } = site;
        public int Length = length;
    }

    private readonly record struct Value(Allocation? Array, int? Integer = null);

    public static Dictionary<Instruction, OpCode> FindReads(List<List<Instruction>> blocks,
        Dictionary<Instruction, Instruction> targets, HashSet<Instruction> boundaries)
    {
        Dictionary<Instruction, OpCode> reads = [];
        Dictionary<byte, Value> locals = [];
        Dictionary<Instruction, Dictionary<byte, Value>> pending = [];
        bool fallsThrough = false;
        List<Value> stack = [];
        foreach (var block in blocks)
        {
            // Stack aliases are deliberately block-local. An untracked
            // receiver of a resizing operation invalidates all remaining facts.
            stack.Clear();
            if (boundaries.Contains(block[0])) locals.Clear();
            else if (pending.Remove(block[0], out var incoming))
            {
                if (fallsThrough) Intersect(locals, incoming);
                else locals = incoming;
            }
            else if (!fallsThrough) locals.Clear();

            var last = block[^1];
            bool conditional = conditionalJump.Contains(last.OpCode) || conditionalJump_L.Contains(last.OpCode);
            bool jump = unconditionalJump.Contains(last.OpCode);
            fallsThrough = !jump && last.OpCode is not (OpCode.RET or OpCode.THROW or OpCode.ABORT
                or OpCode.ABORTMSG or OpCode.ENDFINALLY);
            int bodyCount = block.Count - (conditional || jump ? 1 : 0);
            for (int i = 0; i < bodyCount; i++)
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
                {
                    var slot = SlotIndex(instruction);
                    var value = Pop();
                    if (value == default) locals.Remove(slot);
                    else locals[slot] = value;
                }
                else if (op == OpCode.NEWARRAY0)
                    stack.Add(new Value(new Allocation(instruction, 0)));
                else if (op is OpCode.NEWARRAY or OpCode.NEWARRAY_T)
                    stack.Add(new Value(new Allocation(instruction, Pop().Integer ?? -1)));
                else if (op == OpCode.PACK && Pop().Integer is int count && count <= 16)
                {
                    for (int n = 0; n < count; n++) Pop();
                    stack.Add(new Value(new Allocation(instruction, count)));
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

            if (conditional || jump)
            {
                var target = targets[last];
                if (boundaries.Contains(target)) continue;
                if (pending.TryGetValue(target, out var previous)) Intersect(previous, locals);
                else if (conditional) pending.Add(target, Fork(locals));
                else
                {
                    pending.Add(target, locals);
                    locals = [];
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

    // Copy each allocation once per fork. Mutations affect all aliases on
    // this path without changing the state saved for the other successor.
    private static Dictionary<byte, Value> Fork(Dictionary<byte, Value> locals)
    {
        if (locals.Count == 0) return [];
        Dictionary<byte, Value> copy = new(locals.Count);
        Dictionary<Allocation, Allocation> allocations = [];
        foreach (var (slot, value) in locals)
        {
            if (value.Array is not { } array) copy.Add(slot, value);
            else
            {
                if (!allocations.TryGetValue(array, out var clone))
                    allocations.Add(array, clone = new Allocation(array.Site, array.Length));
                copy.Add(slot, new Value(clone));
            }
        }
        return copy;
    }

    private static void Intersect(Dictionary<byte, Value> locals, Dictionary<byte, Value> incoming)
    {
        // A site denotes one allocation because no facts cross back edges.
        // Equal lengths alone do not prove that later mutations share a target.
        foreach (var (slot, value) in locals)
            if (!incoming.TryGetValue(slot, out var other) || value.Integer != other.Integer ||
                value.Array?.Site != other.Array?.Site || value.Array?.Length != other.Array?.Length)
                locals.Remove(slot);
    }
}
