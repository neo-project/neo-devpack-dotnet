// Copyright (C) 2015-2026 The Neo Project.
//
// StackPermutationTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class StackPermutationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void WholeRunCancelsAcrossPeepholePadding()
    {
        var script = Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.PUSH3, OpCode.ROT,
            OpCode.ROT, OpCode.ROT, OpCode.SWAP, OpCode.SWAP, OpCode.RET);
        var graph = Parse(script);
        var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        byte[] result = nef.Script.AsMemory().ToArray();
        Assert.AreSequenceEqual(Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.PUSH3, OpCode.RET), result);
        Assert.AreSequenceEqual(Run(script).Stack, Run(result).Stack);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        var engine = new TestEngine(true);
        engine.Execute(new Script(script));
        long before = engine.FeeConsumed.Value;
        engine.Execute(new Script(result));
        TestContext.WriteLine($"METRIC Permutation {before} -> {engine.FeeConsumed.Value} datoshi");
        Assert.IsTrue(engine.FeeConsumed.Value < before);
    }

    private static byte[] Rewrite(byte[] bytes, params int[] entries)
    {
        var graph = Parse(bytes, entries);
        graph.SimplifyStackPermutations();
        return graph.Emit().Item1.Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void ExhaustiveVmOracleForEveryPermutationUpToSixMoves()
    {
        OpCode[] moves = [OpCode.SWAP, OpCode.ROT, OpCode.REVERSE3, OpCode.REVERSE4];
        byte[] prefix = Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.PUSH3, OpCode.PUSH4);
        var best = new Dictionary<string, int>();
        int reduced = 0;
        for (int length = 0; length <= 6; length++)
        {
            for (int mask = 0; mask < 1 << (2 * length); mask++)
            {
                byte[] run = Enumerable.Range(0, length).Select(i => (byte)moves[(mask >> (2 * i)) & 3]).ToArray();
                byte[] input = [.. prefix, .. run, (byte)OpCode.RET];
                var expected = Run(input);
                string key = string.Join(",", expected.Stack);
                best.TryAdd(key, length);
                var output = Rewrite(input).Where(op => op != (byte)OpCode.NOP).ToArray();
                var result = Run(output);
                Assert.AreEqual(VMState.HALT, result.State);
                Assert.AreSequenceEqual(expected.Stack, result.Stack);
                Assert.AreEqual(best[key], output.Length - prefix.Length - 1);
                Assert.IsTrue(output.Sum(op => (long)ApplicationEngine.OpCodePriceTable[op]) <=
                    input.Sum(op => (long)ApplicationEngine.OpCodePriceTable[op]));
                Assert.AreSequenceEqual(output, Rewrite(output));
                if (output.Length < input.Length) reduced++;
            }
        }
        Assert.AreEqual(24, best.Count);
        TestContext.WriteLine($"METRIC 5461 runs, {reduced} reduced");
    }

    [TestMethod]
    public void EntriesUnderflowAndUnknownEffectsBreakTheProof()
    {
        byte[] script = Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.SWAP, OpCode.SWAP, OpCode.RET);
        Assert.AreSequenceEqual(script, Rewrite(script, 0, 2));
        Assert.AreSequenceEqual(script, Rewrite(script, 0, 3));
        byte[] jump = [(byte)OpCode.JMP, 5, .. script];
        Assert.AreSequenceEqual(jump, Rewrite(jump));
        foreach (byte[] invalid in new[]
        {
            script[1..], Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.DROP, OpCode.SWAP, OpCode.SWAP, OpCode.RET),
            Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.REVERSE3, OpCode.REVERSE3, OpCode.RET)
        })
        {
            Assert.AreSequenceEqual(invalid, Rewrite(invalid));
            Assert.AreEqual(VMState.FAULT, Run(Rewrite(invalid)).State);
        }
    }

    [TestMethod]
    public void SlotInputsAndLongRunsPreserveObjectIdentity()
    {
        byte[] script = [(byte)OpCode.NEWARRAY0, (byte)OpCode.INITSLOT, 1, 1, (byte)OpCode.LDARG0,
            (byte)OpCode.STLOC0, (byte)OpCode.LDLOC0, (byte)OpCode.LDARG0,
            .. Enumerable.Repeat((byte)OpCode.SWAP, 4096),
            .. Bytes(OpCode.PUSH1, OpCode.APPEND, OpCode.SIZE, OpCode.RET)];
        var graph = Parse(script);
        graph.SimplifyStackPermutations();
        graph.RemoveUnreachable();
        var output = graph.Emit().Item1.Script.AsMemory().ToArray();
        Assert.AreEqual(script.Length - 4096, output.Length);
        Assert.AreSequenceEqual(new[] { "Integer:1" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    private static ScriptGraph Parse(byte[] script, params int[] entries)
    {
        var nef = new NefFile { Compiler = "test", Source = "test.cs", Tokens = [], Script = script };
        var manifest = new ContractManifest
        {
            Name = "Test",
            Groups = [],
            SupportedStandards = [],
            Permissions = [],
            Trusts = WildcardContainer<ContractPermissionDescriptor>.Create(),
            Abi = new ContractAbi
            {
                Methods = (entries.Length == 0 ? new[] { 0 } : entries).Select(offset =>
                    new ContractMethodDescriptor
                    {
                        Name = $"method{offset}",
                        Offset = offset,
                        Parameters = [],
                        ReturnType = ContractParameterType.Any
                    }).ToArray(),
                Events = []
            }
        };
        return ScriptGraph.Parse(nef, manifest);
    }

    private static (VMState State, string[] Stack) Run(byte[] script)
    {
        using ExecutionEngine engine = new();
        engine.LoadScript(new Script(script, true));
        var state = engine.Execute();
        return (state, engine.ResultStack.Select(item => item.Type + ":" + item.GetInteger()).ToArray());
    }

    private static byte[] Bytes(params OpCode[] ops) => ops.Select(op => (byte)op).ToArray();
}
