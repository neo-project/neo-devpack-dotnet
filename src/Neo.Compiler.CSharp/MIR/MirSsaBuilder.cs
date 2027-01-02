// Copyright (C) 2015-2026 The Neo Project.
//
// MirSsaBuilder.cs file belongs to the neo project and is free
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

internal static class MirSsaBuilder
{
    internal sealed class DomInfo
    {
        public required Dictionary<int, int> Idom { get; init; }
        public required Dictionary<int, List<int>> Children { get; init; }
        public required Dictionary<int, HashSet<int>> Frontiers { get; init; }
        public required List<int> Rpo { get; init; }
    }

    public static DomInfo ComputeDominators(MirFunction fn)
    {
        fn.RebuildCfgEdges();
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        List<int> rpo = [];
        HashSet<int> visited = [];

        void Dfs(int id)
        {
            if (!visited.Add(id) || !byId.TryGetValue(id, out MirBlock? b))
                return;
            foreach (int succ in b.Succs)
                Dfs(succ);
            rpo.Add(id);
        }

        if (fn.Blocks.Count > 0)
            Dfs(fn.Blocks[0].Id);
        rpo.Reverse();

        Dictionary<int, int> rpoIndex = [];
        for (int i = 0; i < rpo.Count; i++)
            rpoIndex[rpo[i]] = i;

        Dictionary<int, int> idom = [];
        if (rpo.Count > 0)
            idom[rpo[0]] = rpo[0];

        int Intersect(int a, int b)
        {
            while (a != b)
            {
                while (rpoIndex[a] > rpoIndex[b]) a = idom[a];
                while (rpoIndex[b] > rpoIndex[a]) b = idom[b];
            }
            return a;
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 1; i < rpo.Count; i++)
            {
                int bId = rpo[i];
                MirBlock b = byId[bId];
                int newIdom = -1;
                foreach (int p in b.Preds)
                {
                    if (!idom.ContainsKey(p))
                        continue;
                    newIdom = newIdom < 0 ? p : Intersect(p, newIdom);
                }
                if (newIdom >= 0 && (!idom.TryGetValue(bId, out int oldIdom) || oldIdom != newIdom))
                {
                    idom[bId] = newIdom;
                    changed = true;
                }
            }
        }

        Dictionary<int, List<int>> children = [];
        Dictionary<int, HashSet<int>> frontiers = [];
        foreach (int id in rpo)
        {
            children[id] = [];
            frontiers[id] = [];
        }
        foreach (int id in rpo)
        {
            if (idom.TryGetValue(id, out int parent) && parent != id)
                children[parent].Add(id);
        }

        foreach (int id in rpo)
        {
            MirBlock b = byId[id];
            if (b.Preds.Count < 2)
                continue;
            foreach (int p in b.Preds)
            {
                if (!idom.ContainsKey(p))
                    continue;
                int runner = p;
                while (runner != idom[id])
                {
                    frontiers[runner].Add(id);
                    int next = idom[runner];
                    if (next == runner)
                        break;
                    runner = next;
                }
            }
        }

        return new DomInfo
        {
            Idom = idom,
            Children = children,
            Frontiers = frontiers,
            Rpo = rpo,
        };
    }

    public static void PromoteScalars(MirFunction fn)
    {
        if (fn.Blocks.Count == 0 || fn.Locals.Count == 0)
            return;

        HashSet<int> promoted = [];
        foreach (MirLocal l in fn.Locals)
        {
            if (!l.IsAggregate)
                promoted.Add(l.Id);
        }
        if (promoted.Count == 0)
            return;

        PruneUnreachableBlocks(fn);
        DomInfo dom = ComputeDominators(fn);
        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);

        Dictionary<int, HashSet<int>> defBlocks = [];
        foreach (int lId in promoted)
            defBlocks[lId] = [];
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.StoreLocal && promoted.Contains(ins.LocalId))
                    defBlocks[ins.LocalId].Add(b.Id);
            }
        }

        Dictionary<(int BlockId, int LocalId), MirInst> insertedPhis = [];
        foreach (int lId in promoted)
        {
            HashSet<int> hasPhi = [];
            Queue<int> work = new(defBlocks[lId]);
            HashSet<int> inWork = [.. defBlocks[lId]];
            while (work.Count > 0)
            {
                int bId = work.Dequeue();
                if (!dom.Frontiers.TryGetValue(bId, out HashSet<int>? df))
                    continue;
                foreach (int y in df)
                {
                    if (!hasPhi.Add(y))
                        continue;
                    MirInst phi = new()
                    {
                        Op = MirOp.Phi,
                        Result = fn.NewValue(),
                        Type = fn.Locals[lId].Type,
                        LocalId = lId,
                    };
                    byId[y].Insts.Insert(0, phi);
                    insertedPhis[(y, lId)] = phi;
                    if (inWork.Add(y))
                        work.Enqueue(y);
                }
            }
        }

        Dictionary<int, Stack<int>> stacks = [];
        Dictionary<int, int> defaultValues = [];
        foreach (int lId in promoted)
            stacks[lId] = new Stack<int>();

        Dictionary<int, int> valueRemap = [];

        int Resolve(int val)
        {
            while (valueRemap.TryGetValue(val, out int mapped) && mapped != val)
                val = mapped;
            return val;
        }

        int GetDefault(MirBlock entry, int lId)
        {
            if (defaultValues.TryGetValue(lId, out int existing))
                return existing;
            int id = fn.NewValue();
            MirInst cst = new()
            {
                Op = MirOp.Const,
                Result = id,
                Type = fn.Locals[lId].Type,
                ConstValue = MirConst.DefaultFor(fn.Locals[lId].Type),
            };
            // Place after any leading Phis so entry invariants remain clean.
            int insertAt = 0;
            while (insertAt < entry.Insts.Count && entry.Insts[insertAt].Op == MirOp.Phi)
                insertAt++;
            entry.Insts.Insert(insertAt, cst);
            defaultValues[lId] = id;
            return id;
        }

        MirBlock entryBlock = byId[dom.Rpo[0]];

        void Rename(int blockId)
        {
            MirBlock b = byId[blockId];
            List<int> pushed = [];
            List<MirInst> kept = new(b.Insts.Count);

            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.Phi && ins.LocalId >= 0 && promoted.Contains(ins.LocalId))
                {
                    stacks[ins.LocalId].Push(ins.Result);
                    pushed.Add(ins.LocalId);
                    kept.Add(ins);
                    continue;
                }

                for (int i = 0; i < ins.Args.Count; i++)
                    ins.Args[i] = Resolve(ins.Args[i]);

                if (ins.Op == MirOp.LoadLocal && promoted.Contains(ins.LocalId))
                {
                    int current = stacks[ins.LocalId].Count > 0
                        ? stacks[ins.LocalId].Peek()
                        : GetDefault(entryBlock, ins.LocalId);
                    valueRemap[ins.Result] = Resolve(current);
                    continue;
                }

                if (ins.Op == MirOp.StoreLocal && promoted.Contains(ins.LocalId))
                {
                    stacks[ins.LocalId].Push(Resolve(ins.Args[0]));
                    pushed.Add(ins.LocalId);
                    continue;
                }

                kept.Add(ins);
            }

            b.Insts.Clear();
            b.Insts.AddRange(kept);

            foreach (int succId in b.Succs)
            {
                MirBlock succ = byId[succId];
                foreach (MirInst ins in succ.Insts)
                {
                    if (ins.Op != MirOp.Phi)
                        break;
                    if (ins.LocalId < 0 || !promoted.Contains(ins.LocalId))
                        continue;
                    int incoming = stacks[ins.LocalId].Count > 0
                        ? stacks[ins.LocalId].Peek()
                        : GetDefault(entryBlock, ins.LocalId);
                    ins.PhiBlocks.Add(blockId);
                    ins.Args.Add(Resolve(incoming));
                }
            }

            foreach (int childId in dom.Children[blockId])
                Rename(childId);

            for (int i = pushed.Count - 1; i >= 0; i--)
                stacks[pushed[i]].Pop();
        }

        Rename(entryBlock.Id);

        // Apply any remaining value remaps across all instructions (e.g. Phi args populated before a child remap).
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                for (int i = 0; i < ins.Args.Count; i++)
                    ins.Args[i] = Resolve(ins.Args[i]);
            }
        }

        RemoveTrivialPhis(fn);
    }

    public static void RemoveTrivialPhis(MirFunction fn)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            Dictionary<int, int> remap = [];
            foreach (MirBlock b in fn.Blocks)
            {
                for (int i = b.Insts.Count - 1; i >= 0; i--)
                {
                    MirInst ins = b.Insts[i];
                    if (ins.Op != MirOp.Phi)
                        continue;
                    int unique = -1;
                    bool trivial = true;
                    foreach (int arg in ins.Args)
                    {
                        if (arg == ins.Result)
                            continue;
                        if (unique < 0)
                            unique = arg;
                        else if (unique != arg)
                        {
                            trivial = false;
                            break;
                        }
                    }
                    if (trivial && unique >= 0)
                    {
                        remap[ins.Result] = unique;
                        b.Insts.RemoveAt(i);
                        changed = true;
                    }
                }
            }
            if (!changed)
                break;
            int Resolve(int v)
            {
                while (remap.TryGetValue(v, out int next) && next != v)
                    v = next;
                return v;
            }
            foreach (MirBlock b in fn.Blocks)
            {
                foreach (MirInst ins in b.Insts)
                {
                    for (int i = 0; i < ins.Args.Count; i++)
                        ins.Args[i] = Resolve(ins.Args[i]);
                }
            }
        }
    }

    public static void PruneUnreachableBlocks(MirFunction fn)
    {
        fn.RebuildCfgEdges();
        if (fn.Blocks.Count == 0)
            return;

        Dictionary<int, MirBlock> byId = fn.Blocks.ToDictionary(static b => b.Id);
        HashSet<int> reachable = [];
        Queue<int> queue = new();
        queue.Enqueue(fn.Blocks[0].Id);
        reachable.Add(fn.Blocks[0].Id);
        while (queue.Count > 0)
        {
            MirBlock b = byId[queue.Dequeue()];
            foreach (int succ in b.Succs)
            {
                if (reachable.Add(succ))
                    queue.Enqueue(succ);
            }
        }

        if (reachable.Count != fn.Blocks.Count)
        {
            fn.Blocks.RemoveAll(b => !reachable.Contains(b.Id));
            fn.RebuildCfgEdges();
        }

        // Folding a branch can remove an edge while both blocks remain reachable.
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op != MirOp.Phi)
                    break;
                for (int i = ins.PhiBlocks.Count - 1; i >= 0; i--)
                {
                    if (!b.Preds.Contains(ins.PhiBlocks[i]))
                    {
                        ins.PhiBlocks.RemoveAt(i);
                        ins.Args.RemoveAt(i);
                    }
                }
            }
        }
    }
}
