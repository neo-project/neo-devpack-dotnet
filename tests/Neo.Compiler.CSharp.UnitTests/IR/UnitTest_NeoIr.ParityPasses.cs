// Copyright (C) 2015-2027 The Neo Project.
//
// UnitTest_NeoIr.ParityPasses.cs file belongs to the neo project and is free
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
using System.Linq;
using System.Numerics;
using Array = Neo.VM.Types.Array;
using Buffer = Neo.VM.Types.Buffer;

namespace Neo.Compiler.CSharp.UnitTests.IR;

public partial class UnitTest_NeoIr
{
    private static IrFunction BuildSingleBlockExport(
        string name,
        int paramCount,
        IReadOnlyList<IrInstruction> instructions,
        bool returnsValue = true,
        ContractParameterType returnType = ContractParameterType.Any,
        int localCount = 0,
        bool hasInitSlot = true)
    {
        var block = new IrBasicBlock(
            id: 0,
            startOffset: 0,
            endOffset: instructions.Count > 0 ? instructions[^1].Offset : 0,
            instructions: instructions,
            isEntryBlock: true);

        return new IrFunction(
            name: name,
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: hasInitSlot,
            localSlotCount: localCount,
            parameterSlotCount: paramCount,
            entryStackDepth: paramCount,
            returnsValue: returnsValue,
            returnType: returnType,
            basicBlocks: [block],
            isExported: true,
            abiName: name);
    }

    private static IrFunction BuildMultiBlockExport(
        string name,
        int paramCount,
        IReadOnlyList<IrBasicBlock> blocks,
        bool returnsValue = true,
        ContractParameterType returnType = ContractParameterType.Any,
        int localCount = 0,
        bool hasInitSlot = true)
    {
        IrBuilder.WireBlockEdges(blocks);
        return new IrFunction(
            name: name,
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: hasInitSlot,
            localSlotCount: localCount,
            parameterSlotCount: paramCount,
            entryStackDepth: paramCount,
            returnsValue: returnsValue,
            returnType: returnType,
            basicBlocks: blocks,
            isExported: true,
            abiName: name);
    }

    private static void VerifyFunctionOptimizationParity(
        IrFunction rawFn,
        IrFunction optFn,
        IEnumerable<Func<StackItem[]>> argFactories,
        string label)
    {
        Assert.AreEqual(0, IrStackVerifier.Verify(rawFn).Count, $"{label}: raw IR failed verification");
        Assert.AreEqual(0, IrStackVerifier.Verify(optFn).Count, $"{label}: opt IR failed verification");

        byte[] rawScript = AssembleIrModule(new IrModule("Raw", 0, [rawFn]));
        byte[] optScript = AssembleIrModule(new IrModule("Opt", 0, [optFn]));

        int caseIndex = 0;
        foreach (Func<StackItem[]> makeArgs in argFactories)
        {
            StackItem[] rawArgs = makeArgs();
            StackItem[] optArgs = makeArgs();
            using var _ = AssertScriptsEquivalent(rawScript, optScript, rawArgs, optArgs, $"{label}[{caseIndex++}]");
        }
    }

    [TestMethod]
    public void Test_Parity_ConvertCatAndArithmeticPeepholes()
    {
        // 1. CONVERT ByteString; CAT -> CAT unconditionally (Unknown params, preserving faults on Null/Array).
        IrFunction catFn = BuildSingleBlockExport(
            "catConvert",
            paramCount: 2,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.LDARG1),
                new(3, 5, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
                new(4, 7, OpCode.CAT),
                new(5, 8, OpCode.RET),
            ]);
        (IrFunction optCat, IrOptimizationReport catReport) = IrOptimizer.OptimizeFunction(catFn);
        Assert.IsGreaterThanOrEqualTo(1, catReport.RedundantConversionsRemoved);
        Assert.IsFalse(optCat.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.CONVERT));
        VerifyFunctionOptimizationParity(
            catFn,
            optCat,
            [
                () => [(ByteString)"hi", (ByteString)"!"],
                () => [(ByteString)"hi", new Buffer(new byte[] { 0x41, 0x42 })],
                () => [(ByteString)"hi", (Integer)7],
                () => [(ByteString)"hi", StackItem.True],
                () => [(ByteString)"hi", StackItem.Null],
                () => [(ByteString)"hi", new Array()],
                () => [StackItem.Null, (ByteString)"!"],
            ],
            "ConvertCat");

        // 2. PUSHM1; DIV -> NEGATE (preserving -2^255 overflow and non-integer faults).
        IrFunction divM1Fn = BuildSingleBlockExport(
            "divMinusOne",
            paramCount: 1,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.PUSHM1),
                new(3, 5, OpCode.DIV),
                new(4, 6, OpCode.RET),
            ]);
        (IrFunction optDivM1, _) = IrOptimizer.OptimizeFunction(divM1Fn);
        Assert.IsTrue(optDivM1.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.NEGATE));
        Assert.IsFalse(optDivM1.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.DIV));
        VerifyFunctionOptimizationParity(
            divM1Fn,
            optDivM1,
            [
                () => [(Integer)0],
                () => [(Integer)42],
                () => [(Integer)(-99)],
                () => [(Integer)(-(BigInteger.One << 255))],
                () => [(ByteString)new byte[] { 0x05 }],
                () => [StackItem.True],
                () => [StackItem.Null],
                () => [new Array()],
            ],
            "DivMinusOne");

        // 3. PUSH2; POW -> DUP; MUL without requiring Kind == Integer.
        IrFunction pow2Fn = BuildSingleBlockExport(
            "squareUnknown",
            paramCount: 1,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.PUSH2),
                new(3, 5, OpCode.POW),
                new(4, 6, OpCode.RET),
            ]);
        (IrFunction optPow2, _) = IrOptimizer.OptimizeFunction(pow2Fn);
        Assert.IsFalse(optPow2.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.POW));
        Assert.IsTrue(optPow2.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.DUP));
        Assert.IsTrue(optPow2.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.MUL));
        Assert.IsLessThan(
            IrOpCodeCostModel.MeasureFunction(pow2Fn).GasPrice,
            IrOpCodeCostModel.MeasureFunction(optPow2).GasPrice);
        VerifyFunctionOptimizationParity(
            pow2Fn,
            optPow2,
            [
                () => [(Integer)0],
                () => [(Integer)(-7)],
                () => [(Integer)123456],
                () => [(Integer)(BigInteger.One << 140)],
                () => [(ByteString)new byte[] { 0x06 }],
                () => [StackItem.True],
                () => [StackItem.Null],
                () => [new Array()],
                () => [(ByteString)new byte[33]],
            ],
            "Pow2Unknown");

        // 4. PUSH0; NUMEQUAL -> NZ; NOT and PUSH0; NUMEQUAL; JMPIF -> NZ; JMPIFNOT.
        IrFunction eqZeroFn = BuildSingleBlockExport(
            "isZero",
            paramCount: 1,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.PUSH0),
                new(3, 5, OpCode.NUMEQUAL),
                new(4, 6, OpCode.RET),
            ]);
        (IrFunction optEqZero, _) = IrOptimizer.OptimizeFunction(eqZeroFn);
        OpCode[] eqZeroOps = optEqZero.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray();
        Assert.IsFalse(eqZeroOps.Contains(OpCode.NUMEQUAL));
        Assert.IsTrue(eqZeroOps.Contains(OpCode.NZ));
        Assert.IsTrue(eqZeroOps.Contains(OpCode.NOT));
        Assert.IsLessThan(
            IrOpCodeCostModel.MeasureFunction(eqZeroFn).GasPrice,
            IrOpCodeCostModel.MeasureFunction(optEqZero).GasPrice);
        VerifyFunctionOptimizationParity(
            eqZeroFn,
            optEqZero,
            [
                () => [(Integer)0],
                () => [(Integer)1],
                () => [(Integer)(-5)],
                () => [StackItem.False],
                () => [StackItem.True],
                () => [ByteString.Empty],
                () => [(ByteString)new byte[] { 0x01 }],
                () => [StackItem.Null],
                () => [new Array()],
            ],
            "Push0NumEqual");

        IrBasicBlock eqZeroBranchEntry = new(0, 0, 11,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.PUSH0),
            new(3, 5, OpCode.NUMEQUAL),
            new(4, 6, OpCode.JMPIF_L, branchTargetOffset: 20),
        ], isEntryBlock: true);
        IrBasicBlock eqZeroFall = new(1, 11, 16,
        [
            new(5, 11, OpCode.PUSH2),
            new(6, 12, OpCode.RET),
        ]);
        IrBasicBlock eqZeroTaken = new(2, 20, 24,
        [
            new(7, 20, OpCode.PUSH1),
            new(8, 21, OpCode.RET),
        ]);
        IrFunction eqZeroBranchFn = BuildMultiBlockExport("isZeroBranch", 1, [eqZeroBranchEntry, eqZeroFall, eqZeroTaken]);
        (IrFunction optEqZeroBranch, _) = IrOptimizer.OptimizeFunction(eqZeroBranchFn);
        Assert.IsTrue(optEqZeroBranch.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.NZ));
        Assert.AreEqual(OpCode.JMPIFNOT_L, optEqZeroBranch.BasicBlocks[0].Terminator.OpCode);
        VerifyFunctionOptimizationParity(
            eqZeroBranchFn,
            optEqZeroBranch,
            [
                () => [(Integer)0],
                () => [(Integer)7],
                () => [StackItem.False],
                () => [StackItem.Null],
            ],
            "Push0NumEqualBranch");

        // 5. Constant folding for PUSHT/PUSHF BOOLAND/BOOLOR and PUSH<int> NOT.
        foreach (OpCode boolOp in new[] { OpCode.BOOLAND, OpCode.BOOLOR })
        {
            foreach (OpCode lhsOp in new[] { OpCode.PUSHT, OpCode.PUSHF })
            {
                foreach (OpCode rhsOp in new[] { OpCode.PUSHT, OpCode.PUSHF })
                {
                    IrFunction boolFn = BuildSingleBlockExport(
                        "boolFold",
                        paramCount: 0,
                        [new(0, 0, lhsOp), new(1, 1, rhsOp), new(2, 2, boolOp), new(3, 3, OpCode.RET)],
                        hasInitSlot: false);
                    (IrFunction optBool, _) = IrOptimizer.OptimizeFunction(boolFn);
                    bool expected = boolOp == OpCode.BOOLAND
                        ? (lhsOp == OpCode.PUSHT && rhsOp == OpCode.PUSHT)
                        : (lhsOp == OpCode.PUSHT || rhsOp == OpCode.PUSHT);
                    CollectionAssert.AreEqual(
                        new[] { expected ? OpCode.PUSHT : OpCode.PUSHF, OpCode.RET },
                        optBool.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray());
                    VerifyFunctionOptimizationParity(boolFn, optBool, [() => []], $"BoolFold_{boolOp}_{lhsOp}_{rhsOp}");
                }
            }
        }

        foreach ((OpCode pushOp, OpCode expectedBool) in new[]
        {
            (OpCode.PUSH0, OpCode.PUSHT),
            (OpCode.PUSH5, OpCode.PUSHF),
            (OpCode.PUSHM1, OpCode.PUSHF),
        })
        {
            IrFunction intNotFn = BuildSingleBlockExport(
                "intNotFold",
                paramCount: 0,
                [new(0, 0, pushOp), new(1, 1, OpCode.NOT), new(2, 2, OpCode.RET)],
                hasInitSlot: false);
            (IrFunction optIntNot, _) = IrOptimizer.OptimizeFunction(intNotFn);
            CollectionAssert.AreEqual(
                new[] { expectedBool, OpCode.RET },
                optIntNot.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray());
            VerifyFunctionOptimizationParity(intNotFn, optIntNot, [() => []], $"IntNot_{pushOp}");
        }

        // 6. DUP; REVERSEITEMS/CLEARITEMS; DROP elimination.
        foreach (OpCode mutOp in new[] { OpCode.REVERSEITEMS, OpCode.CLEARITEMS })
        {
            IrFunction dupDropMutFn = BuildSingleBlockExport(
                $"dupDrop_{mutOp}",
                paramCount: 1,
                [
                    new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                    new(1, 3, OpCode.LDARG0),
                    new(2, 4, OpCode.DUP),
                    new(3, 5, mutOp),
                    new(4, 6, OpCode.DROP),
                    new(5, 7, OpCode.LDARG0),
                    new(6, 8, OpCode.RET),
                ]);
            (IrFunction optMut, _) = IrOptimizer.OptimizeFunction(dupDropMutFn);
            OpCode[] mutOps = optMut.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray();
            Assert.IsTrue(mutOps.Contains(mutOp));
            Assert.IsFalse(mutOps.Contains(OpCode.DUP));
            Assert.IsFalse(mutOps.Contains(OpCode.DROP));
            VerifyFunctionOptimizationParity(
                dupDropMutFn,
                optMut,
                [
                    () => [new Array([1, 2, 3])],
                    () => [new Map { [(Integer)1] = (Integer)10 }],
                    () => [new Buffer(new byte[] { 1, 2, 3 })],
                    () => [(Integer)5],
                    () => [StackItem.Null],
                ],
                $"DupDrop_{mutOp}");
        }
    }

    [TestMethod]
    public void Test_Parity_StackFusionAndProducerReordering()
    {
        // Helper to test a single-block stack transformation on [arg0, arg1, arg2, arg3] packed into an array.
        void AssertStackRewrite(
            string label,
            int paramCount,
            IrInstruction[] rawBody,
            OpCode[] forbiddenOps,
            Func<StackItem[]> makeArgs)
        {
            List<IrInstruction> ins = [new(0, 0, OpCode.INITSLOT, new byte[] { 0, (byte)paramCount })];
            int idx = 1;
            int off = 3;
            for (int k = 0; k < rawBody.Length; k++)
            {
                ins.Add(rawBody[k].CloneWith(index: idx++, offset: off));
                off += 2;
            }
            ins.Add(new(idx++, off, OpCode.RET));

            IrFunction rawFn = BuildSingleBlockExport(label, paramCount, ins);
            (IrFunction optFn, IrOptimizationReport report) = IrOptimizer.OptimizeFunction(rawFn);
            Assert.IsTrue(report.HasChanges, $"{label}: expected optimization changes");
            OpCode[] optOps = optFn.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray();
            foreach (OpCode forbidden in forbiddenOps)
                Assert.IsFalse(optOps.Contains(forbidden), $"{label}: unexpected {forbidden} in [{string.Join(", ", optOps)}]");

            Assert.IsLessThan(
                IrOpCodeCostModel.MeasureFunction(rawFn).ByteSize,
                IrOpCodeCostModel.MeasureFunction(optFn).ByteSize,
                $"{label}: expected strictly fewer bytes");

            VerifyFunctionOptimizationParity(rawFn, optFn, [makeArgs], label);
        }

        // SWAP; ROT -> REVERSE3 (using ADD results so SWAP isn't eliminated via pure-push swap).
        AssertStackRewrite(
            "SwapRotToReverse3",
            3,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG2), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.SWAP),
                new(0, 0, OpCode.ROT),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.SWAP, OpCode.ROT],
            () => [(Integer)10, (Integer)20, (Integer)30]);

        // OVER; REVERSE3 -> OVER.
        AssertStackRewrite(
            "OverReverse3",
            2,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.OVER),
                new(0, 0, OpCode.REVERSE3),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.REVERSE3],
            () => [(Integer)10, (Integer)20]);

        // TUCK; REVERSE3 -> TUCK.
        AssertStackRewrite(
            "TuckReverse3",
            2,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.TUCK),
                new(0, 0, OpCode.REVERSE3),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.REVERSE3],
            () => [(Integer)10, (Integer)20]);

        // SWAP; REVERSE3 -> ROT.
        AssertStackRewrite(
            "SwapReverse3ToRot",
            3,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG2), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.SWAP),
                new(0, 0, OpCode.REVERSE3),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.SWAP, OpCode.REVERSE3],
            () => [(Integer)10, (Integer)20, (Integer)30]);

        // ROT; ROT; ROT -> empty.
        AssertStackRewrite(
            "TripleRot",
            3,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG2), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.ROT),
                new(0, 0, OpCode.ROT),
                new(0, 0, OpCode.ROT),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.ROT],
            () => [(Integer)10, (Integer)20, (Integer)30]);

        // REVERSE3; REVERSE3 -> empty.
        AssertStackRewrite(
            "DoubleReverse3",
            3,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG2), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.REVERSE3),
                new(0, 0, OpCode.REVERSE3),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.REVERSE3],
            () => [(Integer)10, (Integer)20, (Integer)30]);

        // REVERSE4; REVERSE4 -> empty.
        AssertStackRewrite(
            "DoubleReverse4",
            4,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG2), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG3), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.REVERSE4),
                new(0, 0, OpCode.REVERSE4),
                new(0, 0, OpCode.PUSH4),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.REVERSE4],
            () => [(Integer)10, (Integer)20, (Integer)30, (Integer)40]);

        // 3-op fusions: DUP; X; SWAP -> X; OVER, SWAP; X; SWAP -> X; ROT, X; OVER; SWAP -> DUP; X.
        AssertStackRewrite(
            "DupXSwapToXOver",
            1,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.DUP),
                new(0, 0, OpCode.PUSHINT32, BitConverter.GetBytes(1000)),
                new(0, 0, OpCode.SWAP),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.DUP, OpCode.SWAP],
            () => [(Integer)7]);

        AssertStackRewrite(
            "SwapXSwapToXRot",
            2,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.LDARG1), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.SWAP),
                new(0, 0, OpCode.PUSH9),
                new(0, 0, OpCode.SWAP),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.SWAP],
            () => [(Integer)7, (Integer)8]);

        AssertStackRewrite(
            "XOverSwapToDupX",
            1,
            [
                new(0, 0, OpCode.LDARG0), new(0, 0, OpCode.INC),
                new(0, 0, OpCode.PUSHINT32, BitConverter.GetBytes(2000)),
                new(0, 0, OpCode.OVER),
                new(0, 0, OpCode.SWAP),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.OVER, OpCode.SWAP],
            () => [(Integer)7]);

        // Negative soundness test: DUP; DEPTH; SWAP must NOT rewrite (DEPTH depends on stack height!).
        IrFunction depthFn = BuildSingleBlockExport(
            "depthNotReorderable",
            1,
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                new(1, 3, OpCode.LDARG0),
                new(2, 4, OpCode.DUP),
                new(3, 5, OpCode.DEPTH),
                new(4, 6, OpCode.SWAP),
                new(5, 7, OpCode.PUSH3),
                new(6, 8, OpCode.PACK),
                new(7, 9, OpCode.RET),
            ]);
        (IrFunction optDepth, _) = IrOptimizer.OptimizeFunction(depthFn);
        Assert.IsTrue(optDepth.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.DEPTH));
        VerifyFunctionOptimizationParity(depthFn, optDepth, [() => [(Integer)42]], "DepthNotReorderable");

        // Reorder pure stack-independent producers before REVERSE3, REVERSE4, and PUSH5; REVERSEN.
        AssertStackRewrite(
            "ReorderBeforeReverse3",
            3,
            [
                new(0, 0, OpCode.LDARG0),
                new(0, 0, OpCode.LDARG1),
                new(0, 0, OpCode.LDARG2),
                new(0, 0, OpCode.REVERSE3),
                new(0, 0, OpCode.PUSH3),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.REVERSE3],
            () => [(Integer)1, (Integer)2, (Integer)3]);

        AssertStackRewrite(
            "ReorderBeforeReverse4",
            4,
            [
                new(0, 0, OpCode.LDARG0),
                new(0, 0, OpCode.LDARG1),
                new(0, 0, OpCode.LDARG2),
                new(0, 0, OpCode.LDARG3),
                new(0, 0, OpCode.REVERSE4),
                new(0, 0, OpCode.PUSH4),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.REVERSE4],
            () => [(Integer)1, (Integer)2, (Integer)3, (Integer)4]);

        AssertStackRewrite(
            "ReorderBeforeReverseN5",
            4,
            [
                new(0, 0, OpCode.LDARG0),
                new(0, 0, OpCode.LDARG1),
                new(0, 0, OpCode.LDARG2),
                new(0, 0, OpCode.LDARG3),
                new(0, 0, OpCode.PUSH9),
                new(0, 0, OpCode.PUSH5),
                new(0, 0, OpCode.REVERSEN),
                new(0, 0, OpCode.PUSH5),
                new(0, 0, OpCode.PACK),
            ],
            [OpCode.REVERSEN],
            () => [(Integer)1, (Integer)2, (Integer)3, (Integer)4]);
    }

    [TestMethod]
    public void Test_Parity_ExportedParamIntegerRangeNarrowing()
    {
        // 1. Direct relational branch on Unknown exported param narrows IntRange, folds dominated redundant
        //    comparison, and enables power-of-2 DIV->SHR / MOD->AND, while NEVER promoting Kind to Integer!
        IrBasicBlock b0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.PUSH0),
            new(3, 5, OpCode.JMPLT_L, branchTargetOffset: 50), // fallthrough: arg0 >= 0
        ], isEntryBlock: true);
        IrBasicBlock b1 = new(1, 12, 24,
        [
            new(4, 12, OpCode.LDARG0),
            new(5, 13, OpCode.PUSHM1),
            new(6, 14, OpCode.JMPLT_L, branchTargetOffset: 60), // redundant: arg0 >= 0 so arg0 < -1 is always false
        ]);
        IrBasicBlock b2 = new(2, 24, 42,
        [
            new(7, 24, OpCode.LDARG0),
            new(8, 25, OpCode.PUSH8),
            new(9, 26, OpCode.DIV),     // non-negative proven numeric -> SHR 3
            new(10, 27, OpCode.LDARG0),
            new(11, 28, OpCode.PUSH4),
            new(12, 29, OpCode.MOD),    // non-negative proven numeric -> AND 3
            new(13, 30, OpCode.ADD),
            new(14, 31, OpCode.RET),
        ]);
        IrBasicBlock bNeg = new(3, 50, 54,
        [
            new(15, 50, OpCode.PUSHM1),
            new(16, 51, OpCode.RET),
        ]);
        IrBasicBlock bDead = new(4, 60, 64,
        [
            new(17, 60, OpCode.PUSH16),
            new(18, 61, OpCode.RET),
        ]);

        IrFunction rangedFn = BuildMultiBlockExport("rangedExport", 1, [b0, b1, b2, bNeg, bDead]);
        (IrFunction optRanged, IrOptimizationReport rangedReport) = IrOptimizer.OptimizeFunction(rangedFn);
        Assert.IsGreaterThanOrEqualTo(1, rangedReport.UnreachableBlocksRemoved);
        OpCode[] rangedOps = optRanged.BasicBlocks.SelectMany(static b => b.Instructions).Select(static i => i.OpCode).ToArray();
        Assert.IsFalse(rangedOps.Contains(OpCode.PUSH16), "Dead dominated branch must be pruned");
        Assert.IsTrue(rangedOps.Contains(OpCode.SHR), "Non-negative DIV 8 should rewrite to SHR 3");
        Assert.IsTrue(rangedOps.Contains(OpCode.AND), "Non-negative MOD 4 should rewrite to AND 3");
        VerifyFunctionOptimizationParity(
            rangedFn,
            optRanged,
            [
                () => [(Integer)(-10)],
                () => [(Integer)0],
                () => [(Integer)19],
                () => [(ByteString)new byte[] { 0x13 }],
                () => [StackItem.True],
                () => [StackItem.Null],
            ],
            "RangedExportParam");

        // 2. CRITICAL SOUNDNESS NEGATIVE TESTS:
        //    After JMPEQ(arg0, 5) succeeds on an exported Unknown param, ISTYPE Integer, CONVERT Integer,
        //    and EQUAL(arg0, 5) MUST NOT be eliminated/folded because arg0 could be ByteString("\x05")!
        IrBasicBlock s0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.PUSH5),
            new(3, 5, OpCode.JMPNE_L, branchTargetOffset: 50), // fallthrough: arg0.GetInteger() == 5
        ], isEntryBlock: true);
        IrBasicBlock s1 = new(1, 12, 40,
        [
            new(4, 12, OpCode.LDARG0),
            new(5, 13, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(6, 15, OpCode.LDARG0),
            new(7, 16, OpCode.PUSH5),
            new(8, 17, OpCode.EQUAL),
            new(9, 18, OpCode.LDARG0),
            new(10, 19, OpCode.PUSH5),
            new(11, 20, OpCode.NUMEQUAL), // CAN fold to PUSHT!
            new(12, 21, OpCode.LDARG0),
            new(13, 22, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(14, 24, OpCode.LDARG0),
            new(15, 25, OpCode.ISNULL),   // CAN fold to PUSHF!
            new(16, 26, OpCode.PUSH5),
            new(17, 27, OpCode.PACK),
            new(18, 28, OpCode.RET),
        ]);
        IrBasicBlock sOther = new(2, 50, 54,
        [
            new(19, 50, OpCode.NEWARRAY0),
            new(20, 51, OpCode.RET),
        ]);
        IrFunction soundnessFn = BuildMultiBlockExport("typeSoundness", 1, [s0, s1, sOther]);
        (IrFunction optSoundness, _) = IrOptimizer.OptimizeFunction(soundnessFn);
        OpCode[] soundOps = optSoundness.BasicBlocks.SelectMany(static b => b.Instructions).Select(static i => i.OpCode).ToArray();
        Assert.IsTrue(soundOps.Contains(OpCode.ISTYPE), "ISTYPE Integer MUST NOT fold on ByteString-capable Unknown param");
        Assert.IsTrue(soundOps.Contains(OpCode.CONVERT), "CONVERT Integer MUST NOT be eliminated on Unknown param");
        Assert.IsTrue(soundOps.Contains(OpCode.EQUAL), "EQUAL MUST NOT fold on Unknown param");
        Assert.IsFalse(soundOps.Contains(OpCode.ISNULL), "ISNULL SHOULD fold after JMPEQ proved non-null");
        Assert.IsFalse(soundOps.Contains(OpCode.NUMEQUAL), "NUMEQUAL SHOULD fold after JMPEQ proved value == 5");
        VerifyFunctionOptimizationParity(
            soundnessFn,
            optSoundness,
            [
                () => [(Integer)5],
                () => [(ByteString)new byte[] { 0x05 }],
                () => [(Integer)6],
                () => [StackItem.True],
                () => [StackItem.Null],
            ],
            "TypeSoundnessAfterJmpeq");

        // 3. LT; JMPIF soundness on Null: true branch narrows arg0 < 0, false branch MUST NOT narrow nullable arg0!
        IrBasicBlock lt0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.PUSH0),
            new(3, 5, OpCode.LT),
            new(4, 6, OpCode.JMPIF_L, branchTargetOffset: 40), // taken: arg0 < 0 (proven non-null); fallthrough: arg0 >= 0 OR Null
        ], isEntryBlock: true);
        IrBasicBlock ltFalse = new(1, 12, 24,
        [
            new(5, 12, OpCode.LDARG0),
            new(6, 13, OpCode.ISNULL), // MUST NOT fold to PUSHF because arg0 may be Null!
            new(7, 14, OpCode.RET),
        ]);
        IrBasicBlock ltTrue = new(2, 40, 56,
        [
            new(8, 40, OpCode.LDARG0),
            new(9, 41, OpCode.PUSH0),
            new(10, 42, OpCode.GE), // Proven false because arg0 < 0 on true edge!
            new(11, 43, OpCode.RET),
        ]);
        IrFunction ltFn = BuildMultiBlockExport("ltNullSafe", 1, [lt0, ltFalse, ltTrue]);
        (IrFunction optLt, _) = IrOptimizer.OptimizeFunction(ltFn);
        Assert.IsTrue(optLt.BasicBlocks.SelectMany(static b => b.Instructions).Any(static i => i.OpCode == OpCode.ISNULL),
            "ISNULL on LT false edge must not fold for nullable Unknown param");
        Assert.IsFalse(optLt.BasicBlocks.SelectMany(static b => b.Instructions).Any(static i => i.OpCode == OpCode.GE),
            "GE 0 on LT 0 true edge should fold to PUSHF");
        VerifyFunctionOptimizationParity(
            ltFn,
            optLt,
            [
                () => [StackItem.Null],
                () => [(Integer)(-3)],
                () => [(Integer)0],
                () => [(Integer)5],
                () => [(ByteString)new byte[] { 0xFE }],
            ],
            "LtNullSafe");

        // 4. Two Unknown params compared with JMPLT (no constant bound) + subsequent LT; JMPIF fuses to JMPLT,
        //    plus NZ; JMPIFNOT narrowing, WITHIN range folding, and ISTYPE Integer preserving narrowed IntRange.
        IrBasicBlock pair0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.LDARG1),
            new(3, 5, OpCode.JMPLT_L, branchTargetOffset: 40),
        ], isEntryBlock: true);
        IrBasicBlock pair1 = new(1, 12, 28,
        [
            new(4, 12, OpCode.LDARG0),
            new(5, 13, OpCode.PUSH5),
            new(6, 14, OpCode.LT),
            new(7, 15, OpCode.JMPIF_L, branchTargetOffset: 40), // Both non-null numeric -> fuses to JMPLT_L!
        ]);
        IrBasicBlock pair2 = new(2, 28, 36,
        [
            new(8, 28, OpCode.LDARG0),
            new(9, 29, OpCode.PUSH0),
            new(10, 30, OpCode.PUSH10),
            new(11, 31, OpCode.WITHIN),
            new(12, 32, OpCode.DROP),
            new(13, 33, OpCode.PUSH1),
            new(14, 34, OpCode.RET),
        ]);
        IrBasicBlock pair3 = new(3, 40, 46,
        [
            new(15, 40, OpCode.PUSH0),
            new(16, 41, OpCode.RET),
        ]);
        IrFunction pairFn = BuildMultiBlockExport("pairUnknownRel", 2, [pair0, pair1, pair2, pair3]);
        (IrFunction optPair, _) = IrOptimizer.OptimizeFunction(pairFn);
        Assert.IsFalse(optPair.BasicBlocks.SelectMany(static b => b.Instructions).Any(static i => i.OpCode == OpCode.LT),
            "LT; JMPIF on numeric-proven arg0 should fuse to JMPLT");
        VerifyFunctionOptimizationParity(
            pairFn,
            optPair,
            [
                () => [(Integer)1, (Integer)5],
                () => [(Integer)3, (Integer)1],
                () => [(Integer)8, (Integer)2],
                () => [(ByteString)new byte[] { 0x07 }, (Integer)2],
                () => [StackItem.Null, (Integer)2],
            ],
            "PairUnknownRel");

        // 4b. ISTYPE Integer after relational narrowing preserves IntRange (both exact [5..5] and [0..max])
        //     on slots and stack values, and [0..0] narrowing folds NZ and JMPIF truthiness to false.
        IrBasicBlock isType0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.DUP),
            new(3, 5, OpCode.PUSH5),
            new(4, 6, OpCode.JMPNE_L, branchTargetOffset: 50), // fallthrough: slot arg0 and top-of-stack == 5
        ], isEntryBlock: true);
        IrBasicBlock isType1 = new(1, 12, 24,
        [
            new(5, 12, OpCode.DUP),
            new(6, 13, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(7, 15, OpCode.JMPIFNOT_L, branchTargetOffset: 50), // fallthrough: stack val and arg0 are Integer(5)!
        ]);
        IrBasicBlock isType2 = new(2, 24, 34,
        [
            new(8, 24, OpCode.LDARG0),
            new(9, 25, OpCode.ADD), // 5 + 5 = 10
            new(10, 26, OpCode.RET),
        ]);
        IrBasicBlock isTypeFail = new(3, 50, 56,
        [
            new(11, 50, OpCode.DROP),
            new(12, 51, OpCode.PUSH0),
            new(13, 52, OpCode.RET),
        ]);
        IrFunction isTypeExactFn = BuildMultiBlockExport("isTypeAfterExact", 1, [isType0, isType1, isType2, isTypeFail]);
        (IrFunction optIsTypeExact, _) = IrOptimizer.OptimizeFunction(isTypeExactFn);
        VerifyFunctionOptimizationParity(
            isTypeExactFn,
            optIsTypeExact,
            [
                () => [(Integer)5],
                () => [(ByteString)new byte[] { 0x05 }],
                () => [(Integer)6],
            ],
            "IsTypeAfterExactRange");

        IrBasicBlock isTypeGe0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.DUP),
            new(3, 5, OpCode.PUSH0),
            new(4, 6, OpCode.JMPLT_L, branchTargetOffset: 50), // fallthrough: arg0 and top-of-stack >= 0
        ], isEntryBlock: true);
        IrBasicBlock isTypeGe1 = new(1, 12, 24,
        [
            new(5, 12, OpCode.DUP),
            new(6, 13, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(7, 15, OpCode.JMPIFNOT_L, branchTargetOffset: 50), // fallthrough: Integer [0..max]
        ]);
        IrBasicBlock isTypeGe2 = new(2, 24, 34,
        [
            new(8, 24, OpCode.PUSH4),
            new(9, 25, OpCode.DIV),
            new(10, 26, OpCode.RET),
        ]);
        IrBasicBlock isTypeGeFail = new(3, 50, 56,
        [
            new(11, 50, OpCode.DROP),
            new(12, 51, OpCode.PUSHM1),
            new(13, 52, OpCode.RET),
        ]);
        IrFunction isTypeGeFn = BuildMultiBlockExport("isTypeAfterGe", 1, [isTypeGe0, isTypeGe1, isTypeGe2, isTypeGeFail]);
        (IrFunction optIsTypeGe, _) = IrOptimizer.OptimizeFunction(isTypeGeFn);
        VerifyFunctionOptimizationParity(
            isTypeGeFn,
            optIsTypeGe,
            [
                () => [(Integer)12],
                () => [(Integer)(-1)],
                () => [(ByteString)new byte[] { 0x0C }],
            ],
            "IsTypeAfterGeRange");

        // Unknown narrowed to [0..0] via JMPEQ 0 folds both NZ(arg0) -> false and JMPIF(arg0) -> fallthrough.
        IrBasicBlock zero0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.PUSH0),
            new(3, 5, OpCode.JMPNE_L, branchTargetOffset: 50), // fallthrough: arg0 in [0..0]
        ], isEntryBlock: true);
        IrBasicBlock zero1 = new(1, 12, 26,
        [
            new(4, 12, OpCode.LDARG0),
            new(5, 13, OpCode.NZ), // folds to false
            new(6, 14, OpCode.DROP),
            new(7, 15, OpCode.LDARG0),
            new(8, 16, OpCode.JMPIF_L, branchTargetOffset: 50), // TryGetTruthiness -> false!
        ]);
        IrBasicBlock zero2 = new(2, 26, 32,
        [
            new(9, 26, OpCode.PUSH1),
            new(10, 27, OpCode.RET),
        ]);
        IrBasicBlock zeroNon = new(3, 50, 56,
        [
            new(11, 50, OpCode.PUSH2),
            new(12, 51, OpCode.RET),
        ]);
        IrFunction zeroFn = BuildMultiBlockExport("zeroRangeTruth", 1, [zero0, zero1, zero2, zeroNon]);
        (IrFunction optZero, _) = IrOptimizer.OptimizeFunction(zeroFn);
        Assert.IsFalse(optZero.BasicBlocks.SelectMany(static b => b.Instructions).Any(static i => i.OpCode == OpCode.JMPIF_L));
        VerifyFunctionOptimizationParity(
            zeroFn,
            optZero,
            [
                () => [(Integer)0],
                () => [(Integer)3],
                () => [StackItem.False],
                () => [ByteString.Empty],
            ],
            "ZeroRangeTruth");

        // 5. End-to-end C# contract test: None vs UseNeoIr=true parity, 0 NC5002, strictly smaller & cheaper GAS.
        const string Source = """
            using Neo.SmartContract.Framework;

            public class ExportedRangeContract : SmartContract
            {
                public static int ClassifyAndScale(int x)
                {
                    if (x < 0) return -1;
                    if (x < -10) return -999;
                    if (x >= 100) return 100;
                    if (x > 200) return 200;
                    return (x / 8) + (x % 4);
                }
            }
            """;

        var baseOpts = TestHelper.CreateDefaultOptions();
        baseOpts.Optimize = CompilationOptions.OptimizationType.None;
        baseOpts.UseNeoIr = false;
        baseOpts.VerifyIr = true;

        var irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.All;
        irOpts.UseNeoIr = true;
        irOpts.VerifyIr = true;

        var baseCtx = TestHelper.CompileSingleContract(Source, baseOpts);
        var irCtx = TestHelper.CompileSingleContract(Source, irOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        Assert.IsFalse(irCtx.Diagnostics.Any(static d => d.Id == "NC5002"), "Expected zero NC5002 diagnostics");

        var (baseNef, baseManifest, _) = baseCtx.CreateResults();
        var (irNef, irManifest, _) = irCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, irNef.Script.Length);
        Assert.IsLessThan(
            IrComparisonReporter.MeasureScript(baseNef).OpcodeGas,
            IrComparisonReporter.MeasureScript(irNef).OpcodeGas);

        int baseOffset = baseManifest.Abi.GetMethod("classifyAndScale", 1)!.Offset;
        int irOffset = irManifest.Abi.GetMethod("classifyAndScale", 1)!.Offset;
        foreach (int v in new[] { -50, -1, 0, 1, 7, 19, 99, 100, 250 })
        {
            using var _ = AssertScriptsEquivalent(
                baseNef.Script.AsMemory().ToArray(),
                irNef.Script.AsMemory().ToArray(),
                [(Integer)v],
                [(Integer)v],
                $"ExportedRangeContract({v})",
                baseOffset,
                irOffset);
        }
    }

    [TestMethod]
    public void Test_Parity_PostOptimizationLeafInlining()
    {
        // Private helper initially has 1 dead local (LocalSlotCount == 1), blocking pre-opt IrLeafInliner
        // AND has 2 callers so IrInliner (single-caller multi-block) leaves it alone.
        // OptimizeFunctionCore eliminates the dead local + INITSLOT -> shrinking it to a tiny 0-local leaf;
        // Pass 4b post-optimization IrLeafInliner then inlines it into both call sites, cleans up callers,
        // and Pass 6 removes the now-unreachable helper.
        IrBasicBlock helperBlock = new(0, 100, 120,
        [
            new(0, 100, OpCode.INITSLOT, new byte[] { 1, 1 }),
            new(1, 103, OpCode.PUSH9),
            new(2, 104, OpCode.STLOC0), // Dead store keeping LocalSlotCount == 1 before per-function opt!
            new(3, 105, OpCode.LDARG0),
            new(4, 106, OpCode.PUSH1),
            new(5, 107, OpCode.ADD),
            new(6, 108, OpCode.RET),
        ], isEntryBlock: true);

        IrFunction helper = new(
            name: "TinyHelper",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 100,
            hasInitSlot: true,
            localSlotCount: 1,
            parameterSlotCount: 1,
            entryStackDepth: 1,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [helperBlock],
            isExported: false);

        IrBasicBlock callerBlock = new(0, 0, 30,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 3, OpCode.LDARG0),
            new(2, 4, OpCode.CALL_L, branchTargetOffset: 100) { TargetFunction = helper, CallSignature = new(1, true, IrValueKind.Integer) },
            new(3, 9, OpCode.CALL_L, branchTargetOffset: 100) { TargetFunction = helper, CallSignature = new(1, true, IrValueKind.Integer) },
            new(4, 14, OpCode.RET),
        ], isEntryBlock: true);

        IrFunction caller = new(
            name: "Run",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: true,
            localSlotCount: 0,
            parameterSlotCount: 1,
            entryStackDepth: 1,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [callerBlock],
            isExported: true,
            abiName: "run");

        IrBasicBlock failBlock = new(0, 200, 205,
        [
            new(0, 200, OpCode.ABORT),
        ], isEntryBlock: true);

        IrFunction failHelper = new(
            name: "FailHelper",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 200,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: false,
            returnType: ContractParameterType.Void,
            basicBlocks: [failBlock],
            isExported: true,
            abiName: "fail");

        IrModule rawModule = new("PostLeafContract", 0, [caller, helper, failHelper]);
        (IrModule optModule, IrOptimizationReport report) = IrOptimizer.Optimize(rawModule);

        Assert.AreEqual(0, optModule.VerifyStack().Count);
        Assert.IsGreaterThanOrEqualTo(2, report.CallsInlined, "Expected both calls to shrunken leaf helper to be inlined");
        Assert.IsGreaterThanOrEqualTo(1, report.UnreachableFunctionsRemoved, "Expected fully-inlined private helper to be pruned");
        Assert.AreEqual(2, optModule.Functions.Count);
        Assert.IsFalse(optModule.Functions[0].BasicBlocks[0].Instructions.Any(static i => IrOpStackEffect.IsDirectCall(i.OpCode)));

        byte[] rawScript = AssembleIrModuleWithBootstrap(rawModule, "run", out int rawStart);
        byte[] optScript = AssembleIrModuleWithBootstrap(optModule, "run", out int optStart);
        Assert.IsLessThan(rawScript.Length, optScript.Length);
        foreach (int v in new[] { -5, 0, 10, 999 })
        {
            using var _ = AssertScriptsEquivalent(rawScript, optScript, [(Integer)v], [(Integer)v], $"PostLeaf({v})", rawStart, optStart);
        }
    }

    [TestMethod]
    public void Test_Parity_LowererPlaceholderNopRemoval()
    {
        const string Source = """
            using Neo.SmartContract.Framework;

            public class NopCleanupContract : SmartContract
            {
                public static int Compute(int x)
                {
                    int res = 0;
                    try
                    {
                        if (x > 0)
                            res = x + 1;
                        else
                            res = -x;
                    }
                    finally
                    {
                        int dead = 7;
                        _ = dead;
                    }
                    return res;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.Debug = CompilationOptions.DebugType.Extended;
        options.VerifyIr = true;
        options.UseNeoIr = false;

        var baseCtx = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));

        // Inject placeholder NOPs in the entry block and lower via IrLowerer.
        IrModule originalIr = baseCtx.CreateIrModule();
        IrFunction computeFn = originalIr.Functions.Single(static f => f.AbiName == "compute");
        var mutable = IrOptimizer.ToMutableBlocks(computeFn);
        var entryNop = new IrInstruction(0, 0, OpCode.NOP) { SourceLocation = mutable[0].Instructions[0].SourceLocation };
        mutable[0].Instructions.Insert(0, entryNop);
        mutable[0].Instructions.Insert(1, new IrInstruction(0, 0, OpCode.NOP));

        IrFunction withNops = IrOptimizer.RebuildFunction(computeFn, mutable, computeFn.HasInitSlot, computeFn.LocalSlotCount, computeFn.Locals);
        IrModule moduleWithNops = new(
            originalIr.ContractName,
            originalIr.StaticSlotCount,
            originalIr.Functions.Select(f => ReferenceEquals(f, computeFn) ? withNops : f).ToArray(),
            originalIr.StaticFields,
            originalIr.MethodTokens);

        baseCtx.ApplyIrModule(moduleWithNops);
        Assert.AreEqual(0, baseCtx.CreateIrModule().VerifyStack().Count);

        var (loweredNef, loweredManifest, debugInfo) = baseCtx.CreateResults();
        OpCode[] loweredOps = Neo.Optimizer.DumpNef.EnumerateInstructions(loweredNef.Script).Select(static p => p.instruction.OpCode).ToArray();
        Assert.IsFalse(loweredOps.Contains(OpCode.NOP), "Lowerer must strip placeholder NOP instructions.");
        Assert.AreEqual(loweredNef.Script.AsMemory().Span.ToScriptHash().ToString(), debugInfo["hash"]!.GetString());
        Assert.IsGreaterThan(0, ((Neo.Json.JArray)((Neo.Json.JArray)debugInfo["methods"]!)[0]!["sequence-points"]!).Count);

        // Compare full UseNeoIr=true build vs None baseline on NeoVM.
        var irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.All;
        irOpts.UseNeoIr = true;
        irOpts.Debug = CompilationOptions.DebugType.Extended;
        irOpts.VerifyIr = true;

        var irCtx = TestHelper.CompileSingleContract(Source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        Assert.IsFalse(irCtx.Diagnostics.Any(static d => d.Id == "NC5002"));

        var (irNef, irManifest, irDebugInfo) = irCtx.CreateResults();
        OpCode[] irOps = Neo.Optimizer.DumpNef.EnumerateInstructions(irNef.Script).Select(static p => p.instruction.OpCode).ToArray();
        Assert.IsFalse(irOps.Contains(OpCode.NOP), "Optimized NeoIR script must not retain placeholder NOPs.");
        Assert.AreEqual(irNef.Script.AsMemory().Span.ToScriptHash().ToString(), irDebugInfo["hash"]!.GetString());

        int loweredOff = loweredManifest.Abi.GetMethod("compute", 1)!.Offset;
        int irOff = irManifest.Abi.GetMethod("compute", 1)!.Offset;
        foreach (int v in new[] { -10, 0, 1, 42 })
        {
            using var _ = AssertScriptsEquivalent(
                loweredNef.Script.AsMemory().ToArray(),
                irNef.Script.AsMemory().ToArray(),
                [(Integer)v],
                [(Integer)v],
                $"NopCleanup({v})",
                loweredOff,
                irOff);
        }
    }

    [TestMethod]
    public void Test_Parity_LowererStandaloneNopBlockRedirectedByConditionalJump()
    {
        const string Source = """
            using Neo.SmartContract.Framework;

            public class StandaloneNopTargetContract : SmartContract
            {
                public static int Branch(int x) => x > 0 ? x + 10 : x - 10;
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.Debug = CompilationOptions.DebugType.Extended;
        options.VerifyIr = true;
        options.UseNeoIr = false;

        var ctx = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));

        IrModule originalIr = ctx.CreateIrModule();
        IrFunction branchFn = originalIr.Functions.Single(static f => f.AbiName == "branch");
        var sampleLoc = branchFn.BasicBlocks[0].Instructions
            .Select(static i => i.SourceLocation)
            .FirstOrDefault(static l => l is not null);

        // Standalone NOP-only block (id=2) targeted by conditional jump JMPGT_L,
        // falling through to the live target block (id=3).
        List<IrOptimizer.MutableBlock> mutable =
        [
            new()
            {
                Id = 0,
                Instructions =
                [
                    new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
                    new IrInstruction(0, 0, OpCode.LDARG0) { SourceLocation = sampleLoc },
                    new IrInstruction(0, 0, OpCode.PUSH0),
                    new IrInstruction(0, 0, OpCode.JMPGT_L, branchTargetOffset: 0),
                ],
                PrimaryTargetBlockId = 2,
                FallThroughBlockId = 1,
            },
            new()
            {
                Id = 1,
                Instructions =
                [
                    new IrInstruction(0, 0, OpCode.LDARG0),
                    new IrInstruction(0, 0, OpCode.PUSH10),
                    new IrInstruction(0, 0, OpCode.SUB),
                    new IrInstruction(0, 0, OpCode.RET),
                ],
            },
            new()
            {
                Id = 2,
                Instructions =
                [
                    new IrInstruction(0, 0, OpCode.NOP) { SourceLocation = sampleLoc },
                ],
                FallThroughBlockId = 3,
            },
            new()
            {
                Id = 3,
                Instructions =
                [
                    new IrInstruction(0, 0, OpCode.LDARG0),
                    new IrInstruction(0, 0, OpCode.PUSH10),
                    new IrInstruction(0, 0, OpCode.ADD),
                    new IrInstruction(0, 0, OpCode.RET),
                ],
            },
        ];

        IrFunction fnWithNopBlock = IrOptimizer.RebuildFunction(branchFn, mutable, hasInitSlot: true, localSlotCount: 0, locals: []);
        Assert.AreEqual(4, fnWithNopBlock.BasicBlocks.Count);
        Assert.AreEqual(1, fnWithNopBlock.BasicBlocks[2].Instructions.Count);
        Assert.AreEqual(OpCode.NOP, fnWithNopBlock.BasicBlocks[2].Instructions[0].OpCode);
        Assert.IsTrue(fnWithNopBlock.BasicBlocks[0].OutgoingEdges.Any(
            static e => e.Kind == IrEdgeKind.ConditionalTrue && e.TargetBlockId == 2));
        Assert.AreEqual(0, IrStackVerifier.Verify(fnWithNopBlock).Count);

        IrModule moduleWithNopBlock = new(
            originalIr.ContractName,
            originalIr.StaticSlotCount,
            originalIr.Functions.Select(f => ReferenceEquals(f, branchFn) ? fnWithNopBlock : f).ToArray(),
            originalIr.StaticFields,
            originalIr.MethodTokens);

        IrLowerer.ApplyToContext(ctx, moduleWithNopBlock);

        IrModule loweredIr = ctx.CreateIrModule();
        Assert.AreEqual(0, loweredIr.VerifyStack().Count);

        IrFunction loweredBranchFn = loweredIr.Functions.Single(static f => f.AbiName == "branch");
        Assert.IsFalse(
            loweredBranchFn.BasicBlocks.SelectMany(static b => b.Instructions).Any(static i => i.OpCode == OpCode.NOP),
            "Standalone NOP block must be removed during lowering.");

        IrControlFlowEdge takenEdge = loweredBranchFn.BasicBlocks[0].OutgoingEdges
            .Single(static e => e.Kind == IrEdgeKind.ConditionalTrue);
        IrBasicBlock redirectedTarget = loweredBranchFn.BlocksById[takenEdge.TargetBlockId];
        CollectionAssert.AreEqual(
            new[] { OpCode.LDARG0, OpCode.PUSH10, OpCode.ADD, OpCode.RET },
            redirectedTarget.Instructions.Select(static i => i.OpCode).ToArray(),
            "Conditional jump target must be redirected to the live block following the removed NOP block.");

        var (loweredNef, loweredManifest, _) = ctx.CreateResults();
        (int address, Neo.VM.Instruction instruction)[] loweredIns =
            Neo.Optimizer.DumpNef.EnumerateInstructions(loweredNef.Script).ToArray();
        Assert.IsFalse(loweredIns.Any(static p => p.instruction.OpCode == OpCode.NOP));

        (int jumpAddr, Neo.VM.Instruction jumpIns) = loweredIns.Single(
            static p => p.instruction.OpCode is OpCode.JMPGT or OpCode.JMPGT_L);
        int resolvedTargetAddr = jumpAddr + (jumpIns.OpCode == OpCode.JMPGT ? jumpIns.TokenI8 : jumpIns.TokenI32);
        int targetIndex = System.Array.FindIndex(loweredIns, p => p.address == resolvedTargetAddr);
        Assert.IsGreaterThanOrEqualTo(0, targetIndex, "Redirected conditional jump target must land on a valid instruction.");
        Assert.AreEqual(OpCode.LDARG0, loweredIns[targetIndex].instruction.OpCode);
        Assert.AreEqual(OpCode.PUSH10, loweredIns[targetIndex + 1].instruction.OpCode);
        Assert.AreEqual(OpCode.ADD, loweredIns[targetIndex + 2].instruction.OpCode);
        Assert.AreEqual(OpCode.RET, loweredIns[targetIndex + 3].instruction.OpCode);

        byte[] script = loweredNef.Script.AsMemory().ToArray();
        int branchOff = loweredManifest.Abi.GetMethod("branch", 1)!.Offset;
        foreach ((int input, int expected) in new[] { (-5, -15), (0, -10), (1, 11), (42, 52) })
        {
            using BoundedVmEngine engine = RunBounded(script, [(Integer)input], branchOff);
            Assert.AreEqual(VMState.HALT, engine.State, $"Branch({input}) faulted: {engine.LastFault?.Message}");
            Assert.AreEqual(1, engine.ResultStack.Count);
            Assert.AreEqual((BigInteger)expected, engine.ResultStack.Peek().GetInteger());
        }
    }
}
