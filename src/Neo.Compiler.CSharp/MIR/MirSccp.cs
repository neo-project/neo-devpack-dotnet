// Copyright (C) 2015-2026 The Neo Project.
//
// MirSccp.cs file belongs to the neo project and is free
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
/// Sparse Conditional Constant Propagation (SCCP) over SSA MIR.
/// Never folds trapping division/modulo by zero or overflowing checked operations.
/// </summary>
internal static class MirSccp
{
    private enum LatticeKind : byte { Top, Const, Bottom }

    private readonly record struct LatticeVal(LatticeKind Kind, MirConst Value)
    {
        public static readonly LatticeVal Top = new(LatticeKind.Top, default);
        public static readonly LatticeVal Bottom = new(LatticeKind.Bottom, default);
        public static LatticeVal Constant(MirConst c) => new(LatticeKind.Const, c);

        public static LatticeVal Meet(LatticeVal a, LatticeVal b)
        {
            if (a.Kind == LatticeKind.Top) return b;
            if (b.Kind == LatticeKind.Top) return a;
            if (a.Kind == LatticeKind.Bottom || b.Kind == LatticeKind.Bottom) return Bottom;
            return Equals(a.Value.Value, b.Value.Value) && a.Value.Type.Equals(b.Value.Type) ? a : Bottom;
        }
    }

    public static bool Run(MirFunction fn)
    {
        if (fn.Blocks.Count == 0)
            return false;

        fn.RebuildCfgEdges();
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        Dictionary<int, LatticeVal> lattice = [];
        Dictionary<int, List<MirInst>> users = [];

        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                    lattice[ins.Result] = LatticeVal.Top;
                foreach (int arg in ins.Args)
                {
                    if (!users.TryGetValue(arg, out var list))
                    {
                        list = [];
                        users[arg] = list;
                    }
                    list.Add(ins);
                }
            }
        }

        HashSet<int> execBlocks = [];
        HashSet<(int From, int To)> execEdges = [];
        Queue<(int From, int To)> cfgWork = new();
        Queue<MirInst> ssaWork = new();

        void MarkEdge(int from, int to)
        {
            if (!execEdges.Add((from, to)))
                return;
            cfgWork.Enqueue((from, to));
        }

        void UpdateValue(MirInst ins, LatticeVal next)
        {
            if (!ins.HasResult)
                return;
            LatticeVal cur = lattice[ins.Result];
            LatticeVal merged = LatticeVal.Meet(cur, next);
            if (merged.Kind == cur.Kind && (merged.Kind != LatticeKind.Const || Equals(merged.Value.Value, cur.Value.Value)))
                return;
            lattice[ins.Result] = merged;
            if (users.TryGetValue(ins.Result, out var list))
            {
                foreach (MirInst u in list)
                    ssaWork.Enqueue(u);
            }
        }

        LatticeVal EvalInst(MirInst ins, int blockId)
        {
            if (ins.Op == MirOp.Phi)
            {
                LatticeVal acc = LatticeVal.Top;
                for (int i = 0; i < ins.Args.Count; i++)
                {
                    if (!execEdges.Contains((ins.PhiBlocks[i], blockId)))
                        continue;
                    acc = LatticeVal.Meet(acc, lattice.GetValueOrDefault(ins.Args[i], LatticeVal.Bottom));
                }
                return acc;
            }

            if (ins.Op == MirOp.Const && ins.ConstValue is { } cst)
            {
                // String folding assumes UTF-8 for Length and MaxComparableSize checks.
                // ByteString literals get their target-specific encoding during lowering.
                return cst.Type.Kind == MirTypeKind.ByteString ? LatticeVal.Bottom : LatticeVal.Constant(cst);
            }

            if (ins.Op is MirOp.Param or MirOp.LoadLocal or MirOp.CallDirect or MirOp.CallExtern or MirOp.ElemGet or MirOp.ElemSet or MirOp.FieldGet or MirOp.AllocAggregate or MirOp.CopyAggregate)
                return LatticeVal.Bottom;

            if (ins.Op == MirOp.Copy)
                return lattice.GetValueOrDefault(ins.Args[0], LatticeVal.Bottom);

            if (ins.Args.Count == 1)
            {
                LatticeVal a = lattice.GetValueOrDefault(ins.Args[0], LatticeVal.Bottom);
                if (a.Kind != LatticeKind.Const)
                    return a.Kind == LatticeKind.Top ? LatticeVal.Top : LatticeVal.Bottom;
                return TryFoldUnary(ins, a.Value, out MirConst folded) ? LatticeVal.Constant(folded) : LatticeVal.Bottom;
            }

            if (ins.Args.Count == 2)
            {
                LatticeVal a = lattice.GetValueOrDefault(ins.Args[0], LatticeVal.Bottom);
                LatticeVal b = lattice.GetValueOrDefault(ins.Args[1], LatticeVal.Bottom);
                if (a.Kind == LatticeKind.Bottom || b.Kind == LatticeKind.Bottom)
                    return LatticeVal.Bottom;
                if (a.Kind == LatticeKind.Top || b.Kind == LatticeKind.Top)
                    return LatticeVal.Top;
                return TryFoldBinary(ins, a.Value, b.Value, out MirConst folded) ? LatticeVal.Constant(folded) : LatticeVal.Bottom;
            }

            return LatticeVal.Bottom;
        }

        Dictionary<int, int> instBlock = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
                instBlock[ins.Result >= 0 ? ins.Result : -1] = b.Id;
        }

        void VisitTerminator(MirBlock b)
        {
            MirInst? term = b.Terminator;
            if (term is null)
                return;
            if (term.Op == MirOp.Br)
                MarkEdge(b.Id, term.TrueBlock);
            else if (term.Op == MirOp.BrIf)
            {
                LatticeVal cond = lattice.GetValueOrDefault(term.Args[0], LatticeVal.Bottom);
                if (cond.Kind == LatticeKind.Const && cond.Value.Value is bool flag)
                    MarkEdge(b.Id, flag ? term.TrueBlock : term.FalseBlock);
                else if (cond.Kind == LatticeKind.Bottom)
                {
                    MarkEdge(b.Id, term.TrueBlock);
                    MarkEdge(b.Id, term.FalseBlock);
                }
            }
        }

        // Seed entry block.
        int entryId = fn.Blocks[0].Id;
        execBlocks.Add(entryId);
        foreach (MirInst ins in byId[entryId].Insts)
            UpdateValue(ins, EvalInst(ins, entryId));
        VisitTerminator(byId[entryId]);

        while (cfgWork.Count > 0 || ssaWork.Count > 0)
        {
            while (cfgWork.Count > 0)
            {
                var (_, to) = cfgWork.Dequeue();
                MirBlock b = byId[to];
                bool firstVisit = execBlocks.Add(to);
                foreach (MirInst ins in b.Insts)
                {
                    if (!firstVisit && ins.Op != MirOp.Phi)
                        break;
                    UpdateValue(ins, EvalInst(ins, to));
                }
                if (firstVisit)
                    VisitTerminator(b);
            }

            while (ssaWork.Count > 0)
            {
                MirInst ins = ssaWork.Dequeue();
                int bId = ins.HasResult ? instBlock[ins.Result] : -1;
                if (bId >= 0 && !execBlocks.Contains(bId))
                    continue;
                if (ins.IsTerminator)
                {
                    foreach (MirBlock b in fn.Blocks)
                    {
                        if (ReferenceEquals(b.Terminator, ins) && execBlocks.Contains(b.Id))
                        {
                            VisitTerminator(b);
                            break;
                        }
                    }
                    continue;
                }
                if (bId >= 0)
                    UpdateValue(ins, EvalInst(ins, bId));
            }
        }

        bool changed = false;
        foreach (MirBlock b in fn.Blocks)
        {
            if (!execBlocks.Contains(b.Id))
                continue;
            int nextPhi = 0;
            for (int i = 0; i < b.Insts.Count; i++)
            {
                MirInst ins = b.Insts[i];
                if (ins.HasResult && ins.Op != MirOp.Const &&
                    lattice.TryGetValue(ins.Result, out LatticeVal lv) &&
                    lv.Kind == LatticeKind.Const)
                {
                    ins.Op = MirOp.Const;
                    ins.ConstValue = lv.Value;
                    ins.Args.Clear();
                    ins.PhiBlocks.Clear();
                    ins.LocalId = -1;
                    ins.IsChecked = false;
                    changed = true;
                }
                else if (ins.Op == MirOp.Phi)
                {
                    // Lowering scans the leading Phi instructions for edge copies.
                    // Move surviving Phis ahead of any constants folded above.
                    if (i != nextPhi)
                        (b.Insts[nextPhi], b.Insts[i]) = (ins, b.Insts[nextPhi]);
                    nextPhi++;
                }
                else if (ins.Op == MirOp.BrIf &&
                    lattice.TryGetValue(ins.Args[0], out LatticeVal cond) &&
                    cond.Kind == LatticeKind.Const && cond.Value.Value is bool flag)
                {
                    ins.Op = MirOp.Br;
                    ins.TrueBlock = flag ? ins.TrueBlock : ins.FalseBlock;
                    ins.FalseBlock = -1;
                    ins.Args.Clear();
                    changed = true;
                }
            }
        }

        if (changed || execBlocks.Count < fn.Blocks.Count)
        {
            MirSsaBuilder.PruneUnreachableBlocks(fn);
            MirSsaBuilder.RemoveTrivialPhis(fn);
            changed = true;
        }
        return changed;
    }

    private static bool TryFoldUnary(MirInst ins, MirConst a, out MirConst result)
    {
        result = default;
        switch (ins.Op)
        {
            case MirOp.Len when a.Value is string str:
                result = MirConst.FromInt(Utility.StrictUTF8.GetByteCount(str), MirIntWidth.Int32);
                return true;
            case MirOp.Not when a.Value is bool b:
                result = MirConst.FromBool(!b);
                return true;
            case MirOp.Neg when a.Value is BigInteger bi && ins.Type.Kind == MirTypeKind.Int:
                return TryMakeInt(-bi, ins.Type.IntWidth, ins.IsChecked, out result);
            case MirOp.BitNot when a.Value is BigInteger bi && ins.Type.Kind == MirTypeKind.Int:
                return TryMakeInt(~bi, ins.Type.IntWidth, isChecked: false, out result);
            case MirOp.Convert:
                if (ins.Type.Kind == MirTypeKind.Int && a.Value is BigInteger bi2)
                    return TryMakeInt(bi2, ins.CastWidth, ins.IsChecked, out result);
                if (ins.Type.Kind == MirTypeKind.Bool && a.Value is bool b2)
                {
                    result = MirConst.FromBool(b2);
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    private static bool TryFoldBinary(MirInst ins, MirConst a, MirConst b, out MirConst result)
    {
        result = default;
        if (ins.Type.Kind == MirTypeKind.String && ins.Op == MirOp.Add && a.Value is string sa && b.Value is string sb)
        {
            // Keep folded concatenations within PUSHDATA1. Repeated doubling can otherwise
            // turn a small program into a huge literal before CAT reaches MaxItemSize.
            if ((long)Utility.StrictUTF8.GetByteCount(sa) + Utility.StrictUTF8.GetByteCount(sb) > byte.MaxValue)
                return false;
            result = MirConst.FromString(sa + sb);
            return true;
        }
        if (ins.Op is MirOp.Eq or MirOp.Ne)
        {
            // ByteString.Equals checks the left operand before testing the right for null.
            if (a.Value is string lhs && (Utility.StrictUTF8.GetByteCount(lhs) > ExecutionEngineLimits.Default.MaxComparableSize ||
                b.Value is string rhs && Utility.StrictUTF8.GetByteCount(rhs) > ExecutionEngineLimits.Default.MaxComparableSize))
                return false;
            if (a.Value is string s1 && b.Value is string s2)
            {
                result = MirConst.FromBool(ins.Op == MirOp.Eq ? s1 == s2 : s1 != s2);
                return true;
            }
            if (a.Value is bool b1 && b.Value is bool b2)
            {
                result = MirConst.FromBool(ins.Op == MirOp.Eq ? b1 == b2 : b1 != b2);
                return true;
            }
            if (a.Value is BigInteger i1 && b.Value is BigInteger i2)
            {
                result = MirConst.FromBool(ins.Op == MirOp.Eq ? i1 == i2 : i1 != i2);
                return true;
            }
            if (a.Value is null || b.Value is null)
            {
                bool bothNull = a.Value is null && b.Value is null;
                result = MirConst.FromBool(ins.Op == MirOp.Eq ? bothNull : !bothNull);
                return true;
            }
            return false;
        }

        if (a.Value is bool lb && b.Value is bool rb)
        {
            result = ins.Op switch
            {
                MirOp.And => MirConst.FromBool(lb & rb),
                MirOp.Or => MirConst.FromBool(lb | rb),
                MirOp.Xor => MirConst.FromBool(lb ^ rb),
                _ => default,
            };
            return ins.Op is MirOp.And or MirOp.Or or MirOp.Xor;
        }

        if (a.Value is not BigInteger left || b.Value is not BigInteger right)
            return false;

        switch (ins.Op)
        {
            case MirOp.Lt: result = MirConst.FromBool(left < right); return true;
            case MirOp.Le: result = MirConst.FromBool(left <= right); return true;
            case MirOp.Gt: result = MirConst.FromBool(left > right); return true;
            case MirOp.Ge: result = MirConst.FromBool(left >= right); return true;
            case MirOp.Add: return TryMakeInt(left + right, ins.Type.IntWidth, ins.IsChecked, out result);
            case MirOp.Sub: return TryMakeInt(left - right, ins.Type.IntWidth, ins.IsChecked, out result);
            case MirOp.Mul: return TryMakeInt(left * right, ins.Type.IntWidth, ins.IsChecked, out result);
            case MirOp.Div:
                if (right.IsZero)
                    return false;
                if (MirType.TryGetIntRange(ins.Type.IntWidth, out BigInteger dMin, out _, out _) && left == dMin && right == -1)
                    return false;
                return TryMakeInt(left / right, ins.Type.IntWidth, ins.IsChecked, out result);
            case MirOp.Mod:
                if (right.IsZero)
                    return false;
                if (MirType.TryGetIntRange(ins.Type.IntWidth, out BigInteger mMin, out _, out _) && left == mMin && right == -1)
                    return false;
                return TryMakeInt(left % right, ins.Type.IntWidth, ins.IsChecked, out result);
            case MirOp.And: return TryMakeInt(left & right, ins.Type.IntWidth, isChecked: false, out result);
            case MirOp.Or: return TryMakeInt(left | right, ins.Type.IntWidth, isChecked: false, out result);
            case MirOp.Xor: return TryMakeInt(left ^ right, ins.Type.IntWidth, isChecked: false, out result);
            case MirOp.Shl:
                {
                    if (!TryNormalizeShiftCount(ins.Type.IntWidth, right, out int shift) || shift > 64)
                        return false;
                    return TryMakeInt(left << shift, ins.Type.IntWidth, isChecked: false, out result);
                }
            case MirOp.Shr:
                {
                    if (!TryNormalizeShiftCount(ins.Type.IntWidth, right, out int shift))
                        return false;
                    return TryMakeInt(left >> shift, ins.Type.IntWidth, isChecked: false, out result);
                }
            case MirOp.UShr:
                {
                    if (!TryNormalizeShiftCount(ins.Type.IntWidth, right, out int shift))
                        return false;
                    BigInteger unsigned = MirType.TryGetUnsignedShiftMask(ins.Type.IntWidth, out BigInteger mask)
                        ? left & mask
                        : left;
                    if (unsigned < 0)
                        return false;
                    return TryMakeInt(unsigned >> shift, ins.Type.IntWidth, isChecked: false, out result);
                }
            default:
                return false;
        }
    }

    private static bool TryNormalizeShiftCount(MirIntWidth width, BigInteger raw, out int count)
    {
        count = 0;
        if (width == MirIntWidth.BigInt)
        {
            if (raw < 0 || raw > 64)
                return false;
            count = (int)raw;
            return true;
        }
        int mask = width is MirIntWidth.Int64 or MirIntWidth.UInt64 ? 0x3F : 0x1F;
        count = (int)(raw & mask);
        return true;
    }

    private static bool TryMakeInt(BigInteger value, MirIntWidth width, bool isChecked, out MirConst result)
    {
        result = default;
        if (width == MirIntWidth.BigInt)
        {
            if (!IR.IrOpStackEffect.FitsNeoVmInteger(value))
                return false;
            result = MirConst.FromInt(value, width);
            return true;
        }
        if (!MirType.TryGetIntRange(width, out BigInteger min, out BigInteger max, out BigInteger mask))
            return false;
        if (value >= min && value <= max)
        {
            result = MirConst.FromInt(value, width);
            return true;
        }
        if (isChecked)
            return false;
        BigInteger wrapped = value & mask;
        if (min < 0 && wrapped > max)
            wrapped -= mask + 1;
        result = MirConst.FromInt(wrapped, width);
        return true;
    }
}
