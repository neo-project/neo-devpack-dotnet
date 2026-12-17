// Copyright (C) 2015-2026 The Neo Project.
//
// ConditionalConstants.cs file belongs to the neo project and is free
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
using System.Linq;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer;

/// <summary>
/// Propagates truth values for local branch operands over executable edges.
/// No value is substituted into a data use, where its VM type would matter.
/// </summary>
internal static class ConditionalConstants
{
    // A block parameter denotes the version of a slot at entry. Copies bind
    // to the current definition, so a later write cannot change their meaning.
    private readonly record struct Value(bool? Literal = null, byte? Parameter = null)
    {
        public bool? Evaluate(Dictionary<byte, bool> inputs) =>
            Parameter is byte slot && inputs.TryGetValue(slot, out bool value) ? value : Literal;
    }

    private sealed class Block
    {
        private readonly Dictionary<byte, Value> definitions = [];
        private bool resetsFrame;
        public readonly Instruction Exit;
        public readonly Instruction? Load;
        public readonly Value Condition;
        public Block? Taken, FallThrough;
        public bool Pending;

        // Null is unreachable. On a reachable edge, absent slots are unknown.
        public Dictionary<byte, bool>? Inputs;

        public Block(List<Instruction> code)
        {
            Exit = code[^1];
            for (int i = 0; i < code.Count; i++)
            {
                var op = code[i].OpCode;
                if (op == OpCode.INITSLOT)
                {
                    definitions.Clear();
                    resetsFrame = true;
                }
                else if (storeLocalVariables.Contains(op))
                    definitions[SlotIndex(code[i])] = i == 0 ? default : Read(code[i - 1]);
            }

            if (code.Count >= 2 && IsBooleanJump(Exit.OpCode))
            {
                Condition = Read(code[^2]);
                if (loadLocalVariables.Contains(code[^2].OpCode)) Load = code[^2];
            }
        }

        private Value Read(Instruction input)
        {
            if (TryGetTruth(input, out bool truth)) return new(truth);
            if (!loadLocalVariables.Contains(input.OpCode)) return default;
            byte slot = SlotIndex(input);
            if (definitions.TryGetValue(slot, out var defined)) return defined;
            return resetsFrame ? default : new(Parameter: slot);
        }

        public Dictionary<byte, bool> Output()
        {
            if (definitions.Count == 0 && !resetsFrame) return Inputs!;
            Dictionary<byte, bool> output = resetsFrame ? [] : new(Inputs!);
            foreach (var (slot, value) in definitions)
            {
                if (value.Evaluate(Inputs!) is bool known) output[slot] = known;
                else output.Remove(slot);
            }
            return output;
        }
    }

    internal static bool TryGetTruth(Instruction input, out bool truth)
    {
        switch (input.OpCode)
        {
            case OpCode.PUSHF:
            case OpCode.PUSH0:
                truth = false;
                return true;
            case OpCode.PUSHT:
            case OpCode.PUSHM1:
            case >= OpCode.PUSH1 and <= OpCode.PUSH16:
                truth = true;
                return true;
            case >= OpCode.PUSHINT8 and <= OpCode.PUSHINT256:
                // Zero is the only all-zero signed integer encoding.
                truth = input.Operand.Span.ContainsAnyExcept((byte)0);
                return true;
            default:
                truth = false;
                return false;
        }
    }

    private static bool IsBooleanJump(OpCode code) =>
        code is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L;

    public static Dictionary<Instruction, bool> Analyze(List<List<Instruction>> code,
        Dictionary<Instruction, Instruction> jumps, HashSet<Instruction> entries)
    {
        Dictionary<Instruction, bool> result = [];
        if (!code.Any(b => b.Count >= 2 && IsBooleanJump(b[^1].OpCode)
            && loadLocalVariables.Contains(b[^2].OpCode))) return result;

        var blocks = code.ToDictionary(b => b[0], b => new Block(b));
        Queue<Block> work = new();
        for (int i = 0; i < code.Count; i++)
        {
            var first = code[i][0];
            var block = blocks[first];
            if (i == 0 || entries.Contains(first)) Merge(block, []);
            var op = block.Exit.OpCode;
            if (jumps.TryGetValue(block.Exit, out var target))
            {
                if (op is OpCode.ENDTRY or OpCode.ENDTRY_L)
                    Merge(blocks[target], []); // A finally handler can change locals.
                else if (unconditionalJump.Contains(op) || conditionalJump.Contains(op) || conditionalJump_L.Contains(op))
                    block.Taken = blocks[target];
            }
            if (i + 1 < code.Count && !unconditionalJump.Contains(op)
                && op is not (OpCode.RET or OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG
                    or OpCode.ENDTRY or OpCode.ENDTRY_L or OpCode.ENDFINALLY))
                block.FallThrough = blocks[code[i + 1][0]];
        }

        while (work.TryDequeue(out var block))
        {
            block.Pending = false;
            var output = block.Output();
            bool? condition = block.Condition.Evaluate(block.Inputs!);
            bool jumpsIf = block.Exit.OpCode is OpCode.JMPIF or OpCode.JMPIF_L;
            if (block.Taken is not null && (condition is null || condition == jumpsIf)) Merge(block.Taken, output);
            if (block.FallThrough is not null && (condition is null || condition != jumpsIf)) Merge(block.FallThrough, output);
        }

        // Wait for back edges to reach a fixed point before rewriting any use.
        foreach (var block in blocks.Values)
            if (block.Load is not null && block.Inputs is not null && block.Condition.Evaluate(block.Inputs) is bool truth)
                result.Add(block.Load, truth);
        return result;

        void Merge(Block target, Dictionary<byte, bool> incoming)
        {
            if (target.Inputs is null) target.Inputs = new(incoming);
            else
            {
                // A parameter is constant only while all executable predecessors agree.
                bool changed = false;
                foreach (var (slot, value) in target.Inputs)
                    if (!incoming.TryGetValue(slot, out bool other) || value != other)
                        changed |= target.Inputs.Remove(slot);
                if (!changed) return;
            }
            if (target.Pending) return;
            target.Pending = true;
            work.Enqueue(target);
        }
    }
}
