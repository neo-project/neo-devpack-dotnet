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

using Neo.Compiler.ControlFlow;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace Neo.Compiler.IR;

/// <summary>
/// LLVM <c>BranchFolder</c>-style identical-block deduplication and O(C * L) suffix-trie cross-jumping
/// tail merger over an <see cref="IrFunction"/> CFG. Merges duplicate non-entry blocks with matching
/// exact evaluation-stack depth and canonicalized PC-relative operands (ignoring stale pre-lowering
/// branch/call displacements), and factors shared multi-byte terminating suffixes into canonical tail blocks.
/// </summary>
internal static class IrTailMerger
{
    private const int MinSuffixMergeBytes = 5;

    private sealed class SuffixTrieNode
    {
        public readonly Dictionary<SuffixKey, SuffixTrieNode> Children = [];
        public readonly List<int> CandidateIndices = [];
        public int SuffixLength;
        public int SuffixBytes;
    }

    private readonly record struct SuffixKey(
        OpCode NormalizedOp,
        int PreDepth,
        string OperandKey,
        IrFunction? TargetFunction,
        int NonTargetBranchOffset,
        string? InteropMethodName,
        IrCallSignature? CallSignature);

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
        bool pass1Changed = false;

        // Pass 1: Identical-block deduplication (only blocks with matching exact entry evaluation-stack depth).
        Dictionary<string, int> canonicalByKey = new(StringComparer.Ordinal);
        Dictionary<IrFunction, int> targetFnIds = new(ReferenceEqualityComparer.Instance);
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

            int bytes = CountBlockBytes(b.Instructions);
            if (bytes < 2 && b.Instructions[^1].OpCode is not (OpCode.RET or OpCode.ABORT or OpCode.THROW))
                continue;

            string key = BuildBlockSignature(b, entryDepth, targetFnIds);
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
                    pass1Changed = true;
                }
                if (b.SecondaryTargetBlockId is int s && blockRedirect.TryGetValue(s, out int sCanon))
                {
                    b.SecondaryTargetBlockId = sCanon;
                    branchesSimplified++;
                    pass1Changed = true;
                }
            }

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
                    pass1Changed = true;
                }
            }
        }

        bool pass2Changed = false;
        if (pass1Changed)
        {
            blocks = PruneUnreachableBlocks(blocks, out int prunedBeforePass2);
            IrFunction intermediate = IrOptimizer.RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals);
            IrFunctionDataFlow refreshedFlow = intermediate.AnalyzeDataFlow();
            blocks = IrOptimizer.ToMutableBlocks(intermediate);
            pass2Changed = TryMergeCommonSuffixes(blocks, refreshedFlow, ref branchesSimplified, ref instructionsEliminated);
            if (!pass2Changed)
            {
                IrOptimizationReport p1Report = new(
                    UnreachableFunctionsRemoved: 0,
                    UnreachableBlocksRemoved: prunedBeforePass2,
                    BlocksCoalesced: 0,
                    BranchesSimplified: branchesSimplified,
                    InstructionsEliminated: instructionsEliminated,
                    RedundantConversionsRemoved: 0,
                    DeadLocalStoresRemoved: 0,
                    LocalSlotsCompacted: 0,
                    InitSlotsEliminated: 0);
                return (intermediate, p1Report);
            }

            blocks = PruneUnreachableBlocks(blocks, out int prunedAfterPass2);
            IrOptimizationReport bothReport = new(
                UnreachableFunctionsRemoved: 0,
                UnreachableBlocksRemoved: prunedBeforePass2 + prunedAfterPass2,
                BlocksCoalesced: 0,
                BranchesSimplified: branchesSimplified,
                InstructionsEliminated: instructionsEliminated,
                RedundantConversionsRemoved: 0,
                DeadLocalStoresRemoved: 0,
                LocalSlotsCompacted: 0,
                InitSlotsEliminated: 0);
            return (IrOptimizer.RebuildFunction(intermediate, blocks, intermediate.HasInitSlot, intermediate.LocalSlotCount, intermediate.Locals), bothReport);
        }

        pass2Changed = TryMergeCommonSuffixes(blocks, flow, ref branchesSimplified, ref instructionsEliminated);
        if (!pass2Changed)
            return (function, default);

        blocks = PruneUnreachableBlocks(blocks, out int unreachableRemoved);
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

    private static List<IrOptimizer.MutableBlock> PruneUnreachableBlocks(List<IrOptimizer.MutableBlock> blocks, out int unreachableRemoved)
    {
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

        unreachableRemoved = blocks.Count - reachable.Count;
        return unreachableRemoved > 0 ? blocks.Where(b => reachable.Contains(b.Id)).ToList() : blocks;
    }

    private static bool TryMergeCommonSuffixes(
        List<IrOptimizer.MutableBlock> blocks,
        IrFunctionDataFlow flow,
        ref int branchesSimplified,
        ref int instructionsEliminated)
    {
        // Collect candidate terminating blocks with precomputed per-instruction stack depths in O(C * L).
        List<(IrOptimizer.MutableBlock Block, int[] PreDepths)> candidates = [];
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
            if (!TryComputePreDepths(b.Instructions, entryDepth, out int[]? preDepths))
                continue;

            candidates.Add((b, preDepths!));
        }

        if (candidates.Count < 2)
            return false;

        // Build a reversed suffix trie keyed by (canonicalized instruction, pre-instruction stack depth).
        // Stop at index 1 so every merged block retains at least 1 prefix instruction (Pass 1 handles full blocks).
        SuffixTrieNode root = new();
        List<SuffixTrieNode> allNodes = [];
        for (int cIdx = 0; cIdx < candidates.Count; cIdx++)
        {
            var (block, preDepths) = candidates[cIdx];
            var insList = block.Instructions;
            SuffixTrieNode cur = root;
            int suffixLen = 0;
            int suffixBytes = 0;

            for (int pos = insList.Count - 1; pos >= 1; pos--)
            {
                IrInstruction ins = insList[pos];
                SuffixKey key = BuildSuffixKey(ins, preDepths[pos]);
                suffixLen++;
                suffixBytes += EstimateInstructionBytes(ins);

                if (!cur.Children.TryGetValue(key, out SuffixTrieNode? next))
                {
                    next = new SuffixTrieNode { SuffixLength = suffixLen, SuffixBytes = suffixBytes };
                    cur.Children[key] = next;
                    allNodes.Add(next);
                }

                next.CandidateIndices.Add(cIdx);
                cur = next;
            }
        }

        // Rank profitable suffix groups by net byte savings and greedily merge member-disjoint groups.
        List<(SuffixTrieNode Node, int Savings)> profitable = [];
        foreach (SuffixTrieNode node in allNodes)
        {
            if (node.CandidateIndices.Count < 2 || node.SuffixBytes < MinSuffixMergeBytes)
                continue;
            int savings = (node.CandidateIndices.Count - 1) * node.SuffixBytes - 2 * node.CandidateIndices.Count;
            if (savings > 0)
                profitable.Add((node, savings));
        }

        if (profitable.Count == 0)
            return false;

        profitable.Sort(static (a, b) =>
        {
            int c = b.Savings.CompareTo(a.Savings);
            return c != 0 ? c : b.Node.SuffixLength.CompareTo(a.Node.SuffixLength);
        });

        HashSet<int> usedCandidates = [];
        int nextBlockId = blocks.Max(static b => b.Id) + 1;
        bool mergedAny = false;

        foreach (var (node, _) in profitable)
        {
            List<int> activeMembers = [];
            foreach (int cIdx in node.CandidateIndices)
            {
                if (!usedCandidates.Contains(cIdx))
                    activeMembers.Add(cIdx);
            }

            if (activeMembers.Count < 2)
                continue;

            int actualSavings = (activeMembers.Count - 1) * node.SuffixBytes - 2 * activeMembers.Count;
            if (actualSavings <= 0)
                continue;

            foreach (int cIdx in activeMembers)
                usedCandidates.Add(cIdx);

            int suffixLen = node.SuffixLength;
            IrOptimizer.MutableBlock exemplar = candidates[activeMembers[0]].Block;
            List<IrInstruction> suffixInstructions = exemplar.Instructions
                .GetRange(exemplar.Instructions.Count - suffixLen, suffixLen)
                .Select(static ins => ins.CloneWith())
                .ToList();

            IrOptimizer.MutableBlock tailBlock = new()
            {
                Id = nextBlockId++,
                Instructions = suffixInstructions,
            };
            blocks.Add(tailBlock);

            foreach (int cIdx in activeMembers)
            {
                IrOptimizer.MutableBlock member = candidates[cIdx].Block;
                int cutIndex = member.Instructions.Count - suffixLen;
                IrInstruction anchor = member.Instructions[cutIndex];
                member.Instructions.RemoveRange(cutIndex, suffixLen);
                member.Instructions.Add(new IrInstruction(0, anchor.Offset, OpCode.JMP_L, branchTargetOffset: 0)
                {
                    SourceLocation = anchor.SourceLocation,
                });
                member.PrimaryTargetBlockId = tailBlock.Id;
                member.SecondaryTargetBlockId = null;
                member.FallThroughBlockId = null;
                instructionsEliminated += suffixLen - 1;
                branchesSimplified++;
            }

            mergedAny = true;
        }

        return mergedAny;
    }

    private static SuffixKey BuildSuffixKey(IrInstruction ins, int preDepth)
    {
        OpCode normOp = NormalizeBranchOrCallOp(ins.OpCode);
        bool pcRel = HasPcRelativeOperand(normOp);
        string operandKey = (!pcRel || (ins.TargetFunction is null && ins.BranchTargetOffset is null)) && !ins.Operand.IsEmpty
            ? $"{ins.Offset}:{Convert.ToHexString(ins.Operand.Span)}"
            : string.Empty;
        if (!pcRel && !ins.Operand.IsEmpty)
            operandKey = Convert.ToHexString(ins.Operand.Span);
        int nonTargetOffset = pcRel && ins.TargetFunction is null && normOp is OpCode.CALL_L or OpCode.PUSHA
            ? (ins.BranchTargetOffset ?? -1)
            : -1;
        return new SuffixKey(normOp, preDepth, operandKey, ins.TargetFunction, nonTargetOffset, ins.InteropMethodName, ins.CallSignature);
    }

    private static OpCode NormalizeBranchOrCallOp(OpCode op)
        => OpCodeTypes.shortInstructions.Contains(op) ? OpCodeTypes.ToLongVersion(op) : op;

    private static bool HasPcRelativeOperand(OpCode normalizedOp) => normalizedOp is
        OpCode.PUSHA or OpCode.CALL_L or OpCode.JMP_L or
        OpCode.ENDTRY_L or OpCode.TRY_L ||
        OpCodeTypes.conditionalJump_L.Contains(normalizedOp);

    private static bool ContainsUnsafeMergeOp(List<IrInstruction> instructions)
    {
        foreach (IrInstruction ins in instructions)
        {
            if (ins.OpCode is OpCode.INITSLOT or OpCode.INITSSLOT or OpCode.DEPTH or OpCode.CLEAR or OpCode.ENDFINALLY)
                return true;
        }
        return false;
    }

    private static int EstimateInstructionBytes(IrInstruction ins)
    {
        OpCode normOp = NormalizeBranchOrCallOp(ins.OpCode);
        if (normOp == OpCode.PUSHA)
            return 5;
        if (normOp == OpCode.CALL_L || normOp == OpCode.JMP_L || OpCodeTypes.conditionalJump_L.Contains(normOp))
            return 2;
        return 1 + ins.Operand.Length;
    }

    private static int CountBlockBytes(List<IrInstruction> instructions)
    {
        int total = 0;
        foreach (IrInstruction ins in instructions)
            total += EstimateInstructionBytes(ins);
        return total;
    }

    private static bool TryComputePreDepths(List<IrInstruction> instructions, int entryDepth, out int[]? preDepths)
    {
        preDepths = new int[instructions.Count];
        int depth = entryDepth;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (depth < 0)
            {
                preDepths = null;
                return false;
            }
            preDepths[i] = depth;

            IrInstruction ins = instructions[i];
            if (ins.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLT or OpCode.SYSCALL or OpCode.CALLA)
            {
                if (ins.CallSignature is not { } sig)
                {
                    preDepths = null;
                    return false;
                }
                int pops = ins.OpCode == OpCode.CALLA ? 1 + sig.ArgumentCount : sig.ArgumentCount;
                depth = depth - pops + (sig.ReturnsValue ? 1 : 0);
                continue;
            }
            if (!IrOpStackEffect.TryGetStaticEffect(ins.OpCode, out IrStackEffect eff) || eff.IsDynamic || eff.ClearsStack)
            {
                preDepths = null;
                return false;
            }
            depth += eff.NetDelta;
        }
        return true;
    }

    private static string BuildBlockSignature(
        IrOptimizer.MutableBlock block,
        int entryDepth,
        Dictionary<IrFunction, int> targetFnIds)
    {
        StringBuilder sb = new();
        sb.Append("D=").Append(entryDepth).Append('|');
        foreach (IrInstruction ins in block.Instructions)
        {
            OpCode normOp = NormalizeBranchOrCallOp(ins.OpCode);
            bool pcRel = HasPcRelativeOperand(normOp);
            sb.Append((byte)normOp).Append(':');
            if (!pcRel && !ins.Operand.IsEmpty)
                sb.Append(Convert.ToHexString(ins.Operand.Span));
            if (ins.TargetFunction is not null)
            {
                if (!targetFnIds.TryGetValue(ins.TargetFunction, out int fnId))
                {
                    fnId = targetFnIds.Count;
                    targetFnIds[ins.TargetFunction] = fnId;
                }
                sb.Append('@').Append(fnId);
            }
            else if (pcRel && normOp is OpCode.CALL_L or OpCode.PUSHA)
            {
                if (ins.BranchTargetOffset is int off)
                    sb.Append('@').Append(off);
                else
                    sb.Append('@').Append(ins.Offset).Append(':').Append(Convert.ToHexString(ins.Operand.Span));
            }
            if (ins.InteropMethodName is not null)
                sb.Append('#').Append(ins.InteropMethodName);
            if (ins.CallSignature is { } sig)
                sb.Append('(').Append(sig.ArgumentCount).Append(',').Append(sig.ReturnsValue ? '1' : '0').Append(')');
            sb.Append(';');
        }
        sb.Append("|P=").Append(block.PrimaryTargetBlockId?.ToString() ?? "-");
        sb.Append("|S=").Append(block.SecondaryTargetBlockId?.ToString() ?? "-");
        sb.Append("|F=").Append(block.FallThroughBlockId?.ToString() ?? "-");
        return sb.ToString();
    }
}
