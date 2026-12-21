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
    private readonly Dictionary<int, int> _entryStackDepthByBlockId;

    internal IrFunctionDataFlow(
        IrFunction function,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedByInstructionIndex,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedByInstructionIndex,
        Dictionary<int, IReadOnlyList<IrBlockStackPhi>> phisByBlockId,
        Dictionary<int, List<IrInstruction>> usesByValueId,
        Dictionary<int, int> entryStackDepthByBlockId)
    {
        Function = function;
        _consumedByInstructionIndex = consumedByInstructionIndex;
        _producedByInstructionIndex = producedByInstructionIndex;
        _phisByBlockId = phisByBlockId;
        _usesByValueId = usesByValueId;
        _entryStackDepthByBlockId = entryStackDepthByBlockId;
    }

    public IrFunction Function { get; }

    internal int? GetBlockEntryStackDepth(int blockId)
        => _entryStackDepthByBlockId.TryGetValue(blockId, out int depth) ? depth : null;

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
/// Abstract type, constant, and signed-integer range summary held in a local or argument slot during <see cref="IrDataFlow"/> analysis.
/// </summary>
internal readonly record struct IrSlotValue(
    IrValueKind Kind,
    BigInteger? IntConstant = null,
    bool? BoolConstant = null,
    IrIntRange? IntRange = null,
    bool KnownNonNull = false,
    IrByteStringConstant? ByteStringConstant = null,
    IrFunction? PointerTarget = null)
{
    public static readonly IrSlotValue Unknown = new(IrValueKind.Unknown);
    public static readonly IrSlotValue Null = new(IrValueKind.Null);

    public bool IsKnownNonNull => KnownNonNull || (Kind != IrValueKind.Unknown && Kind != IrValueKind.Null);

    public IrIntRange? EffectiveIntRange => IntConstant.HasValue ? IrIntRange.Exact(IntConstant.Value) : IntRange;

    public static IrSlotValue FromStackValue(IrStackValue value)
    {
        BigInteger? intConst = value.Kind == IrValueKind.Integer ? value.IntConstant : null;
        IrIntRange? intRange = value.Kind == IrValueKind.Integer && !intConst.HasValue ? value.IntRange : null;
        bool? boolConst = value.Kind == IrValueKind.Boolean ? value.BoolConstant : null;
        IrByteStringConstant? bsConst = value.Kind == IrValueKind.ByteString ? value.ByteStringConstant : null;
        IrFunction? ptrTarget = value.Kind == IrValueKind.Pointer ? value.PointerTarget : null;
        bool nonNull = value.Kind == IrValueKind.Unknown && value.IsKnownNonNull;
        return new IrSlotValue(value.Kind, intConst, boolConst, intRange, nonNull, bsConst, ptrTarget);
    }

    public IrSlotValue Meet(IrSlotValue other, bool widen = false)
    {
        IrValueKind metKind = Kind.Meet(other.Kind);
        BigInteger? metInt = metKind == IrValueKind.Integer && IntConstant.HasValue && IntConstant == other.IntConstant
            ? IntConstant
            : null;
        IrIntRange? metRange = null;
        if (metKind == IrValueKind.Integer && !metInt.HasValue &&
            EffectiveIntRange is { } r1 && other.EffectiveIntRange is { } r2)
        {
            IrIntRange joined = widen ? r1.WidenJoin(r2) : r1.Join(r2);
            if (joined.IsConstant)
                metInt = joined.Min;
            else
                metRange = joined;
        }
        bool? metBool = metKind == IrValueKind.Boolean && BoolConstant.HasValue && BoolConstant == other.BoolConstant
            ? BoolConstant
            : null;
        IrByteStringConstant? metBs = metKind == IrValueKind.ByteString && ByteStringConstant.HasValue && ByteStringConstant == other.ByteStringConstant
            ? ByteStringConstant
            : null;
        IrFunction? metPtr = metKind == IrValueKind.Pointer && PointerTarget is not null && ReferenceEquals(PointerTarget, other.PointerTarget)
            ? PointerTarget
            : null;
        bool metNonNull = metKind == IrValueKind.Unknown && IsKnownNonNull && other.IsKnownNonNull;
        return new IrSlotValue(metKind, metInt, metBool, metRange, metNonNull, metBs, metPtr);
    }
}

/// <summary>
/// Reconstructs explicit Stack-SSA value flow, Def-Use chains, abstract NeoVM <see cref="IrValueKind"/> types,
/// signed integer intervals, and path-sensitive branch narrowings over an <see cref="IrFunction"/>.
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
            int[] localGen = new int[locals.Length];
            int[] argGen = new int[args.Length];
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
                    localGen,
                    argGen,
                    ref isDynamic,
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
                ? TryEvaluateStaticBranchTaken(terminator.OpCode, consumedMap[terminator.Index])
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
                int[] localGen = new int[locals.Length];
                int[] argGen = new int[args.Length];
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
                        localGen,
                        argGen,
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

        Dictionary<int, int> entryStackDepthByBlockId = [];
        foreach (var (blockId, state) in blockStates)
        {
            if (!state.IsDynamicDepth)
                entryStackDepthByBlockId[blockId] = state.EntryStack.Length;
        }

        return new IrFunctionDataFlow(function, consumedMap, producedMap, phisByBlock, usesByValueId, entryStackDepthByBlockId);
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
        if (!function.BlocksById.TryGetValue(targetBlockId, out IrBasicBlock? targetBlock))
            return;

        ImmutableArray<IrStackValue> cleanIncomingStack = StripStackMetadata(incomingStack);

        if (!blockStates.TryGetValue(targetBlockId, out BlockFlowState? existing))
        {
            blockStates[targetBlockId] = new BlockFlowState
            {
                EntryStack = cleanIncomingStack,
                EntryLocals = incomingLocals,
                EntryArgs = incomingArgs,
                SavedDepths = incomingSavedDepths,
                IsDynamicDepth = isDynamic,
            };
            enqueue(targetBlockId);
            return;
        }

        // Single-predecessor non-entry blocks (e.g. loop bodies and if/else arms) are not CFG join points:
        // propagate the single predecessor's narrowed edge state directly instead of widening across re-visits.
        bool isSinglePredecessorBlock =
            targetBlockId != function.EntryBlock.Id &&
            targetBlock.PredecessorBlockIds.Count == 1 &&
            targetBlock.PredecessorBlockIds[0] != targetBlockId;

        if (isSinglePredecessorBlock)
        {
            ImmutableArray<IrStackValue> nextStack = isDynamic ? ImmutableArray<IrStackValue>.Empty : cleanIncomingStack;
            bool singleChanged =
                existing.IsDynamicDepth != isDynamic ||
                !existing.EntryLocals.SequenceEqual(incomingLocals) ||
                !existing.EntryArgs.SequenceEqual(incomingArgs) ||
                !SavedDepthsEqual(existing.SavedDepths, incomingSavedDepths) ||
                !existing.EntryStack.SequenceEqual(nextStack);

            if (singleChanged)
            {
                existing.IsDynamicDepth = isDynamic;
                existing.EntryStack = nextStack;
                existing.EntryLocals = incomingLocals;
                existing.EntryArgs = incomingArgs;
                existing.SavedDepths = incomingSavedDepths;
                enqueue(targetBlockId);
            }
            return;
        }

        bool changed = false;
        bool widen = existing.MergeCount >= 2;

        var mergedLocals = existing.EntryLocals.ToBuilder();
        for (int i = 0; i < mergedLocals.Count && i < incomingLocals.Length; i++)
        {
            IrSlotValue met = mergedLocals[i].Meet(incomingLocals[i], widen);
            if (met != mergedLocals[i])
            {
                mergedLocals[i] = met;
                changed = true;
            }
        }

        var mergedArgs = existing.EntryArgs.ToBuilder();
        for (int i = 0; i < mergedArgs.Count && i < incomingArgs.Length; i++)
        {
            IrSlotValue met = mergedArgs[i].Meet(incomingArgs[i], widen);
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
                IrStackValue inc = incomingStack[i].StripBlockLocalMetadata();
                if (cur.Id == inc.Id)
                {
                    IrStackValue updatedVal = MeetStackValues(cur, inc, cur.Id, cur.DefiningInstructionIndex, cur.PhiBlockId, widen);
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

                IrStackValue mergedVal = MeetStackValues(cur, inc, phiId, definingInstructionIndex: null, phiBlockId: targetBlockId, widen);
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
        {
            existing.MergeCount++;
            enqueue(targetBlockId);
        }
    }

    private static IrStackValue MeetStackValues(
        IrStackValue cur,
        IrStackValue inc,
        int id,
        int? definingInstructionIndex,
        int? phiBlockId,
        bool widen)
    {
        IrValueKind metKind = cur.Kind.Meet(inc.Kind);
        BigInteger? metInt = metKind == IrValueKind.Integer && cur.IntConstant.HasValue && cur.IntConstant == inc.IntConstant
            ? cur.IntConstant
            : null;
        IrIntRange? metRange = null;
        if (metKind == IrValueKind.Integer && !metInt.HasValue &&
            cur.EffectiveIntRange is { } r1 && inc.EffectiveIntRange is { } r2)
        {
            IrIntRange joined = widen ? r1.WidenJoin(r2) : r1.Join(r2);
            if (joined.IsConstant)
                metInt = joined.Min;
            else
                metRange = joined;
        }
        bool? metBool = metKind == IrValueKind.Boolean && cur.BoolConstant.HasValue && cur.BoolConstant == inc.BoolConstant
            ? cur.BoolConstant
            : null;
        IrByteStringConstant? metBs = metKind == IrValueKind.ByteString && cur.ByteStringConstant.HasValue && cur.ByteStringConstant == inc.ByteStringConstant
            ? cur.ByteStringConstant
            : null;
        IrFunction? metPtr = metKind == IrValueKind.Pointer && cur.PointerTarget is not null && ReferenceEquals(cur.PointerTarget, inc.PointerTarget)
            ? cur.PointerTarget
            : null;
        bool metNonNull = metKind == IrValueKind.Unknown && cur.IsKnownNonNull && inc.IsKnownNonNull;
        return new IrStackValue(id, metKind, metInt, metBool, definingInstructionIndex, phiBlockId, metRange, metNonNull)
        {
            ByteStringConstant = metBs,
            PointerTarget = metPtr,
        };
    }

    private static ImmutableArray<IrStackValue> StripStackMetadata(ImmutableArray<IrStackValue> stack)
    {
        if (stack.IsEmpty)
            return ImmutableArray<IrStackValue>.Empty;
        ImmutableArray<IrStackValue>.Builder? builder = null;
        for (int i = 0; i < stack.Length; i++)
        {
            IrStackValue stripped = stack[i].StripBlockLocalMetadata();
            if (stripped != stack[i])
            {
                builder ??= stack.ToBuilder();
                builder[i] = stripped;
            }
        }
        return builder is null ? stack : builder.ToImmutable();
    }

    private static bool SavedDepthsEqual(ImmutableDictionary<int, int> left, ImmutableDictionary<int, int> right)
    {
        if (left.Count != right.Count)
            return false;
        foreach (var (k, v) in left)
        {
            if (!right.TryGetValue(k, out int rv) || rv != v)
                return false;
        }
        return true;
    }

    private static ImmutableArray<IrStackValue> StripStackMetadata(List<IrStackValue> stack)
    {
        if (stack.Count == 0)
            return ImmutableArray<IrStackValue>.Empty;
        var builder = ImmutableArray.CreateBuilder<IrStackValue>(stack.Count);
        for (int i = 0; i < stack.Count; i++)
            builder.Add(stack[i].StripBlockLocalMetadata());
        return builder.MoveToImmutable();
    }

    private static bool? TryEvaluateStaticBranchTaken(OpCode branchOp, IReadOnlyList<IrStackValue> consumed)
    {
        if (IrOpStackEffect.IsSinglePredicateBranch(branchOp) &&
            consumed is [var cond] &&
            cond.TryGetTruthiness(out bool truthy))
        {
            return (branchOp is OpCode.JMPIF or OpCode.JMPIF_L) ? truthy : !truthy;
        }

        if (IrOpStackEffect.IsRelationalBranch(branchOp) &&
            consumed is [{ Kind: IrValueKind.Integer or IrValueKind.Boolean, EffectiveIntRange: { } lr },
            { Kind: IrValueKind.Integer or IrValueKind.Boolean, EffectiveIntRange: { } rr }])
        {
            return TryEvaluateRelationalComparison(branchOp, lr, rr);
        }

        return null;
    }

    private static (ImmutableArray<IrStackValue> Stack, ImmutableArray<IrSlotValue> Locals, ImmutableArray<IrSlotValue> Args) NarrowBranchEdge(
        OpCode branchOp,
        IReadOnlyList<IrStackValue> consumed,
        bool isTakenEdge,
        ImmutableArray<IrStackValue> outStack,
        ImmutableArray<IrSlotValue> outLocals,
        ImmutableArray<IrSlotValue> outArgs,
        int[] localGen,
        int[] argGen)
    {
        ImmutableArray<IrStackValue>.Builder? stackBuilder = null;
        ImmutableArray<IrSlotValue>.Builder? localsBuilder = null;
        ImmutableArray<IrSlotValue>.Builder? argsBuilder = null;

        bool SlotGenerationValid(IrSlotRef slot) => slot.Kind switch
        {
            IrSlotKind.Local => slot.Index >= 0 && slot.Index < localGen.Length && localGen[slot.Index] == slot.Generation,
            IrSlotKind.Argument => slot.Index >= 0 && slot.Index < argGen.Length && argGen[slot.Index] == slot.Generation,
            _ => false,
        };

        void NarrowSlot(IrSlotRef? slotRef, Func<IrSlotValue, IrSlotValue> transform)
        {
            if (slotRef is not { } slot || !SlotGenerationValid(slot))
                return;

            if (slot.Kind == IrSlotKind.Local)
            {
                IrSlotValue cur = localsBuilder is not null ? localsBuilder[slot.Index] : outLocals[slot.Index];
                IrSlotValue next = transform(cur);
                if (next != cur)
                {
                    localsBuilder ??= outLocals.ToBuilder();
                    localsBuilder[slot.Index] = next;
                }
            }
            else if (slot.Kind == IrSlotKind.Argument)
            {
                IrSlotValue cur = argsBuilder is not null ? argsBuilder[slot.Index] : outArgs[slot.Index];
                IrSlotValue next = transform(cur);
                if (next != cur)
                {
                    argsBuilder ??= outArgs.ToBuilder();
                    argsBuilder[slot.Index] = next;
                }
            }
        }

        void NarrowStackValueId(int? valueId, Func<IrStackValue, IrStackValue> transform)
        {
            if (valueId is not int id || outStack.IsEmpty)
                return;

            for (int i = 0; i < outStack.Length; i++)
            {
                IrStackValue cur = stackBuilder is not null ? stackBuilder[i] : outStack[i];
                if (cur.Id != id)
                    continue;
                IrStackValue next = transform(cur);
                if (next != cur)
                {
                    stackBuilder ??= outStack.ToBuilder();
                    stackBuilder[i] = next;
                }
            }
        }

        void ApplyPredicate(IrBranchPredicate predicate)
        {
            switch (predicate.Kind)
            {
                case IrBranchPredicateKind.IsNull:
                    NarrowSlot(predicate.TargetSlot, static s => s.Kind is IrValueKind.Unknown or IrValueKind.Null ? IrSlotValue.Null : s);
                    NarrowStackValueId(predicate.TargetValueId, static v => v.Kind is IrValueKind.Unknown or IrValueKind.Null
                        ? v with { Kind = IrValueKind.Null, IntConstant = null, BoolConstant = null, IntRange = null, KnownNonNull = false, ByteStringConstant = null }
                        : v);
                    break;

                case IrBranchPredicateKind.IsNotNull:
                    NarrowSlot(predicate.TargetSlot, static s => s.Kind == IrValueKind.Unknown && !s.KnownNonNull ? s with { KnownNonNull = true } : s);
                    NarrowStackValueId(predicate.TargetValueId, static v => v.Kind == IrValueKind.Unknown && !v.KnownNonNull ? v with { KnownNonNull = true } : v);
                    break;

                default:
                    if (predicate.CompareRange is not { } cmpRange)
                        break;

                    if (predicate.CompareToSize)
                    {
                        IrIntRange? boundFromSize = TryDeriveIntRangeFromSizeConstraint(predicate.Kind, cmpRange);
                        if (boundFromSize is { } sizeBound)
                        {
                            NarrowSlot(predicate.TargetSlot, s => IntersectSlotIntRange(s, sizeBound));
                            NarrowStackValueId(predicate.TargetValueId, v => IntersectStackIntRange(v, sizeBound));
                        }
                    }
                    else
                    {
                        NarrowSlot(predicate.TargetSlot, s => ApplyRelationalRangeConstraintToSlot(s, predicate.Kind, cmpRange));
                        NarrowStackValueId(predicate.TargetValueId, v => ApplyRelationalRangeConstraintToStack(v, predicate.Kind, cmpRange));
                    }
                    break;
            }
        }

        if (IrOpStackEffect.IsSinglePredicateBranch(branchOp) && consumed is [var cond])
        {
            bool condIsTruthy = (branchOp is OpCode.JMPIF or OpCode.JMPIF_L) == isTakenEdge;
            if (cond.Predicate is { } pred)
            {
                ApplyPredicate(condIsTruthy ? pred : pred.Negate());
            }
            else
            {
                NarrowSlot(cond.SourceSlot, s =>
                {
                    if (s.Kind == IrValueKind.Boolean)
                        return s with { BoolConstant = condIsTruthy };
                    if (s.Kind == IrValueKind.Integer && !condIsTruthy)
                        return new IrSlotValue(IrValueKind.Integer, IntConstant: BigInteger.Zero);
                    if (s.Kind == IrValueKind.Unknown && condIsTruthy && !s.KnownNonNull)
                        return s with { KnownNonNull = true };
                    return s;
                });
                NarrowStackValueId(cond.Id, v =>
                {
                    if (v.Kind == IrValueKind.Boolean)
                        return v with { BoolConstant = condIsTruthy };
                    if (v.Kind == IrValueKind.Integer && !condIsTruthy)
                        return v with { IntConstant = BigInteger.Zero, IntRange = null };
                    if (v.Kind == IrValueKind.Unknown && condIsTruthy && !v.KnownNonNull)
                        return v with { KnownNonNull = true };
                    return v;
                });
            }
        }
        else if (IrOpStackEffect.IsRelationalBranch(branchOp) && consumed is [var left, var right])
        {
            IrBranchPredicateKind relKind = branchOp switch
            {
                OpCode.JMPEQ or OpCode.JMPEQ_L => IrBranchPredicateKind.IntEqual,
                OpCode.JMPNE or OpCode.JMPNE_L => IrBranchPredicateKind.IntNotEqual,
                OpCode.JMPLT or OpCode.JMPLT_L => IrBranchPredicateKind.IntLessThan,
                OpCode.JMPLE or OpCode.JMPLE_L => IrBranchPredicateKind.IntLessOrEqual,
                OpCode.JMPGT or OpCode.JMPGT_L => IrBranchPredicateKind.IntGreaterThan,
                _ => IrBranchPredicateKind.IntGreaterOrEqual,
            };

            if (!isTakenEdge)
                relKind = NegateRelationalKind(relKind);

            if (right.EffectiveIntRange is { } rightRange)
            {
                if (left.SizeOfValueId is not null || left.SizeOfSlot is not null)
                    ApplyPredicate(new IrBranchPredicate(relKind, left.SizeOfSlot, left.SizeOfValueId, rightRange, CompareToSize: true));
                ApplyPredicate(new IrBranchPredicate(relKind, left.SourceSlot, left.Id, rightRange, CompareToSize: false));
            }

            if (left.EffectiveIntRange is { } leftRange)
            {
                IrBranchPredicateKind flipped = FlipRelationalKind(relKind);
                if (right.SizeOfValueId is not null || right.SizeOfSlot is not null)
                    ApplyPredicate(new IrBranchPredicate(flipped, right.SizeOfSlot, right.SizeOfValueId, leftRange, CompareToSize: true));
                ApplyPredicate(new IrBranchPredicate(flipped, right.SourceSlot, right.Id, leftRange, CompareToSize: false));
            }
        }

        return (
            stackBuilder is null ? outStack : stackBuilder.ToImmutable(),
            localsBuilder is null ? outLocals : localsBuilder.ToImmutable(),
            argsBuilder is null ? outArgs : argsBuilder.ToImmutable());
    }

    private static IrBranchPredicateKind NegateRelationalKind(IrBranchPredicateKind kind) => kind switch
    {
        IrBranchPredicateKind.IntEqual => IrBranchPredicateKind.IntNotEqual,
        IrBranchPredicateKind.IntNotEqual => IrBranchPredicateKind.IntEqual,
        IrBranchPredicateKind.IntLessThan => IrBranchPredicateKind.IntGreaterOrEqual,
        IrBranchPredicateKind.IntLessOrEqual => IrBranchPredicateKind.IntGreaterThan,
        IrBranchPredicateKind.IntGreaterThan => IrBranchPredicateKind.IntLessOrEqual,
        _ => IrBranchPredicateKind.IntLessThan,
    };

    private static IrBranchPredicateKind FlipRelationalKind(IrBranchPredicateKind kind) => kind switch
    {
        IrBranchPredicateKind.IntLessThan => IrBranchPredicateKind.IntGreaterThan,
        IrBranchPredicateKind.IntLessOrEqual => IrBranchPredicateKind.IntGreaterOrEqual,
        IrBranchPredicateKind.IntGreaterThan => IrBranchPredicateKind.IntLessThan,
        IrBranchPredicateKind.IntGreaterOrEqual => IrBranchPredicateKind.IntLessOrEqual,
        _ => kind,
    };

    private static IrIntRange? TryDeriveIntRangeFromSizeConstraint(IrBranchPredicateKind kind, IrIntRange rhsSizeRange)
    {
        BigInteger maxAllowedBytes = kind switch
        {
            IrBranchPredicateKind.IntLessOrEqual => rhsSizeRange.Max,
            IrBranchPredicateKind.IntLessThan => rhsSizeRange.Max - BigInteger.One,
            IrBranchPredicateKind.IntEqual => rhsSizeRange.Max,
            _ => -1,
        };
        if (maxAllowedBytes < BigInteger.Zero)
            return null;
        int clamped = maxAllowedBytes > 32 ? 32 : (int)maxAllowedBytes;
        return IrIntRange.FromMaxByteSize(clamped);
    }

    private static IrIntRange? NarrowIntRangeByRelation(IrIntRange current, IrBranchPredicateKind kind, IrIntRange rhs)
    {
        switch (kind)
        {
            case IrBranchPredicateKind.IntEqual:
                return current.Intersect(rhs);

            case IrBranchPredicateKind.IntNotEqual:
                if (rhs.IsConstant)
                {
                    if (current.Min == rhs.Min && current.Min < current.Max)
                        return new IrIntRange(current.Min + BigInteger.One, current.Max);
                    if (current.Max == rhs.Max && current.Min < current.Max)
                        return new IrIntRange(current.Min, current.Max - BigInteger.One);
                }
                return current;

            case IrBranchPredicateKind.IntLessThan:
                if (rhs.Max <= IrIntRange.NeoVmMin)
                    return null;
                return current.Intersect(new IrIntRange(IrIntRange.NeoVmMin, rhs.Max - BigInteger.One));

            case IrBranchPredicateKind.IntLessOrEqual:
                return current.Intersect(new IrIntRange(IrIntRange.NeoVmMin, rhs.Max));

            case IrBranchPredicateKind.IntGreaterThan:
                if (rhs.Min >= IrIntRange.NeoVmMax)
                    return null;
                return current.Intersect(new IrIntRange(rhs.Min + BigInteger.One, IrIntRange.NeoVmMax));

            case IrBranchPredicateKind.IntGreaterOrEqual:
                return current.Intersect(new IrIntRange(rhs.Min, IrIntRange.NeoVmMax));

            default:
                return current;
        }
    }

    private static IrSlotValue IntersectSlotIntRange(IrSlotValue slot, IrIntRange bound)
    {
        if (slot.Kind != IrValueKind.Integer)
            return slot;
        IrIntRange current = slot.EffectiveIntRange ?? IrIntRange.Full;
        if (current.Intersect(bound) is not { } narrowed)
            return slot;
        return narrowed.IsConstant
            ? new IrSlotValue(IrValueKind.Integer, IntConstant: narrowed.Min)
            : new IrSlotValue(IrValueKind.Integer, IntRange: narrowed);
    }

    private static IrStackValue IntersectStackIntRange(IrStackValue value, IrIntRange bound)
    {
        if (value.Kind != IrValueKind.Integer)
            return value;
        IrIntRange current = value.EffectiveIntRange ?? IrIntRange.Full;
        if (current.Intersect(bound) is not { } narrowed)
            return value;
        return narrowed.IsConstant
            ? value with { IntConstant = narrowed.Min, IntRange = null }
            : value with { IntConstant = null, IntRange = narrowed };
    }

    private static IrSlotValue ApplyRelationalRangeConstraintToSlot(IrSlotValue slot, IrBranchPredicateKind kind, IrIntRange rhs)
    {
        if (slot.Kind != IrValueKind.Integer)
            return slot;
        IrIntRange current = slot.EffectiveIntRange ?? IrIntRange.Full;
        if (NarrowIntRangeByRelation(current, kind, rhs) is not { } narrowed)
            return slot;
        return narrowed.IsConstant
            ? new IrSlotValue(IrValueKind.Integer, IntConstant: narrowed.Min)
            : new IrSlotValue(IrValueKind.Integer, IntRange: narrowed);
    }

    private static IrStackValue ApplyRelationalRangeConstraintToStack(IrStackValue value, IrBranchPredicateKind kind, IrIntRange rhs)
    {
        if (value.Kind != IrValueKind.Integer)
            return value;
        IrIntRange current = value.EffectiveIntRange ?? IrIntRange.Full;
        if (NarrowIntRangeByRelation(current, kind, rhs) is not { } narrowed)
            return value;
        return narrowed.IsConstant
            ? value with { IntConstant = narrowed.Min, IntRange = null }
            : value with { IntConstant = null, IntRange = narrowed };
    }

    private static void ExecuteInstruction(
        IrInstruction instruction,
        bool returnsValue,
        List<IrStackValue> stack,
        IrSlotValue[] locals,
        IrSlotValue[] args,
        int[] localGen,
        int[] argGen,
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
            localGen,
            argGen,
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
        int[] localGen,
        int[] argGen,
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

        IrStackValue Fresh(IrValueKind kind, BigInteger? intConst = null, bool? boolConst = null, IrIntRange? intRange = null)
        {
            if (kind == IrValueKind.Integer && !intConst.HasValue && intRange is { IsConstant: true } exactRange)
            {
                intConst = exactRange.Min;
                intRange = null;
            }
            return new IrStackValue(allocateId(), kind, intConst, boolConst, DefiningInstructionIndex: defIdx, IntRange: intRange);
        }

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
            IrStackValue val = Fresh(IrValueKind.Pointer) with { PointerTarget = instruction.TargetFunction };
            stack.Add(val);
            consumedMap[defIdx] = [];
            producedMap[defIdx] = [val];
            return;
        }

        if (op is OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4)
        {
            IrByteStringConstant? bsConst = IrOpStackEffect.TryDecodePushData(op, instruction.Operand, out ReadOnlyMemory<byte> payload)
                ? new IrByteStringConstant(payload)
                : null;
            IrStackValue val = Fresh(IrValueKind.ByteString) with { ByteStringConstant = bsConst };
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
                    {
                        locals[slotIndex] = IrSlotValue.FromStackValue(stored);
                        localGen[slotIndex]++;
                    }
                    savedDepths = previousSavedDepth is int sd
                        ? savedDepths.SetItem(slotIndex, sd)
                        : savedDepths.Remove(slotIndex);
                }
                else if (slotKind == IrSlotKind.Argument && slotIndex >= 0 && slotIndex < args.Length)
                {
                    args[slotIndex] = IrSlotValue.FromStackValue(stored);
                    argGen[slotIndex]++;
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
                IrSlotRef? sourceSlot = slotKind switch
                {
                    IrSlotKind.Local when slotIndex >= 0 && slotIndex < localGen.Length => new IrSlotRef(IrSlotKind.Local, slotIndex, localGen[slotIndex]),
                    IrSlotKind.Argument when slotIndex >= 0 && slotIndex < argGen.Length => new IrSlotRef(IrSlotKind.Argument, slotIndex, argGen[slotIndex]),
                    _ => null,
                };
                IrStackValue loaded = new(
                    allocateId(),
                    loadedSlot.Kind,
                    loadedSlot.IntConstant,
                    loadedSlot.BoolConstant,
                    DefiningInstructionIndex: defIdx,
                    IntRange: loadedSlot.IntRange,
                    KnownNonNull: loadedSlot.KnownNonNull)
                {
                    ByteStringConstant = loadedSlot.ByteStringConstant,
                    PointerTarget = loadedSlot.PointerTarget,
                    SourceSlot = sourceSlot,
                };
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
        Func<IrValueKind, BigInteger?, bool?, IrIntRange?, IrStackValue> fresh)
    {
        OpCode op = instruction.OpCode;
        switch (op)
        {
            case OpCode.NEWARRAY0:
            case OpCode.NEWARRAY:
            case OpCode.NEWARRAY_T:
            case OpCode.KEYS:
            case OpCode.VALUES:
                return fresh(IrValueKind.Array, null, null, null);

            case OpCode.NEWSTRUCT0:
            case OpCode.NEWSTRUCT:
                return fresh(IrValueKind.Struct, null, null, null);

            case OpCode.NEWMAP:
                return fresh(IrValueKind.Map, null, null, null);

            case OpCode.NEWBUFFER:
            case OpCode.CAT:
            case OpCode.SUBSTR:
            case OpCode.LEFT:
            case OpCode.RIGHT:
                return fresh(IrValueKind.Buffer, null, null, null);

            case OpCode.CONVERT:
                if (instruction.Operand.Length >= 1)
                {
                    StackItemType targetType = (StackItemType)instruction.Operand.Span[0];
                    IrValueKind kind = IrValueKindExtensions.FromStackItemType(targetType);
                    if (kind == IrValueKind.Boolean && inputs.Length == 1 && inputs[0].TryGetTruthiness(out bool truthy))
                        return fresh(IrValueKind.Boolean, null, truthy, null);
                    if (kind == IrValueKind.Integer && inputs.Length == 1)
                    {
                        if (inputs[0].IntConstant.HasValue)
                            return fresh(IrValueKind.Integer, inputs[0].IntConstant, null, null);
                        if (inputs[0].Kind == IrValueKind.Integer && inputs[0].IntRange is { } convRange)
                            return fresh(IrValueKind.Integer, null, null, convRange);
                        if (inputs[0].Kind == IrValueKind.Boolean)
                        {
                            return inputs[0].BoolConstant is bool convBool
                                ? fresh(IrValueKind.Integer, convBool ? BigInteger.One : BigInteger.Zero, null, null)
                                : fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Zero, BigInteger.One));
                        }
                    }
                    if (kind == IrValueKind.ByteString && inputs.Length == 1 &&
                        inputs[0].Kind == IrValueKind.ByteString && inputs[0].ByteStringConstant is { } bs)
                    {
                        return fresh(IrValueKind.ByteString, null, null, null) with { ByteStringConstant = bs };
                    }
                    return fresh(kind, null, null, null);
                }
                return fresh(IrValueKind.Unknown, null, null, null);

            case OpCode.ISNULL:
                if (inputs.Length == 1)
                {
                    if (inputs[0].Kind == IrValueKind.Null)
                        return fresh(IrValueKind.Boolean, null, true, null);
                    if (inputs[0].IsKnownNonNull)
                        return fresh(IrValueKind.Boolean, null, false, null);
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(IrBranchPredicateKind.IsNull, inputs[0].SourceSlot, inputs[0].Id),
                    };
                }
                return fresh(IrValueKind.Boolean, null, null, null);

            case OpCode.NOT:
                if (inputs.Length == 1)
                {
                    if (inputs[0].TryGetTruthiness(out bool inTruth))
                        return fresh(IrValueKind.Boolean, null, !inTruth, null);
                    if (inputs[0].Predicate is { } innerPred)
                        return fresh(IrValueKind.Boolean, null, null, null) with { Predicate = innerPred.Negate() };
                }
                return fresh(IrValueKind.Boolean, null, null, null);

            case OpCode.NZ:
                if (inputs is [{ IntConstant: { } nzConst }])
                    return fresh(IrValueKind.Boolean, null, nzConst != BigInteger.Zero, null);
                if (inputs is [{ BoolConstant: { } nzBool }])
                    return fresh(IrValueKind.Boolean, null, nzBool, null);
                if (inputs is [{ IntRange: { } nzRange }] && (nzRange.Min > BigInteger.Zero || nzRange.Max < BigInteger.Zero))
                    return fresh(IrValueKind.Boolean, null, true, null);
                return fresh(IrValueKind.Boolean, null, null, null);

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
                        return fresh(IrValueKind.Boolean, null, matched, null);
                    }
                }
                return fresh(IrValueKind.Boolean, null, null, null);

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
                if (inputs is [{ IntConstant: { } inc }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(inc + 1), null, null);
                if (inputs is [{ EffectiveIntRange: { } incR }])
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(incR.Min + 1, incR.Max + 1));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.DEC:
                if (inputs is [{ IntConstant: { } dec }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(dec - 1), null, null);
                if (inputs is [{ EffectiveIntRange: { } decR }])
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(decR.Min - 1, decR.Max - 1));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.NEGATE:
                if (inputs is [{ IntConstant: { } neg }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(-neg), null, null);
                if (inputs is [{ EffectiveIntRange: { } negR }])
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(-negR.Max, -negR.Min));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.ABS:
                if (inputs is [{ IntConstant: { } abs }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(BigInteger.Abs(abs)), null, null);
                if (inputs is [{ EffectiveIntRange: { } absR }])
                {
                    IrIntRange? absOut = absR.Min >= BigInteger.Zero
                        ? absR
                        : absR.Max <= BigInteger.Zero
                            ? IrIntRange.ClampToNeoVm(-absR.Max, -absR.Min)
                            : IrIntRange.ClampToNeoVm(BigInteger.Zero, BigInteger.Max(-absR.Min, absR.Max));
                    return fresh(IrValueKind.Integer, null, null, absOut);
                }
                return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Zero, IrIntRange.NeoVmMax));

            case OpCode.SIGN:
                if (inputs is [{ IntConstant: { } sgn }])
                    return fresh(IrValueKind.Integer, sgn.Sign, null, null);
                if (inputs is [{ EffectiveIntRange: { } sgnR }])
                    return fresh(IrValueKind.Integer, null, null, new IrIntRange(sgnR.Min.Sign, sgnR.Max.Sign));
                return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.MinusOne, BigInteger.One));

            case OpCode.INVERT:
                if (inputs is [{ IntConstant: { } inv }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(~inv), null, null);
                if (inputs is [{ EffectiveIntRange: { } invR }])
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(-invR.Max - 1, -invR.Min - 1));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.ADD:
                if (inputs is [{ IntConstant: { } a1 }, { IntConstant: { } b1 }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(a1 + b1), null, null);
                if (inputs is [{ EffectiveIntRange: { } ar1 }, { EffectiveIntRange: { } br1 }])
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(ar1.Min + br1.Min, ar1.Max + br1.Max));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.SUB:
                if (inputs is [{ IntConstant: { } a2 }, { IntConstant: { } b2 }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(a2 - b2), null, null);
                if (inputs is [{ EffectiveIntRange: { } ar2 }, { EffectiveIntRange: { } br2 }])
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(ar2.Min - br2.Max, ar2.Max - br2.Min));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.MUL:
                if (inputs is [{ IntConstant: { } a3 }, { IntConstant: { } b3 }] &&
                    a3.GetByteCount() + b3.GetByteCount() <= 33)
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(a3 * b3), null, null);
                if (inputs is [{ EffectiveIntRange: { } ar3 }, { EffectiveIntRange: { } br3 }])
                    return fresh(IrValueKind.Integer, null, null, EvaluateMulRange(ar3, br3));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.DIV:
                if (inputs is [{ IntConstant: { } d1 }, { IntConstant: { } d2 }] && !d2.IsZero)
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(BigInteger.Divide(d1, d2)), null, null);
                if (inputs is [{ EffectiveIntRange: { } dr1 }, { EffectiveIntRange: { } dr2 }])
                    return fresh(IrValueKind.Integer, null, null, EvaluateDivRange(dr1, dr2));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.MOD:
                if (inputs is [{ IntConstant: { } m1 }, { IntConstant: { } m2 }] && !m2.IsZero)
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(BigInteger.Remainder(m1, m2)), null, null);
                if (inputs.Length == 2 && inputs[1].EffectiveIntRange is { } mr2)
                    return fresh(IrValueKind.Integer, null, null, EvaluateModRange(inputs[0].EffectiveIntRange, mr2));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.AND:
                if (inputs is [{ IntConstant: { } a4 }, { IntConstant: { } b4 }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(a4 & b4), null, null);
                if (inputs.Length == 2)
                    return fresh(IrValueKind.Integer, null, null, EvaluateBitwiseAndRange(inputs[0].EffectiveIntRange, inputs[1].EffectiveIntRange));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.OR:
                if (inputs is [{ IntConstant: { } a5 }, { IntConstant: { } b5 }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(a5 | b5), null, null);
                if (inputs is [{ EffectiveIntRange: { } or1 }, { EffectiveIntRange: { } or2 }] &&
                    or1.Min >= BigInteger.Zero && or2.Min >= BigInteger.Zero)
                {
                    return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Max(or1.Min, or2.Min), NextBitMaskBound(BigInteger.Max(or1.Max, or2.Max))));
                }
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.XOR:
                if (inputs is [{ IntConstant: { } a6 }, { IntConstant: { } b6 }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(a6 ^ b6), null, null);
                if (inputs is [{ EffectiveIntRange: { } xr1 }, { EffectiveIntRange: { } xr2 }] &&
                    xr1.Min >= BigInteger.Zero && xr2.Min >= BigInteger.Zero)
                {
                    return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Zero, NextBitMaskBound(BigInteger.Max(xr1.Max, xr2.Max))));
                }
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.MIN:
                if (inputs is [{ IntConstant: { } min1 }, { IntConstant: { } min2 }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(BigInteger.Min(min1, min2)), null, null);
                if (inputs is [{ EffectiveIntRange: { } minr1 }, { EffectiveIntRange: { } minr2 }])
                    return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Min(minr1.Min, minr2.Min), BigInteger.Min(minr1.Max, minr2.Max)));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.MAX:
                if (inputs is [{ IntConstant: { } max1 }, { IntConstant: { } max2 }])
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(BigInteger.Max(max1, max2)), null, null);
                if (inputs is [{ EffectiveIntRange: { } maxr1 }, { EffectiveIntRange: { } maxr2 }])
                    return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Max(maxr1.Min, maxr2.Min), BigInteger.Max(maxr1.Max, maxr2.Max)));
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.SHL:
                if (inputs is [{ IntConstant: { } shlVal }, { IntConstant: { } shlAmt }] &&
                    shlAmt >= BigInteger.Zero && shlAmt <= 256)
                {
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(shlVal << (int)shlAmt), null, null);
                }
                if (inputs is [{ EffectiveIntRange: { } shlr }, { EffectiveIntRange: { } shlShift }] &&
                    shlShift.Min >= BigInteger.Zero && shlShift.Max <= 256)
                {
                    int sMin = (int)shlShift.Min;
                    int sMax = (int)shlShift.Max;
                    BigInteger lo = shlr.Min < BigInteger.Zero ? (shlr.Min << sMax) : (shlr.Min << sMin);
                    BigInteger hi = shlr.Max < BigInteger.Zero ? (shlr.Max << sMin) : (shlr.Max << sMax);
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(lo, hi));
                }
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.SHR:
                if (inputs is [{ IntConstant: { } shrVal }, { IntConstant: { } shrAmt }] &&
                    shrAmt >= BigInteger.Zero && shrAmt <= 256)
                {
                    return fresh(IrValueKind.Integer, CheckedNeoVmInteger(shrVal >> (int)shrAmt), null, null);
                }
                if (inputs is [{ EffectiveIntRange: { } shrr }, { EffectiveIntRange: { } shrShift }] &&
                    shrShift.Min >= BigInteger.Zero && shrShift.Max <= 256)
                {
                    int sMin = (int)shrShift.Min;
                    int sMax = (int)shrShift.Max;
                    BigInteger lo = shrr.Min < BigInteger.Zero ? (shrr.Min >> sMin) : (shrr.Min >> sMax);
                    BigInteger hi = shrr.Max < BigInteger.Zero ? (shrr.Max >> sMax) : (shrr.Max >> sMin);
                    return fresh(IrValueKind.Integer, null, null, IrIntRange.ClampToNeoVm(lo, hi));
                }
                return fresh(IrValueKind.Integer, null, null, null);

            case OpCode.SIZE:
                if (inputs.Length == 1)
                {
                    if (inputs[0].IntConstant is { } intSizeVal)
                        return fresh(IrValueKind.Integer, IrOpStackEffect.GetSignedIntegerByteSize(intSizeVal), null, null);
                    if (inputs[0].ByteStringConstant is { } bsSizeVal)
                        return fresh(IrValueKind.Integer, bsSizeVal.Length, null, null);
                    if (inputs[0].Kind == IrValueKind.Integer)
                    {
                        IrIntRange sizeRange = inputs[0].IntRange is { } ir
                            ? ir.ToByteSizeRange()
                            : new IrIntRange(BigInteger.Zero, 32);
                        return fresh(IrValueKind.Integer, null, null, sizeRange) with
                        {
                            SizeOfValueId = inputs[0].Id,
                            SizeOfSlot = inputs[0].SourceSlot,
                        };
                    }
                }
                return fresh(IrValueKind.Integer, null, null, IrIntRange.NonNegativeInt32);

            case OpCode.SQRT:
                if (inputs is [{ EffectiveIntRange: { } sqrtR }] && sqrtR.Max >= BigInteger.Zero)
                    return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Zero, sqrtR.Max));
                return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Zero, IrIntRange.NeoVmMax));

            case OpCode.POW:
            case OpCode.MODMUL:
            case OpCode.MODPOW:
                return fresh(IrValueKind.Integer, null, null, null);

            default:
                return fresh(IrValueKind.Unknown, null, null, null);
        }
    }

    private static IrIntRange? EvaluateMulRange(IrIntRange left, IrIntRange right)
    {
        int maxLeftBytes = Math.Max(left.Min.GetByteCount(), left.Max.GetByteCount());
        int maxRightBytes = Math.Max(right.Min.GetByteCount(), right.Max.GetByteCount());
        if (maxLeftBytes + maxRightBytes > 34)
            return null;

        BigInteger p1 = left.Min * right.Min;
        BigInteger p2 = left.Min * right.Max;
        BigInteger p3 = left.Max * right.Min;
        BigInteger p4 = left.Max * right.Max;
        BigInteger lo = BigInteger.Min(BigInteger.Min(p1, p2), BigInteger.Min(p3, p4));
        BigInteger hi = BigInteger.Max(BigInteger.Max(p1, p2), BigInteger.Max(p3, p4));
        return IrIntRange.ClampToNeoVm(lo, hi);
    }

    private static IrIntRange? EvaluateDivRange(IrIntRange left, IrIntRange right)
    {
        if (right.Min > BigInteger.Zero || right.Max < BigInteger.Zero)
        {
            BigInteger q1 = BigInteger.Divide(left.Min, right.Min);
            BigInteger q2 = BigInteger.Divide(left.Min, right.Max);
            BigInteger q3 = BigInteger.Divide(left.Max, right.Min);
            BigInteger q4 = BigInteger.Divide(left.Max, right.Max);
            BigInteger lo = BigInteger.Min(BigInteger.Min(q1, q2), BigInteger.Min(q3, q4));
            BigInteger hi = BigInteger.Max(BigInteger.Max(q1, q2), BigInteger.Max(q3, q4));
            return IrIntRange.ClampToNeoVm(lo, hi);
        }
        return null;
    }

    private static IrIntRange? EvaluateModRange(IrIntRange? left, IrIntRange right)
    {
        BigInteger maxAbsY = BigInteger.Max(BigInteger.Abs(right.Min), BigInteger.Abs(right.Max));
        if (maxAbsY <= BigInteger.Zero)
            return null;
        BigInteger bound = maxAbsY - BigInteger.One;
        if (left is { } lr)
        {
            if (lr.Min >= BigInteger.Zero)
                return new IrIntRange(BigInteger.Zero, BigInteger.Min(lr.Max, bound));
            if (lr.Max <= BigInteger.Zero)
                return new IrIntRange(BigInteger.Max(lr.Min, -bound), BigInteger.Zero);
            return new IrIntRange(BigInteger.Max(lr.Min, -bound), BigInteger.Min(lr.Max, bound));
        }
        return new IrIntRange(-bound, bound);
    }

    private static IrIntRange? EvaluateBitwiseAndRange(IrIntRange? left, IrIntRange? right)
    {
        if (left is { } l && l.Min >= BigInteger.Zero && right is { } r && r.Min >= BigInteger.Zero)
            return new IrIntRange(BigInteger.Zero, BigInteger.Min(l.Max, r.Max));
        if (right is { } rNonNeg && rNonNeg.Min >= BigInteger.Zero)
            return new IrIntRange(BigInteger.Zero, rNonNeg.Max);
        if (left is { } lNonNeg && lNonNeg.Min >= BigInteger.Zero)
            return new IrIntRange(BigInteger.Zero, lNonNeg.Max);
        return null;
    }

    private static BigInteger NextBitMaskBound(BigInteger value)
    {
        if (value <= BigInteger.Zero)
            return BigInteger.Zero;
        long bitLen = value.GetBitLength();
        if (bitLen >= 255)
            return IrIntRange.NeoVmMax;
        return (BigInteger.One << (int)bitLen) - BigInteger.One;
    }

    internal static bool? TryEvaluateRelationalComparison(OpCode op, IrIntRange left, IrIntRange right) => op switch
    {
        OpCode.NUMEQUAL or OpCode.EQUAL or OpCode.JMPEQ or OpCode.JMPEQ_L =>
            left.IsConstant && right.IsConstant && left.Min == right.Min ? true :
            (left.Max < right.Min || right.Max < left.Min) ? false : null,
        OpCode.NUMNOTEQUAL or OpCode.NOTEQUAL or OpCode.JMPNE or OpCode.JMPNE_L =>
            left.IsConstant && right.IsConstant && left.Min == right.Min ? false :
            (left.Max < right.Min || right.Max < left.Min) ? true : null,
        OpCode.LT or OpCode.JMPLT or OpCode.JMPLT_L =>
            left.Max < right.Min ? true :
            left.Min >= right.Max ? false : null,
        OpCode.LE or OpCode.JMPLE or OpCode.JMPLE_L =>
            left.Max <= right.Min ? true :
            left.Min > right.Max ? false : null,
        OpCode.GT or OpCode.JMPGT or OpCode.JMPGT_L =>
            left.Min > right.Max ? true :
            left.Max <= right.Min ? false : null,
        OpCode.GE or OpCode.JMPGE or OpCode.JMPGE_L =>
            left.Min >= right.Max ? true :
            left.Max < right.Min ? false : null,
        _ => null,
    };

    private static IrStackValue EvaluateComparisonOrBoolean(
        OpCode op,
        IrStackValue[] inputs,
        Func<IrValueKind, BigInteger?, bool?, IrIntRange?, IrStackValue> fresh)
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
                return fresh(IrValueKind.Boolean, null, folded, null);
        }

        if (inputs is [{ Kind: IrValueKind.Integer, EffectiveIntRange: { } lr }, { Kind: IrValueKind.Integer, EffectiveIntRange: { } rr }])
        {
            bool? rangeCmp = TryEvaluateRelationalComparison(op, lr, rr);
            if (rangeCmp.HasValue)
                return fresh(IrValueKind.Boolean, null, rangeCmp.Value, null);
        }

        if (inputs is [{ BoolConstant: { } bl }, { BoolConstant: { } br }])
        {
            if (op == OpCode.EQUAL)
                return fresh(IrValueKind.Boolean, null, bl == br, null);
            if (op == OpCode.NOTEQUAL)
                return fresh(IrValueKind.Boolean, null, bl != br, null);
        }

        if (inputs is [{ ByteStringConstant: { } bsl }, { ByteStringConstant: { } bsr }])
        {
            if (op == OpCode.EQUAL)
                return fresh(IrValueKind.Boolean, null, bsl == bsr, null);
            if (op == OpCode.NOTEQUAL)
                return fresh(IrValueKind.Boolean, null, bsl != bsr, null);
        }

        if (inputs.Length == 2 && (inputs[0].Kind == IrValueKind.Null || inputs[1].Kind == IrValueKind.Null))
        {
            if (inputs[0].Kind == IrValueKind.Null && inputs[1].Kind == IrValueKind.Null)
            {
                if (op == OpCode.EQUAL) return fresh(IrValueKind.Boolean, null, true, null);
                if (op == OpCode.NOTEQUAL) return fresh(IrValueKind.Boolean, null, false, null);
            }
            else if (inputs[0].IsKnownNonNull || inputs[1].IsKnownNonNull)
            {
                if (op == OpCode.EQUAL) return fresh(IrValueKind.Boolean, null, false, null);
                if (op == OpCode.NOTEQUAL) return fresh(IrValueKind.Boolean, null, true, null);
            }
            else if (op is OpCode.EQUAL or OpCode.NOTEQUAL)
            {
                IrStackValue other = inputs[0].Kind == IrValueKind.Null ? inputs[1] : inputs[0];
                IrBranchPredicateKind nullPred = op == OpCode.EQUAL
                    ? IrBranchPredicateKind.IsNull
                    : IrBranchPredicateKind.IsNotNull;
                return fresh(IrValueKind.Boolean, null, null, null) with
                {
                    Predicate = new IrBranchPredicate(nullPred, other.SourceSlot, other.Id),
                };
            }
        }

        if (inputs.Length == 2 && inputs[0].TryGetTruthiness(out bool b0) && inputs[1].TryGetTruthiness(out bool b1))
        {
            if (op == OpCode.BOOLAND)
                return fresh(IrValueKind.Boolean, null, b0 && b1, null);
            if (op == OpCode.BOOLOR)
                return fresh(IrValueKind.Boolean, null, b0 || b1, null);
        }

        if (inputs.Length == 2 &&
            inputs[0].Kind == IrValueKind.Integer &&
            inputs[1].Kind == IrValueKind.Integer &&
            op is OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL)
        {
            IrBranchPredicateKind predKind = op switch
            {
                OpCode.LT => IrBranchPredicateKind.IntLessThan,
                OpCode.LE => IrBranchPredicateKind.IntLessOrEqual,
                OpCode.GT => IrBranchPredicateKind.IntGreaterThan,
                OpCode.GE => IrBranchPredicateKind.IntGreaterOrEqual,
                OpCode.NUMEQUAL => IrBranchPredicateKind.IntEqual,
                _ => IrBranchPredicateKind.IntNotEqual,
            };

            if (inputs[1].EffectiveIntRange is { } rhsRange)
            {
                if (inputs[0].SizeOfValueId is not null || inputs[0].SizeOfSlot is not null)
                {
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(predKind, inputs[0].SizeOfSlot, inputs[0].SizeOfValueId, rhsRange, CompareToSize: true),
                    };
                }
                if (inputs[0].SourceSlot is not null)
                {
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(predKind, inputs[0].SourceSlot, inputs[0].Id, rhsRange, CompareToSize: false),
                    };
                }
            }
            if (inputs[0].EffectiveIntRange is { } lhsRange)
            {
                IrBranchPredicateKind flipped = FlipRelationalKind(predKind);
                if (inputs[1].SizeOfValueId is not null || inputs[1].SizeOfSlot is not null)
                {
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(flipped, inputs[1].SizeOfSlot, inputs[1].SizeOfValueId, lhsRange, CompareToSize: true),
                    };
                }
                if (inputs[1].SourceSlot is not null)
                {
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(flipped, inputs[1].SourceSlot, inputs[1].Id, lhsRange, CompareToSize: false),
                    };
                }
            }
        }

        return fresh(IrValueKind.Boolean, null, null, null);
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
