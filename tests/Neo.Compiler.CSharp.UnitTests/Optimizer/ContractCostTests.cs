// Copyright (C) 2015-2026 The Neo Project.
//
// ContractCostTests.cs file belongs to the neo project and is free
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
public class ContractCostTests
{
    public TestContext TestContext { get; set; } = null!;

    private static long Price(params OpCode[] ops) =>
        ops.Sum(op => (long)ApplicationEngine.OpCodePriceTable[(byte)op]);

    private static ContractCost Analyze(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        return ContractCost.Analyze(graph.Nef, graph.Manifest);
    }

    [TestMethod]
    public void SharedCalleeCountsOnceInInventoryAndTwiceOnTheCallerPath()
    {
        byte[] script = [(byte)OpCode.CALL, 6, (byte)OpCode.CALL, 4, .. Bytes(OpCode.ADD, OpCode.RET,
            OpCode.PUSH2, OpCode.RET, OpCode.CALLA, OpCode.RET)];
        var report = Analyze(script, 0, 6, 8);
        Assert.AreEqual(script.Length, report.ScriptBytes);
        Assert.AreEqual(8, report.InstructionCount);
        long caller = Price(OpCode.CALL, OpCode.CALL, OpCode.ADD, OpCode.RET);
        long callee = Price(OpCode.PUSH2, OpCode.RET);
        Assert.AreEqual(caller + callee + Price(OpCode.CALLA, OpCode.RET), report.StaticPrice);
        Assert.AreEqual(new MethodCost("method0", 0, caller + 2 * callee, caller + 2 * callee, CostLimit.None),
            report.Methods[0]);
        Assert.AreEqual(new MethodCost("method6", 6, callee, callee, CostLimit.None), report.Methods[1]);
        Assert.AreEqual(CostLimit.DynamicCall, report.Methods[2].Limit);
        Assert.AreSequenceEqual(new[] { "Integer:4" }, Run(script).Stack);
    }

    [TestMethod]
    public void BothPathsGiveTheSameRangeAndTheLongerPathCostsMoreInTheVm()
    {
        long Measure(OpCode condition)
        {
            byte[] script = [(byte)condition, (byte)OpCode.JMPIF, 7,
                .. Bytes(OpCode.PUSH2, OpCode.PUSH3, OpCode.MUL, OpCode.JMP), 3, .. Bytes(OpCode.PUSH6, OpCode.RET)];
            var method = Analyze(script).Methods.Single();
            long common = Price(condition, OpCode.JMPIF, OpCode.RET);
            Assert.AreEqual(common + Price(OpCode.PUSH6), method.Minimum);
            Assert.AreEqual(common + Price(OpCode.PUSH2, OpCode.PUSH3, OpCode.MUL, OpCode.JMP), method.Maximum);
            Assert.AreSequenceEqual(new[] { "Integer:6" }, Run(script).Stack);
            var engine = new TestEngine(true);
            engine.Execute(new Script(script));
            TestContext.WriteLine($"METRIC {condition} range {method.Minimum}..{method.Maximum} actual {engine.FeeConsumed.Value}");
            return engine.FeeConsumed.Value;
        }

        Assert.IsTrue(Measure(OpCode.PUSHF) > Measure(OpCode.PUSHT));
    }

    [TestMethod]
    public void UnknownPathsNeverYieldPartialBounds()
    {
        foreach (var (script, reason) in new (byte[], CostLimit)[]
        {
            ([(byte)OpCode.JMP, 0], CostLimit.Cycle),
            ([(byte)OpCode.CALL, 0, (byte)OpCode.RET], CostLimit.Cycle),
            ([(byte)OpCode.PUSH1, (byte)OpCode.SYSCALL, 0, 0, 0, 0], CostLimit.Interop),
            ([(byte)OpCode.CALLT, 0, 0], CostLimit.DynamicCall),
            (Bytes(OpCode.PUSH1, OpCode.THROW), CostLimit.ExceptionFlow),
            ([(byte)OpCode.PUSHT, (byte)OpCode.JMPIF, 3, (byte)OpCode.RET, (byte)OpCode.CALLA], CostLimit.DynamicCall)
        })
        {
            var method = Analyze(script).Methods.Single();
            Assert.AreEqual(reason, method.Limit);
            Assert.IsNull(method.Minimum);
            Assert.IsNull(method.Maximum);
        }
    }

    [TestMethod]
    public void InvalidAddressesDoNotAcquireAnEstimate()
    {
        var graph = Parse(Bytes(OpCode.PUSH0, OpCode.RET));
        graph.Manifest.Abi.Methods[0].Offset = 100;
        Assert.AreEqual(CostLimit.InvalidTarget, ContractCost.Analyze(graph.Nef, graph.Manifest).Methods[0].Limit);
        graph.Manifest.Abi.Methods[0].Offset = 0;
        graph.Nef.Script = new Script(new byte[] { (byte)OpCode.JMP, 1 });
        Assert.AreEqual(CostLimit.InvalidTarget, ContractCost.Analyze(graph.Nef, graph.Manifest).Methods[0].Limit);
    }

    [TestMethod]
    public void DeepScriptsAndExponentiallyRepeatedCallsDoNotOverflow()
    {
        byte[] script = [.. Enumerable.Repeat((byte)OpCode.NOP, 32000)];
        var report = Analyze(script);
        Assert.AreEqual(script.Length, report.InstructionCount);
        Assert.AreEqual(script.Length * Price(OpCode.NOP), report.Methods[0].Maximum);

        byte[] calls = [.. Enumerable.Range(0, 64).SelectMany(_ =>
            new byte[] { (byte)OpCode.CALL, 5, (byte)OpCode.CALL, 3, (byte)OpCode.RET }),
            (byte)OpCode.PUSH1, (byte)OpCode.RET];
        Assert.AreEqual(CostLimit.Overflow, Analyze(calls).Methods.Single().Limit);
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
