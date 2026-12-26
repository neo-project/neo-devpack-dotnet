// Copyright (C) 2015-2026 The Neo Project.
//
// IrPriceGuidedRewriter.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Cost-model-driven rewriter that consults <see cref="IrOpCodeCostModel"/> to replace expensive
/// NeoVM instruction sequences with strictly cheaper, semantically equivalent sequences across
/// both pre-Huyao and Huyao pricing eras while preserving types, nullability, and fault behavior.
/// </summary>
internal static partial class IrPriceGuidedRewriter
{
    public static (IrFunction Function, IrOptimizationReport Report) RewriteCheapest(
        IrFunction function,
        Func<IrFunction, IrFunctionDataFlow> getFlow)
    {
        IrFunctionDataFlow flow = getFlow(function);
        List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(function);

        Dictionary<int, IrInstruction> defByIndex = [];
        Dictionary<int, HashSet<IrInstruction>> origBlockSets = new(function.BasicBlocks.Count);
        int localCount = function.HasInitSlot ? Math.Max(0, function.LocalSlotCount) : 0;
        int[] localWrites = localCount > 0 ? new int[localCount] : [];
        List<(int BlockId, IrInstruction LoadIns)>[] localReadsBySlot = localCount > 0
            ? new List<(int BlockId, IrInstruction LoadIns)>[localCount]
            : [];
        for (int s = 0; s < localReadsBySlot.Length; s++)
            localReadsBySlot[s] = [];

        foreach (IrBasicBlock origBlock in function.BasicBlocks)
        {
            HashSet<IrInstruction> blockSet = new(origBlock.Instructions, ReferenceEqualityComparer.Instance);
            origBlockSets[origBlock.Id] = blockSet;
            foreach (IrInstruction origIns in origBlock.Instructions)
            {
                defByIndex[origIns.Index] = origIns;
                if (localCount > 0 &&
                    IrOpStackEffect.TryDecodeSlotAccess(origIns.OpCode, origIns.Operand.Span, out var sk, out bool isSt, out int slot) &&
                    sk == IrSlotKind.Local && slot >= 0 && slot < localCount)
                {
                    if (isSt)
                        localWrites[slot]++;
                    else
                        localReadsBySlot[slot].Add((origBlock.Id, origIns));
                }
            }
        }

        int instructionsEliminated = 0;
        int instructionsRewritten = 0;
        int conversionsRemoved = 0;
        bool changed = false;
        HashSet<int> elidedConvertValueIds = [];

        foreach (IrOptimizer.MutableBlock block in blocks)
        {
            List<IrInstruction> src = block.Instructions;
            List<IrInstruction> dst = new(src.Count);

            for (int i = 0; i < src.Count; i++)
            {
                IrInstruction ins = src[i];
                OpCode op = ins.OpCode;

                // 1. CONVERT elimination and cheapest realizations.
                if (op == OpCode.CONVERT &&
                    ins.Operand.Length == 1 &&
                    TryRewriteConvert(
                        i,
                        src,
                        block,
                        ins,
                        dst,
                        flow,
                        defByIndex,
                        origBlockSets,
                        localWrites,
                        localReadsBySlot,
                        elidedConvertValueIds,
                        ref conversionsRemoved,
                        ref instructionsEliminated,
                        ref instructionsRewritten))
                {
                    changed = true;
                    continue;
                }

                // 2. EQUAL / NOTEQUAL cheapest realizations.
                if (op is OpCode.EQUAL or OpCode.NOTEQUAL &&
                    TryRewriteEquality(ins, dst, flow, elidedConvertValueIds, ref instructionsEliminated, ref instructionsRewritten))
                {
                    changed = true;
                    continue;
                }

                // 3. POW and power-of-2 MUL/DIV/MOD -> SHL/SHR/AND.
                if (op is OpCode.POW or OpCode.MUL or OpCode.DIV or OpCode.MOD &&
                    TryRewriteArithmetic(ins, dst, flow, elidedConvertValueIds, ref instructionsEliminated, ref instructionsRewritten))
                {
                    changed = true;
                    continue;
                }

                // 4. Dynamic stack opcodes, typed empty array, and non-minimal PUSHDATA / PUSHINT.
                if (TryRewriteStackAndPushes(block, ins, dst, flow, ref instructionsEliminated, ref instructionsRewritten))
                {
                    changed = true;
                    continue;
                }

                dst.Add(ins);
            }

            if (dst.Count == 0)
            {
                dst.Add(new IrInstruction(0, src[0].Offset, OpCode.NOP) { SourceLocation = src[0].LocationOrNull() });
                if (instructionsEliminated > 0)
                    instructionsEliminated--;
            }

            block.Instructions = dst;
        }

        if (!changed)
            return (function, default);

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: conversionsRemoved,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0,
            InstructionsRewritten: instructionsRewritten);

        return (IrOptimizer.RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    private static bool TryRewriteEquality(
        IrInstruction ins,
        List<IrInstruction> dst,
        IrFunctionDataFlow flow,
        HashSet<int> elidedConvertValueIds,
        ref int instructionsEliminated,
        ref int instructionsRewritten)
    {
        if (ConsumesElidedConvert(ins, flow, elidedConvertValueIds))
            return false;

        OpCode op = ins.OpCode;
        var consumed = flow.GetConsumedValues(ins);
        if (consumed.Count != 2)
            return false;

        IrSequenceCost eqCost = IrOpCodeCostModel.GetInstructionCost(ins);

        // Boolean literal equality: [boolVal, PUSHT/PUSHF, EQUAL/NOTEQUAL] -> boolVal or NOT.
        if (dst.Count >= 1 &&
            dst[^1].OpCode is OpCode.PUSHT or OpCode.PUSHF &&
            consumed[0].Kind == IrValueKind.Boolean)
        {
            bool keepIdentity = (dst[^1].OpCode == OpCode.PUSHT) == (op == OpCode.EQUAL);
            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(dst[^1]) + eqCost;
            if (keepIdentity)
            {
                if (IrSequenceCost.Zero.IsStrictlyCheaperThan(curCost))
                {
                    dst.RemoveAt(dst.Count - 1);
                    instructionsEliminated += 2;
                    return true;
                }
            }
            else if (IrOpCodeCostModel.GetInstructionCost(OpCode.NOT).IsStrictlyCheaperThan(curCost))
            {
                dst[^1] = ins.CloneWith(opCode: OpCode.NOT, operand: ReadOnlyMemory<byte>.Empty);
                instructionsEliminated++;
                return true;
            }
        }

        // Leading Boolean literal equality: [PUSHT/PUSHF, pureBoolVal, EQUAL/NOTEQUAL].
        if (dst.Count >= 2 &&
            dst[^2].OpCode is OpCode.PUSHT or OpCode.PUSHF &&
            IrPeepholeOptimizer.IsReorderablePurePush(dst[^1].OpCode) &&
            consumed[1].Kind == IrValueKind.Boolean)
        {
            bool keepIdentity = (dst[^2].OpCode == OpCode.PUSHT) == (op == OpCode.EQUAL);
            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(dst[^2]) + eqCost;
            if (keepIdentity)
            {
                if (IrSequenceCost.Zero.IsStrictlyCheaperThan(curCost))
                {
                    dst.RemoveAt(dst.Count - 2);
                    instructionsEliminated += 2;
                    return true;
                }
            }
            else if (IrOpCodeCostModel.GetInstructionCost(OpCode.NOT).IsStrictlyCheaperThan(curCost))
            {
                dst.RemoveAt(dst.Count - 2);
                dst.Add(ins.CloneWith(opCode: OpCode.NOT, operand: ReadOnlyMemory<byte>.Empty));
                instructionsEliminated++;
                return true;
            }
        }

        // Left PUSHNULL equality: Null.Equals(x, limits) never checks MaxComparableSize and never faults.
        if (dst.Count >= 2 &&
            dst[^2].OpCode == OpCode.PUSHNULL &&
            IrPeepholeOptimizer.IsReorderablePurePush(dst[^1].OpCode))
        {
            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(dst[^2]) + eqCost;
            IrSequenceCost candCost = op == OpCode.EQUAL
                ? IrOpCodeCostModel.GetInstructionCost(OpCode.ISNULL)
                : IrOpCodeCostModel.GetInstructionCost(OpCode.ISNULL) + IrOpCodeCostModel.GetInstructionCost(OpCode.NOT);
            if (candCost.IsStrictlyCheaperThan(curCost))
            {
                dst.RemoveAt(dst.Count - 2);
                dst.Add(ins.CloneWith(opCode: OpCode.ISNULL, operand: ReadOnlyMemory<byte>.Empty));
                if (op == OpCode.NOTEQUAL)
                {
                    dst.Add(ins.CloneWith(opCode: OpCode.NOT, operand: ReadOnlyMemory<byte>.Empty));
                    instructionsRewritten++;
                }
                else
                {
                    instructionsEliminated++;
                }
                return true;
            }
        }

        return false;
    }

    private static bool TryRewriteArithmetic(
        IrInstruction ins,
        List<IrInstruction> dst,
        IrFunctionDataFlow flow,
        HashSet<int> elidedConvertValueIds,
        ref int instructionsEliminated,
        ref int instructionsRewritten)
    {
        if (ConsumesElidedConvert(ins, flow, elidedConvertValueIds))
            return false;

        if (dst.Count < 1 || !IrOpStackEffect.TryDecodePushInteger(dst[^1].OpCode, dst[^1].Operand.Span, out BigInteger rhsConst))
            return false;

        OpCode op = ins.OpCode;
        IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(dst[^1]) + IrOpCodeCostModel.GetInstructionCost(ins);

        if (flow.GetConsumedValues(ins) is not [var lhsVal, _] || lhsVal.Kind != IrValueKind.Integer)
            return false;

        // POW cheapest realizations for exponents 0, 1, 2.
        if (op == OpCode.POW)
        {
            if (rhsConst.IsZero)
            {
                if (dst.Count >= 2 && CanDropPureProducer(dst[^2].OpCode))
                {
                    IrSequenceCost curWithLeft = IrOpCodeCostModel.GetInstructionCost(dst[^2]) + curCost;
                    if (IrOpCodeCostModel.GetInstructionCost(OpCode.PUSH1).IsStrictlyCheaperThan(curWithLeft))
                    {
                        dst.RemoveAt(dst.Count - 1);
                        dst[^1] = ins.CloneWith(opCode: OpCode.PUSH1, operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated += 2;
                        return true;
                    }
                }
                else
                {
                    IrSequenceCost candCost = IrOpCodeCostModel.GetInstructionCost(OpCode.DROP) + IrOpCodeCostModel.GetInstructionCost(OpCode.PUSH1);
                    if (candCost.IsStrictlyCheaperThan(curCost))
                    {
                        dst[^1] = ins.CloneWith(opCode: OpCode.DROP, operand: ReadOnlyMemory<byte>.Empty);
                        dst.Add(ins.CloneWith(opCode: OpCode.PUSH1, operand: ReadOnlyMemory<byte>.Empty));
                        instructionsRewritten++;
                        return true;
                    }
                }
            }
            else if (rhsConst == BigInteger.One)
            {
                if (IrSequenceCost.Zero.IsStrictlyCheaperThan(curCost))
                {
                    dst.RemoveAt(dst.Count - 1);
                    instructionsEliminated += 2;
                    return true;
                }
            }
            else if (rhsConst == 2)
            {
                IrSequenceCost candCost = IrOpCodeCostModel.GetInstructionCost(OpCode.DUP) + IrOpCodeCostModel.GetInstructionCost(OpCode.MUL);
                if (candCost.IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = ins.CloneWith(opCode: OpCode.DUP, operand: ReadOnlyMemory<byte>.Empty);
                    dst.Add(ins.CloneWith(opCode: OpCode.MUL, operand: ReadOnlyMemory<byte>.Empty));
                    instructionsRewritten++;
                    return true;
                }
            }
            return false;
        }

        // Power-of-2 MUL/DIV/MOD -> SHL/SHR/AND under dual-era Pareto cost checks.
        if (rhsConst > BigInteger.One && (rhsConst & (rhsConst - BigInteger.One)).IsZero)
        {
            long bitLen = rhsConst.GetBitLength();
            if (bitLen is < 2 or > 255)
                return false;
            int shift = (int)bitLen - 1;

            if (op == OpCode.MUL &&
                IrOpStackEffect.TryEncodePushInteger(shift, out OpCode shlPush, out ReadOnlyMemory<byte> shlOpnd))
            {
                IrSequenceCost candCost = IrOpCodeCostModel.GetInstructionCost(shlPush, shlOpnd.Span) + IrOpCodeCostModel.GetInstructionCost(OpCode.SHL);
                if (candCost.IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: shlPush, operand: shlOpnd);
                    dst.Add(ins.CloneWith(opCode: OpCode.SHL, operand: ReadOnlyMemory<byte>.Empty));
                    instructionsRewritten++;
                    return true;
                }
            }
            else if (op == OpCode.DIV &&
                lhsVal.EffectiveIntRange is { Min: var divMin } && divMin >= BigInteger.Zero &&
                IrOpStackEffect.TryEncodePushInteger(shift, out OpCode shrPush, out ReadOnlyMemory<byte> shrOpnd))
            {
                IrSequenceCost candCost = IrOpCodeCostModel.GetInstructionCost(shrPush, shrOpnd.Span) + IrOpCodeCostModel.GetInstructionCost(OpCode.SHR);
                if (candCost.IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: shrPush, operand: shrOpnd);
                    dst.Add(ins.CloneWith(opCode: OpCode.SHR, operand: ReadOnlyMemory<byte>.Empty));
                    instructionsRewritten++;
                    return true;
                }
            }
            else if (op == OpCode.MOD &&
                lhsVal.EffectiveIntRange is { Min: var modMin } && modMin >= BigInteger.Zero &&
                IrOpStackEffect.TryEncodePushInteger(rhsConst - BigInteger.One, out OpCode maskPush, out ReadOnlyMemory<byte> maskOpnd))
            {
                IrSequenceCost candCost = IrOpCodeCostModel.GetInstructionCost(maskPush, maskOpnd.Span) + IrOpCodeCostModel.GetInstructionCost(OpCode.AND);
                if (candCost.IsStrictlyCheaperThan(curCost))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: maskPush, operand: maskOpnd);
                    dst.Add(ins.CloneWith(opCode: OpCode.AND, operand: ReadOnlyMemory<byte>.Empty));
                    instructionsRewritten++;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryRewriteStackAndPushes(
        IrOptimizer.MutableBlock block,
        IrInstruction ins,
        List<IrInstruction> dst,
        IrFunctionDataFlow flow,
        ref int instructionsEliminated,
        ref int instructionsRewritten)
    {
        OpCode op = ins.OpCode;

        // Constant-index ROLL / XDROP / REVERSEN / PICK -> cheaper fixed stack opcodes.
        if (op is OpCode.ROLL or OpCode.XDROP or OpCode.REVERSEN or OpCode.PICK &&
            dst.Count >= 1 &&
            IrOpStackEffect.TryDecodePushInteger(dst[^1].OpCode, dst[^1].Operand.Span, out BigInteger stackIdx))
        {
            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(dst[^1]) + IrOpCodeCostModel.GetInstructionCost(ins);
            bool hasDepthAtLeastOne = HasProvenStackDepthBeforeLast(block, dst, flow, minDepth: 1);

            OpCode? replacement = op switch
            {
                OpCode.ROLL when stackIdx == 1 => OpCode.SWAP,
                OpCode.ROLL when stackIdx == 2 => OpCode.ROT,
                OpCode.XDROP when stackIdx.IsZero => OpCode.DROP,
                OpCode.XDROP when stackIdx == 1 => OpCode.NIP,
                OpCode.REVERSEN when stackIdx == 2 => OpCode.SWAP,
                OpCode.REVERSEN when stackIdx == 3 => OpCode.REVERSE3,
                OpCode.REVERSEN when stackIdx == 4 => OpCode.REVERSE4,
                OpCode.PICK when stackIdx.IsZero => OpCode.DUP,
                OpCode.PICK when stackIdx == 1 => OpCode.OVER,
                _ => null,
            };

            if (replacement is OpCode repOp &&
                IrOpCodeCostModel.GetInstructionCost(repOp).IsStrictlyCheaperThan(curCost))
            {
                dst[^1] = ins.CloneWith(opCode: repOp, operand: ReadOnlyMemory<byte>.Empty);
                instructionsEliminated++;
                return true;
            }

            bool isNoOp = (op == OpCode.ROLL && stackIdx.IsZero && hasDepthAtLeastOne) ||
                          (op == OpCode.REVERSEN && stackIdx.IsZero) ||
                          (op == OpCode.REVERSEN && stackIdx == 1 && hasDepthAtLeastOne);
            if (isNoOp && IrSequenceCost.Zero.IsStrictlyCheaperThan(curCost))
            {
                dst.RemoveAt(dst.Count - 1);
                instructionsEliminated += 2;
                return true;
            }
        }

        // PUSH0; NEWARRAY_T <validType> -> NEWARRAY0.
        if (op == OpCode.NEWARRAY_T &&
            ins.Operand.Length == 1 &&
            Enum.IsDefined(typeof(StackItemType), (StackItemType)ins.Operand.Span[0]) &&
            dst.Count >= 1 &&
            IrOpStackEffect.TryDecodePushInteger(dst[^1].OpCode, dst[^1].Operand.Span, out BigInteger arrLen) &&
            arrLen.IsZero)
        {
            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(dst[^1]) + IrOpCodeCostModel.GetInstructionCost(ins);
            if (IrOpCodeCostModel.GetInstructionCost(OpCode.NEWARRAY0).IsStrictlyCheaperThan(curCost))
            {
                dst[^1] = ins.CloneWith(opCode: OpCode.NEWARRAY0, operand: ReadOnlyMemory<byte>.Empty);
                instructionsEliminated++;
                return true;
            }
        }

        // Minimal PUSHDATA encoding: PUSHDATA4 -> PUSHDATA2 -> PUSHDATA1.
        if (op is OpCode.PUSHDATA2 or OpCode.PUSHDATA4 &&
            IrOpStackEffect.TryDecodePushData(op, ins.Operand, out ReadOnlyMemory<byte> payload))
        {
            OpCode minPdOp;
            byte[] minPdOperand;
            if (payload.Length <= byte.MaxValue)
            {
                minPdOp = OpCode.PUSHDATA1;
                minPdOperand = new byte[1 + payload.Length];
                minPdOperand[0] = (byte)payload.Length;
                payload.Span.CopyTo(minPdOperand.AsSpan(1));
            }
            else if (op == OpCode.PUSHDATA4 && payload.Length <= ushort.MaxValue)
            {
                minPdOp = OpCode.PUSHDATA2;
                minPdOperand = new byte[2 + payload.Length];
                minPdOperand[0] = (byte)(payload.Length & 0xFF);
                minPdOperand[1] = (byte)((payload.Length >> 8) & 0xFF);
                payload.Span.CopyTo(minPdOperand.AsSpan(2));
            }
            else
            {
                return false;
            }

            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(ins);
            IrSequenceCost candCost = IrOpCodeCostModel.GetInstructionCost(minPdOp, minPdOperand);
            if (candCost.IsStrictlyCheaperThan(curCost))
            {
                dst.Add(ins.CloneWith(opCode: minPdOp, operand: minPdOperand));
                instructionsRewritten++;
                return true;
            }
        }

        // Minimal PUSHINT encoding: wider PUSHINT* -> smallest PUSH*.
        if (op is >= OpCode.PUSHINT8 and <= OpCode.PUSHINT256 &&
            IrOpStackEffect.TryDecodePushInteger(op, ins.Operand.Span, out BigInteger pushedInt) &&
            IrOpStackEffect.TryEncodePushInteger(pushedInt, out OpCode minPushOp, out ReadOnlyMemory<byte> minPushOpnd))
        {
            IrSequenceCost curCost = IrOpCodeCostModel.GetInstructionCost(ins);
            IrSequenceCost candCost = IrOpCodeCostModel.GetInstructionCost(minPushOp, minPushOpnd.Span);
            if (candCost.IsStrictlyCheaperThan(curCost))
            {
                dst.Add(ins.CloneWith(opCode: minPushOp, operand: minPushOpnd));
                instructionsRewritten++;
                return true;
            }
        }

        return false;
    }

    private static bool CanDropPureProducer(OpCode opCode)
        => opCode is OpCode.DUP or OpCode.OVER || IrOpStackEffect.IsPureSinglePushProducer(opCode);

    private static bool HasProvenStackDepthBeforeLast(
        IrOptimizer.MutableBlock block,
        List<IrInstruction> dst,
        IrFunctionDataFlow flow,
        int minDepth)
    {
        if (flow.GetBlockEntryStackDepth(block.Id) is not int depth)
            return false;

        for (int i = 0; i < dst.Count - 1; i++)
        {
            IrInstruction cur = dst[i];
            if (cur.OpCode is OpCode.INITSLOT or OpCode.CLEAR)
            {
                depth = 0;
                continue;
            }
            if (cur.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLT or OpCode.SYSCALL or OpCode.CALLA)
            {
                if (cur.CallSignature is not { } sig)
                    return false;
                int pops = cur.OpCode == OpCode.CALLA ? 1 + sig.ArgumentCount : sig.ArgumentCount;
                depth = depth - pops + (sig.ReturnsValue ? 1 : 0);
                if (depth < 0)
                    return false;
                continue;
            }
            if (!IrOpStackEffect.TryGetStaticEffect(cur.OpCode, out IrStackEffect eff) || eff.IsDynamic || eff.ClearsStack)
                return false;
            depth += eff.NetDelta;
            if (depth < 0)
                return false;
        }

        return depth >= minDepth;
    }
}
