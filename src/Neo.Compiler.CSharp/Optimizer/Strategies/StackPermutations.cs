// Copyright (C) 2015-2026 The Neo Project.
//
// StackPermutations.cs file belongs to the neo project and is free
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
/// Compose fixed-depth stack permutations without reading or copying values.
/// A four-item suffix has just 24 possible orders, independent of run length.
/// </summary>
internal static class StackPermutations
{
    private readonly record struct Order(int A, int B, int C, int D)
    {
        public Order Apply(OpCode op) => op switch
        {
            OpCode.SWAP => new(A, B, D, C),
            OpCode.ROT => new(A, C, D, B),
            OpCode.REVERSE3 => new(A, D, C, B),
            OpCode.REVERSE4 => new(D, C, B, A),
            _ => this
        };
    }

    private static readonly Order Identity = new(0, 1, 2, 3);
    private static readonly Dictionary<(int Depth, Order Order), (long Price, OpCode[] Code)> Plans = BuildPlans();

    public static int Depth(OpCode op) => op switch
    {
        OpCode.SWAP => 2,
        OpCode.ROT or OpCode.REVERSE3 => 3,
        OpCode.REVERSE4 => 4,
        _ => 0
    };

    private static Dictionary<(int, Order), (long, OpCode[])> BuildPlans()
    {
        Dictionary<(int, Order), (long, OpCode[])> plans = [];
        OpCode[] moves = [OpCode.SWAP, OpCode.ROT, OpCode.REVERSE3, OpCode.REVERSE4];
        for (int depth = 2; depth <= 4; depth++)
        {
            // Dijkstra's algorithm with code size as a secondary objective.
            PriorityQueue<(Order Order, OpCode[] Code), (long Price, int Length)> queue = new();
            queue.Enqueue((Identity, []), (0, 0));
            while (queue.TryDequeue(out var current, out var cost))
            {
                if (!plans.TryAdd((depth, current.Order), (cost.Price, current.Code))) continue;
                foreach (var op in moves)
                {
                    if (Depth(op) > depth) continue;
                    var next = current.Order.Apply(op);
                    long price = cost.Price + ApplicationEngine.OpCodePriceTable[(byte)op];
                    queue.Enqueue((next, [.. current.Code, op]), (price, cost.Length + 1));
                }
            }
        }
        return plans;
    }

    public static void Rewrite(List<Instruction> block, Dictionary<Instruction, Instruction> replacements)
    {
        int available = 0;
        for (int i = 0; i < block.Count;)
        {
            var op = block[i].OpCode;
            if (Depth(op) == 0)
            {
                if (push.Contains(op) || loadArguments.Contains(op) || loadLocalVariables.Contains(op)
                    || loadStaticFields.Contains(op)) available++;
                else if (op != OpCode.NOP) available = 0;
                i++;
                continue;
            }

            int start = i;
            int depth = 0;
            int moves = 0;
            long price = 0;
            var order = Identity;
            for (; i < block.Count; i++)
            {
                op = block[i].OpCode;
                if (op == OpCode.NOP) continue;
                int needed = Depth(op);
                if (needed == 0) break;
                if (needed > depth) depth = needed;
                moves++;
                order = order.Apply(op);
                price += ApplicationEngine.OpCodePriceTable[(byte)op];
            }

            // Removing an identity can mask an underflow. Only rely on
            // values produced on every path since the last block boundary.
            if (moves < 2 || available < depth) continue;
            var plan = Plans[(depth, order)];
            if (plan.Code.Length >= moves || plan.Price > price) continue;
            int cursor = 0;
            for (int j = start; j < i; j++)
            {
                var old = block[j];
                if (old.OpCode == OpCode.NOP) continue;
                var replacement = cursor < plan.Code.Length ? plan.Code[cursor++] : OpCode.NOP;
                if (old.OpCode != replacement)
                    replacements.Add(old, ScriptGraph.CreateInstruction(replacement));
            }
        }
    }

    public static HashSet<Instruction> RewriteProducersBeforeSwap(List<Instruction> block, Dictionary<Instruction, Instruction> replacements)
    {
        // These permutations reverse their operands, so reversing the producers removes the permutation.
        HashSet<Instruction> removed = [];
        for (int index = 0; index < block.Count; index++)
        {
            Instruction permutation = block[index];
            Instruction? count = null;
            int producerEnd = index, depth;
            if (permutation.OpCode == OpCode.REVERSEN)
            {
                if (index == 0 || !ConstantFold.TryGetPushedInteger(block[index - 1], out var value) || value <= 0 || value > index - 1)
                    continue;
                count = block[index - 1];
                producerEnd = index - 1;
                depth = (int)value;
            }
            else
            {
                depth = permutation.OpCode switch
                {
                    OpCode.SWAP => 2,
                    OpCode.REVERSE3 => 3,
                    OpCode.REVERSE4 => 4,
                    _ => 0
                };
                if (depth == 0) continue;
            }

            int start = producerEnd - depth;
            if (start < 0) continue;

            bool hasOnlyProducers = true;
            for (int i = start; i < producerEnd; i++)
                hasOnlyProducers &= IsStackIndependentProducer(block[i].OpCode);
            if (!hasOnlyProducers) continue;

            for (int offset = 0; offset < depth / 2; offset++)
            {
                var first = block[start + offset];
                var second = block[producerEnd - 1 - offset];
                replacements.Add(first, Clone(second));
                replacements.Add(second, Clone(first));
            }
            if (count is not null) removed.Add(count);
            removed.Add(permutation);
        }
        return removed;
    }

    private static Instruction Clone(Instruction instruction)
    {
        return ScriptGraph.CreateInstruction(instruction.OpCode, instruction.Operand.ToArray());
    }
}
