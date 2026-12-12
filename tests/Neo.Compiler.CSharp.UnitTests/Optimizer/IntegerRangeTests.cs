// Copyright (C) 2015-2026 The Neo Project.
//
// IntegerRangeTests.cs file belongs to the neo project and is free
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
public class IntegerRangeTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Guards(OpCode input, OpCode second) =>
    [
        (byte)input, (byte)OpCode.INITSLOT, 0, 1,
        .. Bytes(OpCode.LDARG0, OpCode.PUSH5, OpCode.JMPLT), 8,
        .. Bytes(OpCode.LDARG0, OpCode.PUSH3, second), 6,
        .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH1, OpCode.RET, OpCode.PUSH2, OpCode.RET)
    ];

    private static byte[] Fold(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        graph.ApplyConstantConditionalJumps();
        return graph.Emit().Item1.Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void FallThroughProvesBothTakenAndUntakenBranches()
    {
        foreach (var input in new[] { OpCode.PUSHM1, OpCode.PUSH4, OpCode.PUSH5, OpCode.PUSH6 })
            foreach (var second in new[] { OpCode.JMPLT, OpCode.JMPLE, OpCode.JMPGT, OpCode.JMPGE })
            {
                var script = Guards(input, second);
                bool taken = second is OpCode.JMPGT or OpCode.JMPGE;
                var output = Fold(script);
                Assert.AreEqual(script.Length - (taken ? 2 : 4), output.Length);
                Assert.AreSequenceEqual(output, Fold(output));
                Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
                Assert.AreEqual(VMState.HALT, Run(output).State);
                Assert.AreSequenceEqual(new[] { input < OpCode.PUSH5 ? "Integer:1" : taken ? "Integer:2" : "Integer:3" },
                    Run(output).Stack);
            }
    }

    [TestMethod]
    public void PipelineRemovesTheUnreachableReturnAndSavesGas()
    {
        byte[] script = Guards(OpCode.PUSH6, OpCode.JMPLT);
        var graph = Parse(script);
        var (nef, manifest, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        byte[] output = nef.Script.AsMemory().ToArray();
        Assert.AreEqual(1, nef.Script.EnumerateInstructions().Count(i => i.instruction.OpCode == OpCode.JMPLT));
        Assert.IsFalse(nef.Script.EnumerateInstructions().Any(i => i.instruction.OpCode == OpCode.PUSH2));
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        Assert.AreEqual(0, manifest.Abi.Methods[0].Offset);
        var engine = new TestEngine(true);
        engine.Execute(new Script(script));
        long before = engine.FeeConsumed.Value;
        engine.Execute(new Script(output));
        TestContext.WriteLine($"METRIC Range {script.Length} -> {output.Length} bytes, {before} -> {engine.FeeConsumed.Value} datoshi");
        Assert.IsTrue(engine.FeeConsumed.Value < before);
    }

    [TestMethod]
    public void MergeKeepsOnlyBoundsCommonToAllIncomingPaths()
    {
        foreach (var input in new[] { OpCode.PUSH1, OpCode.PUSH5, OpCode.PUSH8, OpCode.PUSH9 })
        {
            byte[] script = [(byte)input, (byte)OpCode.INITSLOT, 0, 1,
                .. Bytes(OpCode.LDARG0, OpCode.PUSH5, OpCode.JMPLT), 6,
                .. Bytes(OpCode.LDARG0, OpCode.PUSH9, OpCode.JMPGE), 8,
                .. Bytes(OpCode.LDARG0, OpCode.PUSH10, OpCode.JMPGE), 6,
                .. Bytes(OpCode.PUSH1, OpCode.RET, OpCode.PUSH3, OpCode.RET, OpCode.PUSH2, OpCode.RET)];
            var output = Fold(script);
            Assert.AreEqual(script.Length - 4, output.Length);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            script[13] = (byte)OpCode.PUSH6;
            Assert.AreSequenceEqual(script, Fold(script));
        }
    }

    [TestMethod]
    public void NullableComparisonsOnlyProveNonNullOnSuccess()
    {
        foreach (var input in new[] { OpCode.PUSHNULL, OpCode.PUSH2, OpCode.PUSH7 })
        {
            byte[] script = [(byte)input, (byte)OpCode.INITSLOT, 0, 1,
                .. Bytes(OpCode.LDARG0, OpCode.PUSH5, OpCode.LT, OpCode.JMPIF), 9,
                .. Bytes(OpCode.LDARG0, OpCode.PUSH3, OpCode.GE, OpCode.JMPIF), 6,
                .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH1, OpCode.RET, OpCode.PUSH2, OpCode.RET)];
            Assert.AreSequenceEqual(script, Fold(script));
            script[7] = (byte)OpCode.JMPIFNOT;
            script[10] = (byte)OpCode.PUSH5;
            var output = Fold(script);
            Assert.AreEqual(script.Length - 5, output.Length);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
        }
    }

    [TestMethod]
    public void SignedConstantsReversedOperandsAndLongBranches()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 9, 0,
            (byte)OpCode.PUSH0, (byte)OpCode.STLOC, 8, (byte)OpCode.PUSHINT8, 255, (byte)OpCode.LDLOC, 8,
            (byte)OpCode.JMPGT_L, 14, 0, 0, 0, (byte)OpCode.LDLOC, 8, (byte)OpCode.PUSHINT16, 254, 255,
            (byte)OpCode.JMPLT, 6, .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH1, OpCode.RET, OpCode.PUSH2, OpCode.RET)];
        var output = Fold(script);
        Assert.AreEqual(script.Length - 10, output.Length);
        Assert.AreSequenceEqual(new[] { "Integer:3" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    [TestMethod]
    public void WritesEscapesAndAlternateEntriesInvalidateProofs()
    {
        var script = Guards(OpCode.PUSH6, OpCode.JMPLT);
        foreach (int entry in new[] { 8, 9, 10 })
            Assert.AreSequenceEqual(script, Fold(script, 0, entry));

        foreach (byte[] effect in new byte[][]
        {
            Bytes(OpCode.PUSH1, OpCode.STARG0), Bytes(OpCode.CALLA), Bytes(OpCode.SETITEM),
            [(byte)OpCode.CALL, 12], [(byte)OpCode.TRY, 3, 0]
        })
        {
            byte[] changed = [.. script[..8], .. effect, .. script[8..], (byte)OpCode.RET];
            changed[7] += (byte)effect.Length;
            Assert.AreSequenceEqual(changed, Fold(changed));
        }
        byte[] loop = [.. script[..12], (byte)OpCode.JMP, 252, .. script[14..]];
        Assert.AreSequenceEqual(loop, Fold(loop));
        byte[] invalid = [.. Bytes(OpCode.NEWARRAY0), .. script[1..]];
        Assert.AreEqual(VMState.FAULT, Run(invalid).State);
        Assert.AreEqual(VMState.FAULT, Run(Fold(invalid)).State);
    }

    [TestMethod]
    public void BufferWritesEndTheProofAndInvalidNumericInputsStillFault()
    {
        byte[] script = [.. Bytes(OpCode.PUSH1, OpCode.NEWBUFFER, OpCode.PUSH6, OpCode.INITSLOT), 1, 1,
            .. Bytes(OpCode.STLOC0, OpCode.LDARG0, OpCode.PUSH5, OpCode.JMPLT), 12,
            .. Bytes(OpCode.LDLOC0, OpCode.PUSH0, OpCode.PUSH2, OpCode.SETITEM,
                OpCode.LDARG0, OpCode.PUSH3, OpCode.JMPLT), 6,
            .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH1, OpCode.RET, OpCode.PUSH2, OpCode.RET)];
        Assert.AreSequenceEqual(script, Fold(script));
        Assert.AreSequenceEqual(new[] { "Integer:3" }, Run(script).Stack);
        script[7] = (byte)OpCode.LDLOC0;
        Assert.AreEqual(VMState.FAULT, Run(script).State);
        Assert.AreEqual(VMState.FAULT, Run(Fold(script)).State);
    }

    [TestMethod]
    public void MinusOneAndAForwardJumpCarryTheSignedLowerBound()
    {
        byte[] script = [(byte)OpCode.PUSH0, (byte)OpCode.INITSLOT, 0, 1,
            .. Bytes(OpCode.LDARG0, OpCode.PUSHM1, OpCode.JMPLT), 10, (byte)OpCode.JMP, 2,
            .. Bytes(OpCode.LDARG0, OpCode.PUSH0, OpCode.JMPLT), 6,
            .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH1, OpCode.RET, OpCode.PUSH2, OpCode.RET)];
        Assert.AreSequenceEqual(script, Fold(script));
        script[11] = (byte)OpCode.PUSHM1;
        var output = Fold(script);
        Assert.AreEqual(script.Length - 4, output.Length);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    [TestMethod]
    public void WideSignedLimitsDoNotWrap()
    {
        var max = Enumerable.Repeat((byte)255, 32).ToArray();
        max[31] = 127;
        byte[] script = [(byte)OpCode.PUSHINT256, .. max, (byte)OpCode.INITSLOT, 0, 1,
            (byte)OpCode.LDARG0, (byte)OpCode.PUSHINT256, .. max, (byte)OpCode.JMPGT, 8,
            .. Bytes(OpCode.LDARG0, OpCode.PUSHM1, OpCode.JMPLT), 6,
            .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH1, OpCode.RET, OpCode.PUSH2, OpCode.RET)];
        Assert.AreSequenceEqual(script, Fold(script));
        Assert.AreSequenceEqual(new[] { "Integer:3" }, Run(script).Stack);
        script[70] = (byte)OpCode.JMPLE;
        Assert.AreEqual(script.Length - 4, Fold(script).Length);
        Assert.AreSequenceEqual(Run(script).Stack, Run(Fold(script)).Stack);
    }

    [TestMethod]
    public void StoresKillOnlyTheWrittenSlot()
    {
        var original = Guards(OpCode.PUSH6, OpCode.JMPLT);
        byte[] script = [.. original[..8], .. Bytes(OpCode.PUSH1, OpCode.STLOC0), .. original[8..]];
        script[2] = 1;
        script[7] += 2;
        Assert.AreEqual(script.Length - 4, Fold(script).Length);
        Assert.AreSequenceEqual(Run(script).Stack, Run(Fold(script)).Stack);
        script[10] = (byte)OpCode.LDLOC0;
        Assert.AreSequenceEqual(script, Fold(script));
        Assert.AreSequenceEqual(new[] { "Integer:2" }, Run(script).Stack);
    }

    [TestMethod]
    public void MultiplePredecessorsAndAnUnconstrainedPath()
    {
        byte[] script = [(byte)OpCode.PUSH8, (byte)OpCode.INITSLOT, 0, 1,
            .. Bytes(OpCode.LDARG0, OpCode.PUSH2, OpCode.JMPLT), 10,
            .. Bytes(OpCode.LDARG0, OpCode.PUSH5, OpCode.JMPLT), 6,
            .. Bytes(OpCode.LDARG0, OpCode.PUSH9, OpCode.JMPGE), 8,
            .. Bytes(OpCode.LDARG0, OpCode.PUSH10, OpCode.JMPGE), 6,
            .. Bytes(OpCode.PUSH1, OpCode.RET, OpCode.PUSH3, OpCode.RET, OpCode.PUSH2, OpCode.RET)];
        Assert.AreEqual(script.Length - 4, Fold(script).Length);
        Assert.AreSequenceEqual(Run(script).Stack, Run(Fold(script)).Stack);
        script[5] = (byte)OpCode.NOP;
        script[6] = (byte)OpCode.JMPIF;
        Assert.AreSequenceEqual(script, Fold(script));
    }

    [TestMethod]
    public void CompiledContractKeepsTheFirstGuard()
    {
        const string source = """
            using System.Numerics;
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                public static BigInteger Check(BigInteger input)
                {
                    if (input >= 5)
                    {
                        if (input < 3) return 2;
                        return 3;
                    }
                    return 1;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.All;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var (nef, manifest, _) = context.CreateResults();
        var ops = nef.Script.EnumerateInstructions().Select(i => i.instruction.OpCode).ToArray();
        TestContext.WriteLine($"METRIC Contract {nef.Script.Length} bytes {string.Join(' ', ops)}");
        Assert.IsFalse(ops.Contains(OpCode.PUSH2));
        var engine = new TestEngine(true);
        var contract = engine.Deploy<RangeContract>(nef, manifest);
        foreach (int value in new[] { -7, 3, 4, 5, 6, 100 })
            Assert.AreEqual(value < 5 ? 1 : 3, contract.Check(value));
        TestContext.WriteLine($"METRIC Contract {engine.FeeConsumed.Value} datoshi");
    }

    public abstract class RangeContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("check")]
        public abstract System.Numerics.BigInteger? Check(System.Numerics.BigInteger input);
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
