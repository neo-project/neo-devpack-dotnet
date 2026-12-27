// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.FuzzGenerators.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.IR;
using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;

namespace Neo.Compiler.CSharp.UnitTests.IR;

public partial class UnitTest_NeoIr
{
    private static IrModule BuildFuzzModule(Random rng, int seed)
    {
        return (seed % 11) switch
        {
            0 => BuildDiamondGvnModule(rng, seed),
            1 => BuildLoopLicmModule(rng, seed),
            2 => BuildTryFinallySlotModule(rng, seed),
            3 => BuildMultiInlineModule(rng, seed),
            4 => BuildVtableDevirtModule(rng, seed),
            5 => BuildTailMergeOutlinerModule(rng, seed),
            6 => BuildBufferSnapshotModule(rng, seed),
            7 => BuildStackPermutationModule(rng, seed),
            8 => BuildInterproceduralModule(rng, seed),
            _ => BuildRandomCfgModule(rng, seed),
        };
    }

    private static IrModule BuildDiamondGvnModule(Random rng, int seed)
    {
        int idx = 0;
        int c1 = rng.Next(-10, 20);
        int c2 = rng.Next(1, 9);
        OpCode binOp = (seed / 8 % 6) switch
        {
            0 => OpCode.ADD,
            1 => OpCode.SUB,
            2 => OpCode.MUL,
            3 => OpCode.AND,
            4 => OpCode.XOR,
            _ => OpCode.MIN,
        };
        bool commutative = binOp is OpCode.ADD or OpCode.MUL or OpCode.AND or OpCode.XOR or OpCode.MIN;
        bool swapSecond = commutative && rng.Next(2) == 0;

        IrOpStackEffect.TryEncodePushInteger(c1, out OpCode p1, out var p1Opnd);
        IrOpStackEffect.TryEncodePushInteger(c2, out OpCode p2, out var p2Opnd);

        IrBasicBlock bb0 = new(0, 0, 64,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 4, 2 }),
            new(idx++, 8, OpCode.LDARG0),
            new(idx++, 12, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 16, OpCode.STLOC2),
            new(idx++, 20, OpCode.LDARG1),
            new(idx++, 24, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 28, OpCode.STLOC3),
            new(idx++, 32, OpCode.LDLOC2),
            new(idx++, 36, OpCode.LDLOC3),
            new(idx++, 40, binOp),
            new(idx++, 44, OpCode.STLOC0),
            new(idx++, 48, OpCode.LDLOC2),
            new(idx++, 52, p1, p1Opnd),
            new(idx++, 56, OpCode.GT),
            new(idx++, 60, OpCode.NOT),
            new(idx++, 64, OpCode.JMPIF_L, branchTargetOffset: 200),
        ], isEntryBlock: true);

        IrBasicBlock bb1 = new(1, 100, 140,
        [
            new(idx++, 100, swapSecond ? OpCode.LDLOC3 : OpCode.LDLOC2),
            new(idx++, 108, swapSecond ? OpCode.LDLOC2 : OpCode.LDLOC3),
            new(idx++, 116, binOp),
            new(idx++, 124, OpCode.PUSH8),
            new(idx++, 128, OpCode.MUL),
            new(idx++, 132, p2, p2Opnd),
            new(idx++, 136, OpCode.ADD),
            new(idx++, 140, OpCode.JMP_L, branchTargetOffset: 300),
        ]);

        IrBasicBlock bb2 = new(2, 200, 228,
        [
            new(idx++, 200, OpCode.LDLOC0),
            new(idx++, 208, OpCode.STLOC1),
            new(idx++, 212, OpCode.LDLOC1),
            new(idx++, 216, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(idx++, 220, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 224, OpCode.LDLOC0),
            new(idx++, 228, OpCode.ADD),
        ]);

        IrBasicBlock bb3 = new(3, 300, 316,
        [
            new(idx++, 300, OpCode.PUSH1),
            new(idx++, 308, OpCode.ADD),
            new(idx, 316, OpCode.RET),
        ]);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3];
        IrBuilder.WireBlockEdges(blocks);
        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, 4, 2, 2, true, ContractParameterType.Any, blocks, isExported: true, abiName: "run");
        return new IrModule($"FuzzMod_{seed}", 0, [fn]);
    }

    private static IrModule BuildLoopLicmModule(Random rng, int seed)
    {
        int idx = 0;
        int bound = rng.Next(0, 4);
        bool mutateWithSetItem = (seed / 10) % 2 == 1;
        IrOpStackEffect.TryEncodePushInteger(bound, out OpCode pBound, out var pBoundOpnd);

        IrBasicBlock bb0 = new(0, 0, 32,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 3, 2 }),
            new(idx++, 8, OpCode.PUSH0),
            new(idx++, 16, OpCode.STLOC0),
            new(idx++, 24, OpCode.PUSH0),
            new(idx++, 32, OpCode.STLOC1),
        ], isEntryBlock: true);

        IrBasicBlock bb1 = new(1, 100, 136,
        [
            new(idx++, 100, OpCode.LDARG0),
            new(idx++, 104, OpCode.SIZE),
            new(idx++, 108, OpCode.LDLOC1),
            new(idx++, 112, OpCode.ADD),
            new(idx++, 116, OpCode.STLOC1),
            new(idx++, 120, OpCode.LDLOC0),
            new(idx++, 128, pBound, pBoundOpnd),
            new(idx++, 136, OpCode.JMPGE_L, branchTargetOffset: 300),
        ]);

        List<IrInstruction> bodyIns =
        [
            new(idx++, 200, OpCode.LDLOC1),
            new(idx++, 204, OpCode.LDARG0),
            new(idx++, 208, OpCode.SIZE),
            new(idx++, 212, OpCode.ADD),
            new(idx++, 216, OpCode.LDARG0),
            new(idx++, 220, OpCode.SIZE),
            new(idx++, 224, OpCode.ADD),
            new(idx++, 228, OpCode.STLOC1),
        ];

        if (mutateWithSetItem)
        {
            bodyIns.Add(new(idx++, 232, OpCode.LDARG0));
            bodyIns.Add(new(idx++, 236, OpCode.LDLOC0));
            bodyIns.Add(new(idx++, 240, OpCode.PUSH9));
            bodyIns.Add(new(idx++, 244, OpCode.SETITEM));
        }
        else
        {
            bodyIns.Add(new(idx++, 232, OpCode.LDLOC1));
            bodyIns.Add(new(idx++, 236, OpCode.PUSH16));
            bodyIns.Add(new(idx++, 240, OpCode.LDARG1));
            bodyIns.Add(new(idx++, 244, OpCode.DIV));
            bodyIns.Add(new(idx++, 248, OpCode.ADD));
            bodyIns.Add(new(idx++, 252, OpCode.STLOC1));
        }

        bodyIns.Add(new(idx++, 256, OpCode.LDLOC0));
        bodyIns.Add(new(idx++, 260, OpCode.INC));
        bodyIns.Add(new(idx++, 264, OpCode.STLOC0));
        bodyIns.Add(new(idx++, 268, OpCode.JMP_L, branchTargetOffset: 100));

        IrBasicBlock bb2 = new(2, 200, 268, bodyIns);

        IrBasicBlock bb3 = new(3, 300, 308,
        [
            new(idx++, 300, OpCode.LDLOC1),
            new(idx, 308, OpCode.RET),
        ]);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3];
        IrBuilder.WireBlockEdges(blocks);
        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, 3, 2, 2, true, ContractParameterType.Any, blocks, isExported: true, abiName: "run");
        return new IrModule($"FuzzLoop_{seed}", 0, [fn]);
    }

    private static IrModule BuildTryFinallySlotModule(Random rng, int seed)
    {
        int idx = 0;
        int initVal = rng.Next(1, 15);
        IrOpStackEffect.TryEncodePushInteger(initVal, out OpCode pInit, out var pInitOpnd);

        IrBasicBlock bb0 = new(0, 0, 32,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 12, 2 }),
            new(idx++, 8, pInit, pInitOpnd),
            new(idx++, 12, OpCode.STLOC0),
            new(idx++, 16, OpCode.LDLOC0),
            new(idx++, 20, OpCode.STLOC, new byte[] { 8 }), // move coalescing candidate
            new(idx++, 24, OpCode.PUSH5),
            new(idx++, 28, OpCode.STLOC, new byte[] { 10 }), // unread local slot compacted by slot allocator
            new(idx++, 32, OpCode.TRY_L, branchTargetOffset: 200, secondaryBranchTargetOffset: 300),
        ], isEntryBlock: true);

        IrBasicBlock bb1 = new(1, 100, 136,
        [
            new(idx++, 100, OpCode.PUSHINT8, new byte[] { 77 }),
            new(idx++, 108, OpCode.STLOC1),
            new(idx++, 112, OpCode.LDLOC, new byte[] { 8 }),
            new(idx++, 116, OpCode.LDARG0),
            new(idx++, 120, OpCode.DIV),
            new(idx++, 124, OpCode.STLOC2),
            new(idx++, 128, OpCode.LDLOC2),
            new(idx++, 132, OpCode.STLOC1),
            new(idx++, 136, OpCode.ENDTRY_L, branchTargetOffset: 400),
        ]);

        IrBasicBlock bb2 = new(2, 200, 232,
        [
            new(idx++, 200, OpCode.DROP),
            new(idx++, 208, OpCode.LDLOC1),
            new(idx++, 212, OpCode.LDLOC, new byte[] { 9 }), // entry-live Null default local
            new(idx++, 216, OpCode.ISNULL),
            new(idx++, 220, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 224, OpCode.ADD),
            new(idx++, 228, OpCode.STLOC1),
            new(idx++, 232, OpCode.ENDTRY_L, branchTargetOffset: 400),
        ]);

        IrBasicBlock bb3 = new(3, 300, 324,
        [
            new(idx++, 300, OpCode.LDLOC1),
            new(idx++, 308, OpCode.PUSHINT8, new byte[] { 100 }),
            new(idx++, 316, OpCode.ADD),
            new(idx++, 320, OpCode.STLOC1),
            new(idx++, 324, OpCode.ENDFINALLY),
        ]);

        IrBasicBlock bb4 = new(4, 400, 408,
        [
            new(idx++, 400, OpCode.LDLOC1),
            new(idx, 408, OpCode.RET),
        ]);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3, bb4];
        IrBuilder.WireBlockEdges(blocks);
        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, 12, 2, 2, true, ContractParameterType.Any, blocks, isExported: true, abiName: "run");
        return new IrModule($"FuzzTry_{seed}", 0, [fn]);
    }

    private static IrModule BuildMultiInlineModule(Random rng, int seed)
    {
        IrBasicBlock leafB = new(0, 1000, 1016,
        [
            new(0, 1000, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 1004, OpCode.LDARG0),
            new(2, 1008, OpCode.LDARG1),
            new(3, 1012, OpCode.SUB),
            new(4, 1016, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction leafFn = new("LeafSub", IrFunctionKind.Ordinary, 1000, true, 0, 2, 2, true, ContractParameterType.Integer, [leafB]);

        IrBasicBlock mb0 = new(0, 2000, 2016,
        [
            new(0, 2000, OpCode.INITSLOT, new byte[] { 1, 1 }),
            new(1, 2008, OpCode.LDARG0),
            new(2, 2012, OpCode.PUSH1),
            new(3, 2016, OpCode.JMPEQ_L, branchTargetOffset: 2100),
        ], isEntryBlock: true);
        IrBasicBlock mb1 = new(1, 2050, 2066,
        [
            new(4, 2050, OpCode.PUSH7),
            new(5, 2058, OpCode.STLOC0),
            new(6, 2066, OpCode.JMP_L, branchTargetOffset: 2100),
        ]);
        IrBasicBlock mb2 = new(2, 2100, 2124,
        [
            new(7, 2100, OpCode.LDLOC0),
            new(8, 2108, OpCode.ISNULL),
            new(9, 2116, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(10, 2124, OpCode.RET),
        ]);
        IrBasicBlock[] mbBlocks = [mb0, mb1, mb2];
        IrBuilder.WireBlockEdges(mbBlocks);
        IrFunction multiFn = new("MultiHelper", IrFunctionKind.Ordinary, 2000, true, 1, 1, 1, true, ContractParameterType.Integer, mbBlocks);

        int delta = rng.Next(1, 10);
        IrOpStackEffect.TryEncodePushInteger(delta, out OpCode pDelta, out var pDeltaOpnd);
        int idx = 0;
        IrBasicBlock r0 = new(0, 0, 20,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 2, 2 }),
            new(idx++, 8, OpCode.PUSH0),
            new(idx++, 12, OpCode.STLOC0),
            new(idx++, 16, OpCode.PUSH0),
            new(idx++, 20, OpCode.STLOC1),
        ], isEntryBlock: true);

        IrBasicBlock r1 = new(1, 100, 116,
        [
            new(idx++, 100, OpCode.LDLOC0),
            new(idx++, 108, OpCode.PUSH3),
            new(idx++, 116, OpCode.JMPGE_L, branchTargetOffset: 300),
        ]);

        IrInstruction callMulti = new(idx + 1, 208, OpCode.CALL_L, branchTargetOffset: 2000, callSignature: new IrCallSignature(1, true))
        {
            TargetFunction = multiFn,
        };
        IrInstruction callLeaf = new(idx + 4, 232, OpCode.CALL_L, branchTargetOffset: 1000, callSignature: new IrCallSignature(2, true))
        {
            TargetFunction = leafFn,
        };

        IrBasicBlock r2 = new(2, 200, 264,
        [
            new(idx++, 200, OpCode.LDLOC0),
            callMulti,
            new(idx + 1, 216, OpCode.LDLOC1),
            new(idx + 2, 224, OpCode.ADD),
            new(idx + 3, 228, pDelta, pDeltaOpnd),
            callLeaf,
            new(idx + 5, 240, OpCode.STLOC1),
            new(idx + 6, 248, OpCode.LDLOC0),
            new(idx + 7, 256, OpCode.INC),
            new(idx + 8, 260, OpCode.STLOC0),
            new(idx + 9, 264, OpCode.JMP_L, branchTargetOffset: 100),
        ]);
        idx += 10;

        IrBasicBlock r3 = new(3, 300, 308,
        [
            new(idx++, 300, OpCode.LDLOC1),
            new(idx, 308, OpCode.RET),
        ]);

        IrBasicBlock[] rBlocks = [r0, r1, r2, r3];
        IrBuilder.WireBlockEdges(rBlocks);
        IrFunction runFn = new("run", IrFunctionKind.Ordinary, 0, true, 2, 2, 2, true, ContractParameterType.Integer, rBlocks, isExported: true, abiName: "run");
        return new IrModule($"FuzzInline_{seed}", 0, [runFn, leafFn, multiFn]);
    }

    private static IrModule BuildVtableDevirtModule(Random rng, int seed)
    {
        int factor = rng.Next(2, 9);
        IrOpStackEffect.TryEncodePushInteger(factor, out OpCode pFactor, out var pFactorOpnd);

        IrBasicBlock vtB = new(0, 1000, 1032,
        [
            new(0, 1000, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(1, 1004, OpCode.LDARG0),
            new(2, 1008, OpCode.PUSH0),
            new(3, 1012, OpCode.PICKITEM),
            new(4, 1016, pFactor, pFactorOpnd),
            new(5, 1020, OpCode.MUL),
            new(6, 1024, OpCode.LDARG1),
            new(7, 1028, OpCode.ADD),
            new(8, 1032, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction vtTarget = new("VMethod", IrFunctionKind.Ordinary, 1000, true, 0, 2, 2, true, ContractParameterType.Integer, [vtB]);

        IrInstruction pushPtr = new(3, 512, OpCode.PUSHA, branchTargetOffset: 1000) { TargetFunction = vtTarget };
        IrBasicBlock initB = new(0, 500, 540,
        [
            new(0, 500, OpCode.INITSSLOT, new byte[] { 3 }),
            new(1, 504, OpCode.PUSH13),
            new(2, 508, OpCode.STSFLD0),
            pushPtr,
            new(4, 520, OpCode.PUSH1),
            new(5, 524, OpCode.PACK),
            new(6, 528, OpCode.STSFLD1),
            new(7, 532, OpCode.PUSH15),
            new(8, 536, OpCode.STSFLD2),
            new(9, 540, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction initFn = new("_initialize", IrFunctionKind.StaticInitializer, 500, false, 0, 0, 0, false, ContractParameterType.Void, [initB], isExported: true, abiName: "_initialize");

        bool testProvenOnly = seed % 16 < 8;
        int idx = 0;
        List<IrInstruction> runIns =
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(idx++, 4, OpCode.LDSFLD1),
            new(idx++, 8, OpCode.LDSFLD0),
            new(idx++, 12, OpCode.PUSH2),
            new(idx++, 16, OpCode.PACKSTRUCT),
            new(idx++, 20, OpCode.STLOC0),
            new(idx++, 24, OpCode.LDARG0),
            new(idx++, 28, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 32, testProvenOnly ? OpCode.LDLOC0 : OpCode.LDARG1),
            new(idx++, 36, OpCode.DUP),
            new(idx++, 40, OpCode.DUP),
            new(idx++, 44, OpCode.SIZE),
            new(idx++, 48, OpCode.DEC),
            new(idx++, 52, OpCode.PICKITEM),
            new(idx++, 56, OpCode.PUSH0),
            new(idx++, 60, OpCode.PICKITEM),
            new(idx++, 64, OpCode.CALLA, callSignature: new IrCallSignature(2, true)),
            new(idx, 68, OpCode.RET),
        ];
        IrBasicBlock runB = new(0, 0, 68, runIns, isEntryBlock: true);
        IrFunction runFn = new("run", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Integer, [runB], isExported: true, abiName: "run");

        return new IrModule($"FuzzDevirt_{seed}", 3, [runFn, initFn, vtTarget]);
    }

    private static IrModule BuildTailMergeOutlinerModule(Random rng, int seed)
    {
        int maskConst = rng.Next(100, 500);
        IrOpStackEffect.TryEncodePushInteger(maskConst, out OpCode pMask, out var pMaskOpnd);

        int idx = 0;
        IrBasicBlock bb0 = new(0, 0, 28,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 1, 2 }),
            new(idx++, 8, OpCode.LDARG0),
            new(idx++, 12, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 16, OpCode.DUP),
            new(idx++, 20, OpCode.SIZE),
            new(idx++, 24, OpCode.PUSH4),
            new(idx++, 28, OpCode.JMPLE_L, branchTargetOffset: 100),
        ], isEntryBlock: true);

        IrBasicBlock bb1 = new(1, 50, 74,
        [
            new(idx++, 50, OpCode.PUSHINT32, new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }),
            new(idx++, 58, OpCode.AND),
            new(idx++, 62, OpCode.PUSHINT16, new byte[] { 0x11, 0x01 }),
            new(idx++, 70, OpCode.XOR),
            new(idx++, 74, OpCode.INC),
        ]);

        IrBasicBlock bb2 = new(2, 100, 128,
        [
            new(idx++, 100, OpCode.STLOC0),
            new(idx++, 108, OpCode.LDARG1),
            new(idx++, 112, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 116, OpCode.DUP),
            new(idx++, 120, OpCode.SIZE),
            new(idx++, 124, OpCode.PUSH4),
            new(idx++, 128, OpCode.JMPLE_L, branchTargetOffset: 200),
        ]);

        IrBasicBlock bb3 = new(3, 150, 174,
        [
            new(idx++, 150, OpCode.PUSHINT32, new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }),
            new(idx++, 158, OpCode.AND),
            new(idx++, 162, OpCode.PUSHINT16, new byte[] { 0x11, 0x01 }),
            new(idx++, 170, OpCode.XOR),
            new(idx++, 174, OpCode.INC),
        ]);

        IrBasicBlock bb4 = new(4, 200, 216,
        [
            new(idx++, 200, OpCode.DUP),
            new(idx++, 208, OpCode.PUSH0),
            new(idx++, 216, OpCode.JMPGT_L, branchTargetOffset: 300),
        ]);

        IrBasicBlock bb5 = new(5, 250, 290,
        [
            new(idx++, 250, OpCode.PUSH3),
            new(idx++, 258, OpCode.SUB),
            new(idx++, 266, OpCode.LDLOC0),
            new(idx++, 270, OpCode.ADD),
            new(idx++, 274, pMask, pMaskOpnd),
            new(idx++, 282, OpCode.XOR),
            new(idx++, 286, OpCode.NEGATE),
            new(idx++, 290, OpCode.RET),
        ]);

        IrBasicBlock bb6 = new(6, 300, 340,
        [
            new(idx++, 300, OpCode.PUSH5),
            new(idx++, 308, OpCode.MUL),
            new(idx++, 316, OpCode.LDLOC0),
            new(idx++, 320, OpCode.ADD),
            new(idx++, 324, pMask, pMaskOpnd),
            new(idx++, 332, OpCode.XOR),
            new(idx++, 336, OpCode.NEGATE),
            new(idx, 340, OpCode.RET),
        ]);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3, bb4, bb5, bb6];
        IrBuilder.WireBlockEdges(blocks);
        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, 1, 2, 2, true, ContractParameterType.Integer, blocks, isExported: true, abiName: "run");
        return new IrModule($"FuzzOutlineTail_{seed}", 0, [fn]);
    }

    private static IrModule BuildBufferSnapshotModule(Random rng, int seed)
    {
        byte xorByte = (byte)rng.Next(1, 255);
        int variant = (seed / 8) % 3;
        int idx = 0;
        List<IrInstruction> ins;

        if (variant == 0)
        {
            ins =
            [
                new(idx++, 0, OpCode.INITSLOT, new byte[] { 2, 2 }),
                new(idx++, 4, OpCode.PUSH2),
                new(idx++, 8, OpCode.NEWBUFFER),
                new(idx++, 12, OpCode.STLOC0),
                new(idx++, 16, OpCode.LDLOC0),
                new(idx++, 20, OpCode.CONVERT, new byte[] { (byte)StackItemType.Buffer }),
                new(idx++, 24, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
                new(idx++, 28, OpCode.STLOC1),
                new(idx++, 32, OpCode.LDLOC0),
                new(idx++, 36, OpCode.PUSH0),
                new(idx++, 40, OpCode.PUSHINT8, new byte[] { xorByte }),
                new(idx++, 44, OpCode.SETITEM),
                new(idx++, 48, OpCode.LDLOC1),
                new(idx++, 52, OpCode.LDLOC0),
                new(idx++, 56, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
                new(idx++, 60, OpCode.EQUAL),
                new(idx, 64, OpCode.RET),
            ];
        }
        else if (variant == 1)
        {
            ins =
            [
                new(idx++, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
                new(idx++, 4, OpCode.PUSHDATA1, new byte[] { 1, 0x41 }),
                new(idx++, 8, OpCode.PUSHDATA1, new byte[] { 1, xorByte }),
                new(idx++, 12, OpCode.CAT),
                new(idx++, 16, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
                new(idx++, 20, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
                new(idx++, 24, OpCode.PUSHDATA1, new byte[] { 2, 0x41, xorByte }),
                new(idx++, 28, OpCode.EQUAL),
                new(idx, 32, OpCode.RET),
            ];
        }
        else
        {
            ins =
            [
                new(idx++, 0, OpCode.INITSLOT, new byte[] { 2, 2 }),
                new(idx++, 4, OpCode.PUSH2),
                new(idx++, 8, OpCode.NEWBUFFER),
                new(idx++, 12, OpCode.STLOC0),
                new(idx++, 16, OpCode.LDLOC0),
                new(idx++, 20, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
                new(idx++, 24, OpCode.STLOC1),
                new(idx++, 28, OpCode.LDLOC0),
                new(idx++, 32, OpCode.PUSH0),
                new(idx++, 36, OpCode.PUSHDATA1, new byte[] { 1, xorByte }),
                new(idx++, 40, OpCode.PUSH0),
                new(idx++, 44, OpCode.PUSH1),
                new(idx++, 48, OpCode.MEMCPY),
                new(idx++, 52, OpCode.LDLOC0),
                new(idx++, 56, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
                new(idx++, 60, OpCode.LDLOC1),
                new(idx++, 64, OpCode.EQUAL),
                new(idx, 68, OpCode.RET),
            ];
        }

        IrBasicBlock bb0 = new(0, 0, ins[^1].Offset, ins, isEntryBlock: true);
        int localSlots = variant == 1 ? 0 : 2;
        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, localSlots, 2, 2, true, ContractParameterType.Boolean, [bb0], isExported: true, abiName: "run");
        return new IrModule($"FuzzBuf_{seed}", 0, [fn]);
    }

    private static IrModule BuildStackPermutationModule(Random rng, int seed)
    {
        int pickIdx = rng.Next(0, 3);
        int revCount = rng.Next(0, 5);
        IrOpStackEffect.TryEncodePushInteger(pickIdx, out OpCode pPick, out var pPickOpnd);
        IrOpStackEffect.TryEncodePushInteger(revCount, out OpCode pRev, out var pRevOpnd);

        int idx = 0;
        IrBasicBlock bb0 = new(0, 0, 84,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(idx++, 4, OpCode.PUSHINT32, new byte[] { 3, 0, 0, 0 }),
            new(idx++, 12, OpCode.PUSH5),
            new(idx++, 16, OpCode.LDARG0),
            new(idx++, 20, OpCode.LDARG1),
            new(idx++, 24, pRev, pRevOpnd),
            new(idx++, 28, OpCode.REVERSEN),
            new(idx++, 32, pPick, pPickOpnd),
            new(idx++, 36, OpCode.PICK),
            new(idx++, 40, OpCode.PUSH1),
            new(idx++, 44, OpCode.ROLL),
            new(idx++, 48, OpCode.PUSH1),
            new(idx++, 52, OpCode.XDROP),
            new(idx++, 56, OpCode.PUSH4),
            new(idx++, 60, OpCode.PACKSTRUCT),
            new(idx++, 64, OpCode.SIZE),
            new(idx++, 68, OpCode.PUSHDATA2, new byte[] { 2, 0, 0xAA, 0xBB }),
            new(idx++, 76, OpCode.SIZE),
            new(idx++, 80, OpCode.ADD),
            new(idx, 84, OpCode.RET),
        ], isEntryBlock: true);

        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer, [bb0], isExported: true, abiName: "run");
        return new IrModule($"FuzzStack_{seed}", 0, [fn]);
    }

    private static IrModule BuildRandomCfgModule(Random rng, int seed)
    {
        int localCount = rng.Next(2, 11);
        int idx = 0;
        int off = 0;

        IrInstruction Next(OpCode op, ReadOnlyMemory<byte> opnd = default, int? target = null)
        {
            var i = new IrInstruction(idx++, off, op, opnd, target);
            off += 8;
            return i;
        }

        void EmitBalancedBlock(List<IrInstruction> list, int targetOutDepth)
        {
            int depth = 0;
            int steps = rng.Next(5, 13);
            OpCode[] binaryOps =
            [
                OpCode.ADD, OpCode.SUB, OpCode.MUL, OpCode.DIV, OpCode.MOD,
                OpCode.AND, OpCode.OR, OpCode.XOR, OpCode.MIN, OpCode.MAX,
                OpCode.EQUAL, OpCode.NOTEQUAL, OpCode.NUMEQUAL, OpCode.NUMNOTEQUAL,
                OpCode.LT, OpCode.LE, OpCode.GT, OpCode.GE, OpCode.BOOLAND, OpCode.BOOLOR,
            ];
            OpCode[] unaryOps =
            [
                OpCode.INC, OpCode.DEC, OpCode.NEGATE, OpCode.ABS, OpCode.SIGN,
                OpCode.INVERT, OpCode.NOT, OpCode.NZ, OpCode.ISNULL, OpCode.SIZE,
            ];
            StackItemType[] convTypes = [StackItemType.Boolean, StackItemType.Integer, StackItemType.ByteString, StackItemType.Buffer];

            for (int s = 0; s < steps; s++)
            {
                int choice = depth == 0 ? rng.Next(0, 4) : (depth == 1 ? rng.Next(0, 8) : rng.Next(0, 12));
                switch (choice)
                {
                    case 0:
                        {
                            int c = rng.Next(-129, 260);
                            IrOpStackEffect.TryEncodePushInteger(c, out OpCode pop, out var popnd);
                            list.Add(Next(pop, popnd));
                            depth++;
                            break;
                        }
                    case 1:
                        {
                            (OpCode ld, var opnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Argument, false, (byte)rng.Next(0, 2));
                            list.Add(Next(ld, opnd));
                            depth++;
                            break;
                        }
                    case 2:
                        {
                            (OpCode ld, var opnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, false, (byte)rng.Next(0, localCount));
                            list.Add(Next(ld, opnd));
                            depth++;
                            break;
                        }
                    case 3:
                        {
                            OpCode lit = rng.Next(3) switch { 0 => OpCode.PUSHT, 1 => OpCode.PUSHF, _ => OpCode.PUSHNULL };
                            list.Add(Next(lit));
                            depth++;
                            break;
                        }
                    case 4:
                        list.Add(Next(unaryOps[rng.Next(unaryOps.Length)]));
                        break;
                    case 5:
                        {
                            StackItemType t = convTypes[rng.Next(convTypes.Length)];
                            OpCode op = rng.Next(2) == 0 ? OpCode.CONVERT : OpCode.ISTYPE;
                            list.Add(Next(op, new byte[] { (byte)t }));
                            break;
                        }
                    case 6:
                        list.Add(Next(OpCode.DUP));
                        depth++;
                        break;
                    case 7:
                        {
                            (OpCode st, var opnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, true, (byte)rng.Next(0, localCount));
                            list.Add(Next(st, opnd));
                            depth--;
                            break;
                        }
                    case 8:
                        list.Add(Next(binaryOps[rng.Next(binaryOps.Length)]));
                        depth--;
                        break;
                    case 9:
                        list.Add(Next(OpCode.SWAP));
                        break;
                    case 10:
                        list.Add(Next(rng.Next(2) == 0 ? OpCode.OVER : OpCode.TUCK));
                        depth++;
                        break;
                    default:
                        list.Add(Next(OpCode.NIP));
                        depth--;
                        break;
                }
            }

            while (depth < targetOutDepth)
            {
                (OpCode ld, var opnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, false, (byte)rng.Next(0, localCount));
                list.Add(Next(ld, opnd));
                depth++;
            }
            while (depth > targetOutDepth)
            {
                if (depth >= targetOutDepth + 2 && rng.Next(2) == 0)
                {
                    list.Add(Next(OpCode.ADD));
                }
                else
                {
                    (OpCode st, var opnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, true, (byte)rng.Next(0, localCount));
                    list.Add(Next(st, opnd));
                }
                depth--;
            }
        }

        List<IrInstruction> b0Ins = [Next(OpCode.INITSLOT, new byte[] { (byte)localCount, 2 })];
        EmitBalancedBlock(b0Ins, targetOutDepth: 1);
        b0Ins.Add(Next(rng.Next(2) == 0 ? OpCode.JMPIF_L : OpCode.JMPIFNOT_L, target: 2000));
        IrBasicBlock bb0 = new(0, b0Ins[0].Offset, b0Ins[^1].Offset, b0Ins, isEntryBlock: true);

        int joinDepth = rng.Next(0, 2);
        off = 1000;
        List<IrInstruction> b1Ins = [];
        EmitBalancedBlock(b1Ins, targetOutDepth: joinDepth);
        b1Ins.Add(Next(OpCode.JMP_L, target: 3000));
        IrBasicBlock bb1 = new(1, b1Ins[0].Offset, b1Ins[^1].Offset, b1Ins);

        off = 2000;
        List<IrInstruction> b2Ins = [];
        EmitBalancedBlock(b2Ins, targetOutDepth: joinDepth);
        IrBasicBlock bb2 = new(2, b2Ins[0].Offset, b2Ins[^1].Offset, b2Ins);

        off = 3000;
        List<IrInstruction> b3Ins = [];
        if (joinDepth == 1)
        {
            (OpCode st, var opnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, true, 0);
            b3Ins.Add(Next(st, opnd));
        }
        EmitBalancedBlock(b3Ins, targetOutDepth: 2);
        OpCode relOp = rng.Next(6) switch
        {
            0 => OpCode.JMPEQ_L,
            1 => OpCode.JMPNE_L,
            2 => OpCode.JMPLT_L,
            3 => OpCode.JMPLE_L,
            4 => OpCode.JMPGT_L,
            _ => OpCode.JMPGE_L,
        };
        b3Ins.Add(Next(relOp, target: 5000));
        IrBasicBlock bb3 = new(3, b3Ins[0].Offset, b3Ins[^1].Offset, b3Ins);

        off = 4000;
        List<IrInstruction> b4Ins = [];
        EmitBalancedBlock(b4Ins, targetOutDepth: 1);
        b4Ins.Add(Next(OpCode.RET));
        IrBasicBlock bb4 = new(4, b4Ins[0].Offset, b4Ins[^1].Offset, b4Ins);

        off = 5000;
        List<IrInstruction> b5Ins = [];
        EmitBalancedBlock(b5Ins, targetOutDepth: 1);
        b5Ins.Add(Next(OpCode.RET));
        IrBasicBlock bb5 = new(5, b5Ins[0].Offset, b5Ins[^1].Offset, b5Ins);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3, bb4, bb5];
        IrBuilder.WireBlockEdges(blocks);
        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, localCount, 2, 2, true, ContractParameterType.Any, blocks, isExported: true, abiName: "run");
        return new IrModule($"FuzzRandCfg_{seed}", 0, [fn]);
    }

    private static IrModule BuildInterproceduralModule(Random rng, int seed)
    {
        int bias = rng.Next(1, 20);
        IrOpStackEffect.TryEncodePushInteger(bias, out OpCode pBias, out var pBiasOpnd);

        IrBasicBlock leafB = new(0, 2000, 2044,
        [
            new(0, 2000, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(1, 2004, OpCode.LDARG0),
            new(2, 2008, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(3, 2012, OpCode.PUSHT),
            new(4, 2016, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(5, 2020, OpCode.ADD),
            new(6, 2024, OpCode.PUSHDATA1, new byte[] { 2, 0x02, 0x01 }),
            new(7, 2028, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(8, 2032, OpCode.ADD),
            new(9, 2036, pBias, pBiasOpnd),
            new(10, 2040, OpCode.ADD),
            new(11, 2044, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction leafFn = new("PtrTarget", IrFunctionKind.Ordinary, 2000, true, 0, 1, 1, true, ContractParameterType.Integer, [leafB]);

        OpCode cmpOp = (seed / 11 % 4) switch { 0 => OpCode.LT, 1 => OpCode.LE, 2 => OpCode.GT, _ => OpCode.GE };
        OpCode brOp = (seed / 44 % 2) == 0 ? OpCode.JMPIF_L : OpCode.JMPIFNOT_L;
        int mIdx = 0;
        IrBasicBlock mid0 = new(0, 1000, 1024,
        [
            new(mIdx++, 1000, OpCode.INITSLOT, new byte[] { 8, 2 }),
            new(mIdx++, 1004, OpCode.LDARG0),
            new(mIdx++, 1008, OpCode.STLOC, new byte[] { 7 }),
            new(mIdx++, 1012, OpCode.LDLOC, new byte[] { 7 }),
            new(mIdx++, 1016, OpCode.LDARG1),
            new(mIdx++, 1020, cmpOp),
            new(mIdx++, 1024, brOp, branchTargetOffset: 1200),
        ], isEntryBlock: true);

        IrBasicBlock mid1 = new(1, 1100, 1124,
        [
            new(mIdx++, 1100, OpCode.LDLOC, new byte[] { 7 }),
            new(mIdx++, 1108, OpCode.STLOC2),
            new(mIdx++, 1112, OpCode.PUSH3),
            new(mIdx++, 1116, OpCode.LDLOC2),
            new(mIdx++, 1120, OpCode.SUB),
            new(mIdx++, 1124, OpCode.RET),
        ]);

        IrBasicBlock mid2 = new(2, 1200, 1224,
        [
            new(mIdx++, 1200, OpCode.LDARG1),
            new(mIdx++, 1208, OpCode.LDLOC, new byte[] { 7 }),
            new(mIdx++, 1216, OpCode.ADD),
            new(mIdx++, 1224, OpCode.RET),
        ]);
        IrBasicBlock[] midBlocks = [mid0, mid1, mid2];
        IrBuilder.WireBlockEdges(midBlocks);
        IrFunction midFn = new("MidHelper", IrFunctionKind.Ordinary, 1000, true, 8, 2, 2, true, ContractParameterType.Integer, midBlocks);

        int rIdx = 0;
        IrInstruction pushPtr = new(rIdx + 6, 40, OpCode.PUSHA, branchTargetOffset: 2000) { TargetFunction = leafFn };
        IrBasicBlock r0 = new(0, 0, 52,
        [
            new(rIdx++, 0, OpCode.INITSLOT, new byte[] { 2, 2 }),
            new(rIdx++, 4, OpCode.DEPTH),
            new(rIdx++, 8, OpCode.STLOC0),
            new(rIdx++, 12, OpCode.PUSH9),
            new(rIdx++, 16, OpCode.PUSH8),
            new(rIdx++, 20, OpCode.LDARG0),
            pushPtr,
            new(rIdx + 2, 48, OpCode.CALLA, callSignature: new IrCallSignature(1, true)),
            new(rIdx + 3, 52, OpCode.STLOC1),
        ], isEntryBlock: true);
        rIdx += 4;

        IrBasicBlock r1 = new(1, 100, 116,
        [
            new(rIdx++, 100, OpCode.DEPTH),
            new(rIdx++, 108, OpCode.LDLOC0),
            new(rIdx++, 116, OpCode.JMPLE_L, branchTargetOffset: 300),
        ]);
        IrBasicBlock r2 = new(2, 200, 208,
        [
            new(rIdx++, 200, OpCode.DROP),
            new(rIdx++, 208, OpCode.JMP_L, branchTargetOffset: 100),
        ]);

        IrInstruction callMid = new(rIdx + 3, 324, OpCode.CALL_L, branchTargetOffset: 1000, callSignature: new IrCallSignature(2, true))
        {
            TargetFunction = midFn,
        };
        IrBasicBlock r3 = new(3, 300, 332,
        [
            new(rIdx++, 300, OpCode.LDARG1),
            new(rIdx++, 308, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(rIdx++, 316, OpCode.LDLOC1),
            callMid,
            new(rIdx + 2, 332, OpCode.RET),
        ]);

        IrBasicBlock[] rBlocks = [r0, r1, r2, r3];
        IrBuilder.WireBlockEdges(rBlocks);
        IrFunction runFn = new("run", IrFunctionKind.Ordinary, 0, true, 2, 2, 2, true, ContractParameterType.Integer, rBlocks, isExported: true, abiName: "run");
        return new IrModule($"FuzzIpaChain_{seed}", 0, [runFn, midFn, leafFn]);
    }
}
