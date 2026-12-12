// Copyright (C) 2015-2026 The Neo Project.
//
// ArithmeticCostTests.cs file belongs to the neo project and is free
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
using System.Collections.Immutable;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class ArithmeticCostTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Reduce(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        var (nef, _, _) = ConstantFold.FoldConstants(graph.Nef, graph.Manifest);
        return nef.Script.AsMemory().ToArray();
    }

    [TestMethod]
    [DataRow(OpCode.MUL, OpCode.NEGATE)]
    [DataRow(OpCode.DIV, OpCode.NEGATE)]
    [DataRow(OpCode.XOR, OpCode.INVERT)]
    public void ReducesBothSizeAndFeesAcrossHardforks(OpCode op, OpCode replacement)
    {
        byte[] script = Bytes(OpCode.PUSH7, OpCode.DUP, OpCode.PUSHM1, op, OpCode.RET);
        var optimized = Reduce(script);
        Assert.AreSequenceEqual(Bytes(OpCode.PUSH7, OpCode.DUP, replacement, OpCode.RET), optimized);
        Assert.AreSequenceEqual(Run(script).Stack, Run(optimized).Stack);
        Assert.AreSequenceEqual(optimized, Reduce(optimized));
        foreach (var fork in Enum.GetValues<Hardfork>())
        {
            long before = Measure(script, fork);
            long after = Measure(optimized, fork);
            TestContext.WriteLine($"METRIC {fork} {op} {before} -> {after} datoshi");
            Assert.IsTrue(after < before);
        }
    }

    [TestMethod]
    public void PreservesIntegerLimitsConversionFaultsAndSignedOperands()
    {
        foreach (var op in new[] { OpCode.MUL, OpCode.DIV, OpCode.XOR })
        {
            foreach (byte[] value in new byte[][]
            {
                Bytes(OpCode.PUSHT), Bytes(OpCode.PUSHNULL), Bytes(OpCode.PUSH0), Bytes(OpCode.PUSHM1),
                [(byte)OpCode.PUSHINT8, 128], [(byte)OpCode.PUSHINT256, .. new byte[31], 128],
                [(byte)OpCode.PUSHINT256, .. Enumerable.Repeat((byte)255, 31), 127]
            })
            {
                // Pass the input through a local so binary constant folding cannot consume it.
                byte[] original = [(byte)OpCode.INITSLOT, 1, 0, .. value, (byte)OpCode.STLOC0,
                    (byte)OpCode.LDLOC0, (byte)OpCode.PUSHINT16, 255, 255, (byte)op, (byte)OpCode.RET];
                var reduced = Reduce(original);
                Assert.IsTrue(reduced.Length < original.Length);
                var before = Run(original);
                var after = Run(reduced);
                Assert.AreEqual(before.State, after.State);
                Assert.AreSequenceEqual(before.Stack, after.Stack);
            }
        }
    }

    [TestMethod]
    public void SkipsAlternateEntriesAndUnprofitableIdentities()
    {
        byte[] jump = [(byte)OpCode.JMPIF, 3, (byte)OpCode.PUSHM1, (byte)OpCode.MUL, (byte)OpCode.RET];
        Assert.AreSequenceEqual(jump, Reduce(jump));
        var abi = Bytes(OpCode.PUSHM1, OpCode.DIV, OpCode.RET);
        Assert.AreSequenceEqual(abi, Reduce(abi, 0, 1));
        var doubleValue = Bytes(OpCode.LDARG0, OpCode.PUSH2, OpCode.MUL, OpCode.RET);
        Assert.AreSequenceEqual(doubleValue, Reduce(doubleValue));
        var zero = Bytes(OpCode.LDARG0, OpCode.PUSH0, OpCode.DIV, OpCode.RET);
        Assert.AreSequenceEqual(zero, Reduce(zero));
    }

    private static long Measure(byte[] script, Hardfork fork)
    {
        var settings = TestEngine.Default with
        {
            Hardforks = TestEngine.Default.Hardforks.ToImmutableDictionary(
                p => p.Key, p => p.Key <= fork ? 0u : uint.MaxValue)
        };
        var engine = new TestEngine(settings, true);
        engine.Execute(new Script(script));
        return engine.FeeConsumed.Value;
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
