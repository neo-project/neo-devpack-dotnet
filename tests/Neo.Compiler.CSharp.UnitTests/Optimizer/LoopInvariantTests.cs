// Copyright (C) 2015-2026 The Neo Project.
//
// LoopInvariantTests.cs file belongs to the neo project and is free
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
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class LoopInvariantTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Loop(OpCode count, OpCode operation = OpCode.MUL, OpCode divisor = OpCode.PUSH3) =>
    [
        (byte)divisor, (byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 2, 2,
        (byte)count, (byte)OpCode.STLOC1, (byte)OpCode.LDLOC1, (byte)OpCode.JMPIFNOT, 12,
        .. Bytes(OpCode.LDARG0, OpCode.LDARG1, operation, OpCode.STLOC0),
        .. Bytes(OpCode.LDLOC1, OpCode.DEC, OpCode.DUP, OpCode.STLOC1, OpCode.JMPIF), 248,
        .. Bytes(OpCode.LDLOC0, OpCode.RET)
    ];

    private static byte[] Hoist(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        graph.HoistLoopInvariants();
        return graph.Emit().Item1.Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void OnlyTheBackEdgeMovesAndRepeatedIterationsCostLess()
    {
        foreach (var count in new[] { OpCode.PUSH1, OpCode.PUSH2, OpCode.PUSH16 })
        {
            var original = Loop(count);
            var optimized = Hoist(original);
            var expected = original.ToArray();
            expected[19] = 252;
            Assert.AreSequenceEqual(expected, optimized);
            Assert.AreSequenceEqual(optimized, Hoist(optimized));
            Assert.AreSequenceEqual(new[] { "Integer:21" }, Run(optimized).Stack);
            Assert.AreSequenceEqual(Run(original).Stack, Run(optimized).Stack);
            var engine = new TestEngine(true);
            engine.Execute(new Script(original));
            long before = engine.FeeConsumed.Value;
            engine.Execute(new Script(optimized));
            TestContext.WriteLine($"METRIC {count} {before} -> {engine.FeeConsumed.Value} datoshi");
            if (count == OpCode.PUSH1) Assert.AreEqual(before, engine.FeeConsumed.Value);
            else Assert.IsTrue(engine.FeeConsumed.Value < before);
        }
    }

    [TestMethod]
    public void NoSpeculationOnZeroTripsAndFirstFaultIsPreserved()
    {
        foreach (var count in new[] { OpCode.PUSH0, OpCode.PUSH1 })
        {
            var script = Loop(count, OpCode.DIV, OpCode.PUSH0);
            script[20] = (byte)OpCode.PUSH1;
            var after = Hoist(script);
            Assert.AreEqual(count == OpCode.PUSH0 ? VMState.HALT : VMState.FAULT, Run(after).State);
            Assert.AreEqual(Run(script).State, Run(after).State);
        }
    }

    [TestMethod]
    public void FullPipelineKeepsLoopConditionAndShortensLongBranch()
    {
        byte[] original = Loop(OpCode.PUSH3);
        byte[] script = [.. original[..18], (byte)OpCode.JMPIF_L, 248, 255, 255, 255, .. original[20..]];
        script[9] = 15;
        var graph = Parse(script);
        var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        Assert.AreSequenceEqual(Run(script).Stack, Run(nef.Script.AsMemory().ToArray()).Stack);
        var (address, back) = nef.Script.EnumerateInstructions().Single(p => p.instruction.OpCode == OpCode.JMPIF);
        Assert.AreEqual(OpCode.LDLOC1, nef.Script.GetInstruction(address + back.TokenI8).OpCode);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
    }

    [TestMethod]
    public void RejectsVariantInputsSideEffectsAlternateEntriesAndStackGrowth()
    {
        foreach (var (index, replacement) in new[]
        {
            (10, OpCode.LDLOC1), (11, OpCode.LDLOC0), (12, OpCode.PICKITEM),
            (15, OpCode.CALLA), (15, OpCode.DUP), (15, OpCode.SETITEM),
            (17, OpCode.STLOC0), (17, OpCode.STARG0)
        })
        {
            var script = Loop(OpCode.PUSH2);
            script[index] = (byte)replacement;
            Assert.AreSequenceEqual(script, Hoist(script));
        }
        var entry = Loop(OpCode.PUSH2);
        Assert.AreSequenceEqual(entry, Hoist(entry, 0, 12));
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
