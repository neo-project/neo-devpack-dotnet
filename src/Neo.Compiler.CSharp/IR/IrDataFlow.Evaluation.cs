// Copyright (C) 2015-2026 The Neo Project.
//
// IrDataFlow.Evaluation.cs file belongs to the neo project and is free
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
                if (instruction.Operand.Length == 1 && inputs.Length == 1)
                {
                    StackItemType targetType = (StackItemType)instruction.Operand.Span[0];
                    if (targetType == StackItemType.Any ||
                        !Enum.IsDefined(typeof(StackItemType), targetType))
                    {
                        return fresh(IrValueKind.Unknown, null, null, null);
                    }

                    IrValueKind kind = IrValueKindExtensions.FromStackItemType(targetType);
                    if (kind == IrValueKind.Unknown)
                        return fresh(IrValueKind.Unknown, null, null, null);

                    // NeoVM Null.ConvertTo returns StackItem.Null for every valid target type.
                    if (inputs[0].Kind == IrValueKind.Null)
                        return fresh(IrValueKind.Null, null, null, null);
                    if (!inputs[0].IsKnownNonNull)
                        return fresh(IrValueKind.Unknown, null, null, null);

                    if (kind == IrValueKind.Boolean && inputs[0].TryGetTruthiness(out bool truthy))
                        return fresh(IrValueKind.Boolean, null, truthy, null);
                    if (kind == IrValueKind.Integer)
                    {
                        if (inputs[0].IntConstant.HasValue)
                            return fresh(IrValueKind.Integer, inputs[0].IntConstant, null, null);
                        if (inputs[0].EffectiveIntRange is { } convRange)
                            return fresh(IrValueKind.Integer, null, null, convRange);
                        if (inputs[0].Kind == IrValueKind.Boolean)
                        {
                            return inputs[0].BoolConstant is bool convBool
                                ? fresh(IrValueKind.Integer, convBool ? BigInteger.One : BigInteger.Zero, null, null)
                                : fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Zero, BigInteger.One));
                        }
                    }
                    if (kind == IrValueKind.ByteString &&
                        inputs[0].Kind == IrValueKind.ByteString && inputs[0].ByteStringConstant is { } bs)
                    {
                        return fresh(IrValueKind.ByteString, null, null, null) with { ByteStringConstant = bs };
                    }
                    if (kind == IrValueKind.Pointer && inputs[0].Kind == IrValueKind.Pointer)
                    {
                        return fresh(IrValueKind.Pointer, null, null, null) with { PointerTarget = inputs[0].PointerTarget };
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
                if (inputs is [{ EffectiveIntRange: { } nzRange }])
                {
                    if (nzRange.Min > BigInteger.Zero || nzRange.Max < BigInteger.Zero)
                        return fresh(IrValueKind.Boolean, null, true, null);
                    if (nzRange.Min.IsZero && nzRange.Max.IsZero)
                        return fresh(IrValueKind.Boolean, null, false, null);
                }
                if (inputs.Length == 1)
                {
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(
                            IrBranchPredicateKind.IntNotEqual,
                            inputs[0].SourceSlot,
                            inputs[0].Id,
                            IrIntRange.Exact(BigInteger.Zero)),
                    };
                }
                return fresh(IrValueKind.Boolean, null, null, null);

            case OpCode.ISTYPE:
                if (instruction.Operand.Length == 1 && inputs.Length == 1)
                {
                    StackItemType targetType = (StackItemType)instruction.Operand.Span[0];
                    IrValueKind targetKind = IrValueKindExtensions.FromStackItemType(targetType);
                    if (targetType != StackItemType.Any &&
                        Enum.IsDefined(typeof(StackItemType), targetType) &&
                        targetKind != IrValueKind.Unknown)
                    {
                        IrValueKind isTypeKind = inputs[0].Kind;
                        if (isTypeKind != IrValueKind.Unknown)
                        {
                            bool matched = isTypeKind != IrValueKind.Null && isTypeKind == targetKind;
                            return fresh(IrValueKind.Boolean, null, matched, null);
                        }
                        return fresh(IrValueKind.Boolean, null, null, null) with
                        {
                            Predicate = new IrBranchPredicate(IrBranchPredicateKind.IsType, inputs[0].SourceSlot, inputs[0].Id, TargetKind: targetKind),
                        };
                    }
                }
                return fresh(IrValueKind.Boolean, null, null, null);

            case OpCode.PICKITEM:
                if (inputs.Length == 2 && inputs[0].Kind is IrValueKind.ByteString or IrValueKind.Buffer)
                {
                    if (inputs[0].ByteStringConstant is { } bsItem &&
                        inputs[1].IntConstant is { } bsIdx &&
                        bsIdx >= 0 && bsIdx < bsItem.Bytes.Length)
                    {
                        return fresh(IrValueKind.Integer, bsItem.Bytes.Span[(int)bsIdx], null, null);
                    }
                    return fresh(IrValueKind.Integer, null, null, new IrIntRange(BigInteger.Zero, new BigInteger(255)));
                }
                return fresh(IrValueKind.Unknown, null, null, null);

            case OpCode.WITHIN:
                if (inputs.Length == 3)
                {
                    if (inputs[0].IntConstant is { } wx &&
                        inputs[1].IntConstant is { } wa &&
                        inputs[2].IntConstant is { } wb)
                    {
                        return fresh(IrValueKind.Boolean, null, wx >= wa && wx < wb, null);
                    }
                    if (IrOptimizer.IsNonFaultingNumeric(inputs[0]) &&
                        IrOptimizer.IsNonFaultingNumeric(inputs[1]) &&
                        IrOptimizer.IsNonFaultingNumeric(inputs[2]) &&
                        inputs[0].EffectiveIntRange is { } rx &&
                        inputs[1].EffectiveIntRange is { } ra &&
                        inputs[2].EffectiveIntRange is { } rb)
                    {
                        if (rx.Min >= ra.Max && rx.Max < rb.Min)
                            return fresh(IrValueKind.Boolean, null, true, null);
                        if (rx.Max < ra.Min || rx.Min >= rb.Max)
                            return fresh(IrValueKind.Boolean, null, false, null);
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

        if (inputs is [var lRangeVal, var rRangeVal] &&
            lRangeVal.EffectiveIntRange is { } lr &&
            rRangeVal.EffectiveIntRange is { } rr &&
            ((op is OpCode.EQUAL or OpCode.NOTEQUAL &&
              lRangeVal.Kind == IrValueKind.Integer &&
              rRangeVal.Kind == IrValueKind.Integer) ||
             (op is OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE &&
              IrOptimizer.IsNonFaultingNumeric(lRangeVal) &&
              IrOptimizer.IsNonFaultingNumeric(rRangeVal))))
        {
            bool? rangeCmp = TryEvalComparison(op, lr, rr);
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

        if (inputs is [{ ByteStringConstant: { } bsl }, { ByteStringConstant: { } bsr }] &&
            bsl.Bytes.Length <= (int)ExecutionEngineLimits.Default.MaxComparableSize &&
            bsr.Bytes.Length <= (int)ExecutionEngineLimits.Default.MaxComparableSize)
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
                bool comparableSafe = inputs[0].Kind == IrValueKind.Null
                    ? inputs[1].IsKnownNonNull
                    : (inputs[1].Kind == IrValueKind.Null && inputs[0].IsKnownNonNull && IrOptimizer.CanEqualNullWithoutFault(inputs[0]));
                if (comparableSafe)
                {
                    if (op == OpCode.EQUAL) return fresh(IrValueKind.Boolean, null, false, null);
                    if (op == OpCode.NOTEQUAL) return fresh(IrValueKind.Boolean, null, true, null);
                }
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
            inputs[0].Kind is IrValueKind.Integer or IrValueKind.Unknown &&
            inputs[1].Kind is IrValueKind.Integer or IrValueKind.Unknown &&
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

            // LT/LE/GT/GE return false on Null without calling GetInteger(), so the false outcome only
            // proves GetInteger() succeeded when both operands were already proven non-null.
            bool isNullSafeRel = op is OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE;
            bool nonNullOnFalse = !isNullSafeRel || (inputs[0].IsKnownNonNull && inputs[1].IsKnownNonNull);

            if (inputs[1].EffectiveIntRange is { } rhsRange && IrOptimizer.IsNonFaultingNumeric(inputs[1]))
            {
                if (inputs[0].SizeOfValueId is not null || inputs[0].SizeOfSlot is not null)
                {
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(predKind, inputs[0].SizeOfSlot, inputs[0].SizeOfValueId, rhsRange, CompareToSize: true),
                    };
                }
                return fresh(IrValueKind.Boolean, null, null, null) with
                {
                    Predicate = new IrBranchPredicate(
                        predKind,
                        inputs[0].SourceSlot,
                        inputs[0].Id,
                        rhsRange,
                        CompareToSize: false,
                        NonNullProven: true,
                        NegatedNonNullProven: nonNullOnFalse),
                };
            }
            if (inputs[0].EffectiveIntRange is { } lhsRange && IrOptimizer.IsNonFaultingNumeric(inputs[0]))
            {
                IrBranchPredicateKind flipped = FlipRelationalKind(predKind);
                if (inputs[1].SizeOfValueId is not null || inputs[1].SizeOfSlot is not null)
                {
                    return fresh(IrValueKind.Boolean, null, null, null) with
                    {
                        Predicate = new IrBranchPredicate(flipped, inputs[1].SizeOfSlot, inputs[1].SizeOfValueId, lhsRange, CompareToSize: true),
                    };
                }
                return fresh(IrValueKind.Boolean, null, null, null) with
                {
                    Predicate = new IrBranchPredicate(
                        flipped,
                        inputs[1].SourceSlot,
                        inputs[1].Id,
                        lhsRange,
                        CompareToSize: false,
                        NonNullProven: true,
                        NegatedNonNullProven: nonNullOnFalse),
                };
            }
        }

        return fresh(IrValueKind.Boolean, null, null, null);
    }
}
