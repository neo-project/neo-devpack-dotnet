// Copyright (C) 2015-2026 The Neo Project.
//
// IntegerRanges.cs file belongs to the neo project and is free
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
/// Propagate integer bounds from successful comparisons on forward edges.
/// A missing slot is unknown. A present slot has already been read as an
/// integer, so deleting a later comparison cannot hide the first fault.
/// </summary>
internal static class IntegerRanges
{
    // Normalize x <= k and x > k at k + 1 using unbounded analysis integers.
    // The lower bound is inclusive and the upper bound is exclusive.
    private readonly record struct Bounds(BigInteger? Lower, BigInteger? Upper)
    {
        public Bounds Join(Bounds other) => new(
            Lower is { } a && other.Lower is { } b ? BigInteger.Min(a, b) : null,
            Upper is { } c && other.Upper is { } d ? BigInteger.Max(c, d) : null);
    }

    private readonly record struct Guard(int Slot, BigInteger Limit, bool Less, bool Inverted, int Length);

    public static bool IsComparison(OpCode op) => op is OpCode.JMPLT or OpCode.JMPLT_L or OpCode.JMPLE
        or OpCode.JMPLE_L or OpCode.JMPGT or OpCode.JMPGT_L or OpCode.JMPGE or OpCode.JMPGE_L
        or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE;

    public static Dictionary<Instruction, (int Length, bool Taken)> Analyze(List<List<Instruction>> blocks,
        Dictionary<Instruction, Instruction> targets, HashSet<Instruction> entries)
    {
        Dictionary<Instruction, (int, bool)> result = [];
        Dictionary<Instruction, Dictionary<int, Bounds>> pending = [];
        Dictionary<int, Bounds>? state = null;
        foreach (var block in blocks)
        {
            if (entries.Contains(block[0])) state = [];
            else if (pending.Remove(block[0], out var incoming))
            {
                if (state is null) state = incoming;
                else Join(state, incoming);
            }
            state ??= [];

            var last = block[^1];
            bool jump = unconditionalJump.Contains(last.OpCode);
            bool conditional = conditionalJump.Contains(last.OpCode) || conditionalJump_L.Contains(last.OpCode);
            var guard = conditional ? ReadGuard(block) : null;
            int end = block.Count - (guard?.Length ?? (conditional || jump ? 1 : 0));
            for (int i = 0; i < end && state.Count > 0; i++)
            {
                var instruction = block[i];
                var op = instruction.OpCode;
                if (storeLocalVariables.Contains(op)) state.Remove(SlotIndex(instruction));
                else if (storeArguments.Contains(op)) state.Remove(256 + SlotIndex(instruction));
                else if (op is not (OpCode.NOP or OpCode.DROP or OpCode.DUP) && !pushConst.Contains(op)
                    && !loadLocalVariables.Contains(op) && !loadArguments.Contains(op))
                    state.Clear(); // Stop at calls, mutations and unknown effects.
            }

            if (!conditional && !jump)
            {
                if (last.OpCode is OpCode.RET or OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG or OpCode.ENDFINALLY)
                    state = null;
                continue;
            }

            var target = targets[last];
            if (guard is { } test)
            {
                bool known = state.TryGetValue(test.Slot, out var bounds);
                bool below = bounds.Upper <= test.Limit;
                bool above = bounds.Lower >= test.Limit;
                if (below || above)
                {
                    bool taken = (below == test.Less) != test.Inverted;
                    result.Add(block[^test.Length], (test.Length, taken));
                    if (taken)
                    {
                        Send(target, state);
                        state = null;
                    }
                    continue;
                }

                var branch = new Dictionary<int, Bounds>(state);
                Refine(branch, !test.Inverted);
                Refine(state, test.Inverted);
                Send(target, branch);

                void Refine(Dictionary<int, Bounds> path, bool success)
                {
                    // LT/LE/GT/GE also return false for null. Direct numeric
                    // jumps convert both operands on either outgoing edge.
                    if (!known && test.Length == 4 && !success) return;
                    path[test.Slot] = success == test.Less
                        ? new Bounds(bounds.Lower, test.Limit)
                        : new Bounds(test.Limit, bounds.Upper);
                }
            }
            else
            {
                Send(target, jump ? state : new(state));
                if (jump) state = null;
            }
        }
        return result;

        void Send(Instruction target, Dictionary<int, Bounds> facts)
        {
            if (entries.Contains(target)) return;
            if (pending.TryGetValue(target, out var previous)) Join(previous, facts);
            else pending.Add(target, facts);
        }
    }

    private static void Join(Dictionary<int, Bounds> state, Dictionary<int, Bounds> incoming)
    {
        foreach (var (slot, bounds) in state)
        {
            if (incoming.TryGetValue(slot, out var other)) state[slot] = bounds.Join(other);
            else state.Remove(slot);
        }
    }

    private static Guard? ReadGuard(List<Instruction> block)
    {
        var op = block[^1].OpCode;
        bool inverted = op is OpCode.JMPIFNOT or OpCode.JMPIFNOT_L;
        int length = inverted || op is OpCode.JMPIF or OpCode.JMPIF_L ? 4 : 3;
        if (block.Count < length) return null;
        if (length == 4) op = block[^2].OpCode;
        if (!IsComparison(op)) return null;

        var value = block[^length];
        var literal = block[^(length - 1)];
        bool reversed = pushInt.Contains(value.OpCode) || pushConstInt.Contains(value.OpCode);
        if (reversed) (value, literal) = (literal, value);
        if (!loadLocalVariables.Contains(value.OpCode) && !loadArguments.Contains(value.OpCode)) return null;
        int slot = SlotIndex(value) + (loadArguments.Contains(value.OpCode) ? 256 : 0);
        BigInteger limit;
        if (pushConstInt.Contains(literal.OpCode)) limit = (int)literal.OpCode - (int)OpCode.PUSH0;
        else if (pushInt.Contains(literal.OpCode)) limit = new BigInteger(literal.Operand.Span);
        else return null;

        bool less = op is OpCode.JMPLT or OpCode.JMPLT_L or OpCode.LT
            or OpCode.JMPLE or OpCode.JMPLE_L or OpCode.LE;
        bool inclusive = op is OpCode.JMPLE or OpCode.JMPLE_L or OpCode.LE
            or OpCode.JMPGE or OpCode.JMPGE_L or OpCode.GE;
        less ^= reversed;
        if (less == inclusive) limit++;
        return new Guard(slot, limit, less, inverted, length);
    }
}
