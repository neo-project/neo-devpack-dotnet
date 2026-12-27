// Copyright (C) 2015-2026 The Neo Project.
//
// IrIntRange.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Closed signed integer interval <c>[Min, Max]</c> within NeoVM's 32-byte signed integer domain.
/// </summary>
public readonly record struct IrIntRange(BigInteger Min, BigInteger Max)
{
    public static readonly BigInteger NeoVmMin = -(BigInteger.One << 255);
    public static readonly BigInteger NeoVmMax = (BigInteger.One << 255) - BigInteger.One;
    public static readonly IrIntRange Full = new(NeoVmMin, NeoVmMax);
    public static readonly IrIntRange Int32 = new(int.MinValue, int.MaxValue);
    public static readonly IrIntRange NonNegativeInt32 = new(BigInteger.Zero, int.MaxValue);

    public bool IsConstant => Min == Max;

    public static IrIntRange Exact(BigInteger value) => new(value, value);

    public static IrIntRange? ClampToNeoVm(BigInteger min, BigInteger max)
    {
        BigInteger lo = BigInteger.Max(min, NeoVmMin);
        BigInteger hi = BigInteger.Min(max, NeoVmMax);
        return lo <= hi ? new IrIntRange(lo, hi) : null;
    }

    public IrIntRange Join(IrIntRange other)
        => new(BigInteger.Min(Min, other.Min), BigInteger.Max(Max, other.Max));

    public IrIntRange WidenJoin(IrIntRange incoming)
    {
        BigInteger nextMin = incoming.Min < Min ? WidenDown(incoming.Min) : Min;
        BigInteger nextMax = incoming.Max > Max ? WidenUp(incoming.Max) : Max;
        return new IrIntRange(nextMin, nextMax);
    }

    public IrIntRange? Intersect(IrIntRange other)
    {
        BigInteger lo = BigInteger.Max(Min, other.Min);
        BigInteger hi = BigInteger.Min(Max, other.Max);
        return lo <= hi ? new IrIntRange(lo, hi) : null;
    }

    public IrIntRange ToByteSizeRange()
    {
        int minBytes = IrOpStackEffect.GetSignedIntegerByteSize(Min);
        int maxBytes = IrOpStackEffect.GetSignedIntegerByteSize(Max);
        int lo = (Min <= BigInteger.Zero && Max >= BigInteger.Zero) ? 0 : Math.Min(minBytes, maxBytes);
        int hi = Math.Max(minBytes, maxBytes);
        return new IrIntRange(lo, hi);
    }

    public static IrIntRange? FromMaxByteSize(int maxBytes)
    {
        if (maxBytes < 0)
            return null;
        if (maxBytes == 0)
            return new IrIntRange(BigInteger.Zero, BigInteger.Zero);
        if (maxBytes >= 32)
            return Full;
        BigInteger limit = BigInteger.One << (maxBytes * 8 - 1);
        return new IrIntRange(-limit, limit - BigInteger.One);
    }

    private static BigInteger WidenDown(BigInteger value)
    {
        if (value >= BigInteger.Zero) return BigInteger.Zero;
        if (value >= int.MinValue) return int.MinValue;
        if (value >= long.MinValue) return long.MinValue;
        return NeoVmMin;
    }

    private static BigInteger WidenUp(BigInteger value)
    {
        if (value <= BigInteger.Zero) return BigInteger.Zero;
        if (value <= int.MaxValue) return int.MaxValue;
        if (value <= long.MaxValue) return long.MaxValue;
        return NeoVmMax;
    }

    public override string ToString() => $"[{Min}..{Max}]";
}
