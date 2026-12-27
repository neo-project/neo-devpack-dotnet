// Copyright (C) 2015-2026 The Neo Project.
//
// IrDataFlow.StateMerge.cs file belongs to the neo project and is free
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

public static partial class IrDataFlow
{
    private static void MergeIntoSuccessor(
        IrFunction function,
        int targetBlockId,
        ImmutableArray<IrStackValue> incomingStack,
        ImmutableArray<IrSlotValue> incomingLocals,
        ImmutableArray<IrSlotValue> incomingArgs,
        ImmutableDictionary<int, int> incomingSavedDepths,
        bool isDynamic,
        int incomingMinDepth,
        Dictionary<int, BlockFlowState> blockStates,
        Action<int> enqueue,
        ref int nextValueId)
    {
        if (!function.BlocksById.TryGetValue(targetBlockId, out IrBasicBlock? targetBlock))
            return;

        ImmutableArray<IrStackValue> cleanIncomingStack = StripStackMetadata(incomingStack);
        int effectiveIncomingMin = isDynamic ? Math.Max(0, incomingMinDepth) : cleanIncomingStack.Length;
        incomingSavedDepths = PruneSavedDepthsAbove(incomingSavedDepths, effectiveIncomingMin);

        if (!blockStates.TryGetValue(targetBlockId, out BlockFlowState? existing))
        {
            HashSet<int>? dynamicEscaped = null;
            if (isDynamic && !cleanIncomingStack.IsEmpty)
            {
                dynamicEscaped = [];
                foreach (IrStackValue v in cleanIncomingStack)
                    dynamicEscaped.Add(v.Id);
            }
            blockStates[targetBlockId] = new BlockFlowState
            {
                EntryStack = isDynamic ? ImmutableArray<IrStackValue>.Empty : cleanIncomingStack,
                EntryLocals = incomingLocals,
                EntryArgs = incomingArgs,
                SavedDepths = incomingSavedDepths,
                DynamicEscapedValueIds = dynamicEscaped,
                IsDynamicDepth = isDynamic,
                MinStackDepth = effectiveIncomingMin,
            };
            enqueue(targetBlockId);
            return;
        }

        // Single-predecessor non-entry blocks (e.g. loop bodies and if/else arms) are not CFG join points:
        // propagate the single predecessor's narrowed edge state directly instead of widening across re-visits.
        // Verify the sole predecessor has exactly one outgoing edge to targetBlockId (taken == fallthrough
        // still creates two edges even though PredecessorBlockIds is deduplicated).
        bool isSinglePredecessorBlock = false;
        if (targetBlockId != function.EntryBlock.Id &&
            targetBlock.PredecessorBlockIds.Count == 1 &&
            targetBlock.PredecessorBlockIds[0] is int solePredId &&
            solePredId != targetBlockId &&
            function.BlocksById.TryGetValue(solePredId, out IrBasicBlock? solePred))
        {
            int matchingEdges = 0;
            foreach (IrControlFlowEdge e in solePred.OutgoingEdges)
            {
                if (e.TargetBlockId == targetBlockId && ++matchingEdges > 1)
                    break;
            }
            isSinglePredecessorBlock = matchingEdges == 1;
        }

        if (isSinglePredecessorBlock)
        {
            if (isDynamic && (!existing.EntryStack.IsEmpty || !cleanIncomingStack.IsEmpty))
            {
                existing.DynamicEscapedValueIds ??= [];
                foreach (IrStackValue v in existing.EntryStack)
                    existing.DynamicEscapedValueIds.Add(v.Id);
                foreach (IrStackValue v in cleanIncomingStack)
                    existing.DynamicEscapedValueIds.Add(v.Id);
            }
            ImmutableArray<IrStackValue> nextStack = isDynamic ? ImmutableArray<IrStackValue>.Empty : cleanIncomingStack;
            bool singleChanged =
                existing.IsDynamicDepth != isDynamic ||
                existing.MinStackDepth != effectiveIncomingMin ||
                !existing.EntryLocals.SequenceEqual(incomingLocals) ||
                !existing.EntryArgs.SequenceEqual(incomingArgs) ||
                !SavedDepthsEqual(existing.SavedDepths, incomingSavedDepths) ||
                !existing.EntryStack.SequenceEqual(nextStack);

            if (singleChanged)
            {
                existing.IsDynamicDepth = isDynamic;
                existing.MinStackDepth = effectiveIncomingMin;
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

        int nextMinDepth = Math.Min(existing.MinStackDepth, effectiveIncomingMin);
        if (nextMinDepth != existing.MinStackDepth)
        {
            existing.MinStackDepth = nextMinDepth;
            changed = true;
        }

        ImmutableDictionary<int, int> mergedSavedDepths = PruneSavedDepthsAbove(
            IntersectSavedDepths(existing.SavedDepths, incomingSavedDepths),
            nextMinDepth);
        if (mergedSavedDepths.Count != existing.SavedDepths.Count)
        {
            existing.SavedDepths = mergedSavedDepths;
            changed = true;
        }

        if (existing.IsDynamicDepth || isDynamic || existing.EntryStack.Length != incomingStack.Length)
        {
            if (!existing.EntryStack.IsEmpty || !cleanIncomingStack.IsEmpty)
            {
                existing.DynamicEscapedValueIds ??= [];
                foreach (IrStackValue v in existing.EntryStack)
                    existing.DynamicEscapedValueIds.Add(v.Id);
                foreach (IrStackValue v in cleanIncomingStack)
                    existing.DynamicEscapedValueIds.Add(v.Id);
            }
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
                existing.PhiIncomingValueIds ??= new List<int>[existing.EntryStack.Length];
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

                List<int> incomingList = existing.PhiIncomingValueIds[i] ??= [];
                if (cur.PhiBlockId != targetBlockId && cur.Id != phiId && !incomingList.Contains(cur.Id))
                    incomingList.Add(cur.Id);
                if (inc.Id != phiId && !incomingList.Contains(inc.Id))
                    incomingList.Add(inc.Id);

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
        if (metKind is IrValueKind.Integer or IrValueKind.Unknown && !metInt.HasValue &&
            cur.EffectiveIntRange is { } r1 && inc.EffectiveIntRange is { } r2)
        {
            IrIntRange joined = widen ? r1.WidenJoin(r2) : r1.Join(r2);
            if (metKind == IrValueKind.Integer && joined.IsConstant)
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
        ulong metVtableMask = metKind is IrValueKind.Array or IrValueKind.Struct &&
            cur.ObjectVtableSlotsMask != 0 && inc.ObjectVtableSlotsMask != 0
            ? cur.ObjectVtableSlotsMask | inc.ObjectVtableSlotsMask
            : 0;
        bool metNonNull = metKind == IrValueKind.Unknown && cur.IsKnownNonNull && inc.IsKnownNonNull;
        return new IrStackValue(id, metKind, metInt, metBool, definingInstructionIndex, phiBlockId, metRange, metNonNull)
        {
            ByteStringConstant = metBs,
            PointerTarget = metPtr,
            ObjectVtableSlotsMask = metVtableMask,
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


}
