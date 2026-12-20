// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.IR;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.IR;

[TestClass]
public class UnitTest_NeoIr
{
    private const string RichContractSource = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Native;
        using Neo.SmartContract.Framework.Services;
        using System;
        using System.Numerics;

        public abstract class Scorer
        {
            public virtual int Compute(int x) => x + 1;
        }

        public class DoubleScorer : Scorer
        {
            public override int Compute(int x) => x * 2;
        }

        public struct Pair
        {
            public int Left;
            public int Right;
        }

        public class NeoIrSampleContract : SmartContract
        {
            private static int s_factor = 3;
            private int _bias = 5;

            [Safe]
            public static string FormatValidated(int n, UInt160 account)
            {
                if (!Runtime.CheckWitness(account))
                    return "denied";

                int acc = 0;
                for (int i = 1; i <= n; i++)
                {
                    try
                    {
                        if (i == 4)
                            return StdLib.Itoa(acc);
                        acc += (i * s_factor) / i;
                    }
                    catch (Exception)
                    {
                        acc = -1;
                    }
                    finally
                    {
                        if (acc < 0)
                            acc = 0;
                    }
                }

                Pair pair = new Pair { Left = acc, Right = s_factor };
                Func<int, int> bump = static v => v + 10;
                Scorer scorer = new DoubleScorer();
                int total = scorer.Compute(pair.Left + pair.Right) + bump(acc);
                return StdLib.Itoa(total);
            }

            public int AddWithInstanceBias(int x)
            {
                return x + _bias;
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void CompiledContractProducesVerifiedTypedIrModule(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(RichContractSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        Assert.AreEqual("NeoIrSampleContract", module.ContractName);
        Assert.IsGreaterThan(0, module.StaticSlotCount);
        Assert.IsTrue(module.StaticFields.Any(static f => f.Name.EndsWith(".s_factor", StringComparison.Ordinal)));
        Assert.IsTrue(module.MethodTokens.Any(static t => t.Method == "itoa"));

        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));

        IrFunction formatFunc = module.Functions.Single(static f => f.AbiName == "formatValidated");
        Assert.IsTrue(formatFunc.IsExported);
        Assert.IsTrue(formatFunc.IsSafe);
        Assert.IsTrue(formatFunc.HasInitSlot);
        Assert.AreEqual(2, formatFunc.ParameterSlotCount);
        Assert.IsTrue(formatFunc.BasicBlocks.Any(static b => b.IsCatchHandlerEntry));
        Assert.IsTrue(formatFunc.BasicBlocks.Any(static b => b.IsFinallyHandlerEntry));

        // Verify CALLA sites carry static indirect call signatures (both virtual dispatch and delegate invocation).
        var callaInstructions = formatFunc.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Where(static i => i.OpCode == OpCode.CALLA)
            .ToArray();
        Assert.IsGreaterThanOrEqualTo(2, callaInstructions.Length);
        Assert.IsTrue(callaInstructions.All(static i => i.CallSignature is { ReturnsValue: true }));

        // Verify instance ABI export generates a verified AbiForwarder linked to the target instance IrFunction.
        IrFunction forwarder = module.Functions.Single(static f => f.Kind == IrFunctionKind.AbiForwarder && f.AbiName == "addWithInstanceBias");
        Assert.IsFalse(forwarder.HasInitSlot);
        Assert.AreEqual(1, forwarder.EntryStackDepth);
        Assert.IsNotNull(forwarder.BasicBlocks[^1].Terminator.TargetFunction);
        Assert.AreEqual(2, forwarder.BasicBlocks[^1].Terminator.TargetFunction!.EntryStackDepth);

        string dump = module.Dump();
        StringAssert.Contains(dump, "module NeoIrSampleContract");
        StringAssert.Contains(dump, "abi=formatValidated, safe");
        StringAssert.Contains(dump, "[catch]");
        StringAssert.Contains(dump, "[finally]");
        StringAssert.Contains(dump, "System.Runtime.CheckWitness");
    }

    [TestMethod]
    public void StackVerifierDetectsEvaluationStackUnderflow()
    {
        var block = new IrBasicBlock(
            id: 0,
            startOffset: 0,
            endOffset: 2,
            instructions:
            [
                new IrInstruction(0, 0, OpCode.PUSH1),
                new IrInstruction(1, 1, OpCode.ADD),
                new IrInstruction(2, 2, OpCode.RET),
            ],
            isEntryBlock: true);

        var func = new IrFunction(
            name: "Broken.Underflow()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [block]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.AreEqual(1, diagnostics.Count);
        Assert.AreEqual(OpCode.ADD, diagnostics[0].OpCode);
        StringAssert.Contains(diagnostics[0].Message, "underflow");
    }

    [TestMethod]
    public void StackVerifierDetectsInconsistentJoinStackDepth()
    {
        // bb0: PUSH1; JMPIF bb2 (depth 0 -> taken bb2, fallthrough bb1)
        // bb1: PUSH1; PUSH2 -> falls through to bb2 with depth 2
        // bb2: PUSH1 -> entered from bb0 with depth 0, and from bb1 with depth 2 -> join mismatch!
        var bb0 = new IrBasicBlock(0, 0, 1,
        [
            new IrInstruction(0, 0, OpCode.PUSHT),
            new IrInstruction(1, 1, OpCode.JMPIF, branchTargetOffset: 5),
        ], isEntryBlock: true);
        var bb1 = new IrBasicBlock(1, 3, 4,
        [
            new IrInstruction(2, 3, OpCode.PUSH1),
            new IrInstruction(3, 4, OpCode.PUSH2),
        ]);
        var bb2 = new IrBasicBlock(2, 5, 6,
        [
            new IrInstruction(4, 5, OpCode.PUSH1),
            new IrInstruction(5, 6, OpCode.RET),
        ]);

        bb0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        bb1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));

        var func = new IrFunction(
            name: "Broken.JoinMismatch()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [bb0, bb1, bb2]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.IsTrue(diagnostics.Any(static d => d.Message.Contains("Inconsistent stack depth at join block bb2", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, diagnostics));
    }

    [TestMethod]
    public void StackVerifierDetectsOutOfBoundsSlotsAndReturnArityMismatch()
    {
        var block = new IrBasicBlock(
            id: 0,
            startOffset: 0,
            endOffset: 7,
            instructions:
            [
                new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 1, 1 }),
                new IrInstruction(1, 3, OpCode.LDLOC2),
                new IrInstruction(2, 4, OpCode.LDARG1),
                new IrInstruction(3, 5, OpCode.LDSFLD1),
                new IrInstruction(4, 6, OpCode.RET),
            ],
            isEntryBlock: true);

        var func = new IrFunction(
            name: "Broken.SlotsAndReturn(Int32)",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: true,
            localSlotCount: 1,
            parameterSlotCount: 1,
            entryStackDepth: 1,
            returnsValue: false,
            returnType: ContractParameterType.Void,
            basicBlocks: [block]);

        var diagnostics = IrStackVerifier.Verify(func, staticSlotCount: 1);
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.LDLOC2 && d.Message.Contains("Local slot index 2", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.LDARG1 && d.Message.Contains("Argument slot index 1", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.LDSFLD1 && d.Message.Contains("Static slot index 1", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.RET && d.Message.Contains("Expected evaluation stack depth 0 at RET, but found 3", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void StackVerifierDetectsNonZeroFinallyNetStackDelta()
    {
        var bb0 = new IrBasicBlock(0, 0, 0,
        [
            new IrInstruction(0, 0, OpCode.TRY, branchTargetOffset: null, secondaryBranchTargetOffset: 5),
        ], isEntryBlock: true);
        var bb1 = new IrBasicBlock(1, 3, 3,
        [
            new IrInstruction(1, 3, OpCode.ENDTRY, branchTargetOffset: 7),
        ]);
        var bb2Finally = new IrBasicBlock(2, 5, 6,
        [
            new IrInstruction(2, 5, OpCode.PUSH1),
            new IrInstruction(3, 6, OpCode.ENDFINALLY),
        ]);
        var bb3End = new IrBasicBlock(3, 7, 7,
        [
            new IrInstruction(4, 7, OpCode.RET),
        ]);

        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        bb0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        bb1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));

        var func = new IrFunction(
            name: "Broken.LeakyFinally()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: false,
            returnType: ContractParameterType.Void,
            basicBlocks: [bb0, bb1, bb2Finally, bb3End]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.AreEqual(1, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
        Assert.AreEqual(OpCode.ENDFINALLY, diagnostics[0].OpCode);
        StringAssert.Contains(diagnostics[0].Message, "Expected net evaluation stack delta 0 at ENDFINALLY");
    }

    [TestMethod]
    public void ComplexLanguageFeaturesProduceZeroIrStackDiagnostics()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public class AdvancedIrContract : SmartContract
            {
                private static void SwapAndAccumulate(ref int left, ref int right, out int sum)
                {
                    int tmp = left;
                    left = right;
                    right = tmp;
                    sum = left + right;
                }

                public static int Evaluate(int mode, int seed)
                {
                    int a = seed;
                    int b = seed + 3;
                    SwapAndAccumulate(ref a, ref b, out int total);
                    SwapAndAccumulate(ref a, ref a, out int aliasedTotal);

                    int[,] grid = new int[2, 2];
                    grid[0, 1] = total + aliasedTotal;

                    try
                    {
                        return mode switch
                        {
                            0 => grid[0, 1],
                            1 => checked(a * b),
                            2 => a > b ? a : b,
                            _ => throw new Exception("bad mode"),
                        };
                    }
                    catch (Exception)
                    {
                        try
                        {
                            return -1;
                        }
                        finally
                        {
                            grid[1, 0] = 99;
                        }
                    }
                }
            }
            """);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        IrModule module = context.CreateIrModule();
        Assert.IsTrue(module.Functions.Any(static f => f.Kind == IrFunctionKind.ByRefAlias));
        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
    }
}
