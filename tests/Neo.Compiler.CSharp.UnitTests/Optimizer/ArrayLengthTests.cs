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
            [(byte)OpCode.CALL, 5]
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

    private static byte[] Branch(OpCode condition) =>
    [
        (byte)condition, (byte)OpCode.INITSLOT, 2, 1,
        .. Bytes(OpCode.NEWARRAY0, OpCode.STLOC0, OpCode.LDLOC0, OpCode.STLOC1, OpCode.LDARG0, OpCode.JMPIF), 7,
        .. Bytes(OpCode.LDLOC0, OpCode.PUSH3, OpCode.APPEND, OpCode.JMP), 5,
        .. Bytes(OpCode.LDLOC1, OpCode.PUSH4, OpCode.APPEND, OpCode.LDLOC0, OpCode.SIZE, OpCode.RET)
    ];

    [TestMethod]
    public void MergeEqualLengthsAndPreserveAliasesAfterTheJoin()
    {
        foreach (var condition in new[] { OpCode.PUSHF, OpCode.PUSHT })
        {
            var branch = Branch(condition);
            byte[] script = [.. branch[..19], .. Bytes(OpCode.LDLOC1, OpCode.PUSH5, OpCode.APPEND), .. branch[19..]];
            var output = Fold(script);
            byte[] expected = [.. script[..22], (byte)OpCode.PUSH2, (byte)OpCode.RET];
            Assert.AreSequenceEqual(expected, output);
            Assert.AreSequenceEqual(output, Fold(output));
            Assert.AreSequenceEqual(new[] { "Integer:2" }, Run(output).Stack);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            var engine = new TestEngine(true);
            engine.Execute(new Script(script));
            long before = engine.FeeConsumed.Value;
            engine.Execute(new Script(output));
            TestContext.WriteLine($"METRIC Branch {condition} {before} -> {engine.FeeConsumed.Value} datoshi");
            Assert.IsTrue(engine.FeeConsumed.Value < before);

            var graph = Parse(script);
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
            Assert.IsFalse(nef.Script.EnumerateInstructions().Any(item => item.instruction.OpCode == OpCode.SIZE));
            Assert.AreSequenceEqual(Run(script).Stack, Run(nef.Script.AsMemory().ToArray()).Stack);
            Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        }
    }

    [TestMethod]
    public void DivergingMutationsAndAmbiguousAliasesKeepRuntimeReads()
    {
        foreach (var condition in new[] { OpCode.PUSHF, OpCode.PUSHT })
        {
            var script = Branch(condition);
            script[10] = 10; // One path skips both appends.
            Assert.AreSequenceEqual(script, Fold(script));
            Assert.AreSequenceEqual(new[] { condition == OpCode.PUSHT ? "Integer:0" : "Integer:1" }, Run(script).Stack);

            byte[] ambiguous = [.. script[..10], 4, .. Bytes(OpCode.NEWARRAY0, OpCode.STLOC1),
                .. Bytes(OpCode.LDLOC1, OpCode.PUSH1, OpCode.APPEND), .. script[19..]];
            Assert.AreSequenceEqual(ambiguous, Fold(ambiguous));
            Assert.AreSequenceEqual(new[] { condition == OpCode.PUSHT ? "Integer:1" : "Integer:0" }, Run(ambiguous).Stack);
        }
    }

    [TestMethod]
    public void ForwardJumpsCarryFactsButLoopEntriesAndHandlersDoNot()
    {
        byte[] start = Shared()[..7];
        byte[] end = Bytes(OpCode.LDLOC0, OpCode.SIZE, OpCode.RET);
        byte[] forward = [.. start, (byte)OpCode.JMP, 2, .. end];
        Assert.AreEqual(forward.Length - 1, Fold(forward).Length);
        Assert.AreSequenceEqual(Run(forward).Stack, Run(Fold(forward)).Stack);
        Assert.AreSequenceEqual(forward, Fold(forward, 0, 9));

        byte[] loop = [.. start, .. Bytes(OpCode.LDLOC1, OpCode.PUSH1, OpCode.APPEND,
            OpCode.LDLOC0, OpCode.SIZE, OpCode.DUP, OpCode.PUSH3, OpCode.LT, OpCode.JMPIF), 248, (byte)OpCode.RET];
        Assert.AreSequenceEqual(loop, Fold(loop));
        Assert.AreEqual(VMState.HALT, Run(loop).State);

        byte[] handler = [(byte)OpCode.TRY, 12, 0, .. start, (byte)OpCode.JMP, 2, .. end];
        Assert.AreSequenceEqual(handler, Fold(handler));
        byte[] continuation = [.. start, (byte)OpCode.ENDTRY, 2, .. end];
        Assert.AreSequenceEqual(continuation, Fold(continuation));
    }

    [TestMethod]
    public void MultipleJumpSourcesMustAgreeOnTheAllocationSize()
    {
        foreach (var condition in new[] { OpCode.PUSHF, OpCode.PUSHT })
        {
            byte[] script = [(byte)condition, (byte)OpCode.INITSLOT, 2, 1,
                .. Bytes(OpCode.PUSH3, OpCode.STLOC0, OpCode.LDARG0, OpCode.JMPIF), 7,
                .. Bytes(OpCode.PUSH3, OpCode.STLOC0, OpCode.PUSHT, OpCode.JMPIF), 2,
                .. Bytes(OpCode.LDLOC0, OpCode.NEWARRAY, OpCode.STLOC1, OpCode.LDLOC1, OpCode.SIZE, OpCode.RET)];
            var output = Fold(script);
            Assert.AreEqual(script.Length - 1, output.Length);
            Assert.AreSequenceEqual(new[] { "Integer:3" }, Run(output).Stack);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            script[9] = (byte)OpCode.PUSH5;
            Assert.AreSequenceEqual(script, Fold(script));
        }
    }

    [TestMethod]
    public void StackReceiversAndFaultingWritesAcrossJumps()
    {
        byte[] start = [.. Shared()[..7], (byte)OpCode.LDLOC1, (byte)OpCode.JMP, 2];
        byte[] end = Bytes(OpCode.LDLOC0, OpCode.SIZE, OpCode.RET);
        byte[] unknown = [.. start, .. Bytes(OpCode.PUSH1, OpCode.APPEND), .. end];
        Assert.AreSequenceEqual(unknown, Fold(unknown));
        Assert.AreSequenceEqual(new[] { "Integer:1" }, Run(unknown).Stack);
        byte[] fault = [.. start, .. Bytes(OpCode.PUSH1, OpCode.PUSH2, OpCode.SETITEM), .. end];
        Assert.AreEqual(fault.Length - 1, Fold(fault).Length);
        Assert.AreEqual(VMState.FAULT, Run(fault).State);
        Assert.AreEqual(VMState.FAULT, Run(Fold(fault)).State);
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
