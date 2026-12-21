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

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.IR;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;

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
        options.VerifyIr = true;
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

        var callaInstructions = formatFunc.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Where(static i => i.OpCode == OpCode.CALLA)
            .ToArray();
        Assert.IsGreaterThanOrEqualTo(2, callaInstructions.Length);
        Assert.IsTrue(callaInstructions.All(static i => i.CallSignature is { ReturnsValue: true, ReturnValueKind: IrValueKind.Integer }));

        IrFunction forwarder = module.Functions.Single(static f => f.Kind == IrFunctionKind.AbiForwarder && f.AbiName == "addWithInstanceBias");
        Assert.IsFalse(forwarder.HasInitSlot);
        Assert.AreEqual(1, forwarder.EntryStackDepth);
        Assert.IsNotNull(forwarder.BasicBlocks[^1].Terminator.TargetFunction);
        Assert.AreEqual(2, forwarder.BasicBlocks[^1].Terminator.TargetFunction!.EntryStackDepth);

        string dump = module.Dump(includeDataFlow: true);
        StringAssert.Contains(dump, "module NeoIrSampleContract");
        StringAssert.Contains(dump, "abi=formatValidated, safe");
        StringAssert.Contains(dump, "[catch]");
        StringAssert.Contains(dump, "[finally]");
        StringAssert.Contains(dump, "System.Runtime.CheckWitness");
        StringAssert.Contains(dump, "; uses(");
    }

    [TestMethod]
    public void DataFlowReconstructsStackSsaTypesDefUseAndBlockPhis()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;

            public class DataFlowContract : SmartContract
            {
                public static int SelectValue(bool flag, int x, UInt160 account)
                {
                    bool authorized = Runtime.CheckWitness(account);
                    int picked = (flag && authorized) ? (x + 1) : (x * 2);
                    return picked + 5;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        IrFunction fn = module.Functions.Single(static f => f.AbiName == "selectValue");
        IrFunctionDataFlow flow = fn.AnalyzeDataFlow();

        // CheckWitness syscall produces a Boolean SSA value consumed by subsequent instructions.
        IrInstruction witnessCall = fn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.InteropMethodName == "System.Runtime.CheckWitness");
        var witnessProduced = flow.GetProducedValues(witnessCall);
        Assert.AreEqual(1, witnessProduced.Count);
        Assert.AreEqual(IrValueKind.Boolean, witnessProduced[0].Kind);
        Assert.IsGreaterThanOrEqualTo(1, flow.GetUses(witnessProduced[0].Id).Count);

        // Ternary expression joins two Integer branches onto a block-entry stack phi.
        bool hasIntegerJoinPhi = fn.BasicBlocks.Any(b =>
            flow.GetBlockPhis(b.Id).Any(static phi => phi.Value.Kind == IrValueKind.Integer));
        Assert.IsTrue(hasIntegerJoinPhi, fn.BasicBlocks.Aggregate("", (acc, b) => acc + IrPrinter.Print(fn, includeDataFlow: true)));
    }

    [TestMethod]
    public void CallGraphTracksReachabilityAddressTakenTargetsAndRecursion()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public class CallGraphContract : SmartContract
            {
                private static int Factorial(int n) => n <= 1 ? 1 : n * Factorial(n - 1);
                private static int DeadPrivateHelper(int x) => x * 99;

                private static int ScaleInGeneric<T>(int x)
                {
                    Func<int, int> genericLambda = static v => (int)v * 3 + default(int);
                    return genericLambda(x);
                }

                public static int Compute(int n)
                {
                    Func<int, int> staticDoubler = static v => v * 2;
                    return Factorial(n) + staticDoubler(n) + ScaleInGeneric<int>(n);
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        IrCallGraph graph = module.BuildCallGraph();

        IrFunction computeFn = module.Functions.Single(static f => f.AbiName == "compute");
        IrFunction factorialFn = module.Functions.Single(static f => f.Name.Contains(".Factorial(", StringComparison.Ordinal));
        IrFunction deadFn = module.Functions.Single(static f => f.Name.Contains(".DeadPrivateHelper(", StringComparison.Ordinal));
        IrFunction[] contextualLambdas = module.Functions.Where(static f => f.Kind == IrFunctionKind.ContextualLambda).ToArray();
        IrFunction[] reachableAddressTakenFns = module.Functions.Where(f => graph.IsAddressTaken(f) && graph.IsReachable(f)).ToArray();

        Assert.IsTrue(graph.IsReachable(computeFn));
        Assert.IsTrue(graph.IsReachable(factorialFn));
        Assert.IsTrue(graph.IsRecursive(factorialFn));
        Assert.IsFalse(graph.IsRecursive(computeFn));

        Assert.AreEqual(2, reachableAddressTakenFns.Length);
        Assert.IsTrue(contextualLambdas.Any(f => graph.IsAddressTaken(f) && graph.IsReachable(f)));
        Assert.IsTrue(reachableAddressTakenFns.Any(static f => f.Kind == IrFunctionKind.Ordinary));

        Assert.IsFalse(graph.IsReachable(deadFn));
        CollectionAssert.Contains(graph.UnreachableFunctions.ToArray(), deadFn);
    }

    [TestMethod]
    public void IrOptimizerShrinksScriptAndGasWhilePreservingRuntimeSemantics()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using System;

            public class OptimizableContract : SmartContract
            {
                private int _instanceOffset = 7;

                private static int UnusedHelper(int v) => v * 123 + 456;

                public static int RunPipeline(int x, bool flag)
                {
                    int deadA = x + 10;
                    int deadB = 99;
                    int working = (x + 0) * 1;
                    working = working + 1;

                    if (!(!flag))
                    {
                        if (true)
                            working += (3 + 4);
                        else
                            working += 999;
                    }
                    else
                    {
                        working -= 1;
                    }

                    try
                    {
                        if (x == 50)
                            return working;
                        working += 2;
                    }
                    finally
                    {
                        int deadInFinally = 123;
                        _ = deadInFinally;
                    }

                    _ = deadA;
                    _ = deadB;
                    return working;
                }

                public int RunInstance(int x)
                {
                    int unusedLocal = 88;
                    _ = unusedLocal;
                    return (x + 0) + _instanceOffset;
                }
            }
            """;

        var baseOptions = TestHelper.CreateDefaultOptions();
        baseOptions.Optimize = CompilationOptions.OptimizationType.None;
        baseOptions.NoInline = true;
        baseOptions.VerifyIr = true;
        baseOptions.OptimizeIr = false;

        var optOptions = TestHelper.CreateDefaultOptions();
        optOptions.Optimize = CompilationOptions.OptimizationType.None;
        optOptions.NoInline = true;
        optOptions.VerifyIr = true;
        optOptions.OptimizeIr = true;

        var baseContext = TestHelper.CompileSingleContract(Source, baseOptions);
        var optContext = TestHelper.CompileSingleContract(Source, optOptions);
        Assert.IsTrue(baseContext.Success, string.Join(Environment.NewLine, baseContext.Diagnostics));
        Assert.IsTrue(optContext.Success, string.Join(Environment.NewLine, optContext.Diagnostics));

        // Inspect IrOptimizer report directly on the unoptimized IR module as well.
        (IrModule directOptModule, IrOptimizationReport report) = baseContext.CreateIrModule().Optimize();
        Assert.IsTrue(report.HasChanges);
        Assert.IsGreaterThanOrEqualTo(1, report.UnreachableFunctionsRemoved);
        Assert.IsGreaterThanOrEqualTo(1, report.DeadLocalStoresRemoved);
        Assert.IsGreaterThanOrEqualTo(1, report.LocalSlotsCompacted);
        Assert.IsGreaterThanOrEqualTo(1, report.BranchesSimplified);
        Assert.IsGreaterThanOrEqualTo(1, report.InstructionsEliminated);
        Assert.AreEqual(0, directOptModule.VerifyStack().Count);

        var (baseNef, baseManifest, _) = baseContext.CreateResults();
        var (optNef, optManifest, _) = optContext.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length,
            $"Expected IR-optimized script ({optNef.Script.Length} B) to be smaller than baseline ({baseNef.Script.Length} B).");

        var baseEngine = new TestEngine(true);
        var baseContract = baseEngine.Deploy<OptimizableProxy>(baseNef, baseManifest);

        var optEngine = new TestEngine(true);
        var optContract = optEngine.Deploy<OptimizableProxy>(optNef, optManifest);

        foreach ((int x, bool flag) in new (int, bool)[] { (0, true), (5, false), (12, true), (50, true), (50, false), (-7, false) })
        {
            BigInteger? expected = baseContract.RunPipeline(x, flag);
            long baseGas = baseEngine.FeeConsumed.Value;

            BigInteger? actual = optContract.RunPipeline(x, flag);
            long optGas = optEngine.FeeConsumed.Value;

            Assert.AreEqual(expected, actual, $"Mismatch for x={x}, flag={flag}");
            Assert.IsLessThan(baseGas, optGas, $"Expected lower GAS for x={x}, flag={flag} (base={baseGas}, opt={optGas})");
        }

        Assert.AreEqual(baseContract.RunInstance(15), optContract.RunInstance(15));
    }

    [TestMethod]
    public void IrOptimizerEliminatesRedundantTypedConvertAndZeroLocalInitSlot()
    {
        // Function with 0 parameters and 2 unread locals, redundant CONVERT Boolean on Boolean NUMEQUAL, and pure PUSH+DROP.
        var block = new IrBasicBlock(
            id: 0,
            startOffset: 0,
            endOffset: 10,
            instructions:
            [
                new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 2, 0 }),
                new IrInstruction(1, 3, OpCode.PUSH5),
                new IrInstruction(2, 4, OpCode.STLOC0),
                new IrInstruction(3, 5, OpCode.PUSH9),
                new IrInstruction(4, 6, OpCode.STLOC1),
                new IrInstruction(5, 7, OpCode.PUSH3),
                new IrInstruction(6, 8, OpCode.PUSH3),
                new IrInstruction(7, 9, OpCode.NUMEQUAL),
                new IrInstruction(8, 10, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
                new IrInstruction(9, 12, OpCode.NZ),
                new IrInstruction(10, 13, OpCode.RET),
            ],
            isEntryBlock: true);

        var fn = new IrFunction(
            name: "Synthetic.BooleanCheck()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: true,
            localSlotCount: 2,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Boolean,
            basicBlocks: [block],
            isExported: true,
            abiName: "booleanCheck");

        (IrFunction optimized, IrOptimizationReport report) = IrOptimizer.OptimizeFunction(fn);
        Assert.IsFalse(optimized.HasInitSlot, "Expected INITSLOT(0, 0) to be completely eliminated.");
        Assert.AreEqual(0, optimized.LocalSlotCount);
        Assert.AreEqual(1, report.InitSlotsEliminated);
        Assert.AreEqual(2, report.RedundantConversionsRemoved);
        Assert.AreEqual(2, report.DeadLocalStoresRemoved);
        Assert.AreEqual(0, IrStackVerifier.Verify(optimized).Count);

        // 3 == 3 folds directly to PUSHT; RET!
        Assert.AreEqual(1, optimized.BasicBlocks.Count);
        CollectionAssert.AreEqual(
            new[] { OpCode.PUSHT, OpCode.RET },
            optimized.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray());
    }

    [TestMethod]
    public void IrLowererRoundTripsComplexContractWithExtendedDebugInfo()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Debug = CompilationOptions.DebugType.Extended;
        options.VerifyIr = true;
        var context = TestHelper.CompileSingleContract(RichContractSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule ir = context.CreateIrModule();
        context.ApplyIrModule(ir);

        Assert.AreEqual(0, context.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, debugInfo) = context.CreateResults();
        Assert.IsNotNull(debugInfo["methods"]);

        var engine = new TestEngine(true);
        UInt160 alice = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 };
        engine.Transaction.Signers = [new() { Account = alice, Scopes = WitnessScope.Global }];
        var contract = engine.Deploy<RichSampleProxy>(nef, manifest);

        Assert.AreEqual("43", contract.FormatValidated(3, alice));
        Assert.AreEqual("9", contract.FormatValidated(5, alice));
        Assert.AreEqual(new BigInteger(17), contract.AddWithInstanceBias(12));
    }

    [TestMethod]
    public void StackVerifierSkipsDeadEndTryResumeWhenFinallyUnconditionallyThrows()
    {
        // TRY (no catch, finally=bb2); bb1: ENDTRY -> bb3; bb2 (finally): PUSH1; THROW; bb3 (unreachable): RET (missing return value if reachable!)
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
            new IrInstruction(3, 6, OpCode.THROW),
        ]);
        var bb3Dead = new IrBasicBlock(3, 7, 7,
        [
            new IrInstruction(4, 7, OpCode.RET),
        ]);

        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        bb0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        bb1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));

        var func = new IrFunction(
            name: "ThrowingFinally()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [bb0, bb1, bb2Finally, bb3Dead]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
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
        var options = TestHelper.CreateDefaultOptions();
        options.VerifyIr = true;
        options.OptimizeIr = true;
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
            """, options);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        IrModule module = context.CreateIrModule();
        Assert.IsTrue(module.Functions.Any(static f => f.Kind == IrFunctionKind.ByRefAlias));
        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    public void IrPipelineComposesAcrossAllCompilerOptimizationLevels(
        CompilationOptions.OptimizationType optLevel,
        bool noInline)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optLevel;
        options.NoInline = noInline;
        options.VerifyIr = true;
        options.OptimizeIr = true;

        var context = TestHelper.CompileSingleContract(RichContractSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        Assert.AreEqual(0, context.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        UInt160 alice = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 };
        engine.Transaction.Signers = [new() { Account = alice, Scopes = WitnessScope.Global }];
        var contract = engine.Deploy<RichSampleProxy>(nef, manifest);

        Assert.AreEqual("43", contract.FormatValidated(3, alice));
        Assert.AreEqual("9", contract.FormatValidated(5, alice));
        Assert.AreEqual(new BigInteger(17), contract.AddWithInstanceBias(12));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    public void RealWorldFrameworkConstructsProduceZeroIrStackDiagnostics(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.VerifyIr = true;
        options.OptimizeIr = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;
            using System.Runtime.CompilerServices;

            public record Point(int X, int Y);

            public class RealWorldIrContract : SmartContract
            {
                private static (int, int) MakePair(int a, int b) => (a + 1, b + 2);

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int InlineDiv(int a, int b) => a / b;

                private static int Apply(int value, Func<int, int> fn) => fn(value);

                private static int ApplyWithCapture(int value, int captured) => Apply(value, v => v + captured);

                private static void MutateRefs(ref int a, ref int b, Func<int, int> fn)
                {
                    a = fn.Invoke(a);
                    b = fn?.Invoke(b) ?? b;
                }

                public static object ExerciseAll(UInt160 target, ByteString script, int a, int b)
                {
                    var list = new List<int>();
                    list.Add(a);
                    list.Add(b);
                    var map = new Map<string, int>();
                    map["first"] = list[0];

                    var storageMap = new StorageMap(Storage.CurrentContext, new byte[] { 0x01 });
                    storageMap.Put("k", map["first"]);
                    ByteString? loaded = storageMap.Get("k");

                    var localMap = new LocalStorageMap(new byte[] { 0x02 });
                    localMap.Put("lk", 1);

                    (int left, int right) = MakePair(a, b);
                    Point p = new Point(left, right);
                    Point p2 = p with { X = right };

                    int[] arr = [p2.X, p2.Y, loaded is null ? 0 : 1];
                    Array.Reverse(arr);

                    int d1 = InlineDiv(a, b);
                    int d2 = d1 + (1 + (2 + InlineDiv(a + 1, b + 1)));

                    int x = ApplyWithCapture(arr[0], d2);
                    Func<int, int> inc = static v => v + 1;
                    MutateRefs(ref x, ref x, inc);

                    int result = x;
                    try
                    {
                        result += 1;
                    }
                    finally
                    {
                        result += a / b;
                    }

                    Contract.Call(target, "ping", CallFlags.ReadOnly, new object[] { result });
                    object scriptResult = Runtime.LoadScript(script, CallFlags.ReadOnly, new object[] { result });
                    return scriptResult ?? Contract.Call(target, "echo", CallFlags.ReadOnly, new object[] { result });
                }
            }
            """, options);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        IrModule module = context.CreateIrModule();
        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));

        IrFunction aliasFunc = module.Functions.First(static f => f.Kind == IrFunctionKind.ByRefAlias);
        var aliasCalls = aliasFunc.BasicBlocks.SelectMany(static b => b.Instructions)
            .Where(static i => i.OpCode is OpCode.CALLA or OpCode.CALL or OpCode.CALL_L)
            .ToArray();
        Assert.IsGreaterThanOrEqualTo(1, aliasCalls.Length);
        Assert.IsTrue(aliasCalls.All(static i => i.CallSignature is { ArgumentCount: 1, ReturnsValue: true }));

        string dump = module.Dump();
        Assert.IsFalse(dump.Contains("\r\n", StringComparison.Ordinal), "IrPrinter.Dump should normalize line endings to LF.");
        StringAssert.Contains(dump, "finally -> bb");
    }

    [TestMethod]
    public void Nep17TokenProducesZeroIrStackDiagnostics()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.VerifyIr = true;
        options.OptimizeIr = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class SampleToken : Nep17Token
            {
                [Safe]
                public override string Symbol => "SMP";
                [Safe]
                public override byte Decimals => 8;

                public static void MintTokens(UInt160 to, BigInteger amount)
                {
                    Nep17Token.Mint(to, amount);
                }
            }
            """, options);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        IrModule module = context.CreateIrModule();
        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
    }

    [TestMethod]
    public void IrOptimizerPreservesRuntimeSemanticsForByteArrayNullableFinallyAndTryCatch()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class SoundnessContract : SmartContract
            {
                private static byte[] Make20Bytes() => new byte[20];
                private static byte[] MakeBuf() => new byte[] { 1, 2, 3 };

                public static bool CheckByteArrayConvert()
                {
                    UInt160 addr = (UInt160)Make20Bytes();
                    return addr.IsValid && ((ByteString)MakeBuf() == (ByteString)MakeBuf());
                }

                public static BigInteger CheckFinallyClobber(bool earlyReturn)
                {
                    object v = 42;
                    try
                    {
                        if (earlyReturn)
                            return 1;
                    }
                    finally
                    {
                        v = "A";
                    }
                    return (BigInteger)v;
                }

                public static BigInteger CheckTryCatchArgClobber(object v)
                {
                    v = 42;
                    try
                    {
                        v = "A";
                        throw new Exception("boom");
                    }
                    catch (Exception)
                    {
                        return (BigInteger)v;
                    }
                }

                public static bool CheckStorageGetNull()
                {
                    ByteString? val = Storage.Get(Storage.CurrentContext, "missing-key");
                    return val is null;
                }

                public static int CheckNestedThrowingFinally()
                {
                    try
                    {
                    }
                    finally
                    {
                        try
                        {
                        }
                        finally
                        {
                            throw new Exception("inner-boom");
                        }
                    }
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        options.VerifyIr = true;
        options.OptimizeIr = true;

        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        Assert.AreEqual(0, context.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<SoundnessProxy>(nef, manifest);

        Assert.IsTrue(contract.CheckByteArrayConvert());
        Assert.AreEqual(new BigInteger(65), contract.CheckFinallyClobber(false));
        Assert.AreEqual(new BigInteger(1), contract.CheckFinallyClobber(true));
        Assert.AreEqual(new BigInteger(65), contract.CheckTryCatchArgClobber(0));
        Assert.IsTrue(contract.CheckStorageGetNull());
    }

    [TestMethod]
    public void IrOptimizerDoesNotMutateInputModuleAndPreservesRelationalFaults()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public class ImmutabilityContract : SmartContract
            {
                private static int Helper(int x)
                {
                    int unused = 99;
                    _ = unused;
                    return x + (1 + 2);
                }

                public static int Main(int x) => Helper(x);
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule original = context.CreateIrModule();
        IrFunction origHelper = original.Functions.Single(static f => f.Name.Contains(".Helper(", StringComparison.Ordinal));
        IrFunction origMain = original.Functions.Single(static f => f.AbiName == "main");

        (IrModule optimized, IrOptimizationReport report) = original.Optimize();
        Assert.IsTrue(report.HasChanges);
        Assert.IsTrue(original.BuildCallGraph().IsReachable(origHelper),
            "Optimizing an IrModule must not mutate TargetFunction references on the original module.");
        IrInstruction origCall = origMain.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => IrOpStackEffect.IsDirectCall(i.OpCode));
        Assert.AreSame(origHelper, origCall.TargetFunction);
        Assert.AreEqual(0, optimized.VerifyStack().Count);

        // Identical-target relational branch on Unknown (potentially Null) operands must NOT be rewritten to DROP; DROP; JMP_L.
        var bb0 = new IrBasicBlock(0, 0, 3,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new IrInstruction(1, 3, OpCode.LDARG0),
            new IrInstruction(2, 4, OpCode.LDARG1),
            new IrInstruction(3, 5, OpCode.JMPLT, branchTargetOffset: 7),
        ], isEntryBlock: true);
        var bb1 = new IrBasicBlock(1, 7, 7, [new IrInstruction(4, 7, OpCode.RET)]);
        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalTrue));
        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        var relFn = new IrFunction("RelFault(Any,Any)", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, false, ContractParameterType.Void, [bb0, bb1]);

        (IrFunction relOpt, _) = IrOptimizer.OptimizeFunction(relFn);
        Assert.IsTrue(
            relOpt.BasicBlocks.SelectMany(static b => b.Instructions).Any(static i => i.OpCode is OpCode.JMPLT or OpCode.JMPLT_L),
            "Identical-target relational branch on untyped operands must preserve NeoVM GetInteger() fault semantics.");
    }

    [TestMethod]
    public void DataFlowAssignsUniquePhiIdsConvergesOnSequentialDiamondsAndGuardsOverflow()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public class DiamondContract : SmartContract
            {
                public static int Chain(bool a, bool b, int x)
                {
                    int r = a ? (x + 1) : (x + 2);
                    if (a) r += 1; else r += 2;
                    if (b) r += 3; else r += 4;
                    if (a) r += 5; else r += 6;
                    if (b) r += 7; else r += 8;
                    if (a) r += 9; else r += 10;
                    if (b) r += 11; else r += 12;
                    if (a) r += 13; else r += 14;
                    if (b) r += 15; else r += 16;
                    if (a) r += 17; else r += 18;
                    if (b) r += 19; else r += 20;
                    return r;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrFunction fn = context.CreateIrModule().Functions.Single(static f => f.AbiName == "chain");
        IrFunctionDataFlow flow = fn.AnalyzeDataFlow();

        HashSet<int> phiIds = [];
        foreach (IrBasicBlock block in fn.BasicBlocks)
        {
            var phis = flow.GetBlockPhis(block.Id);
            if (block.PredecessorBlockIds.Count <= 1)
                Assert.AreEqual(0, phis.Count, $"Single-predecessor block bb{block.Id} must not receive spurious phis.");
            foreach (IrBlockStackPhi phi in phis)
                Assert.IsTrue(phiIds.Add(phi.Value.Id), $"Duplicate phi value id %v{phi.Value.Id}.");
        }
        Assert.IsGreaterThanOrEqualTo(1, phiIds.Count);

        foreach (IrBasicBlock block in fn.BasicBlocks)
        {
            foreach (IrInstruction ins in block.Instructions)
            {
                foreach (IrStackValue produced in flow.GetProducedValues(ins))
                {
                    if (produced.DefiningInstructionIndex == ins.Index)
                        Assert.IsFalse(phiIds.Contains(produced.Id), $"Instruction value %v{produced.Id} collided with a phi value id.");
                }
            }
        }

        // 32-byte NeoVM integer overflow must not propagate a 33-byte constant in IrDataFlow.
        BigInteger maxNeoInt = (BigInteger.One << 255) - 1;
        byte[] maxBytes = new byte[32];
        maxNeoInt.TryWriteBytes(maxBytes, out _, isUnsigned: false, isBigEndian: false);
        var overflowBlock = new IrBasicBlock(0, 0, 35,
        [
            new IrInstruction(0, 0, OpCode.PUSHINT256, maxBytes),
            new IrInstruction(1, 33, OpCode.INC),
            new IrInstruction(2, 34, OpCode.RET),
        ], isEntryBlock: true);
        var overflowFn = new IrFunction("Overflow()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [overflowBlock]);
        IrFunctionDataFlow overflowFlow = overflowFn.AnalyzeDataFlow();
        var incProduced = overflowFlow.GetProducedValues(overflowBlock.Instructions[1]);
        Assert.AreEqual(1, incProduced.Count);
        Assert.IsNull(incProduced[0].IntConstant, "Overflowing 32-byte INC must not fold to a 33-byte constant.");
    }

    [TestMethod]
    public void CallGraphDetectsIndirectRecursionThroughVirtualAndDelegateCalls()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public class VirtualBase
            {
                public virtual int Walk(int n) => n <= 0 ? 0 : Walk(n - 1);
            }

            public class IndirectRecContract : SmartContract
            {
                private static Func<int, int> s_rec = RecDelegate;
                private static int RecDelegate(int n) => n <= 0 ? 0 : s_rec(n - 1);

                public static int Entry(int n)
                {
                    VirtualBase b = new VirtualBase();
                    return b.Walk(n) + s_rec(n);
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        IrCallGraph graph = module.BuildCallGraph();
        IrFunction walkFn = module.Functions.Single(static f => f.Name.Contains("VirtualBase.Walk(", StringComparison.Ordinal));
        IrFunction recDelegateFn = module.Functions.Single(static f => f.Name.Contains(".RecDelegate(", StringComparison.Ordinal));

        Assert.IsTrue(graph.IsRecursive(walkFn), "Virtual self-recursion via CALLA should be reported as recursive.");
        Assert.IsTrue(graph.IsRecursive(recDelegateFn), "Delegate self-recursion via CALLA should be reported as recursive.");
        CollectionAssert.Contains(graph.CallersOf(walkFn).ToArray(), walkFn);
        CollectionAssert.Contains(graph.CallersOf(recDelegateFn).ToArray(), recDelegateFn);
    }

    [TestMethod]
    public void IrOptimizerPreservesSameNamedLocalDebugSlotsAndSafeValidationConsistency()
    {
        var debugOptions = TestHelper.CreateDefaultOptions();
        debugOptions.Debug = CompilationOptions.DebugType.Extended;
        debugOptions.Optimize = CompilationOptions.OptimizationType.None;
        debugOptions.VerifyIr = true;
        debugOptions.OptimizeIr = true;
        var debugContext = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public class SameNameLocalsContract : SmartContract
            {
                public static int Compute(int seed)
                {
                    {
                        int x = 100;
                        _ = x;
                    }
                    {
                        int x = seed + 7;
                        return x * 2;
                    }
                }
            }
            """, debugOptions);
        Assert.IsTrue(debugContext.Success, string.Join(Environment.NewLine, debugContext.Diagnostics));
        var (_, _, debugInfo) = debugContext.CreateResults();
        Assert.IsNotNull(debugInfo["methods"]);

        const string UnsafeInDeadBranch = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;

            public class SafeConsistencyContract : SmartContract
            {
                private static void WriteHelper() => Storage.Put(Storage.CurrentContext, "k", "v");

                [Safe]
                public static int BadSafe()
                {
                    if (false)
                        WriteHelper();
                    return 1;
                }
            }
            """;

        var offOptions = TestHelper.CreateDefaultOptions();
        offOptions.OptimizeIr = false;
        var onOptions = TestHelper.CreateDefaultOptions();
        onOptions.OptimizeIr = true;

        var offCtx = TestHelper.CompileSingleContract(UnsafeInDeadBranch, offOptions);
        var onCtx = TestHelper.CompileSingleContract(UnsafeInDeadBranch, onOptions);
        Assert.AreEqual(offCtx.Success, onCtx.Success);
        CollectionAssert.AreEqual(
            offCtx.Diagnostics.Select(static d => d.Id).ToArray(),
            onCtx.Diagnostics.Select(static d => d.Id).ToArray());
    }

    [TestMethod]
    public void StackVerifierClearsDynamicPermutationConstantsAndDetectsEdgeCases()
    {
        // 1. Non-constant ROLL/REVERSEN must wipe stale stack constants (no false-positive PACK underflow).
        var rollPackBlock = new IrBasicBlock(0, 0, 10,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH5),
            new IrInstruction(3, 5, OpCode.LDARG0),
            new IrInstruction(4, 6, OpCode.ROLL),
            new IrInstruction(5, 7, OpCode.PACK),
            new IrInstruction(6, 8, OpCode.RET),
        ], isEntryBlock: true);
        var rollPackFn = new IrFunction("Valid.DynamicRollPack(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Array, [rollPackBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(rollPackFn).Count);

        var revPackBlock = new IrBasicBlock(0, 0, 10,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH5),
            new IrInstruction(3, 5, OpCode.LDARG0),
            new IrInstruction(4, 6, OpCode.REVERSEN),
            new IrInstruction(5, 7, OpCode.PACK),
            new IrInstruction(6, 8, OpCode.RET),
        ], isEntryBlock: true);
        var revPackFn = new IrFunction("Valid.DynamicReverseNPack(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Array, [revPackBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(revPackFn).Count);

        // 2. Unbalanced ENDTRY without enclosing TRY reports a diagnostic.
        var badEndTryBlock = new IrBasicBlock(0, 0, 2,
        [
            new IrInstruction(0, 0, OpCode.ENDTRY, branchTargetOffset: 2),
        ], isEntryBlock: true);
        var badEndTryTarget = new IrBasicBlock(1, 2, 2, [new IrInstruction(1, 2, OpCode.RET)]);
        badEndTryBlock.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.EndTryResume));
        var badEndTryFn = new IrFunction("Broken.UnbalancedEndTry()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badEndTryBlock, badEndTryTarget]);
        Assert.IsTrue(IrStackVerifier.Verify(badEndTryFn).Any(static d => d.Message.Contains("empty exception-handler stack", StringComparison.Ordinal)));

        // 3. Proven excess depth under IsLowerBound (AtLeast(2) at void RET expecting 0) reports a diagnostic.
        var excessBlock = new IrBasicBlock(0, 0, 4,
        [
            new IrInstruction(0, 0, OpCode.PUSH1),
            new IrInstruction(1, 1, OpCode.PUSH2),
            new IrInstruction(2, 2, OpCode.UNPACK),
            new IrInstruction(3, 3, OpCode.RET),
        ], isEntryBlock: true);
        var excessFn = new IrFunction("Broken.LowerBoundExcess()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [excessBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(excessFn).Any(static d => d.OpCode == OpCode.RET && d.Message.Contains("at least 2", StringComparison.Ordinal)));

        // 4. Negative count/index on PACK/PACKSTRUCT/PACKMAP/PICK/ROLL/XDROP/REVERSEN
        OpCode[] countOps = [OpCode.PACK, OpCode.PACKSTRUCT, OpCode.PACKMAP, OpCode.PICK, OpCode.ROLL, OpCode.XDROP, OpCode.REVERSEN];
        foreach (OpCode countOp in countOps)
        {
            var negBlock = new IrBasicBlock(0, 0, 2,
            [
                new IrInstruction(0, 0, OpCode.PUSHM1),
                new IrInstruction(1, 1, countOp),
                new IrInstruction(2, 2, OpCode.RET),
            ], isEntryBlock: true);
            var negFunc = new IrFunction($"Broken.Neg_{countOp}()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [negBlock]);
            var negDiags = IrStackVerifier.Verify(negFunc);
            Assert.IsTrue(negDiags.Any(d => d.OpCode == countOp && d.Message.Contains("Invalid", StringComparison.Ordinal)),
                $"Expected invalid count/index diagnostic for {countOp}: {string.Join(Environment.NewLine, negDiags)}");
        }

        // 5. Non-constant ROLL on depth 1 must report underflow (requires at least 2 items)
        var rollBlock = new IrBasicBlock(0, 0, 5,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.LDARG0),
            new IrInstruction(2, 4, OpCode.ROLL),
            new IrInstruction(3, 5, OpCode.RET),
        ], isEntryBlock: true);
        var rollFunc = new IrFunction("Broken.RollUnderflow(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, false, ContractParameterType.Void, [rollBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(rollFunc).Any(static d => d.OpCode == OpCode.ROLL && d.Message.Contains("underflow", StringComparison.Ordinal)));

        // 6. Out-of-range TargetBlockId produces a diagnostic instead of KeyNotFoundException
        var badEdgeBlock = new IrBasicBlock(0, 0, 0, [new IrInstruction(0, 0, OpCode.JMP, branchTargetOffset: 99)], isEntryBlock: true);
        badEdgeBlock.AddEdge(new IrControlFlowEdge(999, IrEdgeKind.UnconditionalBranch));
        var badEdgeFunc = new IrFunction("Broken.MissingTarget()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badEdgeBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(badEdgeFunc).Any(static d => d.Message.Contains("missing block bb999", StringComparison.Ordinal)));

        // 7. Exact stack primitives, dynamic PACK/CALLA lower bounds, duplicate block rejection, wide slots, and NC5002 help link
        var validBlock = new IrBasicBlock(0, 0, 12,
        [
            new IrInstruction(0, 0, OpCode.PUSH1),
            new IrInstruction(1, 1, OpCode.PUSH2),
            new IrInstruction(2, 2, OpCode.PUSH1),
            new IrInstruction(3, 3, OpCode.PICK),
            new IrInstruction(4, 4, OpCode.PUSH1),
            new IrInstruction(5, 5, OpCode.ROLL),
            new IrInstruction(6, 6, OpCode.PUSH2),
            new IrInstruction(7, 7, OpCode.REVERSEN),
            new IrInstruction(8, 8, OpCode.PUSH0),
            new IrInstruction(9, 9, OpCode.XDROP),
            new IrInstruction(10, 10, OpCode.CLEAR),
            new IrInstruction(11, 11, OpCode.RET),
        ], isEntryBlock: true);
        var validFunc = new IrFunction("Valid.StackPrimitives()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [validBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(validFunc).Count);
        StringAssert.Contains(IrPrinter.Print(validFunc), "func @Valid.StackPrimitives()");

        var dynBlock = new IrBasicBlock(0, 0, 8,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH2),
            new IrInstruction(3, 5, OpCode.LDARG0),
            new IrInstruction(4, 6, OpCode.PACK),
            new IrInstruction(5, 7, OpCode.CALLA),
            new IrInstruction(6, 8, OpCode.RET),
        ], isEntryBlock: true);
        var dynFunc = new IrFunction("Dynamic.LowerBounds(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, false, ContractParameterType.Void, [dynBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(dynFunc).Count);

        var missingSigBlock = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, OpCode.SYSCALL), new IrInstruction(1, 1, OpCode.RET)], isEntryBlock: true);
        var missingSigFunc = new IrFunction("Broken.MissingSig()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [missingSigBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(missingSigFunc).Any(static d => d.Message.Contains("Missing call signature", StringComparison.Ordinal)));

        Assert.ThrowsExactly<ArgumentException>(() => new IrFunction(
            "Broken.DupBlocks()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void,
            [
                new IrBasicBlock(0, 0, 0, [new IrInstruction(0, 0, OpCode.RET)], isEntryBlock: true),
                new IrBasicBlock(0, 1, 1, [new IrInstruction(1, 1, OpCode.RET)]),
            ]));

        var wideSlotBlock = new IrBasicBlock(0, 0, 70,
        [
            new IrInstruction(0, 0, OpCode.INITSSLOT, new byte[] { 8 }),
            new IrInstruction(1, 2, OpCode.INITSLOT, new byte[] { 1, 8 }),
            new IrInstruction(2, 5, OpCode.PUSHINT16, BitConverter.GetBytes((short)12)),
            new IrInstruction(3, 8, OpCode.STARG0),
            new IrInstruction(4, 9, OpCode.LDARG, new byte[] { 7 }),
            new IrInstruction(5, 11, OpCode.STARG, new byte[] { 7 }),
            new IrInstruction(6, 13, OpCode.LDSFLD, new byte[] { 7 }),
            new IrInstruction(7, 15, OpCode.STSFLD, new byte[] { 7 }),
            new IrInstruction(8, 17, OpCode.PUSHINT128, new byte[16]),
            new IrInstruction(9, 34, OpCode.PUSHINT256, new byte[32]),
            new IrInstruction(10, 67, OpCode.PUSH1),
            new IrInstruction(11, 68, OpCode.PACKMAP),
            new IrInstruction(12, 69, OpCode.DROP),
            new IrInstruction(13, 70, OpCode.RET),
        ], isEntryBlock: true);
        var wideSlotFunc = new IrFunction("Valid.WideSlotsAndPackMap()", IrFunctionKind.Ordinary, 0, true, 1, 8, 8, false, ContractParameterType.Void, [wideSlotBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(wideSlotFunc, staticSlotCount: 8).Count);
        StringAssert.Contains(IrPrinter.Print(wideSlotFunc), "static[7]");

        var unknownOpBlock = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, (OpCode)0xFF), new IrInstruction(1, 1, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("Broken.UnknownOp()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [unknownOpBlock]))
            .Any(static d => d.Message.Contains("Unrecognized NeoVM opcode", StringComparison.Ordinal)));

        StringAssert.EndsWith(CompilationException.GetHelpLinkUri(DiagnosticId.IrVerificationFailed), "docs/diagnostics/catalog.md#nc5002");
    }

    [TestMethod]
    public void FromRoslynTypeDistinguishesMetadataStructsReadOnlySpanAndNativeInts()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Native;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public struct LocalPair
            {
                public int A;
                public int B;
            }

            [ContractPermission(Permission.Any, "declaredOnly")]
            public class MetadataStructAndTokenContract : SmartContract
            {
                private static int s_base = 10;

                private static ContractManifest EmptyManifest() => default;
                private static ReadOnlySpan<byte> LongSpan() => "012345678901234567890123456789012"u8;
                private static nint NativeSigned(int x) => (nint)(x + s_base);
                private static nuint NativeUnsigned(uint x) => (nuint)x;
                private static LocalPair MakePair(int x) => new LocalPair { A = x, B = x + 1 };

                // Dead helper calling ContractManagement.Destroy: token and derived permission must be pruned by --optimize-ir.
                private static void DeadDestroy() => ContractManagement.Destroy();

                public static bool CheckDefaultMetadataStructIsNull()
                {
                    object boxed = EmptyManifest();
                    return boxed is null;
                }

                public static int CheckNativeIntAndLocalStruct(int x)
                {
                    nint s = NativeSigned(x);
                    nuint u = NativeUnsigned((uint)x);
                    LocalPair p = MakePair((int)s);
                    ReadOnlySpan<byte> span = LongSpan();
                    return p.A + p.B + (int)u + span.Length;
                }

                public static BigInteger LiveBalance(UInt160 account) => GAS.BalanceOf(account);
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        options.VerifyIr = true;
        options.OptimizeIr = true;

        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        Assert.AreEqual(0, module.VerifyStack().Count);

        // Verify sound ReturnValueKind classification on direct calls in the IR.
        IrFunction checkStructFn = module.Functions.Single(static f => f.AbiName == "checkNativeIntAndLocalStruct");
        IrInstruction callNativeSigned = checkStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".NativeSigned(", StringComparison.Ordinal) == true);
        IrInstruction callNativeUnsigned = checkStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".NativeUnsigned(", StringComparison.Ordinal) == true);
        IrInstruction callLongSpan = checkStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".LongSpan(", StringComparison.Ordinal) == true);
        IrInstruction callMakePair = checkStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".MakePair(", StringComparison.Ordinal) == true);

        Assert.AreEqual(IrValueKind.Integer, callNativeSigned.CallSignature!.Value.ReturnValueKind);
        Assert.AreEqual(IrValueKind.Integer, callNativeUnsigned.CallSignature!.Value.ReturnValueKind);
        Assert.AreEqual(IrValueKind.Unknown, callLongSpan.CallSignature!.Value.ReturnValueKind);
        Assert.AreEqual(IrValueKind.Struct, callMakePair.CallSignature!.Value.ReturnValueKind);

        IrFunction checkManifestFn = module.Functions.Single(static f => f.AbiName == "checkDefaultMetadataStructIsNull");
        IrInstruction callEmptyManifest = checkManifestFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".EmptyManifest(", StringComparison.Ordinal) == true);
        Assert.AreEqual(IrValueKind.Unknown, callEmptyManifest.CallSignature!.Value.ReturnValueKind);
        IrFunctionDataFlow manifestFlow = checkManifestFn.AnalyzeDataFlow();
        Assert.AreEqual(IrValueKind.Unknown, manifestFlow.GetProducedValues(callEmptyManifest)[0].Kind,
            "Framework struct return must remain Unknown in DataFlow so ISNULL cannot constant-fold to false.");

        // Standalone OptimizeFunction on a static-field-reading function must preserve optimizations without static-slot false rollback.
        IrFunction nativeSignedFn = module.Functions.Single(static f => f.Name.Contains(".NativeSigned(", StringComparison.Ordinal));
        (IrFunction standaloneOpt, _) = IrOptimizer.OptimizeFunction(nativeSignedFn);
        Assert.AreEqual(0, IrStackVerifier.Verify(standaloneOpt, module.StaticSlotCount).Count);

        // DeadDestroy's ContractManagement.destroy token and derived permission must be removed,
        // while GAS.balanceOf token and declared [ContractPermission] remain intact.
        var (nef, manifest, _) = context.CreateResults();
        Assert.IsFalse(nef.Tokens.Any(static t => t.Method == "destroy"), "Dead helper MethodToken should be pruned under --optimize-ir.");
        Assert.IsTrue(nef.Tokens.Any(static t => t.Method == "balanceOf"), "Live helper MethodToken must remain after compaction.");
        Assert.IsFalse(manifest.Permissions.Any(static p => p.Methods.Contains("destroy")), "Derived permission for pruned token should be removed.");
        Assert.IsTrue(manifest.Permissions.Any(static p => p.Methods.Contains("declaredOnly")), "Declared [ContractPermission] must be preserved.");
        Assert.IsTrue(manifest.Permissions.Any(static p => p.Methods.Contains("balanceOf")), "Live token permission must be preserved.");

        var engine = new TestEngine(true);
        var contract = engine.Deploy<MetadataStructProxy>(nef, manifest);
        Assert.IsNotNull(contract.CheckDefaultMetadataStructIsNull());
        // s = 3 + 10 = 13, u = 3, p = (13, 14), span.Length = 33 -> 13 + 14 + 3 + 33 = 63
        Assert.AreEqual(new BigInteger(63), contract.CheckNativeIntAndLocalStruct(3));
    }

    [TestMethod]
    public void IrTypesOpStackEffectDataFlowVerifierAndOptimizerBroadCoverage()
    {
        // 1. IrValueKindExtensions & IrStackValue helpers
        foreach (ContractParameterType cpt in new[]
        {
            ContractParameterType.Boolean, ContractParameterType.Integer, ContractParameterType.ByteArray,
            ContractParameterType.String, ContractParameterType.Hash160, ContractParameterType.Hash256,
            ContractParameterType.PublicKey, ContractParameterType.Signature, ContractParameterType.Array,
            ContractParameterType.Map, ContractParameterType.InteropInterface, ContractParameterType.Any
        })
        {
            _ = IrValueKindExtensions.FromContractParameterType(cpt);
        }
        foreach (StackItemType sit in new[]
        {
            StackItemType.Boolean, StackItemType.Integer, StackItemType.ByteString, StackItemType.Buffer,
            StackItemType.Array, StackItemType.Struct, StackItemType.Map, StackItemType.Pointer,
            StackItemType.InteropInterface, StackItemType.Any
        })
        {
            _ = IrValueKindExtensions.FromStackItemType(sit);
        }
        Assert.AreEqual(IrValueKind.Unknown, IrValueKindExtensions.FromRoslynType(null));
        Assert.IsTrue(new IrStackValue(1, IrValueKind.Null).TryGetTruthiness(out bool nullTruth) && !nullTruth);
        Assert.IsTrue(new IrStackValue(2, IrValueKind.Integer, IntConstant: 7).TryGetTruthiness(out bool intTruth) && intTruth);
        Assert.IsTrue(new IrStackValue(3, IrValueKind.Boolean, BoolConstant: true).TryGetTruthiness(out bool boolTruth) && boolTruth);
        Assert.IsFalse(new IrStackValue(4, IrValueKind.Unknown).TryGetTruthiness(out _));
        StringAssert.Contains(new IrStackValue(5, IrValueKind.Boolean, BoolConstant: false).ToString(), "(false)");
        StringAssert.Contains(new IrStackValue(6, IrValueKind.Integer, IntConstant: 42).ToString(), "(42)");

        // 2. IrOpStackEffect push integer widths, branch inversions, and slot encodings
        BigInteger[] sampleInts =
        [
            -1, 0, 5, 16, 100, -100, 1000, -1000, 100_000, -100_000,
            1L << 40, -(1L << 40), BigInteger.One << 100, -(BigInteger.One << 100),
            BigInteger.One << 200, -(BigInteger.One << 200)
        ];
        foreach (BigInteger sample in sampleInts)
        {
            Assert.IsTrue(IrOpStackEffect.TryEncodePushInteger(sample, out OpCode pushOp, out ReadOnlyMemory<byte> operand));
            Assert.IsTrue(IrOpStackEffect.TryDecodePushInteger(pushOp, operand.Span, out BigInteger decoded));
            Assert.AreEqual(sample, decoded);
        }
        Assert.IsFalse(IrOpStackEffect.TryEncodePushInteger(BigInteger.One << 260, out _, out _));

        foreach (OpCode branchOp in new[]
        {
            OpCode.JMPIF, OpCode.JMPIF_L, OpCode.JMPIFNOT, OpCode.JMPIFNOT_L,
            OpCode.JMPEQ, OpCode.JMPEQ_L, OpCode.JMPNE, OpCode.JMPNE_L,
            OpCode.JMPGT, OpCode.JMPGT_L, OpCode.JMPGE, OpCode.JMPGE_L,
            OpCode.JMPLT, OpCode.JMPLT_L, OpCode.JMPLE, OpCode.JMPLE_L
        })
        {
            Assert.IsTrue(IrOpStackEffect.TryInvertConditionalBranch(branchOp, out OpCode inv));
            Assert.IsTrue(IrOpStackEffect.TryInvertConditionalBranch(inv, out OpCode back));
            Assert.AreEqual(branchOp, back);
        }
        Assert.IsFalse(IrOpStackEffect.TryInvertConditionalBranch(OpCode.JMP, out _));

        foreach (IrSlotKind kind in new[] { IrSlotKind.Local, IrSlotKind.Argument, IrSlotKind.Static })
        {
            foreach (bool isStore in new[] { false, true })
            {
                foreach (byte slot in new byte[] { 0, 6, 9 })
                {
                    (OpCode slotOp, ReadOnlyMemory<byte> slotOperand) = IrOpStackEffect.EncodeSlotAccess(kind, isStore, slot);
                    Assert.IsTrue(IrOpStackEffect.TryDecodeSlotAccess(slotOp, slotOperand.Span, out var dk, out bool ds, out int di));
                    Assert.AreEqual(kind, dk);
                    Assert.AreEqual(isStore, ds);
                    Assert.AreEqual(slot, di);
                }
            }
        }
        foreach (OpCode staticOp in new[] { OpCode.MEMCPY, OpCode.SETITEM, OpCode.SUBSTR, OpCode.REVERSEITEMS, OpCode.CLEAR })
            Assert.IsTrue(IrOpStackEffect.TryGetStaticEffect(staticOp, out _));

        // 3. IrDataFlow full stack permutation, arithmetic, comparison, buffer, and dynamic clear coverage
        var dfBlock = new IrBasicBlock(0, 0, 80,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 2, 0 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH2),
            new IrInstruction(3, 5, OpCode.PUSH3),
            new IrInstruction(4, 6, OpCode.PUSH4),
            new IrInstruction(5, 7, OpCode.OVER),
            new IrInstruction(6, 8, OpCode.SWAP),
            new IrInstruction(7, 9, OpCode.TUCK),
            new IrInstruction(8, 10, OpCode.NIP),
            new IrInstruction(9, 11, OpCode.ROT),
            new IrInstruction(10, 12, OpCode.REVERSE3),
            new IrInstruction(11, 13, OpCode.REVERSE4),
            new IrInstruction(12, 14, OpCode.PUSH0),
            new IrInstruction(13, 15, OpCode.PICK),
            new IrInstruction(14, 16, OpCode.INC),
            new IrInstruction(15, 17, OpCode.DEC),
            new IrInstruction(16, 18, OpCode.NEGATE),
            new IrInstruction(17, 19, OpCode.ABS),
            new IrInstruction(18, 20, OpCode.SIGN),
            new IrInstruction(19, 21, OpCode.INVERT),
            new IrInstruction(20, 22, OpCode.PUSH5),
            new IrInstruction(21, 23, OpCode.SUB),
            new IrInstruction(22, 24, OpCode.PUSH2),
            new IrInstruction(23, 25, OpCode.MUL),
            new IrInstruction(24, 26, OpCode.PUSH3),
            new IrInstruction(25, 27, OpCode.AND),
            new IrInstruction(26, 28, OpCode.PUSH1),
            new IrInstruction(27, 29, OpCode.OR),
            new IrInstruction(28, 30, OpCode.PUSH1),
            new IrInstruction(29, 31, OpCode.XOR),
            new IrInstruction(30, 32, OpCode.NZ),
            new IrInstruction(31, 33, OpCode.NOT),
            new IrInstruction(32, 34, OpCode.PUSHT),
            new IrInstruction(33, 35, OpCode.BOOLAND),
            new IrInstruction(34, 36, OpCode.PUSHF),
            new IrInstruction(35, 37, OpCode.BOOLOR),
            new IrInstruction(36, 38, OpCode.DROP),
            new IrInstruction(37, 39, OpCode.PUSH1),
            new IrInstruction(38, 40, OpCode.NEWBUFFER),
            new IrInstruction(39, 41, OpCode.PUSH1),
            new IrInstruction(40, 42, OpCode.NEWBUFFER),
            new IrInstruction(41, 43, OpCode.CAT),
            new IrInstruction(42, 44, OpCode.ISNULL),
            new IrInstruction(43, 45, OpCode.DROP),
            new IrInstruction(44, 46, OpCode.NEWSTRUCT0),
            new IrInstruction(45, 47, OpCode.NEWMAP),
            new IrInstruction(46, 48, OpCode.NEWARRAY0),
            new IrInstruction(47, 49, OpCode.PUSHNULL),
            new IrInstruction(48, 50, OpCode.ISNULL),
            new IrInstruction(49, 51, OpCode.CLEAR),
            new IrInstruction(50, 52, OpCode.RET),
        ], isEntryBlock: true);
        var dfFunc = new IrFunction("Coverage.DataFlow()", IrFunctionKind.Ordinary, 0, true, 2, 0, 0, false, ContractParameterType.Void, [dfBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(dfFunc).Count);
        IrFunctionDataFlow df = dfFunc.AnalyzeDataFlow();
        Assert.IsTrue(df.GetProducedValues(dfBlock.Instructions[48])[0].BoolConstant == true);
        Assert.IsTrue(df.GetProducedValues(dfBlock.Instructions[42])[0].BoolConstant == false);

        // 4. IrOptimizer peephole & CFG coverage: SWAP;SWAP, DUP;DROP, OVER;DROP, STLOC;LDLOC, unary/binary folding,
        //    identical-target proven-Boolean JMPIF & proven-Integer JMPLT, trampoline threading, all-NOP block, hot slot >= 7.
        var optB0 = new IrBasicBlock(0, 0, 50,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 8, 0 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH2),
            new IrInstruction(3, 5, OpCode.SWAP),
            new IrInstruction(4, 6, OpCode.SWAP),
            new IrInstruction(5, 7, OpCode.DUP),
            new IrInstruction(6, 8, OpCode.DROP),
            new IrInstruction(7, 9, OpCode.OVER),
            new IrInstruction(8, 10, OpCode.DROP),
            new IrInstruction(9, 11, OpCode.SUB),
            new IrInstruction(10, 12, OpCode.ABS),
            new IrInstruction(11, 13, OpCode.NEGATE),
            new IrInstruction(12, 14, OpCode.SIGN),
            new IrInstruction(13, 15, OpCode.INVERT),
            new IrInstruction(14, 16, OpCode.INC),
            new IrInstruction(15, 17, OpCode.DEC),
            new IrInstruction(16, 18, OpCode.NZ),
            new IrInstruction(17, 19, OpCode.NOT),
            new IrInstruction(18, 20, OpCode.STLOC, new byte[] { 7 }),
            new IrInstruction(19, 22, OpCode.LDLOC, new byte[] { 7 }),
            new IrInstruction(20, 24, OpCode.LDLOC, new byte[] { 7 }),
            new IrInstruction(21, 26, OpCode.DROP),
            new IrInstruction(22, 27, OpCode.JMPIF, branchTargetOffset: 30),
        ], isEntryBlock: true);
        var optB1 = new IrBasicBlock(1, 30, 31,
        [
            new IrInstruction(23, 30, OpCode.NOP),
            new IrInstruction(24, 31, OpCode.NOP),
        ]);
        var optB2 = new IrBasicBlock(2, 32, 34,
        [
            new IrInstruction(25, 32, OpCode.PUSH1),
            new IrInstruction(26, 33, OpCode.PUSH2),
            new IrInstruction(27, 34, OpCode.JMPLT, branchTargetOffset: 40),
        ]);
        var optB3Tramp = new IrBasicBlock(3, 36, 36, [new IrInstruction(28, 36, OpCode.JMP, branchTargetOffset: 40)]);
        var optB4End = new IrBasicBlock(4, 40, 41, [new IrInstruction(29, 40, OpCode.LDLOC, new byte[] { 7 }), new IrInstruction(30, 42, OpCode.RET)]);
        optB0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalTrue));
        optB0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        optB1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));
        optB2.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.ConditionalTrue));
        optB2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalFalse));
        optB3Tramp.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.UnconditionalBranch));

        var optFunc = new IrFunction("Coverage.Optimizer()", IrFunctionKind.Ordinary, 0, true, 8, 0, 0, true, ContractParameterType.Boolean, [optB0, optB1, optB2, optB3Tramp, optB4End]);
        Assert.AreEqual(0, IrStackVerifier.Verify(optFunc).Count);
        (IrFunction optResult, IrOptimizationReport optReport) = IrOptimizer.OptimizeFunction(optFunc);
        Assert.IsTrue(optReport.HasChanges);
        Assert.IsLessThan(8, optResult.LocalSlotCount);
        Assert.AreEqual(0, IrStackVerifier.Verify(optResult).Count);

        // 5. IrStackVerifier permutation/arithmetic underflows & ActiveFinallyIds mismatch
        foreach (OpCode uOp in new[] { OpCode.TUCK, OpCode.NIP, OpCode.ROT, OpCode.REVERSE3, OpCode.REVERSE4, OpCode.INC, OpCode.DEC, OpCode.NEGATE, OpCode.ADD, OpCode.SUB, OpCode.PICK })
        {
            var ub = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, uOp), new IrInstruction(1, 1, OpCode.RET)], isEntryBlock: true);
            var uf = new IrFunction($"Broken.U_{uOp}()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [ub]);
            Assert.IsTrue(IrStackVerifier.Verify(uf).Any(d => d.OpCode == uOp && d.Message.Contains("underflow", StringComparison.Ordinal)));
        }

        // ActiveFinallyIds mismatch at join block
        var fJoin0 = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, OpCode.PUSHT), new IrInstruction(1, 1, OpCode.JMPIF, branchTargetOffset: 5)], isEntryBlock: true);
        var fJoin1 = new IrBasicBlock(1, 3, 3, [new IrInstruction(2, 3, OpCode.TRY, branchTargetOffset: null, secondaryBranchTargetOffset: 9)]);
        var fJoin2 = new IrBasicBlock(2, 5, 5, [new IrInstruction(3, 5, OpCode.RET)]);
        var fJoinFin = new IrBasicBlock(3, 9, 9, [new IrInstruction(4, 9, OpCode.ENDFINALLY)]);
        fJoin0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        fJoin0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        fJoin1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));
        fJoin1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.TryFinally));
        var fJoinFunc = new IrFunction("Broken.FinallyStackJoin()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [fJoin0, fJoin1, fJoin2, fJoinFin]);
        Assert.IsTrue(IrStackVerifier.Verify(fJoinFunc).Any(static d => d.Message.Contains("Inconsistent active exception-handler stack", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void CliIrVerifyAndOptimizeFlagsEmitVerifiedIrArtifact()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"neo-ir-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string sourcePath = Path.Combine(tempDir, "CliIrSample.cs");
            File.WriteAllText(sourcePath, """
                using Neo.SmartContract.Framework;

                public class CliIrSample : SmartContract
                {
                    private static int Unused(int v) => v * 7;
                    public static int AddOne(int x) => x + (0 + 1);
                }
                """);

            int exitCode = Program.Main(["--ir", "--verify-ir", "--optimize-ir", "-o", tempDir, sourcePath]);
            Assert.AreEqual(0, exitCode);

            string irPath = Path.Combine(tempDir, "CliIrSample.ir.txt");
            Assert.IsTrue(File.Exists(irPath), $"Expected IR dump at '{irPath}'.");
            string irText = File.ReadAllText(irPath);
            StringAssert.Contains(irText, "module CliIrSample");
            Assert.IsFalse(irText.Contains("Unused(", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void IteratorValueAndCurrentSignersVerifyAndExecuteCleanly(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.ComponentModel;

            public class IteratorAndSignersSample : SmartContract
            {
                [DisplayName("seedAndCount")]
                public static int SeedAndCount()
                {
                    Storage.Put(Storage.CurrentContext, "p:a", 10);
                    Storage.Put(Storage.CurrentContext, "p:b", 20);
                    int sum = 0;
                    foreach (object item in Storage.Find(Storage.CurrentContext, "p:", FindOptions.ValuesOnly))
                    {
                        sum += (int)item;
                    }
                    return sum;
                }

                [DisplayName("signerCount")]
                public static int SignerCount()
                {
                    var signers = Runtime.CurrentSigners();
                    return signers is null ? -1 : signers.Length;
                }
            }
            """;

        CompilationOptions options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.VerifyIr = true;
        options.OptimizeIr = true;

        CompilationContext context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        Assert.AreEqual(0, context.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<IteratorAndSignersProxy>(nef, manifest);
        Assert.AreEqual((BigInteger)30, contract.SeedAndCount());
        Assert.IsTrue(contract.SignerCount() >= 0);
    }

    [TestMethod]
    public void LeafInliningEliminatesCallOverheadRespectsNoInlineAndPreservesArgOrder()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class LeafInlineSample : SmartContract
            {
                private static readonly int BaseOffset = 5;

                private static int GetOffset() => BaseOffset;
                private static int Square(int x) => x * x;
                private static int IgnoreArg(int x) => 42;
                private static int AddTen(int x) => 10 + x;
                private static int SubOrdered(int a, int b) => a - b;
                private static int ReverseSub(int a, int b) => b - a;
                private static int SingleCallerHelper(int x) => (x + 1) * 3 - 2;

                [DisplayName("compute")]
                public static int Compute(int a, int b)
                {
                    return GetOffset()
                        + Square(a)
                        + IgnoreArg(b)
                        + AddTen(a)
                        + SubOrdered(a, b)
                        + ReverseSub(b, a)
                        + SingleCallerHelper(b);
                }
            }
            """;

        CompilationOptions optOptions = TestHelper.CreateDefaultOptions();
        optOptions.Optimize = CompilationOptions.OptimizationType.Basic;
        optOptions.OptimizeIr = true;
        optOptions.VerifyIr = true;

        CompilationOptions noInlineOptions = TestHelper.CreateDefaultOptions();
        noInlineOptions.Optimize = CompilationOptions.OptimizationType.Basic;
        noInlineOptions.OptimizeIr = true;
        noInlineOptions.NoInline = true;
        noInlineOptions.VerifyIr = true;

        CompilationContext optContext = TestHelper.CompileSingleContract(source, optOptions);
        CompilationContext noInlineContext = TestHelper.CompileSingleContract(source, noInlineOptions);

        Assert.IsTrue(optContext.Success, string.Join(Environment.NewLine, optContext.Diagnostics));
        Assert.IsTrue(noInlineContext.Success, string.Join(Environment.NewLine, noInlineContext.Diagnostics));

        Assert.IsTrue(optContext.LastIrOptimizationReport.HasValue);
        Assert.IsGreaterThan(0, optContext.LastIrOptimizationReport.Value.CallsInlined);
        Assert.IsTrue(noInlineContext.LastIrOptimizationReport.HasValue);
        Assert.AreEqual(0, noInlineContext.LastIrOptimizationReport.Value.CallsInlined);

        var (optNef, optManifest, _) = optContext.CreateResults();
        var (noInlineNef, noInlineManifest, _) = noInlineContext.CreateResults();
        Assert.IsLessThan(noInlineNef.Script.Length, optNef.Script.Length);

        var optEngine = new TestEngine(true);
        var optContract = optEngine.Deploy<LeafInlineProxy>(optNef, optManifest);
        var noInlineEngine = new TestEngine(true);
        var noInlineContract = noInlineEngine.Deploy<LeafInlineProxy>(noInlineNef, noInlineManifest);

        foreach (var (a, b) in new[] { (10, 3), (3, 10), (-4, 7), (0, 0) })
        {
            BigInteger? expected = noInlineContract.Compute(a, b);
            long noInlineGas = noInlineEngine.FeeConsumed.Value;
            BigInteger? actual = optContract.Compute(a, b);
            long optGas = optEngine.FeeConsumed.Value;

            Assert.AreEqual(expected, actual, $"Mismatch for ({a}, {b})");
            Assert.IsLessThan(noInlineGas, optGas, $"Expected inlining to save GAS for ({a}, {b})");
        }
    }

    [TestMethod]
    public void InterproceduralSummariesPropagatePrivateHelperTypesAndReturnKindsSoundly()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;

            public class IpaSample : SmartContract
            {
                private static object AlwaysReturnsInt(int a, int b)
                {
                    if (a > b)
                        return a - b;
                    return b - a;
                }

                private static int PrivateFoldable(int x, bool mode, int delta)
                {
                    if (mode)
                        return x + delta;
                    return x - delta;
                }

                private static int DelegateTarget(int x) => x + 1;

                [DisplayName("runIpa")]
                public static int RunIpa(int input)
                {
                    int v1 = (int)AlwaysReturnsInt(input, 7);
                    int v2 = PrivateFoldable(v1, true, 1);
                    int v3 = PrivateFoldable(v2, true, 1);
                    Func<int, int> fn = DelegateTarget;
                    return v3 + fn(input);
                }
            }
            """;

        CompilationOptions baseOptions = TestHelper.CreateDefaultOptions();
        baseOptions.Optimize = CompilationOptions.OptimizationType.Basic;

        CompilationOptions optOptions = TestHelper.CreateDefaultOptions();
        optOptions.Optimize = CompilationOptions.OptimizationType.Basic;
        optOptions.OptimizeIr = true;
        optOptions.VerifyIr = true;

        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOptions);
        CompilationContext optCtx = TestHelper.CompileSingleContract(source, optOptions);
        Assert.IsTrue(baseCtx.Success);
        Assert.IsTrue(optCtx.Success, string.Join(Environment.NewLine, optCtx.Diagnostics));

        // Return-kind refinement must deduce Integer for AlwaysReturnsInt.
        IrFunction alwaysIntFn = baseCtx.CreateIrModule().Functions.Single(static f => f.Name.Contains("AlwaysReturnsInt", StringComparison.Ordinal));
        Assert.AreEqual(IrValueKind.Integer, alwaysIntFn.AnalyzeDataFlow().InferReturnValueKind());

        // Constant boolean arg `mode = true` propagated into PrivateFoldable prunes its dead false branch.
        IrModule optIr = optCtx.CreateIrModule();
        Assert.AreEqual(0, optIr.VerifyStack().Count);
        Assert.IsTrue(optCtx.LastIrOptimizationReport is { HasChanges: true });

        var (baseNef, baseManifest, _) = baseCtx.CreateResults();
        var (optNef, optManifest, _) = optCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);

        var baseEngine = new TestEngine(true);
        var baseContract = baseEngine.Deploy<IpaProxy>(baseNef, baseManifest);
        var optEngine = new TestEngine(true);
        var optContract = optEngine.Deploy<IpaProxy>(optNef, optManifest);

        foreach (int input in new[] { -5, 0, 7, 25 })
        {
            Assert.AreEqual(baseContract.RunIpa(input), optContract.RunIpa(input));
        }
    }

    [TestMethod]
    public void DataFlowDepthNonConstantTypedBranchFusionAndIsTypeFolding()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;

            public class DepthAndFusionSample : SmartContract
            {
                private static int HelperWithTryCatch(bool shouldThrow)
                {
                    int acc = 0;
                    try
                    {
                        acc = 11;
                        if (shouldThrow)
                            throw new Exception("boom");
                    }
                    catch
                    {
                        acc = 29;
                    }
                    return acc;
                }

                // Evaluates 100 + HelperWithTryCatch(...) so the caller stack is non-empty when DEPTH runs.
                [DisplayName("nestedTrySum")]
                public static int NestedTrySum(bool shouldThrow)
                {
                    return 100 + HelperWithTryCatch(shouldThrow);
                }

                // Nullable comparison must NOT fuse LT+JMPIF into JMPLT because Null < 1 is false, not FAULT.
                [DisplayName("nullableLessThan")]
                public static bool NullableLessThan(int? x)
                {
                    return x < 10;
                }

                // Proven integer loop/branch comparison CAN fuse LT+JMPIF into JMPLT safely.
                [DisplayName("sumTo")]
                public static int SumTo(int n)
                {
                    int total = 0;
                    for (int i = 0; i < n; i++)
                    {
                        total += i;
                    }
                    return total;
                }
            }
            """;

        CompilationOptions options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.Basic;
        options.OptimizeIr = true;
        options.VerifyIr = true;

        CompilationContext ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        Assert.AreEqual(0, ctx.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<DepthAndFusionProxy>(nef, manifest);

        Assert.AreEqual((BigInteger)111, contract.NestedTrySum(false));
        Assert.AreEqual((BigInteger)129, contract.NestedTrySum(true));
        Assert.AreEqual(false, contract.NullableLessThan(null));
        Assert.AreEqual(true, contract.NullableLessThan(5));
        Assert.AreEqual(false, contract.NullableLessThan(15));
        Assert.AreEqual((BigInteger)10, contract.SumTo(5));

        // Synthetic IR check: ISTYPE folding, typed LT+JMPIF fusion, PUSHNULL+EQUAL, PUSH0+PACK,
        // DIV/MOD/MIN/MAX folding, DUP+STLOC+DROP, SWAP pure-push reorder, and JMP->RET.
        IrBasicBlock entry = new(0, 0, 100, [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new IrInstruction(1, 3, OpCode.PUSH10),
            new IrInstruction(2, 4, OpCode.PUSH3),
            new IrInstruction(3, 5, OpCode.DIV),             // 3
            new IrInstruction(4, 6, OpCode.PUSH2),
            new IrInstruction(5, 7, OpCode.MOD),             // 1
            new IrInstruction(6, 8, OpCode.PUSH5),
            new IrInstruction(7, 9, OpCode.MAX),             // 5
            new IrInstruction(8, 10, OpCode.PUSH4),
            new IrInstruction(9, 11, OpCode.MIN),            // 4
            new IrInstruction(10, 12, OpCode.DUP),
            new IrInstruction(11, 13, OpCode.STLOC0),
            new IrInstruction(12, 14, OpCode.DROP),          // DUP; STLOC0; DROP -> STLOC0
            new IrInstruction(13, 15, OpCode.LDLOC0),        // materialized as PUSH4 -> STLOC0 dead!
            new IrInstruction(14, 16, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }), // folds to PUSHT
            new IrInstruction(15, 18, OpCode.JMPIF_L, branchTargetOffset: 200),
        ], isEntryBlock: true);
        IrBasicBlock deadBlock = new(1, 150, 152, [
            new IrInstruction(16, 150, OpCode.PUSH0),
            new IrInstruction(17, 151, OpCode.JMP_L, branchTargetOffset: 300),
        ]);
        IrBasicBlock liveBlock = new(2, 200, 205, [
            new IrInstruction(18, 200, OpCode.PUSH0),
            new IrInstruction(19, 201, OpCode.PACK),         // -> NEWARRAY0
            new IrInstruction(20, 202, OpCode.PUSHNULL),
            new IrInstruction(21, 203, OpCode.EQUAL),        // -> ISNULL -> PUSHF
            new IrInstruction(22, 204, OpCode.JMP_L, branchTargetOffset: 300), // -> RET
        ]);
        IrBasicBlock retBlock = new(3, 300, 300, [
            new IrInstruction(23, 300, OpCode.RET),
        ]);
        IrBuilder.WireBlockEdges([entry, deadBlock, liveBlock, retBlock]);

        IrFunction synthFn = new(
            "Synthetic.DataFlowFolds()",
            IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: true,
            localSlotCount: 1,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Boolean,
            basicBlocks: [entry, deadBlock, liveBlock, retBlock]);

        (IrFunction optSynth, IrOptimizationReport synthReport) = IrOptimizer.OptimizeFunction(synthFn);
        Assert.IsTrue(synthReport.HasChanges);
        Assert.AreEqual(0, IrStackVerifier.Verify(optSynth).Count);
        Assert.AreEqual(1, optSynth.BasicBlocks.Count);
        CollectionAssert.AreEqual(
            new[] { OpCode.PUSHF, OpCode.RET },
            optSynth.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray());

        // Verify DEPTH does NOT carry an IntConstant in IrDataFlow.
        IrBasicBlock depthBlock = new(0, 0, 2, [
            new IrInstruction(0, 0, OpCode.DEPTH),
            new IrInstruction(1, 1, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction depthFn = new("DepthCheck()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [depthBlock]);
        IrStackValue depthProduced = depthFn.AnalyzeDataFlow().GetProducedValues(depthBlock.Instructions[0])[0];
        Assert.AreEqual(IrValueKind.Integer, depthProduced.Kind);
        Assert.IsNull(depthProduced.IntConstant);
    }

    [TestMethod]
    public void LivenessDeadStoreEliminationRemovesOverwrittenInitializersAndPreservesTryCatch()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;

            public class DeadStoreSample : SmartContract
            {
                [DisplayName("overwrittenInit")]
                public static int OverwrittenInit(bool flag, int a, int b)
                {
                    int x = 123;
                    if (flag)
                        x = a;
                    else
                        x = b;
                    return x;
                }

                [DisplayName("visibleInCatch")]
                public static int VisibleInCatch(bool shouldThrow)
                {
                    int x = 7;
                    try
                    {
                        if (shouldThrow)
                            throw new Exception("err");
                        x = 99;
                    }
                    catch
                    {
                        return x;
                    }
                    return x;
                }
            }
            """;

        CompilationOptions baseOptions = TestHelper.CreateDefaultOptions();
        baseOptions.Optimize = CompilationOptions.OptimizationType.Basic;

        CompilationOptions optOptions = TestHelper.CreateDefaultOptions();
        optOptions.Optimize = CompilationOptions.OptimizationType.Basic;
        optOptions.OptimizeIr = true;
        optOptions.VerifyIr = true;

        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOptions);
        CompilationContext optCtx = TestHelper.CompileSingleContract(source, optOptions);
        Assert.IsTrue(baseCtx.Success);
        Assert.IsTrue(optCtx.Success, string.Join(Environment.NewLine, optCtx.Diagnostics));
        Assert.IsTrue(optCtx.LastIrOptimizationReport is { DeadLocalStoresRemoved: > 0 });

        var (baseNef, baseManifest, _) = baseCtx.CreateResults();
        var (optNef, optManifest, _) = optCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);

        var optEngine = new TestEngine(true);
        var contract = optEngine.Deploy<DeadStoreProxy>(optNef, optManifest);
        Assert.AreEqual((BigInteger)11, contract.OverwrittenInit(true, 11, 22));
        Assert.AreEqual((BigInteger)22, contract.OverwrittenInit(false, 11, 22));
        Assert.AreEqual((BigInteger)7, contract.VisibleInCatch(true));
        Assert.AreEqual((BigInteger)99, contract.VisibleInCatch(false));

        // Verify FormatSummary covers both empty and populated reports.
        Assert.AreEqual("no changes", default(IrOptimizationReport).FormatSummary());
        string summary = optCtx.LastIrOptimizationReport.Value.FormatSummary();
        StringAssert.Contains(summary, "dead store(s)");
    }

    [TestMethod]
    public void OneClickNeoIrSwitchAndComparisonReportWorkAcrossApiAndCli()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class OneClickSample : SmartContract
            {
                private static int UnusedDead(int v) => v * 13 + 7;
                private static int AddTwo(int x) => x + 2;

                [DisplayName("calc")]
                public static int Calc(int x)
                {
                    int acc = 99;
                    acc = AddTwo(x) + 0;
                    return acc;
                }
            }
            """;

        // 1. One-click C# API toggle via CompilationOptions.UseNeoIr
        CompilationOptions useNeoIrOptions = TestHelper.CreateDefaultOptions();
        useNeoIrOptions.UseNeoIr = true;
        CompilationContext useNeoIrCtx = TestHelper.CompileSingleContract(source, useNeoIrOptions);
        Assert.IsTrue(useNeoIrCtx.Success, string.Join(Environment.NewLine, useNeoIrCtx.Diagnostics));
        Assert.IsTrue(useNeoIrCtx.LastIrOptimizationReport is { HasChanges: true, ScriptBytesBefore: > 0, ScriptBytesAfter: > 0 });
        Assert.IsGreaterThan(0, useNeoIrCtx.LastIrOptimizationReport.Value.ScriptBytesSaved);
        Assert.IsGreaterThan(0.0, useNeoIrCtx.LastIrOptimizationReport.Value.ScriptByteReductionPercent);
        StringAssert.Contains(useNeoIrCtx.LastIrOptimizationReport.Value.FormatMetricsSummary(verified: true), "verified (0 NC5002)");

        // 2. One-click OptimizationType.NeoIr and combinable All | NeoIr flags
        CompilationOptions flagOptions = TestHelper.CreateDefaultOptions();
        flagOptions.Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr;
        CompilationContext flagCtx = TestHelper.CompileSingleContract(source, flagOptions);
        Assert.IsTrue(flagCtx.Success, string.Join(Environment.NewLine, flagCtx.Diagnostics));
        Assert.IsTrue(flagCtx.LastIrOptimizationReport is { HasChanges: true });

        // 3. Environment variable parser coverage (without mutating process env during parallel test runs)
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag("1"));
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag("true"));
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag("YES"));
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag(" on "));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag("0"));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag("false"));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag(""));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag(null));

        // 4. Side-by-side comparison report (Basic, Basic+NeoIR, All, All+NeoIR) without mutating context
        int bytesBeforeCompare = useNeoIrCtx.CreateExecutable().Script.Length;
        IrComparisonEntry entry = IrComparisonReporter.Compare(useNeoIrCtx);
        Assert.AreEqual(bytesBeforeCompare, useNeoIrCtx.CreateExecutable().Script.Length);
        Assert.IsTrue(entry.VerificationPassed);
        Assert.IsGreaterThan(0, entry.BasicBytesSaved);
        Assert.IsLessThanOrEqualTo(entry.AllBytes, entry.AllNeoIrBytes);

        using StringWriter writer = new();
        IrComparisonSummary compSummary = IrComparisonReporter.Compare([useNeoIrCtx]);
        IrComparisonReporter.Print(compSummary, writer);
        string rendered = writer.ToString();
        StringAssert.Contains(rendered, "NeoIR Comparison Report");
        StringAssert.Contains(rendered, "OneClickSample");
        StringAssert.Contains(rendered, "PASS");
        StringAssert.Contains(rendered, "Summary:");

        // 5. CLI --neoir, --optimize=All,NeoIr, and --compare-ir end-to-end
        string tempDir = Path.Combine(Path.GetTempPath(), $"neo-ir-oneclick-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string sourcePath = Path.Combine(tempDir, "OneClickSample.cs");
            File.WriteAllText(sourcePath, source);

            int exitCode = Program.Main(["--neoir", "--compare-ir", "-o", tempDir, sourcePath]);
            Assert.AreEqual(0, exitCode);
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "OneClickSample.nef")));

            int flagExitCode = Program.Main(["--optimize=All,NeoIr", "-o", tempDir, sourcePath]);
            Assert.AreEqual(0, flagExitCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void FixedStackBalanceCodegenVerifiesAndRunsCleanlyUnderNeoIr()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;
            using System.Text;

            public class StackBalanceRegressionSample : SmartContract
            {
                private class Holder
                {
                    public int Value;
                    public void EmptyVoid() { }
                }

                [DisplayName("conditionalEmptyVoid")]
                public static int ConditionalEmptyVoid(bool createObj)
                {
                    Holder? holder = createObj ? new Holder { Value = 42 } : null;
                    holder?.EmptyVoid();
                    return holder is null ? -1 : holder.Value;
                }

                [DisplayName("stringBuilderRangeThrow")]
                public static string StringBuilderRangeThrow(string s, int start, int length)
                {
                    try
                    {
                        return new StringBuilder(s, start, length, 16).ToString();
                    }
                    catch
                    {
                        return "caught";
                    }
                }

                [DisplayName("substringConstLenThrow")]
                public static string SubstringConstLenThrow(string s, int start)
                {
                    try
                    {
                        return s.Substring(start, 2);
                    }
                    catch
                    {
                        return "caught";
                    }
                }
            }
            """;

        CompilationOptions options = TestHelper.CreateDefaultOptions();
        options.UseNeoIr = true;

        CompilationContext ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        Assert.AreEqual(0, ctx.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StackBalanceRegressionProxy>(nef, manifest);

        Assert.AreEqual((BigInteger)(-1), contract.ConditionalEmptyVoid(false));
        Assert.AreEqual((BigInteger)42, contract.ConditionalEmptyVoid(true));
        Assert.AreEqual("bc", contract.StringBuilderRangeThrow("abcd", 1, 2));
        Assert.AreEqual("caught", contract.StringBuilderRangeThrow("abcd", -1, 2));
        Assert.AreEqual("caught", contract.StringBuilderRangeThrow("abcd", 1, -2));
        Assert.AreEqual("bc", contract.SubstringConstLenThrow("abcd", 1));
        Assert.AreEqual("caught", contract.SubstringConstLenThrow("abcd", -1));
    }

    [TestMethod]
    public void IntegerRangeAnalysisAndWraparoundEliminationPreserveOverflowSemantics()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class RangeSample : SmartContract
            {
                public static BigInteger SumBoundedLoop()
                {
                    BigInteger total = 0;
                    for (int i = 0; i < 10; i++)
                        total += i;
                    return total;
                }

                public static int SumArrayLengthLoop(int[] items)
                {
                    int acc = 0;
                    for (int i = 0; i < items.Length; i++)
                        acc += items[i] & 0xFF;
                    return acc;
                }

                public static int MaskedArithmetic(int a, int b)
                {
                    int lo = a & 0xFF;
                    int hi = b & 0xFF;
                    int combined = (lo | hi) ^ (lo & 0x0F);
                    int mod = a % 10;
                    int div = lo / 3;
                    int shifted = (lo << 2) + (hi >> 1);
                    int minmax = Math.Min(lo, hi) + Math.Max(lo, hi);
                    int absSign = Math.Abs(mod) + Math.Sign(mod) + ~lo;
                    return combined + mod + div + shifted + minmax + absSign;
                }

                public static int UncheckedExternalIncrement(int x)
                {
                    return unchecked(x + 1);
                }

                public static int GuardedIncrement(int x)
                {
                    if (x < int.MaxValue && x >= 0)
                        return unchecked(x + 1);
                    return -1;
                }

                public static int BranchNarrowingNullAndRanges(object obj, bool flag, int n)
                {
                    int res = 0;
                    if (obj != null)
                    {
                        if (obj == null)
                            res += 1000;
                        else
                            res += 1;
                    }
                    else
                    {
                        if (obj == null)
                            res += 2;
                    }

                    if (flag)
                    {
                        if (flag)
                            res += 10;
                    }
                    else
                    {
                        if (!flag)
                            res += 20;
                    }

                    if (n >= 0 && n <= 5)
                    {
                        if (n <= 10 && 10 > n)
                            res += n + 100;
                    }
                    if (n == 5)
                    {
                        if (n != 5)
                            res += 9999;
                        res += 50;
                    }
                    if (n != 0 && n >= 0 && n <= 1)
                    {
                        res += 7;
                    }
                    return res;
                }

                public static BigInteger DynamicLoopWidening(BigInteger limit)
                {
                    BigInteger sum = 0;
                    for (BigInteger i = 0; i < limit; i++)
                        sum += i;
                    return sum;
                }

                public static BigInteger SqrtAndBoolConvert(int x, bool b)
                {
                    BigInteger v = x & 0xFF;
                    BigInteger r = v.Sqrt();
                    BigInteger bc = b ? 1 : 0;
                    return r + bc;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, _, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        IrModule irModule = irCtx.CreateIrModule();
        Assert.AreEqual(0, irModule.VerifyStack().Count);

        // Verify the bounded loop no longer carries any 32-bit wraparound mask (0xFFFFFFFF).
        IrFunction boundedLoop = irModule.Functions.Single(static f => f.AbiName == "sumBoundedLoop");
        bool hasWraparoundMask = boundedLoop.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Any(static ins => IrOpStackEffect.TryDecodePushInteger(ins.OpCode, ins.Operand.Span, out BigInteger c) && c == 0xFFFFFFFF);
        Assert.IsFalse(hasWraparoundMask, "Bounded loop should eliminate its redundant 32-bit wraparound guard.");

        // Verify the unconstrained external increment KEEPS its wraparound guard (either inline 0xFFFFFFFF
        // or via an outlined cold helper) so int.MaxValue wraps soundly to int.MinValue.
        IrFunction extInc = irModule.Functions.Single(static f => f.AbiName == "uncheckedExternalIncrement");
        bool extHasInlineMask = extInc.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Any(static ins => IrOpStackEffect.TryDecodePushInteger(ins.OpCode, ins.Operand.Span, out BigInteger c) && c == 0xFFFFFFFF);
        bool extCallsColdWrap = extInc.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Any(static ins => IrOpStackEffect.IsDirectCall(ins.OpCode) && ins.TargetFunction is { Kind: IrFunctionKind.OutlinedHelper });
        Assert.IsTrue(extHasInlineMask || extCallsColdWrap, "Unconstrained external int increment must preserve its 32-bit wraparound guard.");

        var (optNef, optManifest, _) = irCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);

        var engine = new TestEngine(true);
        var contract = engine.Deploy<RangeSampleProxy>(optNef, optManifest);

        Assert.AreEqual((BigInteger)45, contract.SumBoundedLoop());
        Assert.AreEqual((BigInteger)(1 + 2 + 255), contract.SumArrayLengthLoop([1, 2, -1]));
        Assert.AreEqual((BigInteger)int.MinValue, contract.UncheckedExternalIncrement(int.MaxValue));
        Assert.AreEqual((BigInteger)42, contract.UncheckedExternalIncrement(41));
        Assert.AreEqual((BigInteger)11, contract.GuardedIncrement(10));
        Assert.AreEqual((BigInteger)(-1), contract.GuardedIncrement(int.MaxValue));
        Assert.AreEqual((BigInteger)(-1), contract.GuardedIncrement(-5));
        Assert.AreEqual((BigInteger)(1 + 10 + 105 + 50), contract.BranchNarrowingNullAndRanges("x", true, 5));
        Assert.AreEqual((BigInteger)(2 + 20 + 101 + 7), contract.BranchNarrowingNullAndRanges(null, false, 1));
        Assert.AreEqual((BigInteger)(1 + 20), contract.BranchNarrowingNullAndRanges("x", false, -3));
        Assert.AreEqual((BigInteger)45, contract.DynamicLoopWidening(10));
        Assert.AreEqual((BigInteger)5, contract.SqrtAndBoolConvert(16, true));
        Assert.AreEqual((BigInteger)3, contract.SqrtAndBoolConvert(9, false));

        int expectedMasked = ExpectedMasked(200, 123);
        Assert.AreEqual((BigInteger)expectedMasked, contract.MaskedArithmetic(200, 123));
        int expectedNegMasked = ExpectedMasked(-77, 45);
        Assert.AreEqual((BigInteger)expectedNegMasked, contract.MaskedArithmetic(-77, 45));

        static int ExpectedMasked(int a, int b)
        {
            int lo = a & 0xFF;
            int hi = b & 0xFF;
            int combined = (lo | hi) ^ (lo & 0x0F);
            int mod = a % 10;
            int div = lo / 3;
            int shifted = (lo << 2) + (hi >> 1);
            int minmax = Math.Min(lo, hi) + Math.Max(lo, hi);
            int absSign = Math.Abs(mod) + Math.Sign(mod) + ~lo;
            return combined + mod + div + shifted + minmax + absSign;
        }
    }

    [TestMethod]
    public void ByteStringSizeShiftFoldingAndStrengthReductionsWorkSoundly()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class FoldAndReduceContract : SmartContract
            {
                public static bool FoldEqualBytes() => (ByteString)"hello" == (ByteString)"hello";
                public static bool FoldNotEqualBytes() => (ByteString)"hello" != (ByteString)"world";
                public static int FoldByteLength() => "hello"u8.Length;

                public static BigInteger FoldShifts()
                {
                    BigInteger a = 8;
                    BigInteger b = -7;
                    BigInteger z = 0;
                    BigInteger m1 = -1;
                    return (a << 2) + (b >> 1) + (z << 256) + (m1 >> 256);
                }

                public static BigInteger ShiftOverflowFaults()
                {
                    BigInteger one = 1;
                    return one << 255;
                }

                public static BigInteger ShiftNegativeFaults()
                {
                    BigInteger v = 8;
                    return v << -1;
                }

                public static BigInteger StrengthReduceUntyped(BigInteger x)
                {
                    BigInteger a = x + 1;
                    BigInteger b = a - 1;
                    BigInteger c = b + (-1);
                    BigInteger d = c - (-1);
                    BigInteger e = d * (-1);
                    return e ^ (-1);
                }
            }
            """;

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseNeoIr = true;
        CompilationContext ctx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));

        IrModule mod = ctx.CreateIrModule();
        Assert.AreEqual(0, mod.VerifyStack().Count);

        // Verify PUSHDATA equality folded away with zero PUSHDATA1 remaining in FoldEqualBytes.
        IrFunction eqFn = mod.Functions.Single(static f => f.AbiName == "foldEqualBytes");
        Assert.IsFalse(eqFn.BasicBlocks.SelectMany(static b => b.Instructions).Any(static i => i.OpCode == OpCode.PUSHDATA1));

        // Verify strength reductions emitted INC/DEC/NEGATE/INVERT.
        IrFunction srFn = mod.Functions.Single(static f => f.AbiName == "strengthReduceUntyped");
        HashSet<OpCode> srOps = srFn.BasicBlocks.SelectMany(static b => b.Instructions).Select(static i => i.OpCode).ToHashSet();
        Assert.Contains(OpCode.INC, srOps);
        Assert.Contains(OpCode.DEC, srOps);
        Assert.Contains(OpCode.NEGATE, srOps);
        Assert.Contains(OpCode.INVERT, srOps);

        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<FoldAndReduceProxy>(nef, manifest);

        Assert.AreEqual(true, contract.FoldEqualBytes());
        Assert.AreEqual(true, contract.FoldNotEqualBytes());
        Assert.AreEqual((BigInteger)5, contract.FoldByteLength());
        Assert.AreEqual((BigInteger)(32 + (-4) + 0 + (-1)), contract.FoldShifts());
        Assert.AreEqual((BigInteger)(~(-42)), contract.StrengthReduceUntyped(42));
        Assert.ThrowsExactly<TestException>(() => contract.ShiftOverflowFaults());
        Assert.ThrowsExactly<TestException>(() => contract.ShiftNegativeFaults());

        // Unit-test TryDecodePushData for PUSHDATA1, PUSHDATA2, PUSHDATA4, and invalid operands.
        Assert.IsTrue(IrOpStackEffect.TryDecodePushData(OpCode.PUSHDATA1, new byte[] { 2, 0xAA, 0xBB }, out var d1));
        Assert.AreEqual(2, d1.Length);
        Assert.IsTrue(IrOpStackEffect.TryDecodePushData(OpCode.PUSHDATA2, new byte[] { 1, 0, 0xCC }, out var d2));
        Assert.AreEqual(1, d2.Length);
        Assert.IsTrue(IrOpStackEffect.TryDecodePushData(OpCode.PUSHDATA4, new byte[] { 1, 0, 0, 0, 0xDD }, out var d4));
        Assert.AreEqual(1, d4.Length);
        Assert.IsFalse(IrOpStackEffect.TryDecodePushData(OpCode.PUSHDATA1, new byte[] { 5, 0xAA }, out _));
        Assert.IsFalse(IrOpStackEffect.TryDecodePushData(OpCode.PUSH0, ReadOnlyMemory<byte>.Empty, out _));

        // Unit-test IrIntRange helpers directly.
        Assert.IsNull(IrIntRange.FromMaxByteSize(-1));
        Assert.AreEqual(IrIntRange.Exact(0), IrIntRange.FromMaxByteSize(0));
        Assert.AreEqual(IrIntRange.Full, IrIntRange.FromMaxByteSize(32));
        Assert.AreEqual(IrIntRange.Int32, IrIntRange.FromMaxByteSize(4));
        Assert.IsNull(IrIntRange.Exact(1).Intersect(IrIntRange.Exact(2)));
        Assert.AreEqual(IrIntRange.Full, new IrIntRange(0, 1).WidenJoin(new IrIntRange(IrIntRange.NeoVmMin, IrIntRange.NeoVmMax)));
        Assert.IsTrue(new IrIntRange(-10, -5).ToString().Contains("-10"));
    }

    [TestMethod]
    public void InterproceduralNoReturnPruningAndAdjacentReturnCollapseWorkSoundly()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class NoReturnContract : SmartContract
            {
                private static void AlwaysAbort()
                {
                    ExecutionEngine.Abort();
                }

                private static void AlwaysThrow()
                {
                    throw new Exception("boom");
                }

                private static void MutualA() => MutualB();
                private static void MutualB() => MutualA();

                public static BigInteger CallAbortWithDeadTail(bool trigger)
                {
                    if (trigger)
                    {
                        AlwaysAbort();
                        BigInteger unreachable = 12345;
                        return unreachable + 1;
                    }
                    return 7;
                }

                public static BigInteger CatchAlwaysThrow()
                {
                    try
                    {
                        AlwaysThrow();
                        return 999;
                    }
                    catch
                    {
                        return 42;
                    }
                }

                public static BigInteger MultiReturnSwitch(int x)
                {
                    if (x == 1) return 10;
                    if (x == 2) return 20;
                    if (x == 3) return 30;
                    return 40;
                }

                public static void TriggerMutual(bool go)
                {
                    if (go) MutualA();
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));

        IrModule preMod = baseCtx.CreateIrModule();
        IrCallGraph preGraph = preMod.BuildCallGraph();
        IrFunction abortHelper = preMod.Functions.Single(static f => f.Name.Contains(".AlwaysAbort(", StringComparison.Ordinal));
        IrFunction throwHelper = preMod.Functions.Single(static f => f.Name.Contains(".AlwaysThrow(", StringComparison.Ordinal));
        IrFunction mutualA = preMod.Functions.Single(static f => f.Name.Contains(".MutualA(", StringComparison.Ordinal));
        IrFunction catchCaller = preMod.Functions.Single(static f => f.AbiName == "catchAlwaysThrow");
        Assert.IsTrue(preGraph.IsNoReturn(abortHelper));
        Assert.IsTrue(preGraph.IsNoReturn(throwHelper));
        Assert.IsTrue(preGraph.IsNoReturn(mutualA));
        Assert.IsFalse(preGraph.IsNoReturn(catchCaller));

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        IrModule optMod = irCtx.CreateIrModule();
        Assert.AreEqual(0, optMod.VerifyStack().Count);

        // Verify dead constant 12345 after AlwaysAbort() was pruned.
        IrFunction callAbortFn = optMod.Functions.Single(static f => f.AbiName == "callAbortWithDeadTail");
        Assert.IsFalse(callAbortFn.BasicBlocks.SelectMany(static b => b.Instructions)
            .Any(static i => IrOpStackEffect.TryDecodePushInteger(i.OpCode, i.Operand.Span, out BigInteger c) && c == 12345));

        // Verify no duplicate adjacent RET; RET instructions remain in MultiReturnSwitch.
        IrFunction switchFn = optMod.Functions.Single(static f => f.AbiName == "multiReturnSwitch");
        IrInstruction[] switchFlat = switchFn.BasicBlocks.SelectMany(static b => b.Instructions).ToArray();
        for (int i = 0; i + 1 < switchFlat.Length; i++)
            Assert.IsFalse(switchFlat[i].OpCode == OpCode.RET && switchFlat[i + 1].OpCode == OpCode.RET);

        var (nef, manifest, _) = irCtx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<NoReturnProxy>(nef, manifest);

        Assert.AreEqual((BigInteger)7, contract.CallAbortWithDeadTail(false));
        Assert.ThrowsExactly<TestException>(() => contract.CallAbortWithDeadTail(true));
        Assert.AreEqual((BigInteger)42, contract.CatchAlwaysThrow());
        Assert.AreEqual((BigInteger)10, contract.MultiReturnSwitch(1));
        Assert.AreEqual((BigInteger)20, contract.MultiReturnSwitch(2));
        Assert.AreEqual((BigInteger)30, contract.MultiReturnSwitch(3));
        Assert.AreEqual((BigInteger)40, contract.MultiReturnSwitch(9));
    }

    [TestMethod]
    public void ReadOnlyStaticFieldPropagationEliminatesEmptyInitializeAndPreservesMutableState()
    {
        const string pureReadOnlySource = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class PureStaticConstContract : SmartContract
            {
                private static BigInteger s_factor = 7;
                private static ByteString s_tag = "NEO-IR-STATIC-CONSTANT-TAG";
                private static BigInteger s_unused = 999;

                public static BigInteger Multiply(BigInteger x) => x * s_factor;
                public static ByteString GetTag() => s_tag;
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(pureReadOnlySource, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, baseManifest, _) = baseCtx.CreateResults();
        Assert.IsTrue(baseManifest.Abi.Methods.Any(static m => m.Name == "_initialize"));

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(pureReadOnlySource, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        IrModule optMod = irCtx.CreateIrModule();
        Assert.AreEqual(0, optMod.VerifyStack().Count);
        Assert.AreEqual(0, optMod.StaticSlotCount);
        Assert.IsFalse(optMod.Functions.Any(static f => f.Kind == IrFunctionKind.StaticInitializer));

        var (optNef, optManifest, optDebug) = irCtx.CreateResults();
        Assert.IsFalse(optManifest.Abi.Methods.Any(static m => m.Name == "_initialize"));
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);
        Assert.AreEqual(0, ((JArray)optDebug["static-variables"]!).Count);

        var engine1 = new TestEngine(true);
        var c1 = engine1.Deploy<PureStaticConstProxy>(optNef, optManifest);
        Assert.AreEqual((BigInteger)42, c1.Multiply(6));
        Assert.AreEqual("NEO-IR-STATIC-CONSTANT-TAG", c1.GetTag());

        // Mixed contract: read-only constant + mutable primitive + mutable array + multi-read large constant.
        const string mixedSource = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class MixedStaticContract : SmartContract
            {
                private static BigInteger s_small = 3;
                private static BigInteger s_counter = 10;
                private static ByteString s_big = "012345678901234567890123456789";
                private static BigInteger[] s_arr = new BigInteger[] { 1, 2 };

                public static BigInteger BumpTwice()
                {
                    Bump();
                    return Bump();
                }

                public static BigInteger Bump()
                {
                    s_counter += s_small;
                    return s_counter;
                }

                public static ByteString BigA() => s_big;
                public static ByteString BigB() => s_big;

                public static BigInteger MutateArray(BigInteger v)
                {
                    s_arr[0] = v;
                    return s_arr[0] + s_arr[1];
                }
            }
            """;

        CompilationContext mixedCtx = TestHelper.CompileSingleContract(mixedSource, irOpts);
        Assert.IsTrue(mixedCtx.Success, string.Join(Environment.NewLine, mixedCtx.Diagnostics));
        IrModule mixedMod = mixedCtx.CreateIrModule();
        Assert.AreEqual(0, mixedMod.VerifyStack().Count);
        // s_small was inlined & compacted out, leaving 3 static slots (s_counter, s_big, s_arr) and _initialize intact.
        Assert.AreEqual(3, mixedMod.StaticSlotCount);
        Assert.IsTrue(mixedMod.Functions.Any(static f => f.Kind == IrFunctionKind.StaticInitializer));

        var (mixedNef, mixedManifest, mixedDebug) = mixedCtx.CreateResults();
        Assert.AreEqual(3, ((JArray)mixedDebug["static-variables"]!).Count);

        var engine2 = new TestEngine(true);
        var c2 = engine2.Deploy<MixedStaticProxy>(mixedNef, mixedManifest);
        Assert.AreEqual((BigInteger)13, c2.Bump());
        Assert.AreEqual((BigInteger)16, c2.BumpTwice());
        Assert.AreEqual("012345678901234567890123456789", c2.BigA());
        Assert.AreEqual("012345678901234567890123456789", c2.BigB());
        Assert.AreEqual((BigInteger)102, c2.MutateArray(100));
    }

    [TestMethod]
    public void StackVerifierPropagatesExactSourceLocationsAndCoversInvalidForms()
    {
        Location fakeLoc = Location.Create("FakeContract.cs", new TextSpan(10, 5), new LinePositionSpan(new LinePosition(3, 4), new LinePosition(3, 9)));
        LocationInformation locInfo = new(fakeLoc, null);

        // 1. Exact SourceLocation propagation on stack underflow + fallback to block's first located instruction.
        IrInstruction located = new(0, 0, OpCode.PUSH1) { SourceLocation = locInfo };
        IrInstruction unlocatedRet = new(1, 1, OpCode.RET);
        IrBasicBlock retMismatchBlock = new(0, 0, 1, [located, unlocatedRet], isEntryBlock: true);
        IrFunction retMismatchFn = new("RetMismatch", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [retMismatchBlock]);
        var retDiags = IrStackVerifier.Verify(retMismatchFn);
        Assert.IsNotEmpty(retDiags);
        Assert.AreSame(locInfo, retDiags[0].SourceLocation);

        // 2. Malformed INITSLOT operand.
        IrBasicBlock badInitBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.INITSLOT) { SourceLocation = locInfo }], isEntryBlock: true);
        IrFunction badInitFn = new("BadInit", IrFunctionKind.Ordinary, 0, true, 0, 0, 0, false, ContractParameterType.Void, [badInitBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(badInitFn).Any(static d => d.Message.Contains("Malformed INITSLOT")));

        // 3. Invalid PICK/ROLL/XDROP/REVERSEN/PACK/PACKMAP negative counts.
        foreach (OpCode op in new[] { OpCode.PICK, OpCode.ROLL, OpCode.XDROP, OpCode.REVERSEN, OpCode.PACK, OpCode.PACKMAP })
        {
            IrBasicBlock b = new(0, 0, 1, [new IrInstruction(0, 0, OpCode.PUSHM1), new IrInstruction(1, 1, op)], isEntryBlock: true);
            IrFunction f = new($"Neg_{op}", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [b]);
            Assert.IsNotEmpty(IrStackVerifier.Verify(f), $"Expected diagnostic for negative count on {op}.");
        }

        // 4. Missing call signature on CALL/SYSCALL, ENDTRY with empty handler stack, and unrecognized opcode.
        IrBasicBlock missingSigBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.CALL)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("NoSig", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [missingSigBlock]))
            .Any(static d => d.Message.Contains("Missing call signature")));

        IrBasicBlock badEndTryBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.ENDTRY)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("BadEndTry", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badEndTryBlock]))
            .Any(static d => d.Message.Contains("empty exception-handler stack")));

        IrBasicBlock unknownOpBlock = new(0, 0, 0, [new IrInstruction(0, 0, (OpCode)0xFF)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("UnknownOp", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [unknownOpBlock]))
            .Any(static d => d.Message.Contains("Unrecognized NeoVM opcode")));

        // 5. Out-of-bounds argument & static slot indices, and missing edge target block.
        IrBasicBlock oobBlock = new(0, 0, 2, [new IrInstruction(0, 0, OpCode.LDARG0), new IrInstruction(1, 1, OpCode.LDSFLD0), new IrInstruction(2, 2, OpCode.RET)], isEntryBlock: true);
        var oobDiags = IrStackVerifier.Verify(new IrFunction("OobSlots", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [oobBlock]), staticSlotCount: 0);
        Assert.IsTrue(oobDiags.Any(static d => d.Message.Contains("Argument slot index")));
        Assert.IsTrue(oobDiags.Any(static d => d.Message.Contains("Static slot index")));

        IrBasicBlock danglingBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.JMP, branchTargetOffset: 99)], isEntryBlock: true);
        danglingBlock.AddEdge(new IrControlFlowEdge(99, IrEdgeKind.UnconditionalBranch));
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("Dangling", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [danglingBlock]))
            .Any(static d => d.Message.Contains("missing block")));

        // 6. Tail-jump depth mismatch.
        IrBasicBlock targetB = new(0, 10, 10, [new IrInstruction(0, 10, OpCode.RET)], isEntryBlock: true);
        IrFunction tailTargetFn = new("Target", IrFunctionKind.Ordinary, 10, false, 0, 1, 1, false, ContractParameterType.Void, [targetB]);
        IrInstruction tailJmp = new(0, 0, OpCode.JMP_L, branchTargetOffset: 10) { TargetFunction = tailTargetFn };
        IrBasicBlock tailCallerB = new(0, 0, 0, [tailJmp], isEntryBlock: true);
        IrFunction tailCallerFn = new("TailCaller", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [tailCallerB]);
        Assert.IsTrue(IrStackVerifier.Verify(new IrModule("TailMod", 0, [tailCallerFn, tailTargetFn]))
            .Any(static d => d.Message.Contains("tail jump")));

        // 7. ENDFINALLY non-zero stack delta.
        IrBasicBlock tryB = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.TRY_L, secondaryBranchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock bodyB = new(1, 10, 10, [new IrInstruction(1, 10, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock finB = new(2, 20, 21, [new IrInstruction(2, 20, OpCode.PUSH1), new IrInstruction(3, 21, OpCode.ENDFINALLY)]);
        IrBasicBlock endB = new(3, 30, 30, [new IrInstruction(4, 30, OpCode.RET)]);
        tryB.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        tryB.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        bodyB.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));
        IrFunction badFinFn = new("BadFinally", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [tryB, bodyB, finB, endB]);
        Assert.IsTrue(IrStackVerifier.Verify(badFinFn).Any(static d => d.Message.Contains("ENDFINALLY")));

        // 8. Exact stack permutations in verifier (OVER, SWAP, TUCK, NIP, ROT, REVERSE3, REVERSE4, PICK, ROLL, XDROP, REVERSEN, INC, DEC, NEGATE, ADD, SUB).
        IrInstruction[] permIns =
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.PUSH2),
            new(2, 2, OpCode.PUSH3),
            new(3, 3, OpCode.PUSH4),
            new(4, 4, OpCode.REVERSE4),
            new(5, 5, OpCode.REVERSE3),
            new(6, 6, OpCode.ROT),
            new(7, 7, OpCode.SWAP),
            new(8, 8, OpCode.OVER),
            new(9, 9, OpCode.NIP),
            new(10, 10, OpCode.TUCK),
            new(11, 11, OpCode.DROP),
            new(12, 12, OpCode.PUSH1),
            new(13, 13, OpCode.PICK),
            new(14, 14, OpCode.PUSH1),
            new(15, 15, OpCode.ROLL),
            new(16, 16, OpCode.PUSH1),
            new(17, 17, OpCode.XDROP),
            new(18, 18, OpCode.PUSH2),
            new(19, 19, OpCode.REVERSEN),
            new(20, 20, OpCode.INC),
            new(21, 21, OpCode.DEC),
            new(22, 22, OpCode.NEGATE),
            new(23, 23, OpCode.ADD),
            new(24, 24, OpCode.SUB),
            new(25, 25, OpCode.ADD),
            new(26, 26, OpCode.RET),
        ];
        IrBasicBlock permBlock = new(0, 0, 26, permIns, isEntryBlock: true);
        IrFunction permFn = new("PermOps", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [permBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(permFn).Count);
        IrFunctionDataFlow permFlow = permFn.AnalyzeDataFlow();
        Assert.IsTrue(permFlow.IsInstructionReachable(permIns[0]));
    }

    [TestMethod]
    public void ComparisonReporterStaticGasAndCliCompareIrEndToEnd()
    {
        // 1. Empty summary formatting.
        using StringWriter emptyOut = new();
        IrComparisonReporter.Print(new IrComparisonSummary([]), emptyOut);
        Assert.IsTrue(emptyOut.ToString().Contains("no compiled contracts"));

        // 2. Synthetic entries exercising long contract-name truncation, FAIL(n), unchanged highlights,
        // matches-classic-All note, static opcode GAS summary, and TOTAL row.
        IrComparisonEntry e1 = new(
            "VeryLongSmartContractNameExceedingThirtySixCharacters",
            BasicBytes: 100, BasicInstructions: 50, BasicTokens: 2,
            BasicNeoIrBytes: 80, BasicNeoIrInstructions: 40, BasicNeoIrTokens: 1,
            AllBytes: 80, AllInstructions: 40, AllTokens: 1,
            AllNeoIrBytes: 80, AllNeoIrInstructions: 40, AllNeoIrTokens: 1,
            VerificationDiagnosticsCount: 1,
            Report: new IrOptimizationReport(1, 0, 0, 0, 0, 0, 2, 1, 0, CallsInlined: 1),
            BasicOpcodeGas: 1000, BasicNeoIrOpcodeGas: 700, AllOpcodeGas: 800, AllNeoIrOpcodeGas: 700);
        IrComparisonEntry e2 = new(
            "UnchangedContract",
            BasicBytes: 20, BasicInstructions: 10, BasicTokens: 0,
            BasicNeoIrBytes: 20, BasicNeoIrInstructions: 10, BasicNeoIrTokens: 0,
            AllBytes: 20, AllInstructions: 10, AllTokens: 0,
            AllNeoIrBytes: 20, AllNeoIrInstructions: 10, AllNeoIrTokens: 0,
            VerificationDiagnosticsCount: 0,
            Report: default,
            BasicOpcodeGas: 200, BasicNeoIrOpcodeGas: 200, AllOpcodeGas: 200, AllNeoIrOpcodeGas: 200);

        IrComparisonSummary syntheticSummary = new([e1, e2]);
        Assert.AreEqual(300L, e1.BasicOpcodeGasSaved);
        Assert.AreEqual(100L, e1.AllOpcodeGasSaved);
        Assert.AreEqual(1200L, syntheticSummary.TotalBasicOpcodeGas);
        Assert.AreEqual(900L, syntheticSummary.TotalBasicNeoIrOpcodeGas);
        Assert.AreEqual(1000L, syntheticSummary.TotalAllOpcodeGas);
        Assert.AreEqual(900L, syntheticSummary.TotalAllNeoIrOpcodeGas);
        Assert.AreEqual(60, syntheticSummary.TotalBasicInstructions);
        Assert.AreEqual(50, syntheticSummary.TotalBasicNeoIrInstructions);
        Assert.AreEqual(50, syntheticSummary.TotalAllInstructions);
        Assert.AreEqual(50, syntheticSummary.TotalAllNeoIrInstructions);

        using StringWriter synthOut = new();
        IrComparisonReporter.Print(syntheticSummary, synthOut);
        string synthText = synthOut.ToString();
        Assert.IsTrue(synthText.Contains("~"));
        Assert.IsTrue(synthText.Contains("FAIL(1)"));
        Assert.IsTrue(synthText.Contains("unchanged"));
        Assert.IsTrue(synthText.Contains("TOTAL"));
        Assert.IsTrue(synthText.Contains("matches classic All size"));
        Assert.IsTrue(synthText.Contains("Static opcode GAS"));

        // 3. Multi-context IrComparisonReporter.Compare(IEnumerable<CompilationContext>) & real static GAS savings.
        CompilationContext c1 = TestHelper.CompileSingleContract(RichContractSource, TestHelper.CreateDefaultOptions());
        Assert.IsTrue(c1.Success, string.Join(Environment.NewLine, c1.Diagnostics));
        IrComparisonSummary realSummary = IrComparisonReporter.Compare([c1]);
        Assert.AreEqual(1, realSummary.Entries.Count);
        Assert.IsGreaterThan(0L, realSummary.TotalBasicOpcodeGas);
        Assert.IsLessThan(realSummary.TotalBasicOpcodeGas, realSummary.TotalBasicNeoIrOpcodeGas);

        // 4. End-to-end CLI invocation with --neoir and --compare-ir on a temporary single-file contract.
        string tempDir = Path.Combine(Path.GetTempPath(), $"neoir_cli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string csPath = Path.Combine(tempDir, "CliDemo.cs");
            string outDir = Path.Combine(tempDir, "out");
            File.WriteAllText(csPath, """
                using Neo.SmartContract.Framework;
                using System.Numerics;

                public class CliDemo : SmartContract
                {
                    private static readonly BigInteger s_k = 5;
                    private static BigInteger Helper(BigInteger x) => x + s_k;
                    public static BigInteger Run(BigInteger a) => Helper(a);
                }
                """);

            int exitCode = Program.Main([csPath, "--neoir", "--compare-ir", "-o", outDir]);
            Assert.AreEqual(0, exitCode);
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "CliDemo.nef")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void DominatorTreeAndLoopInfoAnalyzeDiamondsAndNestedLoops()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class DomLoopContract : SmartContract
            {
                public static BigInteger Nested(bool flag, BigInteger rows, BigInteger cols)
                {
                    BigInteger acc = flag ? 1 : 2;
                    for (BigInteger r = 0; r < rows; r++)
                    {
                        for (BigInteger c = 0; c < cols; c++)
                        {
                            acc += r + c;
                        }
                    }
                    return acc;
                }
            }
            """;

        CompilationOptions opts = TestHelper.CreateDefaultOptions();
        opts.Optimize = CompilationOptions.OptimizationType.Basic;
        CompilationContext ctx = TestHelper.CompileSingleContract(source, opts);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));

        IrFunction fn = ctx.CreateIrModule().Functions.Single(static f => f.AbiName == "nested");
        IrDominatorTree dom = fn.BuildDominatorTree();
        IrLoopInfo loops = fn.BuildLoopInfo();

        Assert.IsNull(dom.GetImmediateDominator(fn.EntryBlock.Id));
        Assert.IsNotEmpty(dom.GetChildren(fn.EntryBlock.Id));
        Assert.IsTrue(dom.Dominates(fn.EntryBlock.Id, fn.BasicBlocks[^1].Id));
        Assert.IsTrue(dom.StrictlyDominates(fn.EntryBlock.Id, fn.BasicBlocks[^1].Id));
        Assert.IsFalse(dom.Dominates(9999, fn.EntryBlock.Id));
        Assert.IsTrue(fn.BasicBlocks.Any(b => dom.GetDominanceFrontier(b.Id).Count > 0));
        Assert.IsGreaterThanOrEqualTo(2, loops.Loops.Count);
        Assert.IsTrue(fn.BasicBlocks.Any(b => loops.GetLoopDepth(b.Id) >= 2));
        Assert.IsTrue(loops.Loops.Any(static l => l.PreheaderBlockId.HasValue));
    }

    [TestMethod]
    public void GvnCopyPropagationStackificationAndLicmPreserveSemantics()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class GvnLicmContract : SmartContract
            {
                public static BigInteger CopyAndCse(BigInteger a, BigInteger b)
                {
                    BigInteger c1 = a;
                    BigInteger c2 = c1;
                    BigInteger sum = c2 + b;
                    BigInteger again = (b + c2) + (c2 + b);
                    BigInteger neg = -a;
                    BigInteger negAgain = -a;
                    return sum + again + neg + negAgain;
                }

                public static BigInteger RepeatedLoopInvariantSize(BigInteger[] items)
                {
                    BigInteger total = 0;
                    for (int i = 0; i < items.Length; i++)
                    {
                        total += items[i] + items.Length + items.Length;
                    }
                    return total;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, _, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        Assert.AreEqual(0, irCtx.CreateIrModule().VerifyStack().Count);

        var (optNef, optManifest, _) = irCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);

        var engine = new TestEngine(true);
        var contract = engine.Deploy<GvnLicmProxy>(optNef, optManifest);
        Assert.AreEqual((BigInteger)((10 + 3) + 2 * (10 + 3) - 20), contract.CopyAndCse(10, 3));
        Assert.AreEqual((BigInteger)((1 + 6) + (2 + 6) + (5 + 6)), contract.RepeatedLoopInvariantSize([1, 2, 5]));
        Assert.AreEqual((BigInteger)0, contract.RepeatedLoopInvariantSize([]));

        // Direct synthetic IR test for IrGvn stackification: `STLOC 0; PUSH2; LDLOC 0 -> PUSH2; SWAP`.
        IrInstruction[] stackifyIns =
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.STLOC0),
            new(3, 5, OpCode.PUSH2),
            new(4, 6, OpCode.LDLOC0),
            new(5, 7, OpCode.SUB),
            new(6, 8, OpCode.RET),
        ];
        IrBasicBlock stBlock = new(0, 0, 8, stackifyIns, isEntryBlock: true);
        IrFunction stFn = new("Stackify", IrFunctionKind.Ordinary, 0, true, 1, 1, 1, true, ContractParameterType.Integer, [stBlock]);
        var (optStFn, stRep) = IrOptimizer.OptimizeFunction(stFn);
        Assert.IsTrue(stRep.HasChanges);
        Assert.AreEqual(0, optStFn.LocalSlotCount);
        Assert.AreEqual(0, IrStackVerifier.Verify(optStFn).Count);
    }

    [TestMethod]
    public void SlotAllocatorColorsDisjointLiveRangesCoalescesMovesAndPreservesEntryNull()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class SlotColorContract : SmartContract
            {
                public static BigInteger SequentialScopes(BigInteger x)
                {
                    BigInteger acc = 0;
                    BigInteger t0 = x + 1; acc += t0 * t0 + t0;
                    BigInteger t1 = x + 2; acc += t1 * t1 + t1;
                    BigInteger t2 = x + 3; acc += t2 * t2 + t2;
                    BigInteger t3 = x + 4; acc += t3 * t3 + t3;
                    BigInteger t4 = x + 5; acc += t4 * t4 + t4;
                    BigInteger t5 = x + 6; acc += t5 * t5 + t5;
                    BigInteger t6 = x + 7; acc += t6 * t6 + t6;
                    BigInteger t7 = x + 8; acc += t7 * t7 + t7;
                    BigInteger t8 = x + 9; acc += t8 * t8 + t8;
                    return acc;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        IrFunction baseFn = baseCtx.CreateIrModule().Functions.Single(static f => f.AbiName == "sequentialScopes");
        Assert.IsGreaterThanOrEqualTo(9, baseFn.LocalSlotCount);

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        IrFunction optFn = irCtx.CreateIrModule().Functions.Single(static f => f.AbiName == "sequentialScopes");
        Assert.IsLessThanOrEqualTo(3, optFn.LocalSlotCount);
        Assert.AreEqual(0, irCtx.CreateIrModule().VerifyStack().Count);

        var (optNef, optManifest, _) = irCtx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<SlotColorProxy>(optNef, optManifest);
        BigInteger expected = 0;
        for (int k = 1; k <= 9; k++)
        {
            BigInteger t = 5 + k;
            expected += t * t + t;
        }
        Assert.AreEqual(expected, contract.SequentialScopes(5));

        // Soundness check: local 1 is NEVER written and relies on INITSLOT's default Null,
        // while local 0 is written and read before local 1. Slot allocator must NOT color them together.
        IrInstruction[] entryNullIns =
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 2, 0 }),
            new(1, 3, OpCode.PUSH5),
            new(2, 4, OpCode.STLOC0),
            new(3, 5, OpCode.LDLOC0),
            new(4, 6, OpCode.DROP),
            new(5, 7, OpCode.LDLOC1),
            new(6, 8, OpCode.ISNULL),
            new(7, 9, OpCode.RET),
        ];
        IrBasicBlock enBlock = new(0, 0, 9, entryNullIns, isEntryBlock: true);
        IrFunction enFn = new("EntryNullSoundness", IrFunctionKind.Ordinary, 0, true, 2, 0, 0, true, ContractParameterType.Boolean, [enBlock]);
        IrFunctionDataFlow enFlow = enFn.AnalyzeDataFlow();
        IrLoopInfo enLoops = enFn.BuildLoopInfo();
        var (coloredEnFn, _) = IrSlotAllocator.Allocate(enFn, enFlow, enLoops);
        Assert.AreEqual(2, coloredEnFn.LocalSlotCount, "Entry-live Null local must not share a slot with an earlier written local.");

        // Coalescing check: LDLOC 0; STLOC 1 with non-interfering live ranges coalesces into 1 slot and deletes move.
        IrInstruction[] coalIns =
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 2, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.INC),
            new(3, 5, OpCode.STLOC0),
            new(4, 6, OpCode.LDLOC0),
            new(5, 7, OpCode.STLOC1),
            new(6, 8, OpCode.LDLOC1),
            new(7, 9, OpCode.INC),
            new(8, 10, OpCode.RET),
        ];
        IrBasicBlock coalBlock = new(0, 0, 10, coalIns, isEntryBlock: true);
        IrFunction coalFn = new("CoalesceMove", IrFunctionKind.Ordinary, 0, true, 2, 1, 1, true, ContractParameterType.Integer, [coalBlock]);
        var (coloredCoal, coalRep) = IrSlotAllocator.Allocate(coalFn, coalFn.AnalyzeDataFlow(), coalFn.BuildLoopInfo());
        Assert.IsTrue(coalRep.HasChanges);
        Assert.AreEqual(1, coloredCoal.LocalSlotCount);
        Assert.AreEqual(0, IrStackVerifier.Verify(coloredCoal).Count);
    }

    [TestMethod]
    public void DevirtualizerAndMultiBlockInlinerCollapseDelegatesAndBranchyHelpers()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class DevirtInlineContract : SmartContract
            {
                private static BigInteger AddFive(BigInteger v) => v + 5;

                private static BigInteger ApplyDelegate(BigInteger x, Func<BigInteger, BigInteger> fn)
                    => fn(x) * 2;

                private static BigInteger BranchyPrivateHelper(BigInteger a, BigInteger b)
                {
                    BigInteger acc = 0;
                    if (a > b)
                        acc = a - b;
                    else
                        acc = b - a;
                    return acc + 10;
                }

                public static BigInteger RunAll(BigInteger n)
                {
                    Func<BigInteger, BigInteger> f = AddFive;
                    BigInteger d1 = f(n);
                    BigInteger d2 = ApplyDelegate(n, AddFive);
                    BigInteger loopSum = 0;
                    for (BigInteger i = 0; i < 3; i++)
                        loopSum += BranchyPrivateHelper(n + i, 2);
                    return d1 + d2 + loopSum;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, _, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        IrModule optMod = irCtx.CreateIrModule();
        Assert.AreEqual(0, optMod.VerifyStack().Count);
        // All monomorphic delegate CALLA sites were devirtualized and single-caller BranchyPrivateHelper was inlined.
        Assert.IsFalse(optMod.Functions.SelectMany(static f => f.BasicBlocks).SelectMany(static b => b.Instructions)
            .Any(static ins => ins.OpCode == OpCode.CALLA));
        Assert.IsFalse(optMod.Functions.Any(static f => f.Name.Contains("BranchyPrivateHelper", StringComparison.Ordinal)));

        var (optNef, optManifest, _) = irCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);

        var engine = new TestEngine(true);
        var contract = engine.Deploy<DevirtInlineProxy>(optNef, optManifest);
        BigInteger n = 3;
        BigInteger expected = (n + 5) + (n + 5) * 2 + (1 + 10) + (2 + 10) + (3 + 10);
        Assert.AreEqual(expected, contract.RunAll(n));
    }

    [TestMethod]
    public void TailMergerDeduplicatesIdenticalBlocksAndMergesCommonTerminatingSuffixes()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class TailMergeContract : SmartContract
            {
                public static BigInteger ValidateAndCompute(BigInteger code, BigInteger x)
                {
                    if (code == 1)
                        throw new Exception("invalid-request-payload");
                    if (code == 2)
                        throw new Exception("invalid-request-payload");
                    if (code == 3)
                        throw new Exception("invalid-request-payload");

                    if (code == 10)
                        return ((x + 1) * 3 + 7) ^ 15;
                    if (code == 20)
                        return ((x + 2) * 3 + 7) ^ 15;
                    return ((x + 3) * 3 + 7) ^ 15;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, _, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        Assert.AreEqual(0, irCtx.CreateIrModule().VerifyStack().Count);

        var (optNef, optManifest, _) = irCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);

        var engine = new TestEngine(true);
        var contract = engine.Deploy<TailMergeProxy>(optNef, optManifest);
        Assert.ThrowsExactly<TestException>(() => contract.ValidateAndCompute(1, 5));
        Assert.ThrowsExactly<TestException>(() => contract.ValidateAndCompute(2, 5));
        Assert.ThrowsExactly<TestException>(() => contract.ValidateAndCompute(3, 5));
        Assert.AreEqual((BigInteger)(((5 + 1) * 3 + 7) ^ 15), contract.ValidateAndCompute(10, 5));
        Assert.AreEqual((BigInteger)(((5 + 2) * 3 + 7) ^ 15), contract.ValidateAndCompute(20, 5));
        Assert.AreEqual((BigInteger)(((5 + 3) * 3 + 7) ^ 15), contract.ValidateAndCompute(99, 5));
    }

    [TestMethod]
    public void OutlinerExtractsRepeatedColdWraparoundPathsAndHotStaticSlotsReorder()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class OutlineAndHotStaticContract : SmartContract
            {
                private static BigInteger s0 = 0;
                private static BigInteger s1 = 0;
                private static BigInteger s2 = 0;
                private static BigInteger s3 = 0;
                private static BigInteger s4 = 0;
                private static BigInteger s5 = 0;
                private static BigInteger s6 = 0;
                private static BigInteger s7 = 0;
                private static BigInteger sHot = 10;

                public static int MultiWrap(int a, int b, int c)
                {
                    int r1 = unchecked(a + b);
                    int r2 = unchecked(r1 + c);
                    int r3 = unchecked(r2 - a);
                    int r4 = unchecked(r3 * 3);
                    return r4;
                }

                public static BigInteger TouchHotStatic(BigInteger delta)
                {
                    s0 += 1; s1 += 1; s2 += 1; s3 += 1; s4 += 1; s5 += 1; s6 += 1; s7 += 1;
                    sHot += delta;
                    sHot += delta;
                    sHot += delta;
                    sHot += delta;
                    sHot += delta;
                    return sHot + s0 + s1 + s2 + s3 + s4 + s5 + s6 + s7;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, _, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        // Verify cold wraparound helper was synthesized, round-trips via CreateIrModule(), passes VerifyStack(),
        // and renders cleanly in CreateAssembly().
        IrModule optMod = irCtx.CreateIrModule();
        Assert.AreEqual(0, optMod.VerifyStack().Count);
        Assert.IsTrue(optMod.Functions.Any(static f => f.Kind == IrFunctionKind.OutlinedHelper));
        Assert.IsTrue(irCtx.CreateAssembly().Contains("(Outlined)"));

        // Verify sHot was promoted into a 1-byte static slot (< 7).
        IrSlotDescriptor hotDesc = optMod.StaticFields.Single(static f => f.Name.EndsWith(".sHot", StringComparison.Ordinal));
        Assert.IsLessThan((byte)7, hotDesc.Index);

        var (optNef, optManifest, optDebug) = irCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);
        Assert.IsTrue(((JArray)optDebug["static-variables"]!).Any(v => v!.AsString().StartsWith($"sHot,Integer,{hotDesc.Index}", StringComparison.Ordinal)));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<OutlineAndHotStaticProxy>(optNef, optManifest);

        // Verify exact 32-bit overflow wraparound semantics through the outlined helper!
        Assert.AreEqual((BigInteger)unchecked(((int.MaxValue + 1) + 0 - int.MaxValue) * 3), contract.MultiWrap(int.MaxValue, 1, 0));
        Assert.AreEqual((BigInteger)unchecked(((100 + 200) + 300 - 100) * 3), contract.MultiWrap(100, 200, 300));
        Assert.AreEqual((BigInteger)(10 + 5 * 7 + 8), contract.TouchHotStatic(7));
    }

    [TestMethod]
    public void SoundnessEdgeCasesAcrossInlinerGvnDevirtualizerAndOutlinerHold()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public struct MutablePair
            {
                public BigInteger X;
            }

            public class ExtremeSoundnessContract : SmartContract
            {
                private readonly BigInteger _instanceVal;
                private static readonly BigInteger StaticA;
                private static readonly BigInteger StaticB;
                private static readonly Func<BigInteger>[] ReversedTable = [ReturnTen, ReturnTwenty];

                static ExtremeSoundnessContract()
                {
                    StaticA = 1;
                    BigInteger first = StaticA + 10;
                    StaticA = 5;
                    BigInteger second = StaticA + 10;
                    StaticB = first * 100 + second;
                }

                public ExtremeSoundnessContract()
                {
                    BigInteger seed = Runtime.Time;
                    if (seed > 0)
                        _instanceVal = 42;
                    else
                        _instanceVal = 7;
                }

                private static BigInteger ReturnTen() => 10;
                private static BigInteger ReturnTwenty() => 20;

                // Exercises 0-param AbiForwarder tail-jump soundness (must not double-INITSLOT).
                public BigInteger ReadInstanceValue() => _instanceVal;

                // Exercises static initializer read-only static GVN soundness.
                public static BigInteger ReadStaticB() => StaticB;

                // Exercises Map.Count across SETITEM (GVN must not CSE stale Map SIZE).
                public static BigInteger CheckMapCountAcrossSetItem()
                {
                    Map<BigInteger, BigInteger> m = new();
                    BigInteger before = m.Count;
                    m[1] = 99;
                    BigInteger after = m.Count;
                    return before * 10 + after;
                }

                // Exercises mutable Struct equality across SETITEM (GVN must not CSE stale Struct EQUAL).
                public static BigInteger CheckStructEqualityAcrossMutation()
                {
                    MutablePair a = new() { X = 1 };
                    MutablePair b = new() { X = 1 };
                    bool eqBefore = a.Equals(b);
                    a.X = 2;
                    bool eqAfter = a.Equals(b);
                    return (eqBefore ? 10 : 0) + (eqAfter ? 1 : 0);
                }

                // Exercises REVERSEITEMS on static delegate array (Devirtualizer must not freeze index 0).
                public static BigInteger CheckReversedVtable()
                {
                    Array.Reverse(ReversedTable);
                    return ReversedTable[0]();
                }
            }
            """;

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        Assert.AreEqual(0, irCtx.CreateIrModule().VerifyStack().Count);

        var (optNef, optManifest, _) = irCtx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<ExtremeSoundnessProxy>(optNef, optManifest);

        Assert.AreEqual((BigInteger)42, contract.ReadInstanceValue());
        Assert.AreEqual((BigInteger)1115, contract.ReadStaticB());
        Assert.AreEqual((BigInteger)1, contract.CheckMapCountAcrossSetItem());
        Assert.AreEqual((BigInteger)10, contract.CheckStructEqualityAcrossMutation());
        Assert.AreEqual((BigInteger)20, contract.CheckReversedVtable());
    }

    public abstract class ExtremeSoundnessProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("readInstanceValue")]
        public abstract BigInteger? ReadInstanceValue();

        [DisplayName("readStaticB")]
        public abstract BigInteger? ReadStaticB();

        [DisplayName("checkMapCountAcrossSetItem")]
        public abstract BigInteger? CheckMapCountAcrossSetItem();

        [DisplayName("checkStructEqualityAcrossMutation")]
        public abstract BigInteger? CheckStructEqualityAcrossMutation();

        [DisplayName("checkReversedVtable")]
        public abstract BigInteger? CheckReversedVtable();
    }

    public abstract class GvnLicmProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("copyAndCse")]
        public abstract BigInteger? CopyAndCse(BigInteger a, BigInteger b);

        [DisplayName("repeatedLoopInvariantSize")]
        public abstract BigInteger? RepeatedLoopInvariantSize(object[] items);
    }

    public abstract class SlotColorProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sequentialScopes")]
        public abstract BigInteger? SequentialScopes(BigInteger x);
    }

    public abstract class DevirtInlineProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("runAll")]
        public abstract BigInteger? RunAll(BigInteger n);
    }

    public abstract class TailMergeProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("validateAndCompute")]
        public abstract BigInteger? ValidateAndCompute(BigInteger code, BigInteger x);
    }

    public abstract class OutlineAndHotStaticProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("multiWrap")]
        public abstract BigInteger? MultiWrap(BigInteger a, BigInteger b, BigInteger c);

        [DisplayName("touchHotStatic")]
        public abstract BigInteger? TouchHotStatic(BigInteger delta);
    }

    public abstract class RangeSampleProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sumBoundedLoop")]
        public abstract BigInteger? SumBoundedLoop();

        [DisplayName("sumArrayLengthLoop")]
        public abstract BigInteger? SumArrayLengthLoop(object[] items);

        [DisplayName("maskedArithmetic")]
        public abstract BigInteger? MaskedArithmetic(BigInteger a, BigInteger b);

        [DisplayName("uncheckedExternalIncrement")]
        public abstract BigInteger? UncheckedExternalIncrement(BigInteger x);

        [DisplayName("guardedIncrement")]
        public abstract BigInteger? GuardedIncrement(BigInteger x);

        [DisplayName("branchNarrowingNullAndRanges")]
        public abstract BigInteger? BranchNarrowingNullAndRanges(object? obj, bool flag, BigInteger n);

        [DisplayName("dynamicLoopWidening")]
        public abstract BigInteger? DynamicLoopWidening(BigInteger limit);

        [DisplayName("sqrtAndBoolConvert")]
        public abstract BigInteger? SqrtAndBoolConvert(BigInteger x, bool b);
    }

    public abstract class FoldAndReduceProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("foldEqualBytes")]
        public abstract bool? FoldEqualBytes();

        [DisplayName("foldNotEqualBytes")]
        public abstract bool? FoldNotEqualBytes();

        [DisplayName("foldByteLength")]
        public abstract BigInteger? FoldByteLength();

        [DisplayName("foldShifts")]
        public abstract BigInteger? FoldShifts();

        [DisplayName("shiftOverflowFaults")]
        public abstract BigInteger? ShiftOverflowFaults();

        [DisplayName("shiftNegativeFaults")]
        public abstract BigInteger? ShiftNegativeFaults();

        [DisplayName("strengthReduceUntyped")]
        public abstract BigInteger? StrengthReduceUntyped(BigInteger x);
    }

    public abstract class NoReturnProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("callAbortWithDeadTail")]
        public abstract BigInteger? CallAbortWithDeadTail(bool trigger);

        [DisplayName("catchAlwaysThrow")]
        public abstract BigInteger? CatchAlwaysThrow();

        [DisplayName("multiReturnSwitch")]
        public abstract BigInteger? MultiReturnSwitch(BigInteger x);
    }

    public abstract class PureStaticConstProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("multiply")]
        public abstract BigInteger? Multiply(BigInteger x);

        [DisplayName("getTag")]
        public abstract string? GetTag();
    }

    public abstract class MixedStaticProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("bumpTwice")]
        public abstract BigInteger? BumpTwice();

        [DisplayName("bump")]
        public abstract BigInteger? Bump();

        [DisplayName("bigA")]
        public abstract string? BigA();

        [DisplayName("bigB")]
        public abstract string? BigB();

        [DisplayName("mutateArray")]
        public abstract BigInteger? MutateArray(BigInteger v);
    }

    public abstract class StackBalanceRegressionProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("conditionalEmptyVoid")]
        public abstract BigInteger? ConditionalEmptyVoid(bool createObj);

        [DisplayName("stringBuilderRangeThrow")]
        public abstract string? StringBuilderRangeThrow(string s, BigInteger start, BigInteger length);

        [DisplayName("substringConstLenThrow")]
        public abstract string? SubstringConstLenThrow(string s, BigInteger start);
    }

    public abstract class IteratorAndSignersProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("seedAndCount")]
        public abstract BigInteger? SeedAndCount();

        [DisplayName("signerCount")]
        public abstract BigInteger? SignerCount();
    }

    public abstract class LeafInlineProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("compute")]
        public abstract BigInteger? Compute(BigInteger a, BigInteger b);
    }

    public abstract class IpaProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("runIpa")]
        public abstract BigInteger? RunIpa(BigInteger input);
    }

    public abstract class DepthAndFusionProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("nestedTrySum")]
        public abstract BigInteger? NestedTrySum(bool shouldThrow);

        [DisplayName("nullableLessThan")]
        public abstract bool? NullableLessThan(BigInteger? x);

        [DisplayName("sumTo")]
        public abstract BigInteger? SumTo(BigInteger n);
    }

    public abstract class DeadStoreProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("overwrittenInit")]
        public abstract BigInteger? OverwrittenInit(bool flag, BigInteger a, BigInteger b);

        [DisplayName("visibleInCatch")]
        public abstract BigInteger? VisibleInCatch(bool shouldThrow);
    }

    public abstract class MetadataStructProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("checkDefaultMetadataStructIsNull")]
        public abstract bool? CheckDefaultMetadataStructIsNull();

        [DisplayName("checkNativeIntAndLocalStruct")]
        public abstract BigInteger? CheckNativeIntAndLocalStruct(BigInteger x);
    }

    public abstract class SoundnessProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("checkByteArrayConvert")]
        public abstract bool? CheckByteArrayConvert();

        [DisplayName("checkFinallyClobber")]
        public abstract BigInteger? CheckFinallyClobber(bool earlyReturn);

        [DisplayName("checkTryCatchArgClobber")]
        public abstract BigInteger? CheckTryCatchArgClobber(object v);

        [DisplayName("checkStorageGetNull")]
        public abstract bool? CheckStorageGetNull();
    }

    public abstract class OptimizableProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("runPipeline")]
        public abstract BigInteger? RunPipeline(BigInteger x, bool flag);

        [DisplayName("runInstance")]
        public abstract BigInteger? RunInstance(BigInteger x);
    }

    public abstract class RichSampleProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("formatValidated")]
        public abstract string? FormatValidated(BigInteger n, UInt160 account);

        [DisplayName("addWithInstanceBias")]
        public abstract BigInteger? AddWithInstanceBias(BigInteger x);
    }
}
