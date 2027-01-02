// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.AdvancedPasses.cs file belongs to the neo project and is free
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
    public abstract class SeededDelegateProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")]
        public abstract BigInteger? Get();
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void SeededDelegateReturnsToSecondCall(CompilationOptions.OptimizationType optimization, bool noInline)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Probe : SmartContract
            {
                private static int Value() => 7;

                private static int Apply(Func<int> fn, int x)
                {
                    if (fn() > 0) return x;
                    throw new Exception();
                }

                public static int Get() => Apply(Value, 2) + Apply(Value, 3);
            }
            """;
        foreach (bool useNeoIr in new[] { false, true })
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            options.UseNeoIr = useNeoIr;
            options.NoInline = noInline;

            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            Assert.IsFalse(context.LastIrOptimizationReport?.RolledBackOnVerificationFailure ?? false);
            var (nef, manifest, _) = context.CreateResults();
            var deployed = new TestEngine(true).Deploy<SeededDelegateProxy>(nef, manifest);
            Assert.AreEqual(new BigInteger(5), deployed.Get());
        }
    }

    [TestMethod]
    public void Test_LeafInlining()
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
    public void Test_InterproceduralSummary()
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
        baseOptions.OptimizeIr = false;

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
    public void Test_StaticFieldPropagation()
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
        baseOpts.OptimizeIr = false;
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
    public void Test_DominatorAndLoops()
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
    public void Test_GvnAndLicm()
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
        baseOpts.OptimizeIr = false;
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
    public void Test_SlotAllocator()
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

        // Keep MIR from coalescing slots before the NeoIR allocator runs.
        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.UseMir = false;
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        baseOpts.OptimizeIr = false;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        IrFunction baseFn = baseCtx.CreateIrModule().Functions.Single(static f => f.AbiName == "sequentialScopes");
        Assert.IsGreaterThanOrEqualTo(9, baseFn.LocalSlotCount);

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseMir = false;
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
    public void Test_DevirtAndMultiInline()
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
        baseOpts.OptimizeIr = false;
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
    public void Test_TailMerger()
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
        baseOpts.OptimizeIr = false;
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
    public void Test_OutlinerAndHotStatics()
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
        baseOpts.OptimizeIr = false;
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
    public void Test_PassSoundnessEdges()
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

    [TestMethod]
    public void Test_OutlinerAndVirtualDevirt()
    {
        // 1. Unknown `x != null` must retain PUSHNULL; NOTEQUAL (an oversized ByteString left operand faults on NeoVM),
        //    while proven non-ByteString `NEWSTRUCT0; PUSHNULL; NOTEQUAL` rewrites to ISNULL; NOT with HasChanges == true.
        const string rewriteSource = """
            using Neo.SmartContract.Framework;

            public class RewriteOnlyContract : SmartContract
            {
                public static bool NotNull(object? x) => x != null;
            }
            """;
        CompilationOptions rwOpts = TestHelper.CreateDefaultOptions();
        rwOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        rwOpts.UseNeoIr = true;
        CompilationContext rwCtx = TestHelper.CompileSingleContract(rewriteSource, rwOpts);
        Assert.IsTrue(rwCtx.Success, string.Join(Environment.NewLine, rwCtx.Diagnostics));
        var rwIns = rwCtx.CreateIrModule().Functions.SelectMany(static f => f.BasicBlocks).SelectMany(static b => b.Instructions).ToList();
        Assert.IsTrue(rwIns.Any(static ins => ins.OpCode == OpCode.NOTEQUAL));
        Assert.IsFalse(rwIns.Any(static ins => ins.OpCode == OpCode.ISNULL));

        // PACKSTRUCT is not a pure single-push producer, so peephole rewrites PUSHNULL; NOTEQUAL -> ISNULL; NOT
        // directly (0 eliminated, 1 rewritten) rather than folding via DataFlow pure-producer replacement.
        IrBasicBlock rwBlock = new(0, 0, 5,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.PUSH1),
            new(2, 2, OpCode.PACKSTRUCT),
            new(3, 3, OpCode.PUSHNULL),
            new(4, 4, OpCode.NOTEQUAL),
            new(5, 5, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction rwFn = new("RewriteStructNotNull", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Boolean, [rwBlock]);
        (IrFunction rwOut, IrOptimizationReport rwRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(rwFn, static f => f.AnalyzeDataFlow());
        Assert.AreEqual(0, rwRep.InstructionsEliminated);
        Assert.AreEqual(1, rwRep.InstructionsRewritten);
        Assert.IsTrue(rwRep.HasChanges);
        Assert.IsTrue(rwOut.BasicBlocks[0].Instructions.Any(static ins => ins.OpCode == OpCode.ISNULL));

        // 2. Outlined __neoir_cold_0 appears in NEP-19 debugInfo["methods"] under All | NeoIr
        //    and does not overlap preceding method ranges.
        const string outlineSource = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class OutlinedDebugContract : SmartContract
            {
                public static int MultiWrap(int a, int b, int c)
                {
                    int r1 = unchecked(a + b);
                    int r2 = unchecked(r1 + c);
                    int r3 = unchecked(r2 - a);
                    int r4 = unchecked(r3 * 3);
                    return r4;
                }
            }
            """;
        CompilationOptions olOpts = TestHelper.CreateDefaultOptions();
        olOpts.Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr;
        olOpts.Debug = CompilationOptions.DebugType.Strict;
        CompilationContext olCtx = TestHelper.CompileSingleContract(outlineSource, olOpts);
        Assert.IsTrue(olCtx.Success, string.Join(Environment.NewLine, olCtx.Diagnostics));
        var (_, _, olDebug) = olCtx.CreateResults();
        JArray methods = (JArray)olDebug["methods"]!;
        JObject? coldEntry = methods.OfType<JObject>().FirstOrDefault(static m => m["id"]?.AsString()?.StartsWith("__neoir_cold_", StringComparison.Ordinal) == true);
        Assert.IsNotNull(coldEntry, "Outlined helper must be emitted in debugInfo['methods'].");
        int coldStart = int.Parse(coldEntry["range"]!.AsString().Split('-')[0]);
        foreach (JObject m in methods.OfType<JObject>())
        {
            if (ReferenceEquals(m, coldEntry))
                continue;
            int mEnd = int.Parse(m["range"]!.AsString().Split('-')[1]);
            Assert.IsLessThan(coldStart, mEnd, $"Method '{m["id"]}' range overlapped outlined helper start {coldStart}.");
        }

        // 3. Multi-block >=3-local helper inlining, single-caller SYSCALL leaf wrapper,
        //    suffix-trie tail merging across PC-relative CALLs, and closed-world virtual devirt.
        const string advancedSource = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class BaseCalc
            {
                public virtual BigInteger Eval(BigInteger x) => x + 10;
            }

            public class AdvancedAuditContract : SmartContract
            {
                private static BigInteger GetNow() => Runtime.Time;

                private static BigInteger ThreeLocalBranchy(BigInteger x, BigInteger y)
                {
                    BigInteger a = x + 1;
                    BigInteger b = y + 2;
                    BigInteger c = a * b;
                    return c > 10 ? c : a - b;
                }

                private static BigInteger SharedCallee(BigInteger v) => v * 3 + 1;

                public static BigInteger RunCombined(BigInteger code, BigInteger x)
                {
                    BaseCalc calc = new BaseCalc();
                    BigInteger virt = calc.Eval(x);
                    BigInteger inl = ThreeLocalBranchy(x, 4);
                    BigInteger now = GetNow();
                    if (code == 1)
                        return SharedCallee(x + 1) + virt + inl + (now >= 0 ? 0 : 1);
                    if (code == 2)
                        return SharedCallee(x + 2) + virt + inl + (now >= 0 ? 0 : 1);
                    return SharedCallee(x + 3) + virt + inl + (now >= 0 ? 0 : 1);
                }
            }
            """;

        CompilationOptions advOpts = TestHelper.CreateDefaultOptions();
        advOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        advOpts.UseNeoIr = true;
        CompilationContext advCtx = TestHelper.CompileSingleContract(advancedSource, advOpts);
        Assert.IsTrue(advCtx.Success, string.Join(Environment.NewLine, advCtx.Diagnostics));
        IrModule advMod = advCtx.CreateIrModule();
        Assert.AreEqual(0, advMod.VerifyStack().Count);
        Assert.IsFalse(advMod.Functions.Any(static f => f.Name.Contains("ThreeLocalBranchy", StringComparison.Ordinal)));
        Assert.IsFalse(advMod.Functions.Any(static f => f.Name.Contains("GetNow", StringComparison.Ordinal)));

        var (advNef, advManifest, _) = advCtx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<AdvancedAuditProxy>(advNef, advManifest);
        BigInteger x = 5;
        BigInteger virt = x + 10;
        BigInteger inl = (x + 1) * (4 + 2);
        Assert.AreEqual((BigInteger)((x + 1) * 3 + 1) + virt + inl, contract.RunCombined(1, x));
        Assert.AreEqual((BigInteger)((x + 2) * 3 + 1) + virt + inl, contract.RunCombined(2, x));
        Assert.AreEqual((BigInteger)((x + 3) * 3 + 1) + virt + inl, contract.RunCombined(9, x));

        // 4. IrDominatorTree EntryBlock loop-header dominance frontier & IrCallGraph dead-function PUSHA non-pollution.
        IrBasicBlock e0 = new(0, 0, 1, [new(0, 0, OpCode.LDARG0), new(1, 1, OpCode.JMPIF, branchTargetOffset: 10)], isEntryBlock: true);
        IrBasicBlock e1 = new(1, 10, 11, [new(2, 10, OpCode.PUSH1), new(3, 11, OpCode.JMP, branchTargetOffset: 0)]);
        IrBasicBlock e2 = new(2, 20, 20, [new(4, 20, OpCode.RET)]);
        e0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalTrue));
        e0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalFalse));
        e1.AddEdge(new IrControlFlowEdge(0, IrEdgeKind.UnconditionalBranch));
        IrFunction entryLoopFn = new("EntryLoop", IrFunctionKind.Ordinary, 0, false, 0, 1, 1, false, ContractParameterType.Void, [e0, e1, e2]);
        IrDominatorTree entryDom = entryLoopFn.BuildDominatorTree();
        CollectionAssert.Contains(entryDom.GetDominanceFrontier(1).ToArray(), 0);
        CollectionAssert.Contains(entryDom.GetDominanceFrontier(0).ToArray(), 0);

        IrBasicBlock liveHB = new(0, 100, 100, [new(0, 100, OpCode.RET)], isEntryBlock: true);
        IrFunction liveHelper = new("LiveHelper", IrFunctionKind.Ordinary, 100, false, 0, 0, 0, false, ContractParameterType.Void, [liveHB]);
        IrBasicBlock rootB = new(0, 0, 1,
        [
            new(0, 0, OpCode.CALL_L, branchTargetOffset: 100, callSignature: new IrCallSignature(0, false)) { TargetFunction = liveHelper },
            new(1, 1, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction rootFn = new("Root", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [rootB], isExported: true, abiName: "root");
        IrBasicBlock deadB = new(0, 200, 202,
        [
            new(0, 200, OpCode.PUSHA, branchTargetOffset: 100) { TargetFunction = liveHelper },
            new(1, 201, OpCode.DROP),
            new(2, 202, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction deadFn = new("Dead", IrFunctionKind.Ordinary, 200, false, 0, 0, 0, false, ContractParameterType.Void, [deadB]);
        IrCallGraph cg = new IrModule("DeadPushaMod", 0, [rootFn, liveHelper, deadFn]).BuildCallGraph();
        Assert.IsTrue(cg.IsReachable(liveHelper));
        Assert.IsFalse(cg.IsAddressTaken(liveHelper), "Dead function PUSHA must not mark a reachable helper address-taken.");
    }
}
