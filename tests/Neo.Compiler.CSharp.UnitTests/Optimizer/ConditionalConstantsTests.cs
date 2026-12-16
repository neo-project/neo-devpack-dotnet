// Copyright (C) 2015-2026 The Neo Project.
//
// ConditionalConstantsTests.cs file belongs to the neo project and is free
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
public class ConditionalConstantsTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void UnreachableDefinitionDoesNotPolluteTheJoin()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 2, 0, (byte)OpCode.PUSHF, (byte)OpCode.STLOC0,
            (byte)OpCode.LDLOC0, (byte)OpCode.JMPIF, 6, (byte)OpCode.PUSHF, (byte)OpCode.STLOC1,
            (byte)OpCode.JMP, 4, (byte)OpCode.PUSHT, (byte)OpCode.STLOC1,
            (byte)OpCode.LDLOC1, (byte)OpCode.JMPIF, 4,
            .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET)];
        var input = Parse(script);
        var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(input.Nef, input.Manifest);
        var optimized = nef.Script.AsMemory().ToArray();
        Assert.IsFalse(nef.Script.EnumerateInstructions().Any(p => p.instruction.OpCode is OpCode.JMPIF or OpCode.JMPIF_L));
        Assert.AreSequenceEqual(Run(script).Stack, Run(optimized).Stack);
        TestEngine engine = new(true);
        engine.Execute(new Script(script));
        long before = engine.FeeConsumed.Value;
        engine.Execute(new Script(optimized));
        TestContext.WriteLine($"METRIC {script.Length} -> {optimized.Length} bytes, {before} -> {engine.FeeConsumed.Value} datoshi");
        Assert.IsTrue(engine.FeeConsumed.Value < before);
    }

    private static byte[] Fold(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        graph.ApplyConstantConditionalJumps();
        return graph.Emit().Item1.Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void OnlyAgreeingExecutablePredecessorsProveTheBranch()
    {
        foreach (var input in new[] { OpCode.PUSHF, OpCode.PUSHT })
            foreach (var left in new[] { OpCode.PUSHF, OpCode.PUSHT })
                foreach (var right in new[] { OpCode.PUSHF, OpCode.PUSHT })
                    foreach (var test in new[] { OpCode.JMPIF, OpCode.JMPIFNOT })
                    {
                        byte[] script = [(byte)input, (byte)OpCode.INITSLOT, 1, 1, (byte)OpCode.LDARG0,
                (byte)OpCode.JMPIF, 6, (byte)left, (byte)OpCode.STLOC0, (byte)OpCode.JMP, 4,
                (byte)right, (byte)OpCode.STLOC0, (byte)OpCode.LDLOC0, (byte)test, 4,
                .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET)];
                        var rewritten = Fold(script);
                        Assert.AreEqual(left == right, rewritten.Length < script.Length);
                        Assert.AreEqual(VMState.HALT, Run(rewritten).State);
                        Assert.AreSequenceEqual(Run(script).Stack, Run(rewritten).Stack);
                        Assert.AreSequenceEqual(rewritten, Fold(rewritten));
                    }
    }

    [TestMethod]
    public void CopiesRetainTheVersionReadBeforeAnOverwrite()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 8, 0,
            .. Bytes(OpCode.PUSHT, OpCode.STLOC0, OpCode.LDLOC0, OpCode.STLOC), 7,
            .. Bytes(OpCode.PUSHF, OpCode.STLOC0, OpCode.LDLOC), 7, (byte)OpCode.JMPIFNOT_L, 7, 0, 0, 0,
            .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET)];
        var rewritten = Fold(script);
        Assert.IsFalse(new Script(rewritten, true).EnumerateInstructions().Any(pair => pair.instruction.OpCode == OpCode.LDLOC));
        Assert.AreSequenceEqual(Run(script).Stack, Run(rewritten).Stack);
        Assert.AreSequenceEqual(new[] { "Integer:3" }, Run(rewritten).Stack);
    }

    [TestMethod]
    public void LoopBackEdgeCanInvalidateTheFirstIteration()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 1, 0,
            .. Bytes(OpCode.PUSHF, OpCode.STLOC0, OpCode.LDLOC0, OpCode.JMPIF), 6,
            .. Bytes(OpCode.PUSHT, OpCode.STLOC0, OpCode.JMP), 251,
            .. Bytes(OpCode.PUSH1, OpCode.RET)];
        Assert.AreSequenceEqual(script, Fold(script));
        Assert.AreEqual(VMState.HALT, Run(script).State);
    }

    [TestMethod]
    public void IndependentEntriesAndUnsupportedDefinitionsAreUnknown()
    {
        byte[] use = [(byte)OpCode.LDLOC0, (byte)OpCode.JMPIF, 4,
            .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET)];
        byte[] start = [(byte)OpCode.INITSLOT, 1, 0, (byte)OpCode.PUSHT, (byte)OpCode.STLOC0];
        byte[] abi = [.. start, .. use];
        Assert.AreSequenceEqual(abi, Fold(abi, 0, 5));
        byte[] handler = [.. start, (byte)OpCode.TRY, 3, 0, .. use];
        Assert.AreSequenceEqual(handler, Fold(handler));
        byte[] pointer = [.. start, (byte)OpCode.PUSHA, 5, 0, 0, 0, .. use];
        Assert.AreSequenceEqual(pointer, Fold(pointer));
        byte[] unknown = [.. start, .. Bytes(OpCode.PUSH1, OpCode.NEGATE, OpCode.STLOC0), .. use];
        Assert.AreSequenceEqual(unknown, Fold(unknown));
        byte[] invalid = [.. use];
        Assert.AreSequenceEqual(invalid, Fold(invalid));
        Assert.AreEqual(VMState.FAULT, Run(invalid).State);
    }

    [TestMethod]
    public void IntegerTruthIsIndependentOfOperandWidthAndSign()
    {
        void Check(byte[] literal)
        {
            foreach (var branch in new[] { OpCode.JMPIF, OpCode.JMPIFNOT })
            {
                byte[] end = [(byte)branch, 4, .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET)];
                byte[] direct = [.. literal, .. end];
                // Keep a data use on the stack to check that the exact integer survives.
                byte[] local = [(byte)OpCode.INITSLOT, 1, 0, .. literal, (byte)OpCode.STLOC0,
                    (byte)OpCode.LDLOC0, (byte)OpCode.JMP, 2, (byte)OpCode.LDLOC0, .. end];
                foreach (var script in new[] { direct, local })
                {
                    var output = Fold(script);
                    Assert.IsFalse(new Script(output, true).EnumerateInstructions().Any(p =>
                        p.instruction.OpCode is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L));
                    Assert.AreEqual(VMState.HALT, Run(output).State);
                    Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
                    Assert.AreSequenceEqual(output, Fold(output));
                }
            }
        }

        for (int op = (int)OpCode.PUSHM1; op <= (int)OpCode.PUSH16; op++) Check([(byte)op]);
        for (int width = 0; width <= 5; width++)
        {
            byte[] literal = new byte[1 + (1 << width)];
            literal[0] = (byte)((int)OpCode.PUSHINT8 + width);
            Check(literal);
            literal[^1] = 1;
            Check(literal);
            literal[^1] = 128;
            Check(literal);
        }
    }

    [TestMethod]
    public void DistinctNonzeroIntegersAgreeOnlyAsBranchInputs()
    {
        foreach (var argument in new[] { OpCode.PUSHF, OpCode.PUSHT })
        {
            byte[] script = [(byte)argument, (byte)OpCode.INITSLOT, 1, 1,
                (byte)OpCode.LDARG0, (byte)OpCode.JMPIF, 6,
                (byte)OpCode.PUSHM1, (byte)OpCode.STLOC0, (byte)OpCode.JMP, 5,
                (byte)OpCode.PUSHINT8, 99, (byte)OpCode.STLOC0,
                (byte)OpCode.LDLOC0, (byte)OpCode.JMPIFNOT, 4,
                .. Bytes(OpCode.LDLOC0, OpCode.RET, OpCode.PUSH0, OpCode.RET)];
            var output = Fold(script);
            Assert.IsTrue(output.Length < script.Length);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            Assert.AreSequenceEqual(new[] { argument == OpCode.PUSHF ? "Integer:-1" : "Integer:99" }, Run(output).Stack);
        }
    }

    [TestMethod]
    public void FinallyCanChangeTheIntegerSeenByTheContinuation()
    {
        byte[] script = [(byte)OpCode.INITSLOT, 1, 0, (byte)OpCode.PUSHM1, (byte)OpCode.STLOC0,
            (byte)OpCode.TRY, 0, 5, (byte)OpCode.ENDTRY, 5,
            .. Bytes(OpCode.PUSH0, OpCode.STLOC0, OpCode.ENDFINALLY, OpCode.LDLOC0, OpCode.JMPIF), 4,
            .. Bytes(OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET)];
        var output = Fold(script);
        Assert.AreSequenceEqual(script, output);
        Assert.AreSequenceEqual(new[] { "Integer:3" }, Run(output).Stack);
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
