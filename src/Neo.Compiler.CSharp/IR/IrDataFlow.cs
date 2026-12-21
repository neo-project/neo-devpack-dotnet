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
/// Holds Stack-SSA value definitions, consumed inputs, block-entry stack phi nodes, and Def-Use maps for an <see cref="IrFunction"/>.
/// </summary>
public sealed class IrFunctionDataFlow
{
    private readonly Dictionary<int, IReadOnlyList<IrStackValue>> _consumedByInstructionIndex;
    private readonly Dictionary<int, IReadOnlyList<IrStackValue>> _producedByInstructionIndex;
    private readonly Dictionary<int, IReadOnlyList<IrBlockStackPhi>> _phisByBlockId;
    private readonly Dictionary<int, List<IrInstruction>> _usesByValueId;

    internal IrFunctionDataFlow(
        IrFunction function,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedByInstructionIndex,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedByInstructionIndex,
        Dictionary<int, IReadOnlyList<IrBlockStackPhi>> phisByBlockId,
        Dictionary<int, List<IrInstruction>> usesByValueId)
    {
        Function = function;
        _consumedByInstructionIndex = consumedByInstructionIndex;
        _producedByInstructionIndex = producedByInstructionIndex;
        _phisByBlockId = phisByBlockId;
        _usesByValueId = usesByValueId;
    }

    public IrFunction Function { get; }

    public IReadOnlyList<IrStackValue> GetConsumedValues(IrInstruction instruction)
        => _consumedByInstructionIndex.TryGetValue(instruction.Index, out var list) ? list : [];

    public IReadOnlyList<IrStackValue> GetProducedValues(IrInstruction instruction)
        => _producedByInstructionIndex.TryGetValue(instruction.Index, out var list) ? list : [];

    public IReadOnlyList<IrBlockStackPhi> GetBlockPhis(int blockId)
        => _phisByBlockId.TryGetValue(blockId, out var list) ? list : [];

    public IReadOnlyList<IrInstruction> GetUses(int valueId)
        => _usesByValueId.TryGetValue(valueId, out var list) ? list : [];

    internal bool IsInstructionReachable(IrInstruction instruction)
        => _consumedByInstructionIndex.ContainsKey(instruction.Index);

    /// <summary>
    /// Infers the common non-null NeoVM <see cref="IrValueKind"/> returned by every reachable <c>RET</c>
    /// in <see cref="Function"/>, or <see cref="IrValueKind.Unknown"/> when void, dynamic, or heterogeneous.
    /// </summary>
    public IrValueKind InferReturnValueKind()
    {
        if (!Function.ReturnsValue)
            return IrValueKind.Unknown;

        bool sawRet = false;
        IrValueKind inferred = IrValueKind.Unknown;

        foreach (IrBasicBlock block in Function.BasicBlocks)
        {
            if (block.Instructions.Count == 0)
                continue;

            IrInstruction term = block.Terminator;
            if (!_consumedByInstructionIndex.TryGetValue(term.Index, out var consumed))
                continue;

            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is not null &&
                block.OutgoingEdges.Count == 0)
            {
                return IrValueKind.Unknown;
            }

            if (term.OpCode != OpCode.RET)
                continue;

            if (consumed.Count != 1 || consumed[0].Kind == IrValueKind.Unknown)
                return IrValueKind.Unknown;

            if (!sawRet)
            {
                inferred = consumed[0].Kind;
                sawRet = true;
            }
            else
            {
                inferred = inferred.Meet(consumed[0].Kind);
                if (inferred == IrValueKind.Unknown)
                    return IrValueKind.Unknown;
            }
        }

        return sawRet ? inferred : IrValueKind.Unknown;
    }
}

/// <summary>
/// Abstract type and constant summary held in a local or argument slot during <see cref="IrDataFlow"/> analysis.
/// </summary>
internal readonly record struct IrSlotValue(
    IrValueKind Kind,
    BigInteger? IntConstant = null,
    bool? BoolConstant = null)
{
    public static readonly IrSlotValue Unknown = new(IrValueKind.Unknown);
    public static readonly IrSlotValue Null = new(IrValueKind.Null);

    public static IrSlotValue FromStackValue(IrStackValue value) => new(
        value.Kind,
        value.Kind == IrValueKind.Integer ? value.IntConstant : null,
        value.Kind == IrValueKind.Boolean ? value.BoolConstant : null);

    public IrSlotValue Meet(IrSlotValue other)
    {
        IrValueKind metKind = Kind.Meet(other.Kind);
        BigInteger? metInt = metKind == IrValueKind.Integer && IntConstant.HasValue && IntConstant == other.IntConstant
            ? IntConstant
            : null;
        bool? metBool = metKind == IrValueKind.Boolean && BoolConstant.HasValue && BoolConstant == other.BoolConstant
            ? BoolConstant
            : null;
        return new IrSlotValue(metKind, metInt, metBool);
    }
}

/// <summary>
/// Reconstructs explicit Stack-SSA value flow, Def-Use chains, and abstract NeoVM <see cref="IrValueKind"/> types over an <see cref="IrFunction"/>.
/// </summary>
public static class IrDataFlow
{
    private sealed class BlockFlowState
    {
        public ImmutableArray<IrStackValue> EntryStack;
        public ImmutableArray<IrSlotValue> EntryLocals;
        public ImmutableArray<IrSlotValue> EntryArgs;
        public ImmutableDictionary<int, int> SavedDepths = ImmutableDictionary<int, int>.Empty;
        public int[]? PhiValueIds;
        public bool IsDynamicDepth;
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
            => new(nextValueId++, slotVal.Kind, slotVal.IntConstant, slotVal.BoolConstant, null, phiBlock);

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
            }
        };

        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap = [];
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap = [];
        HashSet<int> restoreDropBlocks = [];

        Queue<int> worklist = new();
        HashSet<int> inWorklist = [];
        void Enqueue(int targetId)
        {
            if (inWorklist.Add(targetId))
                worklist.Enqueue(targetId);
        }

        Enqueue(function.EntryBlock.Id);

        int iterationBudget = Math.Max(128, function.BasicBlocks.Count * 32);
        while (worklist.TryDequeue(out int blockId) && iterationBudget-- > 0)
        {
            inWorklist.Remove(blockId);
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            BlockFlowState inState = blockStates[blockId];
            if (restoreDropBlocks.Contains(blockId))
                continue;

            if (TryMatchRestoreLoop(function, block, inState.SavedDepths, out int restoredDepth, out int resumeBlockId, out int dropBlockId))
            {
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

                MergeIntoSuccessor(function, resumeBlockId, restoredStack, inState.EntryLocals, inState.EntryArgs, inState.SavedDepths, isDynamic: false, blockStates, Enqueue, ref nextValueId);
                continue;
            }

            List<IrStackValue> stack = [.. inState.EntryStack];
            IrSlotValue[] locals = inState.EntryLocals.ToArray();
            IrSlotValue[] args = inState.EntryArgs.ToArray();
            ImmutableDictionary<int, int> savedDepths = inState.SavedDepths;
            bool isDynamic = inState.IsDynamicDepth;
            int? topSavedDepth = null;

            foreach (IrInstruction instruction in block.Instructions)
            {
                ExecuteInstruction(
                    instruction,
                    function.ReturnsValue,
                    stack,
                    locals,
                    args,
                    ref isDynamic,
                    ref topSavedDepth,
                    ref savedDepths,
                    consumedMap,
                    producedMap,
                    AllocateStableId);
            }

            ImmutableArray<IrStackValue> outStack = [.. stack];
            ImmutableArray<IrSlotValue> outLocals = [.. locals];
            ImmutableArray<IrSlotValue> outArgs = [.. args];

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
                ImmutableDictionary<int, int> savedDepths = ImmutableDictionary<int, int>.Empty;
                bool isDynamic = true;
                int? topSavedDepth = null;

                foreach (IrInstruction instruction in block.Instructions)
                {
                    ExecuteInstruction(
                        instruction,
                        function.ReturnsValue,
                        stack,
                        locals,
                        args,
                        ref isDynamic,
                        ref topSavedDepth,
                        ref savedDepths,
                        consumedMap,
                        producedMap,
                        AllocateStableId);
                }
            }
        }

        Dictionary<int, IReadOnlyList<IrBlockStackPhi>> phisByBlock = [];
        foreach (var (blockId, state) in blockStates)
        {
            if (state.PhiValueIds is null || state.IsDynamicDepth)
                continue;

            List<IrBlockStackPhi> phis = [];
            for (int i = 0; i < state.EntryStack.Length && i < state.PhiValueIds.Length; i++)
            {
                if (state.EntryStack[i].PhiBlockId == blockId)
                    phis.Add(new IrBlockStackPhi(blockId, i, state.EntryStack[i]));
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
                    useList.Add(instruction);
                }
            }
        }

        return new IrFunctionDataFlow(function, consumedMap, producedMap, phisByBlock, usesByValueId);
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
        }
    }

    private static void MergeIntoSuccessor(
        IrFunction function,
        int targetBlockId,
        ImmutableArray<IrStackValue> incomingStack,
        ImmutableArray<IrSlotValue> incomingLocals,
        ImmutableArray<IrSlotValue> incomingArgs,
        ImmutableDictionary<int, int> incomingSavedDepths,
        bool isDynamic,
        Dictionary<int, BlockFlowState> blockStates,
        Action<int> enqueue,
        ref int nextValueId)
    {
        if (!function.BlocksById.ContainsKey(targetBlockId))
            return;

        if (!blockStates.TryGetValue(targetBlockId, out BlockFlowState? existing))
        {
            blockStates[targetBlockId] = new BlockFlowState
            {
                EntryStack = incomingStack,
                EntryLocals = incomingLocals,
                EntryArgs = incomingArgs,
                SavedDepths = incomingSavedDepths,
                IsDynamicDepth = isDynamic,
            };
            enqueue(targetBlockId);
            return;
        }

        bool changed = false;

        var mergedLocals = existing.EntryLocals.ToBuilder();
        for (int i = 0; i < mergedLocals.Count && i < incomingLocals.Length; i++)
        {
            IrSlotValue met = mergedLocals[i].Meet(incomingLocals[i]);
            if (met != mergedLocals[i])
            {
                mergedLocals[i] = met;
                changed = true;
            }
        }

        var mergedArgs = existing.EntryArgs.ToBuilder();
        for (int i = 0; i < mergedArgs.Count && i < incomingArgs.Length; i++)
        {
            IrSlotValue met = mergedArgs[i].Meet(incomingArgs[i]);
            if (met != mergedArgs[i])
            {
                mergedArgs[i] = met;
                changed = true;
            }
        }

        ImmutableDictionary<int, int> mergedSavedDepths = IntersectSavedDepths(existing.SavedDepths, incomingSavedDepths);
        if (mergedSavedDepths.Count != existing.SavedDepths.Count)
        {
            existing.SavedDepths = mergedSavedDepths;
            changed = true;
        }

        if (existing.IsDynamicDepth || isDynamic || existing.EntryStack.Length != incomingStack.Length)
        {
            if (!existing.IsDynamicDepth || !existing.EntryStack.IsEmpty)
            {
                existing.IsDynamicDepth = true;
                existing.EntryStack = ImmutableArray<IrStackValue>.Empty;
                changed = true;
            }
        }
        else
        {
            var stackBuilder = existing.EntryStack.ToBuilder();
            for (int i = 0; i < stackBuilder.Count; i++)
            {
                IrStackValue cur = stackBuilder[i];
                IrStackValue inc = incomingStack[i];
                if (cur.Id == inc.Id)
                {
                    IrValueKind metKind = cur.Kind.Meet(inc.Kind);
                    BigInteger? metInt = metKind == IrValueKind.Integer && cur.IntConstant.HasValue && cur.IntConstant == inc.IntConstant ? cur.IntConstant : null;
                    bool? metBool = metKind == IrValueKind.Boolean && cur.BoolConstant.HasValue && cur.BoolConstant == inc.BoolConstant ? cur.BoolConstant : null;
                    IrStackValue updatedVal = cur with { Kind = metKind, IntConstant = metInt, BoolConstant = metBool };
                    if (cur != updatedVal)
                    {
                        stackBuilder[i] = updatedVal;
                        changed = true;
                    }
                    continue;
                }

                existing.PhiValueIds ??= new int[existing.EntryStack.Length];
                int phiId = existing.PhiValueIds[i];
                if (phiId == 0 && cur.PhiBlockId != targetBlockId)
                {
                    phiId = nextValueId++;
                    existing.PhiValueIds[i] = phiId;
                }
                else if (cur.PhiBlockId == targetBlockId)
                {
                    phiId = cur.Id;
                }

                IrValueKind phiKind = cur.Kind.Meet(inc.Kind);
                BigInteger? phiInt = phiKind == IrValueKind.Integer && cur.IntConstant.HasValue && cur.IntConstant == inc.IntConstant ? cur.IntConstant : null;
                bool? phiBool = phiKind == IrValueKind.Boolean && cur.BoolConstant.HasValue && cur.BoolConstant == inc.BoolConstant ? cur.BoolConstant : null;

                IrStackValue mergedVal = new(phiId, phiKind, phiInt, phiBool, PhiBlockId: targetBlockId);
                if (cur != mergedVal)
                {
                    stackBuilder[i] = mergedVal;
                    changed = true;
                }
            }
            existing.EntryStack = stackBuilder.ToImmutable();
        }

        existing.EntryLocals = mergedLocals.ToImmutable();
        existing.EntryArgs = mergedArgs.ToImmutable();

        if (changed)
            enqueue(targetBlockId);
    }

    private static void ExecuteInstruction(
        IrInstruction instruction,
        bool returnsValue,
        List<IrStackValue> stack,
        IrSlotValue[] locals,
        IrSlotValue[] args,
        ref bool isDynamic,
        ref int? topSavedDepth,
        ref ImmutableDictionary<int, int> savedDepths,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap,
        Func<int, int, int> allocateStableId)
    {
        int ordinal = 0;
        int AllocateNext() => allocateStableId(instruction.Index, ordinal++);
        ExecuteInstructionCore(
            instruction,
            returnsValue,
            stack,
            locals,
            args,
            ref isDynamic,
            ref topSavedDepth,
            ref savedDepths,
            consumedMap,
            producedMap,
            AllocateNext);
    }

    private static void ExecuteInstructionCore(
        IrInstruction instruction,
        bool returnsValue,
        List<IrStackValue> stack,
        IrSlotValue[] locals,
        IrSlotValue[] args,
        ref bool isDynamic,
        ref int? topSavedDepth,
        ref ImmutableDictionary<int, int> savedDepths,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap,
        Func<int> allocateId)
    {
        OpCode op = instruction.OpCode;
        int defIdx = instruction.Index;
        int? previousSavedDepth = topSavedDepth;
        topSavedDepth = null;

        IrStackValue Fresh(IrValueKind kind, BigInteger? intConst = null, bool? boolConst = null)
            => new(allocateId(), kind, intConst, boolConst, DefiningInstructionIndex: defIdx);

        IrStackValue PopOne()
        {
            if (stack.Count > 0)
            {
                IrStackValue top = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                return top;
            }
            return new IrStackValue(allocateId(), IrValueKind.Unknown);
        }

        if (op == OpCode.INITSLOT)
        {
            List<IrStackValue> initConsumed = [.. stack];
            stack.Clear();
            consumedMap[defIdx] = initConsumed;
            producedMap[defIdx] = [];
            return;
        }

        if (op == OpCode.RET)
        {
            consumedMap[defIdx] = returnsValue && !isDynamic && stack.Count >= 1
                ? [stack[^1]]
                : [];
            producedMap[defIdx] = [];
            return;
        }

        if (op == OpCode.CLEAR)
        {
            List<IrStackValue> clearConsumed = [.. stack];
            stack.Clear();
            isDynamic = false;
            consumedMap[defIdx] = clearConsumed;
            producedMap[defIdx] = [];
            return;
        }

        if (op == OpCode.DEPTH)
        {
            // EvaluationStack is shared across call frames on NeoVM, so DEPTH's absolute runtime
            // integer value depends on the caller's stack depth and must not carry an IntConstant.
            // Track only the relative stack depth for matching compiler depth-restore loops.
            if (!isDynamic)
                topSavedDepth = stack.Count;
            IrStackValue val = Fresh(IrValueKind.Integer, intConst: null);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (IrOpStackEffect.TryDecodePushInteger(op, instruction.Operand.Span, out BigInteger pushedInt))
        {
            IrStackValue val = Fresh(IrValueKind.Integer, intConst: pushedInt);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op is OpCode.PUSHT or OpCode.PUSHF)
        {
            IrStackValue val = Fresh(IrValueKind.Boolean, boolConst: op == OpCode.PUSHT);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op == OpCode.PUSHNULL)
        {
            IrStackValue val = Fresh(IrValueKind.Null);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op == OpCode.PUSHA)
        {
            IrStackValue val = Fresh(IrValueKind.Pointer);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op is OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4)
        {
            IrStackValue val = Fresh(IrValueKind.ByteString);
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var slotKind, out bool isStore, out int slotIndex))
        {
            if (isStore)
            {
                IrStackValue stored = PopOne();
                if (slotKind == IrSlotKind.Local)
                {
                    if (slotIndex >= 0 && slotIndex < locals.Length)
                        locals[slotIndex] = IrSlotValue.FromStackValue(stored);
                    savedDepths = previousSavedDepth is int sd
                        ? savedDepths.SetItem(slotIndex, sd)
                        : savedDepths.Remove(slotIndex);
                }
                else if (slotKind == IrSlotKind.Argument && slotIndex >= 0 && slotIndex < args.Length)
                {
                    args[slotIndex] = IrSlotValue.FromStackValue(stored);
                }

                consumedMap[defIdx] = [stored];
                producedMap[defIdx] = [];
            }
            else
            {
                IrSlotValue loadedSlot = slotKind switch
                {
                    IrSlotKind.Local when slotIndex >= 0 && slotIndex < locals.Length => locals[slotIndex],
                    IrSlotKind.Argument when slotIndex >= 0 && slotIndex < args.Length => args[slotIndex],
                    _ => IrSlotValue.Unknown,
                };
                IrStackValue loaded = Fresh(loadedSlot.Kind, loadedSlot.IntConstant, loadedSlot.BoolConstant);
                stack.Add(loaded);
                consumedMap[defIdx] = [];
                producedMap[defIdx] = [loaded];
            }
            return;
        }

        // Stack permutations preserve existing SSA value identities where appropriate.
        switch (op)
        {
            case OpCode.DUP:
                {
                    IrStackValue a = PopOne();
                    stack.Add(a);
                    stack.Add(a);
                    consumedMap[defIdx] = [a];
                    producedMap[defIdx] = [a, a];
                    return;
                }
            case OpCode.OVER:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(a);
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [a, b, a];
                    return;
                }
            case OpCode.SWAP:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [b, a];
                    return;
                }
            case OpCode.TUCK:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    stack.Add(a);
                    stack.Add(b);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [b, a, b];
                    return;
                }
            case OpCode.NIP:
                {
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    consumedMap[defIdx] = [a, b];
                    producedMap[defIdx] = [b];
                    return;
                }
            case OpCode.ROT:
                {
                    IrStackValue c = PopOne();
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(b);
                    stack.Add(c);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b, c];
                    producedMap[defIdx] = [b, c, a];
                    return;
                }
            case OpCode.REVERSE3:
                {
                    IrStackValue c = PopOne();
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(c);
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b, c];
                    producedMap[defIdx] = [c, b, a];
                    return;
                }
            case OpCode.REVERSE4:
                {
                    IrStackValue d = PopOne();
                    IrStackValue c = PopOne();
                    IrStackValue b = PopOne();
                    IrStackValue a = PopOne();
                    stack.Add(d);
                    stack.Add(c);
                    stack.Add(b);
                    stack.Add(a);
                    consumedMap[defIdx] = [a, b, c, d];
                    producedMap[defIdx] = [d, c, b, a];
                    return;
                }
        }

        // Calls and variable-count operations
        if (op is OpCode.CALL or OpCode.CALL_L or OpCode.CALLT or OpCode.SYSCALL or OpCode.CALLA)
        {
            if (instruction.CallSignature is { } sig)
            {
                int popCount = op == OpCode.CALLA ? 1 + sig.ArgumentCount : sig.ArgumentCount;
                IrStackValue[] argsConsumed = PopMany(stack, popCount, allocateId);
                consumedMap[defIdx] = argsConsumed;
                if (sig.ReturnsValue)
                {
                    IrStackValue ret = Fresh(sig.ReturnValueKind);
                    stack.Add(ret);
                    producedMap[defIdx] = [ret];
                }
                else
                {
                    producedMap[defIdx] = [];
                }
            }
            else
            {
                List<IrStackValue> consumed = [.. stack];
                if (op == OpCode.CALLA && consumed.Count == 0)
                    consumed.Add(PopOne());
                isDynamic = true;
                stack.Clear();
                consumedMap[defIdx] = consumed;
                producedMap[defIdx] = [];
            }
            return;
        }

        if (op is OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP)
        {
            IrStackValue countVal = PopOne();
            IrValueKind resultKind = op switch
            {
                OpCode.PACK => IrValueKind.Array,
                OpCode.PACKSTRUCT => IrValueKind.Struct,
                _ => IrValueKind.Map,
            };

            if (countVal.IntConstant is { } count && count >= 0 && count <= 1024)
            {
                int itemCount = op == OpCode.PACKMAP ? 2 * (int)count : (int)count;
                IrStackValue[] items = PopMany(stack, itemCount, allocateId);
                IrStackValue packed = Fresh(resultKind);
                stack.Add(packed);
                consumedMap[defIdx] = [.. items, countVal];
                producedMap[defIdx] = [packed];
            }
            else
            {
                List<IrStackValue> consumed = [.. stack, countVal];
                isDynamic = true;
                stack.Clear();
                IrStackValue packed = Fresh(resultKind);
                stack.Add(packed);
                consumedMap[defIdx] = consumed;
                producedMap[defIdx] = [packed];
            }
            return;
        }

        if (op == OpCode.PICK)
        {
            IrStackValue indexVal = PopOne();
            if (indexVal.IntConstant is { } idx && idx >= 0 && idx < stack.Count)
            {
                IrStackValue picked = stack[stack.Count - 1 - (int)idx];
                stack.Add(picked);
                consumedMap[defIdx] = [picked, indexVal];
                producedMap[defIdx] = [picked];
            }
            else
            {
                List<IrStackValue> consumed = [.. stack, indexVal];
                IrStackValue picked = Fresh(IrValueKind.Unknown);
                stack.Add(picked);
                consumedMap[defIdx] = consumed;
                producedMap[defIdx] = [picked];
            }
            return;
        }

        if (op is OpCode.ROLL or OpCode.XDROP or OpCode.REVERSEN or OpCode.UNPACK)
        {
            IrStackValue top = PopOne();
            List<IrStackValue> consumed = [.. stack, top];
            isDynamic = true;
            stack.Clear();
            consumedMap[defIdx] = consumed;
            producedMap[defIdx] = [];
            return;
        }

        if (!IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect effect))
        {
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [];
            return;
        }

        IrStackValue[] inputs = PopMany(stack, effect.PopCount, allocateId);
        consumedMap[defIdx] = inputs;

        if (effect.PushCount == 0)
        {
            producedMap[defIdx] = [];
            return;
        }

        IrStackValue result = EvaluateResultValue(instruction, inputs, Fresh);
        stack.Add(result);
        producedMap[defIdx] = [result];
    }

    private static IrStackValue[] PopMany(List<IrStackValue> stack, int count, Func<int> allocateId)
    {
        if (count <= 0)
            return [];

        IrStackValue[] result = new IrStackValue[count];
        for (int i = count - 1; i >= 0; i--)
        {
            if (stack.Count > 0)
            {
                result[i] = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                result[i] = new IrStackValue(allocateId(), IrValueKind.Unknown);
            }
        }
        return result;
    }

    private static BigInteger? CheckedNeoVmInteger(BigInteger value)
        => IrOpStackEffect.FitsNeoVmInteger(value) ? value : null;

    private static IrStackValue EvaluateResultValue(
        IrInstruction instruction,
        IrStackValue[] inputs,
        Func<IrValueKind, BigInteger?, bool?, IrStackValue> fresh)
    {
        OpCode op = instruction.OpCode;
        switch (op)
        {
            case OpCode.NEWARRAY0:
            case OpCode.NEWARRAY:
            case OpCode.NEWARRAY_T:
            case OpCode.KEYS:
            case OpCode.VALUES:
                return fresh(IrValueKind.Array, null, null);

            case OpCode.NEWSTRUCT0:
            case OpCode.NEWSTRUCT:
                return fresh(IrValueKind.Struct, null, null);

            case OpCode.NEWMAP:
                return fresh(IrValueKind.Map, null, null);

            case OpCode.NEWBUFFER:
            case OpCode.CAT:
            case OpCode.SUBSTR:
            case OpCode.LEFT:
            case OpCode.RIGHT:
                return fresh(IrValueKind.Buffer, null, null);

            case OpCode.CONVERT:
                if (instruction.Operand.Length >= 1)
                {
                    StackItemType targetType = (StackItemType)instruction.Operand.Span[0];
                    IrValueKind kind = IrValueKindExtensions.FromStackItemType(targetType);
                    if (kind == IrValueKind.Boolean && inputs.Length == 1 && inputs[0].TryGetTruthiness(out bool truthy))
                        return fresh(IrValueKind.Boolean, null, truthy);
                    if (kind == IrValueKind.Integer && inputs.Length == 1 && inputs[0].IntConstant.HasValue)
                        return fresh(IrValueKind.Integer, inputs[0].IntConstant, null);
                    return fresh(kind, null, null);
                }
                return fresh(IrValueKind.Unknown, null, null);

            case OpCode.ISNULL:
                if (inputs.Length == 1 && inputs[0].Kind != IrValueKind.Unknown)
                    return fresh(IrValueKind.Boolean, null, inputs[0].Kind == IrValueKind.Null);
                return fresh(IrValueKind.Boolean, null, null);

            case OpCode.NOT:
                if (inputs.Length == 1 && inputs[0].TryGetTruthiness(out bool inTruth))
                    return fresh(IrValueKind.Boolean, null, !inTruth);
                return fresh(IrValueKind.Boolean, null, null);

            case OpCode.NZ:
                if (inputs is [{ IntConstant: { } nzConst }])
                    return fresh(IrValueKind.Boolean, null, nzConst != BigInteger.Zero);
                if (inputs is [{ BoolConstant: { } nzBool }])
                    return fresh(IrValueKind.Boolean, null, nzBool);
                return fresh(IrValueKind.Boolean, null, null);

            case OpCode.ISTYPE:
                if (instruction.Operand.Length >= 1 &&
                    inputs is [{ Kind: var isTypeKind }] &&
                    isTypeKind != IrValueKind.Unknown)
                {
                    StackItemType targetType = (StackItemType)instruction.Operand.Span[0];
                    if (targetType != StackItemType.Any)
                    {
                        bool matched = isTypeKind != IrValueKind.Null &&
                            isTypeKind == IrValueKindExtensions.FromStackItemType(targetType);
                        return fresh(IrValueKind.Boolean, null, matched);
                    }
                }
                return fresh(IrValueKind.Boolean, null, null);

            case OpCode.BOOLAND:
            case OpCode.BOOLOR:
            case OpCode.EQUAL:
            case OpCode.NOTEQUAL:
            case OpCode.NUMEQUAL:
            case OpCode.NUMNOTEQUAL:
            case OpCode.LT:
            case OpCode.LE:
            case OpCode.GT:
            case OpCode.GE:
            case OpCode.WITHIN:
            case OpCode.HASKEY:
                return EvaluateComparisonOrBoolean(op, inputs, fresh);

            case OpCode.INC:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } inc }] ? CheckedNeoVmInteger(inc + 1) : null, null);
            case OpCode.DEC:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } dec }] ? CheckedNeoVmInteger(dec - 1) : null, null);
            case OpCode.NEGATE:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } neg }] ? CheckedNeoVmInteger(-neg) : null, null);
            case OpCode.ABS:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } abs }] ? CheckedNeoVmInteger(BigInteger.Abs(abs)) : null, null);
            case OpCode.SIGN:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } sgn }] ? sgn.Sign : null, null);
            case OpCode.INVERT:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } inv }] ? CheckedNeoVmInteger(~inv) : null, null);

            case OpCode.ADD:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a1 }, { IntConstant: { } b1 }] ? CheckedNeoVmInteger(a1 + b1) : null, null);
            case OpCode.SUB:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a2 }, { IntConstant: { } b2 }] ? CheckedNeoVmInteger(a2 - b2) : null, null);
            case OpCode.MUL:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a3 }, { IntConstant: { } b3 }] &&
                    a3.GetByteCount() + b3.GetByteCount() <= 33 ? CheckedNeoVmInteger(a3 * b3) : null, null);
            case OpCode.DIV:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } d1 }, { IntConstant: { } d2 }] && !d2.IsZero
                    ? CheckedNeoVmInteger(BigInteger.Divide(d1, d2)) : null, null);
            case OpCode.MOD:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } m1 }, { IntConstant: { } m2 }] && !m2.IsZero
                    ? CheckedNeoVmInteger(BigInteger.Remainder(m1, m2)) : null, null);
            case OpCode.AND:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a4 }, { IntConstant: { } b4 }] ? CheckedNeoVmInteger(a4 & b4) : null, null);
            case OpCode.OR:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a5 }, { IntConstant: { } b5 }] ? CheckedNeoVmInteger(a5 | b5) : null, null);
            case OpCode.XOR:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a6 }, { IntConstant: { } b6 }] ? CheckedNeoVmInteger(a6 ^ b6) : null, null);
            case OpCode.MIN:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } min1 }, { IntConstant: { } min2 }] ? CheckedNeoVmInteger(BigInteger.Min(min1, min2)) : null, null);
            case OpCode.MAX:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } max1 }, { IntConstant: { } max2 }] ? CheckedNeoVmInteger(BigInteger.Max(max1, max2)) : null, null);

            case OpCode.SIZE:
            case OpCode.SQRT:
            case OpCode.POW:
            case OpCode.SHL:
            case OpCode.SHR:
            case OpCode.MODMUL:
            case OpCode.MODPOW:
                return fresh(IrValueKind.Integer, null, null);

            default:
                return fresh(IrValueKind.Unknown, null, null);
        }
    }

    private static IrStackValue EvaluateComparisonOrBoolean(
        OpCode op,
        IrStackValue[] inputs,
        Func<IrValueKind, BigInteger?, bool?, IrStackValue> fresh)
    {
        if (inputs is [{ IntConstant: { } l }, { IntConstant: { } r }])
        {
            bool? folded = op switch
            {
                OpCode.NUMEQUAL or OpCode.EQUAL => l == r,
                OpCode.NUMNOTEQUAL or OpCode.NOTEQUAL => l != r,
                OpCode.LT => l < r,
                OpCode.LE => l <= r,
                OpCode.GT => l > r,
                OpCode.GE => l >= r,
                _ => null,
            };
            if (folded.HasValue)
                return fresh(IrValueKind.Boolean, null, folded);
        }

        if (inputs is [{ BoolConstant: { } bl }, { BoolConstant: { } br }])
        {
            if (op == OpCode.EQUAL)
                return fresh(IrValueKind.Boolean, null, bl == br);
            if (op == OpCode.NOTEQUAL)
                return fresh(IrValueKind.Boolean, null, bl != br);
        }

        if (inputs.Length == 2 &&
            inputs[0].Kind != IrValueKind.Unknown &&
            inputs[1].Kind != IrValueKind.Unknown &&
            (inputs[0].Kind == IrValueKind.Null || inputs[1].Kind == IrValueKind.Null))
        {
            bool bothNull = inputs[0].Kind == IrValueKind.Null && inputs[1].Kind == IrValueKind.Null;
            if (op == OpCode.EQUAL)
                return fresh(IrValueKind.Boolean, null, bothNull);
            if (op == OpCode.NOTEQUAL)
                return fresh(IrValueKind.Boolean, null, !bothNull);
        }

        if (inputs.Length == 2 && inputs[0].TryGetTruthiness(out bool b0) && inputs[1].TryGetTruthiness(out bool b1))
        {
            if (op == OpCode.BOOLAND)
                return fresh(IrValueKind.Boolean, null, b0 && b1);
            if (op == OpCode.BOOLOR)
                return fresh(IrValueKind.Boolean, null, b0 || b1);
        }

        return fresh(IrValueKind.Boolean, null, null);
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
