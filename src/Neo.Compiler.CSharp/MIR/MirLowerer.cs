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

namespace Neo.Compiler.MIR;

/// <summary>
/// Lowers SSA <see cref="MirFunction"/> into NeoVM instructions inside <see cref="MethodConvert"/>.
/// Performs critical-edge splitting, single-use expression stackification, loop-weighted
/// interference-graph local-slot coloring, and cycle-safe parallel Phi copy lowering.
/// </summary>
internal static class MirLowerer
{
    public static bool TryLower(
        MirFunction fn,
        MethodConvert method,
        IReadOnlyDictionary<IMethodSymbol, MethodConvert> callees)
    {
        if (fn.Blocks.Count == 0)
            return false;

        NormalizeDegenerateBranches(fn);
        SplitCriticalEdges(fn);
        fn.RebuildCfgEdges();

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

        // Identify single-use intra-block stackified expressions (contiguous reverse-arg tree match).
        HashSet<int> stackified = [];
        HashSet<MirInst> stackifiedInsts = new(ReferenceEqualityComparer.Instance);
        ComputeStackified(fn, defByVal, valBlock, useCount, stackified, stackifiedInsts);

        // Compute loop depths for hot-slot priority (slots 0..6 use 1-byte LDLOC0..6/STLOC0..6).
        Dictionary<int, int> blockDepth = ComputeLoopDepths(fn);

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
                if (ins.HasResult && !stackified.Contains(ins.Result))
                    vregs.Add(ins.Result);
                if (ins.Op == MirOp.Phi)
                {
                    foreach (int arg in ins.Args)
                    {
                        if (!stackified.Contains(arg))
                            vregs.Add(arg);
                    }
                }
            }
        }

        bool needsScratch = HasPotentialPhiCycle(fn, stackified);
        int scratchVreg = -1;
        if (needsScratch)
        {
            scratchVreg = -(fn.Locals.Count + 100);
            vregs.Add(scratchVreg);
        }

        // Compute Phi-aware liveness and build interference graph.
        Dictionary<int, HashSet<int>> interference = [];
        Dictionary<int, long> weight = [];
        foreach (int v in vregs)
        {
            interference[v] = [];
            weight[v] = v == scratchVreg ? 1 : 0;
        }

        ComputeInterference(fn, stackified, stackifiedInsts, defByVal, aggLocalVreg, blockDepth, interference, weight);
        if (scratchVreg != -1)
        {
            // Keep scratch disjoint from every value live at any Phi predecessor exit.
            foreach (int v in vregs)
            {
                if (v == scratchVreg) continue;
                interference[scratchVreg].Add(v);
                interference[v].Add(scratchVreg);
            }
        }

        // Greedy graph coloring ordered by hotness (descending weight), then degree.
        Dictionary<int, byte> slotOf = [];
        List<int> order = vregs
            .OrderByDescending(v => weight[v])
            .ThenByDescending(v => interference[v].Count)
            .ThenBy(static v => v)
            .ToList();

        int maxSlotUsed = -1;
        Span<bool> forbidden = stackalloc bool[byte.MaxValue + 1];
        foreach (int v in order)
        {
            forbidden.Clear();
            foreach (int other in interference[v])
            {
                if (slotOf.TryGetValue(other, out byte used))
                    forbidden[used] = true;
            }
            int chosen = -1;
            for (int s = 0; s < byte.MaxValue; s++)
            {
                if (!forbidden[s])
                {
                    chosen = s;
                    break;
                }
            }
            if (chosen < 0)
                return false;
            slotOf[v] = (byte)chosen;
            if (chosen > maxSlotUsed)
                maxSlotUsed = chosen;
        }

        int totalSlots = maxSlotUsed + 1;
        if (totalSlots > byte.MaxValue)
            return false;

        // Pre-verify every direct callee exists before mutating MethodConvert state.
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.CallDirect &&
                    (ins.CalleeSymbol is null || !callees.ContainsKey(ins.CalleeSymbol)))
                    return false;
            }
        }

        // Map outgoing edge (pred -> succ) to parallel Phi copies.
        Dictionary<(int Pred, int Succ), List<(byte Dst, byte Src)>> phiCopies = [];
        foreach (MirBlock succ in fn.Blocks)
        {
            foreach (MirInst ins in succ.Insts)
            {
                if (ins.Op != MirOp.Phi)
                    break;
                byte dstSlot = slotOf[ins.Result];
                for (int i = 0; i < ins.Args.Count; i++)
                {
                    int srcVal = ins.Args[i];
                    int predId = ins.PhiBlocks[i];
                    if (!slotOf.TryGetValue(srcVal, out byte srcSlot))
                        return false;
                    if (dstSlot == srcSlot)
                        continue;
                    var key = (predId, succ.Id);
                    if (!phiCopies.TryGetValue(key, out var list))
                    {
                        list = [];
                        phiCopies[key] = list;
                    }
                    list.Add((dstSlot, srcSlot));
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
            if (l.Symbol is not null && l.IsAggregate && aggLocalVreg.TryGetValue(l.Id, out int vid) && slotOf.TryGetValue(vid, out byte aggSlot))
                method.RecordMirLocal(l.Symbol, aggSlot);
        }

        byte scratchSlot = scratchVreg != -1 ? slotOf[scratchVreg] : (byte)0;

        for (int bi = 0; bi < fn.Blocks.Count; bi++)
        {
            MirBlock b = fn.Blocks[bi];
            int nextBlockId = bi + 1 < fn.Blocks.Count ? fn.Blocks[bi + 1].Id : -1;
            JumpTarget blkTarget = blockTargets[b.Id];
            int startCount = method.Instructions.Count;

            void EmitValue(int valId, LocationInformation? fallbackLoc)
            {
                if (stackified.Contains(valId))
                {
                    EmitInst(defByVal[valId], isStackExpr: true, fallbackLoc);
                }
                else
                {
                    method.EmitMirSlot(OpCode.LDLOC, slotOf[valId], fallbackLoc);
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
                        method.EmitMirSlot(OpCode.LDLOC, slotOf[aggLocalVreg[ins.LocalId]], loc);
                        break;

                    case MirOp.StoreLocal:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirSlot(OpCode.STLOC, slotOf[aggLocalVreg[ins.LocalId]], loc);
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
                            EmitValue(ins.Args[0], loc);
                            EmitValue(ins.Args[1], loc);
                            method.EmitMirOp(OpCode.ADD, loc);
                            EmitEnsureRange(method, ins.Type.IntWidth, ins.IsChecked, loc);
                        }
                        break;

                    case MirOp.Sub:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.SUB, loc);
                        EmitEnsureRange(method, ins.Type.IntWidth, ins.IsChecked, loc);
                        break;

                    case MirOp.Mul:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.MUL, loc);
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
                        if (ins.Type.Kind == MirTypeKind.Bool)
                            method.EmitMirOp(OpCode.NOTEQUAL, loc);
                        else
                            method.EmitMirOp(OpCode.XOR, loc);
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
                        method.EmitMirOp(OpCode.EQUAL, loc);
                        break;

                    case MirOp.Ne:
                        EmitValue(ins.Args[0], loc);
                        EmitValue(ins.Args[1], loc);
                        method.EmitMirOp(OpCode.NOTEQUAL, loc);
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
                        method.EmitMirOp(OpCode.NEGATE, loc);
                        EmitEnsureRange(method, ins.Type.IntWidth, ins.IsChecked, loc);
                        break;

                    case MirOp.Not:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirOp(OpCode.NOT, loc);
                        break;

                    case MirOp.BitNot:
                        EmitValue(ins.Args[0], loc);
                        method.EmitMirOp(OpCode.INVERT, loc);
                        if (ins.Type.IntWidth != MirIntWidth.BigInt)
                            EmitEnsureRange(method, ins.Type.IntWidth, isChecked: false, loc);
                        break;

                    case MirOp.Convert:
                        EmitValue(ins.Args[0], loc);
                        if (ins.CastWidth != MirIntWidth.BigInt && ins.Type.Kind == MirTypeKind.Int)
                            EmitEnsureRange(method, ins.CastWidth, ins.IsChecked, loc,
                                throwValue: defByVal[ins.Args[0]].Type.IntWidth == MirIntWidth.BigInt);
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

                    case MirOp.CallDirect:
                        // CallingConvention.Cdecl pushes arguments in reverse order so LDARG0 is arg 0.
                        for (int i = ins.Args.Count - 1; i >= 0; i--)
                            EmitValue(ins.Args[i], loc);
                        method.EmitCallDirect(callees[ins.CalleeSymbol!]);
                        break;

                    case MirOp.Br:
                        if (phiCopies.TryGetValue((b.Id, ins.TrueBlock), out var brCopies))
                            EmitParallelCopies(method, brCopies, scratchSlot, loc);
                        if (ins.TrueBlock != nextBlockId)
                            method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.TrueBlock], loc);
                        break;

                    case MirOp.BrIf:
                        EmitValue(ins.Args[0], loc);
                        bool hasTrueCopies = phiCopies.TryGetValue((b.Id, ins.TrueBlock), out var tCopies) && tCopies.Count > 0;
                        bool hasFalseCopies = phiCopies.TryGetValue((b.Id, ins.FalseBlock), out var fCopies) && fCopies.Count > 0;
                        if (hasTrueCopies || hasFalseCopies)
                        {
                            // Critical edges were split, so Phi targets should have unconditional predecessors,
                            // but emit inline defensively if present.
                            JumpTarget falseTramp = new();
                            method.EmitMirJump(OpCode.JMPIFNOT_L, falseTramp, loc);
                            if (hasTrueCopies)
                                EmitParallelCopies(method, tCopies!, scratchSlot, loc);
                            method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.TrueBlock], loc);
                            falseTramp.Instruction = method.EmitMirOp(OpCode.NOP, loc);
                            if (hasFalseCopies)
                                EmitParallelCopies(method, fCopies!, scratchSlot, loc);
                            if (ins.FalseBlock != nextBlockId)
                                method.EmitMirJump(OpCode.JMP_L, blockTargets[ins.FalseBlock], loc);
                        }
                        else
                        {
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
                        break;

                    case MirOp.Throw:
                        method.EmitMirPushString("Exception", loc);
                        method.EmitMirOp(OpCode.THROW, loc);
                        break;

                    default:
                        throw new InvalidOperationException($"Unsupported MIR opcode: {ins.Op}");
                }

                if (!isStackExpr && ins.HasResult && ins.Op != MirOp.Phi)
                    method.EmitMirSlot(OpCode.STLOC, slotOf[ins.Result], loc);
            }

            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.Phi || stackifiedInsts.Contains(ins))
                    continue;
                EmitInst(ins, isStackExpr: false, ins.Location);
            }

            if (method.Instructions.Count == startCount)
                method.EmitMirOp(OpCode.NOP, null);
            blkTarget.Instruction = method.Instructions[startCount];
        }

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

    private static void ComputeStackified(
        MirFunction fn,
        Dictionary<int, MirInst> defByVal,
        Dictionary<int, int> valBlock,
        Dictionary<int, int> useCount,
        HashSet<int> stackified,
        HashSet<MirInst> stackifiedInsts)
    {
        static bool CanStackify(MirInst def) =>
            def.HasResult &&
            def.Op is not (MirOp.Phi or MirOp.Copy or MirOp.AllocAggregate or MirOp.CopyAggregate or MirOp.CallDirect);

        foreach (MirBlock b in fn.Blocks)
        {
            for (int i = b.Insts.Count - 1; i >= 0; i--)
            {
                MirInst user = b.Insts[i];
                if (user.Op == MirOp.Phi || stackifiedInsts.Contains(user))
                    continue;
                if (user.Args.Count == 0)
                    continue;

                // Walk backward matching contiguous single-use producers in reverse operand order.
                int cursor = i - 1;
                TryMatchArgs(user, b.Id, b.Insts, ref cursor);
            }
        }

        void TryMatchArgs(MirInst user, int blockId, List<MirInst> insts, ref int cursor)
        {
            // CallDirect and AllocAggregate push args in reverse order (last arg first), so their
            // immediately-preceding stackified producer is Args[0] instead of Args[^1].
            if (user.Op == MirOp.FieldSet)
                return;
            bool reversePush = user.Op is MirOp.CallDirect or MirOp.AllocAggregate;
            if (reversePush)
            {
                for (int a = 0; a < user.Args.Count; a++)
                {
                    if (cursor < 0)
                        break;
                    int argVal = user.Args[a];
                    MirInst prev = insts[cursor];
                    if (prev.Result == argVal &&
                        useCount.GetValueOrDefault(argVal) == 1 &&
                        valBlock.GetValueOrDefault(argVal, -1) == blockId &&
                        CanStackify(prev) &&
                        prev.IsPure)
                    {
                        stackified.Add(argVal);
                        stackifiedInsts.Add(prev);
                        cursor--;
                        TryMatchArgs(prev, blockId, insts, ref cursor);
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else
            {
                for (int a = user.Args.Count - 1; a >= 0; a--)
                {
                    if (cursor < 0)
                        break;
                    int argVal = user.Args[a];
                    MirInst prev = insts[cursor];
                    if (prev.Result == argVal &&
                        useCount.GetValueOrDefault(argVal) == 1 &&
                        valBlock.GetValueOrDefault(argVal, -1) == blockId &&
                        CanStackify(prev) &&
                        prev.IsPure)
                    {
                        stackified.Add(argVal);
                        stackifiedInsts.Add(prev);
                        cursor--;
                        TryMatchArgs(prev, blockId, insts, ref cursor);
                    }
                    else
                    {
                        break;
                    }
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

    private static bool HasPotentialPhiCycle(MirFunction fn, HashSet<int> stackified)
    {
        foreach (MirBlock succ in fn.Blocks)
        {
            int phiCount = 0;
            foreach (MirInst ins in succ.Insts)
            {
                if (ins.Op != MirOp.Phi)
                    break;
                if (!stackified.Contains(ins.Result))
                    phiCount++;
            }
            if (phiCount >= 2)
                return true;
        }
        return false;
    }

    private static void ComputeInterference(
        MirFunction fn,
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
                if (stackifiedInsts.Contains(ins))
                    continue;

                HashSet<int> instUses = [];
                CollectUses(ins, instUses);
                foreach (int u in instUses)
                {
                    weight[u] += w;
                    if (!defSet[b.Id].Contains(u))
                        useSet[b.Id].Add(u);
                }

                if (ins.HasResult && !stackified.Contains(ins.Result))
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
                if (ins.Op == MirOp.Phi || stackifiedInsts.Contains(ins))
                    continue;

                if (ins.HasResult && !stackified.Contains(ins.Result))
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
        List<(byte Dst, byte Src)> copies,
        byte scratchSlot,
        LocationInformation? loc)
    {
        List<(byte Dst, byte Src)> pending = [.. copies];
        while (pending.Count > 0)
        {
            int readyIdx = -1;
            for (int i = 0; i < pending.Count; i++)
            {
                byte dst = pending[i].Dst;
                bool readByOther = false;
                for (int j = 0; j < pending.Count; j++)
                {
                    if (i != j && pending[j].Src == dst)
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
                var (dst, src) = pending[readyIdx];
                pending.RemoveAt(readyIdx);
                if (dst != src)
                {
                    method.EmitMirSlot(OpCode.LDLOC, src, loc);
                    method.EmitMirSlot(OpCode.STLOC, dst, loc);
                }
            }
            else
            {
                // Break cycle by saving dst into scratch, performing dst = src, and redirecting reads of dst to scratch.
                var (dst, src) = pending[0];
                pending.RemoveAt(0);
                method.EmitMirSlot(OpCode.LDLOC, dst, loc);
                method.EmitMirSlot(OpCode.STLOC, scratchSlot, loc);
                method.EmitMirSlot(OpCode.LDLOC, src, loc);
                method.EmitMirSlot(OpCode.STLOC, dst, loc);
                for (int i = 0; i < pending.Count; i++)
                {
                    if (pending[i].Src == dst)
                        pending[i] = (pending[i].Dst, scratchSlot);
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
                method.EmitMirPushString(s, loc);
                break;
        }
    }

    private static void EmitEnsureRange(MethodConvert method, MirIntWidth width, bool isChecked, LocationInformation? loc, bool throwValue = false)
    {
        if (width == MirIntWidth.BigInt || !MirType.TryGetIntRange(width, out BigInteger min, out BigInteger max, out BigInteger mask))
            return;

        Instruction EmitOverflow()
        {
            // The BigInteger conversion handlers throw the original integer on the stack.
            Instruction? message = throwValue ? null : method.EmitMirPushString("Overflow", loc);
            Instruction fault = method.EmitMirOp(OpCode.THROW, loc);
            return message ?? fault;
        }

        JumpTarget endTarget = new();
        if (min < 0)
        {
            method.EmitMirOp(OpCode.DUP, loc);
            method.EmitMirOp(OpCode.SIZE, loc);
            method.EmitMirPushInt(max.GetByteCount(), loc);
            method.EmitMirJump(OpCode.JMPLE_L, endTarget, loc);
            if (isChecked)
            {
                EmitOverflow();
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
                throwTarget.Instruction = EmitOverflow();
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
        if (!(hasConstDivisor && !divisorConst.IsZero))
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
