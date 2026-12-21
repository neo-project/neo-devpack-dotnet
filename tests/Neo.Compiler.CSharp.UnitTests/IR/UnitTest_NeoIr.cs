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
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Testing;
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
        var aliasCallas = aliasFunc.BasicBlocks.SelectMany(static b => b.Instructions).Where(static i => i.OpCode == OpCode.CALLA).ToArray();
        Assert.IsGreaterThanOrEqualTo(1, aliasCallas.Length);
        Assert.IsTrue(aliasCallas.All(static i => i.CallSignature is { ArgumentCount: 1, ReturnsValue: true }));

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
