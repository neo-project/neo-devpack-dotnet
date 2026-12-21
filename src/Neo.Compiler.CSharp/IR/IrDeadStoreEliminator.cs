// Copyright (C) 2015-2026 The Neo Project.
//
// IrDeadStoreEliminator.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Backward live-local dead-store elimination and shared frame-private liveness transfer helpers.
/// </summary>
internal static class IrDeadStoreEliminator
{
    public static (IrFunction Function, IrOptimizationReport Report) EliminateDeadLocalStores(
        IrFunction function,
        Func<IrFunction, IrFunctionDataFlow> getFlow)
    {
        if (!function.HasInitSlot || function.LocalSlotCount <= 0 || function.LocalSlotCount > 64)
            return (function, default);

        int slotCount = function.LocalSlotCount;
        ulong allLocalsMask = slotCount == 64 ? ulong.MaxValue : ((1UL << slotCount) - 1UL);
        bool hasExceptionHandling = HasExceptionHandling(function);
        IrFunctionDataFlow flow = getFlow(function);

        Dictionary<int, ulong> liveIn = function.BasicBlocks.ToDictionary(static b => b.Id, static _ => 0UL);
        Queue<int> worklist = new();
        HashSet<int> queued = [];
        foreach (IrBasicBlock b in function.BasicBlocks)
        {
            if (queued.Add(b.Id))
                worklist.Enqueue(b.Id);
        }

        int budget = Math.Max(128, function.BasicBlocks.Count * 32);
        while (budget > 0 && worklist.TryDequeue(out int blockId))
        {
            budget--;
            queued.Remove(blockId);
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            ulong live = ComputeBlockLiveOut(block, liveIn, allLocalsMask, hasExceptionHandling);
            for (int i = block.Instructions.Count - 1; i >= 0; i--)
            {
                live = TransferLivenessBackward(block.Instructions[i], live, slotCount, allLocalsMask, flow, hasExceptionHandling);
            }

            if (live != liveIn[blockId])
            {
                liveIn[blockId] = live;
                foreach (int predId in block.PredecessorBlockIds)
                {
                    if (queued.Add(predId))
                        worklist.Enqueue(predId);
                }
            }
        }

        // If liveness did not converge within budget, skip rewriting conservatively.
        if (worklist.Count > 0)
            return (function, default);

        List<IrOptimizer.MutableBlock> mutableBlocks = IrOptimizer.ToMutableBlocks(function);
        int deadStores = 0;

        for (int bIdx = 0; bIdx < function.BasicBlocks.Count; bIdx++)
        {
            IrBasicBlock origBlock = function.BasicBlocks[bIdx];
            IrOptimizer.MutableBlock mb = mutableBlocks[bIdx];
            ulong live = ComputeBlockLiveOut(origBlock, liveIn, allLocalsMask, hasExceptionHandling);

            for (int i = origBlock.Instructions.Count - 1; i >= 0; i--)
            {
                IrInstruction ins = origBlock.Instructions[i];
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && isStore && slot >= 0 && slot < slotCount)
                {
                    ulong bit = 1UL << slot;
                    if ((live & bit) == 0)
                    {
                        mb.Instructions[i] = new IrInstruction(0, ins.Offset, OpCode.DROP) { SourceLocation = ins.SourceLocation };
                        deadStores++;
                    }
                    live &= ~bit;
                    continue;
                }

                live = TransferLivenessBackward(ins, live, slotCount, allLocalsMask, flow, hasExceptionHandling);
            }
        }

        if (deadStores == 0)
            return (function, default);

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: 0,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: deadStores,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        return (IrOptimizer.RebuildFunction(function, mutableBlocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    internal static bool HasExceptionHandling(IrFunction function)
    {
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            if (block.IsCatchHandlerEntry || block.IsFinallyHandlerEntry)
                return true;
            foreach (IrInstruction ins in block.Instructions)
            {
                if (IrOpStackEffect.IsTry(ins.OpCode) ||
                    ins.OpCode is OpCode.ENDTRY or OpCode.ENDTRY_L or OpCode.ENDFINALLY)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static ulong ComputeBlockLiveOut(
        IrBasicBlock block,
        Dictionary<int, ulong> liveIn,
        ulong allLocalsMask,
        bool hasExceptionHandling = true)
    {
        if (block.OutgoingEdges.Count == 0)
        {
            if (block.Terminator.OpCode == OpCode.RET)
                return 0UL;
            if (!hasExceptionHandling && block.Terminator.OpCode is OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG)
                return 0UL;
            return allLocalsMask;
        }

        ulong live = 0UL;
        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
        {
            if (edge.Kind is IrEdgeKind.TryCatch or IrEdgeKind.TryFinally or IrEdgeKind.EndTryResume)
                return allLocalsMask;
            if (liveIn.TryGetValue(edge.TargetBlockId, out ulong targetLive))
                live |= targetLive;
        }
        return live;
    }

    internal static ulong TransferLivenessBackward(
        IrInstruction ins,
        ulong live,
        int slotCount,
        ulong allLocalsMask,
        IrFunctionDataFlow flow,
        bool hasExceptionHandling = true)
    {
        if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot))
        {
            if (kind == IrSlotKind.Local && slot >= 0 && slot < slotCount)
            {
                ulong bit = 1UL << slot;
                return isStore ? (live & ~bit) : (live | bit);
            }
            return live;
        }

        // Without local try/catch/finally handlers in this function, NeoVM local slots are strictly
        // frame-private and any uncaught fault or exception unwinds out of the frame without reading locals.
        if (!hasExceptionHandling)
            return live;

        if (IsLivenessPreservingNonFaulting(ins, flow))
            return live;

        // Inside a function with exception handlers, conservatively treat calls, throws, aborts,
        // asserts, exception barriers, and potentially-faulting instructions as observing all local slots.
        return allLocalsMask;
    }

    private static bool IsLivenessPreservingNonFaulting(IrInstruction ins, IrFunctionDataFlow flow)
    {
        OpCode op = ins.OpCode;
        if (op is OpCode.NOP or OpCode.RET or OpCode.INITSLOT or
            OpCode.JMP or OpCode.JMP_L or
            OpCode.DUP or OpCode.DROP or OpCode.SWAP or OpCode.OVER or OpCode.NIP or
            OpCode.ROT or OpCode.TUCK or OpCode.REVERSE3 or OpCode.REVERSE4 or
            OpCode.ISNULL)
        {
            return true;
        }

        if (IrOpStackEffect.IsPureSinglePushProducer(op))
            return true;

        if (IrOpStackEffect.IsSinglePredicateBranch(op) || op == OpCode.NOT)
        {
            return flow.GetConsumedValues(ins) is [{ Kind: var k }] && IrOptimizer.IsNonFaultingBooleanKind(k);
        }

        if (IrOpStackEffect.IsRelationalBranch(op))
        {
            return flow.GetConsumedValues(ins) is [{ Kind: var lk }, { Kind: var rk }] &&
                IrOptimizer.IsNonFaultingIntegerKind(lk) && IrOptimizer.IsNonFaultingIntegerKind(rk);
        }

        return false;
    }

}
