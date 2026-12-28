// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.PriceOptimization.cs file belongs to the neo project and is free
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
using Neo.SmartContract.Testing;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests.IR;

public partial class UnitTest_NeoIr
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void FoldingWideIntegersDoesNotExpandScript(CompilationOptions.OptimizationType mode)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class WideConstant : SmartContract
            {
                public static BigInteger Run() { BigInteger value = 1; return value << 240; }
            }
            """;

        int Run(bool useIr)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = mode;
            options.UseNeoIr = useIr;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var (nef, manifest, _) = context.CreateResults();
            using var engine = RunBounded(nef.Script.AsMemory().ToArray(), [], manifest.Abi.GetMethod("run", 0)!.Offset);
            Assert.AreEqual(VMState.HALT, engine.State);
            Assert.AreEqual(BigInteger.One << 240, engine.ResultStack.Peek().GetInteger());
            if (useIr)
            {
                var comparison = context.CompareWithNeoIr();
                var (count, gas) = IrComparisonReporter.MeasureScript(nef);
                bool all = mode == CompilationOptions.OptimizationType.All;
                Assert.AreEqual(nef.Script.Length, all ? comparison.AllNeoIrBytes : comparison.BasicNeoIrBytes);
                Assert.AreEqual(count, all ? comparison.AllNeoIrInstructions : comparison.BasicNeoIrInstructions);
                Assert.AreEqual(gas, all ? comparison.AllNeoIrOpcodeGas : comparison.BasicNeoIrOpcodeGas);
                Assert.AreEqual(nef.Tokens.Length, all ? comparison.AllNeoIrTokens : comparison.BasicNeoIrTokens);
            }
            return nef.Script.Length;
        }

        Assert.IsLessThanOrEqualTo(Run(false), Run(true));
    }

    [TestMethod]
    public void BasePricesMatchRuntime()
    {
        TestEngine chain = new(true);
        using var engine = ApplicationEngine.Create(TriggerType.Application, null, chain.Storage.Snapshot, settings: chain.ProtocolSettings);
        foreach (OpCode op in Enum.GetValues<OpCode>())
        {
            RunStats stats = new();
            // The VM supplies a fixed operation length for these stack shuffles.
            stats.CollectOpLength(op switch
            {
                OpCode.ROT => 2,
                OpCode.REVERSE3 => 3,
                OpCode.REVERSE4 => 4,
                _ => 0,
            });
            // Use the buffer case for REVERSEITEMS, the lower of its two base weights.
            if (op == OpCode.REVERSEITEMS)
                stats.CollectType(StackItemType.Buffer);
            var cost = IrOpCodeCostModel.GetInstructionCost(op);
            Assert.AreEqual(ApplicationEngine.OpCodePriceTable[(byte)op], cost.GasPrice, op.ToString());
            Assert.AreEqual(engine.OpcodeV1(1, op, stats), cost.HuyaoWeight, op.ToString());
        }
    }

    [TestMethod]
    public void Test_OpCodeCostModel()
    {
        Assert.AreEqual(ApplicationEngine.OpCodePriceTable[(byte)OpCode.CONVERT], IrOpCodeCostModel.GetOpCodePrice(OpCode.CONVERT));
        Assert.AreEqual(ApplicationEngine.OpCodePriceTable[(byte)OpCode.EQUAL], IrOpCodeCostModel.GetOpCodePrice(OpCode.EQUAL));
        Assert.AreEqual(ApplicationEngine.OpCodePriceTable[(byte)OpCode.NUMEQUAL], IrOpCodeCostModel.GetOpCodePrice(OpCode.NUMEQUAL));
        Assert.AreEqual(ApplicationEngine.OpCodePriceTable[(byte)OpCode.NZ], IrOpCodeCostModel.GetOpCodePrice(OpCode.NZ));

        Assert.AreEqual(1610, IrOpCodeCostModel.GetHuyaoBaseWeight(OpCode.CONVERT));
        Assert.AreEqual(1610, IrOpCodeCostModel.GetHuyaoBaseWeight(OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }));
        Assert.AreEqual(1610, IrOpCodeCostModel.GetConversionCost(IrValueKind.Integer, StackItemType.Buffer).HuyaoWeight);
        Assert.AreEqual(1610, IrOpCodeCostModel.GetConversionCost(IrValueKind.Buffer, StackItemType.Buffer).HuyaoWeight);
        Assert.AreEqual(3417, IrOpCodeCostModel.GetConversionCost(IrValueKind.ByteString, StackItemType.Buffer).HuyaoWeight);
        Assert.AreEqual(3417, IrOpCodeCostModel.GetConversionCost(IrValueKind.Buffer, StackItemType.ByteString).HuyaoWeight);
        Assert.AreEqual(3218, IrOpCodeCostModel.GetConversionCost(IrValueKind.Array, StackItemType.Struct).HuyaoWeight);
        Assert.AreEqual(3218, IrOpCodeCostModel.GetConversionCost(IrValueKind.Struct, StackItemType.Array).HuyaoWeight);
        Assert.AreEqual(1610, IrOpCodeCostModel.GetHuyaoBaseWeight(OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }));
        Assert.AreEqual(1702 + 160 * 5, IrOpCodeCostModel.GetHuyaoBaseWeight(OpCode.INITSLOT, new byte[] { 2, 3 }));
        Assert.AreEqual(1702 + 160 * 2, IrOpCodeCostModel.GetHuyaoBaseWeight(OpCode.INITSSLOT, new byte[] { 2 }));
        Assert.AreEqual(1253, IrOpCodeCostModel.GetHuyaoBaseWeight(OpCode.NZ));

        IrSequenceCost convCost = IrOpCodeCostModel.GetInstructionCost(OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean });
        IrSequenceCost nzCost = IrOpCodeCostModel.GetInstructionCost(OpCode.NZ);
        IrSequenceCost eqCost = IrOpCodeCostModel.GetInstructionCost(OpCode.EQUAL);
        IrSequenceCost numEqCost = IrOpCodeCostModel.GetInstructionCost(OpCode.NUMEQUAL);
        IrSequenceCost push2AddCost = IrOpCodeCostModel.GetInstructionCost(OpCode.PUSH2) + IrOpCodeCostModel.GetInstructionCost(OpCode.ADD);
        IrSequenceCost incIncCost = IrOpCodeCostModel.GetInstructionCost(OpCode.INC) + IrOpCodeCostModel.GetInstructionCost(OpCode.INC);

        Assert.IsTrue(nzCost.IsStrictlyCheaperThan(convCost));
        Assert.IsFalse(convCost.IsStrictlyCheaperThan(nzCost));
        // Standalone EQUAL vs NUMEQUAL disagrees across eras, so neither Pareto-dominates the other.
        Assert.IsFalse(numEqCost.IsStrictlyCheaperThan(eqCost));
        Assert.IsFalse(eqCost.IsStrictlyCheaperThan(numEqCost));
        // INC;INC regresses Huyao weight compared to PUSH2;ADD.
        Assert.IsFalse(incIncCost.IsStrictlyCheaperThan(push2AddCost));
        Assert.AreEqual(
            convCost - nzCost,
            new IrSequenceCost(convCost.GasPrice - nzCost.GasPrice, convCost.HuyaoWeight - nzCost.HuyaoWeight, convCost.ByteSize - nzCost.ByteSize, 0));

        string cheapest = IrOpCodeCostModel.SelectCheapest(
        [
            ("convert", convCost),
            ("push2_add", push2AddCost),
            ("nz", nzCost),
        ]);
        Assert.AreEqual("nz", cheapest);
        Assert.ThrowsExactly<ArgumentException>(static () => IrOpCodeCostModel.SelectCheapest<string>([]));

        // Verify CompareTo tie-breakers and MeasureSequence(ReadOnlySpan<IrInstruction>).
        Assert.IsTrue(new IrSequenceCost(1, 100, 1, 1).CompareTo(new IrSequenceCost(2, 100, 1, 1)) < 0);
        Assert.IsTrue(new IrSequenceCost(1, 100, 1, 1).CompareTo(new IrSequenceCost(1, 100, 2, 1)) < 0);
        Assert.IsTrue(new IrSequenceCost(1, 100, 1, 1).CompareTo(new IrSequenceCost(1, 100, 1, 2)) < 0);
        ReadOnlySpan<IrInstruction> seqSpan = [new(0, 0, OpCode.PUSH1), new(1, 1, OpCode.NZ)];
        IrSequenceCost spanCost = IrOpCodeCostModel.MeasureSequence(seqSpan);
        Assert.AreEqual(2, spanCost.InstructionCount);
        Assert.AreEqual(2, spanCost.ByteSize);
        Assert.AreEqual(5, spanCost.GasPrice);
        Assert.AreEqual(2187 + 1253, spanCost.HuyaoWeight);

        // Verify EstimateCallOverheadGas and OpcodeGasBefore/After report formatting.
        IrBasicBlock calleeB = new(0, 0, 4,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction callee = new("Callee", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Integer, [calleeB]);
        Assert.AreEqual(
            IrOpCodeCostModel.GetOpCodePrice(OpCode.CALL) + IrOpCodeCostModel.GetOpCodePrice(OpCode.INITSLOT),
            IrOpCodeCostModel.EstimateCallOverheadGas(callee));

        IrBasicBlock modB = new(0, 0, 5,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(2, 3, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction modFn = new("main", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Boolean, [modB], isExported: true, abiName: "main");
        IrModule mod = new("GasReportMod", 0, [modFn]);
        (_, IrOptimizationReport rep) = mod.Optimize();
        Assert.IsTrue(rep.OpcodeGasBefore > rep.OpcodeGasAfter);
        Assert.IsTrue(rep.OpcodeGasSaved > 0);
        IrOptimizationReport withBytes = rep with { ScriptBytesBefore = 10, ScriptBytesAfter = 5, InstructionsBefore = 3, InstructionsAfter = 2 };
        StringAssert.Contains(withBytes.FormatMetricsSummary(verified: true), "datoshi");
    }

    public abstract class PriceGuidedProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("boolEq")]
        public abstract BigInteger? BoolEq(BigInteger? a, BigInteger? b);
        [System.ComponentModel.DisplayName("addTwo")]
        public abstract BigInteger? AddTwo(BigInteger? x);
        [System.ComponentModel.DisplayName("mulSixtyFour")]
        public abstract BigInteger? MulSixtyFour(BigInteger? x);
        [System.ComponentModel.DisplayName("emptyArray")]
        public abstract IList<object>? EmptyArray();
        [System.ComponentModel.DisplayName("chainConcat")]
        public abstract string? ChainConcat(string? s1, string? s2, string? s3);
        [System.ComponentModel.DisplayName("interpolatedLog")]
        public abstract BigInteger? InterpolatedLog(string? name);
        [System.ComponentModel.DisplayName("constBytePrefixGet")]
        public abstract bool? ConstBytePrefixGet();
        [System.ComponentModel.DisplayName("boolToInt")]
        public abstract BigInteger? BoolToInt(bool? flag);
        [System.ComponentModel.DisplayName("switchDispatch")]
        public abstract BigInteger? SwitchDispatch(BigInteger? x);
    }

    [TestMethod]
    public void Test_PriceGuidedGasSavings()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class PriceGuidedContract : SmartContract
            {
                public static int BoolEq(BigInteger a, BigInteger b) => (a > 0) == (b > 0) ? 11 : 22;

                public static BigInteger AddTwo(BigInteger x) => x + 2;

                public static BigInteger MulSixtyFour(BigInteger x) => (x + 1) * 64;

                public static int[] EmptyArray() => new int[0];

                public static string ChainConcat(string s1, string s2, string s3) => "a" + s1 + s2 + s3;

                public static int InterpolatedLog(string name)
                {
                    Runtime.Log($"hi:{name}!");
                    return 1;
                }

                public static bool ConstBytePrefixGet()
                {
                    byte[] prefix = new byte[] { 0x01, 0x02 };
                    return Storage.Get(Storage.CurrentContext, prefix) is null;
                }

                public static BigInteger BoolToInt(bool flag) => flag ? 1 : 0;

                public static int SwitchDispatch(int x)
                {
                    switch (x)
                    {
                        case 1: return 10;
                        case 2: return 20;
                        case 3: return 30;
                        default: return -1;
                    }
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        baseOpts.UseNeoIr = false;

        CompilationOptions optOpts = TestHelper.CreateDefaultOptions();
        optOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        optOpts.UseNeoIr = true;

        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        CompilationContext optCtx = TestHelper.CompileSingleContract(source, optOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        Assert.IsTrue(optCtx.Success, string.Join(Environment.NewLine, optCtx.Diagnostics));

        var baseNef = baseCtx.CreateExecutable();
        var baseManifest = baseCtx.CreateManifest();
        var optNef = optCtx.CreateExecutable();
        var optManifest = optCtx.CreateManifest();

        Assert.IsTrue(IrComparisonReporter.MeasureScript(optNef).OpcodeGas < IrComparisonReporter.MeasureScript(baseNef).OpcodeGas);

        TestEngine baseEngine = new(true);
        PriceGuidedProxy baseContract = baseEngine.Deploy<PriceGuidedProxy>(baseNef, baseManifest);
        TestEngine optEngine = new(true);
        PriceGuidedProxy optContract = optEngine.Deploy<PriceGuidedProxy>(optNef, optManifest);

        // Verify semantic equivalence and non-regression / strict reduction on TestEngine (Huyao pricing).
        BigInteger? bBool = baseContract.BoolEq(1, -1);
        long bBoolGas = baseEngine.FeeConsumed.Value;
        BigInteger? oBool = optContract.BoolEq(1, -1);
        long oBoolGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bBool, oBool);
        Assert.IsLessThan(bBoolGas, oBoolGas);

        BigInteger? bAdd = baseContract.AddTwo(40);
        long bAddGas = baseEngine.FeeConsumed.Value;
        BigInteger? oAdd = optContract.AddTwo(40);
        long oAddGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bAdd, oAdd);
        Assert.IsLessThanOrEqualTo(bAddGas, oAddGas);

        BigInteger? bMul = baseContract.MulSixtyFour(7);
        long bMulGas = baseEngine.FeeConsumed.Value;
        BigInteger? oMul = optContract.MulSixtyFour(7);
        long oMulGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bMul, oMul);
        Assert.IsLessThan(bMulGas, oMulGas);

        IList<object>? bArr = baseContract.EmptyArray();
        long bArrGas = baseEngine.FeeConsumed.Value;
        IList<object>? oArr = optContract.EmptyArray();
        long oArrGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bArr?.Count, oArr?.Count);
        Assert.IsLessThan(bArrGas, oArrGas);

        string? bConcat = baseContract.ChainConcat("b", "c", "d");
        long bConcatGas = baseEngine.FeeConsumed.Value;
        string? oConcat = optContract.ChainConcat("b", "c", "d");
        long oConcatGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bConcat, oConcat);
        Assert.IsLessThan(bConcatGas, oConcatGas);

        BigInteger? bLog = baseContract.InterpolatedLog("neo");
        long bLogGas = baseEngine.FeeConsumed.Value;
        BigInteger? oLog = optContract.InterpolatedLog("neo");
        long oLogGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bLog, oLog);
        Assert.IsLessThan(bLogGas, oLogGas);

        bool? bPrefix = baseContract.ConstBytePrefixGet();
        long bPrefixGas = baseEngine.FeeConsumed.Value;
        bool? oPrefix = optContract.ConstBytePrefixGet();
        long oPrefixGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bPrefix, oPrefix);
        Assert.IsLessThan(bPrefixGas, oPrefixGas);

        BigInteger? bSw = baseContract.SwitchDispatch(3);
        long bSwGas = baseEngine.FeeConsumed.Value;
        BigInteger? oSw = optContract.SwitchDispatch(3);
        long oSwGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bSw, oSw);
        Assert.IsLessThanOrEqualTo(bSwGas, oSwGas);

        BigInteger? bBoolInt = baseContract.BoolToInt(true);
        long bBoolIntGas = baseEngine.FeeConsumed.Value;
        BigInteger? oBoolInt = optContract.BoolToInt(true);
        long oBoolIntGas = optEngine.FeeConsumed.Value;
        Assert.AreEqual(bBoolInt, oBoolInt);
        Assert.IsLessThanOrEqualTo(bBoolIntGas, oBoolIntGas);
    }

    [TestMethod]
    public void Test_PriceGuidedConvertRules()
    {
        static (IrFunction Fn, IrOptimizationReport Rep) RunPrice(IrFunction fn, IReadOnlyList<IrSlotValue>? seedArgs = null)
            => IrPriceGuidedRewriter.RewriteCheapest(fn, f => IrDataFlow.Analyze(f, seedArgs));

        // 1. All-8-kind identity CONVERT elimination in IrPeepholeOptimizer.
        IrBasicBlock idB = new(0, 0, 30,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 8 }),
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }), new(3, 6, OpCode.DROP),
            new(4, 7, OpCode.LDARG1), new(5, 8, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(6, 10, OpCode.DROP),
            new(7, 11, OpCode.LDARG2), new(8, 12, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }), new(9, 14, OpCode.DROP),
            new(10, 15, OpCode.LDARG3), new(11, 16, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }), new(12, 18, OpCode.DROP),
            new(13, 19, OpCode.LDARG4), new(14, 20, OpCode.CONVERT, new byte[] { (byte)StackItemType.Array }), new(15, 22, OpCode.DROP),
            new(16, 23, OpCode.LDARG5), new(17, 24, OpCode.CONVERT, new byte[] { (byte)StackItemType.Struct }), new(18, 26, OpCode.DROP),
            new(19, 27, OpCode.LDARG6), new(20, 28, OpCode.CONVERT, new byte[] { (byte)StackItemType.Map }), new(21, 30, OpCode.DROP),
            new(22, 31, OpCode.LDARG, new byte[] { 7 }), new(23, 33, OpCode.CONVERT, new byte[] { (byte)StackItemType.InteropInterface }),
            new(24, 35, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction idFn = new("IdentityConverts", IrFunctionKind.Ordinary, 0, true, 0, 8, 8, true, ContractParameterType.Any, [idB]);
        (IrFunction idOut, IrOptimizationReport idRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(idFn, f => IrDataFlow.Analyze(f,
        [
            new IrSlotValue(IrValueKind.Boolean),
            new IrSlotValue(IrValueKind.Integer),
            new IrSlotValue(IrValueKind.ByteString),
            new IrSlotValue(IrValueKind.Buffer),
            new IrSlotValue(IrValueKind.Array),
            new IrSlotValue(IrValueKind.Struct),
            new IrSlotValue(IrValueKind.Map),
            new IrSlotValue(IrValueKind.InteropInterface),
        ]));
        Assert.AreEqual(8, idRep.RedundantConversionsRemoved);
        Assert.IsFalse(idOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.CONVERT));

        // 1b. Identity CONVERT also removed directly inside IrPriceGuidedRewriter.
        (IrFunction idPriceOut, IrOptimizationReport idPriceRep) = RunPrice(idFn,
        [
            new IrSlotValue(IrValueKind.Boolean),
            new IrSlotValue(IrValueKind.Integer),
            new IrSlotValue(IrValueKind.ByteString),
            new IrSlotValue(IrValueKind.Buffer),
            new IrSlotValue(IrValueKind.Array),
            new IrSlotValue(IrValueKind.Struct),
            new IrSlotValue(IrValueKind.Map),
            new IrSlotValue(IrValueKind.InteropInterface),
        ]);
        Assert.AreEqual(8, idPriceRep.RedundantConversionsRemoved);
        Assert.IsFalse(idPriceOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.CONVERT));

        // 2. Null->drop, constant folding (PUSHT/PUSHF->Int/BS, PUSH0/PUSH5->BS, PUSHDATA1->Int, truthy Array/BS->Bool),
        //    and surviving Integer->CONVERT Boolean->NZ.
        IrBasicBlock convB = new(0, 0, 45,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 3 }),
            new(1, 3, OpCode.PUSHNULL), new(2, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }), new(3, 6, OpCode.DROP),
            new(4, 7, OpCode.PUSHT), new(5, 8, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(6, 10, OpCode.DROP),
            new(7, 11, OpCode.PUSHF), new(8, 12, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }), new(9, 14, OpCode.DROP),
            new(10, 15, OpCode.PUSH0), new(11, 16, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }), new(12, 18, OpCode.DROP),
            new(13, 19, OpCode.PUSH5), new(14, 20, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }), new(15, 22, OpCode.DROP),
            new(16, 23, OpCode.PUSHDATA1, new byte[] { 0x01, 0x07 }), new(17, 26, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(18, 28, OpCode.DROP),
            new(19, 29, OpCode.PUSHDATA1, new byte[] { 0x02, 0x00, 0x01 }), new(20, 33, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }), new(21, 35, OpCode.DROP),
            new(22, 36, OpCode.PUSH1), new(23, 37, OpCode.PUSH1), new(24, 38, OpCode.PACK), new(25, 39, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }), new(26, 41, OpCode.DROP),
            new(27, 42, OpCode.LDARG0), new(28, 43, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(29, 45, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction convFn = new("ConvFolds", IrFunctionKind.Ordinary, 0, true, 0, 3, 3, true, ContractParameterType.Boolean, [convB]);
        (IrFunction convOut, IrOptimizationReport convRep) = RunPrice(convFn,
            [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Boolean), new IrSlotValue(IrValueKind.Array)]);
        Assert.AreEqual(9, convRep.RedundantConversionsRemoved);
        var convOps = convOut.BasicBlocks[0].Instructions;
        Assert.IsFalse(convOps.Any(static i => i.OpCode == OpCode.CONVERT));
        Assert.IsTrue(convOps.Any(static i => i.OpCode == OpCode.NZ));
        // PUSH0 -> CONVERT ByteString must produce empty 0-byte PUSHDATA1 [0x00].
        Assert.IsTrue(convOps.Any(static i => i.OpCode == OpCode.PUSHDATA1 && i.Operand.Length == 1 && i.Operand.Span[0] == 0));

        // 3. Consumer-driven CONVERT Boolean elision (multi-use non-faulting & adjacent Unknown->JMPIF),
        //    Boolean->CONVERT Integer before ADD/LT, adjacent ByteString->CONVERT Integer before INC/ADD.
        IrBasicBlock thenB = new(1, 40, 41, [new(30, 40, OpCode.PUSH1), new(31, 41, OpCode.RET)], isEntryBlock: false);
        IrBasicBlock elseB = new(2, 42, 43, [new(32, 42, OpCode.PUSH0), new(33, 43, OpCode.RET)], isEntryBlock: false);
        IrBasicBlock consB = new(0, 0, 39,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 3 }),
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(3, 6, OpCode.PUSH1), new(4, 7, OpCode.ADD), new(5, 8, OpCode.DROP),
            new(6, 9, OpCode.LDARG0), new(7, 10, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(8, 12, OpCode.PUSH1), new(9, 13, OpCode.LT), new(10, 14, OpCode.DROP),
            new(11, 15, OpCode.LDARG1), new(12, 16, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(13, 18, OpCode.INC), new(14, 19, OpCode.DROP),
            new(15, 20, OpCode.PUSH1), new(16, 21, OpCode.LDARG1), new(17, 22, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(18, 24, OpCode.ADD), new(19, 25, OpCode.DROP),
            new(20, 26, OpCode.LDARG2), new(21, 27, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(22, 29, OpCode.JMPIF, branchTargetOffset: 40),
        ], isEntryBlock: true);
        IrBuilder.WireBlockEdges([consB, thenB, elseB]);
        IrFunction consFn = new("ConsumerElision", IrFunctionKind.Ordinary, 0, true, 0, 3, 3, true, ContractParameterType.Integer, [consB, thenB, elseB]);
        (IrFunction consOut, IrOptimizationReport consRep) = RunPrice(consFn,
            [new IrSlotValue(IrValueKind.Boolean), new IrSlotValue(IrValueKind.ByteString), new IrSlotValue(IrValueKind.Unknown)]);
        Assert.AreEqual(5, consRep.RedundantConversionsRemoved);
        Assert.IsFalse(consOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.CONVERT));

        // 3b. Non-faulting CONVERT Boolean before ASSERTMSG/CONVERT Boolean/SYSCALL,
        //     and span CONVERT before SUBSTR/MEMCPY/SYSCALL/ASSERTMSG.
        byte[] logHash = BitConverter.GetBytes(ApplicationEngine.System_Runtime_Log.Hash);
        byte[] getHash = BitConverter.GetBytes(ApplicationEngine.System_Storage_Get.Hash);
        byte[] getCtxHash = BitConverter.GetBytes(ApplicationEngine.System_Storage_GetContext.Hash);
        IrBasicBlock extB = new(0, 0, 60,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 3 }),
            // Non-faulting Integer -> CONVERT Boolean -> ASSERTMSG cond
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(3, 6, OpCode.PUSHDATA1, new byte[] { 1, 0x41 }), new(4, 9, OpCode.ASSERTMSG),
            // Non-faulting Integer -> CONVERT Boolean -> DUP -> CONVERT Boolean -> DROP; DROP
            new(5, 10, OpCode.LDARG0), new(6, 11, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(7, 13, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }), new(8, 15, OpCode.DROP),
            // ByteString -> CONVERT Buffer -> SUBSTR[0]
            new(9, 16, OpCode.LDARG1), new(10, 17, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(11, 19, OpCode.PUSH0), new(12, 20, OpCode.PUSH1), new(13, 21, OpCode.SUBSTR), new(14, 22, OpCode.DROP),
            // ByteString -> CONVERT Buffer -> MEMCPY src[2]
            new(15, 23, OpCode.PUSH1), new(16, 24, OpCode.NEWBUFFER), new(17, 25, OpCode.PUSH0),
            new(18, 26, OpCode.LDARG1), new(19, 27, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(20, 29, OpCode.PUSH0), new(21, 30, OpCode.PUSH1), new(22, 31, OpCode.MEMCPY),
            // ByteString -> CONVERT Buffer -> ASSERTMSG msg[1]
            new(23, 32, OpCode.PUSHT), new(24, 33, OpCode.LDARG1), new(25, 34, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(26, 36, OpCode.ASSERTMSG),
            // ByteString -> CONVERT Buffer -> SYSCALL System.Runtime.Log(string)
            new(27, 37, OpCode.LDARG1), new(28, 38, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(29, 40, OpCode.SYSCALL, logHash) { CallSignature = new IrCallSignature(1, false) },
            // ByteString -> CONVERT Buffer -> SYSCALL System.Storage.Get(ctx, byte[])
            new(30, 45, OpCode.LDARG1), new(31, 46, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(32, 48, OpCode.SYSCALL, getCtxHash) { CallSignature = new IrCallSignature(0, true) },
            new(33, 53, OpCode.SYSCALL, getHash) { CallSignature = new IrCallSignature(2, true) },
            // Invalid CONVERT target (Any) is left untouched.
            new(34, 58, OpCode.DROP), new(35, 59, OpCode.LDARG2), new(36, 60, OpCode.CONVERT, new byte[] { (byte)StackItemType.Any }),
            new(37, 62, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction extFn = new("ExtendedConsumers", IrFunctionKind.Ordinary, 0, true, 0, 3, 3, true, ContractParameterType.Any, [extB]);
        (IrFunction extOut, IrOptimizationReport extRep) = RunPrice(extFn,
            [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.ByteString), new IrSlotValue(IrValueKind.Unknown)]);
        Assert.AreEqual(8, extRep.RedundantConversionsRemoved);
        Assert.AreEqual(1, extOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.CONVERT));

        // 4. Unaliased Buffer->CONVERT ByteString, ByteString->CONVERT Buffer round-trip, and single-write STLOC forwarding.
        IrBasicBlock bufB = new(0, 0, 25,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.LDARG1), new(3, 5, OpCode.CAT),
            new(4, 6, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(5, 8, OpCode.SIZE), new(6, 9, OpCode.DROP),
            new(7, 10, OpCode.LDARG0),
            new(8, 11, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(9, 13, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(10, 15, OpCode.SIZE), new(11, 16, OpCode.DROP),
            new(12, 17, OpCode.LDARG0),
            new(13, 18, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(14, 20, OpCode.STLOC0),
            new(15, 21, OpCode.LDLOC0), new(16, 22, OpCode.SIZE), new(17, 23, OpCode.LDLOC0), new(18, 24, OpCode.SIZE), new(19, 25, OpCode.ADD),
            new(20, 26, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction bufFn = new("SpanRoundTripAndLocal", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Integer, [bufB]);
        (IrFunction bufOut, _) = RunPrice(bufFn, [new IrSlotValue(IrValueKind.ByteString), new IrSlotValue(IrValueKind.ByteString)]);
        // Second pass clears the second CONVERT of the ByteString -> Buffer -> ByteString round-trip.
        (bufOut, _) = RunPrice(bufOut, [new IrSlotValue(IrValueKind.ByteString), new IrSlotValue(IrValueKind.ByteString)]);
        Assert.IsFalse(bufOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.CONVERT));

        // 5. Negative soundness guards:
        //    - Buffer -> CONVERT Integer must NOT be elided (Buffer lacks GetInteger()).
        //    - ByteString -> CONVERT Integer before LT must NOT be elided (LT checks x1.IsNull before x2.GetInteger()).
        //    - Unknown -> CONVERT Boolean across an intervening STLOC before JMPIF must NOT be elided.
        //    - Mutated Buffer (NEWBUFFER; DUP; ... SETITEM; CONVERT ByteString) must NOT be elided.
        IrBasicBlock guardThen = new(1, 50, 51, [new(30, 50, OpCode.PUSH1), new(31, 51, OpCode.RET)], isEntryBlock: false);
        IrBasicBlock guardElse = new(2, 52, 53, [new(32, 52, OpCode.PUSH0), new(33, 53, OpCode.RET)], isEntryBlock: false);
        IrBasicBlock guardB = new(0, 0, 49,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 3 }),
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(3, 6, OpCode.INC), new(4, 7, OpCode.DROP),
            new(5, 8, OpCode.PUSH1), new(6, 9, OpCode.LDARG1), new(7, 10, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }), new(8, 12, OpCode.LT), new(9, 13, OpCode.DROP),
            new(10, 14, OpCode.PUSH1), new(11, 15, OpCode.NEWBUFFER), new(12, 16, OpCode.DUP), new(13, 17, OpCode.PUSH0), new(14, 18, OpCode.PUSH1), new(15, 19, OpCode.SETITEM),
            new(16, 20, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }), new(17, 22, OpCode.DROP),
            new(18, 23, OpCode.LDARG2), new(19, 24, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(20, 26, OpCode.STLOC0), new(21, 27, OpCode.LDLOC0),
            new(22, 28, OpCode.JMPIF, branchTargetOffset: 50),
        ], isEntryBlock: true);
        IrBuilder.WireBlockEdges([guardB, guardThen, guardElse]);
        IrFunction guardFn = new("ConvertSoundnessGuards", IrFunctionKind.Ordinary, 0, true, 1, 3, 3, true, ContractParameterType.Integer, [guardB, guardThen, guardElse]);
        (IrFunction guardOut, IrOptimizationReport guardRep) = RunPrice(guardFn,
            [new IrSlotValue(IrValueKind.Buffer), new IrSlotValue(IrValueKind.ByteString), new IrSlotValue(IrValueKind.Unknown)]);
        Assert.AreEqual(0, guardRep.RedundantConversionsRemoved);
        Assert.AreEqual(4, guardOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.CONVERT));
    }

    [TestMethod]
    public void Test_PriceGuidedMathAndStack()
    {
        static (IrFunction Fn, IrOptimizationReport Rep) RunPrice(IrFunction fn, IReadOnlyList<IrSlotValue>? seedArgs = null)
            => IrPriceGuidedRewriter.RewriteCheapest(fn, f => IrDataFlow.Analyze(f, seedArgs));

        // 1. Boolean literal equality (trailing & leading), left PUSHNULL, and standalone homogeneous EQUAL kept on Huyao.
        IrBasicBlock eqB = new(0, 0, 30,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 3 }),
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.PUSHT), new(3, 5, OpCode.EQUAL), new(4, 6, OpCode.DROP),
            new(5, 7, OpCode.LDARG0), new(6, 8, OpCode.PUSHF), new(7, 9, OpCode.EQUAL), new(8, 10, OpCode.DROP),
            new(9, 11, OpCode.PUSHT), new(10, 12, OpCode.LDARG0), new(11, 13, OpCode.EQUAL), new(12, 14, OpCode.DROP),
            new(13, 15, OpCode.PUSHF), new(14, 16, OpCode.LDARG0), new(15, 17, OpCode.EQUAL), new(16, 18, OpCode.DROP),
            new(17, 19, OpCode.PUSHNULL), new(18, 20, OpCode.LDARG2), new(19, 21, OpCode.EQUAL), new(20, 22, OpCode.DROP),
            new(21, 23, OpCode.PUSHNULL), new(22, 24, OpCode.LDARG2), new(23, 25, OpCode.NOTEQUAL), new(24, 26, OpCode.DROP),
            new(25, 27, OpCode.LDARG1), new(26, 28, OpCode.LDARG1), new(27, 29, OpCode.EQUAL),
            new(28, 30, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction eqFn = new("EqRules", IrFunctionKind.Ordinary, 0, true, 0, 3, 3, true, ContractParameterType.Boolean, [eqB]);
        (IrFunction eqOut, _) = RunPrice(eqFn,
            [new IrSlotValue(IrValueKind.Boolean), new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Unknown)]);
        var eqOps = eqOut.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToList();
        Assert.AreEqual(1, eqOps.Count(static o => o == OpCode.EQUAL));
        Assert.AreEqual(0, eqOps.Count(static o => o == OpCode.NOTEQUAL));
        Assert.AreEqual(2, eqOps.Count(static o => o == OpCode.ISNULL));

        // 2. Homogeneous (Integer, Integer) and (Boolean, Boolean) EQUAL + JMPIF -> JMPEQ fusion,
        //    while mixed (Integer, Boolean) keeps EQUAL; JMPIF.
        IrBasicBlock ft1 = new(1, 20, 21, [new(10, 20, OpCode.PUSH1), new(11, 21, OpCode.RET)], isEntryBlock: false);
        IrBasicBlock ff1 = new(2, 22, 23, [new(12, 22, OpCode.PUSH0), new(13, 23, OpCode.RET)], isEntryBlock: false);
        IrBasicBlock fuseIntB = new(0, 0, 10,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.LDARG1), new(3, 5, OpCode.EQUAL),
            new(4, 6, OpCode.JMPIF, branchTargetOffset: 20),
        ], isEntryBlock: true);
        IrBuilder.WireBlockEdges([fuseIntB, ft1, ff1]);
        IrFunction fuseIntFn = new("FuseHomogEq", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer, [fuseIntB, ft1, ff1]);
        (IrFunction fuseIntOut, _) = IrPeepholeOptimizer.OptimizeBlockInstructions(fuseIntFn,
            f => IrDataFlow.Analyze(f, [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Integer)]));
        Assert.AreEqual(OpCode.JMPEQ, fuseIntOut.BasicBlocks[0].Instructions[^1].OpCode);

        (IrFunction mixedOut, _) = IrPeepholeOptimizer.OptimizeBlockInstructions(fuseIntFn,
            f => IrDataFlow.Analyze(f, [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Boolean)]));
        Assert.AreEqual(OpCode.JMPIF, mixedOut.BasicBlocks[0].Instructions[^1].OpCode);
        Assert.IsTrue(mixedOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.EQUAL));

        // 3. POW 0/1/2, power-of-2 *64->SHL, non-negative /64->SHR, %16->PUSH15;AND, %64->PUSHINT8 63;AND,
        //    signed /64 non-rewrite guard, and Huyao *4 keeping PUSH4;MUL.
        IrBasicBlock arB = new(0, 0, 50,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.PUSH0), new(3, 5, OpCode.POW), new(4, 6, OpCode.DROP),
            new(5, 7, OpCode.LDARG0), new(6, 8, OpCode.PUSH1), new(7, 9, OpCode.POW), new(8, 10, OpCode.DROP),
            new(9, 11, OpCode.LDARG0), new(10, 12, OpCode.PUSH2), new(11, 13, OpCode.POW), new(12, 14, OpCode.DROP),
            new(13, 15, OpCode.LDARG0), new(14, 16, OpCode.PUSHINT8, new byte[] { 64 }), new(15, 18, OpCode.MUL), new(16, 19, OpCode.DROP),
            new(17, 20, OpCode.LDARG0), new(18, 21, OpCode.PUSH4), new(19, 22, OpCode.MUL), new(20, 23, OpCode.DROP),
            new(21, 24, OpCode.LDARG1), new(22, 25, OpCode.PUSHINT8, new byte[] { 64 }), new(23, 27, OpCode.DIV), new(24, 28, OpCode.DROP),
            new(25, 29, OpCode.LDARG1), new(26, 30, OpCode.PUSHINT8, new byte[] { 16 }), new(27, 32, OpCode.MOD), new(28, 33, OpCode.DROP),
            new(29, 34, OpCode.LDARG1), new(30, 35, OpCode.PUSHINT8, new byte[] { 64 }), new(31, 37, OpCode.MOD), new(32, 38, OpCode.DROP),
            // Signed (possibly negative) arg0 / 64 must NOT rewrite to SHR.
            new(33, 39, OpCode.LDARG0), new(34, 40, OpCode.PUSHINT8, new byte[] { 64 }), new(35, 42, OpCode.DIV),
            new(36, 43, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction arFn = new("ArithRules", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer, [arB]);
        (IrFunction arOut, _) = RunPrice(arFn,
            [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Integer, IntRange: new IrIntRange(0, 1000))]);
        var arOps = arOut.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToList();
        Assert.IsFalse(arOps.Contains(OpCode.POW));
        Assert.IsTrue(arOps.Contains(OpCode.SHL));
        Assert.IsTrue(arOps.Contains(OpCode.SHR));
        Assert.AreEqual(2, arOps.Count(static o => o == OpCode.AND));
        Assert.AreEqual(0, arOps.Count(static o => o == OpCode.MOD));
        Assert.AreEqual(1, arOps.Count(static o => o == OpCode.DIV));
        // One MUL from x^2 (DUP;MUL) and one MUL kept from x*4.
        Assert.AreEqual(2, arOps.Count(static o => o == OpCode.MUL));

        // 4. Dynamic stack ops, typed empty array, non-minimal PUSHDATA4/2, and non-minimal PUSHINT128.
        byte[] push128Five = new byte[16];
        push128Five[0] = 5;
        IrBasicBlock stB = new(0, 0, 62,
        [
            new(0, 0, OpCode.PUSH1), new(1, 1, OpCode.PUSH2), new(2, 2, OpCode.PUSH3),
            new(3, 3, OpCode.PUSH0), new(4, 4, OpCode.ROLL),
            new(5, 5, OpCode.PUSH1), new(6, 6, OpCode.ROLL),
            new(7, 7, OpCode.PUSH2), new(8, 8, OpCode.ROLL),
            new(9, 9, OpCode.PUSH0), new(10, 10, OpCode.XDROP),
            new(11, 11, OpCode.PUSH1), new(12, 12, OpCode.XDROP),
            new(13, 13, OpCode.PUSH1), new(14, 14, OpCode.PUSH2), new(15, 15, OpCode.PUSH3), new(16, 16, OpCode.PUSH4),
            new(17, 17, OpCode.PUSH0), new(18, 18, OpCode.REVERSEN),
            new(19, 19, OpCode.PUSH1), new(20, 20, OpCode.REVERSEN),
            new(21, 21, OpCode.PUSH2), new(22, 22, OpCode.REVERSEN),
            new(23, 23, OpCode.PUSH3), new(24, 24, OpCode.REVERSEN),
            new(25, 25, OpCode.PUSH4), new(26, 26, OpCode.REVERSEN),
            new(27, 27, OpCode.PUSH0), new(28, 28, OpCode.PICK),
            new(29, 29, OpCode.PUSH1), new(30, 30, OpCode.PICK),
            new(31, 31, OpCode.PUSH0), new(32, 32, OpCode.NEWARRAY_T, new byte[] { (byte)StackItemType.Integer }),
            new(33, 34, OpCode.PUSHDATA4, new byte[] { 2, 0, 0, 0, 0x41, 0x42 }),
            new(34, 41, OpCode.PUSHDATA2, new byte[] { 1, 0, 0x43 }),
            new(35, 45, OpCode.PUSHINT128, push128Five),
            new(36, 62, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction stFn = new("StackAndPushRules", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [stB]);
        (IrFunction stOut, _) = RunPrice(stFn);
        var stOps = stOut.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToList();
        Assert.IsFalse(stOps.Contains(OpCode.ROLL));
        Assert.IsFalse(stOps.Contains(OpCode.XDROP));
        Assert.IsFalse(stOps.Contains(OpCode.REVERSEN));
        Assert.IsFalse(stOps.Contains(OpCode.PICK));
        Assert.IsFalse(stOps.Contains(OpCode.NEWARRAY_T));
        Assert.IsFalse(stOps.Contains(OpCode.PUSHDATA4));
        Assert.IsFalse(stOps.Contains(OpCode.PUSHDATA2));
        Assert.IsFalse(stOps.Contains(OpCode.PUSHINT128));
        Assert.IsTrue(stOps.Contains(OpCode.NEWARRAY0));
        Assert.IsTrue(stOps.Contains(OpCode.REVERSE3));
        Assert.IsTrue(stOps.Contains(OpCode.REVERSE4));
        Assert.AreEqual(2, stOps.Count(static o => o == OpCode.PUSHDATA1));

        // 5. IrGvn CSE for dominating immutable-result CONVERT.
        IrBasicBlock gvnConvB = new(0, 0, 15,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(3, 6, OpCode.STLOC0),
            new(4, 7, OpCode.LDARG0),
            new(5, 8, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(6, 10, OpCode.LDLOC0),
            new(7, 11, OpCode.CAT),
            new(8, 12, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction gvnConvFn = new("GvnConvertCse", IrFunctionKind.Ordinary, 0, true, 1, 1, 1, true, ContractParameterType.ByteArray, [gvnConvB]);
        (IrFunction gvnConvOut, IrOptimizationReport gvnConvRep) = RunGvn(gvnConvFn);
        Assert.IsTrue(gvnConvRep.InstructionsEliminated >= 1);
        Assert.AreEqual(1, gvnConvOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.CONVERT));
    }

    [TestMethod]
    public void Test_CostGuidedInlineAndGvn()
    {
        // 1. Multi-caller (3 sites) expensive leaves (CONVERT/SETITEM/CAT/CALLT) must NOT be inlined.
        static IrFunction MakeSingleBlockLeaf(string name, int offset, int paramCount, params IrInstruction[] body)
        {
            List<IrInstruction> ins = [new(0, offset, OpCode.INITSLOT, new byte[] { 0, (byte)paramCount })];
            int idx = 1;
            int off = offset + 3;
            foreach (IrInstruction b in body)
            {
                ins.Add(b.CloneWith(index: idx++, offset: off));
                off += Math.Max(1, 1 + b.Operand.Length);
            }
            ins.Add(new(idx, off, OpCode.RET));
            IrBasicBlock bb = new(0, offset, off, ins, isEntryBlock: true);
            return new IrFunction(name, IrFunctionKind.Ordinary, offset, true, 0, paramCount, paramCount, true, ContractParameterType.Any, [bb]);
        }

        IrFunction multiConv = MakeSingleBlockLeaf("MultiConv", 100, 1, new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }));
        IrFunction multiSet = MakeSingleBlockLeaf("MultiSet", 120, 1, new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.PUSH0), new(0, 0, OpCode.PUSH1), new(0, 0, OpCode.SETITEM), new(0, 0, OpCode.PUSH0));
        IrFunction multiCat = MakeSingleBlockLeaf("MultiCat", 140, 2, new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.CAT));
        IrFunction multiCallT = MakeSingleBlockLeaf("MultiCallT", 160, 0, new IrInstruction(0, 0, OpCode.CALLT, new byte[] { 0, 0 }) { CallSignature = new IrCallSignature(0, true) });

        // Single-caller (1 site) expensive leaves SHOULD still be inlined.
        IrFunction singleConv = MakeSingleBlockLeaf("SingleConv", 200, 1, new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }));
        IrFunction singleSet = MakeSingleBlockLeaf("SingleSet", 220, 1, new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.PUSH0), new(0, 0, OpCode.PUSH1), new(0, 0, OpCode.SETITEM), new(0, 0, OpCode.PUSH0));
        IrFunction singleCat = MakeSingleBlockLeaf("SingleCat", 240, 2, new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.CAT));
        IrFunction singleCallT = MakeSingleBlockLeaf("SingleCallT", 260, 0, new IrInstruction(0, 0, OpCode.CALLT, new byte[] { 0, 0 }) { CallSignature = new IrCallSignature(0, true) });

        // Multi-caller (3 sites) cheap leaves SHOULD be inlined.
        IrFunction cheapPick = MakeSingleBlockLeaf("CheapPick", 300, 1, new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.PUSH0), new(0, 0, OpCode.PICKITEM));
        IrFunction cheapSq = MakeSingleBlockLeaf("CheapSq", 320, 1, new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.MUL));

        // Exported leaves: 4-byte template rejected (> 2 B), 1-byte PUSH7 allowed (<= 2 B).
        IrBasicBlock expBigB = new(0, 340, 348,
        [
            new(0, 340, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 343, OpCode.LDARG0),
            new(2, 344, OpCode.PUSH2),
            new(3, 345, OpCode.ADD),
            new(4, 346, OpCode.PUSH3),
            new(5, 347, OpCode.ADD),
            new(6, 348, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction expBig = new("ExpBig", IrFunctionKind.Ordinary, 340, true, 0, 1, 1, true, ContractParameterType.Integer, [expBigB], isExported: true, abiName: "expBig");
        IrBasicBlock expTinyB = new(0, 360, 361, [new(0, 360, OpCode.PUSH7), new(1, 361, OpCode.RET)], isEntryBlock: true);
        IrFunction expTiny = new("ExpTiny", IrFunctionKind.Ordinary, 360, false, 0, 0, 0, true, ContractParameterType.Integer, [expTinyB], isExported: true, abiName: "expTiny");

        List<IrInstruction> mainIns = [new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 })];
        int mIdx = 1;
        void AddCall(IrFunction target, params OpCode[] args)
        {
            foreach (OpCode a in args)
                mainIns.Add(new(mIdx++, mIdx * 2, a));
            mainIns.Add(new(mIdx++, mIdx * 2, OpCode.CALL_L, branchTargetOffset: target.EntryOffset) { TargetFunction = target });
            mainIns.Add(new(mIdx++, mIdx * 2, OpCode.DROP));
        }

        for (int k = 0; k < 3; k++)
        {
            AddCall(multiConv, OpCode.LDARG0);
            AddCall(multiSet, OpCode.LDARG0);
            AddCall(multiCat, OpCode.LDARG0, OpCode.LDARG1);
            AddCall(multiCallT);
            AddCall(cheapPick, OpCode.LDARG0);
            AddCall(cheapSq, OpCode.LDARG0);
        }
        AddCall(singleConv, OpCode.LDARG0);
        AddCall(singleSet, OpCode.LDARG0);
        AddCall(singleCat, OpCode.LDARG0, OpCode.LDARG1);
        AddCall(singleCallT);
        AddCall(expBig, OpCode.LDARG0);
        mainIns.Add(new(mIdx++, mIdx * 2, OpCode.CALL_L, branchTargetOffset: expTiny.EntryOffset) { TargetFunction = expTiny });
        mainIns.Add(new(mIdx, mIdx * 2, OpCode.RET));

        IrBasicBlock mainB = new(0, 0, mIdx * 2, mainIns, isEntryBlock: true);
        IrFunction mainFn = new("main", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer, [mainB], isExported: true, abiName: "main");
        IrModule mod = new("TightLeafMod", 0, [mainFn, multiConv, multiSet, multiCat, multiCallT, singleConv, singleSet, singleCat, singleCallT, cheapPick, cheapSq, expBig, expTiny]);

        (IrModule inlined, IrOptimizationReport inlineRep) = IrLeafInliner.InlineLeafFunctions(mod);
        Assert.AreEqual(11, inlineRep.CallsInlined);
        var remainingTargets = inlined.Functions.First(static f => f.Name == "main").BasicBlocks[0].Instructions
            .Where(static i => i.TargetFunction is not null)
            .Select(static i => i.TargetFunction!.Name)
            .ToList();
        Assert.AreEqual(3, remainingTargets.Count(static n => n == "MultiConv"));
        Assert.AreEqual(3, remainingTargets.Count(static n => n == "MultiSet"));
        Assert.AreEqual(3, remainingTargets.Count(static n => n == "MultiCat"));
        Assert.AreEqual(3, remainingTargets.Count(static n => n == "MultiCallT"));
        Assert.AreEqual(1, remainingTargets.Count(static n => n == "ExpBig"));
        Assert.IsFalse(remainingTargets.Contains("SingleConv"));
        Assert.IsFalse(remainingTargets.Contains("SingleSet"));
        Assert.IsFalse(remainingTargets.Contains("SingleCat"));
        Assert.IsFalse(remainingTargets.Contains("SingleCallT"));
        Assert.IsFalse(remainingTargets.Contains("CheapPick"));
        Assert.IsFalse(remainingTargets.Contains("CheapSq"));
        Assert.IsFalse(remainingTargets.Contains("ExpTiny"));

        // 2. Non-pure ISTYPE: standalone keeps ISTYPE (cheaper in both eras); NOT+JMPIF_L still folds to DROP; PUSHT.
        IrBasicBlock standB = new(0, 0, 5,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.PUSH1),
            new(2, 2, OpCode.PACKSTRUCT),
            new(3, 3, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Struct }),
            new(4, 5, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction standFn = new("StandIsType", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Boolean, [standB]);
        (IrFunction standOut, IrOptimizationReport standRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(standFn, static f => f.AnalyzeDataFlow());
        Assert.IsFalse(standRep.HasChanges);
        Assert.IsTrue(standOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.ISTYPE));

        IrBasicBlock br0 = new(0, 0, 6,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.PUSH1),
            new(2, 2, OpCode.PACKSTRUCT),
            new(3, 3, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Struct }),
            new(4, 5, OpCode.NOT),
            new(5, 6, OpCode.JMPIF_L, branchTargetOffset: 20),
        ], isEntryBlock: true);
        IrBasicBlock br1 = new(1, 10, 11, [new(6, 10, OpCode.PUSH0), new(7, 11, OpCode.RET)]);
        IrBasicBlock br2 = new(2, 20, 21, [new(8, 20, OpCode.PUSH1), new(9, 21, OpCode.RET)]);
        br0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        br0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        IrFunction brFn = new("NotBranchIsType", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [br0, br1, br2]);
        (IrFunction brOut, IrOptimizationReport brRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(brFn, static f => f.AnalyzeDataFlow());
        Assert.IsTrue(brRep.HasChanges);
        Assert.IsTrue(brOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.PUSHF));
        Assert.IsFalse(brOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.ISTYPE));

        // 3. IrGvn equal-byte dual-era cost CSE: 2-byte [LDARG0, SQRT] -> 2-byte LDLOC 7.
        IrBasicBlock gvnSqrtB = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 8, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.SQRT),
            new(3, 5, OpCode.STLOC, new byte[] { 7 }),
            new(4, 7, OpCode.LDARG0),
            new(5, 8, OpCode.SQRT),
            new(6, 9, OpCode.LDLOC, new byte[] { 7 }),
            new(7, 11, OpCode.ADD),
            new(8, 12, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction gvnSqrtFn = new("GvnSqrtHighSlot", IrFunctionKind.Ordinary, 0, true, 8, 1, 1, true, ContractParameterType.Integer, [gvnSqrtB]);
        (IrFunction gvnSqrtOut, IrOptimizationReport gvnSqrtRep) = RunGvn(gvnSqrtFn);
        Assert.IsTrue(gvnSqrtRep.InstructionsEliminated >= 1);
        Assert.AreEqual(1, gvnSqrtOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.SQRT));
        Assert.AreEqual(2, gvnSqrtOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.LDLOC && i.Operand.Length == 1 && i.Operand.Span[0] == 7));
    }

    [TestMethod]
    [DoNotParallelize]
    public void Test_OutlinerSkipsLoopOverflowGuards()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class LoopHashSample : SmartContract
            {
                public static int Hash(int n)
                {
                    int h = 17;
                    for (int i = 0; i < n; i++)
                    {
                        h = unchecked(h * 31);
                        h = unchecked(h + i);
                        h = unchecked(h * 131);
                        h = unchecked(h ^ 7919);
                    }
                    return h;
                }
            }
            """;

        int expectedHash = 17;
        for (int i = 0; i < 300; i++)
        {
            expectedHash = unchecked(expectedHash * 31);
            expectedHash = unchecked(expectedHash + i);
            expectedHash = unchecked(expectedHash * 131);
            expectedHash = unchecked(expectedHash ^ 7919);
        }

        static (NefFile Nef, SmartContract.Manifest.ContractManifest Manifest, IrModule? Ir) Compile(CompilationOptions.OptimizationType mode)
        {
            CompilationOptions options = TestHelper.CreateDefaultOptions();
            options.Optimize = mode;
            CompilationContext ctx = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(ctx.Success, $"Failed for {mode}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
            var (nef, manifest, _) = ctx.CreateResults();
            IrModule? ir = mode.HasFlag(CompilationOptions.OptimizationType.NeoIr) ? ctx.CreateIrModule() : null;
            if (ir is not null)
                Assert.AreEqual(0, ir.VerifyStack().Count);
            return (nef, manifest, ir);
        }

        var basic = Compile(CompilationOptions.OptimizationType.Basic);
        var basicIr = Compile(CompilationOptions.OptimizationType.Basic | CompilationOptions.OptimizationType.NeoIr);
        var allIr = Compile(CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr);

        Assert.IsFalse(basicIr.Ir!.Functions.Any(static f => f.Kind == IrFunctionKind.OutlinedHelper),
            "Loop overflow guards must not be outlined under Basic,NeoIr.");
        Assert.IsFalse(allIr.Ir!.Functions.Any(static f => f.Kind == IrFunctionKind.OutlinedHelper),
            "Loop overflow guards must not be outlined under All,NeoIr.");

        static (BigInteger? Result, long Gas) RunAtHardfork(NefFile nef, SmartContract.Manifest.ContractManifest manifest, Hardfork fork)
        {
            var settings = TestEngine.Default with
            {
                Hardforks = TestEngine.Default.Hardforks.ToImmutableDictionary(p => p.Key, p => p.Key <= fork ? 0u : uint.MaxValue)
            };
            TestEngine engine = new(settings, true);
            LoopHashProxy contract = engine.Deploy<LoopHashProxy>(nef, manifest);
            BigInteger? result = contract.ComputeHash(300);
            return (result, engine.FeeConsumed.Value);
        }

        foreach (Hardfork fork in new[] { Hardfork.HF_Gorgon, Hardfork.HF_Huyao })
        {
            var (baseRes, baseGas) = RunAtHardfork(basic.Nef, basic.Manifest, fork);
            var (irRes, irGas) = RunAtHardfork(basicIr.Nef, basicIr.Manifest, fork);
            var (allIrRes, allIrGas) = RunAtHardfork(allIr.Nef, allIr.Manifest, fork);

            Assert.AreEqual((BigInteger)expectedHash, baseRes, $"Basic mismatch at {fork}");
            Assert.AreEqual((BigInteger)expectedHash, irRes, $"Basic,NeoIr mismatch at {fork}");
            Assert.AreEqual((BigInteger)expectedHash, allIrRes, $"All,NeoIr mismatch at {fork}");
            Assert.IsLessThanOrEqualTo(baseGas, irGas, $"Basic,NeoIr GAS regression at {fork}: ir={irGas}, basic={baseGas}");
            Assert.IsLessThanOrEqualTo(baseGas, allIrGas, $"All,NeoIr GAS regression at {fork}: allIr={allIrGas}, basic={baseGas}");
        }
    }
}
