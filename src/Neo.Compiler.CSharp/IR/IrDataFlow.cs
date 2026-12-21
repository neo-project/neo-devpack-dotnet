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
}

/// <summary>
/// Reconstructs explicit Stack-SSA value flow, Def-Use chains, and abstract NeoVM <see cref="IrValueKind"/> types over an <see cref="IrFunction"/>.
/// </summary>
public static class IrDataFlow
{
    private sealed class BlockFlowState
    {
        public ImmutableArray<IrStackValue> EntryStack;
        public ImmutableArray<IrValueKind> EntryLocals;
        public ImmutableArray<IrValueKind> EntryArgs;
        public int[]? PhiValueIds;
        public bool IsDynamicDepth;
    }

    public static IrFunctionDataFlow Analyze(IrFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);

        int nextValueId = 0;
        IrStackValue NewValue(IrValueKind kind, BigInteger? intConst = null, bool? boolConst = null, int? defInstr = null, int? phiBlock = null)
            => new(nextValueId++, kind, intConst, boolConst, defInstr, phiBlock);

        int localCount = Math.Max(0, function.LocalSlotCount);
        int paramCount = Math.Max(0, function.ParameterSlotCount);

        var initialArgsBuilder = ImmutableArray.CreateBuilder<IrValueKind>(paramCount);
        for (int i = 0; i < paramCount; i++)
            initialArgsBuilder.Add(IrValueKind.Unknown);
        foreach (IrSlotDescriptor param in function.Parameters)
        {
            if (param.Index < paramCount)
                initialArgsBuilder[param.Index] = IrValueKindExtensions.FromContractParameterType(param.ParameterType);
        }
        ImmutableArray<IrValueKind> initialArgs = initialArgsBuilder.MoveToImmutable();

        var initialLocalsBuilder = ImmutableArray.CreateBuilder<IrValueKind>(localCount);
        for (int i = 0; i < localCount; i++)
            initialLocalsBuilder.Add(IrValueKind.Null);
        ImmutableArray<IrValueKind> initialLocals = initialLocalsBuilder.MoveToImmutable();

        var entryStackBuilder = ImmutableArray.CreateBuilder<IrStackValue>(function.EntryStackDepth);
        for (int i = 0; i < function.EntryStackDepth; i++)
        {
            IrValueKind argKind = i < initialArgs.Length ? initialArgs[i] : IrValueKind.Unknown;
            entryStackBuilder.Add(NewValue(argKind, phiBlock: function.EntryBlock.Id));
        }

        Dictionary<int, BlockFlowState> blockStates = new()
        {
            [function.EntryBlock.Id] = new BlockFlowState
            {
                EntryStack = entryStackBuilder.MoveToImmutable(),
                EntryLocals = initialLocals,
                EntryArgs = initialArgs,
                IsDynamicDepth = false,
            }
        };

        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap = [];
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap = [];
        Dictionary<int, int> savedDepthBySlot = [];
        HashSet<int> restoreDropBlocks = [];

        Queue<int> worklist = new();
        worklist.Enqueue(function.EntryBlock.Id);

        int iterationBudget = Math.Max(64, function.BasicBlocks.Count * 16);
        while (worklist.TryDequeue(out int blockId) && iterationBudget-- > 0)
        {
            IrBasicBlock block = function.BlocksById[blockId];
            BlockFlowState inState = blockStates[blockId];

            if (restoreDropBlocks.Contains(blockId))
                continue;

            if (TryMatchRestoreLoop(function, block, savedDepthBySlot, out int restoredDepth, out int resumeBlockId, out int dropBlockId))
            {
                restoreDropBlocks.Add(dropBlockId);
                ImmutableArray<IrStackValue> restoredStack;
                if (!inState.IsDynamicDepth && inState.EntryStack.Length >= restoredDepth)
                {
                    restoredStack = inState.EntryStack[..restoredDepth];
                }
                else
                {
                    var rb = ImmutableArray.CreateBuilder<IrStackValue>(restoredDepth);
                    for (int i = 0; i < restoredDepth; i++)
                        rb.Add(NewValue(IrValueKind.Unknown, phiBlock: resumeBlockId));
                    restoredStack = rb.MoveToImmutable();
                }

                MergeIntoSuccessor(resumeBlockId, restoredStack, inState.EntryLocals, inState.EntryArgs, isDynamic: false, blockStates, worklist, ref nextValueId);
                continue;
            }

            List<IrStackValue> stack = [.. inState.EntryStack];
            IrValueKind[] locals = inState.EntryLocals.ToArray();
            IrValueKind[] args = inState.EntryArgs.ToArray();
            bool isDynamic = inState.IsDynamicDepth;
            int? topSavedDepth = null;

            foreach (IrInstruction instruction in block.Instructions)
            {
                ExecuteInstruction(
                    instruction,
                    stack,
                    locals,
                    args,
                    ref isDynamic,
                    ref topSavedDepth,
                    savedDepthBySlot,
                    consumedMap,
                    producedMap,
                    ref nextValueId);
            }

            ImmutableArray<IrStackValue> outStack = [.. stack];
            ImmutableArray<IrValueKind> outLocals = [.. locals];
            ImmutableArray<IrValueKind> outArgs = [.. args];

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                switch (edge.Kind)
                {
                    case IrEdgeKind.TryCatch:
                        MergeIntoSuccessor(edge.TargetBlockId, ImmutableArray<IrStackValue>.Empty, UnknownArray(localCount), outArgs, isDynamic: true, blockStates, worklist, ref nextValueId);
                        break;

                    case IrEdgeKind.TryFinally:
                        MergeIntoSuccessor(edge.TargetBlockId, ImmutableArray<IrStackValue>.Empty, UnknownArray(localCount), outArgs, isDynamic: false, blockStates, worklist, ref nextValueId);
                        break;

                    default:
                        MergeIntoSuccessor(edge.TargetBlockId, outStack, outLocals, outArgs, isDynamic, blockStates, worklist, ref nextValueId);
                        break;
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

    private static ImmutableArray<IrValueKind> UnknownArray(int count)
    {
        var b = ImmutableArray.CreateBuilder<IrValueKind>(count);
        for (int i = 0; i < count; i++)
            b.Add(IrValueKind.Unknown);
        return b.MoveToImmutable();
    }

    private static void MergeIntoSuccessor(
        int targetBlockId,
        ImmutableArray<IrStackValue> incomingStack,
        ImmutableArray<IrValueKind> incomingLocals,
        ImmutableArray<IrValueKind> incomingArgs,
        bool isDynamic,
        Dictionary<int, BlockFlowState> blockStates,
        Queue<int> worklist,
        ref int nextValueId)
    {
        if (!blockStates.TryGetValue(targetBlockId, out BlockFlowState? existing))
        {
            blockStates[targetBlockId] = new BlockFlowState
            {
                EntryStack = incomingStack,
                EntryLocals = incomingLocals,
                EntryArgs = incomingArgs,
                IsDynamicDepth = isDynamic,
            };
            worklist.Enqueue(targetBlockId);
            return;
        }

        bool changed = false;

        var mergedLocals = existing.EntryLocals.ToBuilder();
        for (int i = 0; i < mergedLocals.Count && i < incomingLocals.Length; i++)
        {
            IrValueKind met = mergedLocals[i].Meet(incomingLocals[i]);
            if (met != mergedLocals[i])
            {
                mergedLocals[i] = met;
                changed = true;
            }
        }

        var mergedArgs = existing.EntryArgs.ToBuilder();
        for (int i = 0; i < mergedArgs.Count && i < incomingArgs.Length; i++)
        {
            IrValueKind met = mergedArgs[i].Meet(incomingArgs[i]);
            if (met != mergedArgs[i])
            {
                mergedArgs[i] = met;
                changed = true;
            }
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
            existing.PhiValueIds ??= new int[existing.EntryStack.Length];
            var stackBuilder = existing.EntryStack.ToBuilder();
            for (int i = 0; i < stackBuilder.Count; i++)
            {
                IrStackValue cur = stackBuilder[i];
                IrStackValue inc = incomingStack[i];
                if (cur.Id == inc.Id && cur.Kind == inc.Kind && cur.IntConstant == inc.IntConstant && cur.BoolConstant == inc.BoolConstant)
                    continue;

                int phiId = existing.PhiValueIds[i];
                if (phiId == 0)
                {
                    phiId = ++nextValueId;
                    existing.PhiValueIds[i] = phiId;
                }

                IrValueKind metKind = cur.Kind.Meet(inc.Kind);
                BigInteger? metInt = cur.IntConstant.HasValue && cur.IntConstant == inc.IntConstant ? cur.IntConstant : null;
                bool? metBool = cur.BoolConstant.HasValue && cur.BoolConstant == inc.BoolConstant ? cur.BoolConstant : null;

                IrStackValue mergedVal = new(phiId, metKind, metInt, metBool, PhiBlockId: targetBlockId);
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
            worklist.Enqueue(targetBlockId);
    }

    private static void ExecuteInstruction(
        IrInstruction instruction,
        List<IrStackValue> stack,
        IrValueKind[] locals,
        IrValueKind[] args,
        ref bool isDynamic,
        ref int? topSavedDepth,
        Dictionary<int, int> savedDepthBySlot,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedMap,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedMap,
        ref int nextValueId)
    {
        int localId = nextValueId;
        ExecuteInstructionCore(instruction, stack, locals, args, ref isDynamic, ref topSavedDepth, savedDepthBySlot, consumedMap, producedMap, () => localId++);
        nextValueId = localId;
    }

    private static void ExecuteInstructionCore(
        IrInstruction instruction,
        List<IrStackValue> stack,
        IrValueKind[] locals,
        IrValueKind[] args,
        ref bool isDynamic,
        ref int? topSavedDepth,
        Dictionary<int, int> savedDepthBySlot,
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
            if (!isDynamic)
                topSavedDepth = stack.Count;
            IrStackValue val = Fresh(IrValueKind.Integer, intConst: isDynamic ? null : stack.Count);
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
                        locals[slotIndex] = stored.Kind;
                    if (previousSavedDepth is int sd)
                        savedDepthBySlot[slotIndex] = sd;
                }
                else if (slotKind == IrSlotKind.Argument && slotIndex >= 0 && slotIndex < args.Length)
                {
                    args[slotIndex] = stored.Kind;
                }

                consumedMap[defIdx] = [stored];
                producedMap[defIdx] = [];
            }
            else
            {
                IrValueKind loadedKind = slotKind switch
                {
                    IrSlotKind.Local when slotIndex >= 0 && slotIndex < locals.Length => locals[slotIndex],
                    IrSlotKind.Argument when slotIndex >= 0 && slotIndex < args.Length => args[slotIndex],
                    _ => IrValueKind.Unknown,
                };
                IrStackValue loaded = Fresh(loadedKind);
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
                IrStackValue[] consumed = op == OpCode.CALLA ? [PopOne()] : [];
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
                isDynamic = true;
                stack.Clear();
                IrStackValue packed = Fresh(resultKind);
                stack.Add(packed);
                consumedMap[defIdx] = [countVal];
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
                IrStackValue picked = Fresh(IrValueKind.Unknown);
                stack.Add(picked);
                consumedMap[defIdx] = [indexVal];
                producedMap[defIdx] = [picked];
            }
            return;
        }

        if (op is OpCode.ROLL or OpCode.XDROP or OpCode.REVERSEN or OpCode.UNPACK)
        {
            IrStackValue top = PopOne();
            isDynamic = true;
            stack.Clear();
            consumedMap[defIdx] = [top];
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
                return fresh(IrValueKind.Boolean, null, null);

            case OpCode.ISTYPE:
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
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } inc }] ? inc + 1 : null, null);
            case OpCode.DEC:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } dec }] ? dec - 1 : null, null);
            case OpCode.NEGATE:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } neg }] ? -neg : null, null);
            case OpCode.ABS:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } abs }] ? BigInteger.Abs(abs) : null, null);
            case OpCode.SIGN:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } sgn }] ? sgn.Sign : null, null);
            case OpCode.INVERT:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } inv }] ? ~inv : null, null);

            case OpCode.ADD:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a1 }, { IntConstant: { } b1 }] ? a1 + b1 : null, null);
            case OpCode.SUB:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a2 }, { IntConstant: { } b2 }] ? a2 - b2 : null, null);
            case OpCode.MUL:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a3 }, { IntConstant: { } b3 }] &&
                    a3.GetByteCount() + b3.GetByteCount() <= 32 ? a3 * b3 : null, null);
            case OpCode.AND:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a4 }, { IntConstant: { } b4 }] ? a4 & b4 : null, null);
            case OpCode.OR:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a5 }, { IntConstant: { } b5 }] ? a5 | b5 : null, null);
            case OpCode.XOR:
                return fresh(IrValueKind.Integer, inputs is [{ IntConstant: { } a6 }, { IntConstant: { } b6 }] ? a6 ^ b6 : null, null);

            case OpCode.SIZE:
            case OpCode.SQRT:
            case OpCode.DIV:
            case OpCode.MOD:
            case OpCode.POW:
            case OpCode.SHL:
            case OpCode.SHR:
            case OpCode.MIN:
            case OpCode.MAX:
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
