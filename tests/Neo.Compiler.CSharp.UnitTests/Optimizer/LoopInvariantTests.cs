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
    public void BalancedBinaryBodyWithComparisonBackEdge()
    {
        // Decrement a counter and continue while the result is greater than zero.
        byte[] original = Loop(OpCode.PUSH3);
        byte[] script = [.. original[..14], .. Bytes(OpCode.PUSHF, OpCode.DROP, OpCode.LDLOC1,
            OpCode.PUSH1, OpCode.SUB, OpCode.DUP, OpCode.STLOC1, OpCode.PUSH0, OpCode.JMPGT), 244,
            .. original[20..]];
        script[9] = 16;
        var output = Hoist(script);
        var expected = script.ToArray();
        expected[23] = 248;
        Assert.AreSequenceEqual(expected, output);
        Assert.AreEqual(VMState.HALT, Run(output).State);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
        Assert.AreSequenceEqual(new[] { "Integer:21" }, Run(output).Stack);
    }

    [TestMethod]
    public void RejectsBodiesThatConsumeValuesFromBeforeLoopEntry()
    {
        foreach (var operation in new[] { OpCode.SUB, OpCode.STLOC1, OpCode.DROP, OpCode.DUP, OpCode.INC })
        {
            var script = Loop(OpCode.PUSH2);
            script[14] = (byte)operation;
            Assert.AreSequenceEqual(script, Hoist(script));
        }

        var unconditional = Loop(OpCode.PUSH2);
        unconditional[18] = (byte)OpCode.JMP;
        Assert.AreSequenceEqual(unconditional, Hoist(unconditional));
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

    private static byte[] Diamond(OpCode count)
    {
        var single = Loop(count);
        byte[] script = [.. single[..14], .. Bytes(OpCode.LDLOC1, OpCode.PUSH1, OpCode.AND, OpCode.JMPIF), 6,
            .. Bytes(OpCode.PUSH2, OpCode.DROP, OpCode.JMP), 4, .. Bytes(OpCode.PUSH3, OpCode.DROP),
            .. single[14..]];
        script[9] = 23;
        script[30] = 237;
        return script;
    }

    [TestMethod]
    public void DiamondWithBalancedArmsPreservesResultsAndSavesGas()
    {
        foreach (var count in new[] { OpCode.PUSH1, OpCode.PUSH2, OpCode.PUSH16 })
        {
            var script = Diamond(count);
            var optimized = Hoist(script);
            var expected = script.ToArray();
            expected[30] = 241;
            Assert.AreSequenceEqual(expected, optimized);
            Assert.AreSequenceEqual(optimized, Hoist(optimized));
            Assert.AreEqual(VMState.HALT, Run(optimized).State);
            Assert.AreSequenceEqual(new[] { "Integer:21" }, Run(optimized).Stack);
            Assert.AreSequenceEqual(Run(script).Stack, Run(optimized).Stack);
            var engine = new TestEngine(true);
            engine.Execute(new Script(script));
            long before = engine.FeeConsumed.Value;
            engine.Execute(new Script(optimized));
            TestContext.WriteLine($"METRIC Diamond {count} {before} -> {engine.FeeConsumed.Value} datoshi");
            if (count == OpCode.PUSH1) Assert.AreEqual(before, engine.FeeConsumed.Value);
            else Assert.IsTrue(engine.FeeConsumed.Value < before);
        }
    }

    [TestMethod]
    public void RejectsMultipleEntriesUnequalDepthsHeaderReentryAndConditionalWrites()
    {
        foreach (var (index, value) in new (int, byte)[]
        {
            (20, (byte)OpCode.STLOC0), (24, (byte)OpCode.STLOC0), (24, (byte)OpCode.DUP),
            (20, (byte)OpCode.CALLA), (18, 14), (18, 250), (18, 252),
            (17, (byte)OpCode.JMP), (21, (byte)OpCode.JMPGT), (9, 15)
        })
        {
            var script = Diamond(OpCode.PUSH3);
            script[index] = value;
            Assert.AreSequenceEqual(script, Hoist(script), $"Index {index} value {value}");
        }

        var original = Diamond(OpCode.PUSH3);
        Assert.AreSequenceEqual(original, Hoist(original, 0, 23));
    }

    [TestMethod]
    public void PipelineHandlesPeepholePaddingAndLiveConditionalStores()
    {
        foreach (bool live in new[] { false, true })
        {
            var script = Diamond(OpCode.PUSH16);
            if (live)
            {
                script[3] = 3;
                script[20] = script[24] = (byte)OpCode.STLOC2;
                script = [.. script[..^1], .. Bytes(OpCode.LDLOC2, OpCode.ADD, OpCode.RET)];
            }

            var graph = Parse(script);
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
            var (address, back) = nef.Script.EnumerateInstructions()
                .Single(p => p.instruction.OpCode == OpCode.JMPIF && p.instruction.TokenI8 < 0);
            Assert.AreEqual(OpCode.LDLOC1, nef.Script.GetInstruction(address + back.TokenI8).OpCode);
            byte[] optimized = nef.Script.AsMemory().ToArray();
            Assert.AreEqual(VMState.HALT, Run(optimized).State);
            Assert.AreSequenceEqual(new[] { live ? "Integer:24" : "Integer:21" }, Run(optimized).Stack);
            Assert.AreSequenceEqual(Run(script).Stack, Run(optimized).Stack);
        }
    }

    private static byte[] Nested(OpCode outer, OpCode inner) =>
    [
        .. Bytes(OpCode.PUSH3, OpCode.PUSH7, OpCode.INITSLOT), 4, 2,
        .. Bytes(outer, OpCode.STLOC1, OpCode.LDARG0, OpCode.LDARG1, OpCode.MUL, OpCode.STLOC0),
        .. Bytes(inner, OpCode.STLOC3, OpCode.LDARG0, OpCode.LDARG1, OpCode.SUB, OpCode.STLOC2),
        .. Bytes(OpCode.LDLOC3, OpCode.DEC, OpCode.DUP, OpCode.STLOC3, OpCode.JMPIF), 248,
        .. Bytes(OpCode.LDLOC1, OpCode.DEC, OpCode.DUP, OpCode.STLOC1, OpCode.JMPIF), 236,
        .. Bytes(OpCode.LDLOC0, OpCode.LDLOC2, OpCode.ADD, OpCode.RET)
    ];

    [TestMethod]
    public void NestedLoopsSkipOnlyTheirOwnAssignment()
    {
        foreach (var (outer, inner) in new[]
        {
            (OpCode.PUSH1, OpCode.PUSH1), (OpCode.PUSH4, OpCode.PUSH1),
            (OpCode.PUSH1, OpCode.PUSH3), (OpCode.PUSH4, OpCode.PUSH3)
        })
        {
            var script = Nested(outer, inner);
            var expected = script.ToArray();
            expected[22] = 252;
            expected[28] = 240;
            var output = Hoist(script);
            Assert.AreSequenceEqual(expected, output);
            Assert.AreSequenceEqual(output, Hoist(output));
            Assert.AreSequenceEqual(new[] { "Integer:25" }, Run(output).Stack);
            var engine = new TestEngine(true);
            engine.Execute(new Script(script));
            long before = engine.FeeConsumed.Value;
            engine.Execute(new Script(output));
            TestContext.WriteLine($"METRIC Nested {outer} x {inner} {before} -> {engine.FeeConsumed.Value} datoshi");
            if (outer == OpCode.PUSH1 && inner == OpCode.PUSH1) Assert.AreEqual(before, engine.FeeConsumed.Value);
            else Assert.IsTrue(engine.FeeConsumed.Value < before);

            var graph = Parse(script);
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
            var result = nef.Script.AsMemory().ToArray();
            Assert.AreEqual(VMState.HALT, Run(result).State);
            Assert.AreSequenceEqual(Run(script).Stack, Run(result).Stack);
            Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        }
    }

    [TestMethod]
    public void InnerLoopMayDependOnOuterCounterButCannotOverwriteOuterResult()
    {
        var script = Nested(OpCode.PUSH4, OpCode.PUSH3);
        script[13] = (byte)OpCode.LDLOC1;
        var output = Hoist(script);
        Assert.AreEqual(252, output[22]);
        Assert.AreEqual(240, output[28]);
        Assert.AreSequenceEqual(new[] { "Integer:19" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);

        script[16] = (byte)OpCode.STLOC0;
        script[30] = (byte)OpCode.LDLOC0;
        output = Hoist(script);
        Assert.AreEqual(252, output[22]);
        Assert.AreEqual(236, output[28]);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    [TestMethod]
    public void InnerEdgesMustRespectEntryAndStackDepth()
    {
        foreach (byte offset in new byte[] { 0, 249, 247, 243, 244 })
        {
            var script = Nested(OpCode.PUSH4, OpCode.PUSH3);
            script[22] = offset;
            Assert.AreSequenceEqual(script, Hoist(script), $"Back edge {offset}");
        }
        var entry = Nested(OpCode.PUSH4, OpCode.PUSH3);
        Assert.AreSequenceEqual(entry, Hoist(entry, 0, 17));
        entry[21] = (byte)OpCode.JMP;
        Assert.AreSequenceEqual(entry, Hoist(entry));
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
