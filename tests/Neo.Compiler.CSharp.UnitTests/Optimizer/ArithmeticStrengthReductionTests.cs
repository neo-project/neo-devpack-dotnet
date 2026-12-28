// Copyright (C) 2015-2026 The Neo Project.
//
// ArithmeticStrengthReductionTests.cs file belongs to the neo project and is free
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
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class ArithmeticStrengthReductionTests
{
    [TestMethod]
    [DataRow(OpCode.PUSH1, OpCode.ADD, OpCode.INC, OpCode.NOP)]
    [DataRow(OpCode.PUSH1, OpCode.SUB, OpCode.DEC, OpCode.NOP)]
    [DataRow(OpCode.PUSHM1, OpCode.ADD, OpCode.DEC, OpCode.NOP)]
    [DataRow(OpCode.PUSHM1, OpCode.SUB, OpCode.INC, OpCode.NOP)]
    [DataRow(OpCode.PUSHM1, OpCode.MUL, OpCode.NEGATE, OpCode.NOP)]
    [DataRow(OpCode.PUSHM1, OpCode.DIV, OpCode.NEGATE, OpCode.NOP)]
    [DataRow(OpCode.PUSHM1, OpCode.XOR, OpCode.INVERT, OpCode.NOP)]
    [DataRow(OpCode.PUSH2, OpCode.POW, OpCode.DUP, OpCode.MUL)]
    public void RewritesSelectedConstantArithmetic(OpCode constant, OpCode operation, OpCode replacement, OpCode trailing)
    {
        byte[] script = Bytes(OpCode.PUSH7, constant, operation, OpCode.RET);
        byte[] optimized = Optimize(script);
        List<OpCode> expected = [OpCode.PUSH7, replacement];
        if (trailing != OpCode.NOP) expected.Add(trailing);
        expected.Add(OpCode.RET);

        CollectionAssert.AreEqual(expected, OpCodes(optimized));
    }

    [TestMethod]
    public void RewritesWideIntegerPushesWithinTheirOriginalSpans()
    {
        byte[] minusOne = [(byte)OpCode.PUSH7, (byte)OpCode.PUSHINT8, 0xff, (byte)OpCode.MUL, (byte)OpCode.RET];
        Assert.AreSequenceEqual(Bytes(OpCode.PUSH7, OpCode.NEGATE, OpCode.RET), Optimize(minusOne));

        byte[] two = [(byte)OpCode.PUSH7, (byte)OpCode.PUSHINT16, 2, 0, (byte)OpCode.POW, (byte)OpCode.RET];
        Assert.AreSequenceEqual(Bytes(OpCode.PUSH7, OpCode.DUP, OpCode.MUL, OpCode.RET), Optimize(two));
    }

    [TestMethod]
    [DataRow(OpCode.PUSH1, OpCode.ADD)]
    [DataRow(OpCode.PUSH1, OpCode.SUB)]
    [DataRow(OpCode.PUSHM1, OpCode.ADD)]
    [DataRow(OpCode.PUSHM1, OpCode.SUB)]
    [DataRow(OpCode.PUSHM1, OpCode.MUL)]
    [DataRow(OpCode.PUSHM1, OpCode.DIV)]
    [DataRow(OpCode.PUSHM1, OpCode.XOR)]
    [DataRow(OpCode.PUSH2, OpCode.POW)]
    public void PreservesBehaviorForIntegerBoundariesAndConversionFailures(OpCode constant, OpCode operation)
    {
        foreach (byte[] value in new byte[][]
        {
            Bytes(OpCode.PUSHT), Bytes(OpCode.PUSHNULL), Bytes(OpCode.PUSH0), Bytes(OpCode.PUSHM1), Bytes(OpCode.PUSH1),
            [(byte)OpCode.PUSHDATA1, 1, 0x31],
            [(byte)OpCode.PUSHINT8, 0x80],
            [(byte)OpCode.PUSHINT256, .. new byte[31], 0x80],
            [(byte)OpCode.PUSHINT256, .. Enumerable.Repeat((byte)0xff, 31), 0x7f]
        })
        {
            byte[] original = [(byte)OpCode.INITSLOT, 1, 0, .. value, (byte)OpCode.STLOC0,
                (byte)OpCode.LDLOC0, (byte)constant, (byte)operation, (byte)OpCode.RET];
            byte[] optimized = Optimize(original);
            Assert.IsTrue(optimized.Length <= original.Length);
            Assert.AreSequenceEqual(optimized, Optimize(optimized));

            var before = Run(original);
            var after = Run(optimized);
            Assert.AreEqual(before.State, after.State);
            Assert.AreSequenceEqual(before.Stack, after.Stack);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(OpCode.PUSH1, OpCode.ADD)]
    [DataRow(OpCode.PUSH1, OpCode.SUB)]
    [DataRow(OpCode.PUSHM1, OpCode.ADD)]
    [DataRow(OpCode.PUSHM1, OpCode.SUB)]
    [DataRow(OpCode.PUSHM1, OpCode.MUL)]
    [DataRow(OpCode.PUSHM1, OpCode.DIV)]
    [DataRow(OpCode.PUSHM1, OpCode.XOR)]
    [DataRow(OpCode.PUSH2, OpCode.POW)]
    public void ReducesFeesAcrossHardforks(OpCode constant, OpCode operation)
    {
        byte[] script = Bytes(OpCode.PUSH7, constant, operation, OpCode.RET);
        byte[] optimized = Optimize(script);
        foreach (var fork in Enum.GetValues<Hardfork>())
        {
            long before = Measure(script, fork);
            long after = Measure(optimized, fork);
            Assert.IsTrue(after < before, $"{fork} {constant} {operation}: {before} -> {after}");
        }
    }

    [TestMethod]
    public void DoesNotRewriteAcrossJumpTargetsOrMethodEntries()
    {
        byte[] jumpTarget = [(byte)OpCode.JMPIF, 4, (byte)OpCode.PUSH7, (byte)OpCode.PUSHM1, (byte)OpCode.MUL, (byte)OpCode.RET];
        Assert.AreSequenceEqual(jumpTarget, Rewrite(jumpTarget));

        byte[] methodEntry = Bytes(OpCode.PUSH7, OpCode.PUSH2, OpCode.POW, OpCode.RET);
        Assert.AreSequenceEqual(methodEntry, Rewrite(methodEntry, 0, 2));
    }

    private static byte[] Optimize(byte[] script, params int[] entries)
    {
        var (nef, manifest) = CreateContract(script, entries);
        var (optimized, _, _) = Strategies.ApplyPeephole(nef, manifest, null, PeepholeRule.StrengthReduceArithmetic);
        return optimized.Script.AsMemory().ToArray();
    }

    private static byte[] Rewrite(byte[] script, params int[] entries)
    {
        var (nef, manifest) = CreateContract(script, entries);
        return Peephole.Rewrite(nef, manifest, PeepholeRule.StrengthReduceArithmetic).Script.AsMemory().ToArray();
    }

    private static (NefFile Nef, ContractManifest Manifest) CreateContract(byte[] script, int[] entries)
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
                Methods = (entries.Length == 0 ? new[] { 0 } : entries).Select(offset => new ContractMethodDescriptor
                {
                    Name = $"method{offset}",
                    Offset = offset,
                    Parameters = [],
                    ReturnType = ContractParameterType.Any
                }).ToArray(),
                Events = []
            }
        };
        return (nef, manifest);
    }

    private static OpCode[] OpCodes(byte[] script)
        => new Script(script).EnumerateInstructions().Select(static item => item.instruction.OpCode).ToArray();

    private static long Measure(byte[] script, Hardfork fork)
    {
        var settings = TestEngine.Default with
        {
            Hardforks = TestEngine.Default.Hardforks.ToImmutableDictionary(p => p.Key, p => p.Key <= fork ? 0u : uint.MaxValue)
        };
        var engine = new TestEngine(settings, true);
        engine.Execute(new Script(script));
        return engine.FeeConsumed.Value;
    }

    private static (VMState State, string[] Stack) Run(byte[] script)
    {
        using ExecutionEngine engine = new();
        engine.LoadScript(new Script(script, true));
        var state = engine.Execute();
        return (state, engine.ResultStack.Select(item => item.Type + ":" + item.GetInteger()).ToArray());
    }

    private static byte[] Bytes(params OpCode[] ops) => ops.Select(static op => (byte)op).ToArray();
}
