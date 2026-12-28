// Copyright (C) 2015-2026 The Neo Project.
//
// IrOutliner.RegionAnalysis.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.ControlFlow;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Neo.Compiler.IR;

internal static partial class IrOutliner
{
    private static void CollectColdRegionCandidates(IrFunction function, List<ColdRegionCandidate> output)
    {
        foreach (IrBasicBlock guardBlock in function.BasicBlocks)
        {
            if (!LooksLikeColdOverflowGuard(guardBlock, out int fastMergeId, out int slowEntryId))
                continue;

            if (!function.BlocksById.TryGetValue(slowEntryId, out IrBasicBlock? slow1) ||
                slow1.PredecessorBlockIds.Count != 1 ||
                slow1.IsCatchHandlerEntry || slow1.IsFinallyHandlerEntry ||
                !IsPureOutlinableBlock(slow1) ||
                CanReachSelf(function, slow1))
            {
                continue;
            }

            // Case A: 1-block cold slow path exiting unconditionally to fastMergeId.
            if (slow1.OutgoingEdges.Count == 1 &&
                slow1.OutgoingEdges[0].TargetBlockId == fastMergeId &&
                slow1.OutgoingEdges[0].Kind is IrEdgeKind.FallThrough or IrEdgeKind.UnconditionalBranch)
            {
                List<IrInstruction> body1 = StripTrailingJump(slow1.Instructions);
                int bytes = CountBytes(body1);
                if (body1.Count > 0 && bytes >= MinColdRegionBytes &&
                    TryGetStackSignature(body1, secondBlock: null, out int inDepth, out int outDepth))
                {
                    output.Add(new ColdRegionCandidate
                    {
                        Function = function,
                        EntryBlockId = slow1.Id,
                        SecondBlockId = null,
                        MergeBlockId = fastMergeId,
                        InputDepth = inDepth,
                        OutputDepth = outDepth,
                        ByteSize = bytes,
                        Fingerprint = BuildFingerprint(body1, null, inDepth, outDepth),
                        EntryInstructions = body1,
                    });
                }
                continue;
            }

            // Case B: 2-block cold slow path where slow1 conditionally branches to fastMergeId (true) or slow2 (false),
            // and slow2 exits unconditionally to fastMergeId (exact structure of signed i32/i64 wraparound slow paths!).
            if (slow1.OutgoingEdges.Count == 2)
            {
                int? condTrueTarget = null;
                int? condFalseTarget = null;
                foreach (IrControlFlowEdge edge in slow1.OutgoingEdges)
                {
                    if (edge.Kind == IrEdgeKind.ConditionalTrue) condTrueTarget = edge.TargetBlockId;
                    else if (edge.Kind == IrEdgeKind.ConditionalFalse) condFalseTarget = edge.TargetBlockId;
                }

                if (condTrueTarget == fastMergeId &&
                    condFalseTarget is int slow2Id &&
                    slow2Id != slow1.Id && slow2Id != fastMergeId &&
                    function.BlocksById.TryGetValue(slow2Id, out IrBasicBlock? slow2) &&
                    slow2.PredecessorBlockIds.Count == 1 &&
                    slow2.PredecessorBlockIds[0] == slow1.Id &&
                    !slow2.IsCatchHandlerEntry && !slow2.IsFinallyHandlerEntry &&
                    IsPureOutlinableBlock(slow2) &&
                    slow2.OutgoingEdges.Count == 1 &&
                    slow2.OutgoingEdges[0].TargetBlockId == fastMergeId &&
                    slow2.OutgoingEdges[0].Kind is IrEdgeKind.FallThrough or IrEdgeKind.UnconditionalBranch)
                {
                    List<IrInstruction> body1 = [.. slow1.Instructions];
                    List<IrInstruction> body2 = StripTrailingJump(slow2.Instructions);
                    int bytes = CountBytes(body1) + CountBytes(body2);
                    if (body2.Count > 0 && bytes >= MinColdRegionBytes &&
                        TryGetStackSignature(body1, body2, out int inDepth, out int outDepth))
                    {
                        output.Add(new ColdRegionCandidate
                        {
                            Function = function,
                            EntryBlockId = slow1.Id,
                            SecondBlockId = slow2.Id,
                            MergeBlockId = fastMergeId,
                            InputDepth = inDepth,
                            OutputDepth = outDepth,
                            ByteSize = bytes,
                            Fingerprint = BuildFingerprint(body1, body2, inDepth, outDepth),
                            EntryInstructions = body1,
                            SecondInstructions = body2,
                        });
                    }
                }
            }
        }
    }

    private static bool CanReachSelf(IrFunction function, IrBasicBlock startBlock)
    {
        HashSet<int> visited = [];
        Queue<int> queue = new();

        foreach (IrControlFlowEdge edge in startBlock.OutgoingEdges)
        {
            if (edge.TargetBlockId == startBlock.Id)
                return true;
            if (visited.Add(edge.TargetBlockId))
                queue.Enqueue(edge.TargetBlockId);
        }

        while (queue.TryDequeue(out int blockId))
        {
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (edge.TargetBlockId == startBlock.Id)
                    return true;
                if (visited.Add(edge.TargetBlockId))
                    queue.Enqueue(edge.TargetBlockId);
            }
        }

        return false;
    }

    private static bool LooksLikeColdOverflowGuard(IrBasicBlock block, out int fastMergeId, out int slowEntryId)
    {
        fastMergeId = -1;
        slowEntryId = -1;

        var ins = block.Instructions;
        if (ins.Count < 3)
            return false;

        // Pattern emitted by fixed-width integer normalization: `... SIZE; PUSHk; JMPLE/JMPLT fastMerge`
        OpCode termOp = ins[^1].OpCode;
        if (termOp is not (OpCode.JMPLE or OpCode.JMPLE_L or OpCode.JMPLT or OpCode.JMPLT_L))
            return false;
        if (!IrOpStackEffect.TryDecodePushInteger(ins[^2].OpCode, ins[^2].Operand.Span, out var limit) ||
            limit < 1 || limit > 32)
        {
            return false;
        }
        if (ins[^3].OpCode != OpCode.SIZE)
            return false;

        int? trueTarget = null;
        int? falseTarget = null;
        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
        {
            if (edge.Kind == IrEdgeKind.ConditionalTrue) trueTarget = edge.TargetBlockId;
            else if (edge.Kind == IrEdgeKind.ConditionalFalse) falseTarget = edge.TargetBlockId;
        }

        if (trueTarget is int t && falseTarget is int f && t != f)
        {
            fastMergeId = t;
            slowEntryId = f;
            return true;
        }
        return false;
    }

    private static bool IsPureOutlinableBlock(IrBasicBlock block)
    {
        if (block.Instructions.Count == 0)
            return false;

        foreach (IrInstruction ins in block.Instructions)
        {
            OpCode op = ins.OpCode;
            if (IrOpStackEffect.TryDecodeSlotAccess(op, ins.Operand.Span, out _, out _, out _))
                return false;
            if (IrOpStackEffect.IsTry(op) || IrOpStackEffect.IsEndTry(op) || IrOpStackEffect.IsDirectCall(op))
                return false;
            if (op is OpCode.INITSLOT or OpCode.INITSSLOT or OpCode.RET or OpCode.ENDFINALLY or
                OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL or OpCode.PUSHA or
                OpCode.DEPTH or OpCode.CLEAR or
                OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP or OpCode.UNPACK or
                OpCode.PICK or OpCode.ROLL or OpCode.XDROP or OpCode.REVERSEN or
                OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG)
            {
                return false;
            }
            if (!IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect eff) || eff.IsDynamic)
                return false;
        }
        return true;
    }

    private static List<IrInstruction> StripTrailingJump(IReadOnlyList<IrInstruction> instructions)
    {
        int count = instructions.Count;
        if (count > 0 && IrOpStackEffect.IsUnconditionalBranch(instructions[^1].OpCode))
            count--;
        List<IrInstruction> list = new(count);
        for (int i = 0; i < count; i++)
            list.Add(instructions[i]);
        return list;
    }

    private static bool TryGetStackSignature(
        List<IrInstruction> block1,
        List<IrInstruction>? secondBlock,
        out int inputDepth,
        out int outputDepth)
    {
        inputDepth = 0;
        outputDepth = 0;

        int depth = 0;
        int minDepth = 0;
        foreach (IrInstruction ins in block1)
        {
            if (!IrOpStackEffect.TryGetStaticEffect(ins.OpCode, out IrStackEffect eff) || eff.IsDynamic)
                return false;
            depth -= eff.PopCount;
            if (depth < minDepth)
                minDepth = depth;
            depth += eff.PushCount;
        }

        int exit1Depth = depth;
        if (secondBlock is not null)
        {
            int depth2 = exit1Depth;
            foreach (IrInstruction ins in secondBlock)
            {
                if (!IrOpStackEffect.TryGetStaticEffect(ins.OpCode, out IrStackEffect eff) || eff.IsDynamic)
                    return false;
                depth2 -= eff.PopCount;
                if (depth2 < minDepth)
                    minDepth = depth2;
                depth2 += eff.PushCount;
            }
            if (depth2 != exit1Depth)
                return false;
        }

        inputDepth = -minDepth;
        outputDepth = exit1Depth + inputDepth;
        return inputDepth is >= 0 and <= 4 && outputDepth is 0 or 1;
    }

    private static IrFunction? BuildOutlinedHelper(string name, int baseOffset, ColdRegionCandidate exemplar)
    {
        List<IrOptimizer.MutableBlock> mbs = [];

        if (exemplar.SecondInstructions is null)
        {
            List<IrInstruction> body = exemplar.EntryInstructions.Select(static i => i.CloneWith()).ToList();
            body.Add(new IrInstruction(0, 0, OpCode.RET) { SourceLocation = body.LastOrDefault()?.SourceLocation });
            mbs.Add(new IrOptimizer.MutableBlock { Id = 0, Instructions = body });
        }
        else
        {
            List<IrInstruction> b0 = exemplar.EntryInstructions.Select(static i => i.CloneWith()).ToList();
            List<IrInstruction> b1 = exemplar.SecondInstructions.Select(static i => i.CloneWith()).ToList();
            LocationInformation? retLoc = b1.LastOrDefault()?.SourceLocation ?? b0.LastOrDefault()?.SourceLocation;
            List<IrInstruction> bRet = [new IrInstruction(0, 0, OpCode.RET) { SourceLocation = retLoc }];

            mbs.Add(new IrOptimizer.MutableBlock
            {
                Id = 0,
                Instructions = b0,
                PrimaryTargetBlockId = 2, // ConditionalTrue -> RET block
                FallThroughBlockId = 1,   // ConditionalFalse -> b1
            });
            mbs.Add(new IrOptimizer.MutableBlock
            {
                Id = 1,
                Instructions = b1,
                FallThroughBlockId = 2,
            });
            mbs.Add(new IrOptimizer.MutableBlock
            {
                Id = 2,
                Instructions = bRet,
            });
        }

        // Materialize clean contiguous IrBasicBlocks and wire edges.
        int[] blockStartOffsets = new int[mbs.Count];
        int running = 0;
        for (int i = 0; i < mbs.Count; i++)
        {
            blockStartOffsets[i] = baseOffset + running * 8;
            running += Math.Max(1, mbs[i].Instructions.Count);
        }

        List<IrBasicBlock> builtBlocks = new(mbs.Count);
        int gIdx = 0;
        for (int i = 0; i < mbs.Count; i++)
        {
            IrOptimizer.MutableBlock mb = mbs[i];
            List<IrInstruction> insList = new(mb.Instructions.Count);
            for (int j = 0; j < mb.Instructions.Count; j++)
            {
                IrInstruction src = mb.Instructions[j];
                bool isTerm = j == mb.Instructions.Count - 1;
                int? primaryTargetOffset = isTerm && mb.PrimaryTargetBlockId is int pId ? blockStartOffsets[pId] : null;
                insList.Add(src.CloneWith(
                    index: gIdx++,
                    offset: blockStartOffsets[i] + j * 8,
                    branchTargetOffset: primaryTargetOffset,
                    clearBranchTarget: !primaryTargetOffset.HasValue,
                    clearSecondaryBranchTarget: true,
                    sourceLocation: null,
                    overrideSourceLocation: true));
            }
            builtBlocks.Add(new IrBasicBlock(i, insList[0].Offset, insList[^1].Offset, insList, isEntryBlock: i == 0));
        }

        IrBuilder.WireBlockEdges(builtBlocks);

        IrFunction preliminary = new(
            name,
            IrFunctionKind.OutlinedHelper,
            baseOffset,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: exemplar.InputDepth,
            entryStackDepth: exemplar.InputDepth,
            returnsValue: exemplar.OutputDepth == 1,
            returnType: exemplar.OutputDepth == 1 ? ContractParameterType.Any : ContractParameterType.Void,
            builtBlocks)
        {
            ReturnValueKind = IrValueKind.Unknown,
        };

        if (exemplar.OutputDepth != 1)
            return preliminary;

        IrValueKind inferredKind = preliminary.AnalyzeDataFlow().InferReturnValueKind();
        ContractParameterType inferredParamType = inferredKind switch
        {
            IrValueKind.Integer => ContractParameterType.Integer,
            IrValueKind.Boolean => ContractParameterType.Boolean,
            IrValueKind.ByteString or IrValueKind.Buffer => ContractParameterType.ByteArray,
            IrValueKind.Array or IrValueKind.Struct => ContractParameterType.Array,
            IrValueKind.Map => ContractParameterType.Map,
            _ => ContractParameterType.Any,
        };

        return new IrFunction(
            name,
            IrFunctionKind.OutlinedHelper,
            baseOffset,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: exemplar.InputDepth,
            entryStackDepth: exemplar.InputDepth,
            returnsValue: true,
            returnType: inferredParamType,
            builtBlocks)
        {
            ReturnValueKind = inferredKind,
        };
    }

    private static int CountBytes(List<IrInstruction> instructions)
    {
        int total = 0;
        foreach (IrInstruction ins in instructions)
            total += 1 + ins.Operand.Length;
        return total;
    }

    private static string BuildFingerprint(
        List<IrInstruction> b1,
        List<IrInstruction>? b2,
        int inDepth,
        int outDepth)
    {
        StringBuilder sb = new();
        sb.Append(inDepth).Append("->").Append(outDepth).Append('|');
        foreach (IrInstruction ins in b1)
        {
            OpCode normOp = OpCodeTypes.shortInstructions.Contains(ins.OpCode) && IrOpStackEffect.IsConditionalBranch(ins.OpCode)
                ? OpCodeTypes.ToLongVersion(ins.OpCode)
                : ins.OpCode;
            sb.Append((byte)normOp).Append(':');
            if (!IrOpStackEffect.IsConditionalBranch(ins.OpCode) && !ins.Operand.IsEmpty)
                sb.Append(Convert.ToHexString(ins.Operand.Span));
            sb.Append(';');
        }
        if (b2 is not null)
        {
            sb.Append("||");
            foreach (IrInstruction ins in b2)
            {
                sb.Append((byte)ins.OpCode).Append(':');
                if (!ins.Operand.IsEmpty)
                    sb.Append(Convert.ToHexString(ins.Operand.Span));
                sb.Append(';');
            }
        }
        return sb.ToString();
    }
}
