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
