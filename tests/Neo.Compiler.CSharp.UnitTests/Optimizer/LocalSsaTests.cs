// Copyright (C) 2015-2026 The Neo Project.
//
// LocalSsaTests.cs file belongs to the neo project and is free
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
public class LocalSsaTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Optimize(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        graph.EliminateRedundantCopies();
        return graph.Emit().Item1.Script.AsMemory().ToArray();
    }

    private static byte[] Diamond(OpCode condition, OpCode right) =>
    [
        (byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 1, 1, (byte)condition, (byte)OpCode.JMPIF, 6,
        .. Bytes(OpCode.LDARG0, OpCode.STLOC0, OpCode.JMP), 4,
        .. Bytes(right, OpCode.STLOC0, OpCode.LDARG0, OpCode.STLOC0, OpCode.LDLOC0, OpCode.RET)
    ];

    [TestMethod]
    public void AllIncomingDefinitionsMustAgree()
    {
        foreach (var condition in new[] { OpCode.PUSHT, OpCode.PUSHF })
        {
            var script = Diamond(condition, OpCode.LDARG0);
            var result = Optimize(script);
            Assert.AreSequenceEqual(script[..13].Concat(script[15..]).ToArray(), result);
            Assert.AreSequenceEqual(result, Optimize(result));
            Check(script, result);
            var engine = new TestEngine(true);
            engine.Execute(new Script(script));
            long before = engine.FeeConsumed.Value;
            engine.Execute(new Script(result));
            TestContext.WriteLine($"METRIC Diamond {condition} {before} -> {engine.FeeConsumed.Value} datoshi");
            Assert.IsTrue(engine.FeeConsumed.Value < before);

            var conflict = Diamond(condition, OpCode.PUSH1);
            Assert.AreSequenceEqual(conflict, Optimize(conflict));
            Assert.AreSequenceEqual(script, Optimize(script, 0, 13));
            Assert.AreSequenceEqual(script, Optimize(script, 0, 14));
        }
    }

    [TestMethod]
    public void LoopCarriedCopyIsRemovedOnlyWithAnUnchangedSeed()
    {
        byte[] script = [(byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 2, 1,
            .. Bytes(OpCode.LDARG0, OpCode.STLOC0, OpCode.PUSH3, OpCode.STLOC1, OpCode.LDARG0, OpCode.STLOC0,
                OpCode.LDLOC1, OpCode.DEC, OpCode.DUP, OpCode.STLOC1, OpCode.JMPIF), 250,
            .. Bytes(OpCode.LDLOC0, OpCode.RET)];
        var result = Optimize(script);
        Assert.AreEqual(script.Length - 2, result.Length);
        Assert.AreEqual((byte)252, result[13]);
        Check(script, result);
        script[4] = (byte)OpCode.PUSH1;
        Assert.AreSequenceEqual(script, Optimize(script));
    }

    [TestMethod]
    public void WideSlotCopyChainsPreserveMutableIdentity()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 9, 0, .. Bytes(OpCode.NEWARRAY0, OpCode.STLOC0,
            OpCode.LDLOC0, OpCode.STLOC), 7, (byte)OpCode.LDLOC, 7, (byte)OpCode.STLOC, 8,
            .. Bytes(OpCode.LDLOC0, OpCode.PUSH7, OpCode.APPEND, OpCode.LDLOC0, OpCode.STLOC), 8,
            (byte)OpCode.LDLOC, 8, .. Bytes(OpCode.SIZE, OpCode.RET)];
        var result = Optimize(script);
        Assert.AreEqual(script.Length - 3, result.Length);
        Assert.AreSequenceEqual(new[] { "Integer:1" }, Run(result).Stack);
        Check(script, result);
    }

    [TestMethod]
    public void ArgumentChangesExceptionBoundariesAndInvalidSlotsKeepCopies()
    {
        byte[] start = [(byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 1, 1, (byte)OpCode.LDARG0, (byte)OpCode.STLOC0];
        byte[] end = Bytes(OpCode.LDARG0, OpCode.STLOC0, OpCode.LDLOC0, OpCode.RET);
        foreach (byte[] middle in new byte[][]
        {
            Bytes(OpCode.PUSH1, OpCode.STARG0), Bytes(OpCode.PUSH7, OpCode.STLOC0),
            [(byte)OpCode.TRY, 5, 0, (byte)OpCode.ENDTRY, 2],
            [(byte)OpCode.CALL, 6], [(byte)OpCode.PUSHA, 5, 0, 0, 0]
        })
        {
            byte[] script = [.. start, .. middle, .. end, (byte)OpCode.RET];
            Assert.AreSequenceEqual(script, Optimize(script));
        }
        var invalid = Bytes(OpCode.LDLOC0, OpCode.STLOC0, OpCode.RET);
        Assert.AreSequenceEqual(invalid, Optimize(invalid));
        Assert.AreEqual(VMState.FAULT, Run(Optimize(invalid)).State);
    }

    [TestMethod]
    public void PipelineEliminatesTheRepeatedCopy()
    {
        byte[] script = [(byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 1, 1,
            .. Bytes(OpCode.LDARG0, OpCode.STLOC0, OpCode.LDARG0, OpCode.STLOC0, OpCode.LDLOC0, OpCode.RET)];
        var graph = Parse(script);
        var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
        Assert.IsTrue(nef.Script.Length < script.Length);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        Check(script, nef.Script.AsMemory().ToArray());
    }

    private static void Check(byte[] script, byte[] result)
    {
        Assert.AreEqual(VMState.HALT, Run(script).State);
        Assert.AreEqual(VMState.HALT, Run(result).State);
        Assert.AreSequenceEqual(Run(script).Stack, Run(result).Stack);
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
