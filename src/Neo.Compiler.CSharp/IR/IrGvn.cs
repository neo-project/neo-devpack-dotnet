// Copyright (C) 2015-2026 The Neo Project.
//
// IrGvn.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Dominator-tree Global Value Numbering (GVN), single-assignment local/argument copy propagation,
/// single-use temporary stackification (<c>STLOC k; LDLOC k</c> and <c>STLOC k; P; LDLOC k -> P; SWAP</c>),
/// and Loop-Invariant Code Motion (LICM) for <see cref="IrFunction"/> CFGs.
/// </summary>
internal static class IrGvn
{
    private readonly record struct PureAtom(int Tag, int SlotOrKind, BigInteger IntVal)
    {
        public static bool TryFromInstruction(
            IrInstruction ins,
            int[] localWrites,
            int[] argWrites,
            IReadOnlySet<int>? readOnlyStaticSlots,
            out PureAtom atom)
        {
            if (IrOpStackEffect.TryDecodePushInteger(ins.OpCode, ins.Operand.Span, out BigInteger c))
            {
                atom = new PureAtom(1, 0, c);
                return true;
            }
            if (ins.OpCode is OpCode.PUSHT or OpCode.PUSHF)
            {
                atom = new PureAtom(2, ins.OpCode == OpCode.PUSHT ? 1 : 0, BigInteger.Zero);
                return true;
            }
            if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) && !isStore)
            {
                if (kind == IrSlotKind.Argument && slot >= 0 && slot < argWrites.Length && argWrites[slot] == 0)
                {
                    atom = new PureAtom(3, slot, BigInteger.Zero);
                    return true;
                }
                if (kind == IrSlotKind.Local && slot >= 0 && slot < localWrites.Length && localWrites[slot] == 1)
                {
                    atom = new PureAtom(4, slot, BigInteger.Zero);
                    return true;
                }
                if (kind == IrSlotKind.Static && readOnlyStaticSlots is not null && readOnlyStaticSlots.Contains(slot))
                {
                    atom = new PureAtom(5, slot, BigInteger.Zero);
                    return true;
                }
            }
            atom = default;
            return false;
        }
    }

    private readonly record struct PureExprKey(OpCode Op, int Arity, PureAtom A, PureAtom B);

    public static (IrFunction Function, IrOptimizationReport Report) Run(
        IrFunction function,
        IrFunctionDataFlow flow,
        IrDominatorTree domTree,
        IrLoopInfo loopInfo,
        IReadOnlySet<int>? readOnlyStaticSlots = null)
    {
        if (!function.HasInitSlot)
            return (function, default);

        int localCount = Math.Max(0, function.LocalSlotCount);
        int argCount = Math.Max(0, function.ParameterSlotCount);

        int[] localWrites = new int[localCount];
        int[] localReads = new int[localCount];
        int[] argWrites = new int[argCount];
        (int BlockId, int InsIdx)[] localDefPos = new (int, int)[localCount];
        Array.Fill(localDefPos, (-1, -1));

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            for (int i = 0; i < block.Instructions.Count; i++)
            {
                IrInstruction ins = block.Instructions[i];
                if (!IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot))
                    continue;

                if (kind == IrSlotKind.Local && slot >= 0 && slot < localCount)
                {
                    if (isStore)
                    {
                        localWrites[slot]++;
                        localDefPos[slot] = (block.Id, i);
                    }
                    else
                    {
                        localReads[slot]++;
                    }
                }
                else if (kind == IrSlotKind.Argument && isStore && slot >= 0 && slot < argCount)
                {
                    argWrites[slot]++;
                }
            }
        }

        // Track whether the function contains any calls or compound collection mutations (needed to
        // guard mutable Struct deep equality in EQUAL/NOTEQUAL CSE).
        bool hasCollectionMutationOrCall = HasCollectionMutationOrCall(function);

        // 1. Identify single-write copy definitions (LDARG a; STLOC d or LDLOC s; STLOC d) and
        //    single-write pure expression definitions (expr; STLOC k) for dominator-tree propagation.
        Dictionary<int, (IrSlotKind SrcKind, int SrcSlot, int DefBlockId, int DefIdx)> copyDefs = [];
        Dictionary<int, (PureExprKey Key, int DefBlockId, int DefIdx)> exprDefsBySlot = [];

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            if (!domTree.IsReachable(block.Id))
                continue;

            var insList = block.Instructions;
            for (int i = 1; i < insList.Count; i++)
            {
                if (!IrOpStackEffect.TryDecodeSlotAccess(insList[i].OpCode, insList[i].Operand.Span, out var dstKind, out bool dstIsStore, out int dstSlot) ||
                    dstKind != IrSlotKind.Local || !dstIsStore || dstSlot < 0 || dstSlot >= localCount ||
                    localWrites[dstSlot] != 1)
                {
                    continue;
                }

                IrInstruction prev = insList[i - 1];
                if (IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out var srcKind, out bool srcIsStore, out int srcSlot) &&
                    !srcIsStore)
                {
                    if (srcKind == IrSlotKind.Argument && srcSlot >= 0 && srcSlot < argCount && argWrites[srcSlot] == 0)
                    {
                        copyDefs[dstSlot] = (IrSlotKind.Argument, srcSlot, block.Id, i);
                        continue;
                    }
                    if (srcKind == IrSlotKind.Local && srcSlot >= 0 && srcSlot < localCount &&
                        srcSlot != dstSlot && localWrites[srcSlot] == 1 &&
                        StrictlyDominatesPosition(domTree, localDefPos[srcSlot].BlockId, localDefPos[srcSlot].InsIdx, block.Id, i - 1))
                    {
                        copyDefs[dstSlot] = (IrSlotKind.Local, srcSlot, block.Id, i);
                        continue;
                    }
                }

                // Pure immutable-result CONVERT expression: [Atom a, CONVERT Boolean/Integer/ByteString, STLOC dstSlot]
                if (i >= 2 && IsConvertSafeForGvn(prev, flow, hasCollectionMutationOrCall) &&
                    PureAtom.TryFromInstruction(insList[i - 2], localWrites, argWrites, readOnlyStaticSlots, out PureAtom cAtom) &&
                    IsAtomDefinedBefore(domTree, cAtom, localDefPos, block.Id, i - 2))
                {
                    exprDefsBySlot[dstSlot] = (new PureExprKey(OpCode.CONVERT, 1, cAtom, new PureAtom(6, prev.Operand.Span[0], BigInteger.Zero)), block.Id, i);
                    continue;
                }

                // Pure unary expression: [Atom a, UnaryOp, STLOC dstSlot]
                if (i >= 2 && IsGvnPureUnaryOp(prev.OpCode) &&
                    PureAtom.TryFromInstruction(insList[i - 2], localWrites, argWrites, readOnlyStaticSlots, out PureAtom uAtom) &&
                    IsAtomDefinedBefore(domTree, uAtom, localDefPos, block.Id, i - 2) &&
                    (prev.OpCode != OpCode.SIZE || IsSizeGuaranteedInvariant(insList[i - 2], flow, function)))
                {
                    exprDefsBySlot[dstSlot] = (new PureExprKey(prev.OpCode, 1, uAtom, default), block.Id, i);
                    continue;
                }

                // Pure binary expression: [Atom a, Atom b, BinaryOp, STLOC dstSlot]
                if (i >= 3 && IsGvnPureBinaryOp(prev.OpCode) &&
                    (prev.OpCode is not (OpCode.EQUAL or OpCode.NOTEQUAL) || IsEqualitySafeForGvn(prev, flow, hasCollectionMutationOrCall)) &&
                    PureAtom.TryFromInstruction(insList[i - 3], localWrites, argWrites, readOnlyStaticSlots, out PureAtom bAtomA) &&
                    PureAtom.TryFromInstruction(insList[i - 2], localWrites, argWrites, readOnlyStaticSlots, out PureAtom bAtomB) &&
                    IsAtomDefinedBefore(domTree, bAtomA, localDefPos, block.Id, i - 3) &&
                    IsAtomDefinedBefore(domTree, bAtomB, localDefPos, block.Id, i - 2))
                {
                    PureExprKey bKey = CanonicalizeBinaryKey(prev.OpCode, bAtomA, bAtomB);
                    exprDefsBySlot[dstSlot] = (bKey, block.Id, i);
                }
            }
        }

        List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(function);
        Dictionary<int, IrOptimizer.MutableBlock> mutableById = blocks.ToDictionary(static b => b.Id);

        int instructionsEliminated = 0;
        bool rewritten = false;

        // 2. Dominator-tree Copy Propagation + Scoped Pure Expression CSE/GVN.
        if (copyDefs.Count > 0 || exprDefsBySlot.Count > 0)
        {
            Dictionary<PureExprKey, List<(int Slot, int DefBlockId, int DefIdx)>> exprTable = [];
            foreach (var (slot, info) in exprDefsBySlot)
            {
                if (!exprTable.TryGetValue(info.Key, out var list))
                {
                    list = [];
                    exprTable[info.Key] = list;
                }
                list.Add((slot, info.DefBlockId, info.DefIdx));
            }

            foreach (int blockId in domTree.ReversePostOrderBlockIds)
            {
                IrOptimizer.MutableBlock mb = mutableById[blockId];
                List<IrInstruction> src = mb.Instructions;
                List<IrInstruction>? dst = null;

                for (int i = 0; i < src.Count; i++)
                {
                    IrInstruction ins = src[i];

                    // Try 3-instruction binary CSE -> 1-byte/2-byte LDLOC slot.
                    if (exprTable.Count > 0 && i + 2 < src.Count &&
                        IsGvnPureBinaryOp(src[i + 2].OpCode) &&
                        (src[i + 2].OpCode is not (OpCode.EQUAL or OpCode.NOTEQUAL) || IsEqualitySafeForGvn(src[i + 2], flow, hasCollectionMutationOrCall)) &&
                        PureAtom.TryFromInstruction(src[i], localWrites, argWrites, readOnlyStaticSlots, out PureAtom ba) &&
                        PureAtom.TryFromInstruction(src[i + 1], localWrites, argWrites, readOnlyStaticSlots, out PureAtom bb))
                    {
                        PureExprKey key = CanonicalizeBinaryKey(src[i + 2].OpCode, ba, bb);
                        IrSequenceCost exprCost = IrOpCodeCostModel.GetInstructionCost(src[i]) +
                            IrOpCodeCostModel.GetInstructionCost(src[i + 1]) +
                            IrOpCodeCostModel.GetInstructionCost(src[i + 2]);
                        if (TryFindDominatingSlot(domTree, exprTable, key, blockId, i, exprCost, out int hitSlot))
                        {
                            dst ??= CopyPrefix(src, i);
                            (OpCode ldOp, ReadOnlyMemory<byte> ldOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: false, (byte)hitSlot);
                            dst.Add(src[i].CloneWith(opCode: ldOp, operand: ldOpnd));
                            instructionsEliminated += 2;
                            rewritten = true;
                            i += 2;
                            continue;
                        }
                    }

                    // Try 2-instruction immutable-result CONVERT CSE -> 1-byte LDLOC slot (8,194 -> 2 datoshi).
                    if (exprTable.Count > 0 && i + 1 < src.Count &&
                        IsConvertSafeForGvn(src[i + 1], flow, hasCollectionMutationOrCall) &&
                        PureAtom.TryFromInstruction(src[i], localWrites, argWrites, readOnlyStaticSlots, out PureAtom ca))
                    {
                        PureExprKey key = new(OpCode.CONVERT, 1, ca, new PureAtom(6, src[i + 1].Operand.Span[0], BigInteger.Zero));
                        IrSequenceCost exprCost = IrOpCodeCostModel.GetInstructionCost(src[i]) +
                            IrOpCodeCostModel.GetInstructionCost(src[i + 1]);
                        if (TryFindDominatingSlot(domTree, exprTable, key, blockId, i, exprCost, out int hitSlot))
                        {
                            dst ??= CopyPrefix(src, i);
                            (OpCode ldOp, ReadOnlyMemory<byte> ldOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: false, (byte)hitSlot);
                            dst.Add(src[i].CloneWith(opCode: ldOp, operand: ldOpnd));
                            instructionsEliminated += 1;
                            rewritten = true;
                            i += 1;
                            continue;
                        }
                    }

                    // Try 2-instruction unary CSE -> 1-byte LDLOC slot.
                    if (exprTable.Count > 0 && i + 1 < src.Count &&
                        IsGvnPureUnaryOp(src[i + 1].OpCode) &&
                        PureAtom.TryFromInstruction(src[i], localWrites, argWrites, readOnlyStaticSlots, out PureAtom ua))
                    {
                        PureExprKey key = new(src[i + 1].OpCode, 1, ua, default);
                        IrSequenceCost exprCost = IrOpCodeCostModel.GetInstructionCost(src[i]) +
                            IrOpCodeCostModel.GetInstructionCost(src[i + 1]);
                        if (TryFindDominatingSlot(domTree, exprTable, key, blockId, i, exprCost, out int hitSlot))
                        {
                            dst ??= CopyPrefix(src, i);
                            (OpCode ldOp, ReadOnlyMemory<byte> ldOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: false, (byte)hitSlot);
                            dst.Add(src[i].CloneWith(opCode: ldOp, operand: ldOpnd));
                            instructionsEliminated += 1;
                            rewritten = true;
                            i += 1;
                            continue;
                        }
                    }

                    // Try dominated copy propagation: LDLOC d -> LDARG a / LDLOC s.
                    if (copyDefs.Count > 0 &&
                        IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var rKind, out bool rIsStore, out int rSlot) &&
                        rKind == IrSlotKind.Local && !rIsStore &&
                        copyDefs.TryGetValue(rSlot, out var copy) &&
                        StrictlyDominatesPosition(domTree, copy.DefBlockId, copy.DefIdx, blockId, i))
                    {
                        // Follow transitive chains (d -> s1 -> arg0) up to 4 hops.
                        IrSlotKind finalKind = copy.SrcKind;
                        int finalSlot = copy.SrcSlot;
                        int curDefBlock = copy.DefBlockId;
                        int curDefIdx = copy.DefIdx;
                        for (int hop = 0; hop < 4 && finalKind == IrSlotKind.Local; hop++)
                        {
                            if (!copyDefs.TryGetValue(finalSlot, out var nextCopy) ||
                                !StrictlyDominatesPosition(domTree, nextCopy.DefBlockId, nextCopy.DefIdx, curDefBlock, curDefIdx))
                            {
                                break;
                            }
                            finalKind = nextCopy.SrcKind;
                            finalSlot = nextCopy.SrcSlot;
                            curDefBlock = nextCopy.DefBlockId;
                            curDefIdx = nextCopy.DefIdx;
                        }

                        (OpCode repOp, ReadOnlyMemory<byte> repOpnd) = IrOpStackEffect.EncodeSlotAccess(finalKind, isStore: false, (byte)finalSlot);
                        if (1 + repOpnd.Length <= 1 + ins.Operand.Length)
                        {
                            dst ??= CopyPrefix(src, i);
                            dst.Add(ins.CloneWith(opCode: repOp, operand: repOpnd));
                            rewritten = true;
                            continue;
                        }
                    }

                    dst?.Add(ins);
                }

                if (dst is not null)
                    mb.Instructions = dst;
            }
        }

        // 3. Single-def single-use temporary stackification (only when copy/CSE didn't invalidate read/write counts).
        if (!rewritten)
        {
            foreach (IrOptimizer.MutableBlock mb in blocks)
            {
                List<IrInstruction> src = mb.Instructions;
                List<IrInstruction>? dst = null;

                for (int i = 0; i < src.Count; i++)
                {
                    if (IrOpStackEffect.TryDecodeSlotAccess(src[i].OpCode, src[i].Operand.Span, out var k1, out bool s1, out int slot1) &&
                        k1 == IrSlotKind.Local && s1 && slot1 >= 0 && slot1 < localCount &&
                        localWrites[slot1] == 1 && localReads[slot1] == 1)
                    {
                        // Pattern 1: STLOC k; LDLOC k (sole write & sole read) -> delete both!
                        if (i + 1 < src.Count &&
                            IrOpStackEffect.TryDecodeSlotAccess(src[i + 1].OpCode, src[i + 1].Operand.Span, out var k2, out bool s2, out int slot2) &&
                            k2 == IrSlotKind.Local && !s2 && slot2 == slot1)
                        {
                            dst ??= CopyPrefix(src, i);
                            instructionsEliminated += 2;
                            rewritten = true;
                            i += 1;
                            continue;
                        }

                        // Pattern 2: STLOC k; <pure push P>; LDLOC k (sole write & sole read) -> <P>; SWAP!
                        if (i + 2 < src.Count &&
                            IsStackifiablePurePush(src[i + 1], slot1) &&
                            IrOpStackEffect.TryDecodeSlotAccess(src[i + 2].OpCode, src[i + 2].Operand.Span, out var k3, out bool s3, out int slot3) &&
                            k3 == IrSlotKind.Local && !s3 && slot3 == slot1)
                        {
                            dst ??= CopyPrefix(src, i);
                            dst.Add(src[i + 1]);
                            dst.Add(new IrInstruction(0, src[i + 2].Offset, OpCode.SWAP) { SourceLocation = src[i + 2].SourceLocation });
                            instructionsEliminated += 1;
                            rewritten = true;
                            i += 2;
                            continue;
                        }
                    }

                    dst?.Add(src[i]);
                }

                if (dst is not null)
                {
                    if (dst.Count == 0)
                        dst.Add(new IrInstruction(0, src[0].Offset, OpCode.NOP) { SourceLocation = src[0].SourceLocation });
                    mb.Instructions = dst;
                }
            }
        }

        // 4. Loop-Invariant Code Motion (LICM): hoist invariant `LDLOC/LDARG s; SIZE` from loop headers
        //    into the loop's single external preheader when a compact 1-byte local slot (< 7) is available.
        int newLocalCount = localCount;
        if (!rewritten && loopInfo.Loops.Count > 0 && localCount < 7)
        {
            bool hoisted = IrLicm.TryHoistInvariantSizes(
                function,
                flow,
                loopInfo,
                blocks,
                mutableById,
                ref newLocalCount,
                ref instructionsEliminated);
            if (hoisted)
                rewritten = true;
        }

        if (!rewritten)
            return (function, default);

        if (newLocalCount != localCount)
        {
            foreach (IrOptimizer.MutableBlock mb in blocks)
            {
                for (int i = 0; i < mb.Instructions.Count; i++)
                {
                    if (mb.Instructions[i].OpCode == OpCode.INITSLOT)
                    {
                        mb.Instructions[i] = mb.Instructions[i].CloneWith(
                            operand: new byte[] { (byte)newLocalCount, (byte)function.ParameterSlotCount });
                        break;
                    }
                }
            }
        }

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0,
            InstructionsRewritten: rewritten && instructionsEliminated == 0 ? 1 : 0);

        return (IrOptimizer.RebuildFunction(function, blocks, function.HasInitSlot, newLocalCount, function.Locals), report);
    }

    private static bool IsGvnImmutableConvert(IrInstruction ins)
        => ins.OpCode == OpCode.CONVERT &&
           ins.Operand.Length == 1 &&
           (Neo.VM.Types.StackItemType)ins.Operand.Span[0] is
               Neo.VM.Types.StackItemType.Boolean or
               Neo.VM.Types.StackItemType.Integer or
               Neo.VM.Types.StackItemType.ByteString;

    private static bool IsConvertSafeForGvn(IrInstruction convertIns, IrFunctionDataFlow flow, bool hasCollectionMutationOrCall)
    {
        if (!IsGvnImmutableConvert(convertIns))
            return false;
        if (!hasCollectionMutationOrCall)
            return true;

        // Buffer.ConvertTo(ByteString) snapshots mutable bytes at execution time, so only
        // proven immutable primitive inputs may be CSE'd when mutations or calls are present.
        return flow.GetConsumedValues(convertIns) is [{ Kind: IrValueKind.Boolean or IrValueKind.Integer or IrValueKind.ByteString or IrValueKind.Null }];
    }

    private static bool IsGvnPureUnaryOp(OpCode op) => op is
        OpCode.SIZE or OpCode.ISNULL or OpCode.NOT or OpCode.NZ or
        OpCode.INC or OpCode.DEC or OpCode.NEGATE or OpCode.ABS or OpCode.SIGN or OpCode.INVERT or OpCode.SQRT;

    private static bool IsGvnPureBinaryOp(OpCode op) => op is
        OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD or
        OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.MIN or OpCode.MAX or
        OpCode.SHL or OpCode.SHR or
        OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL or
        OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE;

    // EQUAL and NOTEQUAL dispatch x1.Equals(x2, Limits) on the left operand and are not
    // fault-commutative when one operand can exceed MaxComparableSize.
    private static bool IsCommutativeBinaryOp(OpCode op) => op is
        OpCode.ADD or OpCode.MUL or OpCode.AND or OpCode.OR or OpCode.XOR or
        OpCode.MIN or OpCode.MAX or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL;

    private static PureExprKey CanonicalizeBinaryKey(OpCode op, PureAtom a, PureAtom b)
    {
        if (IsCommutativeBinaryOp(op) && CompareAtoms(a, b) > 0)
            return new PureExprKey(op, 2, b, a);
        return new PureExprKey(op, 2, a, b);
    }

    private static int CompareAtoms(PureAtom x, PureAtom y)
    {
        int c = x.Tag.CompareTo(y.Tag);
        if (c != 0) return c;
        c = x.SlotOrKind.CompareTo(y.SlotOrKind);
        if (c != 0) return c;
        return x.IntVal.CompareTo(y.IntVal);
    }

    private static bool HasCollectionMutationOrCall(IrFunction function)
    {
        foreach (IrBasicBlock b in function.BasicBlocks)
        {
            foreach (IrInstruction ins in b.Instructions)
            {
                if (ins.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL or
                    OpCode.SETITEM or OpCode.MEMCPY or OpCode.APPEND or OpCode.REMOVE or OpCode.CLEARITEMS or OpCode.POPITEM or OpCode.REVERSEITEMS)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsEqualitySafeForGvn(IrInstruction eqIns, IrFunctionDataFlow flow, bool hasCollectionMutationOrCall)
    {
        if (!hasCollectionMutationOrCall)
            return true;

        // On NeoVM, Struct.Equals performs deep structural comparison over mutable elements.
        // EQUAL/NOTEQUAL is mutation-invariant whenever at least one operand is statically proven non-Struct.
        var consumed = flow.GetConsumedValues(eqIns);
        if (consumed.Count != 2)
            return false;

        return (consumed[0].Kind is not (IrValueKind.Unknown or IrValueKind.Struct)) ||
               (consumed[1].Kind is not (IrValueKind.Unknown or IrValueKind.Struct));
    }

    private static bool IsSizeGuaranteedInvariant(IrInstruction producer, IrFunctionDataFlow flow, IrFunction function)
    {
        IrValueKind producedKind = flow.GetProducedValues(producer) is [{ Kind: var k }]
            ? k
            : IrValueKind.Unknown;

        if (producedKind is IrValueKind.Integer or IrValueKind.ByteString)
            return true;

        bool setItemCanResize = producedKind is not (IrValueKind.Buffer or IrValueKind.Array or IrValueKind.Struct);

        // For mutable compound types (Array/Struct/Map/Buffer/Unknown), SIZE is only invariant across blocks
        // if the function performs no resizing collection mutations or calls.
        foreach (IrBasicBlock b in function.BasicBlocks)
        {
            foreach (IrInstruction ins in b.Instructions)
            {
                if (ins.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL or
                    OpCode.APPEND or OpCode.REMOVE or OpCode.CLEARITEMS or OpCode.POPITEM ||
                    (setItemCanResize && ins.OpCode == OpCode.SETITEM))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool IsAtomDefinedBefore(
        IrDominatorTree domTree,
        PureAtom atom,
        (int BlockId, int InsIdx)[] localDefPos,
        int useBlockId,
        int useInsIdx)
    {
        if (atom.Tag != 4)
            return true;
        var (defB, defI) = localDefPos[atom.SlotOrKind];
        return defB >= 0 && StrictlyDominatesPosition(domTree, defB, defI, useBlockId, useInsIdx);
    }

    private static bool StrictlyDominatesPosition(
        IrDominatorTree domTree,
        int defBlockId,
        int defInsIdx,
        int useBlockId,
        int useInsIdx)
    {
        if (defBlockId == useBlockId)
            return defInsIdx < useInsIdx;
        return domTree.StrictlyDominates(defBlockId, useBlockId);
    }

    private static bool TryFindDominatingSlot(
        IrDominatorTree domTree,
        Dictionary<PureExprKey, List<(int Slot, int DefBlockId, int DefIdx)>> exprTable,
        PureExprKey key,
        int useBlockId,
        int useInsIdx,
        IrSequenceCost exprCost,
        out int bestSlot)
    {
        bestSlot = -1;
        if (!exprTable.TryGetValue(key, out var candidates))
            return false;

        IrSequenceCost bestCost = exprCost;
        foreach (var (slot, defB, defI) in candidates)
        {
            if (!StrictlyDominatesPosition(domTree, defB, defI, useBlockId, useInsIdx))
                continue;
            (OpCode ldOp, ReadOnlyMemory<byte> ldOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: false, (byte)slot);
            IrSequenceCost ldCost = IrOpCodeCostModel.GetInstructionCost(ldOp, ldOpnd.Span);
            if (ldCost.IsStrictlyCheaperThan(bestCost))
            {
                bestCost = ldCost;
                bestSlot = slot;
            }
        }
        return bestSlot >= 0;
    }

    private static bool IsStackifiablePurePush(IrInstruction ins, int forbiddenLocalSlot)
    {
        if (ins.OpCode == OpCode.DEPTH || !IrOpStackEffect.IsPureSinglePushProducer(ins.OpCode))
            return false;
        if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
            kind == IrSlotKind.Local && !isStore && slot == forbiddenLocalSlot)
        {
            return false;
        }
        return true;
    }

    internal static int InstructionByteSize(IrInstruction ins) => 1 + ins.Operand.Length;

    private static List<IrInstruction> CopyPrefix(List<IrInstruction> src, int count)
    {
        List<IrInstruction> list = new(src.Count);
        for (int k = 0; k < count; k++)
            list.Add(src[k]);
        return list;
    }
}
