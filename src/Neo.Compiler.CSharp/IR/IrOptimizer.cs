// Copyright (C) 2015-2026 The Neo Project.
//
// IrOptimizer.cs file belongs to the neo project and is free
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
/// Multi-pass optimizing transformer over <see cref="IrModule"/> and <see cref="IrFunction"/> CFGs.
/// Performs interprocedural dead-function elimination, Stack-SSA type-driven redundant conversion removal,
/// constant/algebraic peephole folding, CFG jump threading and block coalescing, and dead local-slot compaction.
/// </summary>
public static class IrOptimizer
{
    private sealed class MutableBlock
    {
        public int Id;
        public List<IrInstruction> Instructions = [];
        public int? PrimaryTargetBlockId;
        public int? SecondaryTargetBlockId;
        public int? FallThroughBlockId;
        public bool IsCatchEntry;
        public bool IsFinallyEntry;
    }

    public static (IrModule Module, IrOptimizationReport Report) Optimize(IrModule module, int maxIterations = 4)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (maxIterations < 1)
            maxIterations = 1;

        IrOptimizationReport totalReport = default;
        IReadOnlyList<IrFunction> workingFunctions = module.Functions;

        // Pass 1: Interprocedural unreachable function elimination (only when module defines root exports/initializers).
        bool hasExplicitRoots = workingFunctions.Any(static f => f.IsExported || f.Kind == IrFunctionKind.StaticInitializer);
        if (hasExplicitRoots)
        {
            IrCallGraph initialGraph = module.BuildCallGraph();
            if (initialGraph.UnreachableFunctions.Count > 0)
            {
                workingFunctions = initialGraph.ReachableFunctions;
                totalReport += new IrOptimizationReport(initialGraph.UnreachableFunctions.Count, 0, 0, 0, 0, 0, 0, 0, 0);
            }
        }

        Dictionary<IrFunction, IrFunction> functionRemap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> optimizedFunctions = new(workingFunctions.Count);
        bool anyFunctionRebuilt = false;

        foreach (IrFunction fn in workingFunctions)
        {
            (IrFunction optFn, IrOptimizationReport fnReport) = OptimizeFunctionCore(fn, maxIterations);
            optimizedFunctions.Add(optFn);
            functionRemap[fn] = optFn;
            if (!ReferenceEquals(optFn, fn))
                anyFunctionRebuilt = true;
            totalReport += fnReport;
        }

        // Clone unchanged functions before remapping cross-function TargetFunction links so the
        // input IrModule is never mutated in-place (preserving caller reuse and verifier rollback).
        if (anyFunctionRebuilt)
        {
            for (int i = 0; i < optimizedFunctions.Count; i++)
            {
                if (ReferenceEquals(optimizedFunctions[i], workingFunctions[i]))
                {
                    IrFunction cloned = CloneFunction(optimizedFunctions[i]);
                    optimizedFunctions[i] = cloned;
                    functionRemap[workingFunctions[i]] = cloned;
                }
            }

            foreach (IrFunction fn in optimizedFunctions)
            {
                foreach (IrBasicBlock block in fn.BasicBlocks)
                {
                    foreach (IrInstruction instruction in block.Instructions)
                    {
                        if (instruction.TargetFunction is { } oldTarget && functionRemap.TryGetValue(oldTarget, out IrFunction? newTarget))
                        {
                            instruction.TargetFunction = newTarget;
                        }
                    }
                }
            }
        }

        IrModule currentModule = new(
            module.ContractName,
            module.StaticSlotCount,
            optimizedFunctions,
            module.StaticFields,
            module.MethodTokens);

        // Final interprocedural sweep in case constant branch folding eliminated the last call to a private helper.
        if (hasExplicitRoots)
        {
            IrCallGraph postGraph = currentModule.BuildCallGraph();
            if (postGraph.UnreachableFunctions.Count > 0)
            {
                totalReport += new IrOptimizationReport(postGraph.UnreachableFunctions.Count, 0, 0, 0, 0, 0, 0, 0, 0);
                currentModule = new IrModule(
                    currentModule.ContractName,
                    currentModule.StaticSlotCount,
                    postGraph.ReachableFunctions,
                    currentModule.StaticFields,
                    currentModule.MethodTokens);
            }
        }

        IReadOnlyList<IrVerificationDiagnostic> verification = IrStackVerifier.Verify(currentModule);
        if (verification.Count > 0)
        {
            // Defensive safety net: never return an IR module that violates stack or slot invariants.
            return (module, default);
        }

        return (currentModule, totalReport);
    }

    public static (IrFunction Function, IrOptimizationReport Report) OptimizeFunction(IrFunction function, int maxIterations = 4)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (maxIterations < 1)
            maxIterations = 1;

        (IrFunction optimized, IrOptimizationReport report) = OptimizeFunctionCore(function, maxIterations);
        if (!ReferenceEquals(optimized, function))
        {
            int baselineStaticSlots = InferBaselineStaticSlotCount(function);
            if (IrStackVerifier.Verify(optimized, baselineStaticSlots).Count > 0)
                return (function, default);
        }

        return (optimized, report);
    }

    private static (IrFunction Function, IrOptimizationReport Report) OptimizeFunctionCore(IrFunction function, int maxIterations)
    {
        IrFunction current = function;
        IrOptimizationReport total = default;

        for (int iter = 0; iter < maxIterations; iter++)
        {
            IrFunction iterStart = current;
            IrOptimizationReport iterReport = default;

            (current, IrOptimizationReport peepReport) = OptimizeBlockInstructions(current);
            iterReport += peepReport;

            (current, IrOptimizationReport cfgReport) = SimplifyControlFlow(current);
            iterReport += cfgReport;

            (current, IrOptimizationReport slotReport) = CompactLocalSlots(current);
            iterReport += slotReport;

            total += iterReport;
            if (!iterReport.HasChanges && ReferenceEquals(current, iterStart))
                break;
        }

        return (current, total);
    }

    private static int InferBaselineStaticSlotCount(IrFunction function)
    {
        int count = 0;
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction instruction in block.Instructions)
            {
                if (instruction.OpCode == OpCode.INITSSLOT && instruction.Operand.Length >= 1)
                {
                    count = Math.Max(count, instruction.Operand.Span[0]);
                }
                else if (IrOpStackEffect.TryDecodeSlotAccess(instruction.OpCode, instruction.Operand.Span, out var kind, out _, out int slot) &&
                    kind == IrSlotKind.Static && slot >= 0)
                {
                    count = Math.Max(count, slot + 1);
                }
            }
        }
        return count;
    }

    private static (IrFunction Function, IrOptimizationReport Report) OptimizeBlockInstructions(IrFunction function)
    {
        IrFunctionDataFlow flow = function.AnalyzeDataFlow();
        List<MutableBlock> blocks = ToMutableBlocks(function);

        int instructionsEliminated = 0;
        int conversionsRemoved = 0;
        int branchesSimplified = 0;
        bool rewritten = false;

        foreach (MutableBlock block in blocks)
        {
            List<IrInstruction> src = block.Instructions;
            List<IrInstruction> dst = new(src.Count);

            for (int i = 0; i < src.Count; i++)
            {
                IrInstruction ins = src[i];
                OpCode op = ins.OpCode;

                // Strip interior NOPs.
                if (op == OpCode.NOP && (src.Count > 1 || dst.Count > 0))
                {
                    instructionsEliminated++;
                    continue;
                }

                // Type-proven redundant CONVERT / NZ elimination.
                if (op == OpCode.CONVERT && ins.Operand.Length >= 1)
                {
                    IrValueKind targetKind = IrValueKindExtensions.FromStackItemType((StackItemType)ins.Operand.Span[0]);
                    var consumed = flow.GetConsumedValues(ins);
                    if (targetKind is IrValueKind.Boolean or IrValueKind.Integer or IrValueKind.ByteString &&
                        consumed is [{ Kind: var inputKind }] && inputKind == targetKind)
                    {
                        conversionsRemoved++;
                        instructionsEliminated++;
                        continue;
                    }
                }
                else if (op == OpCode.NZ && flow.GetConsumedValues(ins) is [{ Kind: IrValueKind.Boolean }])
                {
                    conversionsRemoved++;
                    instructionsEliminated++;
                    continue;
                }

                // Peephole combinations against already-emitted instructions in dst.
                if (dst.Count >= 1)
                {
                    IrInstruction prev = dst[^1];

                    // NOT followed by JMPIF/JMPIFNOT at end of block -> invert branch condition.
                    if (prev.OpCode == OpCode.NOT && i == src.Count - 1 &&
                        IrOpStackEffect.IsSinglePredicateBranch(op) &&
                        IrOpStackEffect.TryInvertConditionalBranch(op, out OpCode invertedBranch))
                    {
                        dst[^1] = ins.CloneWith(opCode: invertedBranch);
                        branchesSimplified++;
                        instructionsEliminated++;
                        continue;
                    }

                    // NOT; NOT on proven Boolean -> cancel both.
                    if (op == OpCode.NOT && prev.OpCode == OpCode.NOT &&
                        flow.GetConsumedValues(prev) is [{ Kind: IrValueKind.Boolean }])
                    {
                        dst.RemoveAt(dst.Count - 1);
                        instructionsEliminated += 2;
                        continue;
                    }

                    // Boolean literal + NOT -> inverted Boolean literal.
                    if (op == OpCode.NOT && prev.OpCode is OpCode.PUSHT or OpCode.PUSHF)
                    {
                        dst[^1] = prev.CloneWith(opCode: prev.OpCode == OpCode.PUSHT ? OpCode.PUSHF : OpCode.PUSHT);
                        instructionsEliminated++;
                        continue;
                    }

                    // SWAP; SWAP -> cancel both.
                    if (op == OpCode.SWAP && prev.OpCode == OpCode.SWAP)
                    {
                        dst.RemoveAt(dst.Count - 1);
                        instructionsEliminated += 2;
                        continue;
                    }

                    // DUP; DROP or OVER; DROP or pure single-push producer + DROP -> cancel.
                    if (op == OpCode.DROP)
                    {
                        if (prev.OpCode is OpCode.DUP or OpCode.OVER ||
                            IrOpStackEffect.IsPureSinglePushProducer(prev.OpCode))
                        {
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated += 2;
                            continue;
                        }
                    }

                    // Intra-block STLOC k; LDLOC k -> DUP; STLOC k (decouples redundant load and exposes dead slots).
                    if (IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out var prevKind, out bool prevStore, out int prevSlot) &&
                        prevKind == IrSlotKind.Local && prevStore &&
                        IrOpStackEffect.TryDecodeSlotAccess(op, ins.Operand.Span, out var curKind, out bool curStore, out int curSlot) &&
                        curKind == IrSlotKind.Local && !curStore && prevSlot == curSlot)
                    {
                        bool precededByDupOrDepth = dst.Count >= 2 && dst[^2].OpCode is OpCode.DUP or OpCode.DEPTH;
                        if (!precededByDupOrDepth)
                        {
                            dst.RemoveAt(dst.Count - 1);
                            dst.Add(new IrInstruction(0, prev.Offset, OpCode.DUP) { SourceLocation = prev.SourceLocation });
                            dst.Add(prev);
                            rewritten = true;
                            continue;
                        }
                    }

                    // Constant unary folding on integer push.
                    if (IrOpStackEffect.TryDecodePushInteger(prev.OpCode, prev.Operand.Span, out BigInteger unaryConst))
                    {
                        if (op == OpCode.NZ)
                        {
                            dst[^1] = prev.CloneWith(
                                opCode: unaryConst != BigInteger.Zero ? OpCode.PUSHT : OpCode.PUSHF,
                                operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }

                        BigInteger? foldedUnary = op switch
                        {
                            OpCode.INC => unaryConst + 1,
                            OpCode.DEC => unaryConst - 1,
                            OpCode.NEGATE => -unaryConst,
                            OpCode.ABS => BigInteger.Abs(unaryConst),
                            OpCode.SIGN => unaryConst.Sign,
                            OpCode.INVERT => ~unaryConst,
                            _ => null,
                        };

                        if (foldedUnary.HasValue &&
                            IrOpStackEffect.TryEncodePushInteger(foldedUnary.Value, out OpCode newPushOp, out ReadOnlyMemory<byte> newOperand))
                        {
                            dst[^1] = prev.CloneWith(opCode: newPushOp, operand: newOperand);
                            instructionsEliminated++;
                            continue;
                        }

                        // Constant binary folding when dst has two trailing integer constants.
                        if (dst.Count >= 2 &&
                            IrOpStackEffect.TryDecodePushInteger(dst[^2].OpCode, dst[^2].Operand.Span, out BigInteger leftConst))
                        {
                            bool? foldedCmp = op switch
                            {
                                OpCode.NUMEQUAL or OpCode.EQUAL => leftConst == unaryConst,
                                OpCode.NUMNOTEQUAL or OpCode.NOTEQUAL => leftConst != unaryConst,
                                OpCode.LT => leftConst < unaryConst,
                                OpCode.LE => leftConst <= unaryConst,
                                OpCode.GT => leftConst > unaryConst,
                                OpCode.GE => leftConst >= unaryConst,
                                _ => null,
                            };

                            if (foldedCmp.HasValue)
                            {
                                IrInstruction first = dst[^2];
                                dst.RemoveAt(dst.Count - 1);
                                dst[^1] = first.CloneWith(
                                    opCode: foldedCmp.Value ? OpCode.PUSHT : OpCode.PUSHF,
                                    operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated++;
                                continue;
                            }

                            BigInteger? foldedBin = op switch
                            {
                                OpCode.ADD => leftConst + unaryConst,
                                OpCode.SUB => leftConst - unaryConst,
                                OpCode.MUL when leftConst.GetByteCount() + unaryConst.GetByteCount() <= 30 => leftConst * unaryConst,
                                OpCode.AND => leftConst & unaryConst,
                                OpCode.OR => leftConst | unaryConst,
                                OpCode.XOR => leftConst ^ unaryConst,
                                _ => null,
                            };

                            if (foldedBin.HasValue &&
                                IrOpStackEffect.TryEncodePushInteger(foldedBin.Value, out OpCode binPushOp, out ReadOnlyMemory<byte> binOperand))
                            {
                                IrInstruction first = dst[^2];
                                dst.RemoveAt(dst.Count - 1);
                                dst[^1] = first.CloneWith(opCode: binPushOp, operand: binOperand);
                                instructionsEliminated++;
                                continue;
                            }
                        }

                        // Type-safe algebraic identities on proven Integer left operand.
                        var binInputs = flow.GetConsumedValues(ins);
                        if (binInputs.Count == 2 && binInputs[0].Kind == IrValueKind.Integer)
                        {
                            if (unaryConst == BigInteger.Zero && op is OpCode.ADD or OpCode.SUB or OpCode.OR or OpCode.XOR)
                            {
                                dst.RemoveAt(dst.Count - 1);
                                instructionsEliminated += 2;
                                continue;
                            }
                            if (unaryConst == BigInteger.One && op == OpCode.MUL)
                            {
                                dst.RemoveAt(dst.Count - 1);
                                instructionsEliminated += 2;
                                continue;
                            }
                            if (unaryConst == BigInteger.One && op is OpCode.ADD or OpCode.SUB)
                            {
                                dst[^1] = ins.CloneWith(
                                    opCode: op == OpCode.ADD ? OpCode.INC : OpCode.DEC,
                                    operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated++;
                                continue;
                            }
                        }
                    }
                }

                dst.Add(ins);
            }

            if (dst.Count == 0)
            {
                dst.Add(new IrInstruction(0, src[0].Offset, OpCode.NOP) { SourceLocation = src[0].LocationOrNull() });
                if (instructionsEliminated > 0)
                    instructionsEliminated--;
            }

            block.Instructions = dst;
        }

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: branchesSimplified,
            InstructionsEliminated: instructionsEliminated,
            RedundantConversionsRemoved: conversionsRemoved,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        if (!rewritten && !report.HasChanges)
            return (function, default);

        return (RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    private static (IrFunction Function, IrOptimizationReport Report) SimplifyControlFlow(IrFunction function)
    {
        List<MutableBlock> blocks = ToMutableBlocks(function);
        Dictionary<int, MutableBlock> byId = blocks.ToDictionary(static b => b.Id);

        int branchesSimplified = 0;
        int instructionsEliminated = 0;
        IrFunctionDataFlow? flow = null;

        // 1. Fold constant conditional branches & identical-target branches (preserving NeoVM type faults).
        foreach (MutableBlock block in blocks)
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

                if (takenId == fallId)
                {
                    flow ??= function.AnalyzeDataFlow();
                    var consumed = flow.GetConsumedValues(term);
                    if (consumed is [{ Kind: var condKind }] && IsNonFaultingBooleanKind(condKind))
                    {
                        block.Instructions[^1] = new IrInstruction(0, term.Offset, OpCode.DROP) { SourceLocation = term.SourceLocation };
                        block.Instructions.Add(new IrInstruction(0, term.Offset, OpCode.JMP_L, branchTargetOffset: 0));
                        block.PrimaryTargetBlockId = takenId;
                        block.FallThroughBlockId = null;
                        branchesSimplified++;
                        continue;
                    }
                }
            }
            else if (IrOpStackEffect.IsRelationalBranch(op) &&
                block.PrimaryTargetBlockId is int relTaken &&
                block.FallThroughBlockId is int relFall &&
                relTaken == relFall)
            {
                flow ??= function.AnalyzeDataFlow();
                var consumed = flow.GetConsumedValues(term);
                if (consumed is [{ Kind: var leftKind }, { Kind: var rightKind }] &&
                    IsNonFaultingIntegerKind(leftKind) && IsNonFaultingIntegerKind(rightKind))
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
                if (!byId.TryGetValue(cur, out MutableBlock? candidate))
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

        foreach (MutableBlock block in blocks)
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
            if (!byId.TryGetValue(bid, out MutableBlock? b))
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

        // 4. Strip redundant unconditional jumps to the immediately adjacent block.
        for (int i = 0; i + 1 < blocks.Count; i++)
        {
            MutableBlock cur = blocks[i];
            MutableBlock next = blocks[i + 1];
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

        // 5. Coalesce linear single-predecessor block chains (preserving handler entries and RestoreMethodStackDepth loops).
        Dictionary<int, int> predCounts = blocks.ToDictionary(static b => b.Id, static _ => 0);
        foreach (MutableBlock b in blocks)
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
            MutableBlock cur = blocks[idx];
            MutableBlock next = blocks[idx + 1];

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

        return (RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

    private static (IrFunction Function, IrOptimizationReport Report) CompactLocalSlots(IrFunction function)
    {
        if (!function.HasInitSlot || function.LocalSlotCount <= 0)
            return (function, default);

        int slotCount = function.LocalSlotCount;
        int[] readCounts = new int[slotCount];
        int[] writeCounts = new int[slotCount];

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction ins in block.Instructions)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && slot >= 0 && slot < slotCount)
                {
                    if (isStore)
                        writeCounts[slot]++;
                    else
                        readCounts[slot]++;
                }
            }
        }

        int deadStores = 0;
        List<int> liveSlots = [];
        for (int s = 0; s < slotCount; s++)
        {
            if (readCounts[s] > 0)
                liveSlots.Add(s);
            else if (writeCounts[s] > 0)
                deadStores += writeCounts[s];
        }

        // Order live slots by descending access count when compacting or moving hot slots (>= 7) into 1-byte LDLOC0..6.
        bool canImproveHotEncoding = liveSlots.Count < slotCount ||
            liveSlots.Any(s => s >= 7 && liveSlots.Any(low => low < 7 && (readCounts[s] + writeCounts[s]) > (readCounts[low] + writeCounts[low])));

        Dictionary<int, byte> slotRemap = [];
        if (canImproveHotEncoding)
        {
            int[] ordered = liveSlots
                .OrderByDescending(s => readCounts[s] + writeCounts[s])
                .ThenBy(static s => s)
                .ToArray();
            for (int newIdx = 0; newIdx < ordered.Length; newIdx++)
                slotRemap[ordered[newIdx]] = (byte)newIdx;
        }
        else
        {
            for (int i = 0; i < liveSlots.Count; i++)
                slotRemap[liveSlots[i]] = (byte)liveSlots[i];
        }

        bool changedMapping = slotRemap.Any(static kv => kv.Key != kv.Value);
        int newLocalCount = liveSlots.Count;
        bool eliminateInitSlot = newLocalCount == 0 && function.ParameterSlotCount == 0;
        int slotsCompacted = slotCount - newLocalCount;

        if (deadStores == 0 && slotsCompacted == 0 && !changedMapping && !eliminateInitSlot)
            return (function, default);

        List<MutableBlock> blocks = ToMutableBlocks(function);
        int initSlotsEliminated = 0;

        foreach (MutableBlock block in blocks)
        {
            List<IrInstruction> updated = new(block.Instructions.Count);
            foreach (IrInstruction ins in block.Instructions)
            {
                if (ins.OpCode == OpCode.INITSLOT)
                {
                    if (eliminateInitSlot)
                    {
                        initSlotsEliminated++;
                        continue;
                    }
                    updated.Add(ins.CloneWith(operand: new byte[] { (byte)newLocalCount, (byte)function.ParameterSlotCount }));
                    continue;
                }

                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                    kind == IrSlotKind.Local && slot >= 0 && slot < slotCount)
                {
                    if (!slotRemap.TryGetValue(slot, out byte mappedSlot))
                    {
                        // Unread local store -> pop stored value directly.
                        updated.Add(new IrInstruction(0, ins.Offset, OpCode.DROP) { SourceLocation = ins.SourceLocation });
                        continue;
                    }

                    (OpCode encodedOp, ReadOnlyMemory<byte> encodedOperand) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Local, isStore, mappedSlot);
                    updated.Add(ins.CloneWith(opCode: encodedOp, operand: encodedOperand));
                    continue;
                }

                updated.Add(ins);
            }

            if (updated.Count == 0)
                updated.Add(new IrInstruction(0, block.Instructions[0].Offset, OpCode.NOP));

            block.Instructions = updated;
        }

        Dictionary<byte, byte> composedLocalRemap = [];
        if (function.LocalSlotRemap is { } previousRemap)
        {
            foreach (var (origSlot, prevSlot) in previousRemap)
            {
                if (slotRemap.TryGetValue(prevSlot, out byte newSlot))
                    composedLocalRemap[origSlot] = newSlot;
            }
        }
        else
        {
            foreach (var (oldSlot, newSlot) in slotRemap)
                composedLocalRemap[(byte)oldSlot] = newSlot;
        }

        List<IrSlotDescriptor> remappedLocals = [];
        foreach (IrSlotDescriptor desc in function.Locals)
        {
            if (slotRemap.TryGetValue(desc.Index, out byte mapped))
                remappedLocals.Add(new IrSlotDescriptor(desc.Name, mapped, desc.ParameterType));
        }

        IrFunction rebuilt = RebuildFunction(
            function,
            blocks,
            hasInitSlot: !eliminateInitSlot,
            localSlotCount: newLocalCount,
            locals: remappedLocals,
            localSlotRemap: composedLocalRemap);

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: initSlotsEliminated,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: deadStores,
            LocalSlotsCompacted: slotsCompacted,
            InitSlotsEliminated: initSlotsEliminated);

        return (rebuilt, report);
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

    private static bool LooksLikeDepthRestoreHeader(MutableBlock block)
    {
        IrInstruction[] nonNop = block.Instructions.Where(static i => i.OpCode != OpCode.NOP).ToArray();
        return nonNop.Length == 3 &&
               nonNop[0].OpCode == OpCode.DEPTH &&
               nonNop[2].OpCode is OpCode.JMPLE or OpCode.JMPLE_L;
    }

    private static List<MutableBlock> ToMutableBlocks(IrFunction function)
    {
        List<MutableBlock> result = new(function.BasicBlocks.Count);
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            MutableBlock mb = new()
            {
                Id = block.Id,
                Instructions = [.. block.Instructions],
                IsCatchEntry = block.IsCatchHandlerEntry,
                IsFinallyEntry = block.IsFinallyHandlerEntry,
            };

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                switch (edge.Kind)
                {
                    case IrEdgeKind.ConditionalTrue:
                    case IrEdgeKind.UnconditionalBranch:
                    case IrEdgeKind.TryCatch:
                    case IrEdgeKind.EndTryResume:
                        mb.PrimaryTargetBlockId = edge.TargetBlockId;
                        break;
                    case IrEdgeKind.TryFinally:
                        mb.SecondaryTargetBlockId = edge.TargetBlockId;
                        break;
                    case IrEdgeKind.ConditionalFalse:
                    case IrEdgeKind.FallThrough:
                        mb.FallThroughBlockId = edge.TargetBlockId;
                        break;
                }
            }

            result.Add(mb);
        }
        return result;
    }

    private static bool IsNonFaultingBooleanKind(IrValueKind kind) => kind is
        IrValueKind.Boolean or
        IrValueKind.Integer or
        IrValueKind.Null or
        IrValueKind.Array or
        IrValueKind.Struct or
        IrValueKind.Map or
        IrValueKind.Pointer or
        IrValueKind.InteropInterface;

    private static bool IsNonFaultingIntegerKind(IrValueKind kind) => kind is
        IrValueKind.Integer or
        IrValueKind.Boolean;

    private static IrFunction CloneFunction(IrFunction function)
    {
        List<IrBasicBlock> clonedBlocks = new(function.BasicBlocks.Count);
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            IrInstruction[] clonedInstructions = new IrInstruction[block.Instructions.Count];
            for (int i = 0; i < block.Instructions.Count; i++)
                clonedInstructions[i] = block.Instructions[i].CloneWith();

            IrBasicBlock clonedBlock = new(
                block.Id,
                block.StartOffset,
                block.EndOffset,
                clonedInstructions,
                block.IsEntryBlock)
            {
                IsCatchHandlerEntry = block.IsCatchHandlerEntry,
                IsFinallyHandlerEntry = block.IsFinallyHandlerEntry,
            };
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
                clonedBlock.AddEdge(edge);

            clonedBlocks.Add(clonedBlock);
        }

        return new IrFunction(
            function.Name,
            function.Kind,
            function.EntryOffset,
            function.HasInitSlot,
            function.LocalSlotCount,
            function.ParameterSlotCount,
            function.EntryStackDepth,
            function.ReturnsValue,
            function.ReturnType,
            clonedBlocks,
            function.Parameters,
            function.Locals,
            function.AbiName,
            function.IsExported,
            function.IsSafe)
        {
            SourceMethod = function.SourceMethod,
            ReturnValueKind = function.ReturnValueKind,
            LocalSlotRemap = function.LocalSlotRemap,
        };
    }

    private static IrFunction RebuildFunction(
        IrFunction template,
        List<MutableBlock> mutableBlocks,
        bool hasInitSlot,
        int localSlotCount,
        IReadOnlyList<IrSlotDescriptor> locals,
        IReadOnlyDictionary<byte, byte>? localSlotRemap = null)
    {
        // Assign contiguous new block IDs (0..N-1) and deterministic monotonic synthetic offsets.
        Dictionary<int, int> oldIdToNewId = [];
        int[] blockStartOffsets = new int[mutableBlocks.Count];
        int runningInstrCount = 0;

        for (int i = 0; i < mutableBlocks.Count; i++)
        {
            oldIdToNewId[mutableBlocks[i].Id] = i;
            blockStartOffsets[i] = template.EntryOffset + runningInstrCount * 8;
            runningInstrCount += Math.Max(1, mutableBlocks[i].Instructions.Count);
        }

        List<IrBasicBlock> newBlocks = new(mutableBlocks.Count);
        int globalIndex = 0;

        for (int i = 0; i < mutableBlocks.Count; i++)
        {
            MutableBlock mb = mutableBlocks[i];
            int blockBaseOffset = blockStartOffsets[i];
            List<IrInstruction> blockInstructions = new(mb.Instructions.Count);

            for (int j = 0; j < mb.Instructions.Count; j++)
            {
                IrInstruction src = mb.Instructions[j];
                int syntheticOffset = blockBaseOffset + j * 8;
                bool isTerminator = j == mb.Instructions.Count - 1;

                int? primaryOffset = src.BranchTargetOffset;
                int? secondaryOffset = src.SecondaryBranchTargetOffset;
                bool clearPrimary = false;
                bool clearSecondary = false;

                if (isTerminator && src.TargetFunction is null && !IrOpStackEffect.IsDirectCall(src.OpCode) && src.OpCode != OpCode.PUSHA)
                {
                    if (mb.PrimaryTargetBlockId is int pOld && oldIdToNewId.TryGetValue(pOld, out int pNew))
                        primaryOffset = blockStartOffsets[pNew];
                    else
                        clearPrimary = true;

                    if (mb.SecondaryTargetBlockId is int sOld && oldIdToNewId.TryGetValue(sOld, out int sNew))
                        secondaryOffset = blockStartOffsets[sNew];
                    else
                        clearSecondary = true;
                }

                blockInstructions.Add(src.CloneWith(
                    index: globalIndex++,
                    offset: syntheticOffset,
                    branchTargetOffset: primaryOffset,
                    clearBranchTarget: clearPrimary,
                    secondaryBranchTargetOffset: secondaryOffset,
                    clearSecondaryBranchTarget: clearSecondary));
            }

            IrBasicBlock created = new(
                id: i,
                startOffset: blockInstructions[0].Offset,
                endOffset: blockInstructions[^1].Offset,
                instructions: blockInstructions,
                isEntryBlock: i == 0)
            {
                IsCatchHandlerEntry = mb.IsCatchEntry,
                IsFinallyHandlerEntry = mb.IsFinallyEntry,
            };
            newBlocks.Add(created);
        }

        IrBuilder.WireBlockEdges(newBlocks);

        return new IrFunction(
            template.Name,
            template.Kind,
            template.EntryOffset,
            hasInitSlot,
            localSlotCount,
            template.ParameterSlotCount,
            template.EntryStackDepth,
            template.ReturnsValue,
            template.ReturnType,
            newBlocks,
            template.Parameters,
            locals,
            template.AbiName,
            template.IsExported,
            template.IsSafe)
        {
            SourceMethod = template.SourceMethod,
            ReturnValueKind = template.ReturnValueKind,
            LocalSlotRemap = localSlotRemap ?? template.LocalSlotRemap,
        };
    }

    private static LocationInformation? LocationOrNull(this IrInstruction instruction)
        => instruction.SourceLocation;
}
