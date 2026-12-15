// Copyright (C) 2015-2026 The Neo Project.
//
// CommonSubexpressionTests.cs file belongs to the neo project and is free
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
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class CommonSubexpressionTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void SquaredDistanceReusesBothCoordinateDifferences()
    {
        const string source = """
            using System.Numerics;
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private class Point
                {
                    public BigInteger X, Y;

                    public BigInteger DistanceTo(Point other) =>
                        (X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y);
                }

                public static BigInteger Distance(BigInteger x, BigInteger y, BigInteger a, BigInteger b)
                {
                    var p = new Point { X = x, Y = y };
                    var q = new Point { X = a, Y = b };
                    return p.DistanceTo(q);
                }
            }
            """;

        (int Size, long Fee, int Subtractions) Measure(CompilationOptions.OptimizationType mode)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = mode;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var (nef, manifest, _) = context.CreateResults();
            var engine = new TestEngine(true);
            var contract = engine.Deploy<DistanceContract>(nef, manifest);
            foreach (var (x, y, a, b) in new[] { (0, 0, 0, 0), (-4, 2, 8, -6), (3, 4, 0, 0) })
                Assert.AreEqual((x - a) * (x - a) + (y - b) * (y - b), contract.Distance(x, y, a, b));

            var ops = nef.Script.EnumerateInstructions().Select(i => i.instruction.OpCode).ToArray();
            TestContext.WriteLine($"METRIC {mode} {nef.Script.Length} bytes {engine.FeeConsumed.Value} datoshi");
            return (nef.Script.Length, engine.FeeConsumed.Value, ops.Count(o => o == OpCode.SUB));
        }

        var basic = Measure(CompilationOptions.OptimizationType.Basic);
        var all = Measure(CompilationOptions.OptimizationType.All);
        Assert.AreEqual(4, basic.Subtractions);
        Assert.AreEqual(2, all.Subtractions);
        Assert.IsTrue(all.Size < basic.Size);
        Assert.IsTrue(all.Fee < basic.Fee);
    }

    [TestMethod]
    public void ReusesNestedValuesAtBothStackDepthsAndRemapsLaterEntry()
    {
        var expression = Bytes(OpCode.PUSH2, OpCode.PUSH5, OpCode.SUB, OpCode.ABS);
        byte[] script = [.. expression, .. expression, (byte)OpCode.PUSH4, .. expression,
            (byte)OpCode.ADD, (byte)OpCode.RET, (byte)OpCode.PUSH1, (byte)OpCode.RET];
        var graph = Parse(script, 0, script.Length - 2);
        graph.EliminateCommonSubexpressions();
        var (nef, manifest, _) = graph.Emit();
        var optimized = nef.Script.AsMemory().ToArray();
        Assert.AreSequenceEqual<byte>([.. expression, .. Bytes(OpCode.DUP, OpCode.PUSH4, OpCode.OVER,
            OpCode.ADD, OpCode.RET, OpCode.PUSH1, OpCode.RET)], optimized);
        Assert.AreEqual(optimized.Length - 2, manifest.Abi.Methods[1].Offset);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        Assert.AreSequenceEqual(Run(script).Stack, Run(optimized).Stack);
    }

    [TestMethod]
    public void KeepsFirstFaultAndPreservesStackForOrderedArithmetic()
    {
        foreach (var op in new[] { OpCode.DIV, OpCode.MOD, OpCode.SUB, OpCode.MUL, OpCode.LT, OpCode.NUMEQUAL })
            foreach (var left in new[] { OpCode.PUSHM1, OpCode.PUSH0, OpCode.PUSH3 })
                foreach (var right in new[] { OpCode.PUSH0, OpCode.PUSH2 })
                {
                    var script = Bytes(left, right, op, left, right, op, OpCode.RET);
                    var graph = Parse(script);
                    graph.EliminateCommonSubexpressions();
                    var optimized = graph.Emit().Item1.Script.AsMemory().ToArray();
                    Assert.AreSequenceEqual(Bytes(left, right, op, OpCode.DUP, OpCode.RET), optimized);
                    var before = Run(script);
                    var after = Run(optimized);
                    Assert.AreEqual(before.State, after.State);
                    Assert.AreSequenceEqual(before.Stack, after.Stack);
                }
    }

    [TestMethod]
    public void RejectsDifferentInputsAndUnavailableValues()
    {
        var expression = Bytes(OpCode.LDARG0, OpCode.LDLOC0, OpCode.SUB);
        void Unchanged(byte[] script, params int[] entries)
        {
            var graph = Parse(script, entries);
            graph.EliminateCommonSubexpressions();
            Assert.AreSequenceEqual(script, graph.Emit().Item1.Script.AsMemory().ToArray());
        }

        Unchanged([.. expression, .. Bytes(OpCode.LDLOC0, OpCode.LDARG0, OpCode.SUB, OpCode.RET)]);
        Unchanged([(byte)OpCode.LDARG, 7, (byte)OpCode.INC, (byte)OpCode.LDARG, 8, (byte)OpCode.INC, (byte)OpCode.RET]);
        Unchanged([(byte)OpCode.PUSHINT8, 17, (byte)OpCode.INC, (byte)OpCode.PUSHINT8, 18, (byte)OpCode.INC, (byte)OpCode.RET]);
        Unchanged([.. expression, .. expression, (byte)OpCode.RET], 0, expression.Length);
        Unchanged([(byte)OpCode.JMPIF, 5, .. expression, .. expression, (byte)OpCode.RET]);
        Unchanged([(byte)OpCode.TRY, 6, 0, .. expression, .. expression, (byte)OpCode.RET]);
        foreach (var barrier in new[] { OpCode.STLOC0, OpCode.STARG0, OpCode.SETITEM, OpCode.CALLA, OpCode.SWAP })
            Unchanged([.. expression, (byte)barrier, .. expression, (byte)OpCode.RET]);
        var read = Bytes(OpCode.LDARG0, OpCode.PUSH0, OpCode.PICKITEM);
        Unchanged([.. read, .. read, (byte)OpCode.RET]);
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

    public abstract class DistanceContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("distance")] public abstract BigInteger? Distance(BigInteger x, BigInteger y, BigInteger a, BigInteger b);
    }
}
