// Copyright (C) 2015-2026 The Neo Project.
//
// IrLoopInfo.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.IR;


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
