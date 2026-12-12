// Copyright (C) 2015-2026 The Neo Project.
//
// LocalSsa.cs file belongs to the neo project and is free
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
/// Demand-driven SSA for frame slots. A copy shares the source definition.
/// Other stores produce fresh values, even if their contents compare equal.
/// No heap, stack or static-field value is inferred from a slot's identity.
/// </summary>
internal static class LocalSsa
{
    private sealed class Block
    {
        public readonly List<Block> Predecessors = [];
        public readonly Dictionary<int, Value> Current = [];
        public bool Boundary;
    }

    private sealed class Value
    {
        public Value? Replacement;
        public List<Value>? Inputs;
        public List<Value>? Users;

        public Value Resolve()
        {
            var value = this;
            while (value.Replacement is { } next)
            {
                value.Replacement = next.Replacement ?? next;
                value = value.Replacement;
            }
            return value;
        }
    }

    public static HashSet<Instruction> RedundantCopies(List<List<Instruction>> blocks,
        Dictionary<Instruction, Instruction> targets, HashSet<Instruction> entries)
    {
        var states = new Dictionary<Instruction, Block>(blocks.Count);
        foreach (var block in blocks)
            states.Add(block[0], new Block { Boundary = entries.Contains(block[0]) });

        // Only ordinary edges carry slot facts. Method and handler entries
        // have independent inputs, as do continuations after calls or finally.
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var state = states[block[0]];
            var tail = block[^1];
            var op = tail.OpCode;
            bool conditional = conditionalJump.Contains(op) || conditionalJump_L.Contains(op);
            if (conditional || unconditionalJump.Contains(op))
                states[targets[tail]].Predecessors.Add(state);
            if (op is OpCode.ENDTRY or OpCode.ENDTRY_L)
                states[targets[tail]].Boundary = true;
            if (i + 1 < blocks.Count && !unconditionalJump.Contains(op))
            {
                var next = states[blocks[i + 1][0]];
                if (conditional || !allowedBasicBlockEnds.Contains(op)) next.Predecessors.Add(state);
                else if (op is not (OpCode.RET or OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG or OpCode.ENDFINALLY))
                    next.Boundary = true;
            }
        }

        List<(Instruction Load, Instruction Store, Value Source, Value Previous)> copies = [];
        Queue<(Block Block, int Slot, Value Phi)> pending = new();
        foreach (var block in blocks)
        {
            var state = states[block[0]];
            for (int i = 0; i < block.Count; i++)
            {
                var instruction = block[i];
                var op = instruction.OpCode;
                if (op == OpCode.INITSLOT)
                {
                    state.Boundary = true;
                    state.Current.Clear();
                    continue;
                }
                if (!storeLocalVariables.Contains(op) && !storeArguments.Contains(op)) continue;
                int slot = Slot(instruction);
                if (i > 0 && storeLocalVariables.Contains(op) && IsLoad(block[i - 1]))
                {
                    var load = block[i - 1];
                    int source = Slot(load);
                    var value = Read(state, source);
                    // A self-copy alone does not prove the slot exists.
                    if (source != slot) copies.Add((load, instruction, value, Read(state, slot)));
                    state.Current[slot] = value;
                }
                else state.Current[slot] = new Value();
            }
        }

        if (copies.Count == 0) return [];
        Queue<Value> work = new();
        // Bound sparse expansion and repeated visits to high fan-in joins.
        // Unresolved definitions always remain distinct.
        int budget = 32 * (blocks.Count + copies.Count);
        while (pending.TryDequeue(out var input))
        {
            if (input.Block.Boundary) continue;
            if ((budget -= input.Block.Predecessors.Count) < 0) return [];
            var phi = input.Phi;
            phi.Inputs = [];
            foreach (var predecessor in input.Block.Predecessors)
            {
                var definition = Read(predecessor, input.Slot);
                phi.Inputs.Add(definition);
                (definition.Users ??= []).Add(phi);
            }
            work.Enqueue(phi);
        }

        // A phi with one distinct non-self input is a copy, including
        // loop-carried definitions that are unchanged on the back edge.
        while (work.TryDequeue(out var phi))
        {
            if (phi.Replacement is not null) continue;
            if ((budget -= phi.Inputs!.Count) < 0) break;
            Value? common = null;
            foreach (var input in phi.Inputs)
            {
                var value = input.Resolve();
                if (value == phi) continue;
                if (common is not null && common != value)
                {
                    common = null;
                    break;
                }
                common = value;
            }
            if (common is null) continue;
            phi.Replacement = common;
            if (phi.Users is null) continue;
            if ((budget -= phi.Users.Count) < 0) break;
            foreach (var user in phi.Users)
            {
                work.Enqueue(user);
                if (common.Inputs is not null) (common.Users ??= []).Add(user);
            }
        }

        HashSet<Instruction> redundant = [];
        foreach (var copy in copies)
        {
            if (copy.Source.Resolve() != copy.Previous.Resolve()) continue;
            redundant.Add(copy.Load);
            redundant.Add(copy.Store);
        }
        return redundant;

        Value Read(Block block, int slot)
        {
            if (block.Current.TryGetValue(slot, out var value)) return value;
            block.Current[slot] = value = new Value();
            if (!block.Boundary && block.Predecessors.Count > 0)
                pending.Enqueue((block, slot, value));
            return value;
        }
    }

    public static bool HasCandidates(List<Instruction> code)
    {
        // One copy establishes identity. Only a later copy can reuse it.
        bool seen = false;
        for (int i = 1; i < code.Count; i++)
        {
            if (!storeLocalVariables.Contains(code[i].OpCode) || !IsLoad(code[i - 1])) continue;
            if (seen) return true;
            seen = true;
        }
        return false;
    }

    private static bool IsLoad(Instruction instruction) =>
        loadArguments.Contains(instruction.OpCode) || loadLocalVariables.Contains(instruction.OpCode);

    private static int Slot(Instruction instruction) => SlotIndex(instruction) +
        (loadArguments.Contains(instruction.OpCode) || storeArguments.Contains(instruction.OpCode) ? 256 : 0);
}
