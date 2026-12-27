// Copyright (C) 2015-2026 The Neo Project.
//
// IrDataFlow.BranchNarrowing.cs file belongs to the neo project and is free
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
    private static bool? TryEvalBranchTaken(OpCode branchOp, IReadOnlyList<IrStackValue> consumed)
    {
        if (IrOpStackEffect.IsSinglePredicateBranch(branchOp) &&
            consumed is [var cond] &&
            cond.TryGetTruthiness(out bool truthy))
        {
            return (branchOp is OpCode.JMPIF or OpCode.JMPIF_L) ? truthy : !truthy;
        }

        if (IrOpStackEffect.IsRelationalBranch(branchOp) &&
            consumed is [var l, var r] &&
            IrOptimizer.IsNonFaultingNumeric(l) &&
            IrOptimizer.IsNonFaultingNumeric(r) &&
            l.EffectiveIntRange is { } lr &&
            r.EffectiveIntRange is { } rr)
        {
            return TryEvalComparison(branchOp, lr, rr);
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

                case IrBranchPredicateKind.IsType when predicate.TargetKind != IrValueKind.Unknown:
                    IrValueKind narrowedKind = predicate.TargetKind;
                    NarrowSlot(predicate.TargetSlot, s =>
                    {
                        if (s.Kind != IrValueKind.Unknown)
                            return s;
                        if (narrowedKind == IrValueKind.Integer && s.IntRange is { } existingRange)
                        {
                            return existingRange.IsConstant
                                ? new IrSlotValue(IrValueKind.Integer, IntConstant: existingRange.Min)
                                : new IrSlotValue(IrValueKind.Integer, IntRange: existingRange);
                        }
                        return new IrSlotValue(narrowedKind);
                    });
                    NarrowStackValueId(predicate.TargetValueId, v =>
                    {
                        if (v.Kind != IrValueKind.Unknown)
                            return v;
                        if (narrowedKind == IrValueKind.Integer && v.IntRange is { } existingRange)
                        {
                            return existingRange.IsConstant
                                ? v with { Kind = IrValueKind.Integer, IntConstant = existingRange.Min, IntRange = null, KnownNonNull = false }
                                : v with { Kind = IrValueKind.Integer, IntRange = existingRange, KnownNonNull = false };
                        }
                        return v with { Kind = narrowedKind, IntRange = null, KnownNonNull = false };
                    });
                    break;

                case IrBranchPredicateKind.IsNotType:
                    break;

                default:
                    if (predicate.CompareRange is not { } cmpRange)
                        break;

                    if (predicate.CompareToSize)
                    {
                        IrIntRange? boundFromSize = TryRangeFromSizeBound(predicate.Kind, cmpRange);
                        if (boundFromSize is { } sizeBound)
                        {
                            NarrowSlot(predicate.TargetSlot, s => IntersectSlotIntRange(s, sizeBound));
                            NarrowStackValueId(predicate.TargetValueId, v => IntersectStackIntRange(v, sizeBound));
                        }
                    }
                    else if (predicate.NonNullProven)
                    {
                        NarrowSlot(predicate.TargetSlot, s => NarrowSlotRange(s, predicate.Kind, cmpRange));
                        NarrowStackValueId(predicate.TargetValueId, v => NarrowStackRange(v, predicate.Kind, cmpRange));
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

            if (right.EffectiveIntRange is { } rightRange && IrOptimizer.IsNonFaultingNumeric(right))
            {
                if (left.SizeOfValueId is not null || left.SizeOfSlot is not null)
                    ApplyPredicate(new IrBranchPredicate(relKind, left.SizeOfSlot, left.SizeOfValueId, rightRange, CompareToSize: true));
                ApplyPredicate(new IrBranchPredicate(relKind, left.SourceSlot, left.Id, rightRange, CompareToSize: false));
            }
            else
            {
                // Direct relational branches unconditionally call GetInteger() on both operands,
                // proving non-null numeric convertibility on both outgoing edges even without a bound.
                NarrowSlot(left.SourceSlot, static s => EnsureSlotNumericProven(s));
                NarrowStackValueId(left.Id, static v => EnsureStackNumericProven(v));
            }

            if (left.EffectiveIntRange is { } leftRange && IrOptimizer.IsNonFaultingNumeric(left))
            {
                IrBranchPredicateKind flipped = FlipRelationalKind(relKind);
                if (right.SizeOfValueId is not null || right.SizeOfSlot is not null)
                    ApplyPredicate(new IrBranchPredicate(flipped, right.SizeOfSlot, right.SizeOfValueId, leftRange, CompareToSize: true));
                ApplyPredicate(new IrBranchPredicate(flipped, right.SourceSlot, right.Id, leftRange, CompareToSize: false));
            }
            else
            {
                NarrowSlot(right.SourceSlot, static s => EnsureSlotNumericProven(s));
                NarrowStackValueId(right.Id, static v => EnsureStackNumericProven(v));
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

    private static IrIntRange? TryRangeFromSizeBound(IrBranchPredicateKind kind, IrIntRange rhsSizeRange)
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

    private static IrSlotValue EnsureSlotNumericProven(IrSlotValue slot)
        => slot.Kind == IrValueKind.Unknown && !slot.IntRange.HasValue
            ? slot with { IntRange = IrIntRange.Full, KnownNonNull = true }
            : slot;

    private static IrStackValue EnsureStackNumericProven(IrStackValue value)
        => value.Kind == IrValueKind.Unknown && !value.IntRange.HasValue
            ? value with { IntRange = IrIntRange.Full, KnownNonNull = true }
            : value;

    private static IrSlotValue NarrowSlotRange(IrSlotValue slot, IrBranchPredicateKind kind, IrIntRange rhs)
    {
        if (slot.Kind is not (IrValueKind.Integer or IrValueKind.Unknown))
            return slot;
        IrIntRange current = slot.EffectiveIntRange ?? IrIntRange.Full;
        if (NarrowIntRangeByRelation(current, kind, rhs) is not { } narrowed)
            return slot;
        if (slot.Kind == IrValueKind.Integer)
        {
            return narrowed.IsConstant
                ? new IrSlotValue(IrValueKind.Integer, IntConstant: narrowed.Min)
                : new IrSlotValue(IrValueKind.Integer, IntRange: narrowed);
        }
        // Preserve Kind = Unknown (the runtime item may be Boolean or <=32-byte ByteString) and never set IntConstant,
        // so ISTYPE Integer, CONVERT Integer, and EQUAL remain sound while numeric range proofs propagate.
        return slot with { IntRange = narrowed, KnownNonNull = true };
    }

    private static IrStackValue NarrowStackRange(IrStackValue value, IrBranchPredicateKind kind, IrIntRange rhs)
    {
        if (value.Kind is not (IrValueKind.Integer or IrValueKind.Unknown))
            return value;
        IrIntRange current = value.EffectiveIntRange ?? IrIntRange.Full;
        if (NarrowIntRangeByRelation(current, kind, rhs) is not { } narrowed)
            return value;
        if (value.Kind == IrValueKind.Integer)
        {
            return narrowed.IsConstant
                ? value with { IntConstant = narrowed.Min, IntRange = null }
                : value with { IntConstant = null, IntRange = narrowed };
        }
        return value with { IntRange = narrowed, KnownNonNull = true };
    }

}
