// Copyright (C) 2015-2026 The Neo Project.
//
// IrInliner.cs file belongs to the neo project and is free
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
/// Full LLVM-style interprocedural inliner supporting both single-block leaf helpers and multi-block
/// single-caller private helpers with CFG block cloning, local/argument slot remapping, entry-live
/// local <c>PUSHNULL</c> initialization (preserving loop soundness), and <c>RET -> JMP continuation</c>
/// lowering.
/// </summary>
internal static class IrInliner
{
    private const int MaxMultiBlockSingleCallerInstructions = 48;
    private const int MaxMultiBlockSingleCallerBlocks = 12;
    private const int MaxCombinedCallerLocals = 48;

    public static (IrModule Module, IrOptimizationReport Report) Inline(IrModule module)
    {
        IrCallGraph callGraph = module.BuildCallGraph();

        // Count direct CALL/CALL_L sites and record tail-jump targets across the module.
        Dictionary<IrFunction, int> directCallCounts = new(ReferenceEqualityComparer.Instance);
        HashSet<IrFunction> tailJumpTargets = new(ReferenceEqualityComparer.Instance);

        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (ins.TargetFunction is not { } target)
                        continue;

                    if (IrOpStackEffect.IsDirectCall(ins.OpCode))
                        directCallCounts[target] = directCallCounts.GetValueOrDefault(target) + 1;
                    else if (IrOpStackEffect.IsUnconditionalBranch(ins.OpCode))
                        tailJumpTargets.Add(target);
                }
            }
        }

        // Identify single-caller private multi-block (or local-using) helpers eligible for CFG inlining.
        HashSet<IrFunction> eligibleCallees = new(ReferenceEqualityComparer.Instance);
        Dictionary<IrFunction, ulong> calleeEntryLiveLocals = new(ReferenceEqualityComparer.Instance);

        foreach (IrFunction candidate in module.Functions)
        {
            if (candidate.IsExported ||
                candidate.Kind == IrFunctionKind.StaticInitializer ||
                callGraph.IsAddressTaken(candidate) ||
                callGraph.IsRecursive(candidate) ||
                tailJumpTargets.Contains(candidate) ||
                directCallCounts.GetValueOrDefault(candidate) != 1)
            {
                continue;
            }

            if (CanInline(candidate, out ulong entryLiveMask))
            {
                eligibleCallees.Add(candidate);
                calleeEntryLiveLocals[candidate] = entryLiveMask;
            }
        }

        if (eligibleCallees.Count == 0)
            return (module, default);

        // Inline in bottom-up post-order so nested single-caller chains collapse cleanly without
        // mutating a callee that has already been cloned into its caller.
        int callsInlined = 0;
        Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
        Dictionary<IrFunction, IrFunction> currentVersion = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in module.Functions)
            currentVersion[fn] = fn;

        HashSet<IrFunction> inlinedAway = new(ReferenceEqualityComparer.Instance);
        bool anyChanged = false;

        foreach (IrFunction origFn in callGraph.PostOrderFunctions)
        {
            IrFunction workingFn = currentVersion[origFn];
            if (inlinedAway.Contains(origFn))
                continue;

            bool fnChanged = false;
            int callerLocalCount = workingFn.LocalSlotCount;
            bool callerHasInitSlot = workingFn.HasInitSlot;
            List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(workingFn);
            int nextBlockId = blocks.Count == 0 ? 0 : blocks.Max(static b => b.Id) + 1;

            // Scan blocks for direct calls to eligible single-caller private helpers.
            for (int bIdx = 0; bIdx < blocks.Count; bIdx++)
            {
                IrOptimizer.MutableBlock block = blocks[bIdx];
                for (int i = 0; i < block.Instructions.Count; i++)
                {
                    IrInstruction callIns = block.Instructions[i];
                    if (!IrOpStackEffect.IsDirectCall(callIns.OpCode) ||
                        callIns.TargetFunction is not { } origCallee ||
                        !eligibleCallees.Contains(origCallee) ||
                        ReferenceEquals(origCallee, origFn) ||
                        inlinedAway.Contains(origCallee))
                    {
                        continue;
                    }

                    IrFunction callee = currentVersion[origCallee];
                    if (!CanInline(callee, out ulong entryLiveMask))
                        continue;

                    int neededSlots = callee.ParameterSlotCount + callee.LocalSlotCount;
                    if (!callerHasInitSlot && neededSlots > 0 &&
                        (workingFn.Kind is IrFunctionKind.AbiForwarder or IrFunctionKind.OutlinedHelper ||
                         workingFn.ParameterSlotCount > 0 ||
                         workingFn.EntryBlock.PredecessorBlockIds.Count > 0 ||
                         HasInterFunctionTailJump(workingFn)))
                    {
                        continue;
                    }
                    if (BitOperations.PopCount(entryLiveMask) > 2)
                        continue;
                    if (callerLocalCount + neededSlots > MaxCombinedCallerLocals)
                        continue;

                    // Ensure caller has INITSLOT when allocating slots for callee params/locals.
                    bool addCallerInitSlot = !callerHasInitSlot && neededSlots > 0;
                    int argSlotBase = callerLocalCount;
                    int localSlotBase = argSlotBase + callee.ParameterSlotCount;

                    // Create continuation block holding all instructions strictly after the CALL.
                    List<IrInstruction> postInstructions = block.Instructions.GetRange(i + 1, block.Instructions.Count - i - 1);
                    if (postInstructions.Count == 0)
                        postInstructions.Add(new IrInstruction(0, callIns.Offset, OpCode.NOP) { SourceLocation = callIns.SourceLocation });

                    int contBlockId = nextBlockId++;
                    IrOptimizer.MutableBlock contBlock = new()
                    {
                        Id = contBlockId,
                        Instructions = postInstructions,
                        PrimaryTargetBlockId = block.PrimaryTargetBlockId,
                        SecondaryTargetBlockId = block.SecondaryTargetBlockId,
                        FallThroughBlockId = block.FallThroughBlockId,
                    };

                    // Truncate prefix block at CALL and emit NeoVM argument-binding STLOCs (arg0 on top).
                    block.Instructions.RemoveRange(i, block.Instructions.Count - i);
                    for (int p = 0; p < callee.ParameterSlotCount; p++)
                    {
                        (OpCode stOp, ReadOnlyMemory<byte> stOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: true, (byte)(argSlotBase + p));
                        block.Instructions.Add(new IrInstruction(0, callIns.Offset, stOp, stOpnd) { SourceLocation = callIns.SourceLocation });
                    }

                    // Initialize any callee local that may be read before being written (sound inside caller loops!).
                    for (int l = 0; l < callee.LocalSlotCount && l < 64; l++)
                    {
                        if ((entryLiveMask & (1UL << l)) != 0)
                        {
                            (OpCode stOp, ReadOnlyMemory<byte> stOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore: true, (byte)(localSlotBase + l));
                            block.Instructions.Add(new IrInstruction(0, callIns.Offset, OpCode.PUSHNULL) { SourceLocation = callIns.SourceLocation });
                            block.Instructions.Add(new IrInstruction(0, callIns.Offset, stOp, stOpnd) { SourceLocation = callIns.SourceLocation });
                        }
                    }

                    // Clone callee basic blocks with fresh IDs, remapped slots, and RET -> JMP_L contBlock.
                    Dictionary<int, int> calleeBlockRemap = new(callee.BasicBlocks.Count);
                    foreach (IrBasicBlock cb in callee.BasicBlocks)
                        calleeBlockRemap[cb.Id] = nextBlockId++;

                    List<IrOptimizer.MutableBlock> clonedCalleeBlocks = new(callee.BasicBlocks.Count);
                    foreach (IrBasicBlock cb in callee.BasicBlocks)
                    {
                        List<IrInstruction> clonedIns = new(cb.Instructions.Count);
                        foreach (IrInstruction cins in cb.Instructions)
                        {
                            if (cins.OpCode == OpCode.INITSLOT)
                                continue;

                            if (cins.OpCode == OpCode.RET)
                            {
                                clonedIns.Add(new IrInstruction(0, cins.Offset, OpCode.JMP_L, branchTargetOffset: 0)
                                {
                                    SourceLocation = cins.SourceLocation ?? callIns.SourceLocation,
                                });
                                continue;
                            }

                            if (IrOpStackEffect.TryDecodeSlotAccess(cins.OpCode, cins.Operand.Span, out var skind, out bool isStore, out int sIdx))
                            {
                                if (skind == IrSlotKind.Argument && sIdx >= 0 && sIdx < callee.ParameterSlotCount)
                                {
                                    (OpCode encOp, ReadOnlyMemory<byte> encOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore, (byte)(argSlotBase + sIdx));
                                    clonedIns.Add(cins.CloneWith(opCode: encOp, operand: encOpnd));
                                    continue;
                                }
                                if (skind == IrSlotKind.Local && sIdx >= 0 && sIdx < callee.LocalSlotCount)
                                {
                                    (OpCode encOp, ReadOnlyMemory<byte> encOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore, (byte)(localSlotBase + sIdx));
                                    clonedIns.Add(cins.CloneWith(opCode: encOp, operand: encOpnd));
                                    continue;
                                }
                            }

                            clonedIns.Add(cins.CloneWith());
                        }

                        if (clonedIns.Count == 0)
                            clonedIns.Add(new IrInstruction(0, callIns.Offset, OpCode.NOP) { SourceLocation = callIns.SourceLocation });

                        IrOptimizer.MutableBlock mb = new()
                        {
                            Id = calleeBlockRemap[cb.Id],
                            Instructions = clonedIns,
                            IsCatchEntry = cb.IsCatchHandlerEntry,
                            IsFinallyEntry = cb.IsFinallyHandlerEntry,
                        };

                        if (cb.Terminator.OpCode == OpCode.RET)
                        {
                            mb.PrimaryTargetBlockId = contBlockId;
                        }
                        else
                        {
                            foreach (IrControlFlowEdge edge in cb.OutgoingEdges)
                            {
                                int mappedTarget = calleeBlockRemap[edge.TargetBlockId];
                                switch (edge.Kind)
                                {
                                    case IrEdgeKind.ConditionalTrue:
                                    case IrEdgeKind.UnconditionalBranch:
                                    case IrEdgeKind.TryCatch:
                                    case IrEdgeKind.EndTryResume:
                                        mb.PrimaryTargetBlockId = mappedTarget;
                                        break;
                                    case IrEdgeKind.TryFinally:
                                        mb.SecondaryTargetBlockId = mappedTarget;
                                        break;
                                    case IrEdgeKind.ConditionalFalse:
                                    case IrEdgeKind.FallThrough:
                                        mb.FallThroughBlockId = mappedTarget;
                                        break;
                                }
                            }
                        }

                        clonedCalleeBlocks.Add(mb);
                    }

                    int calleeEntryMappedId = calleeBlockRemap[callee.EntryBlock.Id];
                    if (block.Instructions.Count == 0)
                        block.Instructions.Add(new IrInstruction(0, callIns.Offset, OpCode.NOP) { SourceLocation = callIns.SourceLocation });
                    block.PrimaryTargetBlockId = null;
                    block.SecondaryTargetBlockId = null;
                    block.FallThroughBlockId = calleeEntryMappedId;

                    // Insert cloned callee blocks + continuation block immediately after `block`.
                    int insertPos = bIdx + 1;
                    blocks.InsertRange(insertPos, clonedCalleeBlocks);
                    blocks.Insert(insertPos + clonedCalleeBlocks.Count, contBlock);

                    callerLocalCount += neededSlots;
                    if (addCallerInitSlot)
                    {
                        callerHasInitSlot = true;
                        blocks[0].Instructions.Insert(0, new IrInstruction(
                            0,
                            blocks[0].Instructions[0].Offset,
                            OpCode.INITSLOT,
                            new byte[] { (byte)callerLocalCount, (byte)workingFn.ParameterSlotCount })
                        {
                            SourceLocation = blocks[0].Instructions[0].SourceLocation,
                        });
                    }
                    else if (callerHasInitSlot && neededSlots > 0)
                    {
                        for (int k = 0; k < blocks[0].Instructions.Count; k++)
                        {
                            if (blocks[0].Instructions[k].OpCode == OpCode.INITSLOT)
                            {
                                blocks[0].Instructions[k] = blocks[0].Instructions[k].CloneWith(
                                    operand: new byte[] { (byte)callerLocalCount, (byte)workingFn.ParameterSlotCount });
                                break;
                            }
                        }
                    }

                    callsInlined++;
                    inlinedAway.Add(origCallee);
                    fnChanged = true;
                    break;
                }
            }

            if (fnChanged)
            {
                IrFunction rebuilt = IrOptimizer.RebuildFunction(workingFn, blocks, callerHasInitSlot, callerLocalCount, workingFn.Locals);
                currentVersion[origFn] = rebuilt;
                remap[origFn] = rebuilt;
                anyChanged = true;
            }
        }

        if (!anyChanged)
            return (module, default);

        List<IrFunction> finalFunctions = new(module.Functions.Count);
        foreach (IrFunction origFn in module.Functions)
        {
            if (inlinedAway.Contains(origFn))
                continue;
            IrFunction fn = currentVersion[origFn];
            if (ReferenceEquals(fn, origFn))
            {
                IrFunction cloned = IrOptimizer.CloneFunction(fn);
                finalFunctions.Add(cloned);
                remap[origFn] = cloned;
            }
            else
            {
                finalFunctions.Add(fn);
                remap[origFn] = fn;
            }
        }

        IrOptimizer.RemapTargetFunctions(finalFunctions, remap);

        IrModule updated = new(
            module.ContractName,
            module.StaticSlotCount,
            finalFunctions,
            module.StaticFields,
            module.MethodTokens)
        {
            StaticSlotRemap = module.StaticSlotRemap,
        };

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: inlinedAway.Count,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: 0,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0,
            CallsInlined: callsInlined);

        return (updated, report);
    }

    private static bool HasInterFunctionTailJump(IrFunction function)
    {
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction ins in block.Instructions)
            {
                if (IrOpStackEffect.IsUnconditionalBranch(ins.OpCode) && ins.TargetFunction is not null)
                    return true;
            }
        }
        return false;
    }

    private static bool CanInline(IrFunction callee, out ulong entryLiveLocals)
    {
        entryLiveLocals = 0UL;
        if (callee.EntryStackDepth != callee.ParameterSlotCount ||
            callee.BasicBlocks.Count == 0 ||
            callee.BasicBlocks.Count > MaxMultiBlockSingleCallerBlocks ||
            callee.LocalSlotCount > 32)
        {
            return false;
        }

        // If callee has parameters or locals, it must have INITSLOT at block 0 index 0.
        if (callee.HasInitSlot)
        {
            if (callee.EntryBlock.Instructions.Count == 0 || callee.EntryBlock.Instructions[0].OpCode != OpCode.INITSLOT)
                return false;
        }
        else if (callee.ParameterSlotCount > 0 || callee.LocalSlotCount > 0)
        {
            return false;
        }

        int totalInstrs = 0;
        foreach (IrBasicBlock b in callee.BasicBlocks)
        {
            if (b.IsCatchHandlerEntry || b.IsFinallyHandlerEntry)
                return false;
            totalInstrs += b.Instructions.Count;
            if (totalInstrs > MaxMultiBlockSingleCallerInstructions)
                return false;

            foreach (IrInstruction ins in b.Instructions)
            {
                OpCode op = ins.OpCode;
                if (IrOpStackEffect.IsTry(op) || IrOpStackEffect.IsEndTry(op) ||
                    op is OpCode.ENDFINALLY or OpCode.INITSSLOT or OpCode.DEPTH or OpCode.CLEAR or OpCode.PUSHA)
                {
                    return false;
                }
                if (IrOpStackEffect.IsUnconditionalBranch(op) && ins.TargetFunction is not null)
                    return false;
                if (op == OpCode.INITSLOT && !ReferenceEquals(ins, callee.EntryBlock.Instructions[0]))
                    return false;
            }
        }

        if (callee.LocalSlotCount > 0)
        {
            // Eligible callees contain no TRY/ENDTRY/catch/finally handlers, so backward liveness
            // is strictly frame-private (hasExceptionHandling: false).
            int slotCount = callee.LocalSlotCount;
            ulong allMask = (1UL << slotCount) - 1UL;
            IrFunctionDataFlow flow = callee.AnalyzeDataFlow();
            Dictionary<int, ulong> liveIn = callee.BasicBlocks.ToDictionary(static b => b.Id, static _ => 0UL);
            Queue<int> wl = new();
            HashSet<int> queued = [];
            foreach (IrBasicBlock b in callee.BasicBlocks)
            {
                if (queued.Add(b.Id))
                    wl.Enqueue(b.Id);
            }
            int budget = Math.Max(64, callee.BasicBlocks.Count * 16);
            while (budget > 0 && wl.TryDequeue(out int bid))
            {
                budget--;
                queued.Remove(bid);
                IrBasicBlock block = callee.BlocksById[bid];
                ulong live = IrDeadStoreEliminator.ComputeBlockLiveOut(block, liveIn, allMask, hasExceptionHandling: false);
                for (int i = block.Instructions.Count - 1; i >= 0; i--)
                    live = IrDeadStoreEliminator.TransferLivenessBackward(block.Instructions[i], live, slotCount, allMask, flow, hasExceptionHandling: false);
                if (live != liveIn[bid])
                {
                    liveIn[bid] = live;
                    foreach (int predId in block.PredecessorBlockIds)
                    {
                        if (queued.Add(predId))
                            wl.Enqueue(predId);
                    }
                }
            }
            entryLiveLocals = wl.Count > 0 ? allMask : liveIn[callee.EntryBlock.Id];
        }

        return true;
    }
}
