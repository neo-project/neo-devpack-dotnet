// Copyright (C) 2015-2026 The Neo Project.
//
// ArrayLengthTests.cs file belongs to the neo project and is free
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
public class ArrayLengthTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Shared() =>
    [
        (byte)OpCode.INITSLOT, 2, 0, .. Bytes(OpCode.NEWARRAY0, OpCode.STLOC0, OpCode.LDLOC0, OpCode.STLOC1,
            OpCode.LDLOC1, OpCode.PUSH7, OpCode.APPEND, OpCode.LDLOC0, OpCode.SIZE, OpCode.RET)
    ];

    [TestMethod]
    public void PipelineReadsTheLengthAfterAppendingThroughAnAlias()
    {
        var input = Shared();
        var graph = Parse(input);
        var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        var output = nef.Script.AsMemory().ToArray();
        Assert.IsFalse(nef.Script.EnumerateInstructions().Any(item => item.instruction.OpCode == OpCode.SIZE));
        Assert.AreSequenceEqual(new[] { "Integer:1" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(input).Stack, Run(output).Stack);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        var engine = new TestEngine(true);
        engine.Execute(new Script(input));
        long before = engine.FeeConsumed.Value;
        engine.Execute(new Script(output));
        TestContext.WriteLine($"METRIC Array {before} -> {engine.FeeConsumed.Value} datoshi");
        Assert.IsTrue(engine.FeeConsumed.Value < before);
    }

    private static byte[] Fold(byte[] bytes, params int[] entries)
    {
        var graph = Parse(bytes, entries);
        graph.FoldArrayLengths();
        return graph.Emit().Item1.Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void OverwritingAnAliasDoesNotChangeTheOtherAllocation()
    {
        byte[] script = [.. Shared()[..10], .. Bytes(OpCode.NEWARRAY0, OpCode.STLOC1,
            OpCode.LDLOC0, OpCode.SIZE, OpCode.LDLOC1, OpCode.SIZE, OpCode.RET)];
        var output = Fold(script);
        Assert.AreEqual(script.Length - 2, output.Length);
        Assert.AreEqual(VMState.HALT, Run(output).State);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
        Assert.AreSequenceEqual(output, Fold(output));
    }

    [TestMethod]
    public void PackClearAndIndexedWritesPreserveStackAliases()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 9, 0,
            .. Bytes(OpCode.PUSH6, OpCode.PUSH7, OpCode.PUSH2, OpCode.PACK, OpCode.DUP, OpCode.STLOC), 8,
            .. Bytes(OpCode.PUSH0, OpCode.PUSH3, OpCode.SETITEM, OpCode.LDLOC), 8, (byte)OpCode.SIZE,
            (byte)OpCode.LDLOC, 8, .. Bytes(OpCode.CLEARITEMS, OpCode.LDLOC), 8, .. Bytes(OpCode.SIZE, OpCode.RET)];
        var output = Fold(script);
        Assert.AreEqual(script.Length - 4, output.Length);
        Assert.AreEqual(VMState.HALT, Run(output).State);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);

        script[10] = (byte)OpCode.PUSH3;
        Assert.AreEqual(VMState.FAULT, Run(script).State);
        Assert.AreEqual(VMState.FAULT, Run(Fold(script)).State);
    }

    [TestMethod]
    public void TracksKnownNewArrayAndStackMoves()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 1, 0, .. Bytes(OpCode.PUSH2, OpCode.NEWARRAY,
            OpCode.PUSH1, OpCode.OVER, OpCode.STLOC0, OpCode.SWAP, OpCode.DROP, OpCode.DROP,
            OpCode.NOP, OpCode.LDLOC0, OpCode.SIZE, OpCode.RET)];
        var output = Fold(script);
        Assert.AreEqual(script.Length - 1, output.Length);
        Assert.AreSequenceEqual(new[] { "Integer:2" }, Run(output).Stack);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
    }

    [TestMethod]
    public void UnknownMutationCallsEntriesAndLargeLengthsKeepRuntimeReads()
    {
        byte[] start = Shared()[..7];
        byte[] end = Bytes(OpCode.LDLOC0, OpCode.SIZE, OpCode.RET);
        foreach (byte[] effect in new byte[][]
        {
            Bytes(OpCode.LDARG0, OpCode.PUSH0, OpCode.APPEND),
            Bytes(OpCode.LDSFLD0, OpCode.CLEARITEMS),
            Bytes(OpCode.LDLOC1, OpCode.STARG0),
            [(byte)OpCode.CALL, 5],
            [(byte)OpCode.JMP, 2]
        })
        {
            byte[] script = [.. start, .. effect, .. end, (byte)OpCode.RET];
            Assert.AreSequenceEqual(script, Fold(script));
        }
        var original = Shared();
        Assert.AreSequenceEqual(original, Fold(original, 0, 10));
        Assert.AreSequenceEqual(original, Fold(original, 0, 11));

        byte[] large = [(byte)OpCode.INITSLOT, 1, 0, .. Bytes(OpCode.PUSH16, OpCode.NEWARRAY,
            OpCode.STLOC0, OpCode.LDLOC0, OpCode.PUSH1, OpCode.APPEND), .. end];
        Assert.AreSequenceEqual(large, Fold(large));
        Assert.AreSequenceEqual(new[] { "Integer:17" }, Run(large).Stack);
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
