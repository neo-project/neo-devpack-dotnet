// Copyright (C) 2015-2026 The Neo Project.
//
// ScalarInliningTests.cs file belongs to the neo project and is free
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
public class ScalarInliningTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Binary(OpCode op, bool swap = true) =>
    [
        .. Bytes(OpCode.PUSH2, OpCode.PUSH7, OpCode.INITSLOT), 0, 2,
        .. Bytes(OpCode.LDARG1, OpCode.LDARG0, OpCode.CALL), 3, (byte)OpCode.RET,
        (byte)OpCode.INITSLOT, 0, 2, .. Bytes(swap ? OpCode.LDARG0 : OpCode.LDARG1,
            swap ? OpCode.LDARG1 : OpCode.LDARG0, op, OpCode.RET)
    ];

    private static byte[] Unary(params OpCode[] expression) =>
    [
        (byte)OpCode.PUSH3, (byte)OpCode.INITSLOT, 0, 1,
        (byte)OpCode.LDARG0, (byte)OpCode.CALL, 3, (byte)OpCode.RET,
        (byte)OpCode.INITSLOT, 0, 1, (byte)OpCode.LDARG0, .. Bytes(expression), (byte)OpCode.RET
    ];

    private static byte[] Optimize(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        return nef.Script.AsMemory().ToArray();
    }

    private static bool HasCall(byte[] script) =>
        new Script(script).EnumerateInstructions().Any(i => i.instruction.OpCode is OpCode.CALL or OpCode.CALL_L);

    [TestMethod]
    public void DynamicArgumentsPreserveOrderAndSaveGas()
    {
        foreach (bool swap in new[] { false, true })
        {
            byte[] original = Binary(OpCode.SUB, swap);
            var output = Optimize(original);
            Assert.IsFalse(HasCall(output));
            Assert.IsTrue(output.Length < original.Length);
            Assert.AreSequenceEqual(new[] { swap ? "Integer:5" : "Integer:-5" }, Run(output).Stack);
            Assert.AreSequenceEqual(Run(original).Stack, Run(output).Stack);
            Assert.IsFalse(new Script(output).EnumerateInstructions().Any(static item => item.instruction.OpCode == OpCode.SWAP));
            Assert.AreSequenceEqual(output, Optimize(output));
            var engine = new TestEngine(true);
            engine.Execute(new Script(original));
            long before = engine.FeeConsumed.Value;
            engine.Execute(new Script(output));
            TestContext.WriteLine($"METRIC Ordered {swap} {original.Length} -> {output.Length} bytes, {before} -> {engine.FeeConsumed.Value} datoshi");
            Assert.IsTrue(engine.FeeConsumed.Value < before);
        }
    }

    [TestMethod]
    public void InlineUnaryOperationsRepeatedReadsAndSmallLiterals()
    {
        foreach (var expression in new[]
        {
            new[] { OpCode.NEGATE }, new[] { OpCode.LDARG0, OpCode.MUL }, new[] { OpCode.PUSH2, OpCode.ADD },
            new[] { OpCode.ABS, OpCode.INC }, new[] { OpCode.DUP, OpCode.ADD }, new[] { OpCode.NZ }
        })
        {
            byte[] script = Unary(expression);
            var result = Optimize(script);
            Assert.IsFalse(HasCall(result));
            Assert.AreEqual(VMState.HALT, Run(result).State);
            Assert.AreSequenceEqual(Run(script).Stack, Run(result).Stack);
        }
    }

    [TestMethod]
    public void KeepTheOperationAndItsFaultAtRuntime()
    {
        var script = Binary(OpCode.DIV);
        script[0] = (byte)OpCode.PUSH0;
        var output = Optimize(script);
        Assert.IsFalse(HasCall(output));
        Assert.AreEqual(VMState.FAULT, Run(script).State);
        Assert.AreEqual(VMState.FAULT, Run(output).State);
    }

    [TestMethod]
    public void KeepLargerOrEffectfulHelpers()
    {
        foreach (var script in new[]
        {
            Unary(OpCode.DUP, OpCode.MUL, OpCode.INC),
            Unary(OpCode.STARG0, OpCode.LDARG0),
            Unary(OpCode.NEWARRAY),
            Unary(OpCode.INC, OpCode.LDARG0, OpCode.ADD)
        })
            Assert.IsTrue(HasCall(Optimize(script)));

        var extraFrame = Unary(OpCode.INC);
        extraFrame[9] = 1;
        Assert.IsTrue(HasCall(Optimize(extraFrame)));
    }

    [TestMethod]
    public void SharedHelperAndSeparateAbiEntryRemainValid()
    {
        byte[] script = [(byte)OpCode.PUSH3, (byte)OpCode.INITSLOT, 0, 1,
            (byte)OpCode.LDARG0, (byte)OpCode.CALL, 7, (byte)OpCode.LDARG0, (byte)OpCode.CALL, 4,
            .. Bytes(OpCode.ADD, OpCode.RET, OpCode.INITSLOT), 0, 1, (byte)OpCode.LDARG, 0,
            .. Bytes(OpCode.INC, OpCode.RET)];
        var graph = Parse(script, 0, 12);
        var (nef, manifest, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        var output = nef.Script.AsMemory().ToArray();
        Assert.IsFalse(HasCall(output));
        Assert.AreEqual(OpCode.INITSLOT, nef.Script.GetInstruction(manifest.Abi.Methods[1].Offset).OpCode);
        Assert.AreSequenceEqual(new[] { "Integer:8" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    private static byte[] Inline(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        graph.InlineScalarCalls();
        return graph.Emit(false).Item1.Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void KeepUnprovenOrAmbiguousCallSites()
    {
        var original = Unary(OpCode.INC);
        Assert.AreSequenceEqual(original, Inline(original, 0, 5));
        Assert.AreSequenceEqual(original, Inline(original, 0, 12));
        foreach (var (index, op) in new[]
        {
            (4, OpCode.PUSH3), (4, OpCode.DUP), (8, OpCode.NOP), (11, OpCode.LDARG1),
            (12, OpCode.ADD), (12, OpCode.DUP), (12, OpCode.LDSFLD0), (12, OpCode.CALLA)
        })
        {
            var script = original.ToArray();
            script[index] = (byte)op;
            Assert.AreSequenceEqual(script, Inline(script));
        }

        byte[] trapped = [(byte)OpCode.TRY, 10, 0, .. original];
        Assert.AreSequenceEqual(trapped, Inline(trapped));
        byte[] malformed = Binary(OpCode.SUB);
        malformed[14] = (byte)OpCode.LDARG0;
        Assert.AreSequenceEqual(malformed, Inline(malformed));
        byte[] exceedsBudget = [.. Binary(OpCode.SUB)[..^1], .. Bytes(OpCode.INC, OpCode.RET)];
        Assert.AreSequenceEqual(exceedsBudget, Inline(exceedsBudget));
        byte[] recursive = [.. original[..12], (byte)OpCode.CALL, 252, (byte)OpCode.RET];
        Assert.AreSequenceEqual(recursive, Inline(recursive));
    }

    [TestMethod]
    public void LongBackwardCallAndMixedInputs()
    {
        byte[] script = [(byte)OpCode.JMP, 8, (byte)OpCode.INITSLOT, 0, 1,
            .. Bytes(OpCode.LDARG0, OpCode.INC, OpCode.RET, OpCode.PUSH2, OpCode.INITSLOT), 0, 1,
            (byte)OpCode.LDARG0, (byte)OpCode.CALL_L, 245, 255, 255, 255, (byte)OpCode.RET];
        var output = Inline(script);
        Assert.IsFalse(HasCall(output));
        Assert.AreSequenceEqual(new[] { "Integer:3" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);

        var mixed = Binary(OpCode.SUB);
        mixed[5] = (byte)OpCode.PUSH4;
        output = Inline(mixed);
        Assert.IsFalse(HasCall(output));
        Assert.AreSequenceEqual(Run(mixed).Stack, Run(output).Stack);
    }

    [TestMethod]
    public void CompiledHelperUsesTheCallersOperands()
    {
        const string source = """
            using System.Numerics;
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private static BigInteger Difference(BigInteger x, BigInteger y) => x - y;

                public static BigInteger Check(BigInteger x, BigInteger y)
                {
                    return Difference(x, y);
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.All;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var (nef, manifest, _) = context.CreateResults();
        var ops = nef.Script.EnumerateInstructions().Select(i => i.instruction.OpCode).ToArray();
        TestContext.WriteLine($"METRIC Helper {nef.Script.Length} bytes {string.Join(' ', ops)}");
        Assert.IsFalse(HasCall(nef.Script.AsMemory().ToArray()));
        var engine = new TestEngine(true);
        var contract = engine.Deploy<Caller>(nef, manifest);
        foreach (var (x, y) in new[] { (0, 1), (7, 2), (-3, 5), (42, 42) })
            Assert.AreEqual(x - y, contract.Check(x, y));
        TestContext.WriteLine($"METRIC Helper {engine.FeeConsumed.Value} datoshi");
    }

    public abstract class Caller(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("check")]
        public abstract System.Numerics.BigInteger? Check(System.Numerics.BigInteger x, System.Numerics.BigInteger y);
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
