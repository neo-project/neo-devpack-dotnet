// Copyright (C) 2015-2026 The Neo Project.
//
// ContractCost.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.ControlFlow;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer;

/// <summary>Why a structural opcode price range could not be computed.</summary>
public enum CostLimit
{
    None,
    Cycle,
    DynamicCall,
    Interop,
    ExceptionFlow,
    InvalidTarget,
    Overflow
}

/// <summary>Base opcode prices along normal paths from one ABI entry.</summary>
public sealed record MethodCost(string Name, int Offset, long? Minimum, long? Maximum, CostLimit Limit);

/// <summary>
/// Static script inventory and per-entry ranges in base opcode price units.
/// These values exclude runtime fee factors, storage costs and interop fees.
/// </summary>
public sealed record ContractCost(int ScriptBytes, int InstructionCount, long StaticPrice, IReadOnlyList<MethodCost> Methods)
{
    /// <summary>
    /// Analyze a fixed script without executing or changing it. The inventory
    /// counts each instruction once. A direct call adds its callee and return
    /// path. Conditional edges contribute alternative paths.
    /// </summary>
    public static ContractCost Analyze(NefFile nef, ContractManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(nef);
        ArgumentNullException.ThrowIfNull(manifest);
        // Exclude the synthetic RET appended by the disassembler.
        var code = nef.Script.EnumerateInstructions().TakeWhile(item => item.address < nef.Script.Length).ToArray();
        var nodes = new Dictionary<int, Node>(code.Length);
        long total = 0;
        foreach (var (address, instruction) in code)
        {
            long price = ApplicationEngine.OpCodePriceTable[(byte)instruction.OpCode];
            total += price;
            nodes.Add(address, new Node(price));
        }

        Queue<Node> ready = new();
        foreach (var (address, instruction) in code)
        {
            var node = nodes[address];
            var op = instruction.OpCode;
            switch (op)
            {
                case OpCode.RET:
                    break;
                case OpCode.CALLA or OpCode.CALLT:
                    node.Limit = CostLimit.DynamicCall;
                    break;
                case OpCode.SYSCALL:
                    node.Limit = CostLimit.Interop;
                    break;
                case OpCode.TRY or OpCode.TRY_L or OpCode.ENDTRY or OpCode.ENDTRY_L or OpCode.ENDFINALLY
                    or OpCode.ABORT or OpCode.ABORTMSG or OpCode.THROW:
                    node.Limit = CostLimit.ExceptionFlow;
                    break;
                default:
                    bool branch = conditionalJump.Contains(op) || conditionalJump_L.Contains(op);
                    node.Call = op is OpCode.CALL or OpCode.CALL_L;
                    if (branch || node.Call || unconditionalJump.Contains(op))
                        Connect(JumpTarget.ComputeJumpTarget(address, instruction));
                    if (!unconditionalJump.Contains(op) && address + instruction.Size < nef.Script.Length)
                        Connect(address + instruction.Size);
                    break;
            }
            if (node.Pending == 0) ready.Enqueue(node);

            void Connect(int address)
            {
                if (!nodes.TryGetValue(address, out var child))
                {
                    node.Limit = CostLimit.InvalidTarget;
                    return;
                }
                (child.Parents ??= []).Add(node);
                node.Pending++;
            }
        }

        // Reverse topological order shares suffixes across all ABI entries.
        // Any node still waiting for a successor can reach a cycle.
        while (ready.TryDequeue(out var child))
        {
            if (child.Parents is null) continue;
            foreach (var parent in child.Parents)
            {
                parent.Include(child);
                if (--parent.Pending == 0) ready.Enqueue(parent);
            }
        }

        var methods = manifest.Abi.Methods.Select(method =>
        {
            nodes.TryGetValue(method.Offset, out var node);
            CostLimit limit = node is null ? CostLimit.InvalidTarget :
                node.Pending > 0 ? CostLimit.Cycle : node.Limit;
            return limit == CostLimit.None
                ? new MethodCost(method.Name, method.Offset, node!.Minimum, node.Maximum, limit)
                : new MethodCost(method.Name, method.Offset, null, null, limit);
        }).ToArray();
        return new ContractCost(nef.Script.Length, code.Length, total, Array.AsReadOnly(methods));
    }

    private sealed class Node(long price)
    {
        public List<Node>? Parents;
        public CostLimit Limit;
        public bool Call;
        public int Pending;
        private long? minimum;
        private long maximum;
        public long Minimum => price + (minimum ?? 0);
        public long Maximum => price + maximum;

        public void Include(Node child)
        {
            if (Limit != CostLimit.None) return;
            if (child.Limit != CostLimit.None)
            {
                Limit = child.Limit;
                return;
            }
            // Shared callees can make the expanded path grow exponentially.
            if (child.Maximum > long.MaxValue - price - (Call ? maximum : 0))
            {
                Limit = CostLimit.Overflow;
                return;
            }
            if (Call)
            {
                minimum = (minimum ?? 0) + child.Minimum;
                maximum += child.Maximum;
            }
            else
            {
                minimum = Math.Min(minimum ?? long.MaxValue, child.Minimum);
                maximum = Math.Max(maximum, child.Maximum);
            }
        }
    }
}
