// Copyright (C) 2015-2026 The Neo Project.
//
// IrTailMerger.cs file belongs to the neo project and is free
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
using System.Text;

namespace Neo.Compiler.IR;

/// <summary>
/// LLVM <c>BranchFolder</c>-style identical-block deduplication and cross-jumping tail merger over an
/// <see cref="IrFunction"/> CFG. Merges duplicate non-entry blocks that execute identical instructions
/// and transfer to the exact same successors (e.g. duplicate throw/abort/return arms in switches),
/// and factors shared multi-byte terminating suffixes into canonical tail blocks.
/// </summary>
internal static class IrTailMerger
{
    public static (IrFunction Function, IrOptimizationReport Report) Merge(IrFunction function, IrFunctionDataFlow flow)
    {
        if (function.BasicBlocks.Count < 3)
            return (function, default);

        // Skip functions with TRY/ENDTRY scopes so tail merging can never merge blocks with
        // different active exception-handler stacks.
        foreach (IrBasicBlock b in function.BasicBlocks)
        {
            foreach (IrInstruction ins in b.Instructions)
            {
                if (IrOpStackEffect.IsTry(ins.OpCode) || IrOpStackEffect.IsEndTry(ins.OpCode))
                    return (function, default);
            }
        }

        List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(function);
        int branchesSimplified = 0;
        int instructionsEliminated = 0;
        bool changed = false;

        // Pass 1: Identical-block deduplication (only blocks with matching exact entry evaluation-stack depth).
        Dictionary<string, int> canonicalByKey = new(StringComparer.Ordinal);
        Dictionary<int, int> blockRedirect = [];

        for (int i = 1; i < blocks.Count; i++)
        {
            IrOptimizer.MutableBlock b = blocks[i];
            if (b.IsCatchEntry || b.IsFinallyEntry || b.Instructions.Count == 0)
                continue;
            if (ContainsUnsafeMergeOp(b.Instructions))
                continue;
            if (flow.GetBlockEntryStackDepth(b.Id) is not int entryDepth)
                continue;

            // Only deduplicate blocks whose byte size exceeds a branch (or that end in RET/THROW/ABORT/JMP)
            // so redirecting existing jump targets never introduces extra jumps.
            int bytes = CountBlockBytes(b.Instructions);
            if (bytes < 2 && b.Instructions[^1].OpCode is not (OpCode.RET or OpCode.ABORT or OpCode.THROW))
                continue;

            string key = BuildBlockSignature(b, entryDepth);
            if (canonicalByKey.TryGetValue(key, out int canonicalId))
            {
                blockRedirect[b.Id] = canonicalId;
            }
            else
            {
                canonicalByKey[key] = b.Id;
            }
        }

        if (blockRedirect.Count > 0)
        {
            // Only redirect explicit jump edges (ConditionalTrue / UnconditionalBranch) OR fallthrough
            // edges where the predecessor can turn into an unconditional jump ONLY if it saves bytes;
            // specifically, redirecting explicit jump targets costs 0 extra bytes!
            HashSet<int> fallthroughTargets = [];
            foreach (IrOptimizer.MutableBlock b in blocks)
            {
                if (b.FallThroughBlockId is int ft)
                    fallthroughTargets.Add(ft);
            }

            foreach (IrOptimizer.MutableBlock b in blocks)
            {
                if (b.PrimaryTargetBlockId is int p && blockRedirect.TryGetValue(p, out int pCanon))
                {
                    b.PrimaryTargetBlockId = pCanon;
                    branchesSimplified++;
                    changed = true;
                }
                if (b.SecondaryTargetBlockId is int s && blockRedirect.TryGetValue(s, out int sCanon))
                {
                    b.SecondaryTargetBlockId = sCanon;
                    branchesSimplified++;
                    changed = true;
                }
            }

            // If a duplicate block had NO fallthrough predecessor (all its predecessors were explicit branches
            // just redirected above), it is now unreachable and will be pruned below. If it had a fallthrough
            // predecessor and >= 4 bytes, turn that duplicate block into a 2-byte JMP to canonical!
            foreach (var (dupId, canonId) in blockRedirect)
            {
                if (!fallthroughTargets.Contains(dupId))
                    continue;

                IrOptimizer.MutableBlock? dupBlock = blocks.FirstOrDefault(b => b.Id == dupId);
                if (dupBlock is null)
                    continue;

                int dupBytes = CountBlockBytes(dupBlock.Instructions);
                if (dupBytes >= 4)
                {
                    int removedIns = Math.Max(0, dupBlock.Instructions.Count - 1);
                    IrInstruction first = dupBlock.Instructions[0];
                    dupBlock.Instructions =
                    [
                        new IrInstruction(0, first.Offset, OpCode.JMP_L, branchTargetOffset: 0) { SourceLocation = first.SourceLocation },
                    ];
                    dupBlock.PrimaryTargetBlockId = canonId;
                    dupBlock.SecondaryTargetBlockId = null;
                    dupBlock.FallThroughBlockId = null;
                    instructionsEliminated += removedIns;
                    branchesSimplified++;
                    changed = true;
                }
            }
        }

        // Pass 2: Suffix tail merging (cross-jumping) for blocks ending in identical terminating sequences
        // (RET / THROW / ABORT / ABORTMSG) sharing a >= 5-byte common suffix at identical cut-point stack depth.
        if (!changed)
        {
            changed = TryMergeCommonTerminatingSuffixes(blocks, flow, ref branchesSimplified, ref instructionsEliminated);
        }

        if (!changed)
            return (function, default);

        // Prune any newly unreachable blocks before rebuilding.
        Dictionary<int, IrOptimizer.MutableBlock> byId = blocks.ToDictionary(static b => b.Id);
        HashSet<int> reachable = [blocks[0].Id];
        Queue<int> queue = new();
        queue.Enqueue(blocks[0].Id);
        while (queue.TryDequeue(out int bid))
        {
            if (!byId.TryGetValue(bid, out var b))
                continue;
            void Enq(int? t) { if (t is int tid && byId.ContainsKey(tid) && reachable.Add(tid)) queue.Enqueue(tid); }
            Enq(b.PrimaryTargetBlockId);
            Enq(b.SecondaryTargetBlockId);
            Enq(b.FallThroughBlockId);
        }

        int unreachableRemoved = blocks.Count - reachable.Count;
        if (unreachableRemoved > 0)
            blocks = blocks.Where(b => reachable.Contains(b.Id)).ToList();

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: unreachableRemoved,
            BlocksCoalesced: 0,
            BranchesSimplified: branchesSimplified,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        return (IrOptimizer.RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    private static bool TryMergeCommonTerminatingSuffixes(
        List<IrOptimizer.MutableBlock> blocks,
        IrFunctionDataFlow flow,
        ref int branchesSimplified,
        ref int instructionsEliminated)
    {
        // Group terminating blocks (RET / THROW / ABORT / ABORTMSG) with known entry stack depth.
        List<(IrOptimizer.MutableBlock Block, int EntryDepth)> candidates = [];
        for (int i = 1; i < blocks.Count; i++)
        {
            IrOptimizer.MutableBlock b = blocks[i];
            if (b.IsCatchEntry || b.IsFinallyEntry || b.Instructions.Count < 2)
                continue;
            OpCode termOp = b.Instructions[^1].OpCode;
            if (termOp is not (OpCode.RET or OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG))
                continue;
            if (ContainsUnsafeMergeOp(b.Instructions))
                continue;
            if (flow.GetBlockEntryStackDepth(b.Id) is not int entryDepth)
                continue;
            candidates.Add((b, entryDepth));
        }

        if (candidates.Count < 2)
            return false;

        // Find the best pair/group of terminating blocks sharing a common suffix >= 5 bytes
        // with identical evaluation-stack depth at the suffix split point.
        int bestSavings = 0;
        List<IrOptimizer.MutableBlock>? bestGroup = null;
        int bestSuffixLen = 0;

        for (int i = 0; i < candidates.Count; i++)
        {
            for (int j = i + 1; j < candidates.Count; j++)
            {
                int commonLen = CommonSuffixLength(candidates[i].Block.Instructions, candidates[j].Block.Instructions);
                if (commonLen < 2)
                    continue;

                int suffixBytes = CountSuffixBytes(candidates[i].Block.Instructions, commonLen);
                if (suffixBytes < 5)
                    continue;

                if (!TryComputeCutStackDepth(candidates[i].Block.Instructions, candidates[i].EntryDepth, candidates[i].Block.Instructions.Count - commonLen, out int cutDepthI) ||
                    !TryComputeCutStackDepth(candidates[j].Block.Instructions, candidates[j].EntryDepth, candidates[j].Block.Instructions.Count - commonLen, out int cutDepthJ) ||
                    cutDepthI != cutDepthJ)
                {
                    continue;
                }

                // Collect all candidates sharing this exact suffix of length `commonLen` at `cutDepthI`.
                List<IrOptimizer.MutableBlock> group = [candidates[i].Block, candidates[j].Block];
                for (int k = j + 1; k < candidates.Count; k++)
                {
                    if (CommonSuffixLength(candidates[i].Block.Instructions, candidates[k].Block.Instructions) >= commonLen &&
                        TryComputeCutStackDepth(candidates[k].Block.Instructions, candidates[k].EntryDepth, candidates[k].Block.Instructions.Count - commonLen, out int cutDepthK) &&
                        cutDepthK == cutDepthI)
                    {
                        group.Add(candidates[k].Block);
                    }
                }

                // If one block in the group IS purely the suffix, reuse it directly (0 extra block needed);
                // otherwise split a new tail block (costing 1 extra JMP of ~2 bytes for each of the N blocks).
                bool hasExactTailBlock = group.Any(b => b.Instructions.Count == commonLen);
                int jumpsAdded = hasExactTailBlock ? group.Count - 1 : group.Count;
                int bytesRemoved = (group.Count - 1) * suffixBytes;
                int netSavings = bytesRemoved - jumpsAdded * 2;
                if (netSavings > bestSavings)
                {
                    bestSavings = netSavings;
                    bestGroup = group;
                    bestSuffixLen = commonLen;
                }
            }
        }

        if (bestGroup is null || bestSavings < 3)
            return false;

        IrOptimizer.MutableBlock? tailBlock = bestGroup.FirstOrDefault(b => b.Instructions.Count == bestSuffixLen);
        if (tailBlock is null)
        {
            int nextId = blocks.Max(static b => b.Id) + 1;
            IrOptimizer.MutableBlock template = bestGroup[0];
            List<IrInstruction> suffixIns = template.Instructions
                .GetRange(template.Instructions.Count - bestSuffixLen, bestSuffixLen)
                .Select(static ins => ins.CloneWith())
                .ToList();
            tailBlock = new IrOptimizer.MutableBlock
            {
                Id = nextId,
                Instructions = suffixIns,
            };
            blocks.Add(tailBlock);
        }

        foreach (IrOptimizer.MutableBlock member in bestGroup)
        {
            if (ReferenceEquals(member, tailBlock))
                continue;

            int cutStart = member.Instructions.Count - bestSuffixLen;
            IrInstruction anchor = member.Instructions[cutStart];
            member.Instructions.RemoveRange(cutStart, bestSuffixLen);
            member.Instructions.Add(new IrInstruction(0, anchor.Offset, OpCode.JMP_L, branchTargetOffset: 0)
            {
                SourceLocation = anchor.SourceLocation,
            });
            member.PrimaryTargetBlockId = tailBlock.Id;
            member.SecondaryTargetBlockId = null;
            member.FallThroughBlockId = null;
            instructionsEliminated += bestSuffixLen - 1;
            branchesSimplified++;
        }

        return true;
    }

    private static int CommonSuffixLength(List<IrInstruction> a, List<IrInstruction> b)
    {
        int max = Math.Min(a.Count, b.Count);
        int matched = 0;
        while (matched < max && InstructionsStructurallyEqual(a[a.Count - 1 - matched], b[b.Count - 1 - matched]))
            matched++;
        return matched;
    }

    private static bool InstructionsStructurallyEqual(IrInstruction x, IrInstruction y)
    {
        if (x.OpCode != y.OpCode)
            return false;
        if (!x.Operand.Span.SequenceEqual(y.Operand.Span))
            return false;
        if (!ReferenceEquals(x.TargetFunction, y.TargetFunction))
            return false;
        if (!string.Equals(x.InteropMethodName, y.InteropMethodName, StringComparison.Ordinal))
            return false;
        if (x.CallSignature != y.CallSignature)
            return false;
        return true;
    }

    private static bool ContainsUnsafeMergeOp(List<IrInstruction> instructions)
    {
        foreach (IrInstruction ins in instructions)
        {
            if (ins.OpCode is OpCode.INITSLOT or OpCode.INITSSLOT or OpCode.DEPTH or OpCode.CLEAR or OpCode.ENDFINALLY)
                return true;
        }
        return false;
    }

    private static int CountBlockBytes(List<IrInstruction> instructions)
    {
        int total = 0;
        foreach (IrInstruction ins in instructions)
            total += 1 + ins.Operand.Length;
        return total;
    }

    private static int CountSuffixBytes(List<IrInstruction> instructions, int count)
    {
        int total = 0;
        for (int i = instructions.Count - count; i < instructions.Count; i++)
            total += 1 + instructions[i].Operand.Length;
        return total;
    }

    private static bool TryComputeCutStackDepth(List<IrInstruction> instructions, int entryDepth, int prefixLength, out int cutDepth)
    {
        int depth = entryDepth;
        for (int i = 0; i < prefixLength; i++)
        {
            IrInstruction ins = instructions[i];
            if (ins.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLT or OpCode.SYSCALL or OpCode.CALLA)
            {
                if (ins.CallSignature is not { } sig)
                {
                    cutDepth = 0;
                    return false;
                }
                int pops = ins.OpCode == OpCode.CALLA ? 1 + sig.ArgumentCount : sig.ArgumentCount;
                depth = depth - pops + (sig.ReturnsValue ? 1 : 0);
                continue;
            }
            if (!IrOpStackEffect.TryGetStaticEffect(ins.OpCode, out IrStackEffect eff) || eff.IsDynamic || eff.ClearsStack)
            {
                cutDepth = 0;
                return false;
            }
            depth += eff.NetDelta;
        }
        cutDepth = depth;
        return depth >= 0;
    }

    private static string BuildBlockSignature(IrOptimizer.MutableBlock block, int entryDepth)
    {
        StringBuilder sb = new();
        sb.Append("D=").Append(entryDepth).Append('|');
        foreach (IrInstruction ins in block.Instructions)
        {
            sb.Append((byte)ins.OpCode).Append(':');
            if (!ins.Operand.IsEmpty)
                sb.Append(Convert.ToHexString(ins.Operand.Span));
            if (ins.TargetFunction is not null)
                sb.Append('@').Append(ins.TargetFunction.EntryOffset);
            if (ins.InteropMethodName is not null)
                sb.Append('#').Append(ins.InteropMethodName);
            sb.Append(';');
        }
        sb.Append("|P=").Append(block.PrimaryTargetBlockId?.ToString() ?? "-");
        sb.Append("|S=").Append(block.SecondaryTargetBlockId?.ToString() ?? "-");
        sb.Append("|F=").Append(block.FallThroughBlockId?.ToString() ?? "-");
        return sb.ToString();
    }
}
