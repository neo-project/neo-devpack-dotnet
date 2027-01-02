// Copyright (C) 2015-2026 The Neo Project.
//
// MirDce.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Generic;
using System.Numerics;

namespace Neo.Compiler.MIR;

/// <summary>
/// Backward dead-code elimination over SSA MIR.
/// Preserves side effects, throws, checked ops, and potentially trapping div/mod/shift instructions.
/// </summary>
internal static class MirDce
{
    public static int Run(MirFunction fn)
    {
        Dictionary<int, MirInst> defByVal = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                    defByVal[ins.Result] = ins;
            }
        }

        HashSet<MirInst> live = new(ReferenceEqualityComparer.Instance);
        Queue<MirInst> work = new();

        void Mark(MirInst ins)
        {
            if (live.Add(ins))
                work.Enqueue(ins);
        }

        bool IsSafeShift(MirInst ins)
        {
            if (ins.Args.Count < 2 || ins.IsChecked)
                return false;
            return defByVal.TryGetValue(ins.Args[1], out MirInst? shiftDef) &&
                shiftDef.Op == MirOp.Const &&
                shiftDef.ConstValue?.Value is BigInteger s &&
                s >= 0 && s <= 64;
        }

        bool IsSafeDivMod(MirInst ins)
        {
            if (ins.Args.Count < 2 || ins.IsChecked)
                return false;
            // Excluding the declared minimum does not exclude the VM minimum.
            if (ins.Op == MirOp.Div &&
                (!defByVal.TryGetValue(ins.Args[1], out var divisor) || divisor.Op != MirOp.Const ||
                 divisor.ConstValue?.Value is not BigInteger value || value == -1))
                return false;
            if (ins.Type.IntWidth != MirIntWidth.BigInt &&
                ins.SkipDivZero &&
                (ins.SkipDivOverflow || ins.Type.IntWidth is not (MirIntWidth.Int32 or MirIntWidth.Int64)))
                return true;
            if (!defByVal.TryGetValue(ins.Args[1], out MirInst? divDef) ||
                divDef.Op != MirOp.Const ||
                divDef.ConstValue?.Value is not BigInteger d ||
                d.IsZero)
                return false;
            if (d == -1 && !ins.SkipDivOverflow && ins.Type.IntWidth is MirIntWidth.Int32 or MirIntWidth.Int64)
            {
                return defByVal.TryGetValue(ins.Args[0], out MirInst? numDef) &&
                    numDef.Op == MirOp.Const &&
                    numDef.ConstValue?.Value is BigInteger n &&
                    MirType.TryGetIntRange(ins.Type.IntWidth, out BigInteger min, out _, out _) &&
                    n != min;
            }
            return true;
        }

        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                // Even unchecked BigInteger operations can exceed the VM integer limit.
                bool mayOverflow = ins.Type.IntWidth == MirIntWidth.BigInt &&
                    ins.Op is MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Neg or MirOp.Div or MirOp.Shl;
                // CAT can exceed MaxItemSize even if its result is unused.
                bool mayExceedStringLimit = ins.Op == MirOp.Add && ins.Type.Kind == MirTypeKind.String;
                bool mustKeep = ins.IsTerminator || mayOverflow || mayExceedStringLimit ||
                    ins.MayFaultOnInput(defByVal) ||
                    ins.Op is MirOp.StoreLocal or MirOp.FieldGet or MirOp.FieldSet or MirOp.ElemGet or MirOp.ElemSet or
                        MirOp.Len or MirOp.CallDirect or MirOp.CallExtern or MirOp.Throw ||
                    ins.IsChecked ||
                    (ins.Op is MirOp.Div or MirOp.Mod && !IsSafeDivMod(ins)) ||
                    (ins.Op is MirOp.Shl or MirOp.Shr or MirOp.UShr && !IsSafeShift(ins));
                if (mustKeep)
                    Mark(ins);
            }
        }

        while (work.Count > 0)
        {
            MirInst ins = work.Dequeue();
            foreach (int arg in ins.Args)
            {
                if (defByVal.TryGetValue(arg, out MirInst? def))
                    Mark(def);
            }
        }

        int removed = 0;
        foreach (MirBlock b in fn.Blocks)
        {
            for (int i = b.Insts.Count - 1; i >= 0; i--)
            {
                if (!live.Contains(b.Insts[i]))
                {
                    b.Insts.RemoveAt(i);
                    removed++;
                }
            }
        }
        return removed;
    }
}
