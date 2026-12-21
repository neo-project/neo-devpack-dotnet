// Copyright (C) 2015-2026 The Neo Project.
//
// IrControlFlowSimplifier.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Control-flow simplification pass: constant and interval branch folding, interprocedural
/// <c>NoReturn</c> dead-tail pruning, jump threading, adjacent-return collapse, and block coalescing.
/// </summary>
internal static class IrControlFlowSimplifier
{
    public static (IrFunction Function, IrOptimizationReport Report) SimplifyControlFlow(
        IrFunction function,
        Func<IrFunction, IrFunctionDataFlow> getFlow,
        HashSet<IrFunction>? noReturnFunctions)
    {
        List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(function);
        Dictionary<int, IrOptimizer.MutableBlock> byId = blocks.ToDictionary(static b => b.Id);

        int branchesSimplified = 0;
        int instructionsEliminated = 0;
        IrFunctionDataFlow? flow = null;

        // 0. Prune unreachable sequential instructions after direct calls to interprocedurally proven NoReturn helpers.
        if (noReturnFunctions is { Count: > 0 })
        {
            foreach (IrOptimizer.MutableBlock block in blocks)
            {
                for (int i = 0; i < block.Instructions.Count; i++)
                {
                    IrInstruction ins = block.Instructions[i];
                    if (!IrOpStackEffect.IsDirectCall(ins.OpCode) ||
                        ins.TargetFunction is not { } callee ||
                        !noReturnFunctions.Contains(callee))
                    {
                        continue;
                    }

                    int tailCount = block.Instructions.Count - 1 - i;
                    bool hasOutgoing = block.PrimaryTargetBlockId is not null ||
                        block.SecondaryTargetBlockId is not null ||
                        block.FallThroughBlockId is not null;
                    bool alreadyTerminated = tailCount == 1 && !hasOutgoing &&
                        block.Instructions[^1].OpCode is OpCode.ABORT or OpCode.RET or OpCode.THROW;

                    if (alreadyTerminated)
                        break;

                    if (tailCount > 0)
                        block.Instructions.RemoveRange(i + 1, tailCount);
                    block.Instructions.Add(new IrInstruction(0, ins.Offset, OpCode.ABORT) { SourceLocation = ins.SourceLocation });
                    block.PrimaryTargetBlockId = null;
                    block.SecondaryTargetBlockId = null;
                    block.FallThroughBlockId = null;
                    if (tailCount > 1)
                        instructionsEliminated += tailCount - 1;
                    branchesSimplified++;
                    break;
                }
            }
        }

        // 1. Fold constant conditional branches (literal, Stack-SSA, or interval range) & identical-target branches.
        foreach (IrOptimizer.MutableBlock block in blocks)
        {
            if (block.Instructions.Count == 0)
                continue;

            IrInstruction term = block.Instructions[^1];
            OpCode op = term.OpCode;

            if (IrOpStackEffect.IsSinglePredicateBranch(op) &&
                block.PrimaryTargetBlockId is int takenId &&
                block.FallThroughBlockId is int fallId)
            {
                if (block.Instructions.Count >= 2 && TryGetConstantBoolean(block.Instructions[^2], out bool constTruth))
                {
                    bool takeJump = (op is OpCode.JMPIF or OpCode.JMPIF_L) ? constTruth : !constTruth;
                    int chosenTarget = takeJump ? takenId : fallId;
                    IrInstruction removedConst = block.Instructions[^2];
                    block.Instructions.RemoveRange(block.Instructions.Count - 2, 2);
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0)
                    {
                        SourceLocation = term.SourceLocation ?? removedConst.SourceLocation,
                    });
                    block.PrimaryTargetBlockId = chosenTarget;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    instructionsEliminated++;
                    continue;
                }

                flow ??= getFlow(function);
                var consumed = flow.GetConsumedValues(term);
                if (consumed is [var condVal] && condVal.TryGetTruthiness(out bool flowTruth))
                {
                    bool takeJump = (op is OpCode.JMPIF or OpCode.JMPIF_L) ? flowTruth : !flowTruth;
                    int chosenTarget = takeJump ? takenId : fallId;
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = chosenTarget;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }

                if (takenId == fallId && consumed is [{ Kind: var condKind }] && IrOptimizer.IsNonFaultingBooleanKind(condKind))
                {
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = takenId;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }
            }
            else if (IrOpStackEffect.IsRelationalBranch(op) &&
                block.PrimaryTargetBlockId is int relTaken &&
                block.FallThroughBlockId is int relFall)
            {
                flow ??= getFlow(function);
                var consumed = flow.GetConsumedValues(term);
                if (consumed is [{ Kind: var leftRelKind, EffectiveIntRange: { } leftRange }, { Kind: var rightRelKind, EffectiveIntRange: { } rightRange }] &&
                    IrOptimizer.IsNonFaultingIntegerKind(leftRelKind) && IrOptimizer.IsNonFaultingIntegerKind(rightRelKind) &&
                    IrDataFlow.TryEvaluateRelationalComparison(op, leftRange, rightRange) is bool taken)
                {
                    int chosenTarget = taken ? relTaken : relFall;
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.DROP));
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = chosenTarget;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }

                if (relTaken == relFall &&
                    consumed is [{ Kind: var leftKind }, { Kind: var rightKind }] &&
                    IrOptimizer.IsNonFaultingIntegerKind(leftKind) && IrOptimizer.IsNonFaultingIntegerKind(rightKind))
                {
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.DROP));
                    block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                    block.PrimaryTargetBlockId = relTaken;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                    continue;
                }
            }
        }

        // 2. Jump threading through single-JMP trampoline blocks (excluding catch/finally entries).
        int ResolveThreadedTarget(int targetId)
        {
            int cur = targetId;
            HashSet<int> visited = [cur];
            for (int hop = 0; hop < 8; hop++)
            {
                if (!byId.TryGetValue(cur, out IrOptimizer.MutableBlock? candidate))
                    break;
                if (candidate.IsCatchEntry || candidate.IsFinallyEntry)
                    break;

                IrInstruction[] nonNop = candidate.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
                if (nonNop.Length == 1 &&
                    IrOpStackEffect.IsUnconditionalBranch(nonNop[0].OpCode) &&
                    nonNop[0].TargetFunction is null &&
                    candidate.PrimaryTargetBlockId is int nextId &&
                    visited.Add(nextId))
                {
                    cur = nextId;
                }
                else
                {
                    break;
                }
            }
            return cur;
        }

        foreach (IrOptimizer.MutableBlock block in blocks)
        {
            IrInstruction term = block.Instructions[^1];
            if ((IrOpStackEffect.IsUnconditionalBranch(term.OpCode) ||
                 IrOpStackEffect.IsConditionalBranch(term.OpCode) ||
                 IrOpStackEffect.IsEndTry(term.OpCode)) &&
                term.TargetFunction is null &&
                block.PrimaryTargetBlockId is int primaryId)
            {
                int threaded = ResolveThreadedTarget(primaryId);
                if (threaded != primaryId)
                {
                    block.PrimaryTargetBlockId = threaded;
                    branchesSimplified++;
                }
            }
        }

        // 3. Prune unreachable blocks from entry (traversing normal, branch, catch, finally, and endtry resume edges).
        HashSet<int> reachableIds = [];
        Queue<int> queue = new();
        reachableIds.Add(blocks[0].Id);
        queue.Enqueue(blocks[0].Id);

        while (queue.TryDequeue(out int bid))
        {
            if (!byId.TryGetValue(bid, out IrOptimizer.MutableBlock? b))
                continue;

            void Enqueue(int? target)
            {
                if (target is int tid && byId.ContainsKey(tid) && reachableIds.Add(tid))
                    queue.Enqueue(tid);
            }

            Enqueue(b.PrimaryTargetBlockId);
            Enqueue(b.SecondaryTargetBlockId);
            Enqueue(b.FallThroughBlockId);
        }

        int unreachableBlocksRemoved = blocks.Count - reachableIds.Count;
        if (unreachableBlocksRemoved > 0)
        {
            blocks = blocks.Where(b => reachableIds.Contains(b.Id)).ToList();
        }

        // 4. Strip redundant unconditional jumps to the immediately adjacent block (before JMP-to-RET folding
        // so jumping to an immediately following RET block falls through cleanly instead of duplicating RET).
        for (int i = 0; i + 1 < blocks.Count; i++)
        {
            IrOptimizer.MutableBlock cur = blocks[i];
            IrOptimizer.MutableBlock next = blocks[i + 1];
            IrInstruction term = cur.Instructions[^1];
            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is null &&
                cur.PrimaryTargetBlockId == next.Id &&
                cur.Instructions.Count > 1)
            {
                cur.Instructions.RemoveAt(cur.Instructions.Count - 1);
                cur.PrimaryTargetBlockId = null;
                cur.FallThroughBlockId = next.Id;
                branchesSimplified++;
                instructionsEliminated++;
            }
        }

        // 4b. Replace remaining non-adjacent unconditional JMPs to single-RET blocks with RET directly.
        foreach (IrOptimizer.MutableBlock block in blocks)
        {
            IrInstruction term = block.Instructions[^1];
            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is null &&
                block.PrimaryTargetBlockId is int targetId &&
                byId.TryGetValue(targetId, out IrOptimizer.MutableBlock? targetBlock) &&
                !targetBlock.IsCatchEntry && !targetBlock.IsFinallyEntry)
            {
                IrInstruction[] nonNop = targetBlock.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
                if (nonNop.Length == 1 && nonNop[0].OpCode == OpCode.RET)
                {
                    block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.RET)
                    {
                        SourceLocation = term.SourceLocation ?? nonNop[0].SourceLocation,
                    };
                    block.PrimaryTargetBlockId = null;
                    block.FallThroughBlockId = null;
                    branchesSimplified++;
                }
            }
        }

        // 4c. Collapse adjacent duplicate RET when a block ends in RET right before a single-RET block (no TRY scopes).
        bool functionHasTry = blocks.Any(static b => b.Instructions.Any(static i => IrOpStackEffect.IsTry(i.OpCode)));
        if (!functionHasTry)
        {
            for (int i = 0; i + 1 < blocks.Count; i++)
            {
                IrOptimizer.MutableBlock cur = blocks[i];
                IrOptimizer.MutableBlock next = blocks[i + 1];
                if (cur.Instructions.Count <= 1 ||
                    cur.Instructions[^1].OpCode != OpCode.RET ||
                    IrOpStackEffect.SplitsBasicBlockAfter(cur.Instructions[^2].OpCode) ||
                    next.IsCatchEntry || next.IsFinallyEntry)
                {
                    continue;
                }

                IrInstruction[] nextNonNop = next.Instructions.Where(static ins => ins.OpCode != OpCode.NOP).ToArray();
                if (nextNonNop.Length == 1 && nextNonNop[0].OpCode == OpCode.RET)
                {
                    cur.Instructions.RemoveAt(cur.Instructions.Count - 1);
                    cur.PrimaryTargetBlockId = null;
                    cur.FallThroughBlockId = next.Id;
                    instructionsEliminated++;
                }
            }
        }

        // 5. Coalesce linear single-predecessor block chains (preserving handler entries and RestoreMethodStackDepth loops).
        Dictionary<int, int> predCounts = blocks.ToDictionary(static b => b.Id, static _ => 0);
        foreach (IrOptimizer.MutableBlock b in blocks)
        {
            HashSet<int> distinctTargets = [];
            if (b.PrimaryTargetBlockId is int t1 && predCounts.ContainsKey(t1)) distinctTargets.Add(t1);
            if (b.SecondaryTargetBlockId is int t2 && predCounts.ContainsKey(t2)) distinctTargets.Add(t2);
            if (b.FallThroughBlockId is int t3 && predCounts.ContainsKey(t3)) distinctTargets.Add(t3);
            foreach (int t in distinctTargets)
                predCounts[t]++;
        }

        int blocksCoalesced = 0;
        int idx = 0;
        while (idx + 1 < blocks.Count)
        {
            IrOptimizer.MutableBlock cur = blocks[idx];
            IrOptimizer.MutableBlock next = blocks[idx + 1];

            IrInstruction curTerm = cur.Instructions[^1];
            bool singleEdgeToNext =
                cur.SecondaryTargetBlockId is null &&
                !IrOpStackEffect.IsTry(curTerm.OpCode) &&
                !IrOpStackEffect.IsEndTry(curTerm.OpCode) &&
                !IrOpStackEffect.IsConditionalBranch(curTerm.OpCode) &&
                curTerm.TargetFunction is null &&
                ((cur.PrimaryTargetBlockId is null && cur.FallThroughBlockId == next.Id) ||
                 (IrOpStackEffect.IsUnconditionalBranch(curTerm.OpCode) && cur.PrimaryTargetBlockId == next.Id && cur.FallThroughBlockId is null));

            if (singleEdgeToNext &&
                predCounts.TryGetValue(next.Id, out int preds) && preds == 1 &&
                !next.IsCatchEntry && !next.IsFinallyEntry &&
                !LooksLikeDepthRestoreHeader(next))
            {
                if (IrOpStackEffect.IsUnconditionalBranch(curTerm.OpCode))
                {
                    cur.Instructions.RemoveAt(cur.Instructions.Count - 1);
                    instructionsEliminated++;
                }

                foreach (IrInstruction nextIns in next.Instructions)
                {
                    if (nextIns.OpCode == OpCode.NOP && cur.Instructions.Count > 0)
                    {
                        instructionsEliminated++;
                        continue;
                    }
                    cur.Instructions.Add(nextIns);
                }

                if (cur.Instructions.Count == 0)
                    cur.Instructions.Add(new IrInstruction(0, 0, OpCode.NOP));

                cur.PrimaryTargetBlockId = next.PrimaryTargetBlockId;
                cur.SecondaryTargetBlockId = next.SecondaryTargetBlockId;
                cur.FallThroughBlockId = next.FallThroughBlockId;

                blocks.RemoveAt(idx + 1);
                blocksCoalesced++;
                continue;
            }

            idx++;
        }

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: unreachableBlocksRemoved,
            BlocksCoalesced: blocksCoalesced,
            BranchesSimplified: branchesSimplified,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        if (!report.HasChanges)
            return (function, default);

        return (IrOptimizer.RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    private static bool TryGetConstantBoolean(IrInstruction instruction, out bool value)
    {
        if (instruction.OpCode == OpCode.PUSHT)
        {
            value = true;
            return true;
        }
        if (instruction.OpCode is OpCode.PUSHF or OpCode.PUSHNULL)
        {
            value = false;
            return true;
        }
        if (IrOpStackEffect.TryDecodePushInteger(instruction.OpCode, instruction.Operand.Span, out BigInteger intVal))
        {
            value = intVal != BigInteger.Zero;
            return true;
        }
        value = false;
        return false;
    }

    private static bool LooksLikeDepthRestoreHeader(IrOptimizer.MutableBlock block)
    {
        IrInstruction[] nonNop = block.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        return nonNop.Length == 3 &&
               nonNop[0].OpCode == OpCode.DEPTH &&
               nonNop[2].OpCode is OpCode.JMPLE or OpCode.JMPLE_L;
    }

}
