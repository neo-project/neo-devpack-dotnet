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
