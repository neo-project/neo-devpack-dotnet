// Copyright (C) 2015-2026 The Neo Project.
//
// NopBufferDeadStores.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer;

internal static class DeadStores
{
    private sealed class Block(int start)
    {
        public readonly int Start = start;
        public int End;
        public readonly List<Block> Successors = [];
        public readonly List<Block> Predecessors = [];
        public Instruction? Frame;
        public bool Reached;
        public BigInteger LiveIn;
        public bool Queued;

        public void Link(Block target)
        {
            Successors.Add(target);
            target.Predecessors.Add(this);
        }
    }

    public static void Rewrite(List<(int address, Instruction instruction)> code,
        Dictionary<Instruction, HashSet<Instruction>> incoming, ContractManifest manifest, byte[] output)
    {
        if (!code.Exists(item => item.instruction.OpCode == OpCode.INITSLOT)
            || !code.Exists(item => storeLocalVariables.Contains(item.instruction.OpCode))) return;

        var entries = manifest.Abi.Methods.Select(method => method.Offset).ToHashSet();
        List<Block> blocks = [];
        Dictionary<Instruction, Block> branches = [];
        Stack<Block> work = [];
        for (int i = 0; i < code.Count; i++)
        {
            var (address, instruction) = code[i];
            if (i == 0 || entries.Contains(address) || incoming.ContainsKey(instruction)
                || instruction.OpCode == OpCode.INITSLOT || allowedBasicBlockEnds.Contains(code[i - 1].instruction.OpCode))
                blocks.Add(new Block(i));
            blocks[^1].End = i;
            if (IsBranch(instruction.OpCode)) branches.Add(instruction, blocks[^1]);
        }

        // A slot index is only valid if every path has the same frame.
        // Calls, handlers, address-taken entries and ABI roots start unknown.
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var (address, first) = code[block.Start];
            if (first.OpCode == OpCode.INITSLOT) Visit(block, first);
            else if (i == 0 || entries.Contains(address)) Visit(block, null);
            if (incoming.TryGetValue(first, out var sources))
                foreach (var source in sources)
                {
                    if (branches.TryGetValue(source, out var predecessor)) predecessor.Link(block);
                    else Visit(block, null);
                }

            var op = code[block.End].instruction.OpCode;
            if (i + 1 < blocks.Count && (!allowedBasicBlockEnds.Contains(op) || IsConditional(op)))
                block.Link(blocks[i + 1]);
            else if (i + 1 < blocks.Count && op is OpCode.CALL or OpCode.CALL_L or OpCode.TRY or OpCode.TRY_L)
                Visit(blocks[i + 1], null);
        }

        while (work.TryPop(out var block))
            foreach (var successor in block.Successors)
                Visit(successor, block.Frame);

        // Solve backwards before touching any bytes. A loop may discover a
        // read only after the first visit to its latch. Limit repeated scans.
        foreach (var block in blocks) Enqueue(block);
        long budget = 32L * code.Count;
        while (work.TryPop(out var block))
        {
            block.Queued = false;
            budget -= block.End - block.Start + 1;
            if (budget < 0) return;
            var live = Transfer(block, false);
            if (live == block.LiveIn) continue;
            block.LiveIn = live;
            foreach (var predecessor in block.Predecessors) Enqueue(predecessor);
        }
        foreach (var block in blocks)
            Transfer(block, true);

        void Visit(Block block, Instruction? frame)
        {
            if (code[block.Start].instruction.OpCode == OpCode.INITSLOT)
                frame = code[block.Start].instruction;
            if (block.Reached && (block.Frame is null || block.Frame == frame)) return;
            block.Frame = block.Reached ? null : frame;
            block.Reached = true;
            work.Push(block);
        }

        void Enqueue(Block block)
        {
            if (block.Queued) return;
            block.Queued = true;
            work.Push(block);
        }

        BigInteger Transfer(Block block, bool emit)
        {
            if (block.Frame is null) return BigInteger.MinusOne;
            int locals = block.Frame.Operand.Span[0];
            int arguments = block.Frame.Operand.Span[1];
            var live = BigInteger.Zero;
            foreach (var successor in block.Successors) live |= successor.LiveIn;
            if (block.Successors.Count == 0 && code[block.End].instruction.OpCode != OpCode.RET)
                live = BigInteger.MinusOne;

            for (int i = block.End; i >= block.Start; i--)
            {
                var (address, instruction) = code[i];
                var op = instruction.OpCode;
                if (op is OpCode.RET or OpCode.NOP || unconditionalJump.Contains(op)) continue;
                if (loadLocalVariables.Contains(op) && SlotIndex(instruction) < locals)
                    live |= BigInteger.One << SlotIndex(instruction);
                else if (storeLocalVariables.Contains(op) && SlotIndex(instruction) < locals &&
                    i > block.Start && SafeInput(code[i - 1].instruction))
                {
                    var mask = BigInteger.One << SlotIndex(instruction);
                    if ((live & mask).IsZero)
                    {
                        // The removed producer cannot make another local live.
                        int start = code[--i].address;
                        if (emit) output.AsSpan(start, address + instruction.Size - start).Fill((byte)OpCode.NOP);
                    }
                    live &= ~mask;
                }
                else if (op == OpCode.ISNULL && i > block.Start && SafeInput(code[i - 1].instruction))
                    continue;
                else if ((op is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L)
                    && i > block.Start && (IsLiteral(code[i - 1].instruction.OpCode)
                        || code[i - 1].instruction.OpCode == OpCode.ISNULL))
                    continue;
                else if (!SafeInput(instruction))
                    live = BigInteger.MinusOne; // A potential fault exposes the frame.
            }
            return live;

            bool SafeInput(Instruction producer) => IsLiteral(producer.OpCode)
                || (loadLocalVariables.Contains(producer.OpCode) && SlotIndex(producer) < locals)
                || (loadArguments.Contains(producer.OpCode) && SlotIndex(producer) < arguments);
        }
    }

    private static bool IsLiteral(OpCode op) => pushConstInt.Contains(op) || pushInt.Contains(op)
        || pushBool.Contains(op) || op == OpCode.PUSHNULL;

    private static bool IsBranch(OpCode op) => unconditionalJump.Contains(op) || IsConditional(op);

    private static bool IsConditional(OpCode op) => conditionalJump.Contains(op) || conditionalJump_L.Contains(op);
}
