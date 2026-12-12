// Copyright (C) 2015-2026 The Neo Project.
//
// AvailableExpressionTests.cs file belongs to the neo project and is free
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
public class AvailableExpressionTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Rewrite(byte[] script, params int[] entries)
    {
        var graph = Parse(script, entries);
        graph.ReuseStoredExpressions();
        return graph.Emit().Item1.Script.AsMemory().ToArray();
    }

    [TestMethod]
    public void DiamondRequiresAnAvailableDefinitionOnBothPaths()
    {
        foreach (var branch in new[] { OpCode.PUSHF, OpCode.PUSHT })
        {
            foreach (var right in new[] { OpCode.SUB, OpCode.ADD })
            {
                byte[] script = [(byte)OpCode.PUSH3, (byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 1, 2,
                    (byte)branch, (byte)OpCode.JMPIF, 8,
                    .. Bytes(OpCode.LDARG0, OpCode.LDARG1, OpCode.SUB, OpCode.STLOC0, OpCode.JMP), 6,
                    .. Bytes(OpCode.LDARG0, OpCode.LDARG1, right, OpCode.STLOC0),
                    .. Bytes(OpCode.LDARG0, OpCode.LDARG1, OpCode.SUB, OpCode.RET)];
                byte[] output = Rewrite(script);
                Assert.AreEqual(script.Length - (right == OpCode.SUB ? 2 : 0), output.Length);
                Assert.AreEqual(VMState.HALT, Run(output).State);
                Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
                Assert.AreSequenceEqual(output, Rewrite(output));
                if (right == OpCode.SUB)
                {
                    var engine = new TestEngine(true);
                    engine.Execute(new Script(script));
                    var before = engine.FeeConsumed.Value;
                    engine.Execute(new Script(output));
                    TestContext.WriteLine($"METRIC {branch} {script.Length} -> {output.Length} bytes, {before} -> {engine.FeeConsumed.Value} datoshi");
                    Assert.IsTrue(engine.FeeConsumed.Value < before);
                }
            }
        }
    }

    [TestMethod]
    public void PipelineReusesTheDominatingValueOnEitherSuccessor()
    {
        foreach (var input in new[] { OpCode.PUSHF, OpCode.PUSHT })
        {
            byte[] script = [(byte)input, (byte)OpCode.PUSH3, (byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 1, 3,
                .. Bytes(OpCode.LDARG0, OpCode.LDARG1, OpCode.MUL, OpCode.STLOC0, OpCode.LDARG2, OpCode.JMPIF), 6,
                .. Bytes(OpCode.LDARG0, OpCode.LDARG1, OpCode.MUL, OpCode.RET),
                .. Bytes(OpCode.LDARG0, OpCode.LDARG1, OpCode.MUL, OpCode.INC, OpCode.RET)];
            var graph = Parse(script);
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(graph.Nef, graph.Manifest);
            Assert.AreEqual(1, nef.Script.EnumerateInstructions().Count(p => p.instruction.OpCode == OpCode.MUL));
            Assert.AreSequenceEqual(Run(script).Stack, Run(nef.Script.AsMemory().ToArray()).Stack);
        }
    }

    [TestMethod]
    public void WideResultSlotAndOrderedOperands()
    {
        byte[] expression = Bytes(OpCode.LDARG0, OpCode.LDARG1, OpCode.DIV);
        byte[] script = [(byte)OpCode.PUSH2, (byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 8, 2,
            .. expression, (byte)OpCode.STLOC, 7, .. expression, (byte)OpCode.RET];
        var output = Rewrite(script);
        Assert.AreSequenceEqual<byte>([.. script[..10], (byte)OpCode.LDLOC, 7, (byte)OpCode.RET], output);
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);

        script[0] = (byte)OpCode.PUSH0;
        Assert.AreEqual(VMState.FAULT, Run(script).State);
        Assert.AreEqual(VMState.FAULT, Run(Rewrite(script)).State);
    }

    [TestMethod]
    public void WritesCallsAlternateEntriesAndBackEdgesInvalidateAvailability()
    {
        byte[] expression = Bytes(OpCode.LDARG0, OpCode.LDLOC1, OpCode.SUB);
        byte[] start = [.. expression, (byte)OpCode.STLOC0];
        byte[] end = [.. expression, (byte)OpCode.RET];
        foreach (var barrier in new[] { OpCode.STLOC0, OpCode.STLOC1, OpCode.STARG0, OpCode.CALLA, OpCode.SETITEM })
        {
            byte[] script = [.. start, (byte)barrier, .. end];
            Assert.AreSequenceEqual(script, Rewrite(script));
        }
        byte[] otherEntry = [.. start, .. end];
        Assert.AreSequenceEqual(otherEntry, Rewrite(otherEntry, 0, start.Length));
        byte[] swapped = [.. start, .. Bytes(OpCode.LDLOC1, OpCode.LDARG0, OpCode.SUB, OpCode.RET)];
        Assert.AreSequenceEqual(swapped, Rewrite(swapped));
        byte[] alias = [.. expression, (byte)OpCode.STLOC1, .. end];
        Assert.AreSequenceEqual(alias, Rewrite(alias));
        byte[] loop = [.. start, .. expression, (byte)OpCode.JMPIF, 253, (byte)OpCode.RET];
        Assert.AreSequenceEqual(loop, Rewrite(loop));
    }

    [TestMethod]
    public void IntegerOperandsMatchBySignedValueAndPosition()
    {
        foreach (bool first in new[] { false, true })
        {
            byte[] Expression(byte[] value) => first
                ? [.. value, (byte)OpCode.LDARG0, (byte)OpCode.SUB]
                : [(byte)OpCode.LDARG0, .. value, (byte)OpCode.SUB];
            byte[] prefix = [(byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 1, 1,
                .. Expression([(byte)OpCode.PUSHM1]), (byte)OpCode.STLOC0, (byte)OpCode.JMP, 2];
            byte[] script = [.. prefix, .. Expression([(byte)OpCode.PUSHINT16, 255, 255]), (byte)OpCode.RET];
            var output = Rewrite(script);
            Assert.AreSequenceEqual<byte>([.. prefix, (byte)OpCode.LDLOC0, (byte)OpCode.RET], output);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            Assert.AreEqual(VMState.HALT, Run(output).State);
            Assert.AreSequenceEqual(output, Rewrite(output));
            var engine = new TestEngine(true);
            engine.Execute(new Script(script));
            var before = engine.FeeConsumed.Value;
            engine.Execute(new Script(output));
            TestContext.WriteLine($"METRIC Literal {script.Length} -> {output.Length} bytes, {before} -> {engine.FeeConsumed.Value} datoshi");
            Assert.IsTrue(engine.FeeConsumed.Value < before);

            foreach (byte[] other in new byte[][]
            {
                Expression([(byte)OpCode.PUSHINT16, 255, 0]),
                Expression([(byte)OpCode.PUSHT]),
                first ? Bytes(OpCode.LDARG0, OpCode.PUSHM1, OpCode.SUB) : Bytes(OpCode.PUSHM1, OpCode.LDARG0, OpCode.SUB)
            })
            {
                byte[] different = [.. prefix, .. other, (byte)OpCode.RET];
                Assert.AreSequenceEqual(different, Rewrite(different));
            }
        }
    }

    [TestMethod]
    public void LiteralExpressionsRespectWritesAndFaults()
    {
        byte[] start = [(byte)OpCode.INITSLOT, 2, 0, (byte)OpCode.PUSH7, (byte)OpCode.STLOC1];
        foreach (var divisor in new[] { OpCode.PUSH0, OpCode.PUSH3 })
        {
            byte[] expression = Bytes(OpCode.LDLOC1, divisor, OpCode.DIV);
            byte[] script = [.. start, .. expression, (byte)OpCode.STLOC0, .. expression, (byte)OpCode.RET];
            byte[] output = Rewrite(script);
            Assert.AreEqual(script.Length - 2, output.Length);
            Assert.AreEqual(divisor == OpCode.PUSH0 ? VMState.FAULT : VMState.HALT, Run(output).State);
            Assert.AreEqual(Run(script).State, Run(output).State);
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            foreach (var write in new[] { OpCode.STLOC0, OpCode.STLOC1 })
            {
                byte[] changed = [.. start, .. expression, (byte)OpCode.STLOC0, (byte)OpCode.PUSH9,
                    (byte)write, .. expression, (byte)OpCode.RET];
                Assert.AreSequenceEqual(changed, Rewrite(changed));
            }
        }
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
