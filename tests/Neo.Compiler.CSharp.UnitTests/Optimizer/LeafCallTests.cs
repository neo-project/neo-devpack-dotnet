// Copyright (C) 2015-2026 The Neo Project.
//
// LeafCallTests.cs file belongs to the neo project and is free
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
public class LeafCallTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Binary(OpCode operation, OpCode first = OpCode.PUSH7, OpCode second = OpCode.PUSH2) =>
    [
        (byte)second, (byte)first, (byte)OpCode.CALL, 3, (byte)OpCode.RET,
        (byte)OpCode.INITSLOT, 0, 2, .. Bytes(OpCode.LDARG0, OpCode.LDARG1, operation, OpCode.RET)
    ];

    [TestMethod]
    public void PipelineFoldsOrderedArgumentsAndCompactsThePrivateBody()
    {
        var script = Binary(OpCode.SUB);
        var graph = Parse(script);
        var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        byte[] result = nef.Script.AsMemory().ToArray();
        Assert.AreSequenceEqual(Bytes(OpCode.PUSH5, OpCode.RET), result);
        Assert.AreSequenceEqual(Run(script).Stack, Run(result).Stack);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        var engine = new TestEngine(true);
        engine.Execute(new Script(script));
        long before = engine.FeeConsumed.Value;
        engine.Execute(new Script(result));
        TestContext.WriteLine($"METRIC Leaf {before} -> {engine.FeeConsumed.Value} datoshi");
        Assert.IsTrue(engine.FeeConsumed.Value < before);
    }

    private static byte[] Fold(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        var (nef, _, _) = ConstantFold.FoldConstants(graph.Nef, graph.Manifest);
        return nef.Script.AsMemory().ToArray();
    }

    private static void Compare(byte[] original, byte[] result)
    {
        Assert.AreEqual(Run(original).State, Run(result).State);
        Assert.AreSequenceEqual(Run(original).Stack, Run(result).Stack);
    }

    [TestMethod]
    public void TypedResultsAndSharedCalleesKeepDistinctInstructions()
    {
        foreach (var operation in new[] { OpCode.MUL, OpCode.DIV, OpCode.MOD, OpCode.GT, OpCode.NUMEQUAL, OpCode.XOR })
        {
            var script = Binary(operation);
            var after = Fold(script);
            Assert.IsTrue(after.Length < script.Length);
            Compare(script, after);
        }

        byte[] twoCalls = [(byte)OpCode.CALL, 6, (byte)OpCode.CALL, 4,
            .. Bytes(OpCode.BOOLAND, OpCode.RET, OpCode.PUSHF, OpCode.NOT, OpCode.RET)];
        var shared = Fold(twoCalls);
        Assert.AreEqual((byte)OpCode.PUSHT, shared[0]);
        Assert.AreEqual((byte)OpCode.PUSHT, shared[1]);
        Compare(twoCalls, shared);

        byte[] backward = [(byte)OpCode.JMP, 4, (byte)OpCode.PUSH3, (byte)OpCode.RET,
            (byte)OpCode.CALL_L, 254, 255, 255, 255, (byte)OpCode.RET];
        var result = Fold(backward);
        Assert.IsFalse(result.Contains((byte)OpCode.CALL_L));
        Compare(backward, result);
    }

    [TestMethod]
    public void RepeatedArgumentReadsAndPublicEntryRemainValid()
    {
        byte[] script = [(byte)OpCode.PUSH3, (byte)OpCode.CALL, 3, (byte)OpCode.RET,
            (byte)OpCode.INITSLOT, 0, 1, (byte)OpCode.LDARG, 0,
            .. Bytes(OpCode.LDARG0, OpCode.MUL, OpCode.PUSH2, OpCode.ADD, OpCode.RET)];
        var graph = Parse(script, 0, 4);
        var (nef, manifest, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        Assert.AreEqual(OpCode.PUSH11, nef.Script.GetInstruction(0).OpCode);
        Assert.AreEqual(2, manifest.Abi.Methods[1].Offset);
        Assert.AreEqual(OpCode.INITSLOT, nef.Script.GetInstruction(2).OpCode);
        Compare(script, nef.Script.AsMemory().ToArray());
    }

    [TestMethod]
    public void UnsafeBodiesAndOversizedResultsStayAsCalls()
    {
        foreach (byte[] script in new byte[][]
        {
            Binary(OpCode.DIV, OpCode.PUSH7, OpCode.PUSH0),
            Binary(OpCode.MOD, OpCode.PUSH7, OpCode.PUSH0),
            Binary(OpCode.SETITEM), Binary(OpCode.ADD, OpCode.LDLOC0),
            [(byte)OpCode.CALL, 3, (byte)OpCode.RET, .. Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.RET)],
            [(byte)OpCode.CALL, 3, (byte)OpCode.RET, (byte)OpCode.PUSHINT32, 1, 0, 0, 0, (byte)OpCode.RET],
            [(byte)OpCode.CALL, 3, (byte)OpCode.RET, .. Bytes(OpCode.PUSH1, OpCode.STSFLD0, OpCode.PUSH1, OpCode.RET)],
            [(byte)OpCode.CALL, 3, (byte)OpCode.RET, (byte)OpCode.INITSLOT, 1, 0, (byte)OpCode.PUSH1, (byte)OpCode.RET],
            [(byte)OpCode.CALL, 3, (byte)OpCode.RET, (byte)OpCode.LDARG0, (byte)OpCode.RET],
            [(byte)OpCode.CALL, 3, (byte)OpCode.RET, (byte)OpCode.INITSLOT, 0, 1, (byte)OpCode.LDARG0, (byte)OpCode.RET]
        })
        {
            var result = Fold(script);
            Assert.IsTrue(result.Contains((byte)OpCode.CALL), Convert.ToHexString(script));
            Compare(script, result);
        }
    }

    [TestMethod]
    public void InteriorEntriesAndOverflowPreserveEvaluation()
    {
        var script = Binary(OpCode.SUB);
        foreach (int entry in new[] { 1, 2 })
            Assert.AreSequenceEqual(script, Fold(script, 0, entry));

        byte[] overflow = [(byte)OpCode.PUSH2, (byte)OpCode.PUSHINT256, .. Enumerable.Repeat((byte)255, 31),
            127, .. Binary(OpCode.MUL)[2..]];
        var output = Fold(overflow);
        Assert.AreEqual(VMState.FAULT, Run(overflow).State);
        Assert.AreSequenceEqual(overflow, output);
        Compare(overflow, output);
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
