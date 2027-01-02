// Copyright (C) 2015-2026 The Neo Project.
//
// MirGvn.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.MIR;

/// <summary>
/// Dominator-tree Global Value Numbering (GVN) and NeoVM-sound algebraic simplification over SSA MIR.
/// Never folds fixed-width identities on values whose range is not yet proven bounded.
/// </summary>
internal static class MirGvn
{
    private readonly record struct ExprKey(
        MirOp Op,
        MirType Type,
        MirIntWidth CastWidth,
        bool IsChecked,
        bool SkipRangeCheck,
        bool SkipDivZero,
        bool SkipDivOverflow,
        int A,
        int B);

    public static int Run(MirFunction fn)
    {
        if (fn.Blocks.Count == 0)
            return 0;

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

        // A dominating read may precede a mutation on a back edge.
        bool mayMutate = fn.Blocks.Exists(static b => b.MayMutateStorage);
        Dictionary<int, int> remap = [];
        Dictionary<ExprKey, int> table = [];
        Dictionary<(MirType Type, object? Value), int> constTable = [];
        int changes = 0;

        int Resolve(int valId)
        {
            while (remap.TryGetValue(valId, out int next) && next != valId)
                valId = next;
            return valId;
        }

        bool IsConstInt(int valId, out BigInteger value)
        {
            value = default;
            if (defByVal.TryGetValue(valId, out MirInst? def) &&
                def.Op == MirOp.Const &&
                def.ConstValue?.Value is BigInteger bi)
            {
                value = bi;
                return true;
            }
            return false;
        }

        void Walk(int blockId)
        {
            MirBlock b = byId[blockId];
            List<ExprKey> added = [];
            HashSet<int> numericInputs = [];
            List<(MirType Type, object? Value)> addedConsts = [];

            for (int i = 0; i < b.Insts.Count; i++)
            {
                MirInst ins = b.Insts[i];
                for (int a = 0; a < ins.Args.Count; a++)
                    ins.Args[a] = Resolve(ins.Args[a]);

                if (!ins.HasResult)
                    continue;

                if (ins.Op == MirOp.Copy && ins.Args.Count == 1)
                {
                    remap[ins.Result] = ins.Args[0];
                    b.Insts.RemoveAt(i--);
                    changes++;
                    continue;
                }

                if (TrySimplify(ins, defByVal, numericInputs, IsConstInt, out int replacementVal, out MirConst? constVal))
                {
                    if (constVal is { } cv)
                    {
                        ins.Op = MirOp.Const;
                        ins.ConstValue = cv;
                        ins.Args.Clear();
                        ins.IsChecked = false;
                        ins.SkipRangeCheck = false;
                        ins.SkipDivZero = false;
                        ins.SkipDivOverflow = false;
                        changes++;
                    }
                    // Successful conversion does not change the original stack representation.
                    else if (defByVal.TryGetValue(replacementVal, out var original) && original.ProducesScalar)
                    {
                        remap[ins.Result] = Resolve(replacementVal);
                        b.Insts.RemoveAt(i--);
                        changes++;
                        continue;
                    }
                }

                if (ins.Op == MirOp.Const && ins.ConstValue is { } cst)
                {
                    var cKey = (cst.Type, cst.Value);
                    if (constTable.TryGetValue(cKey, out int existingConst))
                    {
                        remap[ins.Result] = Resolve(existingConst);
                        b.Insts.RemoveAt(i--);
                        changes++;
                    }
                    else
                    {
                        constTable[cKey] = ins.Result;
                        addedConsts.Add(cKey);
                    }
                    continue;
                }

                if (!IsCseEligible(ins, defByVal, mayMutate))
                    continue;

                int a0 = ins.Args[0];
                int a1 = ins.Args.Count > 1 ? ins.Args[1] : -1;
                if (IsCommutative(ins, defByVal) && a0 > a1)
                    (a0, a1) = (a1, a0);

                ExprKey key = new(ins.Op, ins.Type, ins.CastWidth, ins.IsChecked, ins.SkipRangeCheck, ins.SkipDivZero, ins.SkipDivOverflow, a0, a1);
                if (table.TryGetValue(key, out int existing))
                {
                    remap[ins.Result] = Resolve(existing);
                    b.Insts.RemoveAt(i--);
                    changes++;
                }
                else
                {
                    table[key] = ins.Result;
                    added.Add(key);
                    // These operations are retained even if their result is unused.
                    // Reaching the next instruction proves both numeric conversions.
                    if (ins.Type.Kind == MirTypeKind.Int && ins.Type.IntWidth == MirIntWidth.BigInt &&
                        ins.Op is MirOp.Add or MirOp.Sub or MirOp.Mul)
                        numericInputs.UnionWith(ins.Args);
                }
            }

            if (dom.Children.TryGetValue(blockId, out List<int>? kids))
            {
                foreach (int child in kids)
                    Walk(child);
            }

            for (int i = addedConsts.Count - 1; i >= 0; i--)
                constTable.Remove(addedConsts[i]);
            for (int i = added.Count - 1; i >= 0; i--)
                table.Remove(added[i]);
        }

        if (dom.Rpo.Count > 0)
            Walk(dom.Rpo[0]);

        if (changes > 0)
        {
            foreach (MirBlock b in fn.Blocks)
            {
                foreach (MirInst ins in b.Insts)
                {
                    for (int a = 0; a < ins.Args.Count; a++)
                        ins.Args[a] = Resolve(ins.Args[a]);
                }
            }
        }

        return changes;
    }

    private static bool TrySimplify(
        MirInst ins,
        Dictionary<int, MirInst> defByVal,
        HashSet<int> numericInputs,
        TryConstIntDelegate isConstInt,
        out int replacementVal,
        out MirConst? constVal)
    {
        replacementVal = -1;
        constVal = null;
        if (!ins.HasScalarInputs(defByVal, numericInputs))
            return false;

        switch (ins.Op)
        {
            case MirOp.Add when ins.Type.Kind == MirTypeKind.Int && ins.Args.Count == 2:
                if (ins.Type.IntWidth == MirIntWidth.BigInt || ins.SkipRangeCheck)
                {
                    if (isConstInt(ins.Args[1], out BigInteger r) && r.IsZero)
                    {
                        replacementVal = ins.Args[0];
                        return true;
                    }
                    if (isConstInt(ins.Args[0], out BigInteger l) && l.IsZero)
                    {
                        replacementVal = ins.Args[1];
                        return true;
                    }
                }
                return false;

            case MirOp.Sub when ins.Type.Kind == MirTypeKind.Int && ins.Args.Count == 2:
                if ((ins.Type.IntWidth == MirIntWidth.BigInt || ins.SkipRangeCheck) &&
                    isConstInt(ins.Args[1], out BigInteger sr) && sr.IsZero)
                {
                    replacementVal = ins.Args[0];
                    return true;
                }
                if (ins.Args[0] == ins.Args[1])
                {
                    constVal = MirConst.FromInt(BigInteger.Zero, ins.Type.IntWidth);
                    return true;
                }
                return false;

            case MirOp.Mul when ins.Type.Kind == MirTypeKind.Int && ins.Args.Count == 2:
                if (isConstInt(ins.Args[1], out BigInteger mr))
                {
                    if (mr.IsZero)
                    {
                        constVal = MirConst.FromInt(BigInteger.Zero, ins.Type.IntWidth);
                        return true;
                    }
                    if (mr.IsOne && (ins.Type.IntWidth == MirIntWidth.BigInt || ins.SkipRangeCheck))
                    {
                        replacementVal = ins.Args[0];
                        return true;
                    }
                }
                if (isConstInt(ins.Args[0], out BigInteger ml))
                {
                    if (ml.IsZero)
                    {
                        constVal = MirConst.FromInt(BigInteger.Zero, ins.Type.IntWidth);
                        return true;
                    }
                    if (ml.IsOne && (ins.Type.IntWidth == MirIntWidth.BigInt || ins.SkipRangeCheck))
                    {
                        replacementVal = ins.Args[1];
                        return true;
                    }
                }
                return false;

            case MirOp.And when ins.Args.Count == 2:
                if (ins.Args[0] == ins.Args[1])
                {
                    replacementVal = ins.Args[0];
                    return true;
                }
                if (ins.Type.Kind == MirTypeKind.Int &&
                    ((isConstInt(ins.Args[0], out BigInteger al) && al.IsZero) ||
                     (isConstInt(ins.Args[1], out BigInteger ar) && ar.IsZero)))
                {
                    constVal = MirConst.FromInt(BigInteger.Zero, ins.Type.IntWidth);
                    return true;
                }
                return false;

            case MirOp.Or when ins.Args.Count == 2:
                if (ins.Args[0] == ins.Args[1])
                {
                    replacementVal = ins.Args[0];
                    return true;
                }
                if (ins.Type.Kind == MirTypeKind.Int)
                {
                    if (isConstInt(ins.Args[1], out BigInteger orR) && orR.IsZero)
                    {
                        replacementVal = ins.Args[0];
                        return true;
                    }
                    if (isConstInt(ins.Args[0], out BigInteger orL) && orL.IsZero)
                    {
                        replacementVal = ins.Args[1];
                        return true;
                    }
                }
                return false;

            case MirOp.Xor when ins.Args.Count == 2:
                if (ins.Type.Kind == MirTypeKind.Int)
                {
                    if (ins.Args[0] == ins.Args[1])
                    {
                        constVal = MirConst.FromInt(BigInteger.Zero, ins.Type.IntWidth);
                        return true;
                    }
                    if (isConstInt(ins.Args[1], out BigInteger xr) && xr.IsZero)
                    {
                        replacementVal = ins.Args[0];
                        return true;
                    }
                    if (isConstInt(ins.Args[0], out BigInteger xl) && xl.IsZero)
                    {
                        replacementVal = ins.Args[1];
                        return true;
                    }
                }
                return false;

            case MirOp.Not when ins.Args.Count == 1 &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? innerNot) &&
                innerNot.Op == MirOp.Not && innerNot.Args.Count == 1 &&
                defByVal.TryGetValue(innerNot.Args[0], out MirInst? origBool) &&
                origBool.Type.Kind == MirTypeKind.Bool && origBool.ProducesScalar:
                replacementVal = innerNot.Args[0];
                return true;

            case MirOp.BitNot when ins.Args.Count == 1 &&
                (ins.Type.IntWidth == MirIntWidth.BigInt || !MirType.IsUnsigned(ins.Type.IntWidth)) &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? innerBitNot) &&
                innerBitNot.Op == MirOp.BitNot && innerBitNot.Args.Count == 1 &&
                defByVal.TryGetValue(innerBitNot.Args[0], out MirInst? origInt) &&
                innerBitNot.Type.Equals(ins.Type) && origInt.Type.Equals(ins.Type) && origInt.ProducesScalar:
                replacementVal = innerBitNot.Args[0];
                return true;

            case MirOp.Eq when ins.Args.Count == 2 && ins.Args[0] == ins.Args[1] &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? eqDef) &&
                eqDef.Type.Kind is MirTypeKind.Int or MirTypeKind.Bool:
                constVal = MirConst.FromBool(true);
                return true;

            case MirOp.Ne when ins.Args.Count == 2 && ins.Args[0] == ins.Args[1] &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? neDef) &&
                neDef.Type.Kind is MirTypeKind.Int or MirTypeKind.Bool:
                constVal = MirConst.FromBool(false);
                return true;

            case MirOp.Lt when ins.Args.Count == 2 && ins.Args[0] == ins.Args[1] &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? ltDef) && ltDef.Type.Kind == MirTypeKind.Int:
                constVal = MirConst.FromBool(false);
                return true;

            case MirOp.Gt when ins.Args.Count == 2 && ins.Args[0] == ins.Args[1] &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? gtDef) && gtDef.Type.Kind == MirTypeKind.Int:
                constVal = MirConst.FromBool(false);
                return true;

            case MirOp.Le when ins.Args.Count == 2 && ins.Args[0] == ins.Args[1] &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? leDef) && leDef.Type.Kind == MirTypeKind.Int:
                constVal = MirConst.FromBool(true);
                return true;

            case MirOp.Ge when ins.Args.Count == 2 && ins.Args[0] == ins.Args[1] &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? geDef) && geDef.Type.Kind == MirTypeKind.Int:
                constVal = MirConst.FromBool(true);
                return true;

            case MirOp.Convert when ins.SkipRangeCheck && ins.Args.Count == 1 &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? cvSrc) &&
                cvSrc.Type.Equals(ins.Type):
                replacementVal = ins.Args[0];
                return true;

            default:
                return false;
        }
    }

    private delegate bool TryConstIntDelegate(int valId, out BigInteger value);

    private static bool IsCseEligible(MirInst ins, Dictionary<int, MirInst> defByVal, bool mayMutate)
    {
        if (ins.Args.Count is 0 or > 2)
            return false;
        // A call or store can change bytes observed through an alias.
        // This also affects comparisons, concatenation and signed narrowing.
        if (mayMutate && !ins.HasScalarInputs(defByVal))
            return false;
        if (ins.Op == MirOp.Len)
        {
            return defByVal.TryGetValue(ins.Args[0], out MirInst? recv) &&
                recv.Type.Kind is MirTypeKind.String or MirTypeKind.ByteString or MirTypeKind.Bytes;
        }
        return ins.Op is
            MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Div or MirOp.Mod or
            MirOp.And or MirOp.Or or MirOp.Xor or MirOp.Shl or MirOp.Shr or MirOp.UShr or
            MirOp.Eq or MirOp.Ne or MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge or
            MirOp.Neg or MirOp.Not or MirOp.BitNot or MirOp.Convert;
    }

    private static bool IsCommutative(MirInst ins, Dictionary<int, MirInst> defByVal) => ins.Op switch
    {
        MirOp.Add => ins.Type.Kind == MirTypeKind.Int,
        MirOp.Mul or MirOp.And or MirOp.Or => true,
        MirOp.Xor or MirOp.Eq or MirOp.Ne => ins.HasScalarInputs(defByVal),
        _ => false,
    };
}
