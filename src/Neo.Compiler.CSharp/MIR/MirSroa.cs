// Copyright (C) 2015-2026 The Neo Project.
//
// MirSroa.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.MIR;

/// <summary>
/// Scalar Replacement of Aggregates (SROA) over pre-SSA MIR.
/// Splits non-escaping local value-type structs and tuples into scalar locals so
/// <see cref="MirSsaBuilder"/> promotes them into SSA values without NEWSTRUCT/PACKSTRUCT/PICKITEM/SETITEM.
/// </summary>
internal static class MirSroa
{
    private const int MaxLocalsAfterSroa = 200;

    public static int Run(MirFunction fn)
    {
        HashSet<int> candidates = [];
        foreach (MirLocal l in fn.Locals)
        {
            if (l.IsAggregate && l.Type.Fields.Count > 0 && l.Type.Fields.All(static f => f.IsScalar))
                candidates.Add(l.Id);
        }
        if (candidates.Count == 0)
            return 0;

        Dictionary<int, MirInst> defByVal = [];
        Dictionary<int, List<(MirInst Inst, int ArgIndex)>> usesByVal = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                    defByVal[ins.Result] = ins;
                for (int i = 0; i < ins.Args.Count; i++)
                {
                    int v = ins.Args[i];
                    if (!usesByVal.TryGetValue(v, out var list))
                    {
                        list = [];
                        usesByVal[v] = list;
                    }
                    list.Add((ins, i));
                }
            }
        }

        // Iteratively disqualify any aggregate local that escapes or receives a non-decomposable value.
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (MirBlock b in fn.Blocks)
            {
                foreach (MirInst ins in b.Insts)
                {
                    if (ins.Op == MirOp.LoadLocal && candidates.Contains(ins.LocalId))
                    {
                        if (usesByVal.TryGetValue(ins.Result, out var uses))
                        {
                            foreach (var (user, argIdx) in uses)
                            {
                                bool allowed =
                                    (user.Op == MirOp.FieldGet && argIdx == 0) ||
                                    (user.Op == MirOp.FieldSet && argIdx == 0) ||
                                    (user.Op == MirOp.CopyAggregate && argIdx == 0 && IsStoredOnlyToCandidate(user.Result, usesByVal, candidates));
                                if (!allowed)
                                {
                                    candidates.Remove(ins.LocalId);
                                    changed = true;
                                    break;
                                }
                            }
                        }
                    }
                    else if (ins.Op == MirOp.StoreLocal && candidates.Contains(ins.LocalId))
                    {
                        int srcVal = ins.Args[0];
                        if (!defByVal.TryGetValue(srcVal, out MirInst? srcDef))
                        {
                            candidates.Remove(ins.LocalId);
                            changed = true;
                            continue;
                        }

                        if (srcDef.Op == MirOp.AllocAggregate)
                        {
                            if (srcDef.Args.Count != fn.Locals[ins.LocalId].Type.Fields.Count ||
                                !IsStoredOnlyToCandidate(srcVal, usesByVal, candidates))
                            {
                                candidates.Remove(ins.LocalId);
                                changed = true;
                            }
                        }
                        else if (srcDef.Op == MirOp.CopyAggregate)
                        {
                            if (!defByVal.TryGetValue(srcDef.Args[0], out MirInst? copySrc) ||
                                copySrc.Op != MirOp.LoadLocal ||
                                !candidates.Contains(copySrc.LocalId) ||
                                !fn.Locals[copySrc.LocalId].Type.Equals(fn.Locals[ins.LocalId].Type))
                            {
                                candidates.Remove(ins.LocalId);
                                changed = true;
                            }
                        }
                        else if (srcDef.Op != MirOp.Const || srcDef.ConstValue?.Value is not null)
                        {
                            candidates.Remove(ins.LocalId);
                            changed = true;
                        }
                    }
                }
            }
        }

        if (candidates.Count == 0)
            return 0;

        int additionalLocals = candidates.Sum(id => fn.Locals[id].Type.Fields.Count);
        if (fn.Locals.Count + additionalLocals > MaxLocalsAfterSroa)
            return 0;

        Dictionary<int, int[]> fieldLocals = [];
        foreach (int id in candidates.OrderBy(static x => x))
        {
            MirLocal agg = fn.Locals[id];
            int[] slots = new int[agg.Type.Fields.Count];
            for (int f = 0; f < slots.Length; f++)
            {
                MirLocal scalar = fn.NewLocal($"{agg.Name}.{f}", agg.Type.Fields[f]);
                slots[f] = scalar.Id;
            }
            fieldLocals[id] = slots;
        }

        HashSet<int> deadLoads = [];
        HashSet<int> deadAllocs = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.LoadLocal && candidates.Contains(ins.LocalId))
                    deadLoads.Add(ins.Result);
                else if (ins.Op == MirOp.StoreLocal && candidates.Contains(ins.LocalId) &&
                    defByVal.TryGetValue(ins.Args[0], out MirInst? srcDef) &&
                    srcDef.Op is MirOp.AllocAggregate or MirOp.CopyAggregate)
                    deadAllocs.Add(srcDef.Result);
            }
        }

        foreach (MirBlock b in fn.Blocks)
        {
            List<MirInst> rewritten = new(b.Insts.Count);
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.LoadLocal && candidates.Contains(ins.LocalId))
                    continue;
                if (ins.Op is MirOp.AllocAggregate or MirOp.CopyAggregate && deadAllocs.Contains(ins.Result))
                    continue;

                if (ins.Op == MirOp.FieldGet &&
                    defByVal.TryGetValue(ins.Args[0], out MirInst? getObj) &&
                    getObj.Op == MirOp.LoadLocal &&
                    fieldLocals.TryGetValue(getObj.LocalId, out int[]? getSlots))
                {
                    rewritten.Add(new MirInst
                    {
                        Op = MirOp.LoadLocal,
                        Result = ins.Result,
                        Type = ins.Type,
                        LocalId = getSlots[ins.FieldIndex],
                        Location = ins.Location,
                    });
                    continue;
                }

                if (ins.Op == MirOp.FieldSet &&
                    defByVal.TryGetValue(ins.Args[0], out MirInst? setObj) &&
                    setObj.Op == MirOp.LoadLocal &&
                    fieldLocals.TryGetValue(setObj.LocalId, out int[]? setSlots))
                {
                    rewritten.Add(new MirInst
                    {
                        Op = MirOp.StoreLocal,
                        Type = MirType.Void,
                        LocalId = setSlots[ins.FieldIndex],
                        Args = { ins.Args[1] },
                        Location = ins.Location,
                    });
                    continue;
                }

                if (ins.Op == MirOp.StoreLocal && fieldLocals.TryGetValue(ins.LocalId, out int[]? dstSlots))
                {
                    MirInst srcDef = defByVal[ins.Args[0]];
                    MirType aggType = fn.Locals[ins.LocalId].Type;
                    if (srcDef.Op == MirOp.AllocAggregate)
                    {
                        for (int f = 0; f < dstSlots.Length; f++)
                        {
                            rewritten.Add(new MirInst
                            {
                                Op = MirOp.StoreLocal,
                                Type = MirType.Void,
                                LocalId = dstSlots[f],
                                Args = { srcDef.Args[f] },
                                Location = ins.Location,
                            });
                        }
                    }
                    else if (srcDef.Op == MirOp.CopyAggregate)
                    {
                        MirInst copySrcLoad = defByVal[srcDef.Args[0]];
                        int[] srcSlots = fieldLocals[copySrcLoad.LocalId];
                        int[] temps = new int[dstSlots.Length];
                        for (int f = 0; f < dstSlots.Length; f++)
                        {
                            temps[f] = fn.NewValue();
                            rewritten.Add(new MirInst
                            {
                                Op = MirOp.LoadLocal,
                                Result = temps[f],
                                Type = aggType.Fields[f],
                                LocalId = srcSlots[f],
                                Location = ins.Location,
                            });
                        }
                        for (int f = 0; f < dstSlots.Length; f++)
                        {
                            rewritten.Add(new MirInst
                            {
                                Op = MirOp.StoreLocal,
                                Type = MirType.Void,
                                LocalId = dstSlots[f],
                                Args = { temps[f] },
                                Location = ins.Location,
                            });
                        }
                    }
                    else
                    {
                        for (int f = 0; f < dstSlots.Length; f++)
                        {
                            int defVal = fn.NewValue();
                            rewritten.Add(new MirInst
                            {
                                Op = MirOp.Const,
                                Result = defVal,
                                Type = aggType.Fields[f],
                                ConstValue = MirConst.DefaultFor(aggType.Fields[f]),
                                Location = ins.Location,
                            });
                            rewritten.Add(new MirInst
                            {
                                Op = MirOp.StoreLocal,
                                Type = MirType.Void,
                                LocalId = dstSlots[f],
                                Args = { defVal },
                                Location = ins.Location,
                            });
                        }
                    }
                    continue;
                }

                rewritten.Add(ins);
            }
            b.Insts.Clear();
            b.Insts.AddRange(rewritten);
        }

        return candidates.Count;
    }

    private static bool IsStoredOnlyToCandidate(
        int valueId,
        Dictionary<int, List<(MirInst Inst, int ArgIndex)>> usesByVal,
        HashSet<int> candidates)
    {
        if (!usesByVal.TryGetValue(valueId, out var uses) || uses.Count != 1)
            return false;
        foreach (var (user, argIdx) in uses)
        {
            if (user.Op != MirOp.StoreLocal || argIdx != 0 || !candidates.Contains(user.LocalId))
                return false;
        }
        return true;
    }
}
