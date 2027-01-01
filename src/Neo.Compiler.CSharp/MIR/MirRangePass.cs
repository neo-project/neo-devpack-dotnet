// Copyright (C) 2015-2026 The Neo Project.
//
// MirRangePass.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.MIR;

/// <summary>
/// Single-pass dominator-tree integer interval and disequality analysis over SSA MIR.
/// Never assumes <see cref="MirOp.Param"/> is bounded because NeoVM ABI integers are untyped.
/// Marks provably safe range checks and division/modulo guards for elimination in <see cref="MirLowerer"/>.
/// </summary>
internal static class MirRangePass
{
    private readonly struct IntRange
    {
        public readonly bool HasMin;
        public readonly bool HasMax;
        public readonly BigInteger Min;
        public readonly BigInteger Max;
        public readonly HashSet<BigInteger>? NotEqual;

        public static readonly IntRange Top = default;

        public IntRange(bool hasMin, BigInteger min, bool hasMax, BigInteger max, HashSet<BigInteger>? notEqual = null)
        {
            HasMin = hasMin;
            Min = min;
            HasMax = hasMax;
            Max = max;
            NotEqual = notEqual;
        }

        public static IntRange Exact(BigInteger v) => new(true, v, true, v);
        public static IntRange Bounded(BigInteger min, BigInteger max) => new(true, min, true, max);
        // Contradictory branch conditions can leave an empty interval.
        public bool IsBounded => HasMin && HasMax && Min <= Max;

        public bool IsContainedIn(BigInteger min, BigInteger max) =>
            IsBounded && Min >= min && Max <= max;

        public bool CannotEqual(BigInteger value) =>
            (HasMin && value < Min) ||
            (HasMax && value > Max) ||
            (NotEqual is not null && NotEqual.Contains(value));

        public IntRange Intersect(IntRange other)
        {
            bool hMin = HasMin || other.HasMin;
            BigInteger min = HasMin && other.HasMin
                ? BigInteger.Max(Min, other.Min)
                : (HasMin ? Min : other.Min);
            bool hMax = HasMax || other.HasMax;
            BigInteger max = HasMax && other.HasMax
                ? BigInteger.Min(Max, other.Max)
                : (HasMax ? Max : other.Max);

            HashSet<BigInteger>? ne = null;
            if (NotEqual is not null || other.NotEqual is not null)
            {
                ne = [];
                if (NotEqual is not null) ne.UnionWith(NotEqual);
                if (other.NotEqual is not null) ne.UnionWith(other.NotEqual);
            }
            return new IntRange(hMin, min, hMax, max, ne);
        }

        public IntRange Union(IntRange other)
        {
            bool hMin = HasMin && other.HasMin;
            BigInteger min = hMin ? BigInteger.Min(Min, other.Min) : default;
            bool hMax = HasMax && other.HasMax;
            BigInteger max = hMax ? BigInteger.Max(Max, other.Max) : default;

            HashSet<BigInteger>? ne = null;
            if (NotEqual is not null && other.NotEqual is not null)
            {
                ne = [.. NotEqual];
                ne.IntersectWith(other.NotEqual);
                if (ne.Count == 0)
                    ne = null;
            }
            return new IntRange(hMin, min, hMax, max, ne);
        }

        public IntRange WithNotEqual(BigInteger value)
        {
            HashSet<BigInteger> ne = NotEqual is null ? [] : [.. NotEqual];
            ne.Add(value);
            return new IntRange(HasMin, Min, HasMax, Max, ne);
        }
    }

    public static void Run(MirFunction fn)
    {
        if (fn.Blocks.Count == 0)
            return;

        MirSsaBuilder.DomInfo dom = MirSsaBuilder.ComputeDominators(fn);
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        Dictionary<int, MirInst> defByVal = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                    defByVal[ins.Result] = ins;
            }
        }

        Dictionary<int, IntRange> baseRanges = [];

        IntRange Get(int valId) => baseRanges.GetValueOrDefault(valId, IntRange.Top);

        bool Dominates(int a, int b)
        {
            int cur = b;
            while (true)
            {
                if (cur == a) return true;
                if (!dom.Idom.TryGetValue(cur, out int parent) || parent == cur) return false;
                cur = parent;
            }
        }

        bool CanReachWithoutHeader(int start, int target, int header)
        {
            if (start == target) return true;
            if (start == header) return false;
            HashSet<int> seen = [start, header];
            Queue<int> q = new();
            q.Enqueue(start);
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                foreach (int s in byId[cur].Succs)
                {
                    if (s == target) return true;
                    if (seen.Add(s)) q.Enqueue(s);
                }
            }
            return false;
        }

        bool TryInferInductionBound(MirBlock header, MirInst phi, out IntRange inferred)
        {
            inferred = IntRange.Top;
            if (phi.Args.Count != 2 || phi.Type.Kind != MirTypeKind.Int)
                return false;
            if (!dom.Idom.ContainsKey(header.Id))
                return false;

            int initVal, nextVal, latchPred;
            bool d0 = dom.Idom.ContainsKey(phi.PhiBlocks[0]) && Dominates(header.Id, phi.PhiBlocks[0]);
            bool d1 = dom.Idom.ContainsKey(phi.PhiBlocks[1]) && Dominates(header.Id, phi.PhiBlocks[1]);
            if (d0 == d1)
                return false;
            if (d1)
            {
                initVal = phi.Args[0];
                nextVal = phi.Args[1];
                latchPred = phi.PhiBlocks[1];
            }
            else
            {
                initVal = phi.Args[1];
                nextVal = phi.Args[0];
                latchPred = phi.PhiBlocks[0];
            }

            if (!defByVal.TryGetValue(nextVal, out MirInst? stepIns) ||
                stepIns.Op is not (MirOp.Add or MirOp.Sub) ||
                stepIns.Args.Count != 2 ||
                stepIns.Type.Kind != MirTypeKind.Int)
                return false;

            BigInteger step;
            if (stepIns.Args[0] == phi.Result &&
                defByVal.TryGetValue(stepIns.Args[1], out MirInst? rStepDef) &&
                rStepDef.Op == MirOp.Const && rStepDef.ConstValue?.Value is BigInteger rs)
            {
                step = stepIns.Op == MirOp.Add ? rs : -rs;
            }
            else if (stepIns.Op == MirOp.Add &&
                stepIns.Args[1] == phi.Result &&
                defByVal.TryGetValue(stepIns.Args[0], out MirInst? lStepDef) &&
                lStepDef.Op == MirOp.Const && lStepDef.ConstValue?.Value is BigInteger ls)
            {
                step = ls;
            }
            else
            {
                return false;
            }

            if (step.IsZero)
                return false;

            if (header.Terminator is not { Op: MirOp.BrIf } term ||
                term.TrueBlock == term.FalseBlock ||
                !defByVal.TryGetValue(term.Args[0], out MirInst? cmp) ||
                cmp.Args.Count != 2 ||
                cmp.Op is not (MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge))
                return false;

            bool bodyIsTrue = CanReachWithoutHeader(term.TrueBlock, latchPred, header.Id) &&
                !CanReachWithoutHeader(term.FalseBlock, latchPred, header.Id);
            bool bodyIsFalse = CanReachWithoutHeader(term.FalseBlock, latchPred, header.Id) &&
                !CanReachWithoutHeader(term.TrueBlock, latchPred, header.Id);
            if (!bodyIsTrue && !bodyIsFalse)
                return false;

            MirOp op = bodyIsTrue ? cmp.Op : InvertComparison(cmp.Op);
            int boundVal;
            if (cmp.Args[0] == phi.Result)
            {
                boundVal = cmp.Args[1];
            }
            else if (cmp.Args[1] == phi.Result)
            {
                boundVal = cmp.Args[0];
                op = FlipComparison(op);
            }
            else
            {
                return false;
            }

            IntRange initRange = Get(initVal);
            IntRange boundRange = Get(boundVal);
            bool hasWidth = MirType.TryGetIntRange(phi.Type.IntWidth, out BigInteger wMin, out BigInteger wMax, out _);

            if (step > 0 && initRange.HasMin && op is MirOp.Lt or MirOp.Le && boundRange.HasMax)
            {
                BigInteger bodyMax = op == MirOp.Lt ? boundRange.Max - 1 : boundRange.Max;
                if (!hasWidth || (initRange.Min >= wMin && bodyMax + step <= wMax))
                {
                    inferred = new IntRange(true, initRange.Min, false, default);
                    return true;
                }
            }
            if (step < 0 && initRange.HasMax && op is MirOp.Gt or MirOp.Ge && boundRange.HasMin)
            {
                BigInteger bodyMin = op == MirOp.Gt ? boundRange.Min + 1 : boundRange.Min;
                if (!hasWidth || (initRange.Max <= wMax && bodyMin + step >= wMin))
                {
                    inferred = new IntRange(false, default, true, initRange.Max);
                    return true;
                }
            }
            return false;
        }

        void Walk(int blockId)
        {
            MirBlock b = byId[blockId];
            List<(int ValId, IntRange Prev)> saved = [];

            void ApplyRefinement(int valId, IntRange extra)
            {
                IntRange prev = baseRanges.GetValueOrDefault(valId, IntRange.Top);
                saved.Add((valId, prev));
                baseRanges[valId] = prev.Intersect(extra);
            }

            // Apply dominator-scoped branch refinement when this block has a single conditional predecessor.
            if (b.Preds.Count == 1 && byId.TryGetValue(b.Preds[0], out MirBlock? pred) &&
                pred.Terminator is { Op: MirOp.BrIf } term &&
                term.TrueBlock != term.FalseBlock &&
                defByVal.TryGetValue(term.Args[0], out MirInst? cmp) &&
                cmp.Args.Count == 2 &&
                cmp.Op is MirOp.Eq or MirOp.Ne or MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge)
            {
                bool isTrue = term.TrueBlock == blockId;
                if (TryExtractBranchRefinement(cmp, isTrue, defByVal, Get, out int targetVal, out IntRange refined))
                    ApplyRefinement(targetVal, refined);
            }

            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.Div || ins.Op == MirOp.Mod)
                {
                    IntRange lhs = Get(ins.Args[0]);
                    IntRange rhs = Get(ins.Args[1]);
                    if (rhs.CannotEqual(0))
                        ins.SkipDivZero = true;
                    if (!ins.SkipDivOverflow &&
                        ins.Type.IntWidth is MirIntWidth.Int32 or MirIntWidth.Int64 &&
                        MirType.TryGetIntRange(ins.Type.IntWidth, out BigInteger min, out _, out _) &&
                        (rhs.CannotEqual(-1) || lhs.CannotEqual(min)))
                    {
                        ins.SkipDivOverflow = true;
                    }
                }

                if (!ins.HasResult || ins.Type.Kind != MirTypeKind.Int)
                    continue;

                IntRange result = ins.Op == MirOp.Phi && TryInferInductionBound(b, ins, out IntRange indRange)
                    ? indRange
                    : EvalIntInst(ins, Get, defByVal);
                baseRanges[ins.Result] = result;
            }

            if (dom.Children.TryGetValue(blockId, out List<int>? kids))
            {
                foreach (int child in kids)
                    Walk(child);
            }

            for (int i = saved.Count - 1; i >= 0; i--)
                baseRanges[saved[i].ValId] = saved[i].Prev;
        }

        if (dom.Rpo.Count > 0)
            Walk(dom.Rpo[0]);
    }

    private static bool TryExtractBranchRefinement(
        MirInst cmp,
        bool isTrueBranch,
        Dictionary<int, MirInst> defByVal,
        System.Func<int, IntRange> get,
        out int targetVal,
        out IntRange refined)
    {
        targetVal = -1;
        refined = IntRange.Top;

        MirOp op = isTrueBranch ? cmp.Op : InvertComparison(cmp.Op);
        IntRange lRange = get(cmp.Args[0]);
        IntRange rRange = get(cmp.Args[1]);

        bool lExact = lRange.HasMin && lRange.HasMax && lRange.Min == lRange.Max;
        bool rExact = rRange.HasMin && rRange.HasMax && rRange.Min == rRange.Max;

        if (rExact && !lExact)
        {
            targetVal = cmp.Args[0];
            refined = RefineAgainstConst(op, rRange.Min);
        }
        else if (lExact && !rExact)
        {
            targetVal = cmp.Args[1];
            refined = RefineAgainstConst(FlipComparison(op), lRange.Min);
        }
        else if (rRange.HasMin || rRange.HasMax)
        {
            targetVal = cmp.Args[0];
            refined = RefineAgainstRange(op, rRange);
        }
        else if (lRange.HasMin || lRange.HasMax)
        {
            targetVal = cmp.Args[1];
            refined = RefineAgainstRange(FlipComparison(op), lRange);
        }
        else
        {
            return false;
        }

        if (!defByVal.TryGetValue(targetVal, out MirInst? targetDef) || targetDef.Type.Kind != MirTypeKind.Int)
            return false;

        return refined.HasMin || refined.HasMax || refined.NotEqual is not null;
    }

    private static IntRange RefineAgainstConst(MirOp op, BigInteger c) => op switch
    {
        MirOp.Eq => IntRange.Exact(c),
        MirOp.Ne => IntRange.Top.WithNotEqual(c),
        MirOp.Lt => new IntRange(false, default, true, c - 1),
        MirOp.Le => new IntRange(false, default, true, c),
        MirOp.Gt => new IntRange(true, c + 1, false, default),
        MirOp.Ge => new IntRange(true, c, false, default),
        _ => IntRange.Top,
    };

    private static IntRange RefineAgainstRange(MirOp op, IntRange other) => op switch
    {
        MirOp.Eq => new IntRange(other.HasMin, other.Min, other.HasMax, other.Max),
        MirOp.Lt when other.HasMax => new IntRange(false, default, true, other.Max - 1),
        MirOp.Le when other.HasMax => new IntRange(false, default, true, other.Max),
        MirOp.Gt when other.HasMin => new IntRange(true, other.Min + 1, false, default),
        MirOp.Ge when other.HasMin => new IntRange(true, other.Min, false, default),
        _ => IntRange.Top,
    };

    private static MirOp InvertComparison(MirOp op) => op switch
    {
        MirOp.Eq => MirOp.Ne,
        MirOp.Ne => MirOp.Eq,
        MirOp.Lt => MirOp.Ge,
        MirOp.Le => MirOp.Gt,
        MirOp.Gt => MirOp.Le,
        MirOp.Ge => MirOp.Lt,
        _ => op,
    };

    private static MirOp FlipComparison(MirOp op) => op switch
    {
        MirOp.Lt => MirOp.Gt,
        MirOp.Le => MirOp.Ge,
        MirOp.Gt => MirOp.Lt,
        MirOp.Ge => MirOp.Le,
        _ => op,
    };

    private static IntRange EvalIntInst(
        MirInst ins,
        System.Func<int, IntRange> get,
        Dictionary<int, MirInst> defByVal)
    {
        MirIntWidth width = ins.Type.IntWidth;
        bool hasWidthRange = MirType.TryGetIntRange(width, out BigInteger wMin, out BigInteger wMax, out _);

        switch (ins.Op)
        {
            case MirOp.Const when ins.ConstValue?.Value is BigInteger c:
                return IntRange.Exact(c);

            case MirOp.Param:
                // Never assume incoming ABI arguments are bounded to their declared C# width.
                return IntRange.Top;

            case MirOp.Copy:
                return get(ins.Args[0]);

            case MirOp.Convert:
                {
                    IntRange src = get(ins.Args[0]);
                    if (ins.SkipRangeCheck)
                        return src;
                    // Numeric equality can refine a ByteString without shortening it.
                    // Signed SIZE checks and unsigned masks still observe its representation.
                    if (hasWidthRange && src.IsContainedIn(wMin, wMax) && ins.HasScalarInputs(defByVal))
                    {
                        ins.SkipRangeCheck = true;
                        return src;
                    }
                    return hasWidthRange ? IntRange.Bounded(wMin, wMax) : IntRange.Top;
                }

            case MirOp.And:
                {
                    IntRange a = get(ins.Args[0]);
                    IntRange b = get(ins.Args[1]);
                    bool aMask = a.IsBounded && a.Min >= 0;
                    bool bMask = b.IsBounded && b.Min >= 0;
                    if (aMask && bMask)
                        return IntRange.Bounded(BigInteger.Zero, BigInteger.Min(a.Max, b.Max));
                    if (aMask)
                        return IntRange.Bounded(BigInteger.Zero, a.Max);
                    if (bMask)
                        return IntRange.Bounded(BigInteger.Zero, b.Max);
                    return IntRange.Top;
                }

            case MirOp.Add:
                {
                    IntRange a = get(ins.Args[0]);
                    IntRange b = get(ins.Args[1]);
                    if (a.IsBounded && b.IsBounded)
                    {
                        BigInteger lo = a.Min + b.Min;
                        BigInteger hi = a.Max + b.Max;
                        if (hasWidthRange && lo >= wMin && hi <= wMax)
                        {
                            ins.SkipRangeCheck = true;
                            return IntRange.Bounded(lo, hi);
                        }
                        if (!hasWidthRange)
                            return IntRange.Bounded(lo, hi);
                    }
                    return hasWidthRange ? IntRange.Bounded(wMin, wMax) : IntRange.Top;
                }

            case MirOp.Sub:
                {
                    IntRange a = get(ins.Args[0]);
                    IntRange b = get(ins.Args[1]);
                    if (a.IsBounded && b.IsBounded)
                    {
                        BigInteger lo = a.Min - b.Max;
                        BigInteger hi = a.Max - b.Min;
                        if (hasWidthRange && lo >= wMin && hi <= wMax)
                        {
                            ins.SkipRangeCheck = true;
                            return IntRange.Bounded(lo, hi);
                        }
                        if (!hasWidthRange)
                            return IntRange.Bounded(lo, hi);
                    }
                    return hasWidthRange ? IntRange.Bounded(wMin, wMax) : IntRange.Top;
                }

            case MirOp.Mul:
                {
                    IntRange a = get(ins.Args[0]);
                    IntRange b = get(ins.Args[1]);
                    if (a.IsBounded && b.IsBounded)
                    {
                        BigInteger p1 = a.Min * b.Min;
                        BigInteger p2 = a.Min * b.Max;
                        BigInteger p3 = a.Max * b.Min;
                        BigInteger p4 = a.Max * b.Max;
                        BigInteger lo = BigInteger.Min(BigInteger.Min(p1, p2), BigInteger.Min(p3, p4));
                        BigInteger hi = BigInteger.Max(BigInteger.Max(p1, p2), BigInteger.Max(p3, p4));
                        if (hasWidthRange && lo >= wMin && hi <= wMax)
                        {
                            ins.SkipRangeCheck = true;
                            return IntRange.Bounded(lo, hi);
                        }
                        if (!hasWidthRange)
                            return IntRange.Bounded(lo, hi);
                    }
                    return hasWidthRange ? IntRange.Bounded(wMin, wMax) : IntRange.Top;
                }

            case MirOp.Neg:
                {
                    IntRange a = get(ins.Args[0]);
                    if (a.IsBounded)
                    {
                        BigInteger lo = -a.Max;
                        BigInteger hi = -a.Min;
                        if (hasWidthRange && lo >= wMin && hi <= wMax)
                        {
                            ins.SkipRangeCheck = true;
                            return IntRange.Bounded(lo, hi);
                        }
                        if (!hasWidthRange)
                            return IntRange.Bounded(lo, hi);
                    }
                    // The minimum-preserving path does not narrow other out-of-range inputs.
                    return hasWidthRange && !ins.SkipRangeCheck && !ins.MayPreserveMinimum ? IntRange.Bounded(wMin, wMax) : IntRange.Top;
                }

            case MirOp.Len:
                return IntRange.Bounded(BigInteger.Zero, ExecutionEngineLimits.Default.MaxItemSize);

            case MirOp.ElemGet:
                // PICKITEM can read an arbitrary VM Array element even for a byte[] parameter.
                return IntRange.Top;

            // DIV and MOD do not narrow their results to the declared operand width.
            case MirOp.Div:
                {
                    IntRange a = get(ins.Args[0]);
                    IntRange b = get(ins.Args[1]);
                    if (a.IsBounded && b.IsBounded && a.Min >= 0 && b.Min >= 1)
                        return IntRange.Bounded(a.Min / b.Max, a.Max / b.Min);
                    return IntRange.Top;
                }

            case MirOp.Mod:
                {
                    IntRange a = get(ins.Args[0]);
                    IntRange b = get(ins.Args[1]);
                    if (a.IsBounded && b.IsBounded && a.Min >= 0 && b.Min >= 1)
                        return IntRange.Bounded(BigInteger.Zero, BigInteger.Min(a.Max, b.Max - 1));
                    return IntRange.Top;
                }

            case MirOp.BitNot when !MirType.IsUnsigned(width):
                {
                    IntRange input = get(ins.Args[0]);
                    return input.IsBounded ? IntRange.Bounded(~input.Max, ~input.Min) : IntRange.Top;
                }

            // An unsigned right shift does not mask an already unsigned operand.
            case MirOp.UShr when MirType.IsUnsigned(width):
                return IntRange.Top;

            case MirOp.Shl:
            case MirOp.UShr:
            case MirOp.BitNot:
                return hasWidthRange ? IntRange.Bounded(wMin, wMax) : IntRange.Top;

            case MirOp.Phi:
                {
                    if (ins.Args.Count == 0)
                        return IntRange.Top;
                    IntRange acc = get(ins.Args[0]);
                    if (!acc.IsBounded)
                        return IntRange.Top;
                    for (int i = 1; i < ins.Args.Count; i++)
                    {
                        IntRange next = get(ins.Args[i]);
                        if (!next.IsBounded)
                            return IntRange.Top;
                        acc = acc.Union(next);
                        if (!acc.IsBounded)
                            return IntRange.Top;
                    }
                    return acc;
                }

            default:
                _ = defByVal;
                return IntRange.Top;
        }
    }
}
