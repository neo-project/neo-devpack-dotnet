// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.EdgeCaseCoverage.cs file belongs to the neo project and is free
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
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests.IR;

public partial class UnitTest_NeoIr
{
    private static byte[] AssembleLinearInstructions(IReadOnlyList<IrInstruction> instructions)
    {
        using ScriptBuilder sb = new();
        foreach (IrInstruction ins in instructions)
        {
            if (ins.Operand.IsEmpty)
                sb.Emit(ins.OpCode);
            else
                sb.EmitRaw([(byte)ins.OpCode, .. ins.Operand.ToArray()]);
        }
        return sb.ToArray();
    }

    private static (IrFunction Function, IrOptimizationReport Report) RunGvn(IrFunction fn)
    {
        IrFunctionDataFlow flow = fn.AnalyzeDataFlow();
        IrDominatorTree dom = fn.BuildDominatorTree();
        IrLoopInfo loops = fn.BuildLoopInfo();
        return IrGvn.Run(fn, flow, dom, loops);
    }

    [TestMethod]
    public void Test_EqualOrderAndNullGuards()
    {
        // 1. Reversed EQUAL (arg0 == arg1, then arg1 == arg0) must NOT CSE because NeoVM faults when an
        //    oversized ByteString is on the left operand but returns false when Integer is on the left.
        IrBasicBlock revEqBlock = new(0, 0, 10,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.LDARG1),
            new(3, 5, OpCode.EQUAL),
            new(4, 6, OpCode.STLOC0),
            new(5, 7, OpCode.LDARG1),
            new(6, 8, OpCode.LDARG0),
            new(7, 9, OpCode.EQUAL),
            new(8, 10, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction revEqFn = new("ReversedEqual", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Boolean, [revEqBlock]);
        (IrFunction revEqOut, IrOptimizationReport revEqRep) = RunGvn(revEqFn);
        Assert.AreEqual(0, revEqRep.InstructionsEliminated);
        Assert.AreEqual(2, revEqOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.EQUAL));

        byte[] oversized = new byte[(int)ExecutionEngineLimits.Default.MaxComparableSize + 1];
        byte[] revEqScript = AssembleLinearInstructions(revEqOut.BasicBlocks[0].Instructions);
        using (ExecutionEngine engine = new())
        {
            engine.LoadScript(revEqScript);
            engine.Push(new ByteString(oversized)); // arg1
            engine.Push(BigInteger.One);              // arg0
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }

        // 2. Identical operand order EQUAL still CSEs, and commutative NUMEQUAL still CSEs across swapped operands.
        IrBasicBlock sameEqBlock = new(0, 0, 10,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.LDARG1),
            new(3, 5, OpCode.EQUAL),
            new(4, 6, OpCode.STLOC0),
            new(5, 7, OpCode.LDARG0),
            new(6, 8, OpCode.LDARG1),
            new(7, 9, OpCode.EQUAL),
            new(8, 10, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction sameEqFn = new("SameOrderEqual", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Boolean, [sameEqBlock]);
        (IrFunction sameEqOut, IrOptimizationReport sameEqRep) = RunGvn(sameEqFn);
        Assert.IsTrue(sameEqRep.InstructionsEliminated >= 2);
        Assert.AreEqual(1, sameEqOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.EQUAL));

        IrBasicBlock numEqBlock = new(0, 0, 10,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.LDARG1),
            new(3, 5, OpCode.NUMEQUAL),
            new(4, 6, OpCode.STLOC0),
            new(5, 7, OpCode.LDARG1),
            new(6, 8, OpCode.LDARG0),
            new(7, 9, OpCode.NUMEQUAL),
            new(8, 10, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction numEqFn = new("SwappedNumEqual", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Boolean, [numEqBlock]);
        (IrFunction numEqOut, IrOptimizationReport numEqRep) = RunGvn(numEqFn);
        Assert.IsTrue(numEqRep.InstructionsEliminated >= 2);
        Assert.AreEqual(1, numEqOut.BasicBlocks[0].Instructions.Count(static i => i.OpCode == OpCode.NUMEQUAL));

        // 3. PUSHNULL; EQUAL / NOTEQUAL on Unknown arg must be preserved so oversized ByteString still faults.
        foreach (OpCode cmpOp in new[] { OpCode.EQUAL, OpCode.NOTEQUAL })
        {
            IrBasicBlock nullCmpBlock = new(0, 0, 6,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.PUSHNULL),
                new(3, 5, cmpOp),
                new(4, 6, OpCode.RET),
            ], isEntryBlock: true);
            IrFunction nullCmpFn = new($"NullCmp_{cmpOp}", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Boolean, [nullCmpBlock]);
            (IrFunction nullCmpOut, IrOptimizationReport nullCmpRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(nullCmpFn, static f => f.AnalyzeDataFlow());
            Assert.IsFalse(nullCmpRep.HasChanges);
            Assert.IsTrue(nullCmpOut.BasicBlocks[0].Instructions.Any(i => i.OpCode == cmpOp));
            Assert.IsFalse(nullCmpOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.ISNULL));

            byte[] script = AssembleLinearInstructions(nullCmpOut.BasicBlocks[0].Instructions);
            using ExecutionEngine engine = new();
            engine.LoadScript(script);
            engine.Push(new ByteString(oversized));
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }

        // 4. Short ByteString constant left operand is proven safe to fold PUSHDATA1 "ok"; PUSHNULL; EQUAL -> PUSHF.
        IrBasicBlock safeBsBlock = new(0, 0, 6,
        [
            new(0, 0, OpCode.PUSHDATA1, new byte[] { 0x02, (byte)'o', (byte)'k' }),
            new(1, 4, OpCode.PUSHNULL),
            new(2, 5, OpCode.EQUAL),
            new(3, 6, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction safeBsFn = new("SafeShortBsNullEq", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Boolean, [safeBsBlock]);
        (IrFunction safeBsOut, IrOptimizationReport safeBsRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(safeBsFn, static f => f.AnalyzeDataFlow());
        Assert.IsTrue(safeBsRep.HasChanges);
        Assert.IsTrue(safeBsOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.PUSHF));
        Assert.IsFalse(safeBsOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.EQUAL));
    }

    [TestMethod]
    public void Test_StackPermutationsAndPack()
    {
        IrBasicBlock b = new(0, 0, 50,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            // Constant PACK / PACKSTRUCT / PACKMAP
            new(1, 3, OpCode.PUSH1),
            new(2, 4, OpCode.PUSH2),
            new(3, 5, OpCode.PACK),
            new(4, 6, OpCode.DROP),
            new(5, 7, OpCode.PUSH1),
            new(6, 8, OpCode.PUSH1),
            new(7, 9, OpCode.PACKSTRUCT),
            new(8, 10, OpCode.DROP),
            new(9, 11, OpCode.PUSH1),
            new(10, 12, OpCode.PUSH2),
            new(11, 13, OpCode.PUSH1),
            new(12, 14, OpCode.PACKMAP),
            new(13, 15, OpCode.DROP),
            // Constant PICK, ROLL (n=0 and n=2), XDROP (n=1), REVERSEN (n=1 and n=3)
            new(14, 16, OpCode.PUSH1),
            new(15, 17, OpCode.PUSH2),
            new(16, 18, OpCode.PUSH3),
            new(17, 19, OpCode.PUSH1),
            new(18, 20, OpCode.PICK),
            new(19, 21, OpCode.DROP),
            new(20, 22, OpCode.PUSH0),
            new(21, 23, OpCode.ROLL),
            new(22, 24, OpCode.PUSH2),
            new(23, 25, OpCode.ROLL),
            new(24, 26, OpCode.PUSH1),
            new(25, 27, OpCode.XDROP),
            new(26, 28, OpCode.PUSH1),
            new(27, 29, OpCode.REVERSEN),
            new(28, 30, OpCode.PUSH4),
            new(29, 31, OpCode.PUSH3),
            new(30, 32, OpCode.REVERSEN),
            new(31, 33, OpCode.DEPTH),
            new(32, 34, OpCode.DROP),
            // Non-constant PICK, ROLL, XDROP, REVERSEN, PACK, UNPACK, CLEAR
            new(33, 35, OpCode.LDARG0),
            new(34, 36, OpCode.PICK),
            new(35, 37, OpCode.DROP),
            new(36, 38, OpCode.LDARG0),
            new(37, 39, OpCode.ROLL),
            new(38, 40, OpCode.LDARG0),
            new(39, 41, OpCode.XDROP),
            new(40, 42, OpCode.LDARG0),
            new(41, 43, OpCode.REVERSEN),
            new(42, 44, OpCode.LDARG0),
            new(43, 45, OpCode.PACK),
            new(44, 46, OpCode.UNPACK),
            new(45, 47, OpCode.CLEAR),
            new(46, 48, OpCode.PUSH0),
            new(47, 49, OpCode.ROLL),
            new(48, 50, OpCode.RET),
        ], isEntryBlock: true);

        IrFunction fn = new("TransferPermutations", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, false, ContractParameterType.Void, [b]);
        IrFunctionDataFlow flow = fn.AnalyzeDataFlow();
        Assert.AreEqual(IrValueKind.Array, flow.GetProducedValues(b.Instructions[3])[0].Kind);
        Assert.AreEqual(IrValueKind.Struct, flow.GetProducedValues(b.Instructions[7])[0].Kind);
        Assert.AreEqual(IrValueKind.Map, flow.GetProducedValues(b.Instructions[12])[0].Kind);
        Assert.AreEqual((BigInteger)2, flow.GetProducedValues(b.Instructions[18])[0].IntConstant);
        Assert.AreEqual((BigInteger)1, flow.GetProducedValues(b.Instructions[23])[2].IntConstant);
        Assert.AreEqual(IrValueKind.Unknown, flow.GetProducedValues(b.Instructions[34])[0].Kind);
        Assert.AreEqual(IrValueKind.Array, flow.GetProducedValues(b.Instructions[43])[0].Kind);
    }

    [TestMethod]
    public void Test_IntervalBranchNarrowing()
    {
        // Narrow arg0 to [2..10] and arg1 to [1..4], then exercise arithmetic/bitwise/comparison/null/SIZE evaluation.
        IrBasicBlock entry = new(0, 0, 3,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.PUSH2),
            new(3, 5, OpCode.JMPLT_L, branchTargetOffset: 900),
        ], isEntryBlock: true);
        IrBasicBlock b1 = new(1, 20, 23,
        [
            new(4, 20, OpCode.LDARG0),
            new(5, 21, OpCode.PUSH10),
            new(6, 22, OpCode.JMPGT_L, branchTargetOffset: 900),
        ]);
        IrBasicBlock b2 = new(2, 40, 43,
        [
            new(7, 40, OpCode.LDARG1),
            new(8, 41, OpCode.PUSH1),
            new(9, 42, OpCode.JMPLT_L, branchTargetOffset: 900),
        ]);
        IrBasicBlock b3 = new(3, 60, 63,
        [
            new(10, 60, OpCode.LDARG1),
            new(11, 61, OpCode.PUSH4),
            new(12, 62, OpCode.JMPGT_L, branchTargetOffset: 900),
        ]);
        IrBasicBlock body = new(4, 80, 180,
        [
            new(13, 80, OpCode.LDARG0),
            new(14, 81, OpCode.LDARG1),
            new(15, 82, OpCode.ADD),
            new(16, 83, OpCode.LDARG1),
            new(17, 84, OpCode.SUB),
            new(18, 85, OpCode.LDARG1),
            new(19, 86, OpCode.MUL),
            new(20, 87, OpCode.LDARG1),
            new(21, 88, OpCode.DIV),
            new(22, 89, OpCode.LDARG1),
            new(23, 90, OpCode.MOD),
            new(24, 91, OpCode.LDARG1),
            new(25, 92, OpCode.AND),
            new(26, 93, OpCode.LDARG1),
            new(27, 94, OpCode.OR),
            new(28, 95, OpCode.LDARG1),
            new(29, 96, OpCode.XOR),
            new(30, 97, OpCode.LDARG1),
            new(31, 98, OpCode.MIN),
            new(32, 99, OpCode.LDARG1),
            new(33, 100, OpCode.MAX),
            new(34, 101, OpCode.PUSH2),
            new(35, 102, OpCode.SHL),
            new(36, 103, OpCode.PUSH1),
            new(37, 104, OpCode.SHR),
            new(38, 105, OpCode.SQRT),
            new(39, 106, OpCode.ABS),
            new(40, 107, OpCode.NEGATE),
            new(41, 108, OpCode.SIGN),
            new(42, 109, OpCode.INVERT),
            new(43, 110, OpCode.INC),
            new(44, 111, OpCode.DEC),
            new(45, 112, OpCode.SIZE),
            new(46, 113, OpCode.DROP),
            // POW / MODMUL / MODPOW / BOOLAND / BOOLOR / Boolean EQUAL/NOTEQUAL / Null EQUAL
            new(47, 114, OpCode.LDARG0),
            new(48, 115, OpCode.PUSH2),
            new(49, 116, OpCode.POW),
            new(50, 117, OpCode.PUSH3),
            new(51, 118, OpCode.PUSH5),
            new(52, 119, OpCode.MODMUL),
            new(53, 120, OpCode.PUSH2),
            new(54, 121, OpCode.PUSH5),
            new(55, 122, OpCode.MODPOW),
            new(56, 123, OpCode.DROP),
            new(57, 124, OpCode.PUSHT),
            new(58, 125, OpCode.PUSHF),
            new(59, 126, OpCode.BOOLAND),
            new(60, 127, OpCode.PUSHT),
            new(61, 128, OpCode.BOOLOR),
            new(62, 129, OpCode.PUSHT),
            new(63, 130, OpCode.EQUAL),
            new(64, 131, OpCode.PUSHF),
            new(65, 132, OpCode.NOTEQUAL),
            new(66, 133, OpCode.DROP),
            new(67, 134, OpCode.PUSHNULL),
            new(68, 135, OpCode.PUSHNULL),
            new(69, 136, OpCode.EQUAL),
            new(70, 137, OpCode.DROP),
            new(71, 138, OpCode.PUSHNULL),
            new(72, 139, OpCode.PUSH1),
            new(73, 140, OpCode.EQUAL),
            new(74, 141, OpCode.DROP),
            new(75, 142, OpCode.PUSH1),
            new(76, 143, OpCode.PUSHNULL),
            new(77, 144, OpCode.NOTEQUAL),
            new(78, 145, OpCode.DROP),
            // Negative/mixed MOD + left/right non-negative AND
            new(79, 146, OpCode.PUSH0),
            new(80, 147, OpCode.PUSH5),
            new(81, 148, OpCode.SUB),
            new(82, 149, OpCode.LDARG1),
            new(83, 150, OpCode.MOD),
            new(84, 151, OpCode.DROP),
            new(85, 152, OpCode.LDARG0),
            new(86, 153, OpCode.PUSH0),
            new(87, 154, OpCode.SUB),
            new(88, 155, OpCode.PUSH5),
            new(89, 156, OpCode.MOD),
            new(90, 157, OpCode.DROP),
            // Direct JMPIF narrowing on Boolean / Integer / Unknown
            new(91, 158, OpCode.PUSH1),
            new(92, 159, OpCode.JMPIF_L, branchTargetOffset: 900),
        ]);
        IrBasicBlock exitB = new(5, 900, 901, [new(93, 900, OpCode.PUSH0), new(94, 901, OpCode.RET)]);
        entry.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.ConditionalTrue));
        entry.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        b1.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.ConditionalTrue));
        b1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalFalse));
        b2.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.ConditionalTrue));
        b2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalFalse));
        b3.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.ConditionalTrue));
        b3.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.ConditionalFalse));
        body.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.ConditionalTrue));
        body.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.ConditionalFalse));

        IrFunction fn = new("RangeAndEval", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Integer,
            [entry, b1, b2, b3, body, exitB],
            parameters: [new("a", 0, ContractParameterType.Integer), new("b", 1, ContractParameterType.Integer)]);
        IrFunctionDataFlow flow = IrDataFlow.Analyze(fn, [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Integer)]);
        Assert.IsNotNull(flow.GetProducedValues(body.Instructions[6])[0].IntRange); // MUL
        Assert.IsNotNull(flow.GetProducedValues(body.Instructions[8])[0].IntRange); // DIV
        Assert.AreEqual(false, flow.GetProducedValues(body.Instructions[46])[0].BoolConstant); // BOOLAND
        Assert.AreEqual(true, flow.GetProducedValues(body.Instructions[48])[0].BoolConstant);  // BOOLOR
        Assert.AreEqual(true, flow.GetProducedValues(body.Instructions[50])[0].BoolConstant);  // Bool EQUAL
        Assert.AreEqual(true, flow.GetProducedValues(body.Instructions[52])[0].BoolConstant);  // Bool NOTEQUAL
        Assert.AreEqual(true, flow.GetProducedValues(body.Instructions[56])[0].BoolConstant);  // Null == Null
        Assert.AreEqual(false, flow.GetProducedValues(body.Instructions[60])[0].BoolConstant); // Null == 1
        Assert.AreEqual(true, flow.GetProducedValues(body.Instructions[64])[0].BoolConstant);  // 1 != Null
        Assert.IsNotNull(flow.GetProducedValues(body.Instructions[70])[0].IntRange);           // neg MOD pos

        // Relational branch narrowing across JMPEQ/JMPNE/JMPLT/JMPLE/JMPGT/JMPGE & SIZE
        IrBasicBlock rn0 = new(0, 0, 5,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.PUSH5),
            new(3, 5, OpCode.JMPEQ_L, branchTargetOffset: 30),
        ], isEntryBlock: true);
        IrBasicBlock rn1 = new(1, 15, 20,
        [
            new(4, 15, OpCode.PUSH3),
            new(5, 16, OpCode.LDARG1),
            new(6, 17, OpCode.JMPLE_L, branchTargetOffset: 30),
        ]);
        IrBasicBlock rn2 = new(2, 22, 27,
        [
            new(7, 22, OpCode.LDARG0),
            new(8, 23, OpCode.SIZE),
            new(9, 24, OpCode.PUSH4),
            new(10, 25, OpCode.JMPNE_L, branchTargetOffset: 30),
        ]);
        IrBasicBlock rn3 = new(3, 30, 31, [new(11, 30, OpCode.LDARG0), new(12, 31, OpCode.RET)]);
        rn0.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalTrue));
        rn0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        rn1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalTrue));
        rn1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalFalse));
        rn2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalTrue));
        rn2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalFalse));
        IrFunction rnFn = new("RelNarrow", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer,
            [rn0, rn1, rn2, rn3],
            parameters: [new("x", 0, ContractParameterType.Integer), new("y", 1, ContractParameterType.Integer)]);
        IrFunctionDataFlow rnFlow = IrDataFlow.Analyze(rnFn, [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Integer)]);
        Assert.AreEqual(IrValueKind.Integer, rnFlow.GetProducedValues(rn3.Instructions[0])[0].Kind);

        // Direct JMPIF narrowing on Unknown / Boolean / Integer argument slots
        foreach (ContractParameterType pType in new[] { ContractParameterType.Any, ContractParameterType.Boolean, ContractParameterType.Integer })
        {
            IrBasicBlock j0 = new(0, 0, 3,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.JMPIF_L, branchTargetOffset: 20),
            ], isEntryBlock: true);
            IrBasicBlock jFalse = new(1, 10, 11, [new(3, 10, OpCode.LDARG0), new(4, 11, OpCode.RET)]);
            IrBasicBlock jTrue = new(2, 20, 21, [new(5, 20, OpCode.LDARG0), new(6, 21, OpCode.RET)]);
            j0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
            j0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
            IrFunction jFn = new($"DirectJmpIf_{pType}", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Any,
                [j0, jFalse, jTrue],
                parameters: [new("v", 0, pType)]);
            IrValueKind seedKind = pType switch
            {
                ContractParameterType.Boolean => IrValueKind.Boolean,
                ContractParameterType.Integer => IrValueKind.Integer,
                _ => IrValueKind.Unknown,
            };
            IrFunctionDataFlow jFlow = IrDataFlow.Analyze(jFn, [new IrSlotValue(seedKind)]);
            if (pType == ContractParameterType.Any)
                Assert.IsTrue(jFlow.GetProducedValues(jTrue.Instructions[0])[0].IsKnownNonNull);
            else if (pType == ContractParameterType.Boolean)
                Assert.AreEqual(true, jFlow.GetProducedValues(jTrue.Instructions[0])[0].BoolConstant);
            else
                Assert.AreEqual(BigInteger.Zero, jFlow.GetProducedValues(jFalse.Instructions[0])[0].IntConstant);
        }
    }

    [TestMethod]
    public void Test_VerifierMalformedException()
    {
        static bool Rejects(IrFunction fn, string expectedSubstring)
            => IrStackVerifier.Verify(fn).Any(d => d.Message.Contains(expectedSubstring, StringComparison.Ordinal));

        IrBasicBlock badInitLen = new(0, 0, 2, [new(0, 0, OpCode.INITSLOT, new byte[] { 1 }), new(1, 2, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadInitLen", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, [badInitLen]), "Malformed INITSLOT"));

        IrBasicBlock badInitDesc = new(0, 0, 3, [new(0, 0, OpCode.INITSLOT, new byte[] { 2, 0 }), new(1, 3, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadInitDesc", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, [badInitDesc]), "does not match function slot descriptor"));

        IrBasicBlock badInitDepth = new(0, 0, 3, [new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }), new(1, 3, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadInitDepth", IrFunctionKind.Ordinary, 0, true, 0, 2, 1, false, ContractParameterType.Void, [badInitDepth]), "INITSLOT expects 2 argument item(s)"));

        IrBasicBlock badSlotLen = new(0, 0, 2, [new(0, 0, OpCode.LDLOC), new(1, 1, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadSlotLen", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badSlotLen]), "Malformed operand length"));

        IrBasicBlock outOfRangeLocal = new(0, 0, 5, [new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }), new(1, 3, OpCode.LDLOC1), new(2, 4, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("OorLocal", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, [outOfRangeLocal]), "out of bounds"));

        IrBasicBlock badPushInt = new(0, 0, 2, [new(0, 0, OpCode.PUSHINT32, new byte[] { 1, 2 }), new(1, 3, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadPushInt", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badPushInt]), "PUSHINT32"));

        IrBasicBlock badPushData1 = new(0, 0, 2, [new(0, 0, OpCode.PUSHDATA1, new byte[] { 5, 1, 2 }), new(1, 4, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadPD1", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badPushData1]), "PUSHDATA1"));

        IrBasicBlock badNewArrayT = new(0, 0, 2, [new(0, 0, OpCode.PUSH1), new(1, 1, OpCode.NEWARRAY_T, new byte[] { 0xFF }), new(2, 3, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadNewArrT", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Array, [badNewArrayT]), "Invalid StackItemType"));

        // Unannotated CALLA falls back conservatively to lower-bound depth 0; unannotated SYSCALL is rejected.
        IrBasicBlock missingSigCalla = new(0, 0, 2, [new(0, 0, OpCode.PUSHNULL), new(1, 1, OpCode.CALLA), new(2, 2, OpCode.RET)], isEntryBlock: true);
        Assert.AreEqual(0, IrStackVerifier.Verify(new IrFunction("NoSigCalla", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [missingSigCalla])).Count);

        IrBasicBlock missingSigSyscall = new(0, 0, 1, [new(0, 0, OpCode.SYSCALL, new byte[] { 1, 2, 3, 4 }), new(1, 5, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new IrFunction("NoSigSys", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [missingSigSyscall]), "Missing call signature"));

        IrBasicBlock underflow = new(0, 0, 1, [new(0, 0, OpCode.DROP), new(1, 1, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("Underflow", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [underflow]), "underflow"));

        IrBasicBlock voidRet1 = new(0, 0, 1, [new(0, 0, OpCode.PUSH1), new(1, 1, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("VoidRet1", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [voidRet1]), "RET"));

        IrBasicBlock valRet0 = new(0, 0, 0, [new(0, 0, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("ValRet0", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [valRet0]), "RET"));

        IrBasicBlock valRet2 = new(0, 0, 2, [new(0, 0, OpCode.PUSH1), new(1, 1, OpCode.PUSH2), new(2, 2, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("ValRet2", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [valRet2]), "RET"));

        IrBasicBlock ef0 = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, secondaryBranchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock ef1 = new(1, 10, 10, [new(1, 10, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock efFin = new(2, 20, 21, [new(2, 20, OpCode.PUSH1), new(3, 21, OpCode.ENDFINALLY)]);
        IrBasicBlock efExit = new(3, 30, 30, [new(4, 30, OpCode.RET)]);
        ef0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        ef0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        ef1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));
        Assert.IsTrue(Rejects(new("EndFinNonZero", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [ef0, ef1, efFin, efExit]), "ENDFINALLY"));
    }

    [TestMethod]
    public void Test_PeepholeInlineDevirtEdges()
    {
        // 1. Peepholes: NOT;NOT, eq+NOT, PUSHT/PUSHF+NOT, SWAP/DUP/OVER/TUCK/NIP, PUSH0+struct/map/NZ,
        //    constant binary arithmetic & comparisons, strength reductions, and Integer algebraic identities.
        IrBasicBlock pBlock = new(0, 0, 90,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.PUSHT),
            new(2, 4, OpCode.NOT),
            new(3, 5, OpCode.PUSHF),
            new(4, 6, OpCode.NOT),
            new(5, 7, OpCode.EQUAL),
            new(6, 8, OpCode.NOT),
            new(7, 9, OpCode.NOT),
            new(8, 10, OpCode.DROP),
            new(9, 11, OpCode.LDARG0),
            new(10, 12, OpCode.LDARG1),
            new(11, 13, OpCode.NUMEQUAL),
            new(12, 14, OpCode.NOT),
            new(13, 15, OpCode.DROP),
            new(14, 16, OpCode.LDARG0),
            new(15, 17, OpCode.ISNULL),
            new(16, 18, OpCode.NOT),
            new(17, 19, OpCode.NOT),
            new(18, 20, OpCode.DROP),
            new(19, 21, OpCode.LDARG0),
            new(20, 22, OpCode.LDARG1),
            new(21, 23, OpCode.SWAP),
            new(22, 24, OpCode.SWAP),
            new(23, 25, OpCode.DUP),
            new(24, 26, OpCode.SWAP),
            new(25, 27, OpCode.DROP),
            new(26, 28, OpCode.SWAP),
            new(27, 29, OpCode.OVER),
            new(28, 30, OpCode.DROP),
            new(29, 31, OpCode.SWAP),
            new(30, 32, OpCode.TUCK),
            new(31, 33, OpCode.DROP),
            new(32, 34, OpCode.SWAP),
            new(33, 35, OpCode.DROP),
            new(34, 36, OpCode.PUSH0),
            new(35, 37, OpCode.NEWSTRUCT),
            new(36, 38, OpCode.DROP),
            new(37, 39, OpCode.PUSH0),
            new(38, 40, OpCode.PACKMAP),
            new(39, 41, OpCode.DROP),
            new(40, 42, OpCode.LDARG0),
            new(41, 43, OpCode.PUSH0),
            new(42, 44, OpCode.NUMNOTEQUAL),
            new(43, 45, OpCode.DROP),
            new(44, 46, OpCode.LDARG0),
            new(45, 47, OpCode.PUSH0),
            new(46, 48, OpCode.NUMEQUAL),
            new(47, 49, OpCode.NOT),
            new(48, 50, OpCode.DROP),
            new(49, 51, OpCode.PUSH5),
            new(50, 52, OpCode.NZ),
            new(51, 53, OpCode.DROP),
            new(52, 54, OpCode.LDARG0),
            new(53, 55, OpCode.SIZE),
            new(54, 56, OpCode.DROP),
            new(55, 57, OpCode.LDARG0),
            new(56, 58, OpCode.ISNULL),
            new(57, 59, OpCode.DROP),
            new(58, 60, OpCode.LDARG0),
            new(59, 61, OpCode.PUSH1),
            new(60, 62, OpCode.ADD),
            new(61, 63, OpCode.PUSH1),
            new(62, 64, OpCode.SUB),
            new(63, 65, OpCode.PUSHM1),
            new(64, 66, OpCode.ADD),
            new(65, 67, OpCode.PUSHM1),
            new(66, 68, OpCode.SUB),
            new(67, 69, OpCode.PUSHM1),
            new(68, 70, OpCode.MUL),
            new(69, 71, OpCode.PUSHM1),
            new(70, 72, OpCode.XOR),
            new(71, 73, OpCode.PUSH0),
            new(72, 74, OpCode.ADD),
            new(73, 75, OpCode.PUSH1),
            new(74, 76, OpCode.MUL),
            new(75, 77, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction pFn = new("PeepholeEdge", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Integer,
            [pBlock],
            parameters: [new("a", 0, ContractParameterType.Integer), new("b", 1, ContractParameterType.Integer)]);
        (_, IrOptimizationReport pRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(pFn, static f => f.AnalyzeDataFlow());
        Assert.IsTrue(pRep.InstructionsEliminated >= 10);

        // Non-pure ISNULL + JMPIF and ISTYPE folding
        IrBasicBlock np0 = new(0, 0, 5,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.PUSH1),
            new(2, 2, OpCode.PACKSTRUCT),
            new(3, 3, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Struct }),
            new(4, 5, OpCode.JMPIF_L, branchTargetOffset: 20),
        ], isEntryBlock: true);
        IrBasicBlock np1 = new(1, 10, 11, [new(5, 10, OpCode.PUSH0), new(6, 11, OpCode.RET)]);
        IrBasicBlock np2 = new(2, 20, 21, [new(7, 20, OpCode.PUSH1), new(8, 21, OpCode.RET)]);
        np0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        np0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        IrFunction npFn = new("NonPureIsType", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [np0, np1, np2]);
        (IrFunction npOut, IrOptimizationReport npRep) = IrPeepholeOptimizer.OptimizeBlockInstructions(npFn, static f => f.AnalyzeDataFlow());
        Assert.IsTrue(npRep.HasChanges);
        Assert.IsTrue(npOut.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.PUSHT));

        // 2. IrLeafInliner: 1-arg unused, 1-arg DUP, 1-arg PUSH+SWAP, 2-arg normal, 2-arg swapped.
        IrFunction unused1 = new("Unused1", IrFunctionKind.Ordinary, 10, true, 0, 1, 1, true, ContractParameterType.Integer,
            [new(0, 10, 15, [new(0, 10, OpCode.INITSLOT, new byte[] { 0, 1 }), new(1, 13, OpCode.PUSH7), new(2, 14, OpCode.RET)], isEntryBlock: true)]);
        IrFunction dup1 = new("Dup1", IrFunctionKind.Ordinary, 20, true, 0, 1, 1, true, ContractParameterType.Integer,
            [new(0, 20, 26, [new(0, 20, OpCode.INITSLOT, new byte[] { 0, 1 }), new(1, 23, OpCode.LDARG0), new(2, 24, OpCode.LDARG0), new(3, 25, OpCode.ADD), new(4, 26, OpCode.RET)], isEntryBlock: true)]);
        IrFunction swap1 = new("Swap1", IrFunctionKind.Ordinary, 30, true, 0, 1, 1, true, ContractParameterType.Integer,
            [new(0, 30, 36, [new(0, 30, OpCode.INITSLOT, new byte[] { 0, 1 }), new(1, 33, OpCode.PUSH5), new(2, 34, OpCode.LDARG0), new(3, 35, OpCode.SUB), new(4, 36, OpCode.RET)], isEntryBlock: true)]);
        IrFunction norm2 = new("Norm2", IrFunctionKind.Ordinary, 40, true, 0, 2, 2, true, ContractParameterType.Integer,
            [new(0, 40, 46, [new(0, 40, OpCode.INITSLOT, new byte[] { 0, 2 }), new(1, 43, OpCode.LDARG1), new(2, 44, OpCode.LDARG0), new(3, 45, OpCode.SUB), new(4, 46, OpCode.RET)], isEntryBlock: true)]);
        IrFunction swap2 = new("Swap2", IrFunctionKind.Ordinary, 50, true, 0, 2, 2, true, ContractParameterType.Integer,
            [new(0, 50, 56, [new(0, 50, OpCode.INITSLOT, new byte[] { 0, 2 }), new(1, 53, OpCode.LDARG0), new(2, 54, OpCode.LDARG1), new(3, 55, OpCode.SUB), new(4, 56, OpCode.RET)], isEntryBlock: true)]);
        IrBasicBlock callerB = new(0, 0, 15,
        [
            new(0, 0, OpCode.PUSH3),
            new(1, 1, OpCode.CALL_L, branchTargetOffset: 10) { TargetFunction = unused1 },
            new(2, 2, OpCode.CALL_L, branchTargetOffset: 20) { TargetFunction = dup1 },
            new(3, 3, OpCode.CALL_L, branchTargetOffset: 30) { TargetFunction = swap1 },
            new(4, 4, OpCode.PUSH2),
            new(5, 5, OpCode.CALL_L, branchTargetOffset: 40) { TargetFunction = norm2 },
            new(6, 6, OpCode.PUSH1),
            new(7, 7, OpCode.CALL_L, branchTargetOffset: 50) { TargetFunction = swap2 },
            new(8, 8, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction caller = new("main", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [callerB], isExported: true, abiName: "main");
        IrModule inlineMod = new("LeafInlineMod", 0, [caller, unused1, dup1, swap1, norm2, swap2]);
        (IrModule inlinedMod, IrOptimizationReport inlineRep) = IrLeafInliner.InlineLeafFunctions(inlineMod);
        Assert.AreEqual(5, inlineRep.CallsInlined);
        Assert.AreEqual(0, IrStackVerifier.Verify(inlinedMod).Count);

        // 3. IrDevirtualizer: disables vtable devirtualization when SETITEM/APPEND mutates arrays in module.
        IrBasicBlock targetB = new(0, 50, 51, [new(0, 50, OpCode.PUSH7), new(1, 51, OpCode.RET)], isEntryBlock: true);
        IrFunction targetFn = new("VtableTarget", IrFunctionKind.Ordinary, 50, false, 0, 0, 0, true, ContractParameterType.Integer, [targetB]);
        IrBasicBlock initB = new(0, 0, 10,
        [
            new(0, 0, OpCode.INITSSLOT, new byte[] { 1 }),
            new(1, 2, OpCode.PUSHA, branchTargetOffset: 50) { TargetFunction = targetFn },
            new(2, 7, OpCode.PUSH1),
            new(3, 8, OpCode.PACK),
            new(4, 9, OpCode.STSFLD0),
            new(5, 10, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction initFn = new("_initialize", IrFunctionKind.StaticInitializer, 0, false, 0, 0, 0, false, ContractParameterType.Void, [initB]);
        IrBasicBlock mutB = new(0, 20, 28,
        [
            new(0, 20, OpCode.NEWARRAY0),
            new(1, 21, OpCode.PUSH1),
            new(2, 22, OpCode.APPEND),
            new(3, 23, OpCode.LDSFLD0),
            new(4, 24, OpCode.PUSH0),
            new(5, 25, OpCode.PICKITEM),
            new(6, 26, OpCode.CALLA, callSignature: new IrCallSignature(0, true)),
            new(7, 27, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction mutCaller = new("run", IrFunctionKind.Ordinary, 20, false, 0, 0, 0, true, ContractParameterType.Integer, [mutB], isExported: true, abiName: "run");
        IrModule mutMod = new("MutVtableMod", 1, [initFn, mutCaller, targetFn]);
        (_, IrOptimizationReport mutRep) = IrDevirtualizer.Devirtualize(mutMod);
        Assert.AreEqual(0, mutRep.InstructionsEliminated);
    }

    [TestMethod]
    public void Test_ObjectVtableDevirt()
    {
        // 1. Closed-world monomorphic C# virtual dispatch (instance + non-instance variants).
        IrBasicBlock instTargetB = new(0, 100, 102,
        [
            new(0, 100, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 103, OpCode.DROP),
            new(2, 104, OpCode.PUSH7),
            new(3, 105, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction instTarget = new("VirtualInstImpl", IrFunctionKind.Ordinary, 100, true, 0, 1, 1, true, ContractParameterType.Integer, [instTargetB]);

        IrBasicBlock staticTargetB = new(0, 120, 121,
        [
            new(0, 120, OpCode.PUSH9),
            new(1, 121, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction staticTarget = new("VirtualStaticImpl", IrFunctionKind.Ordinary, 120, false, 0, 0, 0, true, ContractParameterType.Integer, [staticTargetB]);

        IrBasicBlock initB = new(0, 0, 15,
        [
            new(0, 0, OpCode.INITSSLOT, new byte[] { 1 }),
            new(1, 2, OpCode.PUSHA, branchTargetOffset: 120) { TargetFunction = staticTarget },
            new(2, 7, OpCode.PUSHA, branchTargetOffset: 100) { TargetFunction = instTarget },
            new(3, 12, OpCode.PUSH2),
            new(4, 13, OpCode.PACK),
            new(5, 14, OpCode.STSFLD0),
            new(6, 15, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction initFn = new("_initialize", IrFunctionKind.StaticInitializer, 0, false, 0, 0, 0, false, ContractParameterType.Void, [initB]);

        IrBasicBlock objCallB = new(0, 20, 50,
        [
            // NeoVM PACKSTRUCT pops top-down into 0..count-1, so LDSFLD0 is pushed first (index size-1).
            new(0, 20, OpCode.LDSFLD0),
            new(1, 21, OpCode.PUSH1),
            new(2, 22, OpCode.PUSH2),
            new(3, 23, OpCode.PACKSTRUCT),
            new(4, 24, OpCode.DUP),
            new(5, 25, OpCode.DUP),
            new(6, 26, OpCode.SIZE),
            new(7, 27, OpCode.DEC),
            new(8, 28, OpCode.PICKITEM),
            new(9, 29, OpCode.PUSH0),
            new(10, 30, OpCode.PICKITEM),
            new(11, 31, OpCode.CALLA, callSignature: new IrCallSignature(1, true)),
            new(12, 32, OpCode.DROP),
            new(13, 33, OpCode.LDSFLD0),
            new(14, 34, OpCode.PUSH1),
            new(15, 35, OpCode.PUSH2),
            new(16, 36, OpCode.PACKSTRUCT),
            new(17, 37, OpCode.DUP),
            new(18, 38, OpCode.DUP),
            new(19, 39, OpCode.SIZE),
            new(20, 40, OpCode.DEC),
            new(21, 41, OpCode.PICKITEM),
            new(22, 42, OpCode.PUSH1),
            new(23, 43, OpCode.PICKITEM),
            new(24, 44, OpCode.SWAP),
            new(25, 45, OpCode.DROP),
            new(26, 46, OpCode.CALLA, callSignature: new IrCallSignature(0, true)),
            new(27, 47, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction objCaller = new("callVirtual", IrFunctionKind.Ordinary, 20, false, 0, 0, 0, true, ContractParameterType.Integer, [objCallB], isExported: true, abiName: "callVirtual");
        IrModule vtableMod = new("ClosedWorldObjMod", 1, [initFn, objCaller, instTarget, staticTarget]);
        (IrModule devirtMod, IrOptimizationReport devirtRep) = IrDevirtualizer.Devirtualize(vtableMod);
        Assert.AreEqual(2, devirtRep.InstructionsEliminated);
        var callerIns = devirtMod.Functions.Single(static f => f.Name == "callVirtual").BasicBlocks[0].Instructions;
        Assert.IsTrue(callerIns.Any(static i => i.OpCode == OpCode.CALL_L && i.TargetFunction?.Name == "VirtualInstImpl"));
        Assert.IsTrue(callerIns.Any(static i => i.OpCode == OpCode.CALL_L && i.TargetFunction?.Name == "VirtualStaticImpl"));

        // Negative cases: empty NEWSTRUCT0, wrong field/vtable layout, and out-of-range vtable index must NOT devirtualize.
        IrBasicBlock emptyStructB = new(0, 20, 32,
        [
            new(0, 20, OpCode.NEWSTRUCT0),
            new(1, 21, OpCode.DUP),
            new(2, 22, OpCode.DUP),
            new(3, 23, OpCode.SIZE),
            new(4, 24, OpCode.DEC),
            new(5, 25, OpCode.PICKITEM),
            new(6, 26, OpCode.PUSH0),
            new(7, 27, OpCode.PICKITEM),
            new(8, 28, OpCode.CALLA, callSignature: new IrCallSignature(1, true)),
            new(9, 29, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction emptyStructCaller = new("callEmpty", IrFunctionKind.Ordinary, 20, false, 0, 0, 0, true, ContractParameterType.Integer, [emptyStructB], isExported: true, abiName: "callEmpty");
        (_, IrOptimizationReport emptyRep) = IrDevirtualizer.Devirtualize(new IrModule("EmptyStructMod", 1, [initFn, emptyStructCaller, instTarget, staticTarget]));
        Assert.AreEqual(0, emptyRep.InstructionsEliminated);

        IrBasicBlock swappedLayoutB = new(0, 20, 35,
        [
            new(0, 20, OpCode.PUSH1),
            new(1, 21, OpCode.LDSFLD0),
            new(2, 22, OpCode.PUSH2),
            new(3, 23, OpCode.PACKSTRUCT),
            new(4, 24, OpCode.DUP),
            new(5, 25, OpCode.DUP),
            new(6, 26, OpCode.SIZE),
            new(7, 27, OpCode.DEC),
            new(8, 28, OpCode.PICKITEM),
            new(9, 29, OpCode.PUSH0),
            new(10, 30, OpCode.PICKITEM),
            new(11, 31, OpCode.CALLA, callSignature: new IrCallSignature(1, true)),
            new(12, 32, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction swappedCaller = new("callSwapped", IrFunctionKind.Ordinary, 20, false, 0, 0, 0, true, ContractParameterType.Integer, [swappedLayoutB], isExported: true, abiName: "callSwapped");
        (_, IrOptimizationReport swappedRep) = IrDevirtualizer.Devirtualize(new IrModule("SwappedLayoutMod", 1, [initFn, swappedCaller, instTarget, staticTarget]));
        Assert.AreEqual(0, swappedRep.InstructionsEliminated);

        IrBasicBlock oobIndexB = new(0, 20, 35,
        [
            new(0, 20, OpCode.LDSFLD0),
            new(1, 21, OpCode.PUSH1),
            new(2, 22, OpCode.PUSH2),
            new(3, 23, OpCode.PACKSTRUCT),
            new(4, 24, OpCode.DUP),
            new(5, 25, OpCode.DUP),
            new(6, 26, OpCode.SIZE),
            new(7, 27, OpCode.DEC),
            new(8, 28, OpCode.PICKITEM),
            new(9, 29, OpCode.PUSH5),
            new(10, 30, OpCode.PICKITEM),
            new(11, 31, OpCode.CALLA, callSignature: new IrCallSignature(1, true)),
            new(12, 32, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction oobCaller = new("callOob", IrFunctionKind.Ordinary, 20, false, 0, 0, 0, true, ContractParameterType.Integer, [oobIndexB], isExported: true, abiName: "callOob");
        (_, IrOptimizationReport oobRep) = IrDevirtualizer.Devirtualize(new IrModule("OobIndexMod", 1, [initFn, oobCaller, instTarget, staticTarget]));
        Assert.AreEqual(0, oobRep.InstructionsEliminated);

        // 2. Remaining Evaluation.cs constant comparisons, ByteString NOTEQUAL, Null!=Null, and SIZE predicates.
        IrBasicBlock evalB = new(0, 0, 80,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 3, OpCode.PUSH2), new(2, 4, OpCode.PUSH5), new(3, 5, OpCode.LT), new(4, 6, OpCode.DROP),
            new(5, 7, OpCode.PUSH2), new(6, 8, OpCode.PUSH5), new(7, 9, OpCode.LE), new(8, 10, OpCode.DROP),
            new(9, 11, OpCode.PUSH5), new(10, 12, OpCode.PUSH2), new(11, 13, OpCode.GT), new(12, 14, OpCode.DROP),
            new(13, 15, OpCode.PUSH5), new(14, 16, OpCode.PUSH2), new(15, 17, OpCode.GE), new(16, 18, OpCode.DROP),
            new(17, 19, OpCode.PUSH5), new(18, 20, OpCode.PUSH5), new(19, 21, OpCode.NUMEQUAL), new(20, 22, OpCode.DROP),
            new(21, 23, OpCode.PUSH5), new(22, 24, OpCode.PUSH2), new(23, 25, OpCode.NUMNOTEQUAL), new(24, 26, OpCode.DROP),
            new(25, 27, OpCode.PUSH5), new(26, 28, OpCode.PUSH2), new(27, 29, OpCode.NOTEQUAL), new(28, 30, OpCode.DROP),
            new(29, 31, OpCode.PUSHDATA1, new byte[] { 0x01, 0x41 }),
            new(30, 34, OpCode.PUSHDATA1, new byte[] { 0x01, 0x42 }),
            new(31, 37, OpCode.NOTEQUAL), new(32, 38, OpCode.DROP),
            new(33, 39, OpCode.PUSHNULL), new(34, 40, OpCode.PUSHNULL), new(35, 41, OpCode.NOTEQUAL), new(36, 42, OpCode.DROP),
            new(37, 43, OpCode.LDARG0), new(38, 44, OpCode.SIZE), new(39, 45, OpCode.PUSH4), new(40, 46, OpCode.LT), new(41, 47, OpCode.DROP),
            new(42, 48, OpCode.LDARG0), new(43, 49, OpCode.SIZE), new(44, 50, OpCode.PUSH4), new(45, 51, OpCode.LE), new(46, 52, OpCode.DROP),
            new(47, 53, OpCode.LDARG0), new(48, 54, OpCode.SIZE), new(49, 55, OpCode.PUSH4), new(50, 56, OpCode.GT), new(51, 57, OpCode.DROP),
            new(52, 58, OpCode.LDARG0), new(53, 59, OpCode.SIZE), new(54, 60, OpCode.PUSH4), new(55, 61, OpCode.GE), new(56, 62, OpCode.DROP),
            new(57, 63, OpCode.LDARG0), new(58, 64, OpCode.SIZE), new(59, 65, OpCode.PUSH4), new(60, 66, OpCode.NUMEQUAL), new(61, 67, OpCode.DROP),
            new(62, 68, OpCode.LDARG0), new(63, 69, OpCode.SIZE), new(64, 70, OpCode.PUSH4), new(65, 71, OpCode.NUMNOTEQUAL), new(66, 72, OpCode.DROP),
            new(67, 73, OpCode.PUSH0), new(68, 74, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction evalFn = new("RemainingEval", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer, [evalB]);
        IrFunctionDataFlow evalFlow = IrDataFlow.Analyze(evalFn, [new IrSlotValue(IrValueKind.Integer), new IrSlotValue(IrValueKind.Integer)]);
        Assert.AreEqual(true, evalFlow.GetProducedValues(evalB.Instructions[3])[0].BoolConstant);
        Assert.AreEqual(true, evalFlow.GetProducedValues(evalB.Instructions[31])[0].BoolConstant);
        Assert.AreEqual(false, evalFlow.GetProducedValues(evalB.Instructions[35])[0].BoolConstant);
        Assert.IsTrue(evalFlow.GetProducedValues(evalB.Instructions[40])[0].Predicate?.CompareToSize == true);
        Assert.IsTrue(evalFlow.GetProducedValues(evalB.Instructions[65])[0].Predicate?.CompareToSize == true);

        // 3. Direct stack-value narrowing (DUP before JMPIF) on Unknown, Boolean, and Integer.
        foreach (IrValueKind kind in new[] { IrValueKind.Unknown, IrValueKind.Boolean, IrValueKind.Integer })
        {
            IrBasicBlock s0 = new(0, 0, 4,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.DUP),
                new(3, 5, OpCode.JMPIF_L, branchTargetOffset: 20),
            ], isEntryBlock: true);
            IrBasicBlock sFalse = new(1, 10, 10, [new(4, 10, OpCode.RET)]);
            IrBasicBlock sTrue = new(2, 20, 20, [new(5, 20, OpCode.RET)]);
            s0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
            s0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
            IrFunction sFn = new($"StackNarrow_{kind}", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Any, [s0, sFalse, sTrue]);
            IrFunctionDataFlow sFlow = IrDataFlow.Analyze(sFn, [new IrSlotValue(kind)]);
            if (kind == IrValueKind.Unknown)
                Assert.IsTrue(sFlow.GetConsumedValues(sTrue.Instructions[0])[0].IsKnownNonNull);
            else if (kind == IrValueKind.Boolean)
                Assert.AreEqual(true, sFlow.GetConsumedValues(sTrue.Instructions[0])[0].BoolConstant);
            else
                Assert.AreEqual(BigInteger.Zero, sFlow.GetConsumedValues(sFalse.Instructions[0])[0].IntConstant);
        }
    }

    [TestMethod]
    public void Test_ExceptionSavedDepths()
    {
        static bool Rejects(IrFunction fn, string expected)
            => IrStackVerifier.Verify(fn).Any(d => d.Message.Contains(expected, StringComparison.Ordinal));

        // 1. Unresolved TRY catch target offset (with valid finally) and unresolved TRY finally target offset (with valid catch).
        IrBasicBlock badCatch = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, branchTargetOffset: 999, secondaryBranchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock badCatchFin = new(1, 20, 20, [new(1, 20, OpCode.ENDFINALLY)]);
        badCatch.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.TryFinally));
        Assert.IsTrue(Rejects(new("BadCatch", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badCatch, badCatchFin]), "TRY catch target"));

        IrBasicBlock badFin = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, branchTargetOffset: 20, secondaryBranchTargetOffset: 999)], isEntryBlock: true);
        IrBasicBlock badFinCatch = new(1, 20, 21, [new(1, 20, OpCode.DROP), new(2, 21, OpCode.RET)]);
        badFin.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.TryCatch));
        Assert.IsTrue(Rejects(new("BadFin", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badFin, badFinCatch]), "TRY finally target"));

        // 2. Unresolved ENDTRY resume target.
        IrBasicBlock er0 = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, branchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock er1 = new(1, 10, 10, [new(1, 10, OpCode.ENDTRY_L, branchTargetOffset: 999)]);
        IrBasicBlock erCatch = new(2, 20, 21, [new(2, 20, OpCode.DROP), new(3, 21, OpCode.RET)]);
        er0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        er0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryCatch));
        Assert.IsTrue(Rejects(new("BadEndTry", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [er0, er1, erCatch]), "ENDTRY resume target"));

        // 3. Conditional and unconditional branches with missing resolved target edges.
        IrBasicBlock badCond = new(0, 0, 1, [new(0, 0, OpCode.PUSHT), new(1, 1, OpCode.JMPIF_L, branchTargetOffset: 999)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadCond", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badCond]), "missing a resolved branch target"));

        IrBasicBlock badJmp = new(0, 0, 0, [new(0, 0, OpCode.JMP_L, branchTargetOffset: 999)], isEntryBlock: true);
        Assert.IsTrue(Rejects(new("BadJmp", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badJmp]), "target could not be resolved"));

        // 4. IntersectSavedDepths (disagreeing saved DEPTH values) & FinallyStacksEqual mismatch at join.
        IrBasicBlock f0 = new(0, 0, 3,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 3, OpCode.TRY_L, secondaryBranchTargetOffset: 30),
        ], isEntryBlock: true);
        IrBasicBlock f1 = new(1, 10, 10, [new(2, 10, OpCode.ENDTRY_L, branchTargetOffset: 40)]);
        IrBasicBlock f2 = new(2, 20, 20, [new(3, 20, OpCode.JMP_L, branchTargetOffset: 40)]);
        IrBasicBlock fFin = new(3, 30, 30, [new(4, 30, OpCode.ENDFINALLY)]);
        IrBasicBlock fJoin = new(4, 40, 40, [new(5, 40, OpCode.RET)]);
        f0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        f0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.UnconditionalBranch)); // not actually used by TRY_L
        f0.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.TryFinally));
        f1.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.EndTryResume));
        f2.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.UnconditionalBranch));
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("FinMismatch", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void,
            [f0, f1, f2, fFin, fJoin])).Count > 0);
    }

    [TestMethod]
    public void Test_CfgLicmOutlinerEdges()
    {
        // 1. IrControlFlowSimplifier: DataFlow-proven JMPIF_L, same-target JMPIF_L, and same-target JMPLT_L.
        IrBasicBlock cf0 = new(0, 0, 5,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.JMPIF_L, branchTargetOffset: 20),
        ], isEntryBlock: true);
        IrBasicBlock cf1 = new(1, 10, 13, [new(3, 10, OpCode.LDARG0), new(4, 11, OpCode.JMPIF_L, branchTargetOffset: 20)]);
        IrBasicBlock cf2 = new(2, 20, 24, [new(5, 20, OpCode.LDARG1), new(6, 21, OpCode.PUSH5), new(7, 22, OpCode.JMPLT_L, branchTargetOffset: 30)]);
        IrBasicBlock cf3 = new(3, 30, 31, [new(8, 30, OpCode.PUSH1), new(9, 31, OpCode.RET)]);
        cf0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        cf0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        cf1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        cf1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalFalse));
        cf2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalTrue));
        cf2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalFalse));
        IrFunction cfFn = new("SimplifyEdges", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer, [cf0, cf1, cf2, cf3]);
        (IrFunction cfOut, IrOptimizationReport cfRep) = IrControlFlowSimplifier.SimplifyControlFlow(
            cfFn,
            static f => IrDataFlow.Analyze(f, [new IrSlotValue(IrValueKind.Boolean, BoolConstant: true), new IrSlotValue(IrValueKind.Integer)]),
            noReturnFunctions: null);
        Assert.IsTrue(cfRep.BranchesSimplified >= 2);
        Assert.IsNotNull(cfOut);

        IrBasicBlock cfSame0 = new(0, 0, 4,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.JMPIF_L, branchTargetOffset: 20),
        ], isEntryBlock: true);
        IrBasicBlock cfSame1 = new(1, 20, 21, [new(3, 20, OpCode.PUSH1), new(4, 21, OpCode.RET)]);
        cfSame0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalTrue));
        cfSame0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        IrFunction cfSameFn = new("SameTargetBool", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Integer, [cfSame0, cfSame1]);
        (_, IrOptimizationReport cfSameRep) = IrControlFlowSimplifier.SimplifyControlFlow(
            cfSameFn,
            static f => IrDataFlow.Analyze(f, [new IrSlotValue(IrValueKind.Boolean)]),
            noReturnFunctions: null);
        Assert.IsTrue(cfSameRep.BranchesSimplified >= 1);

        // 2. IrLicm: hoist repeated loop-header [LDARG0, SIZE] into single-entry preheader.
        IrBasicBlock pre = new(0, 0, 4,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 1 }),
            new(1, 3, OpCode.PUSH0),
            new(2, 4, OpCode.STLOC0),
        ], isEntryBlock: true);
        IrBasicBlock hdr = new(1, 10, 22,
        [
            new(3, 10, OpCode.LDLOC0),
            new(4, 11, OpCode.LDARG0),
            new(5, 12, OpCode.SIZE),
            new(6, 13, OpCode.JMPGE_L, branchTargetOffset: 40),
        ]);
        IrBasicBlock lBody = new(2, 25, 36,
        [
            new(7, 25, OpCode.LDARG0),
            new(8, 26, OpCode.SIZE),
            new(9, 27, OpCode.DROP),
            new(10, 28, OpCode.LDARG0),
            new(11, 29, OpCode.SIZE),
            new(12, 30, OpCode.DROP),
            new(13, 31, OpCode.LDLOC0),
            new(14, 32, OpCode.INC),
            new(15, 33, OpCode.STLOC0),
            new(16, 34, OpCode.JMP_L, branchTargetOffset: 10),
        ]);
        IrBasicBlock lExit = new(3, 40, 41, [new(17, 40, OpCode.LDLOC0), new(18, 41, OpCode.RET)]);
        pre.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        hdr.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalTrue));
        hdr.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalFalse));
        lBody.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.UnconditionalBranch));
        IrFunction licmFn = new("HoistSize", IrFunctionKind.Ordinary, 0, true, 1, 1, 1, true, ContractParameterType.Integer, [pre, hdr, lBody, lExit]);
        (IrFunction licmOut, IrOptimizationReport licmRep) = RunGvn(licmFn);
        Assert.IsTrue(licmRep.HasChanges);
        Assert.AreEqual(2, licmOut.LocalSlotCount);

        // 3. IrOutliner: Case A repeated 1-block cold slow path outlined into shared helper.
        static IrBasicBlock MakeColdBlock(int id, int startOff, int mergeOff, int baseIdx) => new(id, startOff, startOff + 10,
        [
            new(baseIdx + 0, startOff + 0, OpCode.PUSH1),
            new(baseIdx + 1, startOff + 1, OpCode.ADD),
            new(baseIdx + 2, startOff + 2, OpCode.PUSH1),
            new(baseIdx + 3, startOff + 3, OpCode.SUB),
            new(baseIdx + 4, startOff + 4, OpCode.PUSHINT32, new byte[] { 0, 0, 0, 0x10 }),
            new(baseIdx + 5, startOff + 5, OpCode.MOD),
            new(baseIdx + 6, startOff + 6, OpCode.PUSHINT32, new byte[] { 1, 0, 0, 0 }),
            new(baseIdx + 7, startOff + 7, OpCode.ADD),
            new(baseIdx + 8, startOff + 8, OpCode.JMP_L, branchTargetOffset: mergeOff),
        ]);
        IrBasicBlock og1 = new(0, 0, 5,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.DUP),
            new(2, 2, OpCode.SIZE),
            new(3, 3, OpCode.PUSH4),
            new(4, 4, OpCode.JMPLE_L, branchTargetOffset: 100),
        ], isEntryBlock: true);
        IrBasicBlock os1 = MakeColdBlock(1, 10, 100, 10);
        IrBasicBlock og2 = new(2, 100, 104,
        [
            new(20, 100, OpCode.DUP),
            new(21, 101, OpCode.SIZE),
            new(22, 102, OpCode.PUSH4),
            new(23, 103, OpCode.JMPLE_L, branchTargetOffset: 200),
        ]);
        IrBasicBlock os2 = MakeColdBlock(3, 110, 200, 30);
        IrBasicBlock oEnd = new(4, 200, 200, [new(40, 200, OpCode.RET)]);
        og1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        og1.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        os1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.UnconditionalBranch));
        og2.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.ConditionalTrue));
        og2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalFalse));
        os2.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.UnconditionalBranch));
        IrFunction oFn = new("OutlineCaseA", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [og1, os1, og2, os2, oEnd]);
        IrModule oMod = new("OutlineCaseAMod", 0, [oFn]);
        (IrModule oOut, IrOptimizationReport oRep) = IrOutliner.OutlineColdRegions(oMod);
        Assert.IsTrue(oRep.HasChanges);
        Assert.IsTrue(oOut.Functions.Any(static f => f.Kind == IrFunctionKind.OutlinedHelper));

        // 4. InferReturnValueKind: heterogeneous returns -> Unknown; homogeneous -> Integer.
        IrBasicBlock h0 = new(0, 0, 2, [new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }), new(1, 3, OpCode.LDARG0), new(2, 4, OpCode.JMPIF_L, branchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock h1 = new(1, 10, 11, [new(3, 10, OpCode.PUSH1), new(4, 11, OpCode.RET)]);
        IrBasicBlock h2 = new(2, 20, 21, [new(5, 20, OpCode.PUSHT), new(6, 21, OpCode.RET)]);
        h0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        h0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        IrFunction hetFn = new("HetRet", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Any, [h0, h1, h2]);
        Assert.AreEqual(IrValueKind.Unknown, hetFn.AnalyzeDataFlow().InferReturnValueKind());
    }

    [TestMethod]
    public void Test_RawNullReturnInference()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class Echo
            {
                public virtual BigInteger Pass(BigInteger value) => value;
            }

            public class Contract : SmartContract
            {
                private static BigInteger Identity(BigInteger value) => value;

                public static bool TestDirect(BigInteger value)
                    => (object)Identity(value) is null;

                public static bool TestDelegate(BigInteger value)
                {
                    Func<BigInteger, BigInteger> fn = Identity;
                    return (object)fn(value) is null;
                }

                public static bool TestVirtual(BigInteger value)
                    => (object)new Echo().Pass(value) is null;
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.NoInline = true;
        baseOpts.UseNeoIr = false;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, baseManifest, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.NoInline = true;
        irOpts.UseNeoIr = true;
        irOpts.Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        var (irNef, irManifest, _) = irCtx.CreateResults();

        var baseEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var baseContract = baseEngine.Deploy<RawNullReturnContract>(baseNef, baseManifest);
        var irEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var irContract = irEngine.Deploy<RawNullReturnContract>(irNef, irManifest);

        Assert.AreEqual(true, baseContract.TestDirect(null));
        Assert.AreEqual(true, irContract.TestDirect(null));
        Assert.AreEqual(false, baseContract.TestDirect(42));
        Assert.AreEqual(false, irContract.TestDirect(42));

        Assert.AreEqual(true, baseContract.TestDelegate(null));
        Assert.AreEqual(true, irContract.TestDelegate(null));
        Assert.AreEqual(false, baseContract.TestDelegate(42));
        Assert.AreEqual(false, irContract.TestDelegate(42));

        Assert.AreEqual(true, baseContract.TestVirtual(null));
        Assert.AreEqual(true, irContract.TestVirtual(null));
        Assert.AreEqual(false, baseContract.TestVirtual(42));
        Assert.AreEqual(false, irContract.TestVirtual(42));
    }

    public abstract class RawNullReturnContract(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("testDirect")]
        public abstract bool? TestDirect(object? value);
        [System.ComponentModel.DisplayName("testDelegate")]
        public abstract bool? TestDelegate(object? value);
        [System.ComponentModel.DisplayName("testVirtual")]
        public abstract bool? TestVirtual(object? value);
    }

    [TestMethod]
    public void Test_MonomorphicVirtualDevirt()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class Counter
            {
                public int Offset = 10;
                public virtual int Compute(int x) => x + Offset;
            }

            public class Contract : SmartContract
            {
                public static int Run(int x)
                {
                    Counter c = new();
                    return c.Compute(x);
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.NoInline = true;
        baseOpts.UseNeoIr = false;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, baseManifest, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.NoInline = true;
        irOpts.UseNeoIr = true;
        irOpts.Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        var (irNef, irManifest, _) = irCtx.CreateResults();

        Script irScript = new(irNef.Script);
        bool hasCalla = false;
        for (int ip = 0; ip < irScript.Length;)
        {
            VM.Instruction ins = irScript.GetInstruction(ip);
            if (ins.OpCode == OpCode.CALLA)
            {
                hasCalla = true;
                break;
            }
            ip += ins.Size;
        }
        Assert.IsFalse(hasCalla,
            "Monomorphic virtual dispatch on a proven object vtable should devirtualize under NeoIR.");

        var baseEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var baseContract = baseEngine.Deploy<VirtualDispatchContract>(baseNef, baseManifest);
        var irEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var irContract = irEngine.Deploy<VirtualDispatchContract>(irNef, irManifest);

        Assert.AreEqual(new BigInteger(17), baseContract.Run(7));
        Assert.AreEqual(new BigInteger(17), irContract.Run(7));
    }

    public abstract class VirtualDispatchContract(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("run")]
        public abstract BigInteger? Run(BigInteger x);
    }

    [TestMethod]
    public void Test_GvnBufferConvertMutation()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class BufferSnapshotContract : SmartContract
            {
                public static bool CheckMutatedSnapshot(byte initial)
                {
                    byte[] buf = new byte[2];
                    buf[0] = initial;
                    ByteString before = (ByteString)buf;
                    buf[0] ^= 0xFF;
                    ByteString after = (ByteString)buf;
                    return before == after;
                }

                public static bool CheckMemcpyMutatedSnapshot(byte initial, byte replacement)
                {
                    byte[] dst = new byte[2];
                    dst[0] = initial;
                    byte[] src = new byte[2];
                    src[0] = replacement;
                    ByteString before = (ByteString)dst;
                    dst[0] = src[0];
                    ByteString after = (ByteString)dst;
                    return before == after;
                }

                public static bool CheckImmutableIntConvertGvn(BigInteger x)
                {
                    ByteString a = (ByteString)(object)x;
                    ByteString b = (ByteString)(object)x;
                    return a == b;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.UseNeoIr = false;
        CompilationContext baseCtx = TestHelper.CompileSingleContract(Source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(Source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        // Direct IR-level test for MEMCPY invalidation in IrGvn (Buffer; CONVERT ByteString across MEMCPY).
        IrFunction memcpyFn = BuildMemcpyConvertFunction();
        IrFunctionDataFlow memcpyFlow = IrDataFlow.Analyze(memcpyFn);
        IrDominatorTree domTree = memcpyFn.BuildDominatorTree();
        IrLoopInfo loopInfo = memcpyFn.BuildLoopInfo();
        (IrFunction gvnFn, IrOptimizationReport gvnReport) = IrGvn.Run(memcpyFn, memcpyFlow, domTree, loopInfo);
        int convertCount = gvnFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Count(static i => i.OpCode == OpCode.CONVERT);
        Assert.AreEqual(2, convertCount, "IrGvn must not CSE Buffer CONVERT ByteString across MEMCPY.");
        Assert.AreEqual(0, gvnReport.InstructionsEliminated);

        var (baseNef, baseManifest, _) = baseCtx.CreateResults();
        var (irNef, irManifest, _) = irCtx.CreateResults();

        var baseEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var baseContract = baseEngine.Deploy<BufferSnapshotContractProxy>(baseNef, baseManifest);
        var irEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var irContract = irEngine.Deploy<BufferSnapshotContractProxy>(irNef, irManifest);

        Assert.AreEqual(false, baseContract.CheckMutatedSnapshot(0x01));
        Assert.AreEqual(false, irContract.CheckMutatedSnapshot(0x01));
        Assert.AreEqual(false, baseContract.CheckMemcpyMutatedSnapshot(0x01, 0x99));
        Assert.AreEqual(false, irContract.CheckMemcpyMutatedSnapshot(0x01, 0x99));
        Assert.AreEqual(true, irContract.CheckImmutableIntConvertGvn(42));
    }

    private static IrFunction BuildMemcpyConvertFunction()
    {
        // INITSLOT 1, 2
        // LDARG0; CONVERT ByteString; STLOC0
        // LDARG0; PUSH0; LDARG1; PUSH0; PUSH1; MEMCPY
        // LDARG0; CONVERT ByteString; LDLOC0; EQUAL; RET
        byte[] bsOpnd = [(byte)StackItemType.ByteString];
        List<IrInstruction> ins =
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.CONVERT, bsOpnd),
            new(3, 6, OpCode.STLOC0),
            new(4, 7, OpCode.LDARG0),
            new(5, 8, OpCode.PUSH0),
            new(6, 9, OpCode.LDARG1),
            new(7, 10, OpCode.PUSH0),
            new(8, 11, OpCode.PUSH1),
            new(9, 12, OpCode.MEMCPY),
            new(10, 13, OpCode.LDARG0),
            new(11, 14, OpCode.CONVERT, bsOpnd),
            new(12, 16, OpCode.LDLOC0),
            new(13, 17, OpCode.EQUAL),
            new(14, 18, OpCode.RET),
        ];
        IrBasicBlock block = new(0, 0, 19, ins, isEntryBlock: true);
        return new IrFunction("Test.MemcpyConvert", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Boolean, [block]);
    }

    public abstract class BufferSnapshotContractProxy(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("checkMutatedSnapshot")]
        public abstract bool? CheckMutatedSnapshot(BigInteger initial);

        [System.ComponentModel.DisplayName("checkMemcpyMutatedSnapshot")]
        public abstract bool? CheckMemcpyMutatedSnapshot(BigInteger initial, BigInteger replacement);

        [System.ComponentModel.DisplayName("checkImmutableIntConvertGvn")]
        public abstract bool? CheckImmutableIntConvertGvn(BigInteger x);
    }

    [TestMethod]
    public void Test_ChainedConvertRewrite()
    {
        // 1. Synthetic Buffer -> CONVERT ByteString -> CONVERT ByteString (must leave one CONVERT ByteString).
        byte[] bsOpnd = [(byte)StackItemType.ByteString];
        byte[] intOpnd = [(byte)StackItemType.Integer];
        byte[] boolOpnd = [(byte)StackItemType.Boolean];

        IrFunction bufDoubleConv = new(
            "Test.BufDoubleConvert",
            IrFunctionKind.Ordinary,
            0,
            true,
            0,
            2,
            2,
            true,
            ContractParameterType.ByteArray,
            [
                new IrBasicBlock(0, 0, 10,
                [
                    new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
                    new(1, 3, OpCode.LDARG0),
                    new(2, 4, OpCode.LDARG1),
                    new(3, 5, OpCode.CAT),
                    new(4, 6, OpCode.CONVERT, bsOpnd),
                    new(5, 8, OpCode.CONVERT, bsOpnd),
                    new(6, 10, OpCode.RET),
                ], isEntryBlock: true)
            ]);
        (IrFunction bufOut, _) = IrPriceGuidedRewriter.RewriteCheapest(bufDoubleConv, static f => f.AnalyzeDataFlow());
        Assert.AreEqual(1, bufOut.BasicBlocks.SelectMany(static b => b.Instructions).Count(static i => i.OpCode == OpCode.CONVERT));
        using (ExecutionEngine bufEngine = new())
        {
            bufEngine.LoadScript(AssembleLinearInstructions(bufOut.BasicBlocks[0].Instructions));
            bufEngine.Push(new ByteString(new byte[] { 0x02 })); // arg1
            bufEngine.Push(new ByteString(new byte[] { 0x01 })); // arg0
            Assert.AreEqual(VMState.HALT, bufEngine.Execute());
            Assert.AreEqual(StackItemType.ByteString, bufEngine.ResultStack.Pop().Type);
        }

        // 2. Synthetic Boolean -> CONVERT Integer -> CONVERT Integer must return StackItemType.Integer.
        IrFunction boolIntDoubleConv = new(
            "Test.BoolIntDoubleConvert",
            IrFunctionKind.Ordinary,
            0,
            true,
            0,
            1,
            1,
            true,
            ContractParameterType.Integer,
            [
                new IrBasicBlock(0, 0, 9,
                [
                    new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                    new(1, 3, OpCode.LDARG0),
                    new(2, 4, OpCode.CONVERT, boolOpnd),
                    new(3, 6, OpCode.CONVERT, intOpnd),
                    new(4, 8, OpCode.CONVERT, intOpnd),
                    new(5, 10, OpCode.RET),
                ], isEntryBlock: true)
            ]);
        (IrFunction boolIntOut, _) = IrPriceGuidedRewriter.RewriteCheapest(boolIntDoubleConv, static f => f.AnalyzeDataFlow());
        using (ExecutionEngine boolIntEngine = new())
        {
            boolIntEngine.LoadScript(AssembleLinearInstructions(boolIntOut.BasicBlocks[0].Instructions));
            boolIntEngine.Push(StackItem.True); // arg0
            Assert.AreEqual(VMState.HALT, boolIntEngine.Execute());
            StackItem intResult = boolIntEngine.ResultStack.Pop();
            Assert.AreEqual(StackItemType.Integer, intResult.Type);
            Assert.AreEqual(BigInteger.One, intResult.GetInteger());
        }

        // 3. Synthetic Boolean -> CONVERT Integer -> PUSH1 -> POW must not elide both CONVERT and POW.
        IrFunction boolConvPow = new(
            "Test.BoolConvertPow1",
            IrFunctionKind.Ordinary,
            0,
            true,
            0,
            1,
            1,
            true,
            ContractParameterType.Integer,
            [
                new IrBasicBlock(0, 0, 9,
                [
                    new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                    new(1, 3, OpCode.LDARG0),
                    new(2, 4, OpCode.CONVERT, boolOpnd),
                    new(3, 6, OpCode.CONVERT, intOpnd),
                    new(4, 8, OpCode.PUSH1),
                    new(5, 9, OpCode.POW),
                    new(6, 10, OpCode.RET),
                ], isEntryBlock: true)
            ]);
        (IrFunction powOut, _) = IrPriceGuidedRewriter.RewriteCheapest(boolConvPow, static f => f.AnalyzeDataFlow());
        using (ExecutionEngine powEngine = new())
        {
            powEngine.LoadScript(AssembleLinearInstructions(powOut.BasicBlocks[0].Instructions));
            powEngine.Push(StackItem.True); // arg0
            Assert.AreEqual(VMState.HALT, powEngine.Execute());
            StackItem powResult = powEngine.ResultStack.Pop();
            Assert.AreEqual(StackItemType.Integer, powResult.Type);
            Assert.AreEqual(BigInteger.One, powResult.GetInteger());
        }

        // 4. Synthetic cross-block STLOC -> LDLOC -> CONVERT ByteString must preserve ByteString.
        IrBasicBlock entry = new(0, 0, 9,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.LDARG1),
            new(3, 5, OpCode.CAT),
            new(4, 6, OpCode.CONVERT, bsOpnd),
            new(5, 8, OpCode.STLOC0),
            new(6, 9, OpCode.JMP, branchTargetOffset: 11),
        ], isEntryBlock: true);
        IrBasicBlock exit = new(1, 11, 15,
        [
            new(7, 11, OpCode.LDLOC0),
            new(8, 12, OpCode.CONVERT, bsOpnd),
            new(9, 14, OpCode.RET),
        ]);
        entry.AddEdge(new IrControlFlowEdge(exit.Id, IrEdgeKind.UnconditionalBranch));
        IrFunction crossBlock = new(
            "Test.CrossBlockDoubleConvert",
            IrFunctionKind.Ordinary,
            0,
            true,
            1,
            2,
            2,
            true,
            ContractParameterType.ByteArray,
            [entry, exit]);
        (IrFunction cbOut, _) = IrPriceGuidedRewriter.RewriteCheapest(crossBlock, static f => f.AnalyzeDataFlow());
        Assert.AreEqual(1, cbOut.BasicBlocks.SelectMany(static b => b.Instructions).Count(static i => i.OpCode == OpCode.CONVERT));

        // 5. End-to-end contract with inlined CAT -> CONVERT ByteString stored as Map key and compared with ==.
        const string Source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class DoubleConvertContract : SmartContract
            {
                private static ByteString ConcatBytes(ByteString a, ByteString b) => (ByteString)(a + b);

                public static bool CheckMapKey(ByteString a, ByteString b)
                {
                    ByteString key = (ByteString)ConcatBytes(a, b);
                    Map<ByteString, BigInteger> map = new();
                    map[key] = 7;
                    return map.HasKey(key) && key == (ByteString)(a + b);
                }

                public static object CheckBoolToInt(bool flag)
                {
                    BigInteger n = flag ? 1 : 0;
                    return n;
                }
            }
            """;

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(Source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        var irEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var (irNef, irManifest, _) = irCtx.CreateResults();
        var irContract = irEngine.Deploy<DoubleConvertProxy>(irNef, irManifest);
        Assert.AreEqual(true, irContract.CheckMapKey("ab"u8.ToArray(), "cd"u8.ToArray()));
        StackItem? boolToIntRes = irContract.CheckBoolToInt(true) as StackItem;
        Assert.IsNotNull(boolToIntRes);
        Assert.AreEqual(StackItemType.Integer, boolToIntRes.Type);
        Assert.AreEqual(BigInteger.One, boolToIntRes.GetInteger());
    }

    public abstract class DoubleConvertProxy(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("checkMapKey")]
        public abstract bool? CheckMapKey(byte[] a, byte[] b);

        [System.ComponentModel.DisplayName("checkBoolToInt")]
        public abstract object? CheckBoolToInt(bool flag);
    }

    [TestMethod]
    public void Test_DevirtDowncastAndForgery()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public struct PlainPair
            {
                public BigInteger A;
            }

            public class DowncastBase
            {
                public BigInteger Tag = 1;
                public virtual BigInteger GetValue() => Tag;
            }

            public class DowncastDerived : DowncastBase
            {
                public virtual BigInteger OnlyInDerived() => Tag + 100;
            }

            public class ForgedVault
            {
                public BigInteger Balance = 42;
                public virtual BigInteger GetBalance() => Balance;
            }

            public class DevirtSecurityContract : SmartContract
            {
                private static object MakeBase() => new DowncastBase();
                private static object MakeDerived() => new DowncastDerived();
                private static object MakePlain() => new PlainPair { A = 9 };
                private static object MakeVault() => new ForgedVault();

                public static BigInteger RunDowncast(int kind)
                {
                    object obj = kind switch
                    {
                        0 => MakeBase(),
                        1 => MakeDerived(),
                        _ => MakePlain(),
                    };
                    return ((DowncastDerived)obj).OnlyInDerived();
                }

                public static BigInteger ReadVault(object arg)
                {
                    return ((ForgedVault)arg).GetBalance();
                }

                public static BigInteger RealVaultBalance() => ((ForgedVault)MakeVault()).GetBalance();
            }
            """;

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(Source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        var (irNef, irManifest, _) = irCtx.CreateResults();
        var engine = new Neo.SmartContract.Testing.TestEngine(true);
        var contract = engine.Deploy<DevirtSecurityProxy>(irNef, irManifest);

        Assert.AreEqual(new BigInteger(101), contract.RunDowncast(1));
        Assert.AreEqual(new BigInteger(42), contract.RealVaultBalance());

        // Base instance (vtable len 1) downcast to Derived calling OnlyInDerived() (idx 1) must FAULT.
        Assert.ThrowsExactly<Neo.SmartContract.Testing.Exceptions.TestException>(() => contract.RunDowncast(0));
        // Boxed value struct passed to `obj is DowncastDerived` must FAULT rather than invoking OnlyInDerived().
        Assert.ThrowsExactly<Neo.SmartContract.Testing.Exceptions.TestException>(() => contract.RunDowncast(2));

        // External forged Struct { 777 } passed to public ReadVault(object) must FAULT instead of returning 777.
        using ScriptBuilder forgedCall = new();
        forgedCall.EmitPush(777);
        forgedCall.EmitPush(1);
        forgedCall.Emit(OpCode.PACKSTRUCT);
        forgedCall.EmitPush(1);
        forgedCall.Emit(OpCode.PACK);
        forgedCall.EmitPush((byte)CallFlags.All);
        forgedCall.EmitPush("readVault");
        forgedCall.EmitPush(contract.Hash.GetSpan().ToArray());
        forgedCall.EmitSysCall(ApplicationEngine.System_Contract_Call);
        Assert.ThrowsExactly<Neo.SmartContract.Testing.Exceptions.TestException>(
            () => engine.Execute(new Script(forgedCall.ToArray())));
    }

    public abstract class DevirtSecurityProxy(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("runDowncast")]
        public abstract BigInteger? RunDowncast(BigInteger kind);

        [System.ComponentModel.DisplayName("realVaultBalance")]
        public abstract BigInteger? RealVaultBalance();
    }

    [TestMethod]
    public void Test_ConditionalEmptyVoidCall()
    {
        const string Source = """
            using Neo.SmartContract.Framework;

            public class EmptyVoidTarget
            {
                public void VoidMethod() { }
            }

            public class EmptyVoidContract : SmartContract
            {
                public static int CallConditional(bool isNull)
                {
                    EmptyVoidTarget? target = isNull ? null : new EmptyVoidTarget();
                    target?.VoidMethod();
                    return 7;
                }
            }
            """;

        CompilationOptions options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.Basic;
        options.VerifyIr = true;
        options.OptimizeIr = false;
        CompilationContext ctx = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        Assert.IsFalse(ctx.Diagnostics.Any(static d => d.Id == "NC5002"));

        var (nef, manifest, debugInfo) = ctx.CreateResults();
        var methodRange = ((Neo.Json.JArray)debugInfo["methods"]!)
            .OfType<Neo.Json.JObject>()
            .Single(static m => m["name"]!.AsString().EndsWith(",CallConditional", StringComparison.Ordinal))["range"]!
            .AsString().Split('-');
        int startIp = int.Parse(methodRange[0]);
        int endIp = int.Parse(methodRange[1]);
        Script script = new(nef.Script);
        int ip = startIp;
        while (ip <= endIp && ip < script.Length)
        {
            VM.Instruction ins = script.GetInstruction(ip);
            Assert.IsFalse(ins.OpCode is OpCode.CALL or OpCode.CALL_L,
                "Empty void instance method call should be dropped directly without emitting CALL.");
            ip += ins.Size;
        }
        var engine = new Neo.SmartContract.Testing.TestEngine(true);
        var contract = engine.Deploy<EmptyVoidProxy>(nef, manifest);
        Assert.AreEqual(new BigInteger(7), contract.CallConditional(true));
        Assert.AreEqual(new BigInteger(7), contract.CallConditional(false));
    }

    public abstract class EmptyVoidProxy(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("callConditional")]
        public abstract BigInteger? CallConditional(bool isNull);
    }

    [TestMethod]
    public void Test_ConvertBufferAliasSnapshot()
    {
        // Unknown non-null argument -> CONVERT Buffer -> CONVERT ByteString -> mutate arg0 -> CAT "":
        // when arg0 is already a Buffer([0x01]), CONVERT Buffer returns `this` rather than allocating,
        // so CONVERT ByteString must be preserved to retain the pre-mutation [0x01] snapshot.
        IrBasicBlock entry = new(0, 0, 6,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.ISNULL),
            new(3, 5, OpCode.JMPIF, new byte[] { 15 }, branchTargetOffset: 20),
        ], isEntryBlock: true);

        IrBasicBlock body = new(1, 7, 19,
        [
            new(4, 7, OpCode.LDARG0),
            new(5, 8, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
            new(6, 10, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(7, 12, OpCode.LDARG0),
            new(8, 13, OpCode.PUSH0),
            new(9, 14, OpCode.PUSH2),
            new(10, 15, OpCode.SETITEM),
            new(11, 16, OpCode.PUSHDATA1, new byte[] { 0x00 }),
            new(12, 18, OpCode.CAT),
            new(13, 19, OpCode.RET),
        ]);

        IrBasicBlock nullRet = new(2, 20, 21,
        [
            new(14, 20, OpCode.PUSHNULL),
            new(15, 21, OpCode.RET),
        ]);

        entry.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        entry.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));

        IrFunction unoptFn = new(
            "SnapshotAlias",
            IrFunctionKind.Ordinary,
            0,
            true,
            0,
            1,
            1,
            true,
            ContractParameterType.ByteArray,
            [entry, body, nullRet],
            parameters: [new("arg", 0, ContractParameterType.Any)],
            isExported: true);

        (IrFunction optFn, _) = IrOptimizer.OptimizeFunction(unoptFn);

        static byte[] ExecuteFn(IrFunction fn, byte initialByte)
        {
            using ScriptBuilder sb = new();
            Dictionary<int, int> blockOffsets = [];
            List<(int Pos, int TargetBlock)> fixups = [];
            foreach (IrBasicBlock b in fn.BasicBlocks)
            {
                blockOffsets[b.Id] = sb.Length;
                foreach (IrInstruction ins in b.Instructions)
                {
                    if (ins.OpCode == OpCode.JMPIF && b.OutgoingEdges.FirstOrDefault(e => e.Kind == IrEdgeKind.ConditionalTrue) is { } edge)
                    {
                        int pos = sb.Length;
                        sb.Emit(OpCode.JMPIF_L, new byte[4]);
                        fixups.Add((pos, edge.TargetBlockId));
                    }
                    else
                    {
                        sb.Emit(ins.OpCode, ins.Operand.ToArray());
                    }
                }
            }
            byte[] script = sb.ToArray();
            foreach (var (pos, targetBlock) in fixups)
                BitConverter.TryWriteBytes(script.AsSpan(pos + 1, 4), blockOffsets[targetBlock] - pos);

            using ExecutionEngine vm = new();
            ExecutionContext ctx = vm.LoadScript(new Script(script));
            ctx.EvaluationStack.Push(new VM.Types.Buffer(new byte[] { initialByte }));
            Assert.AreEqual(VMState.HALT, vm.Execute());
            return vm.ResultStack.Pop().GetSpan().ToArray();
        }

        byte[] unoptBytes = ExecuteFn(unoptFn, 0x01);
        byte[] optBytes = ExecuteFn(optFn, 0x01);
        CollectionAssert.AreEqual(new byte[] { 0x01 }, unoptBytes);
        CollectionAssert.AreEqual(unoptBytes, optBytes);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void Test_DeadCallTPreservesDynamicPermission(CompilationOptions.OptimizationType optimization)
    {
        // All removes a literal false branch even without NeoIR. Use a condition
        // that only NeoIR folds, and ensure the unrelated balanceOf stays pruned.
        bool postOptimize = optimization == CompilationOptions.OptimizationType.All;
        string condition = postOptimize ? "int i = 3; bool never = i * i < 0;" : "bool never = false;";
        string unused = postOptimize ? "private static BigInteger Unused(UInt160 from) => NEO.BalanceOf(from);" : "";
        string contract = $$"""
            using Neo;
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Native;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class DynamicPermissionContract : SmartContract
            {
                {{unused}}

                public static bool TransferDynamic(UInt160 from, UInt160 to, BigInteger amount)
                {
                    {{condition}}
                    if (never)
                        return NEO.Transfer(from, to, amount, null);

                    return (bool)Contract.Call(NEO.Hash, "transfer", CallFlags.All, from, to, amount, null);
                }
            }
            """;

        CompilationOptions basicOpts = TestHelper.CreateDefaultOptions();
        basicOpts.Optimize = optimization;
        basicOpts.UseNeoIr = false;
        CompilationContext basicCtx = TestHelper.CompileSingleContract(contract, basicOpts);
        Assert.IsTrue(basicCtx.Success, string.Join(Environment.NewLine, basicCtx.Diagnostics));
        var (basicNef, basicManifest, _) = basicCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = optimization;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(contract, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        var (irNef, irManifest, _) = irCtx.CreateResults();

        // NeoIR eliminates the dead CALLT token, while preserving the inferred contract-wide NEO.transfer permission.
        Assert.AreEqual(1, basicNef.Tokens.Length);
        Assert.AreEqual(0, irNef.Tokens.Length);
        Assert.IsFalse(irManifest.Permissions.Any(static p => p.Methods.Contains("balanceOf")));
        Assert.AreEqual(
            basicManifest.ToJson()["permissions"]!.ToString(false),
            irManifest.ToJson()["permissions"]!.ToString(false));

        UInt160 sender = Neo.SmartContract.Testing.TestEngine.GetNewSigner().Account;

        var globalSigner = new Neo.Network.P2P.Payloads.Signer
        {
            Account = sender,
            Scopes = Neo.Network.P2P.Payloads.WitnessScope.Global,
        };

        var basicEngine = new Neo.SmartContract.Testing.TestEngine(true);
        basicEngine.SetTransactionSigners(globalSigner);
        var basicContract = basicEngine.Deploy<DynamicPermissionProxy>(basicNef, basicManifest);
        bool? basicRes = basicContract.TransferDynamic(sender, sender, BigInteger.Zero);

        var irEngine = new Neo.SmartContract.Testing.TestEngine(true);
        irEngine.SetTransactionSigners(globalSigner);
        var irContract = irEngine.Deploy<DynamicPermissionProxy>(irNef, irManifest);
        bool? irRes = irContract.TransferDynamic(sender, sender, BigInteger.Zero);

        Assert.AreEqual(true, basicRes);
        Assert.AreEqual(basicRes, irRes);
    }

    public abstract class DynamicPermissionProxy(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("transferDynamic")]
        public abstract bool? TransferDynamic(UInt160 from, UInt160 to, BigInteger amount);
    }

    [TestMethod]
    public void Test_ExternalCallInvalidatesDevirt()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;

            public class BaseCalc
            {
                public int Seed;
                public virtual int Eval(int x) => x + 1;
            }

            public class ExternalDevirtContract : SmartContract
            {
                public static int Run(ByteString script, int x)
                {
                    BaseCalc calc = new BaseCalc();
                    Runtime.LoadScript(script, CallFlags.None, calc);
                    return calc.Eval(x);
                }
            }
            """;

        CompilationOptions basicOpts = TestHelper.CreateDefaultOptions();
        basicOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        basicOpts.UseNeoIr = false;
        var (basicNef, basicManifest, _) = TestHelper.CompileSingleContract(Source, basicOpts).CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        var (irNef, irManifest, _) = TestHelper.CompileSingleContract(Source, irOpts).CreateResults();

        // Script that leaves receiver untouched: [INITSLOT 0,1, RET]
        byte[] noopScript = [(byte)OpCode.INITSLOT, 0x00, 0x01, (byte)OpCode.RET];
        // Script that clears receiver Struct in-place: [INITSLOT 0,1, LDARG0, CLEARITEMS, RET]
        byte[] clearReceiverScript = [(byte)OpCode.INITSLOT, 0x00, 0x01, (byte)OpCode.LDARG0, (byte)OpCode.CLEARITEMS, (byte)OpCode.RET];

        var basicEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var basicContract = basicEngine.Deploy<ExternalDevirtProxy>(basicNef, basicManifest);
        var irEngine = new Neo.SmartContract.Testing.TestEngine(true);
        var irContract = irEngine.Deploy<ExternalDevirtProxy>(irNef, irManifest);

        Assert.AreEqual(new BigInteger(42), basicContract.Run(noopScript, 41));
        Assert.AreEqual(new BigInteger(42), irContract.Run(noopScript, 41));

        Assert.Throws<Neo.SmartContract.Testing.Exceptions.TestException>(() => basicContract.Run(clearReceiverScript, 41));
        Assert.Throws<Neo.SmartContract.Testing.Exceptions.TestException>(() => irContract.Run(clearReceiverScript, 41));
    }

    public abstract class ExternalDevirtProxy(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("run")]
        public abstract BigInteger? Run(byte[] script, BigInteger x);
    }

    [TestMethod]
    public void Test_LocalInitAndReceiverFaults()
    {
        const string Source = """
            using Neo.SmartContract.Framework;

            public class Box
            {
                public int Value;
                public void NoOp() { }
            }

            public class LocalInitContract : SmartContract
            {
                private static int Counter = 10;

                public static int MutateViaLocalInit()
                {
                    static void _initialize() { Counter = 99; }

                    int before = Counter + 1;
                    _initialize();
                    int after = Counter + 1;
                    return before * 1000 + after;
                }

                public static int FaultOnEmptyMethodReceiver(int idx)
                {
                    Box[] arr = new Box[0];
                    arr[idx].NoOp();
                    return 1;
                }
            }
            """;

        CompilationOptions basicOpts = TestHelper.CreateDefaultOptions();
        basicOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        basicOpts.UseNeoIr = false;
        var (basicNef, basicManifest, _) = TestHelper.CompileSingleContract(Source, basicOpts).CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        var (irNef, irManifest, _) = TestHelper.CompileSingleContract(Source, irOpts).CreateResults();

        var basicContract = new Neo.SmartContract.Testing.TestEngine(true).Deploy<LocalInitProxy>(basicNef, basicManifest);
        var irContract = new Neo.SmartContract.Testing.TestEngine(true).Deploy<LocalInitProxy>(irNef, irManifest);

        Assert.AreEqual(new BigInteger(11100), basicContract.MutateViaLocalInit());
        Assert.AreEqual(new BigInteger(11100), irContract.MutateViaLocalInit());

        Assert.Throws<Neo.SmartContract.Testing.Exceptions.TestException>(() => basicContract.FaultOnEmptyMethodReceiver(3));
        Assert.Throws<Neo.SmartContract.Testing.Exceptions.TestException>(() => irContract.FaultOnEmptyMethodReceiver(3));
    }

    public abstract class LocalInitProxy(Neo.SmartContract.Testing.SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("mutateViaLocalInit")]
        public abstract BigInteger? MutateViaLocalInit();

        [System.ComponentModel.DisplayName("faultOnEmptyMethodReceiver")]
        public abstract BigInteger? FaultOnEmptyMethodReceiver(BigInteger idx);
    }

    [TestMethod]
    public void Test_RewriterVerifierAndTailEdges()
    {
        // 1. TryRewriteEquality must not strip PUSHT / PUSHNULL beneath OVER or DUP.
        IrBasicBlock eqBlock = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.PUSHINT8, new byte[] { 123 }),
            new(2, 5, OpCode.LDARG0),
            new(3, 6, OpCode.NZ),
            new(4, 7, OpCode.PUSHT),
            new(5, 8, OpCode.OVER),
            new(6, 9, OpCode.EQUAL),
            new(7, 10, OpCode.NIP),
            new(8, 11, OpCode.NIP),
            new(9, 12, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction eqFn = new("EqOver", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Boolean,
            [eqBlock], parameters: [new("x", 0, ContractParameterType.Integer)]);
        (IrFunction optEqFn, _) = IrOptimizer.OptimizeFunction(eqFn);
        using (ScriptBuilder sb = new())
        {
            foreach (IrInstruction ins in optEqFn.BasicBlocks[0].Instructions)
                sb.Emit(ins.OpCode, ins.Operand.ToArray());
            using ExecutionEngine vm = new();
            ExecutionContext ctx = vm.LoadScript(new Script(sb.ToArray()));
            ctx.EvaluationStack.Push(0);
            Assert.AreEqual(VMState.HALT, vm.Execute());
            var top = vm.ResultStack.Pop();
            Assert.AreEqual(VM.Types.StackItemType.Boolean, top.Type);
            Assert.IsFalse(top.GetBoolean());
        }

        // 2. Empty-stack PUSH0; ROLL must preserve VM FAULT instead of eliding as no-op.
        IrBasicBlock rollBlock = new(0, 0, 9,
        [
            new(0, 0, OpCode.NEWARRAY0),
            new(1, 1, OpCode.UNPACK),
            new(2, 2, OpCode.DROP),
            new(3, 3, OpCode.PUSH0),
            new(4, 4, OpCode.ROLL),
            new(5, 5, OpCode.CLEAR),
            new(6, 6, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction rollFn = new("EmptyRoll", IrFunctionKind.Ordinary, 0, true, 0, 0, 0, false, ContractParameterType.Void, [rollBlock]);
        (IrFunction optRollFn, _) = IrOptimizer.OptimizeFunction(rollFn);
        using (ScriptBuilder sb = new())
        {
            foreach (IrInstruction ins in optRollFn.BasicBlocks[0].Instructions)
                sb.Emit(ins.OpCode, ins.Operand.ToArray());
            using ExecutionEngine vm = new();
            vm.LoadScript(new Script(sb.ToArray()));
            Assert.AreEqual(VMState.FAULT, vm.Execute());
        }

        // 3. IrStackVerifier must not fold DEPTH to a function-local constant across shared-stack calls.
        IrBasicBlock depthCalleeBlock = new(0, 0, 5,
        [
            new(0, 0, OpCode.DEPTH),
            new(1, 1, OpCode.PUSH1),
            new(2, 2, OpCode.SUB),
            new(3, 3, OpCode.PACK),
            new(4, 4, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction depthCallee = new("DepthCallee", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Array, [depthCalleeBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(depthCallee).Count);

        // 4. IrTailMerger must keep distinct unlinked PUSHA targets separate under OptimizeFunction.
        IrBasicBlock p0 = new(0, 0, 4,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.JMPIF_L, branchTargetOffset: 20),
        ], isEntryBlock: true);
        IrBasicBlock p1 = new(1, 10, 15, [new(3, 10, OpCode.PUSHA, new byte[] { 0x00, 0x01, 0x00, 0x00 }, branchTargetOffset: 0x100), new(4, 15, OpCode.RET)]);
        IrBasicBlock p2 = new(2, 20, 25, [new(5, 20, OpCode.PUSHA, new byte[] { 0x00, 0x02, 0x00, 0x00 }, branchTargetOffset: 0x200), new(6, 25, OpCode.RET)]);
        p0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        p0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        IrFunction pushaFn = new("UnlinkedPusha", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Any,
            [p0, p1, p2], parameters: [new("c", 0, ContractParameterType.Boolean)]);
        (IrFunction optPushaFn, _) = IrOptimizer.OptimizeFunction(pushaFn);
        int distinctPushaOffsets = optPushaFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Where(static i => i.OpCode == OpCode.PUSHA)
            .Select(static i => i.BranchTargetOffset)
            .Distinct()
            .Count();
        Assert.AreEqual(2, distinctPushaOffsets);

        // 5. Escaping stack value into dynamic-depth join block with NIP must preserve CONVERT Buffer.
        IrBasicBlock dynEntry = new(0, 0, 4,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 3 }),
            new(1, 3, OpCode.LDARG1),
            new(2, 4, OpCode.JMPIF_L, branchTargetOffset: 30),
        ], isEntryBlock: true);
        IrBasicBlock dynBuf = new(1, 10, 20,
        [
            new(3, 10, OpCode.LDARG0),
            new(4, 11, OpCode.CONVERT, new byte[] { (byte)VM.Types.StackItemType.ByteString }),
            new(5, 13, OpCode.CONVERT, new byte[] { (byte)VM.Types.StackItemType.Buffer }),
            new(6, 15, OpCode.DUP),
            new(7, 16, OpCode.DUP),
            new(8, 17, OpCode.NIP),
            new(9, 18, OpCode.DROP),
            new(10, 19, OpCode.JMP_L, branchTargetOffset: 40),
        ]);
        IrBasicBlock dynPack = new(2, 30, 31, [new(11, 30, OpCode.LDARG2), new(12, 31, OpCode.PACK)]);
        IrBasicBlock dynJoin = new(3, 40, 42, [new(13, 40, OpCode.ISTYPE, new byte[] { (byte)VM.Types.StackItemType.Buffer }), new(14, 42, OpCode.RET)]);
        dynEntry.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        dynEntry.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        dynBuf.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.UnconditionalBranch));
        dynPack.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.FallThrough));
        IrFunction dynFn = new("DynEscape", IrFunctionKind.Ordinary, 0, true, 0, 3, 3, true, ContractParameterType.Boolean,
            [dynEntry, dynBuf, dynPack, dynJoin],
            parameters: [new("s", 0, ContractParameterType.ByteArray), new("flag", 1, ContractParameterType.Boolean), new("n", 2, ContractParameterType.Integer)]);
        (IrFunction optDynFn, _) = IrOptimizer.OptimizeFunction(dynFn);
        Assert.IsTrue(optDynFn.BasicBlocks.SelectMany(static b => b.Instructions)
            .Any(static i => i.OpCode == OpCode.CONVERT && i.Operand.Length == 1 && i.Operand.Span[0] == (byte)VM.Types.StackItemType.Buffer));
    }
}
