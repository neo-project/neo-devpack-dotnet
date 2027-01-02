// Copyright (C) 2015-2026 The Neo Project.
//
// DeadStoreTests.cs file belongs to the neo project and is free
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
public class DeadStoreTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void OverwrittenInitializerCostsNoGas()
    {
        const string source = """
            using System.Numerics;
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                public static BigInteger Value(BigInteger input)
                {
                    BigInteger result = 100;
                    result = input;
                    return result;
                }
            }
            """;

        (int Size, long Fee, int Stores) Measure(CompilationOptions.OptimizationType mode, bool useNeoIr = false)
        {
            var options = TestHelper.CreateDefaultOptions();
            // Preserve the stores until the pass being measured runs.
            options.UseMir = false;
            options.Optimize = mode;
            options.UseNeoIr = useNeoIr;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var (nef, manifest, _) = context.CreateResults();
            var engine = new TestEngine(true);
            var contract = engine.Deploy<ValueContract>(nef, manifest);
            foreach (var input in new[] { -11, 0, 42 })
                Assert.AreEqual(input, contract.Value(input));
            var ops = nef.Script.EnumerateInstructions().Select(i => i.instruction.OpCode).ToArray();
            TestContext.WriteLine($"METRIC {mode} NeoIR={useNeoIr} {nef.Script.Length} bytes {engine.FeeConsumed.Value} datoshi");
            return (nef.Script.Length, engine.FeeConsumed.Value, ops.Count(o => o == OpCode.STLOC0));
        }

        var basic = Measure(CompilationOptions.OptimizationType.Basic);
        var all = Measure(CompilationOptions.OptimizationType.All);
        Assert.AreEqual(2, basic.Stores);
        Assert.AreEqual(1, all.Stores);
        Assert.IsTrue(all.Size < basic.Size);
        Assert.IsTrue(all.Fee < basic.Fee);

        // NeoIR forwards the argument directly, eliminating both stores.
        foreach (var mode in new[] { CompilationOptions.OptimizationType.Basic, CompilationOptions.OptimizationType.All })
        {
            var ir = Measure(mode, useNeoIr: true);
            Assert.AreEqual(0, ir.Stores);
            Assert.IsTrue(ir.Size <= all.Size);
            Assert.IsTrue(ir.Fee <= all.Fee);
        }
    }

    [TestMethod]
    public void RemovesDeadCopyChainsIncludingWideOperands()
    {
        byte[] original = [(byte)OpCode.INITSLOT, 8, 0, (byte)OpCode.PUSHINT16, 0x34, 0x12,
            (byte)OpCode.STLOC, 7, (byte)OpCode.LDLOC, 7, (byte)OpCode.STLOC0, (byte)OpCode.PUSH3, (byte)OpCode.RET];
        var (nef, manifest) = Inputs(original);
        var result = Strategies.ApplyPeephole(nef, manifest, null, PeepholeRule.RemoveDeadLocalStores);
        var optimized = result.Item1.Script.AsMemory().ToArray();
        Assert.AreSequenceEqual<byte>([(byte)OpCode.INITSLOT, 8, 0, (byte)OpCode.PUSH3, (byte)OpCode.RET], optimized);
        Assert.AreEqual(VMState.HALT, Run(optimized).State);
        Assert.AreSequenceEqual(Run(original).Stack, Run(optimized).Stack);
    }

    [TestMethod]
    public void KeepsLiveStoresFaultsAndEffects()
    {
        void Unchanged(byte[] script, int entry = 0)
        {
            var (nef, manifest) = Inputs(script);
            manifest.Abi.Methods[0].Offset = entry;
            var result = Peephole.Rewrite(nef, manifest, PeepholeRule.RemoveDeadLocalStores);
            Assert.AreSequenceEqual(script, result.Script.AsMemory().ToArray());
        }

        byte[] frame = [(byte)OpCode.INITSLOT, 1, 0];
        byte[] store = [(byte)OpCode.STLOC0, (byte)OpCode.RET];
        Unchanged([.. frame, .. Bytes(OpCode.PUSH2, OpCode.STLOC0, OpCode.LDLOC0, OpCode.RET)]);
        Unchanged([.. frame, (byte)OpCode.PUSH2, (byte)OpCode.STLOC0, (byte)OpCode.JMP, 2,
            (byte)OpCode.LDLOC0, (byte)OpCode.RET]);
        Unchanged([.. frame, (byte)OpCode.PUSH2, .. store], 4);
        Unchanged([.. frame, (byte)OpCode.PUSH2, (byte)OpCode.STLOC1, (byte)OpCode.RET]);
        Unchanged([.. frame, (byte)OpCode.LDLOC1, .. store]);
        Unchanged([.. frame, (byte)OpCode.LDARG0, .. store]);
        Unchanged([.. frame, .. Bytes(OpCode.PUSH1, OpCode.STLOC0, OpCode.PUSHF, OpCode.ASSERT,
            OpCode.PUSH2, OpCode.STLOC0, OpCode.LDLOC0, OpCode.RET)]);
        Unchanged([.. frame, (byte)OpCode.CALLA, .. store]);
        Unchanged([.. frame, (byte)OpCode.NEWARRAY0, .. store]);
        Unchanged([.. frame, .. Bytes(OpCode.PUSH1, OpCode.PUSH0, OpCode.DIV), .. store]);
        Unchanged([(byte)OpCode.PUSH1, .. store]);
    }

    [TestMethod]
    public void ReadBeforeOverwriteKeepsPreviousValue()
    {
        byte[] original = [(byte)OpCode.INITSLOT, 1, 0,
            .. Bytes(OpCode.PUSH3, OpCode.STLOC0, OpCode.LDLOC0, OpCode.PUSH4, OpCode.STLOC0, OpCode.RET)];
        var (nef, manifest) = Inputs(original);
        var (rewritten, _, _) = Strategies.ApplyPeephole(nef, manifest, null, PeepholeRule.RemoveDeadLocalStores);
        var optimized = rewritten.Script.AsMemory().ToArray();
        Assert.AreEqual(original.Length - 2, optimized.Length);
        Assert.AreEqual(VMState.HALT, Run(optimized).State);
        Assert.AreSequenceEqual(Run(original).Stack, Run(optimized).Stack);
    }

    private static byte[] Split(OpCode input) =>
    [
        (byte)input, (byte)OpCode.INITSLOT, 2, 1, .. Bytes(OpCode.PUSH9, OpCode.STLOC0,
            OpCode.LDARG0, OpCode.ISNULL, OpCode.JMPIF), 6,
        .. Bytes(OpCode.PUSH2, OpCode.STLOC0, OpCode.JMP), 4,
        .. Bytes(OpCode.PUSH3, OpCode.STLOC0, OpCode.LDLOC0, OpCode.RET)
    ];

    private static byte[] Rewrite(byte[] script, int entry = 0)
    {
        var (nef, manifest) = Inputs(script);
        manifest.Abi.Methods[0].Offset = entry;
        return Peephole.Rewrite(nef, manifest, PeepholeRule.RemoveDeadLocalStores).Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void BothSuccessorsOverwriteTheInitializer()
    {
        foreach (var input in new[] { OpCode.PUSHNULL, OpCode.PUSH1 })
        {
            var script = Split(input);
            var expected = script.ToArray();
            expected[4] = expected[5] = (byte)OpCode.NOP;
            Assert.AreSequenceEqual(expected, Rewrite(script));

            var (nef, manifest) = Inputs(script);
            var (result, _, _) = Strategies.ApplyPeephole(nef, manifest, null, PeepholeRule.RemoveDeadLocalStores);
            byte[] output = result.Script.AsMemory().ToArray();
            Assert.AreEqual(script.Length - 2, output.Length);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            Assert.AreEqual(NefFile.ComputeChecksum(result), result.CheckSum);
            var engine = new TestEngine(true);
            engine.Execute(new Script(script));
            long before = engine.FeeConsumed.Value;
            engine.Execute(new Script(output));
            TestContext.WriteLine($"METRIC Split {input} {before} -> {engine.FeeConsumed.Value} datoshi");
            Assert.IsTrue(engine.FeeConsumed.Value < before);
        }
    }

    [TestMethod]
    public void OneLiveOrFaultingPathKeepsTheInitializer()
    {
        foreach (var op in new[] { OpCode.LDLOC0, OpCode.LDLOC2, OpCode.LDSFLD0, OpCode.CALLA, OpCode.ASSERT })
        {
            var script = Split(OpCode.PUSHNULL);
            script[14] = (byte)op;
            script[15] = (byte)OpCode.NOP;
            Assert.AreSequenceEqual(script, Rewrite(script));
        }
        var external = Split(OpCode.PUSH1);
        Assert.AreSequenceEqual(external, Rewrite(external, 14));
        Assert.AreSequenceEqual(external, Rewrite(external, 15));
    }

    [TestMethod]
    public void LoopBackEdgeKeepsTheNextIterationsInput()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 2, 0,
            .. Bytes(OpCode.PUSHNULL, OpCode.STLOC0, OpCode.LDLOC0, OpCode.ISNULL, OpCode.JMPIFNOT), 8,
            .. Bytes(OpCode.PUSH1, OpCode.STLOC0, OpCode.PUSH3, OpCode.STLOC1, OpCode.JMP), 248,
            .. Bytes(OpCode.PUSH2, OpCode.RET)];
        var expected = script.ToArray();
        expected[11] = expected[12] = (byte)OpCode.NOP;
        var output = Rewrite(script);
        Assert.AreSequenceEqual(expected, output);
        Assert.AreSequenceEqual(new[] { "Integer:2" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    [TestMethod]
    public void MultipleFramesAndCallContinuationsKeepPotentialSlotFaults()
    {
        foreach (var condition in new[] { OpCode.PUSHF, OpCode.PUSHT })
        {
            byte[] script = [(byte)condition, (byte)OpCode.JMPIF, 7, (byte)OpCode.INITSLOT, 1, 0,
                (byte)OpCode.JMP, 5, (byte)OpCode.INITSLOT, 2, 0,
                .. Bytes(OpCode.PUSH3, OpCode.STLOC1, OpCode.PUSH5, OpCode.RET)];
            Assert.AreSequenceEqual(script, Rewrite(script));
            Assert.AreEqual(condition == OpCode.PUSHF ? VMState.FAULT : VMState.HALT, Run(script).State);
        }

        byte[] call = [(byte)OpCode.INITSLOT, 1, 0, (byte)OpCode.CALL, 6,
            .. Bytes(OpCode.PUSH1, OpCode.STLOC0, OpCode.PUSH2, OpCode.RET, OpCode.RET)];
        Assert.AreSequenceEqual(call, Rewrite(call));
        Assert.AreSequenceEqual(new[] { "Integer:2" }, Run(call).Stack);
    }

    [TestMethod]
    public void WideCopyChainsAcrossJumpsPreserveHighLiveSlots()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 255, 0, (byte)OpCode.PUSH4, (byte)OpCode.STLOC, 254,
            (byte)OpCode.PUSH1, (byte)OpCode.STLOC, 253, (byte)OpCode.JMP_L, 5, 0, 0, 0,
            (byte)OpCode.LDLOC, 253, (byte)OpCode.STLOC0, (byte)OpCode.LDLOC, 254, (byte)OpCode.RET];
        var expected = script.ToArray();
        expected.AsSpan(6, 3).Fill((byte)OpCode.NOP);
        expected.AsSpan(14, 3).Fill((byte)OpCode.NOP);
        var output = Rewrite(script);
        Assert.AreSequenceEqual(expected, output);
        Assert.AreSequenceEqual(new[] { "Integer:4" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    private static (NefFile, ContractManifest) Inputs(byte[] script)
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
                Methods = [new ContractMethodDescriptor
                {
                    Name = "main", Offset = 0, Parameters = [], ReturnType = ContractParameterType.Any
                }],
                Events = []
            }
        };
        return (nef, manifest);
    }

    private static (VMState State, string[] Stack) Run(byte[] script)
    {
        using ExecutionEngine engine = new();
        engine.LoadScript(new Script(script, true));
        var state = engine.Execute();
        return (state, engine.ResultStack.Select(item => item.Type + ":" + item.GetInteger()).ToArray());
    }

    private static byte[] Bytes(params OpCode[] ops) => ops.Select(op => (byte)op).ToArray();

    public abstract class ValueContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("value")] public abstract BigInteger? Value(BigInteger input);
    }
}
