// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.PeepholeAndControlFlow.cs file belongs to the neo project and is free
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

public partial class UnitTest_NeoIr
{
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

}
