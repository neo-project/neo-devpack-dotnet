// Copyright (C) 2015-2026 The Neo Project.
//
// MirLowerer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Neo.Compiler.MIR;

/// <summary>
/// Lowers SSA <see cref="MirFunction"/> into NeoVM instructions inside <see cref="MethodConvert"/>.
/// Performs critical-edge splitting, single-use expression stackification, loop-weighted
/// interference-graph local-slot coloring, and cycle-safe parallel Phi copy lowering.
/// </summary>
internal static class MirLowerer
{
    private readonly record struct SlotLoc(byte Index, bool IsArg);

    private static void EmitLoadSlot(MethodConvert method, SlotLoc slot, LocationInformation? loc) =>
        method.EmitMirSlot(slot.IsArg ? OpCode.LDARG : OpCode.LDLOC, slot.Index, loc);

    private static void EmitStoreSlot(MethodConvert method, SlotLoc slot, LocationInformation? loc) =>
        method.EmitMirSlot(slot.IsArg ? OpCode.STARG : OpCode.STLOC, slot.Index, loc);

    public static bool TryLower(
        MirFunction fn,
        MethodConvert method,
        IReadOnlyDictionary<IMethodSymbol, MethodConvert> callees,
        IReadOnlyDictionary<IMethodSymbol, MethodConvert> externCallees)
    {
        if (fn.Blocks.Count == 0)
            return false;

        NormalizeDegenerateBranches(fn);
        TailDuplicatePhiReturns(fn);
        SplitCriticalEdges(fn);
        fn.RebuildCfgEdges();
        Dictionary<int, int> blockDepth = ComputeLoopDepths(fn);
        OrderBlocksForEmission(fn, blockDepth);

        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        Dictionary<int, MirInst> defByVal = [];
        Dictionary<int, int> valBlock = [];
        Dictionary<int, int> useCount = [];

        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                {
                    defByVal[ins.Result] = ins;
                    valBlock[ins.Result] = b.Id;
                }
                foreach (int arg in ins.Args)
                    useCount[arg] = useCount.GetValueOrDefault(arg) + 1;
            }
        }

        // Pre-verify every direct and extern callee exists before mutating MethodConvert state.
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.CallDirect &&
                    (ins.CalleeSymbol is null || !callees.ContainsKey(ins.CalleeSymbol)))
                    return false;
                if (ins.Op == MirOp.CallExtern &&
                    (ins.CalleeSymbol is null || !externCallees.ContainsKey(ins.CalleeSymbol)))
                    return false;
            }
        }

        // Identify rematerializable values (Params, compact Consts, and transparent wrappers around them).
        HashSet<int> remat = [];
        HashSet<MirInst> rematInsts = new(ReferenceEqualityComparer.Instance);
        ComputeRematerializable(fn, remat, rematInsts);

        // Identify single-use intra-block stackified expressions (contiguous reverse-arg tree match).
        HashSet<int> stackified = [];
        HashSet<MirInst> stackifiedInsts = new(ReferenceEqualityComparer.Instance);
        ComputeStackified(fn, defByVal, valBlock, useCount, remat, rematInsts, externCallees, stackified, stackifiedInsts);

        // Collect all virtual registers needing NeoVM local slots.
        HashSet<int> vregs = [];
        Dictionary<int, int> aggLocalVreg = [];
        foreach (MirLocal l in fn.Locals)
        {
            if (l.IsAggregate)
            {
                int vid = -(l.Id + 2); // negative virtual ids avoid colliding with SSA value ids
                aggLocalVreg[l.Id] = vid;
                vregs.Add(vid);
            }
        }

        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult && !stackified.Contains(ins.Result) && !remat.Contains(ins.Result) &&
                    (ins.Op == MirOp.Phi || useCount.GetValueOrDefault(ins.Result) > 0))
                    vregs.Add(ins.Result);
                if (ins.Op == MirOp.Phi)
                {
                    foreach (int arg in ins.Args)
                    {
                        if (!stackified.Contains(arg) && !remat.Contains(arg))
                            vregs.Add(arg);
                    }
                }
            }
        }

        // Compute Phi-aware liveness and build interference graph.
        Dictionary<int, HashSet<int>> interference = [];
        Dictionary<int, long> weight = [];
        foreach (int v in vregs)
        {
            interference[v] = [];
            weight[v] = 0;
        }

        ComputeInterference(fn, remat, stackified, stackifiedInsts, defByVal, aggLocalVreg, blockDepth, interference, weight);

        // Collect copy affinities for coalescing (Phi, Copy, and transparent Convert).
        Dictionary<int, List<int>> affinities = [];
        void AddAffinity(int a, int b)
        {
            if (a == b || !vregs.Contains(a) || !vregs.Contains(b) || interference[a].Contains(b))
                return;
            if (!affinities.TryGetValue(a, out var la))
                affinities[a] = la = [];
            if (!la.Contains(b)) la.Add(b);
            if (!affinities.TryGetValue(b, out var lb))
                affinities[b] = lb = [];
            if (!lb.Contains(a)) lb.Add(a);
        }

        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.Phi)
                {
                    foreach (int arg in ins.Args)
                        AddAffinity(ins.Result, arg);
                }
                else if (ins.Op == MirOp.Copy || (ins.Op == MirOp.Convert && ins.SkipRangeCheck))
                {
                    AddAffinity(ins.Result, ins.Args[0]);
                }
            }
        }

        // Greedy graph coloring ordered by hotness (descending weight), then degree, preferring affinity neighbor color.
        Dictionary<int, SlotLoc> slotOf = [];
        PreAssignParamPhiSlots(fn, vregs, useCount, blockDepth, defByVal, slotOf);

        List<int> order = vregs
            .Where(v => !slotOf.ContainsKey(v))
            .OrderByDescending(v => weight[v])
            .ThenByDescending(v => interference[v].Count)
            .ThenBy(static v => v)
            .ToList();

        int maxLocUsed = -1;
        Span<bool> forbidden = stackalloc bool[byte.MaxValue + 1];
        foreach (int v in order)
        {
            forbidden.Clear();
            foreach (int other in interference[v])
            {
                if (slotOf.TryGetValue(other, out SlotLoc used) && !used.IsArg)
                    forbidden[used.Index] = true;
            }
            int chosen = -1;
            if (affinities.TryGetValue(v, out var prefs))
            {
                foreach (int neighbor in prefs)
                {
                    if (slotOf.TryGetValue(neighbor, out SlotLoc prefSlot) && !prefSlot.IsArg && !forbidden[prefSlot.Index])
                    {
                        chosen = prefSlot.Index;
                        break;
                    }
                }
            }
            if (chosen < 0)
            {
                for (int s = 0; s < byte.MaxValue; s++)
                {
                    if (!forbidden[s])
                    {
                        chosen = s;
                        break;
                    }
                }
            }
            if (chosen < 0)
                return false;
            slotOf[v] = new SlotLoc((byte)chosen, IsArg: false);
            if (chosen > maxLocUsed)
                maxLocUsed = chosen;
        }

        int totalSlots = maxLocUsed + 1;
        if (totalSlots > byte.MaxValue)
            return false;

        // Map outgoing edge (pred -> succ) to parallel Phi copies (reg or remat source).
        Dictionary<(int Pred, int Succ), List<(SlotLoc Dst, int SrcVal, SlotLoc? SrcSlot)>> phiCopies = [];
        foreach (MirBlock succ in fn.Blocks)
        {
            foreach (MirInst ins in succ.Insts)
            {
                if (ins.Op != MirOp.Phi)
                    break;
                SlotLoc dstSlot = slotOf[ins.Result];
                for (int i = 0; i < ins.Args.Count; i++)
                {
                    int srcVal = ins.Args[i];
                    int predId = ins.PhiBlocks[i];
                    SlotLoc? srcSlot = null;
                    if (remat.Contains(srcVal))
                    {
                        if (dstSlot.IsArg &&
                            defByVal.TryGetValue(srcVal, out MirInst? srcDef) &&
                            srcDef.Op == MirOp.Param &&
                            srcDef.ParamIndex == dstSlot.Index)
                            continue;
                    }
                    else
                    {
                        if (!slotOf.TryGetValue(srcVal, out SlotLoc resolved))
                            return false;
                        if (dstSlot == resolved)
                            continue;
                        srcSlot = resolved;
                    }
                    var key = (predId, succ.Id);
                    if (!phiCopies.TryGetValue(key, out var list))
                    {
                        list = [];
                        phiCopies[key] = list;
                    }
                    list.Add((dstSlot, srcVal, srcSlot));
                }
            }
        }

        // Emit NeoVM instructions into MethodConvert.
        Dictionary<int, JumpTarget> blockTargets = [];
        foreach (MirBlock b in fn.Blocks)
            blockTargets[b.Id] = new JumpTarget();

        method.PrepareMirOutput(totalSlots);
        foreach (MirLocal l in fn.Locals)
        {
            if (l.Symbol is not null && l.IsAggregate && aggLocalVreg.TryGetValue(l.Id, out int vid) &&
                slotOf.TryGetValue(vid, out SlotLoc aggSlot) && !aggSlot.IsArg)
                method.RecordMirLocal(l.Symbol, aggSlot.Index);
        }

        LocationInformation? returnLocation = null;
        for (int bi = 0; bi < fn.Blocks.Count; bi++)
        {
            MirBlock b = fn.Blocks[bi];
            int nextBlockId = bi + 1 < fn.Blocks.Count ? fn.Blocks[bi + 1].Id : -1;
            JumpTarget blkTarget = blockTargets[b.Id];
            int startCount = method.Instructions.Count;

            void EmitValue(int valId, LocationInformation? fallbackLoc)
            {
                if (remat.Contains(valId))
                {
                    EmitInst(defByVal[valId], isStackExpr: true, fallbackLoc);
                }
                else if (stackified.Contains(valId))
                {
                    EmitInst(defByVal[valId], isStackExpr: true, fallbackLoc);
                }
                else
                {
                    EmitLoadSlot(method, slotOf[valId], fallbackLoc);
                }
            }

            void EmitInst(MirInst ins, bool isStackExpr, LocationInformation? fallbackLoc)
            {
                LocationInformation? loc = ins.Location ?? fallbackLoc;
                switch (ins.Op)
                {
                    case MirOp.Const:
                        EmitConst(method, ins.ConstValue ?? MirConst.Null, loc);
                        break;

                    case MirOp.Param:
                        method.EmitMirSlot(OpCode.LDARG, (byte)ins.ParamIndex, loc);
                        break;

                    case MirOp.LoadLocal:
                        EmitLoadSlot(method, slotOf[aggLocalVreg[ins.LocalId]], loc);
                        break;

                    case MirOp.StoreLocal:
                        EmitValue(ins.Args[0], loc);
                        EmitStoreSlot(method, slotOf[aggLocalVreg[ins.LocalId]], loc);
                        break;

                    case MirOp.Copy:
                        EmitValue(ins.Args[0], loc);
                        break;

                    case MirOp.Add:
                        if (ins.Type.Kind == MirTypeKind.String)
                        {
                            EmitValue(ins.Args[0], loc);
                            if (!IsNonNullConstString(defByVal, ins.Args[0]))
                                EmitCoalesceNullToEmpty(method, loc);
                            EmitValue(ins.Args[1], loc);
                            if (!IsNonNullConstString(defByVal, ins.Args[1]))
                                EmitCoalesceNullToEmpty(method, loc);
                            method.EmitMirOp(OpCode.CAT, loc);
                            method.EmitMirOp(OpCode.CONVERT, loc, [(byte)Neo.VM.Types.StackItemType.ByteString]);
                        }
                        else
                        {
                            if (TryGetConstInt(defByVal, remat, ins.Args[1], out BigInteger addR) && (addR == 1 || addR == -1))
                            {
                                EmitValue(ins.Args[0], loc);
                                method.EmitMirOp(addR == 1 ? OpCode.INC : OpCode.DEC, loc);
                            }
                            else if (TryGetConstInt(defByVal, remat, ins.Args[0], out BigInteger addL) && (addL == 1 || addL == -1))
                            {
                                EmitValue(ins.Args[1], loc);
                                method.EmitMirOp(addL == 1 ? OpCode.INC : OpCode.DEC, loc);
                            }
                            else
                            {
                                EmitValue(ins.Args[0], loc);
                                EmitValue(ins.Args[1], loc);
                                method.EmitMirOp(OpCode.ADD, loc);
                            }
                            if (!ins.SkipRangeCheck)
                                EmitEnsureRange(method, ins.Type.IntWidth, ins.IsChecked, loc);
                        }
                        break;

                    case MirOp.Sub:
                        if (TryGetConstInt(defByVal, remat, ins.Args[1], out BigInteger subR) && (subR == 1 || subR == -1))
                        {
                            EmitValue(ins.Args[0], loc);
                            method.EmitMirOp(subR == 1 ? OpCode.DEC : OpCode.INC, loc);
                        }
                        else
                        {
                            EmitValue(ins.Args[0], loc);
                            EmitValue(ins.Args[1], loc);
                            method.EmitMirOp(OpCode.SUB, loc);
                        }
                        if (!ins.SkipRangeCheck)
                            EmitEnsureRange(method, ins.Type.IntWidth, ins.IsChecked, loc);
                        break;

                    case MirOp.Mul:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.MUL, loc);
                        if (!ins.SkipRangeCheck)
                            EmitEnsureRange(method, ins.Type.IntWidth, ins.IsChecked, loc);
                        break;

                    case MirOp.Div:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        EmitDivModGuards(method, ins, defByVal, loc);
                        method.EmitMirOp(OpCode.DIV, loc);
                        break;

                    case MirOp.Mod:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        EmitDivModGuards(method, ins, defByVal, loc);
                        method.EmitMirOp(OpCode.MOD, loc);
                        break;

                    case MirOp.And:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(ins.Type.Kind == MirTypeKind.Bool ? OpCode.BOOLAND : OpCode.AND, loc);
                        break;

                    case MirOp.Or:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(ins.Type.Kind == MirTypeKind.Bool ? OpCode.BOOLOR : OpCode.OR, loc);
                        break;

                    case MirOp.Xor:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.XOR, loc);
                        if (ins.Type.Kind == MirTypeKind.Bool)
                            method.EmitMirOp(OpCode.NZ, loc);
                        break;

                    case MirOp.Shl:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        EmitShiftCountMask(method, ins.Type.IntWidth, loc);
                        method.EmitMirOp(OpCode.SHL, loc);
                        if (ins.Type.IntWidth != MirIntWidth.BigInt)
                            EmitEnsureRange(method, ins.Type.IntWidth, isChecked: false, loc);
                        break;

                    case MirOp.Shr:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        EmitShiftCountMask(method, ins.Type.IntWidth, loc);
                        method.EmitMirOp(OpCode.SHR, loc);
                        break;

                    case MirOp.UShr:
                        EmitValue(ins.Args[0], loc);
                        if (MirType.TryGetUnsignedShiftMask(ins.Type.IntWidth, out BigInteger uMask))
                        {
                            method.EmitMirPushInt(uMask, loc);
                            method.EmitMirOp(OpCode.AND, loc);
                        }
                        EmitValue(ins.Args[1], loc);
                        EmitShiftCountMask(method, ins.Type.IntWidth, loc);
                        method.EmitMirOp(OpCode.SHR, loc);
                        if (!MirType.IsUnsigned(ins.Type.IntWidth) && ins.Type.IntWidth != MirIntWidth.BigInt)
                            EmitEnsureRange(method, ins.Type.IntWidth, isChecked: false, loc);
                        break;

                    case MirOp.Eq:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(IsBothInt(defByVal, ins) ? OpCode.NUMEQUAL : OpCode.EQUAL, loc);
                        break;

                    case MirOp.Ne:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(IsBothInt(defByVal, ins) ? OpCode.NUMNOTEQUAL : OpCode.NOTEQUAL, loc);
                        break;

                    case MirOp.Lt:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.LT, loc);
                        break;

                    case MirOp.Le:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.LE, loc);
                        break;

                    case MirOp.Gt:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.GT, loc);
                        break;

                    case MirOp.Ge:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.GE, loc);
                        break;

                    case MirOp.Neg:
                        EmitValue(ins.Args[0], loc);
                        if (ins.MayPreserveMinimum)
                        {
                            BigInteger minVal = ins.Type.IntWidth == MirIntWidth.Int64 ? long.MinValue : int.MinValue;
                            JumpTarget negateTarget = new();
                            JumpTarget endTarget = new();
                            method.EmitMirOp(OpCode.DUP, loc);
                            method.EmitMirPushInt(minVal, loc);
                            method.EmitMirJump(OpCode.JMPNE_L, negateTarget, loc);
                            method.EmitMirJump(OpCode.JMP_L, endTarget, loc);
                            negateTarget.Instruction = method.EmitMirOp(OpCode.NEGATE, loc);
                            endTarget.Instruction = method.EmitMirOp(OpCode.NOP, loc);
                        }
                        else
                        {
                            method.EmitMirOp(OpCode.NEGATE, loc);
                            if (!ins.SkipRangeCheck)
                                EmitEnsureRange(method, ins.Type.IntWidth, ins.IsChecked, loc);
                        }
                        break;

                    case MirOp.Not:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirOp(OpCode.NOT, loc);
                        break;

                    case MirOp.BitNot:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirOp(OpCode.INVERT, loc);
                        // Match prefix complement lowering. Only unsigned results need a width mask.
                        if (MirType.IsUnsigned(ins.Type.IntWidth))
                            EmitEnsureRange(method, ins.Type.IntWidth, isChecked: false, loc);
                        break;

                    case MirOp.Convert:
                        EmitValue(ins.Args[0], loc);
                        if (!ins.SkipRangeCheck && ins.CastWidth != MirIntWidth.BigInt && ins.Type.Kind == MirTypeKind.Int)
                            EmitEnsureRange(method, ins.CastWidth, ins.IsChecked, loc);
                        break;

                    case MirOp.AllocAggregate:
                        for (int i = ins.Args.Count - 1; i >= 0; i--)
                            EmitValue(ins.Args[i], loc);
                        method.EmitMirPushInt(ins.Args.Count, loc);
                        method.EmitMirOp(OpCode.PACKSTRUCT, loc);
                        break;

                    case MirOp.CopyAggregate:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirOp(OpCode.UNPACK, loc);
                        method.EmitMirOp(OpCode.PACKSTRUCT, loc);
                        break;

                    case MirOp.FieldGet:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirPushInt(ins.FieldIndex, loc);
                        method.EmitMirOp(OpCode.PICKITEM, loc);
                        break;

                    case MirOp.FieldSet:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirPushInt(ins.FieldIndex, loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.SETITEM, loc);
                        break;

                    case MirOp.Len:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirOp(OpCode.SIZE, loc);
                        break;

                    case MirOp.ElemGet:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.PICKITEM, loc);
                        break;

                    case MirOp.ElemSet:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        EmitValue(ins.Args[2], loc);
                        method.EmitMirOp(OpCode.SETITEM, loc);
                        break;

                    case MirOp.CallDirect:
                        // CallingConvention.Cdecl pushes arguments in reverse order so LDARG0 is arg 0.
                        for (int i = ins.Args.Count - 1; i >= 0; i--)
                            EmitValue(ins.Args[i], loc);
                        method.EmitCallDirect(callees[ins.CalleeSymbol!], loc);
                        break;

                    case MirOp.CallExtern:
                        {
                            MethodConvert extTarget = externCallees[ins.CalleeSymbol!];
                            if (extTarget.CallingConvention == CallingConvention.Cdecl)
                            {
                                for (int i = ins.Args.Count - 1; i >= 0; i--)
                                    EmitValue(ins.Args[i], loc);
                            }
                            else
                            {
                                for (int i = 0; i < ins.Args.Count; i++)
                                    EmitValue(ins.Args[i], loc);
                            }
                            method.EmitExternInline(extTarget, loc);
                        }
                        break;

                    case MirOp.Br:
                        if (phiCopies.TryGetValue((b.Id, ins.TrueBlock), out var brCopies))
                            EmitParallelCopies(method, brCopies, EmitValue, loc);
                        if (ins.TrueBlock != nextBlockId)
                            method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.TrueBlock], loc);
                        break;

                    case MirOp.BrIf:
                        bool hasTrueCopies = phiCopies.TryGetValue((b.Id, ins.TrueBlock), out var tCopies) && tCopies.Count > 0;
                        bool hasFalseCopies = phiCopies.TryGetValue((b.Id, ins.FalseBlock), out var fCopies) && fCopies.Count > 0;
                        if (hasTrueCopies || hasFalseCopies)
                        {
                            EmitValue(ins.Args[0], loc);
                            // Critical edges were split, so Phi targets should have unconditional predecessors,
                            // but emit inline defensively if present.
                            JumpTarget falseTramp = new();
                            method.EmitMirJump(OpCode.JMPIFNOT_L, falseTramp, loc);
                            if (hasTrueCopies)
                                EmitParallelCopies(method, tCopies!, EmitValue, loc);
                            method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.TrueBlock], loc);
                            falseTramp.Instruction = method.EmitMirOp(OpCode.NOP, loc);
                            if (hasFalseCopies)
                                EmitParallelCopies(method, fCopies!, EmitValue, loc);
                            if (ins.FalseBlock != nextBlockId)
                                method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.FalseBlock], loc);
                        }
                        else if (TryGetFusedIntComparison(ins.Args[0], stackified, defByVal, out MirInst? cmp))
                        {
                            EmitValue(cmp!.Args[0], loc);
                            EmitValue(cmp.Args[1], loc);
                            if (ins.TrueBlock == nextBlockId)
                            {
                                method.EmitMirJump(GetFusedJumpOp(cmp.Op, invert: true), blockTargets[ins.FalseBlock], loc);
                            }
                            else if (ins.FalseBlock == nextBlockId)
                            {
                                method.EmitMirJump(GetFusedJumpOp(cmp.Op, invert: false), blockTargets[ins.TrueBlock], loc);
                            }
                            else
                            {
                                method.EmitMirJump(GetFusedJumpOp(cmp.Op, invert: false), blockTargets[ins.TrueBlock], loc);
                                method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.FalseBlock], loc);
                            }
                        }
                        else
                        {
                            EmitValue(ins.Args[0], loc);
                            if (ins.TrueBlock == nextBlockId)
                            {
                                method.EmitMirJump(OpCode.JMPIFNOT_L, blockTargets[ins.FalseBlock], loc);
                            }
                            else if (ins.FalseBlock == nextBlockId)
                            {
                                method.EmitMirJump(OpCode.JMPIF_L, blockTargets[ins.TrueBlock], loc);
                            }
                            else
                            {
                                method.EmitMirJump(OpCode.JMPIF_L, blockTargets[ins.TrueBlock], loc);
                                method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.FalseBlock], loc);
                            }
                        }
                        break;

                    case MirOp.Ret:
                        if (ins.Args.Count > 0)
                            EmitValue(ins.Args[0], loc);
                        method.EmitMirReturn(loc);
                        if (loc?.Source is not null)
                            returnLocation = loc;
                        break;

                    case MirOp.Throw:
                        method.EmitMirPushString("Exception", loc);
                        method.EmitMirOp(OpCode.THROW, loc);
                        break;

                    default:
                        throw new InvalidOperationException($"Unsupported MIR opcode: {ins.Op}");
                }

                if (!isStackExpr && ins.HasResult && ins.Op != MirOp.Phi)
                {
                    if (slotOf.TryGetValue(ins.Result, out SlotLoc dstSlot))
                        EmitStoreSlot(method, dstSlot, loc);
                    else
                        method.EmitMirOp(OpCode.DROP, loc);
                }
            }

            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.Phi || stackifiedInsts.Contains(ins) || rematInsts.Contains(ins))
                    continue;
                EmitInst(ins, isStackExpr: false, ins.Location);
            }

            if (method.Instructions.Count == startCount)
                method.EmitMirOp(OpCode.NOP, null);
            blkTarget.Instruction = method.Instructions[startCount];
        }

        // FinalizeMethod turns a trailing sequence point into the shared RET.
        // Keep the last return's location when its jump is removed.
        if (returnLocation is not null)
            method.EmitMirOp(OpCode.NOP, returnLocation);

        return true;
    }

    private static void NormalizeDegenerateBranches(MirFunction fn)
    {
        foreach (MirBlock b in fn.Blocks)
        {
            if (b.Terminator is { Op: MirOp.BrIf } term && term.TrueBlock == term.FalseBlock)
            {
                term.Op = MirOp.Br;
                term.FalseBlock = -1;
                term.Args.Clear();
            }
        }
    }

    private static void TailDuplicatePhiReturns(MirFunction fn)
    {
        if (fn.Blocks.Count <= 1)
            return;

        fn.RebuildCfgEdges();
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        Dictionary<int, MirInst> defByVal = [];
        Dictionary<int, int> useCount = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                    defByVal[ins.Result] = ins;
                foreach (int arg in ins.Args)
                    useCount[arg] = useCount.GetValueOrDefault(arg) + 1;
            }
        }

        int entryId = fn.Blocks[0].Id;
        bool changed = false;
        foreach (MirBlock m in fn.Blocks.ToList())
        {
            if (m.Id == entryId || m.Preds.Count == 0)
                continue;

            // Case 1: M is { phi %r = ...; ret %r } with %r only used by ret.
            if (m.Insts.Count == 2 &&
                m.Insts[0] is { Op: MirOp.Phi } phi &&
                m.Insts[1] is { Op: MirOp.Ret } retPhi &&
                retPhi.Args.Count == 1 &&
                retPhi.Args[0] == phi.Result &&
                useCount.GetValueOrDefault(phi.Result) == 1)
            {
                Dictionary<int, int> valByPred = [];
                for (int i = 0; i < phi.PhiBlocks.Count; i++)
                    valByPred[phi.PhiBlocks[i]] = phi.Args[i];

                foreach (int predId in m.Preds.ToList())
                {
                    if (!valByPred.TryGetValue(predId, out int incomingVal))
                        continue;
                    MirBlock pred = byId[predId];
                    MirInst? term = pred.Terminator;
                    if (term is null)
                        continue;

                    if (term.Op == MirOp.Br && term.TrueBlock == m.Id)
                    {
                        term.Op = MirOp.Ret;
                        term.TrueBlock = -1;
                        term.FalseBlock = -1;
                        term.Args.Clear();
                        term.Args.Add(incomingVal);
                        term.Location ??= retPhi.Location;
                        changed = true;
                    }
                    else if (term.Op == MirOp.BrIf)
                    {
                        MirBlock retBlk = fn.NewBlock();
                        byId[retBlk.Id] = retBlk;
                        retBlk.Insts.Add(new MirInst
                        {
                            Op = MirOp.Ret,
                            Type = MirType.Void,
                            Args = { incomingVal },
                            Location = retPhi.Location,
                        });
                        if (term.TrueBlock == m.Id)
                            term.TrueBlock = retBlk.Id;
                        if (term.FalseBlock == m.Id)
                            term.FalseBlock = retBlk.Id;
                        changed = true;
                    }
                }
            }
            // Case 2: M is a 1-instruction trivial ret (void, Const, or Param).
            else if (IsTrivialRetBlock(m, defByVal))
            {
                MirInst retInst = m.Insts[0];
                foreach (int predId in m.Preds.ToList())
                {
                    MirBlock pred = byId[predId];
                    if (pred.Terminator is { Op: MirOp.Br } br && br.TrueBlock == m.Id)
                    {
                        br.Op = MirOp.Ret;
                        br.TrueBlock = -1;
                        br.FalseBlock = -1;
                        br.Args.Clear();
                        br.Args.AddRange(retInst.Args);
                        br.Location ??= retInst.Location;
                        changed = true;
                    }
                }
            }
        }

        if (changed)
            PruneUnreachableBlocks(fn);
    }

    private static bool IsTrivialRetBlock(MirBlock b, Dictionary<int, MirInst> defByVal) =>
        b.Insts.Count == 1 &&
        b.Insts[0].Op == MirOp.Ret &&
        (b.Insts[0].Args.Count == 0 ||
         (b.Insts[0].Args.Count == 1 &&
          defByVal.TryGetValue(b.Insts[0].Args[0], out MirInst? d) &&
          d.Op is MirOp.Const or MirOp.Param));

    private static void PruneUnreachableBlocks(MirFunction fn)
    {
        if (fn.Blocks.Count == 0)
            return;
        fn.RebuildCfgEdges();
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        HashSet<int> reachable = [];
        Queue<int> queue = new();
        reachable.Add(fn.Blocks[0].Id);
        queue.Enqueue(fn.Blocks[0].Id);
        while (queue.Count > 0)
        {
            MirBlock cur = byId[queue.Dequeue()];
            foreach (int succ in cur.Succs)
            {
                if (reachable.Add(succ))
                    queue.Enqueue(succ);
            }
        }
        fn.Blocks.RemoveAll(b => !reachable.Contains(b.Id));
        fn.RebuildCfgEdges();
    }

    private static void OrderBlocksForEmission(MirFunction fn, Dictionary<int, int> blockDepth)
    {
        if (fn.Blocks.Count <= 2)
            return;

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

        List<MirBlock> ordered = new(fn.Blocks.Count);
        HashSet<int> placed = [];
        Stack<int> deferred = new();
        int curId = fn.Blocks[0].Id;

        while (true)
        {
            if (placed.Add(curId))
            {
                MirBlock cur = byId[curId];
                ordered.Add(cur);
                MirInst? term = cur.Terminator;
                if (term?.Op == MirOp.Br && !placed.Contains(term.TrueBlock))
                {
                    curId = term.TrueBlock;
                    continue;
                }
                if (term?.Op == MirOp.BrIf)
                {
                    bool tOpen = !placed.Contains(term.TrueBlock);
                    bool fOpen = !placed.Contains(term.FalseBlock);
                    if (tOpen && !fOpen)
                    {
                        curId = term.TrueBlock;
                        continue;
                    }
                    if (fOpen && !tOpen)
                    {
                        curId = term.FalseBlock;
                        continue;
                    }
                    if (tOpen && fOpen)
                    {
                        MirBlock tBlk = byId[term.TrueBlock];
                        MirBlock fBlk = byId[term.FalseBlock];
                        bool tRet = IsTrivialRetBlock(tBlk, defByVal);
                        bool fRet = IsTrivialRetBlock(fBlk, defByVal);
                        int nextId;
                        int deferId;
                        if (fRet && !tRet)
                        {
                            if (fBlk.Preds.Count == 1)
                            {
                                nextId = fBlk.Id;
                                deferId = tBlk.Id;
                            }
                            else
                            {
                                nextId = tBlk.Id;
                                deferId = fBlk.Id;
                            }
                        }
                        else if (tRet && !fRet)
                        {
                            nextId = fBlk.Id;
                            deferId = tBlk.Id;
                        }
                        else if (tBlk.Preds.Count == 1 && fBlk.Preds.Count == 1 &&
                            tBlk.Terminator?.Op == MirOp.BrIf && fBlk.Terminator?.Op == MirOp.BrIf)
                        {
                            nextId = tBlk.Id;
                            deferId = fBlk.Id;
                        }
                        else if (blockDepth.GetValueOrDefault(tBlk.Id) > blockDepth.GetValueOrDefault(fBlk.Id))
                        {
                            nextId = tBlk.Id;
                            deferId = fBlk.Id;
                        }
                        else
                        {
                            nextId = fBlk.Id;
                            deferId = tBlk.Id;
                        }
                        deferred.Push(deferId);
                        curId = nextId;
                        continue;
                    }
                }
            }

            bool found = false;
            while (deferred.Count > 0)
            {
                int cand = deferred.Pop();
                if (!placed.Contains(cand))
                {
                    curId = cand;
                    found = true;
                    break;
                }
            }
            if (!found)
                break;
        }

        if (ordered.Count > 0)
        {
            fn.Blocks.Clear();
            fn.Blocks.AddRange(ordered);
        }
    }

    private static void PreAssignParamPhiSlots(
        MirFunction fn,
        HashSet<int> vregs,
        Dictionary<int, int> useCount,
        Dictionary<int, int> blockDepth,
        Dictionary<int, MirInst> defByVal,
        Dictionary<int, SlotLoc> slotOf)
    {
        Dictionary<int, int> paramCountByIndex = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.Param)
                    paramCountByIndex[ins.ParamIndex] = paramCountByIndex.GetValueOrDefault(ins.ParamIndex) + 1;
            }
        }

        HashSet<byte> usedArgs = [];
        foreach (MirBlock succ in fn.Blocks)
        {
            foreach (MirInst phi in succ.Insts)
            {
                if (phi.Op != MirOp.Phi)
                    break;
                if (!vregs.Contains(phi.Result) || slotOf.ContainsKey(phi.Result))
                    continue;
                for (int i = 0; i < phi.Args.Count; i++)
                {
                    int srcVal = phi.Args[i];
                    int predId = phi.PhiBlocks[i];
                    if (blockDepth.GetValueOrDefault(predId) != 0)
                        continue;
                    if (!defByVal.TryGetValue(srcVal, out MirInst? srcDef) || srcDef.Op != MirOp.Param)
                        continue;
                    if (srcDef.ParamIndex < 0 || srcDef.ParamIndex > byte.MaxValue)
                        continue;
                    byte pIdx = (byte)srcDef.ParamIndex;
                    if (paramCountByIndex.GetValueOrDefault(pIdx) != 1 || usedArgs.Contains(pIdx))
                        continue;
                    if (useCount.GetValueOrDefault(srcVal) != 1)
                        continue;
                    slotOf[phi.Result] = new SlotLoc(pIdx, IsArg: true);
                    usedArgs.Add(pIdx);
                    break;
                }
            }
        }
    }

    private static void SplitCriticalEdges(MirFunction fn)
    {
        fn.RebuildCfgEdges();
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        List<(MirBlock Pred, MirBlock Succ)> edges = [];

        foreach (MirBlock succ in fn.Blocks)
        {
            if (succ.Insts.Count == 0 || succ.Insts[0].Op != MirOp.Phi)
                continue;
            foreach (int predId in succ.Preds)
            {
                MirBlock pred = byId[predId];
                if (pred.Succs.Count > 1)
                    edges.Add((pred, succ));
            }
        }

        foreach (var (pred, succ) in edges)
        {
            MirBlock split = fn.NewBlock();
            split.Insts.Add(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = succ.Id });
            MirInst term = pred.Terminator!;
            if (term.TrueBlock == succ.Id)
                term.TrueBlock = split.Id;
            if (term.FalseBlock == succ.Id)
                term.FalseBlock = split.Id;
            foreach (MirInst phi in succ.Insts)
            {
                if (phi.Op != MirOp.Phi)
                    break;
                for (int i = 0; i < phi.PhiBlocks.Count; i++)
                {
                    if (phi.PhiBlocks[i] == pred.Id)
                        phi.PhiBlocks[i] = split.Id;
                }
            }
        }
    }

    private static void ComputeRematerializable(
        MirFunction fn,
        HashSet<int> remat,
        HashSet<MirInst> rematInsts)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (MirBlock b in fn.Blocks)
            {
                foreach (MirInst ins in b.Insts)
                {
                    if (!ins.HasResult || remat.Contains(ins.Result))
                        continue;

                    bool canRemat = ins.Op == MirOp.Param ||
                        (ins.Op == MirOp.Const && ins.ConstValue is { } cst && IsCompactConst(cst)) ||
                        ((ins.Op == MirOp.Copy || (ins.Op == MirOp.Convert && ins.SkipRangeCheck)) &&
                            ins.Args.Count == 1 && remat.Contains(ins.Args[0]));

                    if (canRemat)
                    {
                        remat.Add(ins.Result);
                        rematInsts.Add(ins);
                        changed = true;
                    }
                }
            }
        }
    }

    private static bool IsCompactConst(MirConst cst) => cst.Value switch
    {
        null or bool => true,
        BigInteger bi => bi >= -1 && bi <= 16,
        _ => false,
    };

    private static bool TryGetFusedIntComparison(
        int condVal,
        HashSet<int> stackified,
        Dictionary<int, MirInst> defByVal,
        out MirInst? cmp)
    {
        cmp = null;
        if (!stackified.Contains(condVal) || !defByVal.TryGetValue(condVal, out MirInst? def))
            return false;
        if (def.Op is not (MirOp.Eq or MirOp.Ne or MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge) || def.Args.Count != 2)
            return false;
        if (!defByVal.TryGetValue(def.Args[0], out MirInst? lhs) ||
            !defByVal.TryGetValue(def.Args[1], out MirInst? rhs) ||
            lhs.Type.Kind != MirTypeKind.Int ||
            rhs.Type.Kind != MirTypeKind.Int)
            return false;
        cmp = def;
        return true;
    }

    private static OpCode GetFusedJumpOp(MirOp op, bool invert) => (op, invert) switch
    {
        (MirOp.Eq, false) or (MirOp.Ne, true) => OpCode.JMPEQ_L,
        (MirOp.Ne, false) or (MirOp.Eq, true) => OpCode.JMPNE_L,
        (MirOp.Lt, false) or (MirOp.Ge, true) => OpCode.JMPLT_L,
        (MirOp.Le, false) or (MirOp.Gt, true) => OpCode.JMPLE_L,
        (MirOp.Gt, false) or (MirOp.Le, true) => OpCode.JMPGT_L,
        (MirOp.Ge, false) or (MirOp.Lt, true) => OpCode.JMPGE_L,
        _ => throw new InvalidOperationException($"Unsupported fused jump op: {op}"),
    };

    private static bool IsBothInt(Dictionary<int, MirInst> defByVal, MirInst ins) =>
        defByVal.TryGetValue(ins.Args[0], out MirInst? lhs) &&
        defByVal.TryGetValue(ins.Args[1], out MirInst? rhs) &&
        lhs.Type.Kind == MirTypeKind.Int &&
        rhs.Type.Kind == MirTypeKind.Int;

    private static bool TryGetConstInt(
        Dictionary<int, MirInst> defByVal,
        HashSet<int> remat,
        int valId,
        out BigInteger value)
    {
        value = default;
        if (remat.Contains(valId) &&
            defByVal.TryGetValue(valId, out MirInst? def) &&
            def.Op == MirOp.Const &&
            def.ConstValue?.Value is BigInteger bi)
        {
            value = bi;
            return true;
        }
        return false;
    }

    private static void ComputeStackified(
        MirFunction fn,
        Dictionary<int, MirInst> defByVal,
        Dictionary<int, int> valBlock,
        Dictionary<int, int> useCount,
        HashSet<int> remat,
        HashSet<MirInst> rematInsts,
        IReadOnlyDictionary<IMethodSymbol, MethodConvert> externCallees,
        HashSet<int> stackified,
        HashSet<MirInst> stackifiedInsts)
    {
        static bool CanStackify(MirInst def) =>
            def.HasResult &&
            def.Op is not (MirOp.Phi or MirOp.AllocAggregate or MirOp.CopyAggregate);

        static bool IsPureReorderableExtern(MethodConvert extTarget)
        {
            if (extTarget.Instructions.Count != 2 || extTarget.Instructions[1].OpCode != OpCode.RET)
                return false;
            OpCode op = extTarget.Instructions[0].OpCode;
            if (op is OpCode.ISNULL or OpCode.ISTYPE)
                return true;
            return op == OpCode.SYSCALL &&
                extTarget.Symbol.ContainingType.Name == "Storage" &&
                extTarget.Symbol.ContainingType.ContainingNamespace?.ToDisplayString() == "Neo.SmartContract.Framework.Services" &&
                extTarget.Symbol.Name is "get_CurrentContext" or "get_CurrentReadOnlyContext";
        }

        bool IsSafeReorder(MirInst def)
        {
            if (def.Op == MirOp.CallExtern)
                return def.CalleeSymbol is not null &&
                    externCallees.TryGetValue(def.CalleeSymbol, out MethodConvert? ext) &&
                    IsPureReorderableExtern(ext);
            if (!def.IsPure || def.Op is MirOp.FieldGet or MirOp.ElemGet or MirOp.Len)
                return false;
            if (def.Type.IntWidth == MirIntWidth.BigInt && def.Op is MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Neg)
                return false;
            if (def.Type.Kind == MirTypeKind.String && def.Op == MirOp.Add)
                return false;
            if (def.MayFaultOnInput(defByVal))
                return false;
            return true;
        }

        foreach (MirBlock b in fn.Blocks)
        {
            for (int i = b.Insts.Count - 1; i >= 0; i--)
            {
                MirInst user = b.Insts[i];
                if (user.Op == MirOp.Phi || stackifiedInsts.Contains(user) || rematInsts.Contains(user))
                    continue;
                if (user.Args.Count == 0)
                    continue;

                // Walk backward matching contiguous single-use producers in reverse operand order.
                int position = i - 1;
                TryMatchArgs(user, b.Id, b.Insts, ref position);
            }
        }

        void TryMatchArgs(MirInst user, int blockId, List<MirInst> insts, ref int position, bool preserveOrder = false)
        {
            if (user.Op == MirOp.FieldSet)
                return;

            // CallDirect, AllocAggregate, and Cdecl CallExtern push args in reverse order (last arg first),
            // while MirBuilder emits arg evaluation in forward source order. Match contiguous pure
            // single-use producers right-to-left (and allow impure only when there is a single argument).
            bool reversePush = user.Op is MirOp.CallDirect or MirOp.AllocAggregate ||
                (user.Op == MirOp.CallExtern && externCallees[user.CalleeSymbol!].CallingConvention == CallingConvention.Cdecl);
            // A signed >>> masks its left operand before emitting the shift count.
            // Do not move a potentially faulting count past that conversion.
            bool masksLeft = user.Op == MirOp.UShr && MirType.TryGetUnsignedShiftMask(user.Type.IntWidth, out _);

            for (int a = user.Args.Count - 1; a >= 0; a--)
            {
                while (position >= 0 && rematInsts.Contains(insts[position]))
                    position--;
                bool allowImpure = !preserveOrder && (!reversePush || user.Args.Count == 1) && !(masksLeft && a == 1);
                int argVal = user.Args[a];
                if (remat.Contains(argVal))
                    continue;
                if (position < 0)
                    break;
                MirInst prev = insts[position];
                if (prev.Result == argVal &&
                    useCount.GetValueOrDefault(argVal) == 1 &&
                    valBlock.GetValueOrDefault(argVal, -1) == blockId &&
                    CanStackify(prev) &&
                    (allowImpure || IsSafeReorder(prev)))
                {
                    stackified.Add(argVal);
                    stackifiedInsts.Add(prev);
                    position--;
                    TryMatchArgs(prev, blockId, insts, ref position, preserveOrder: !allowImpure);
                }
                else
                {
                    break;
                }
            }
        }
    }

    private static Dictionary<int, int> ComputeLoopDepths(MirFunction fn)
    {
        var dom = MirSsaBuilder.ComputeDominators(fn);
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        Dictionary<int, int> depth = fn.Blocks.ToDictionary(static b => b.Id, static _ => 0);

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

        foreach (MirBlock b in fn.Blocks)
        {
            foreach (int succ in b.Succs)
            {
                if (!dom.Idom.ContainsKey(b.Id) || !Dominates(succ, b.Id))
                    continue;
                // Natural loop for back-edge b -> succ.
                HashSet<int> loop = [succ];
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
                foreach (int node in loop)
                    depth[node] = Math.Min(depth[node] + 1, 3);
            }
        }
        return depth;
    }

    private static void ComputeInterference(
        MirFunction fn,
        HashSet<int> remat,
        HashSet<int> stackified,
        HashSet<MirInst> stackifiedInsts,
        Dictionary<int, MirInst> defByVal,
        Dictionary<int, int> aggLocalVreg,
        Dictionary<int, int> blockDepth,
        Dictionary<int, HashSet<int>> interference,
        Dictionary<int, long> weight)
    {
        void AddEdge(int a, int b)
        {
            if (a == b) return;
            interference[a].Add(b);
            interference[b].Add(a);
        }

        void CollectUses(MirInst ins, HashSet<int> target)
        {
            foreach (int arg in ins.Args)
            {
                if (remat.Contains(arg))
                    continue;
                if (stackified.Contains(arg))
                    CollectUses(defByVal[arg], target);
                else if (interference.ContainsKey(arg))
                    target.Add(arg);
            }
            if (ins.Op == MirOp.LoadLocal && aggLocalVreg.TryGetValue(ins.LocalId, out int vid))
                target.Add(vid);
        }

        Dictionary<int, HashSet<int>> liveIn = fn.Blocks.ToDictionary(static b => b.Id, static _ => new HashSet<int>());
        Dictionary<int, HashSet<int>> liveOut = fn.Blocks.ToDictionary(static b => b.Id, static _ => new HashSet<int>());
        Dictionary<int, HashSet<int>> useSet = fn.Blocks.ToDictionary(static b => b.Id, static _ => new HashSet<int>());
        Dictionary<int, HashSet<int>> defSet = fn.Blocks.ToDictionary(static b => b.Id, static _ => new HashSet<int>());
        Dictionary<int, HashSet<int>> phiUsesOut = fn.Blocks.ToDictionary(static b => b.Id, static _ => new HashSet<int>());
        Dictionary<int, HashSet<int>> phiDefsIn = fn.Blocks.ToDictionary(static b => b.Id, static _ => new HashSet<int>());

        foreach (MirBlock b in fn.Blocks)
        {
            long w = 1L << (blockDepth.GetValueOrDefault(b.Id) * 2);
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.Phi)
                {
                    phiDefsIn[b.Id].Add(ins.Result);
                    weight[ins.Result] += w;
                    for (int i = 0; i < ins.Args.Count; i++)
                    {
                        int predId = ins.PhiBlocks[i];
                        int arg = ins.Args[i];
                        if (interference.ContainsKey(arg))
                        {
                            phiUsesOut[predId].Add(arg);
                            weight[arg] += w;
                        }
                    }
                    continue;
                }
                if (stackifiedInsts.Contains(ins) || (ins.HasResult && remat.Contains(ins.Result)))
                    continue;

                HashSet<int> instUses = [];
                CollectUses(ins, instUses);
                foreach (int u in instUses)
                {
                    weight[u] += w;
                    if (!defSet[b.Id].Contains(u))
                        useSet[b.Id].Add(u);
                }

                if (ins.HasResult && interference.ContainsKey(ins.Result))
                {
                    defSet[b.Id].Add(ins.Result);
                    weight[ins.Result] += w;
                }
                if (ins.Op == MirOp.StoreLocal && aggLocalVreg.TryGetValue(ins.LocalId, out int aggVid))
                {
                    defSet[b.Id].Add(aggVid);
                    weight[aggVid] += w;
                }
            }
        }

        // Standard backward dataflow fixpoint.
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int bi = fn.Blocks.Count - 1; bi >= 0; bi--)
            {
                MirBlock b = fn.Blocks[bi];
                HashSet<int> newOut = [.. phiUsesOut[b.Id]];
                foreach (int succId in b.Succs)
                {
                    foreach (int v in liveIn[succId])
                    {
                        if (!phiDefsIn[succId].Contains(v))
                            newOut.Add(v);
                    }
                }
                if (!newOut.SetEquals(liveOut[b.Id]))
                {
                    liveOut[b.Id] = newOut;
                    changed = true;
                }

                HashSet<int> newIn = [.. useSet[b.Id]];
                foreach (int v in newOut)
                {
                    if (!defSet[b.Id].Contains(v))
                        newIn.Add(v);
                }
                if (!newIn.SetEquals(liveIn[b.Id]))
                {
                    liveIn[b.Id] = newIn;
                    changed = true;
                }
            }
        }

        // Build interference edges walking each block backward.
        foreach (MirBlock b in fn.Blocks)
        {
            HashSet<int> live = [.. liveOut[b.Id]];
            foreach (int pOut in phiUsesOut[b.Id])
            {
                foreach (int other in live)
                    AddEdge(pOut, other);
            }

            for (int i = b.Insts.Count - 1; i >= 0; i--)
            {
                MirInst ins = b.Insts[i];
                if (ins.Op == MirOp.Phi || stackifiedInsts.Contains(ins) || (ins.HasResult && remat.Contains(ins.Result)))
                    continue;

                if (ins.HasResult && interference.ContainsKey(ins.Result))
                {
                    int d = ins.Result;
                    foreach (int l in live)
                        AddEdge(d, l);
                    live.Remove(d);
                }
                if (ins.Op == MirOp.StoreLocal && aggLocalVreg.TryGetValue(ins.LocalId, out int aggVid))
                {
                    foreach (int l in live)
                        AddEdge(aggVid, l);
                    live.Remove(aggVid);
                }

                HashSet<int> instUses = [];
                CollectUses(ins, instUses);
                foreach (int u in instUses)
                    live.Add(u);
            }

            // Phi defs in this block interfere with each other and everything live at block entry.
            List<int> pDefs = [.. phiDefsIn[b.Id]];
            for (int i = 0; i < pDefs.Count; i++)
            {
                for (int j = i + 1; j < pDefs.Count; j++)
                    AddEdge(pDefs[i], pDefs[j]);
                foreach (int l in live)
                    AddEdge(pDefs[i], l);
            }
        }
    }

    private static void EmitParallelCopies(
        MethodConvert method,
        List<(SlotLoc Dst, int SrcVal, SlotLoc? SrcSlot)> copies,
        Action<int, LocationInformation?> emitValue,
        LocationInformation? loc)
    {
        List<(SlotLoc Dst, int SrcVal, SlotLoc? SrcSlot)> pending = [.. copies];
        while (pending.Count > 0)
        {
            int readyIdx = -1;
            for (int i = 0; i < pending.Count; i++)
            {
                SlotLoc dst = pending[i].Dst;
                bool readByOther = false;
                for (int j = 0; j < pending.Count; j++)
                {
                    if (i != j && pending[j].SrcSlot == dst)
                    {
                        readByOther = true;
                        break;
                    }
                }
                if (!readByOther)
                {
                    readyIdx = i;
                    break;
                }
            }

            if (readyIdx >= 0)
            {
                var (dst, srcVal, srcSlot) = pending[readyIdx];
                pending.RemoveAt(readyIdx);
                if (srcSlot is SlotLoc s)
                {
                    if (dst != s)
                    {
                        EmitLoadSlot(method, s, loc);
                        EmitStoreSlot(method, dst, loc);
                    }
                }
                else
                {
                    emitValue(srcVal, loc);
                    EmitStoreSlot(method, dst, loc);
                }
            }
            else
            {
                // Remaining entries form disjoint register cycles; break one cycle using the NeoVM eval stack (0 local slots).
                SlotLoc startDst = pending[0].Dst;
                EmitLoadSlot(method, startDst, loc);
                SlotLoc curDst = startDst;
                while (true)
                {
                    int idx = pending.FindIndex(c => c.Dst == curDst);
                    SlotLoc src = pending[idx].SrcSlot!.Value;
                    pending.RemoveAt(idx);
                    if (src == startDst)
                    {
                        EmitStoreSlot(method, curDst, loc);
                        break;
                    }
                    EmitLoadSlot(method, src, loc);
                    EmitStoreSlot(method, curDst, loc);
                    curDst = src;
                }
            }
        }
    }

    private static void EmitConst(MethodConvert method, MirConst cst, LocationInformation? loc)
    {
        switch (cst.Value)
        {
            case null:
                method.EmitMirOp(OpCode.PUSHNULL, loc);
                break;
            case bool b:
                method.EmitMirOp(b ? OpCode.PUSHT : OpCode.PUSHF, loc);
                break;
            case BigInteger bi:
                method.EmitMirPushInt(bi, loc);
                break;
            case string s:
                method.EmitMirPushString(s, loc, asByteString: cst.Type.Kind == MirTypeKind.ByteString);
                break;
        }
    }

    private static void EmitEnsureRange(MethodConvert method, MirIntWidth width, bool isChecked, LocationInformation? loc)
    {
        if (width == MirIntWidth.BigInt || !MirType.TryGetIntRange(width, out BigInteger min, out BigInteger max, out BigInteger mask))
            return;

        JumpTarget endTarget = new();
        if (min < 0)
        {
            method.EmitMirOp(OpCode.DUP, loc);
            method.EmitMirOp(OpCode.SIZE, loc);
            method.EmitMirPushInt(max.GetByteCount(), loc);
            method.EmitMirJump(OpCode.JMPLE_L, endTarget, loc);
            if (isChecked)
            {
                method.EmitMirOp(OpCode.THROW, loc);
            }
            else
            {
                method.EmitMirPushInt(mask, loc);
                method.EmitMirOp(OpCode.AND, loc);
                method.EmitMirOp(OpCode.DUP, loc);
                method.EmitMirPushInt(max, loc);
                method.EmitMirJump(OpCode.JMPLE_L, endTarget, loc);
                method.EmitMirPushInt(mask + 1, loc);
                method.EmitMirOp(OpCode.SUB, loc);
            }
        }
        else
        {
            if (isChecked)
            {
                JumpTarget throwTarget = new();
                method.EmitMirOp(OpCode.DUP, loc);
                method.EmitMirPushInt(min, loc);
                method.EmitMirJump(OpCode.JMPLT_L, throwTarget, loc);
                method.EmitMirOp(OpCode.DUP, loc);
                method.EmitMirPushInt(max, loc);
                method.EmitMirJump(OpCode.JMPLE_L, endTarget, loc);
                throwTarget.Instruction = method.EmitMirOp(OpCode.THROW, loc);
            }
            else
            {
                method.EmitMirPushInt(mask, loc);
                method.EmitMirOp(OpCode.AND, loc);
            }
        }
        endTarget.Instruction = method.EmitMirOp(OpCode.NOP, loc);
    }

    private static bool IsNonNullConstString(Dictionary<int, MirInst> defByVal, int valueId) =>
        defByVal.TryGetValue(valueId, out MirInst? def) &&
        def.Op == MirOp.Const &&
        def.ConstValue?.Value is string;

    private static void EmitCoalesceNullToEmpty(MethodConvert method, LocationInformation? loc)
    {
        JumpTarget nonNull = new();
        method.EmitMirOp(OpCode.DUP, loc);
        method.EmitMirOp(OpCode.ISNULL, loc);
        method.EmitMirJump(OpCode.JMPIFNOT_L, nonNull, loc);
        method.EmitMirOp(OpCode.DROP, loc);
        method.EmitMirPushString(string.Empty, loc);
        nonNull.Instruction = method.EmitMirOp(OpCode.NOP, loc);
    }

    private static void EmitDivModGuards(
        MethodConvert method,
        MirInst ins,
        Dictionary<int, MirInst> defByVal,
        LocationInformation? loc)
    {
        bool hasConstDivisor = false;
        BigInteger divisorConst = default;
        if (defByVal.TryGetValue(ins.Args[1], out MirInst? divDef) &&
            divDef.Op == MirOp.Const &&
            divDef.ConstValue?.Value is BigInteger dVal)
        {
            hasConstDivisor = true;
            divisorConst = dVal;
        }

        bool hasConstDividend = false;
        BigInteger dividendConst = default;
        if (defByVal.TryGetValue(ins.Args[0], out MirInst? numDef) &&
            numDef.Op == MirOp.Const &&
            numDef.ConstValue?.Value is BigInteger nVal)
        {
            hasConstDividend = true;
            dividendConst = nVal;
        }

        // Stack: [lhs, rhs]
        if (!ins.SkipDivZero && !(hasConstDivisor && !divisorConst.IsZero))
        {
            JumpTarget okZero = new();
            method.EmitMirOp(OpCode.DUP, loc);
            method.EmitMirPushInt(0, loc);
            method.EmitMirJump(OpCode.JMPNE_L, okZero, loc);
            method.EmitMirPushString("Divide by zero", loc);
            method.EmitMirOp(OpCode.THROW, loc);
            okZero.Instruction = method.EmitMirOp(OpCode.NOP, loc);
        }

        if (!ins.SkipDivOverflow &&
            ins.Type.IntWidth is MirIntWidth.Int32 or MirIntWidth.Int64 &&
            !(hasConstDivisor && divisorConst != -1) &&
            MirType.TryGetIntRange(ins.Type.IntWidth, out BigInteger min, out _, out _) &&
            !(hasConstDividend && dividendConst != min))
        {
            JumpTarget okOvf = new();
            method.EmitMirOp(OpCode.DUP, loc);
            method.EmitMirPushInt(-1, loc);
            method.EmitMirJump(OpCode.JMPNE_L, okOvf, loc);
            method.EmitMirOp(OpCode.OVER, loc);
            method.EmitMirPushInt(min, loc);
            method.EmitMirJump(OpCode.JMPNE_L, okOvf, loc);
            method.EmitMirPushString("Overflow", loc);
            method.EmitMirOp(OpCode.THROW, loc);
            okOvf.Instruction = method.EmitMirOp(OpCode.NOP, loc);
        }
    }

    private static void EmitShiftCountMask(MethodConvert method, MirIntWidth width, LocationInformation? loc)
    {
        if (width == MirIntWidth.BigInt)
            return;
        int mask = width is MirIntWidth.Int64 or MirIntWidth.UInt64 ? 0x3F : 0x1F;
        method.EmitMirPushInt(mask, loc);
        method.EmitMirOp(OpCode.AND, loc);
    }
}
