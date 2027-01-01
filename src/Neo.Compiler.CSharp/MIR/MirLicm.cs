// Copyright (C) 2015-2026 The Neo Project.
//
// MirLicm.cs file belongs to the neo project and is free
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
/// Loop-Invariant Code Motion (LICM) over SSA MIR.
/// Hoists strictly speculatable invariants from anywhere in a natural loop and
/// deterministic read-only invariants from the unconditional header prefix.
/// </summary>
internal static class MirLicm
{
    private const int MaxHoistPerLoop = 8;

    public static int Run(MirFunction fn)
    {
        if (fn.Blocks.Count < 2)
            return 0;

        fn.RebuildCfgEdges();
        MirSsaBuilder.DomInfo dom = MirSsaBuilder.ComputeDominators(fn);
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);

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

        // Collect natural loops keyed by header block ID.
        Dictionary<int, HashSet<int>> loopsByHeader = [];
        foreach (MirBlock b in fn.Blocks)
        {
            if (!dom.Idom.ContainsKey(b.Id))
                continue;
            foreach (int succ in b.Succs)
            {
                if (!Dominates(succ, b.Id))
                    continue;
                if (!loopsByHeader.TryGetValue(succ, out HashSet<int>? loop))
                    loopsByHeader[succ] = loop = [succ];
                Stack<int> work = new();
                if (loop.Add(b.Id))
                    work.Push(b.Id);
                while (work.Count > 0)
                {
                    int n = work.Pop();
                    foreach (int p in byId[n].Preds)
                    {
                        if (loop.Add(p))
                            work.Push(p);
                    }
                }
            }
        }

        if (loopsByHeader.Count == 0)
            return 0;

        Dictionary<int, MirInst> defByVal = [];
        Dictionary<int, int> defBlock = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                {
                    defByVal[ins.Result] = ins;
                    defBlock[ins.Result] = b.Id;
                }
            }
        }

        int totalHoisted = 0;
        bool addedPreheader = false;
        int entryId = fn.Blocks[0].Id;

        foreach (var (headerId, loopBlocks) in loopsByHeader.OrderBy(static kv => kv.Value.Count))
        {
            if (headerId == entryId)
                continue;
            MirBlock header = byId[headerId];
            List<int> outsidePreds = header.Preds.Where(p => !loopBlocks.Contains(p)).ToList();
            if (outsidePreds.Count != 1)
                continue;

            bool mayChangeLength = loopBlocks.Any(id => byId[id].MayMutateStorage);
            int outsidePredId = outsidePreds[0];
            MirBlock? preheader = null;
            int hoistedHere = 0;

            void EnsurePreheader()
            {
                if (preheader is not null)
                    return;
                MirBlock pred = byId[outsidePredId];
                if (pred.Terminator is { Op: MirOp.Br } br && br.TrueBlock == headerId)
                {
                    preheader = pred;
                    return;
                }
                preheader = fn.NewBlock();
                byId[preheader.Id] = preheader;
                preheader.Insts.Add(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = headerId });
                MirInst term = pred.Terminator!;
                if (term.TrueBlock == headerId)
                    term.TrueBlock = preheader.Id;
                if (term.FalseBlock == headerId)
                    term.FalseBlock = preheader.Id;
                foreach (MirInst phi in header.Insts)
                {
                    if (phi.Op != MirOp.Phi)
                        break;
                    for (int pi = 0; pi < phi.PhiBlocks.Count; pi++)
                    {
                        if (phi.PhiBlocks[pi] == outsidePredId)
                            phi.PhiBlocks[pi] = preheader.Id;
                    }
                }
                addedPreheader = true;
            }

            bool IsInvariant(MirInst ins)
            {
                foreach (int a in ins.Args)
                {
                    if (defBlock.TryGetValue(a, out int ab) && loopBlocks.Contains(ab))
                    {
                        if (defByVal.TryGetValue(a, out MirInst? ad) && ad.Op is MirOp.Const or MirOp.Param)
                            continue;
                        return false;
                    }
                }
                return true;
            }

            void HoistInvariantLeafArgs(MirInst ins, MirBlock curBlock, ref int curIdx)
            {
                foreach (int a in ins.Args)
                {
                    if (!defBlock.TryGetValue(a, out int ab) || !loopBlocks.Contains(ab))
                        continue;
                    if (!defByVal.TryGetValue(a, out MirInst? ad) || ad.Op is not (MirOp.Const or MirOp.Param))
                        continue;
                    MirBlock srcBlk = byId[ab];
                    int pos = srcBlk.Insts.IndexOf(ad);
                    if (pos < 0)
                        continue;
                    srcBlk.Insts.RemoveAt(pos);
                    if (srcBlk == curBlock && pos < curIdx)
                        curIdx--;
                    preheader!.Insts.Insert(preheader.Insts.Count - 1, ad);
                    defBlock[a] = preheader.Id;
                }
            }

            bool changed = true;
            while (changed && hoistedHere < MaxHoistPerLoop)
            {
                changed = false;
                // Pass 1: header-prefix unconditional deterministic read-only ops.
                bool prefixClean = true;
                for (int i = 0; i < header.Insts.Count && hoistedHere < MaxHoistPerLoop; i++)
                {
                    MirInst ins = header.Insts[i];
                    if (ins.Op == MirOp.Phi)
                        continue;
                    if (ins.IsTerminator)
                        break;
                    if (ins.HasResult &&
                        ins.Op is not (MirOp.Const or MirOp.Param or MirOp.Copy) &&
                        IsInvariant(ins) &&
                        (IsSpeculatable(ins, defByVal, prefixClean) || (prefixClean && IsHeaderReadOnly(ins, defByVal, mayChangeLength))))
                    {
                        EnsurePreheader();
                        HoistInvariantLeafArgs(ins, header, ref i);
                        header.Insts.RemoveAt(i--);
                        preheader!.Insts.Insert(preheader.Insts.Count - 1, ins);
                        defBlock[ins.Result] = preheader.Id;
                        hoistedHere++;
                        totalHoisted++;
                        changed = true;
                        continue;
                    }
                    if (ins.Op is not (MirOp.Const or MirOp.Param) && !IsSpeculatable(ins, defByVal))
                        prefixClean = false;
                }

                // Pass 2: strictly speculatable invariants from other blocks in the loop.
                foreach (int bId in loopBlocks)
                {
                    if (bId == headerId || hoistedHere >= MaxHoistPerLoop)
                        continue;
                    MirBlock blk = byId[bId];
                    for (int i = 0; i < blk.Insts.Count && hoistedHere < MaxHoistPerLoop; i++)
                    {
                        MirInst ins = blk.Insts[i];
                        if (!ins.HasResult || ins.IsTerminator || ins.Op is MirOp.Phi or MirOp.Const or MirOp.Param or MirOp.Copy)
                            continue;
                        if (!IsSpeculatable(ins, defByVal) || !IsInvariant(ins))
                            continue;
                        EnsurePreheader();
                        HoistInvariantLeafArgs(ins, blk, ref i);
                        blk.Insts.RemoveAt(i--);
                        preheader!.Insts.Insert(preheader.Insts.Count - 1, ins);
                        defBlock[ins.Result] = preheader.Id;
                        hoistedHere++;
                        totalHoisted++;
                        changed = true;
                    }
                }
            }
        }

        if (addedPreheader)
            fn.RebuildCfgEdges();
        return totalHoisted;
    }

    private static bool IsSpeculatable(MirInst ins, Dictionary<int, MirInst> defByVal, bool guaranteed = false)
    {
        // A range proved inside a branch need not hold in the preheader.
        // Unchecked operations also depend on it for wrapping and negation.
        if (!guaranteed && (ins.SkipRangeCheck || ins.MayFaultOnInput(defByVal)))
            return false;

        switch (ins.Op)
        {
            case MirOp.And or MirOp.Or or MirOp.Xor or MirOp.Not or MirOp.BitNot:
            case MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge:
                return true;

            case MirOp.Eq or MirOp.Ne:
                return ins.HasScalarInputs(defByVal);

            case MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Neg:
                return ins.Type.Kind == MirTypeKind.Int &&
                    ins.Type.IntWidth != MirIntWidth.BigInt &&
                    (!ins.IsChecked || (guaranteed && ins.SkipRangeCheck));

            case MirOp.Convert:
                if (guaranteed && ins.SkipRangeCheck)
                    return true;
                return !ins.IsChecked &&
                    ins.Type.Kind == MirTypeKind.Int &&
                    ins.Type.IntWidth != MirIntWidth.BigInt &&
                    ins.Args.Count == 1 &&
                    defByVal.TryGetValue(ins.Args[0], out MirInst? src) &&
                    src.ProducesScalar && src.Type.Kind == MirTypeKind.Int &&
                    src.Type.IntWidth != MirIntWidth.BigInt;

            case MirOp.Div or MirOp.Mod:
                return ins.Type.Kind == MirTypeKind.Int &&
                    ins.Type.IntWidth != MirIntWidth.BigInt &&
                    !ins.IsChecked &&
                    // Branch-local range proofs may not hold in the preheader.
                    ins.Args.Count == 2 &&
                    defByVal.TryGetValue(ins.Args[0], out MirInst? dividend) &&
                    dividend.ProducesScalar &&
                    defByVal.TryGetValue(ins.Args[1], out MirInst? divisor) &&
                    divisor.Op == MirOp.Const &&
                    divisor.ConstValue?.Value is BigInteger d && !d.IsZero &&
                    // A narrow result type cannot rule out the VM minimum as the dividend.
                    (d != -1 || (ins.Op == MirOp.Mod && ins.Type.IntWidth is not (MirIntWidth.Int32 or MirIntWidth.Int64)));

            case MirOp.Shl or MirOp.Shr or MirOp.UShr:
                return ins.Type.Kind == MirTypeKind.Int &&
                    ins.Type.IntWidth != MirIntWidth.BigInt &&
                    !ins.IsChecked;

            default:
                return false;
        }
    }

    private static bool IsHeaderReadOnly(MirInst ins, Dictionary<int, MirInst> defByVal, bool mayChangeLength)
    {
        if (ins.Op == MirOp.Len)
        {
            return !mayChangeLength && ins.Args.Count == 1 &&
                defByVal.TryGetValue(ins.Args[0], out MirInst? recv) &&
                recv.Type.Kind is MirTypeKind.String or MirTypeKind.ByteString or MirTypeKind.Bytes;
        }
        return ins.Type.IntWidth == MirIntWidth.BigInt &&
            ins.Op is MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Neg;
    }
}
