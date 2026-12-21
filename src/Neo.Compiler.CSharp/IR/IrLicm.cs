// Copyright (C) 2015-2026 The Neo Project.
//
// IrLicm.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.IR;

/// <summary>
/// Fault-safe, zero-bloat loop-invariant code motion (LICM) pass that hoists repeated
/// loop-header <c>SIZE</c> computations into single-entry loop preheaders.
/// </summary>
internal static class IrLicm
{
    internal static bool TryHoistLoopHeaderInvariantSizes(
        IrFunction function,
        IrFunctionDataFlow flow,
        IrLoopInfo loopInfo,
        List<IrOptimizer.MutableBlock> blocks,
        Dictionary<int, IrOptimizer.MutableBlock> mutableById,
        ref int localCount,
        ref int instructionsEliminated)
    {
        bool hoistedAny = false;
        foreach (IrNaturalLoop loop in loopInfo.Loops)
        {
            if (localCount >= 7 || loop.PreheaderBlockId is not int preId)
                continue;

            if (!mutableById.TryGetValue(loop.HeaderBlockId, out var headerMb) ||
                !mutableById.TryGetValue(preId, out var preMb))
            {
                continue;
            }

            // Skip loops with exception handlers or mutating collection/call instructions.
            HashSet<int> loopWrittenLocals = [];
            HashSet<int> loopWrittenArgs = [];
            bool loopHasMutationOrTry = false;
            bool loopHasSetItem = false;

            foreach (int bid in loop.BodyBlockIds)
            {
                if (!function.BlocksById.TryGetValue(bid, out IrBasicBlock? b))
                    continue;
                foreach (IrInstruction ins in b.Instructions)
                {
                    OpCode op = ins.OpCode;
                    if (IrOpStackEffect.IsTry(op) || IrOpStackEffect.IsEndTry(op) ||
                        op is OpCode.CALL or OpCode.CALL_L or OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL or
                        OpCode.APPEND or OpCode.REMOVE or OpCode.CLEARITEMS or OpCode.POPITEM or OpCode.INITSLOT)
                    {
                        loopHasMutationOrTry = true;
                        break;
                    }
                    if (op == OpCode.SETITEM)
                        loopHasSetItem = true;
                    if (IrOpStackEffect.TryDecodeSlotAccess(op, ins.Operand.Span, out var kind, out bool isStore, out int slot) && isStore)
                    {
                        if (kind == IrSlotKind.Local) loopWrittenLocals.Add(slot);
                        else if (kind == IrSlotKind.Argument) loopWrittenArgs.Add(slot);
                    }
                }
                if (loopHasMutationOrTry)
                    break;
            }

            if (loopHasMutationOrTry)
                continue;

            // Scan header block for `[LDLOC/LDARG s, SIZE]` where `s` is invariant in the loop,
            // fault-safe to hoist, and non-regressing in bytecode size; prioritize highest GAS savings first.
            List<IrInstruction> headerIns = headerMb.Instructions;
            List<(int HeaderIndex, int ExprBytes, long EstimatedGasSaved, List<(IrOptimizer.MutableBlock Block, int Index)> Matches)> candidates = [];
            for (int i = 0; i + 1 < headerIns.Count; i++)
            {
                if (headerIns[i + 1].OpCode != OpCode.SIZE)
                    continue;
                if (!IrOpStackEffect.TryDecodeSlotAccess(headerIns[i].OpCode, headerIns[i].Operand.Span, out var kind, out bool isStore, out int slot) ||
                    isStore || kind == IrSlotKind.Static)
                {
                    continue;
                }
                if ((kind == IrSlotKind.Local && loopWrittenLocals.Contains(slot)) ||
                    (kind == IrSlotKind.Argument && loopWrittenArgs.Contains(slot)))
                {
                    continue;
                }

                // Only hoist when SIZE is NOT already constant-folded by IrDataFlow and is fault-safe
                // (every preceding header instruction is pure non-faulting, or SIZE input has non-faulting kind).
                if (flow.GetProducedValues(headerIns[i + 1]) is [{ IntConstant: not null }])
                    continue;

                IrValueKind sizeInputKind = flow.GetConsumedValues(headerIns[i + 1]) is [{ Kind: var k }]
                    ? k
                    : IrValueKind.Unknown;

                // SETITEM on a Map inserts new keys and grows SIZE; only hoist across SETITEM when the
                // operand is statically proven to be a fixed-size or non-Map kind.
                if (loopHasSetItem &&
                    sizeInputKind is not (IrValueKind.Integer or IrValueKind.ByteString or IrValueKind.Buffer or IrValueKind.Array or IrValueKind.Struct))
                {
                    continue;
                }

                bool precedesNonFaultingOnly = true;
                for (int p = 0; p < i; p++)
                {
                    if (!IrOpStackEffect.IsPureSinglePushProducer(headerIns[p].OpCode) &&
                        headerIns[p].OpCode is not (OpCode.NOP or OpCode.DUP or OpCode.SWAP or OpCode.OVER))
                    {
                        precedesNonFaultingOnly = false;
                        break;
                    }
                }
                bool inputKnownSafeSize = sizeInputKind is IrValueKind.Integer or IrValueKind.ByteString or IrValueKind.Buffer or IrValueKind.Array or IrValueKind.Struct or IrValueKind.Map;
                if (!precedesNonFaultingOnly && !inputKnownSafeSize)
                    continue;

                // Count matching `[LDLOC/LDARG s, SIZE]` occurrences across the entire loop body to guarantee
                // hoisting reduces both bytecode size and loop execution GAS.
                int exprBytes = IrGvn.InstructionByteSize(headerIns[i]) + 1;
                List<(IrOptimizer.MutableBlock Block, int Index)> matches = [];
                foreach (int bid in loop.BodyBlockIds)
                {
                    if (!mutableById.TryGetValue(bid, out var bMb))
                        continue;
                    var bIns = bMb.Instructions;
                    for (int j = 0; j + 1 < bIns.Count; j++)
                    {
                        if (bIns[j + 1].OpCode == OpCode.SIZE &&
                            bIns[j].OpCode == headerIns[i].OpCode &&
                            bIns[j].Operand.Span.SequenceEqual(headerIns[i].Operand.Span))
                        {
                            matches.Add((bMb, j));
                            j++;
                        }
                    }
                }

                int insertedBytes = exprBytes + 1; // expr + 1-byte STLOC0..6 in preheader
                int savedInLoopBytes = matches.Count * (exprBytes - 1);
                if (savedInLoopBytes < insertedBytes)
                    continue;

                long perMatchGas = IrOpCodeCostModel.GetInstructionCost(headerIns[i]).GasPrice +
                                   IrOpCodeCostModel.GetOpCodePrice(OpCode.SIZE);
                candidates.Add((i, exprBytes, matches.Count * perMatchGas, matches));
            }

            if (candidates.Count > 0)
            {
                var best = candidates.OrderByDescending(static c => c.EstimatedGasSaved).First();
                int insertPos = preMb.Instructions.Count;
                if (insertPos > 0 && IrOpStackEffect.IsUnconditionalBranch(preMb.Instructions[^1].OpCode))
                    insertPos--;

                byte tmpSlot = (byte)localCount++;
                (OpCode stOp, ReadOnlyMemory<byte> stOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: true, tmpSlot);
                (OpCode ldOp, ReadOnlyMemory<byte> ldOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: false, tmpSlot);

                IrInstruction loadOrig = headerIns[best.HeaderIndex];
                IrInstruction sizeOrig = headerIns[best.HeaderIndex + 1];

                preMb.Instructions.Insert(insertPos, loadOrig.CloneWith());
                preMb.Instructions.Insert(insertPos + 1, sizeOrig.CloneWith());
                preMb.Instructions.Insert(insertPos + 2, new IrInstruction(0, sizeOrig.Offset, stOp, stOpnd) { SourceLocation = sizeOrig.SourceLocation });

                // Replace matches in reverse index order per block so removals don't shift earlier indices.
                foreach (var grp in best.Matches.GroupBy(static m => m.Block))
                {
                    foreach (int matchIdx in grp.Select(static m => m.Index).OrderByDescending(static idx => idx))
                    {
                        IrInstruction mLoad = grp.Key.Instructions[matchIdx];
                        grp.Key.Instructions[matchIdx] = mLoad.CloneWith(opCode: ldOp, operand: ldOpnd);
                        grp.Key.Instructions.RemoveAt(matchIdx + 1);
                        instructionsEliminated++;
                    }
                }

                hoistedAny = true;
            }
        }
        return hoistedAny;
    }

}
