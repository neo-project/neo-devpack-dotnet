// Copyright (C) 2015-2026 The Neo Project.
//
// IrDominatorTree.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.IR;

/// <summary>
/// Computes immediate dominators (Cooper-Harvey-Kennedy iterative algorithm), O(1) Euler-tour dominance
/// queries, dominance frontiers, and dominator-tree traversal order over an <see cref="IrFunction"/> CFG.
/// </summary>
public sealed class IrDominatorTree
{
    private readonly Dictionary<int, int> _idom;
    private readonly Dictionary<int, IReadOnlyList<int>> _children;
    private readonly Dictionary<int, int> _domIn;
    private readonly Dictionary<int, int> _domOut;
    private readonly Dictionary<int, IReadOnlyList<int>> _dominanceFrontiers;

    private IrDominatorTree(
        IrFunction function,
        IReadOnlyList<int> rpoBlockIds,
        Dictionary<int, int> idom,
        Dictionary<int, IReadOnlyList<int>> children,
        Dictionary<int, int> domIn,
        Dictionary<int, int> domOut,
        Dictionary<int, IReadOnlyList<int>> dominanceFrontiers)
    {
        Function = function;
        ReversePostOrderBlockIds = rpoBlockIds;
        _idom = idom;
        _children = children;
        _domIn = domIn;
        _domOut = domOut;
        _dominanceFrontiers = dominanceFrontiers;
    }

    public IrFunction Function { get; }
    public IReadOnlyList<int> ReversePostOrderBlockIds { get; }

    public bool IsReachable(int blockId) => _domIn.ContainsKey(blockId);

    public int? GetImmediateDominator(int blockId)
    {
        if (blockId == Function.EntryBlock.Id)
            return null;
        return _idom.TryGetValue(blockId, out int parent) ? parent : null;
    }

    public IReadOnlyList<int> GetChildren(int blockId)
        => _children.TryGetValue(blockId, out var list) ? list : [];

    public IReadOnlyList<int> GetDominanceFrontier(int blockId)
        => _dominanceFrontiers.TryGetValue(blockId, out var list) ? list : [];

    /// <summary>
    /// Returns <see langword="true"/> if reachable block <paramref name="dominatorBlockId"/> dominates
    /// reachable block <paramref name="blockId"/> in O(1) time.
    /// </summary>
    public bool Dominates(int dominatorBlockId, int blockId)
    {
        if (!_domIn.TryGetValue(dominatorBlockId, out int dIn) ||
            !_domIn.TryGetValue(blockId, out int bIn))
        {
            return false;
        }
        return dIn <= bIn && _domOut[blockId] <= _domOut[dominatorBlockId];
    }

    public bool StrictlyDominates(int dominatorBlockId, int blockId)
        => dominatorBlockId != blockId && Dominates(dominatorBlockId, blockId);

    public static IrDominatorTree Build(IrFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);

        // Compute iterative post-order over reachable blocks so deeply nested CFGs never overflow the stack.
        int entryId = function.EntryBlock.Id;
        List<int> postOrder = [];
        HashSet<int> visited = [entryId];
        Stack<(int BlockId, int EdgeIndex)> dfsStack = new();
        dfsStack.Push((entryId, 0));

        while (dfsStack.Count > 0)
        {
            var (bid, edgeIdx) = dfsStack.Pop();
            IrBasicBlock block = function.BlocksById[bid];
            if (edgeIdx < block.OutgoingEdges.Count)
            {
                dfsStack.Push((bid, edgeIdx + 1));
                int nextId = block.OutgoingEdges[edgeIdx].TargetBlockId;
                if (function.BlocksById.ContainsKey(nextId) && visited.Add(nextId))
                    dfsStack.Push((nextId, 0));
            }
            else
            {
                postOrder.Add(bid);
            }
        }

        int n = postOrder.Count;
        int[] rpo = new int[n];
        Dictionary<int, int> rpoIndex = new(n);
        for (int i = 0; i < n; i++)
        {
            int bid = postOrder[n - 1 - i];
            rpo[i] = bid;
            rpoIndex[bid] = i;
        }

        // Cooper-Harvey-Kennedy iterative immediate dominators.
        int[] idomByRpo = new int[n];
        Array.Fill(idomByRpo, -1);
        idomByRpo[0] = 0;

        int Intersect(int b1, int b2)
        {
            int f1 = b1;
            int f2 = b2;
            while (f1 != f2)
            {
                while (f1 > f2)
                    f1 = idomByRpo[f1];
                while (f2 > f1)
                    f2 = idomByRpo[f2];
            }
            return f1;
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 1; i < n; i++)
            {
                IrBasicBlock block = function.BlocksById[rpo[i]];
                int newIdom = -1;
                foreach (int predId in block.PredecessorBlockIds)
                {
                    if (!rpoIndex.TryGetValue(predId, out int predRpo) || idomByRpo[predRpo] < 0)
                        continue;

                    newIdom = newIdom < 0 ? predRpo : Intersect(predRpo, newIdom);
                }

                if (newIdom >= 0 && idomByRpo[i] != newIdom)
                {
                    idomByRpo[i] = newIdom;
                    changed = true;
                }
            }
        }

        Dictionary<int, int> idomMap = new(n);
        Dictionary<int, List<int>> childLists = new(n);
        for (int i = 0; i < n; i++)
            childLists[rpo[i]] = [];

        for (int i = 0; i < n; i++)
        {
            int bid = rpo[i];
            int parentRpo = idomByRpo[i];
            int parentId = parentRpo >= 0 ? rpo[parentRpo] : entryId;
            idomMap[bid] = parentId;
            if (i > 0)
                childLists[parentId].Add(bid);
        }

        // Compute Euler-tour timestamps for O(1) dominance queries.
        Dictionary<int, int> domIn = new(n);
        Dictionary<int, int> domOut = new(n);
        int timer = 0;
        Stack<(int BlockId, int ChildIdx)> eulerStack = new();
        eulerStack.Push((entryId, 0));
        while (eulerStack.Count > 0)
        {
            var (bid, cIdx) = eulerStack.Pop();
            if (cIdx == 0)
                domIn[bid] = timer++;

            List<int> ch = childLists[bid];
            if (cIdx < ch.Count)
            {
                eulerStack.Push((bid, cIdx + 1));
                eulerStack.Push((ch[cIdx], 0));
            }
            else
            {
                domOut[bid] = timer - 1;
            }
        }

        // Compute dominance frontiers (Cooper-Harvey-Kennedy).
        Dictionary<int, HashSet<int>> dfSets = new(n);
        for (int i = 0; i < n; i++)
            dfSets[rpo[i]] = [];

        for (int i = 0; i < n; i++)
        {
            int bid = rpo[i];
            IrBasicBlock block = function.BlocksById[bid];
            int reachablePredCount = 0;
            foreach (int predId in block.PredecessorBlockIds)
            {
                if (rpoIndex.ContainsKey(predId))
                    reachablePredCount++;
            }

            if (reachablePredCount < 2)
                continue;

            int stopId = idomMap[bid];
            foreach (int predId in block.PredecessorBlockIds)
            {
                if (!rpoIndex.ContainsKey(predId))
                    continue;
                int runner = predId;
                while (runner != stopId)
                {
                    dfSets[runner].Add(bid);
                    int nextRunner = idomMap[runner];
                    if (nextRunner == runner)
                        break;
                    runner = nextRunner;
                }
            }
        }

        Dictionary<int, IReadOnlyList<int>> children = childLists.ToDictionary(
            static kv => kv.Key,
            static kv => (IReadOnlyList<int>)kv.Value.ToArray());
        Dictionary<int, IReadOnlyList<int>> dominanceFrontiers = dfSets.ToDictionary(
            static kv => kv.Key,
            static kv => (IReadOnlyList<int>)kv.Value.OrderBy(static id => id).ToArray());

        return new IrDominatorTree(function, rpo, idomMap, children, domIn, domOut, dominanceFrontiers);
    }
}

/// <summary>
/// Describes a single natural loop identified by a back-edge <c>u -> HeaderBlockId</c> where
/// <c>HeaderBlockId</c> dominates <c>u</c>.
/// </summary>
public sealed class IrNaturalLoop
{
    public IrNaturalLoop(
        int headerBlockId,
        IReadOnlySet<int> bodyBlockIds,
        IReadOnlyList<int> backEdgeSourceIds,
        int? preheaderBlockId)
    {
        HeaderBlockId = headerBlockId;
        BodyBlockIds = bodyBlockIds;
        BackEdgeSourceIds = backEdgeSourceIds;
        PreheaderBlockId = preheaderBlockId;
    }

    public int HeaderBlockId { get; }
    public IReadOnlySet<int> BodyBlockIds { get; }
    public IReadOnlyList<int> BackEdgeSourceIds { get; }
    public int? PreheaderBlockId { get; }
}

/// <summary>
/// Natural-loop nesting analysis derived from an <see cref="IrDominatorTree"/>.
/// </summary>
public sealed class IrLoopInfo
{
    private readonly Dictionary<int, int> _loopDepthByBlockId;

    private IrLoopInfo(IReadOnlyList<IrNaturalLoop> loops, Dictionary<int, int> loopDepthByBlockId)
    {
        Loops = loops;
        _loopDepthByBlockId = loopDepthByBlockId;
    }

    public IReadOnlyList<IrNaturalLoop> Loops { get; }

    public int GetLoopDepth(int blockId)
        => _loopDepthByBlockId.TryGetValue(blockId, out int depth) ? depth : 0;

    public static IrLoopInfo Build(IrFunction function, IrDominatorTree domTree)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(domTree);

        Dictionary<int, List<int>> backEdgesByHeader = [];
        foreach (int blockId in domTree.ReversePostOrderBlockIds)
        {
            IrBasicBlock block = function.BlocksById[blockId];
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (domTree.Dominates(edge.TargetBlockId, blockId))
                {
                    if (!backEdgesByHeader.TryGetValue(edge.TargetBlockId, out List<int>? sources))
                    {
                        sources = [];
                        backEdgesByHeader[edge.TargetBlockId] = sources;
                    }
                    if (!sources.Contains(blockId))
                        sources.Add(blockId);
                }
            }
        }

        List<IrNaturalLoop> loops = new(backEdgesByHeader.Count);
        Dictionary<int, int> depthMap = [];

        foreach (var (headerId, backSources) in backEdgesByHeader)
        {
            HashSet<int> body = [headerId];
            Queue<int> queue = new();
            foreach (int src in backSources)
            {
                if (body.Add(src))
                    queue.Enqueue(src);
            }

            while (queue.TryDequeue(out int curId))
            {
                IrBasicBlock curBlock = function.BlocksById[curId];
                foreach (int predId in curBlock.PredecessorBlockIds)
                {
                    if (domTree.IsReachable(predId) && body.Add(predId))
                        queue.Enqueue(predId);
                }
            }

            // Identify a unique external preheader block if one exists (single outside predecessor
            // whose only outgoing edge targets headerId and is not a TRY/handler transition).
            int? preheaderId = null;
            int outsidePredCount = 0;
            IrBasicBlock headerBlock = function.BlocksById[headerId];
            if (!headerBlock.IsCatchHandlerEntry && !headerBlock.IsFinallyHandlerEntry)
            {
                foreach (int predId in headerBlock.PredecessorBlockIds)
                {
                    if (body.Contains(predId) || !domTree.IsReachable(predId))
                        continue;
                    outsidePredCount++;
                    preheaderId = predId;
                }

                if (outsidePredCount != 1 || preheaderId is not int candidatePre)
                {
                    preheaderId = null;
                }
                else
                {
                    IrBasicBlock preBlock = function.BlocksById[candidatePre];
                    if (preBlock.OutgoingEdges.Count != 1 ||
                        preBlock.OutgoingEdges[0].TargetBlockId != headerId ||
                        preBlock.OutgoingEdges[0].Kind is not (IrEdgeKind.FallThrough or IrEdgeKind.UnconditionalBranch) ||
                        IrOpStackEffect.IsTry(preBlock.Terminator.OpCode) ||
                        IrOpStackEffect.IsEndTry(preBlock.Terminator.OpCode))
                    {
                        preheaderId = null;
                    }
                }
            }

            loops.Add(new IrNaturalLoop(headerId, body, backSources, preheaderId));
            foreach (int bid in body)
                depthMap[bid] = depthMap.GetValueOrDefault(bid) + 1;
        }

        return new IrLoopInfo(loops, depthMap);
    }
}
