// Copyright (C) 2015-2026 The Neo Project.
//
// IrDataFlow.cs file belongs to the neo project and is free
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
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Reconstructs explicit Stack-SSA value flow, Def-Use chains, abstract NeoVM <see cref="IrValueKind"/> types,
/// signed integer intervals, and path-sensitive branch narrowings over an <see cref="IrFunction"/>.
/// </summary>
public static partial class IrDataFlow
{
    private sealed class BlockFlowState
    {
        public ImmutableArray<IrStackValue> EntryStack;
        public ImmutableArray<IrSlotValue> EntryLocals;
        public ImmutableArray<IrSlotValue> EntryArgs;
        public ImmutableDictionary<int, int> SavedDepths = ImmutableDictionary<int, int>.Empty;
        public int[]? PhiValueIds;
        public List<int>[]? PhiIncomingValueIds;
        public HashSet<int>? DynamicEscapedValueIds;
        public bool IsDynamicDepth;
        public int MinStackDepth;
        public int MergeCount;
    }

    public static IrFunctionDataFlow Analyze(IrFunction function)
        => Analyze(function, seedArguments: null);

    internal static IrFunctionDataFlow Analyze(IrFunction function, IReadOnlyList<IrSlotValue>? seedArguments)
    {
        ArgumentNullException.ThrowIfNull(function);

        int nextValueId = 0;
        Dictionary<(int InstrIndex, int Ordinal), int> stableInstrValueIds = [];

        int AllocateStableId(int instrIndex, int ordinal)
        {
            if (stableInstrValueIds.TryGetValue((instrIndex, ordinal), out int existing))
                return existing;
            int assigned = nextValueId++;
            stableInstrValueIds[(instrIndex, ordinal)] = assigned;
            return assigned;
        }

        IrStackValue NewEntryValue(IrSlotValue slotVal, int phiBlock)
            => new(
                nextValueId++,
                slotVal.Kind,
                slotVal.IntConstant,
                slotVal.BoolConstant,
                null,
                phiBlock,
                slotVal.IntRange,
                slotVal.KnownNonNull)
            {
                ByteStringConstant = slotVal.ByteStringConstant,
                PointerTarget = slotVal.PointerTarget,
                ObjectVtableSlotsMask = slotVal.ObjectVtableSlotsMask,
            };

        int localCount = Math.Max(0, function.LocalSlotCount);
        int paramCount = Math.Max(0, function.ParameterSlotCount);

        // External ABI callers are not VM-type-checked, and ContractParameterType erases
        // byte[] vs ByteString, Nullable<T>, and struct vs Array, so incoming parameters
        // start as Unknown unless interprocedural analysis proved all call sites are internal.
        ImmutableArray<IrSlotValue> initialArgs;
        if (seedArguments is { Count: > 0 } && paramCount > 0)
        {
            var argsBuilder = ImmutableArray.CreateBuilder<IrSlotValue>(paramCount);
            for (int i = 0; i < paramCount; i++)
                argsBuilder.Add(i < seedArguments.Count ? seedArguments[i] : IrSlotValue.Unknown);
            initialArgs = argsBuilder.MoveToImmutable();
        }
        else
        {
            initialArgs = UnknownSlotArray(paramCount);
        }

        var initialLocalsBuilder = ImmutableArray.CreateBuilder<IrSlotValue>(localCount);
        for (int i = 0; i < localCount; i++)
            initialLocalsBuilder.Add(IrSlotValue.Null);
        ImmutableArray<IrSlotValue> initialLocals = initialLocalsBuilder.MoveToImmutable();

        // NeoVM calling convention places arg0 at the top of the entry stack (stack[^1])
        // and arg(n-1) at the bottom (stack[0]).
        var entryStackBuilder = ImmutableArray.CreateBuilder<IrStackValue>(function.EntryStackDepth);
        for (int i = function.EntryStackDepth - 1; i >= 0; i--)
        {
            IrSlotValue argVal = i < initialArgs.Length ? initialArgs[i] : IrSlotValue.Unknown;
            entryStackBuilder.Add(NewEntryValue(argVal, function.EntryBlock.Id));
        }

        (HashSet<int> finallyWrittenLocals, HashSet<int> finallyWrittenArgs) = CollectFinallyWrittenSlots(function);

        Dictionary<int, BlockFlowState> blockStates = new()
        {
            [function.EntryBlock.Id] = new BlockFlowState
            {
                EntryStack = entryStackBuilder.MoveToImmutable(),
                EntryLocals = initialLocals,
                EntryArgs = initialArgs,
                SavedDepths = ImmutableDictionary<int, int>.Empty,
                IsDynamicDepth = false,
                MinStackDepth = function.EntryStackDepth,
            }
        };

        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap = [];
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap = [];
        HashSet<int> restoreDropBlocks = [];
        Dictionary<int, int> matchedDropByHeader = [];

        Queue<int> worklist = new();
        HashSet<int> inWorklist = [];
        void Enqueue(int targetId)
        {
            if (inWorklist.Add(targetId))
                worklist.Enqueue(targetId);
        }

        Enqueue(function.EntryBlock.Id);

        int iterationBudget = Math.Max(128, function.BasicBlocks.Count * 32);
        while (iterationBudget > 0 && worklist.TryDequeue(out int blockId))
        {
            iterationBudget--;
            inWorklist.Remove(blockId);
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            BlockFlowState inState = blockStates[blockId];
            if (restoreDropBlocks.Contains(blockId))
                continue;

            if (TryMatchRestoreLoop(function, block, inState.SavedDepths, out int restoredDepth, out int resumeBlockId, out int dropBlockId) &&
                inState.MinStackDepth >= restoredDepth)
            {
                matchedDropByHeader[blockId] = dropBlockId;
                restoreDropBlocks.Add(dropBlockId);
                RecordRestoreLoopDataFlow(function, block, dropBlockId, inState, restoredDepth, consumedMap, producedMap, AllocateStableId);

                ImmutableArray<IrStackValue> restoredStack;
                if (!inState.IsDynamicDepth && inState.EntryStack.Length >= restoredDepth)
                {
                    restoredStack = inState.EntryStack[..restoredDepth];
                }
                else
                {
                    var rb = ImmutableArray.CreateBuilder<IrStackValue>(restoredDepth);
                    for (int i = 0; i < restoredDepth; i++)
                    {
                        int id = AllocateStableId(block.Terminator.Index, 100 + i);
                        rb.Add(new IrStackValue(id, IrValueKind.Unknown, PhiBlockId: resumeBlockId));
                    }
                    restoredStack = rb.MoveToImmutable();
                }

                MergeIntoSuccessor(function, resumeBlockId, restoredStack, inState.EntryLocals, inState.EntryArgs, inState.SavedDepths, isDynamic: false, restoredDepth, blockStates, Enqueue, ref nextValueId);
                continue;
            }
            else if (matchedDropByHeader.Remove(blockId, out int prevDropId))
            {
                restoreDropBlocks.Remove(prevDropId);
                if (blockStates.ContainsKey(prevDropId))
                    Enqueue(prevDropId);
            }

            List<IrStackValue> stack = [.. inState.EntryStack];
            IrSlotValue[] locals = inState.EntryLocals.ToArray();
            IrSlotValue[] args = inState.EntryArgs.ToArray();
            int[] localGen = new int[locals.Length];
            int[] argGen = new int[args.Length];
            ImmutableDictionary<int, int> savedDepths = inState.SavedDepths;
            bool isDynamic = inState.IsDynamicDepth;
            int minDepth = isDynamic ? inState.MinStackDepth : stack.Count;
            int? topSavedDepth = null;

            foreach (IrInstruction instruction in block.Instructions)
            {
                ExecuteInstruction(
                    instruction,
                    function.ReturnsValue,
                    stack,
                    locals,
                    args,
                    localGen,
                    argGen,
                    ref isDynamic,
                    ref minDepth,
                    ref topSavedDepth,
                    ref savedDepths,
                    consumedMap,
                    producedMap,
                    AllocateStableId);
            }

            ImmutableArray<IrStackValue> outStack = StripStackMetadata(stack);
            ImmutableArray<IrSlotValue> outLocals = [.. locals];
            ImmutableArray<IrSlotValue> outArgs = [.. args];

            IrInstruction terminator = block.Terminator;
            bool hasConditionalBranch =
                block.OutgoingEdges.Count > 0 &&
                IrOpStackEffect.IsConditionalBranch(terminator.OpCode) &&
                consumedMap.ContainsKey(terminator.Index);
            bool? provenBranchTaken = hasConditionalBranch
                ? TryEvalBranchTaken(terminator.OpCode, consumedMap[terminator.Index])
                : null;

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                switch (edge.Kind)
                {
                    case IrEdgeKind.TryCatch:
                        MergeIntoSuccessor(
                            function,
                            edge.TargetBlockId,
                            ImmutableArray<IrStackValue>.Empty,
                            UnknownSlotArray(localCount),
                            UnknownSlotArray(paramCount),
                            ImmutableDictionary<int, int>.Empty,
                            isDynamic: true,
                            incomingMinDepth: 1,
                            blockStates,
                            Enqueue,
                            ref nextValueId);
                        break;

                    case IrEdgeKind.TryFinally:
                        // A finally block can run with arbitrary evaluation-stack depth beneath it
                        // (pending return value or exception unwind) and after arbitrary try-body writes.
                        MergeIntoSuccessor(
                            function,
                            edge.TargetBlockId,
                            ImmutableArray<IrStackValue>.Empty,
                            UnknownSlotArray(localCount),
                            UnknownSlotArray(paramCount),
                            ImmutableDictionary<int, int>.Empty,
                            isDynamic: true,
                            incomingMinDepth: 0,
                            blockStates,
                            Enqueue,
                            ref nextValueId);
                        break;

                    case IrEdgeKind.EndTryResume:
                        {
                            ImmutableArray<IrSlotValue> resumedLocals = WidenSlots(outLocals, finallyWrittenLocals);
                            ImmutableArray<IrSlotValue> resumedArgs = WidenSlots(outArgs, finallyWrittenArgs);
                            ImmutableDictionary<int, int> resumedSavedDepths = savedDepths;
                            foreach (int writtenLocal in finallyWrittenLocals)
                                resumedSavedDepths = resumedSavedDepths.Remove(writtenLocal);
                            MergeIntoSuccessor(
                                function,
                                edge.TargetBlockId,
                                outStack,
                                resumedLocals,
                                resumedArgs,
                                resumedSavedDepths,
                                isDynamic,
                                minDepth,
                                blockStates,
                                Enqueue,
                                ref nextValueId);
                            break;
                        }

                    case IrEdgeKind.ConditionalTrue or IrEdgeKind.ConditionalFalse when hasConditionalBranch:
                        {
                            bool isTakenEdge = edge.Kind == IrEdgeKind.ConditionalTrue;
                            if (provenBranchTaken.HasValue && provenBranchTaken.Value != isTakenEdge)
                                break;

                            (ImmutableArray<IrStackValue> edgeStack, ImmutableArray<IrSlotValue> edgeLocals, ImmutableArray<IrSlotValue> edgeArgs) =
                                NarrowBranchEdge(
                                    terminator.OpCode,
                                    consumedMap[terminator.Index],
                                    isTakenEdge,
                                    outStack,
                                    outLocals,
                                    outArgs,
                                    localGen,
                                    argGen);
                            MergeIntoSuccessor(
                                function,
                                edge.TargetBlockId,
                                edgeStack,
                                edgeLocals,
                                edgeArgs,
                                savedDepths,
                                isDynamic,
                                minDepth,
                                blockStates,
                                Enqueue,
                                ref nextValueId);
                            break;
                        }

                    default:
                        MergeIntoSuccessor(
                            function,
                            edge.TargetBlockId,
                            outStack,
                            outLocals,
                            outArgs,
                            savedDepths,
                            isDynamic,
                            minDepth,
                            blockStates,
                            Enqueue,
                            ref nextValueId);
                        break;
                }
            }
        }

        // If the iteration budget was exhausted before reaching a fixed point, fall back to a
        // conservative Unknown pass so downstream optimizers never act on unconverged optimistic types.
        if (worklist.Count > 0)
        {
            consumedMap.Clear();
            producedMap.Clear();
            ImmutableArray<IrSlotValue> unknownLocals = UnknownSlotArray(localCount);
            ImmutableArray<IrSlotValue> unknownArgs = UnknownSlotArray(paramCount);

            foreach (IrBasicBlock block in function.BasicBlocks)
            {
                blockStates[block.Id] = new BlockFlowState
                {
                    EntryStack = ImmutableArray<IrStackValue>.Empty,
                    EntryLocals = unknownLocals,
                    EntryArgs = unknownArgs,
                    SavedDepths = ImmutableDictionary<int, int>.Empty,
                    IsDynamicDepth = true,
                };

                List<IrStackValue> stack = [];
                IrSlotValue[] locals = unknownLocals.ToArray();
                IrSlotValue[] args = unknownArgs.ToArray();
                int[] localGen = new int[locals.Length];
                int[] argGen = new int[args.Length];
                ImmutableDictionary<int, int> savedDepths = ImmutableDictionary<int, int>.Empty;
                bool isDynamic = true;
                int minDepth = 0;
                int? topSavedDepth = null;

                foreach (IrInstruction instruction in block.Instructions)
                {
                    ExecuteInstruction(
                        instruction,
                        function.ReturnsValue,
                        stack,
                        locals,
                        args,
                        localGen,
                        argGen,
                        ref isDynamic,
                        ref minDepth,
                        ref topSavedDepth,
                        ref savedDepths,
                        consumedMap,
                        producedMap,
                        AllocateStableId);
                }
            }
        }

        Dictionary<int, IReadOnlyList<IrBlockStackPhi>> phisByBlock = [];
        HashSet<int> phiUsedValueIds = [];
        foreach (var (blockId, state) in blockStates)
        {
            if (state.DynamicEscapedValueIds is not null)
                phiUsedValueIds.UnionWith(state.DynamicEscapedValueIds);

            if (state.PhiIncomingValueIds is not null)
            {
                foreach (List<int>? incList in state.PhiIncomingValueIds)
                {
                    if (incList is not null)
                        phiUsedValueIds.UnionWith(incList);
                }
            }

            if (state.PhiValueIds is null || state.IsDynamicDepth)
                continue;

            List<IrBlockStackPhi> phis = [];
            for (int i = 0; i < state.EntryStack.Length && i < state.PhiValueIds.Length; i++)
            {
                if (state.EntryStack[i].PhiBlockId == blockId)
                {
                    int[] incomingIds = state.PhiIncomingValueIds is not null && i < state.PhiIncomingValueIds.Length && state.PhiIncomingValueIds[i] is { Count: > 0 } incList
                        ? incList.ToArray()
                        : [];
                    foreach (int incId in incomingIds)
                        phiUsedValueIds.Add(incId);
                    phis.Add(new IrBlockStackPhi(blockId, i, state.EntryStack[i]) { IncomingValueIds = incomingIds });
                }
            }
            if (phis.Count > 0)
                phisByBlock[blockId] = phis;
        }

        Dictionary<int, List<IrInstruction>> usesByValueId = [];
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction instruction in block.Instructions)
            {
                if (!consumedMap.TryGetValue(instruction.Index, out var consumed))
                    continue;

                foreach (IrStackValue val in consumed)
                {
                    if (!usesByValueId.TryGetValue(val.Id, out var useList))
                    {
                        useList = [];
                        usesByValueId[val.Id] = useList;
                    }
                    if (useList.Count == 0 || !ReferenceEquals(useList[^1], instruction))
                        useList.Add(instruction);
                }
            }
        }

        Dictionary<int, int> entryStackDepthByBlockId = [];
        foreach (var (blockId, state) in blockStates)
        {
            if (!state.IsDynamicDepth)
                entryStackDepthByBlockId[blockId] = state.EntryStack.Length;
        }

        return new IrFunctionDataFlow(function, consumedMap, producedMap, phisByBlock, usesByValueId, phiUsedValueIds, entryStackDepthByBlockId);
    }

    private static (HashSet<int> Locals, HashSet<int> Args) CollectFinallyWrittenSlots(IrFunction function)
    {
        HashSet<int> locals = [];
        HashSet<int> args = [];
        HashSet<int> visited = [];
        Queue<int> queue = new();

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            if (block.IsFinallyHandlerEntry && visited.Add(block.Id))
                queue.Enqueue(block.Id);
        }

        while (queue.TryDequeue(out int blockId))
        {
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            foreach (IrInstruction instruction in block.Instructions)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(instruction.OpCode, instruction.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    isStore)
                {
                    if (kind == IrSlotKind.Local)
                        locals.Add(slot);
                    else if (kind == IrSlotKind.Argument)
                        args.Add(slot);
                }
            }

            if (block.Terminator.OpCode == OpCode.ENDFINALLY)
                continue;

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (visited.Add(edge.TargetBlockId))
                    queue.Enqueue(edge.TargetBlockId);
            }
        }

        return (locals, args);
    }

    private static ImmutableArray<IrSlotValue> WidenSlots(ImmutableArray<IrSlotValue> slots, HashSet<int> writtenIndices)
    {
        if (writtenIndices.Count == 0 || slots.IsEmpty)
            return slots;

        ImmutableArray<IrSlotValue>.Builder? builder = null;
        foreach (int index in writtenIndices)
        {
            if (index >= 0 && index < slots.Length && slots[index] != IrSlotValue.Unknown)
            {
                builder ??= slots.ToBuilder();
                builder[index] = IrSlotValue.Unknown;
            }
        }
        return builder is null ? slots : builder.ToImmutable();
    }

    private static ImmutableArray<IrSlotValue> UnknownSlotArray(int count)
    {
        var b = ImmutableArray.CreateBuilder<IrSlotValue>(count);
        for (int i = 0; i < count; i++)
            b.Add(IrSlotValue.Unknown);
        return b.MoveToImmutable();
    }

    private static ImmutableDictionary<int, int> IntersectSavedDepths(
        ImmutableDictionary<int, int> left,
        ImmutableDictionary<int, int> right)
    {
        if (left.Count == 0 || right.Count == 0)
            return ImmutableDictionary<int, int>.Empty;

        ImmutableDictionary<int, int>.Builder? builder = null;
        foreach (var (slot, depth) in left)
        {
            if (!right.TryGetValue(slot, out int otherDepth) || otherDepth != depth)
            {
                builder ??= left.ToBuilder();
                builder.Remove(slot);
            }
        }

        return builder is null ? left : builder.ToImmutable();
    }

    internal static ImmutableDictionary<int, int> PruneSavedDepthsAbove(
        ImmutableDictionary<int, int> savedDepths,
        int maxAllowedDepth)
    {
        if (savedDepths.IsEmpty)
            return savedDepths;

        ImmutableDictionary<int, int>.Builder? builder = null;
        foreach (var (slot, depth) in savedDepths)
        {
            if (depth > maxAllowedDepth)
            {
                builder ??= savedDepths.ToBuilder();
                builder.Remove(slot);
            }
        }

        return builder is null ? savedDepths : builder.ToImmutable();
    }

    private static void RecordRestoreLoopDataFlow(
        IrFunction function,
        IrBasicBlock headerBlock,
        int dropBlockId,
        BlockFlowState inState,
        int restoredDepth,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap,
        Func<int, int, int> allocateStableId)
    {
        foreach (IrInstruction ins in headerBlock.Instructions)
        {
            if (ins.OpCode == OpCode.NOP)
            {
                consumedMap[ins.Index] = [];
                producedMap[ins.Index] = [];
            }
        }

        IrInstruction[] nonNops = headerBlock.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        if (nonNops.Length == 3)
        {
            IrStackValue depthVal = new(allocateStableId(nonNops[0].Index, 0), IrValueKind.Integer, DefiningInstructionIndex: nonNops[0].Index);
            IrStackValue savedVal = new(allocateStableId(nonNops[1].Index, 0), IrValueKind.Integer, DefiningInstructionIndex: nonNops[1].Index);
            consumedMap[nonNops[0].Index] = [];
            producedMap[nonNops[0].Index] = [depthVal];
            consumedMap[nonNops[1].Index] = [];
            producedMap[nonNops[1].Index] = [savedVal];
            consumedMap[nonNops[2].Index] = [depthVal, savedVal];
            producedMap[nonNops[2].Index] = [];
        }

        if (function.BlocksById.TryGetValue(dropBlockId, out IrBasicBlock? dropBlock))
        {
            foreach (IrInstruction ins in dropBlock.Instructions)
            {
                if (ins.OpCode == OpCode.NOP)
                {
                    consumedMap[ins.Index] = [];
                    producedMap[ins.Index] = [];
                }
            }

            IrInstruction? dropIns = dropBlock.Instructions.FirstOrDefault(static i => i.OpCode == OpCode.DROP);
            if (dropIns is not null)
            {
                if (!inState.IsDynamicDepth && inState.EntryStack.Length > restoredDepth)
                {
                    consumedMap[dropIns.Index] = inState.EntryStack[restoredDepth..].ToArray();
                }
                else
                {
                    consumedMap[dropIns.Index] = [];
                }
                producedMap[dropIns.Index] = [];
            }

            consumedMap[dropBlock.Terminator.Index] = [];
            producedMap[dropBlock.Terminator.Index] = [];
        }
    }

    private static bool TryMatchRestoreLoop(
        IrFunction function,
        IrBasicBlock block,
        IReadOnlyDictionary<int, int> savedDepthBySlot,
        out int restoredDepth,
        out int resumeBlockId,
        out int dropBlockId)
    {
        restoredDepth = 0;
        resumeBlockId = -1;
        dropBlockId = -1;

        IrInstruction[] nonNops = block.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        if (nonNops.Length != 3 || nonNops[0].OpCode != OpCode.DEPTH)
            return false;

        if (!IrOpStackEffect.TryDecodeSlotAccess(nonNops[1].OpCode, nonNops[1].Operand.Span, out var kind, out bool isStore, out int slotIndex) ||
            kind != IrSlotKind.Local || isStore)
            return false;

        if (nonNops[2].OpCode is not (OpCode.JMPLE or OpCode.JMPLE_L) || !savedDepthBySlot.TryGetValue(slotIndex, out restoredDepth))
            return false;

        IrControlFlowEdge? taken = null;
        IrControlFlowEdge? fallthrough = null;
        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
        {
            if (edge.Kind == IrEdgeKind.ConditionalTrue)
                taken = edge;
            else if (edge.Kind == IrEdgeKind.ConditionalFalse)
                fallthrough = edge;
        }

        if (taken is null || fallthrough is null || !function.BlocksById.TryGetValue(fallthrough.Value.TargetBlockId, out IrBasicBlock? dropCandidate))
            return false;

        if (dropCandidate.PredecessorBlockIds.Count != 1 || dropCandidate.PredecessorBlockIds[0] != block.Id)
            return false;

        IrInstruction[] dropNonNops = dropCandidate.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        if (dropNonNops.Length != 2 || dropNonNops[0].OpCode != OpCode.DROP || !IrOpStackEffect.IsUnconditionalBranch(dropNonNops[1].OpCode))
            return false;

        if (dropCandidate.OutgoingEdges.Count != 1 || dropCandidate.OutgoingEdges[0].TargetBlockId != block.Id)
            return false;

        resumeBlockId = taken.Value.TargetBlockId;
        dropBlockId = dropCandidate.Id;
        return true;
    }
}
