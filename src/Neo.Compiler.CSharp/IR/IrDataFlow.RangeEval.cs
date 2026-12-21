// Copyright (C) 2015-2026 The Neo Project.
//
// IrDataFlow.RangeEval.cs file belongs to the neo project and is free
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

}
