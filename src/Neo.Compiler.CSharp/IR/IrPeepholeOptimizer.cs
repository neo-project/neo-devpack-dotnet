// Copyright (C) 2015-2026 The Neo Project.
//
// IrPeepholeOptimizer.cs file belongs to the neo project and is free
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
/// DataFlow-driven constant materialization, conversion elimination, <c>ISNULL</c>/<c>ISTYPE</c>/<c>SIZE</c>
/// folding, typed comparison-branch fusion, strength reductions, and stack peephole rewrites.
/// </summary>
internal static partial class IrPeepholeOptimizer
{
    public static (IrFunction Function, IrOptimizationReport Report) OptimizeBlockInstructions(
        IrFunction function,
        Func<IrFunction, IrFunctionDataFlow> getFlow)
    {
        IrFunctionDataFlow flow = getFlow(function);
        int[] localReadCounts = CountLocalReads(function);
        List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(function);

        int instructionsEliminated = 0;
        int instructionsRewritten = 0;
        int conversionsRemoved = 0;
        int branchesSimplified = 0;
        bool rewritten = false;

        foreach (IrOptimizer.MutableBlock block in blocks)
        {
            List<IrInstruction> src = block.Instructions;
            List<IrInstruction> dst = new(src.Count);
            HashSet<IrInstruction> originalSet = new(src, ReferenceEqualityComparer.Instance);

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

                // DataFlow-driven constant materialization for LDLOC/LDARG when no larger than the load itself.
                if (IrOpStackEffect.TryDecodeSlotAccess(op, ins.Operand.Span, out var loadSlotKind, out bool isLoadStore, out _) &&
                    !isLoadStore &&
                    loadSlotKind is IrSlotKind.Local or IrSlotKind.Argument &&
                    flow.GetProducedValues(ins) is [var producedVal])
                {
                    int loadByteSize = 1 + ins.Operand.Length;
                    if (producedVal.Kind == IrValueKind.Null)
                    {
                        dst.Add(ins.CloneWith(opCode: OpCode.PUSHNULL, operand: ReadOnlyMemory<byte>.Empty));
                        rewritten = true;
                        continue;
                    }
                    if (producedVal.Kind == IrValueKind.Boolean && producedVal.BoolConstant is bool constBool)
                    {
                        dst.Add(ins.CloneWith(opCode: constBool ? OpCode.PUSHT : OpCode.PUSHF, operand: ReadOnlyMemory<byte>.Empty));
                        rewritten = true;
                        continue;
                    }
                    if (producedVal.Kind == IrValueKind.Integer &&
                        producedVal.IntConstant is BigInteger constInt &&
                        IrOpStackEffect.TryEncodePushInteger(constInt, out OpCode matPushOp, out ReadOnlyMemory<byte> matOperand) &&
                        1 + matOperand.Length <= loadByteSize)
                    {
                        dst.Add(ins.CloneWith(opCode: matPushOp, operand: matOperand));
                        rewritten = true;
                        continue;
                    }
                }

                // Type-proven redundant CONVERT / NZ elimination.
                if (op == OpCode.CONVERT && ins.Operand.Length >= 1)
                {
                    IrValueKind targetKind = IrValueKindExtensions.FromStackItemType((StackItemType)ins.Operand.Span[0]);
                    var consumed = flow.GetConsumedValues(ins);
                    if (targetKind is not (IrValueKind.Unknown or IrValueKind.Null) &&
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

                // DataFlow-driven ISNULL folding when input NeoVM nullability is statically known.
                if (op == OpCode.ISNULL &&
                    flow.GetConsumedValues(ins) is [var isNullVal] &&
                    (isNullVal.Kind == IrValueKind.Null || isNullVal.IsKnownNonNull))
                {
                    OpCode boolOp = isNullVal.Kind == IrValueKind.Null ? OpCode.PUSHT : OpCode.PUSHF;
                    if (dst.Count >= 1 && CanDropPureProducer(dst[^1].OpCode))
                    {
                        dst[^1] = dst[^1].CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated++;
                        continue;
                    }
                    if (i + 1 < src.Count && IrOpStackEffect.IsSinglePredicateBranch(src[i + 1].OpCode))
                    {
                        dst.Add(ins.CloneWith(opCode: OpCode.DROP, operand: ReadOnlyMemory<byte>.Empty));
                        dst.Add(ins.CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty));
                        rewritten = true;
                        continue;
                    }
                }

                // DataFlow-driven SIZE constant folding on pure producer.
                if (op == OpCode.SIZE &&
                    dst.Count >= 1 &&
                    CanDropPureProducer(dst[^1].OpCode) &&
                    flow.GetProducedValues(ins) is [{ IntConstant: { } foldedSize }] &&
                    IrOpStackEffect.TryEncodePushInteger(foldedSize, out OpCode sizePushOp, out ReadOnlyMemory<byte> sizePushOperand))
                {
                    dst[^1] = dst[^1].CloneWith(opCode: sizePushOp, operand: sizePushOperand);
                    instructionsEliminated++;
                    continue;
                }

                // DataFlow-driven ByteString EQUAL/NOTEQUAL and range-proven comparison folding on pure producers.
                if (op is OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE &&
                    dst.Count >= 2 &&
                    CanDropPureProducer(dst[^2].OpCode) &&
                    CanDropPureProducer(dst[^1].OpCode))
                {
                    if (op is OpCode.EQUAL or OpCode.NOTEQUAL &&
                        IrOpStackEffect.TryDecodePushData(dst[^2].OpCode, dst[^2].Operand, out ReadOnlyMemory<byte> leftData) &&
                        IrOpStackEffect.TryDecodePushData(dst[^1].OpCode, dst[^1].Operand, out ReadOnlyMemory<byte> rightData) &&
                        leftData.Length <= (int)ExecutionEngineLimits.Default.MaxComparableSize &&
                        rightData.Length <= (int)ExecutionEngineLimits.Default.MaxComparableSize)
                    {
                        bool eq = leftData.Span.SequenceEqual(rightData.Span);
                        bool cmpResult = op == OpCode.EQUAL ? eq : !eq;
                        IrInstruction first = dst[^2];
                        dst.RemoveAt(dst.Count - 1);
                        dst[^1] = first.CloneWith(
                            opCode: cmpResult ? OpCode.PUSHT : OpCode.PUSHF,
                            operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated += 2;
                        continue;
                    }

                    if (flow.GetProducedValues(ins) is [{ BoolConstant: bool dataFlowCmpBool }] &&
                        flow.GetConsumedValues(ins) is [var cmpL, var cmpR] &&
                        ((op is OpCode.EQUAL or OpCode.NOTEQUAL) ||
                         (IrOptimizer.IsNonFaultingNumeric(cmpL) && IrOptimizer.IsNonFaultingNumeric(cmpR))))
                    {
                        IrInstruction first = dst[^2];
                        dst.RemoveAt(dst.Count - 1);
                        dst[^1] = first.CloneWith(
                            opCode: dataFlowCmpBool ? OpCode.PUSHT : OpCode.PUSHF,
                            operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated += 2;
                        continue;
                    }
                }

                // DataFlow-driven ISTYPE folding when input NeoVM kind is statically known.
                if (op == OpCode.ISTYPE &&
                    ins.Operand.Length == 1 &&
                    (StackItemType)ins.Operand.Span[0] != StackItemType.Any &&
                    Enum.IsDefined(typeof(StackItemType), (StackItemType)ins.Operand.Span[0]) &&
                    IrValueKindExtensions.FromStackItemType((StackItemType)ins.Operand.Span[0]) != IrValueKind.Unknown &&
                    flow.GetConsumedValues(ins) is [{ Kind: var isTypeKind }] &&
                    isTypeKind != IrValueKind.Unknown)
                {
                    StackItemType targetType = (StackItemType)ins.Operand.Span[0];
                    bool matched = isTypeKind != IrValueKind.Null &&
                        isTypeKind == IrValueKindExtensions.FromStackItemType(targetType);
                    OpCode boolOp = matched ? OpCode.PUSHT : OpCode.PUSHF;
                    if (dst.Count >= 1 && CanDropPureProducer(dst[^1].OpCode))
                    {
                        dst[^1] = dst[^1].CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty);
                        instructionsEliminated++;
                        continue;
                    }
                    if ((i + 1 < src.Count && IrOpStackEffect.IsSinglePredicateBranch(src[i + 1].OpCode)) ||
                        (i + 2 < src.Count && src[i + 1].OpCode == OpCode.NOT && IrOpStackEffect.IsSinglePredicateBranch(src[i + 2].OpCode)))
                    {
                        dst.Add(ins.CloneWith(opCode: OpCode.DROP, operand: ReadOnlyMemory<byte>.Empty));
                        dst.Add(ins.CloneWith(opCode: boolOp, operand: ReadOnlyMemory<byte>.Empty));
                        rewritten = true;
                        continue;
                    }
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

                    // Fuse numeric comparisons with trailing JMPIF/JMPIFNOT.
                    if (i == src.Count - 1 &&
                        IrOpStackEffect.IsSinglePredicateBranch(op) &&
                        TryFuseComparisonBranch(prev, op, flow, originalSet.Contains(prev), out OpCode fusedBranch))
                    {
                        dst[^1] = ins.CloneWith(opCode: fusedBranch);
                        branchesSimplified++;
                        instructionsEliminated++;
                        continue;
                    }

                    // NOT; NOT on proven Boolean -> cancel both.
                    if (op == OpCode.NOT && prev.OpCode == OpCode.NOT &&
                        originalSet.Contains(prev) &&
                        flow.GetConsumedValues(prev) is [{ Kind: IrValueKind.Boolean }])
                    {
                        dst.RemoveAt(dst.Count - 1);
                        instructionsEliminated += 2;
                        continue;
                    }

                    // EQUAL/NOTEQUAL/NUMEQUAL/NUMNOTEQUAL; NOT -> inverted equality op.
                    if (op == OpCode.NOT && prev.OpCode is OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL)
                    {
                        OpCode invertedEq = prev.OpCode switch
                        {
                            OpCode.EQUAL => OpCode.NOTEQUAL,
                            OpCode.NOTEQUAL => OpCode.EQUAL,
                            OpCode.NUMEQUAL => OpCode.NUMNOTEQUAL,
                            _ => OpCode.NUMEQUAL,
                        };
                        dst[^1] = prev.CloneWith(opCode: invertedEq);
                        instructionsEliminated++;
                        continue;
                    }

                    // CONVERT ByteString; CAT -> CAT (CAT pops both operands via GetSpan() and faults identically).
                    if (op == OpCode.CAT &&
                        prev.OpCode == OpCode.CONVERT &&
                        prev.Operand.Length == 1 &&
                        (StackItemType)prev.Operand.Span[0] == StackItemType.ByteString)
                    {
                        dst[^1] = ins;
                        conversionsRemoved++;
                        instructionsEliminated++;
                        continue;
                    }

                    // Boolean literal binary folding: PUSHT/PUSHF; PUSHT/PUSHF; BOOLAND/BOOLOR -> PUSHT/PUSHF.
                    if (op is OpCode.BOOLAND or OpCode.BOOLOR &&
                        dst.Count >= 2 &&
                        dst[^2].OpCode is OpCode.PUSHT or OpCode.PUSHF &&
                        prev.OpCode is OpCode.PUSHT or OpCode.PUSHF)
                    {
                        bool leftBool = dst[^2].OpCode == OpCode.PUSHT;
                        bool rightBool = prev.OpCode == OpCode.PUSHT;
                        bool resultBool = op == OpCode.BOOLAND ? (leftBool && rightBool) : (leftBool || rightBool);
                        IrInstruction first = dst[^2];
                        dst.RemoveAt(dst.Count - 1);
                        dst[^1] = first.CloneWith(
                            opCode: resultBool ? OpCode.PUSHT : OpCode.PUSHF,
                            operand: ReadOnlyMemory<byte>.Empty);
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

                    // PUSHNULL; EQUAL -> ISNULL, PUSHNULL; NOTEQUAL -> ISNULL; NOT.
                    // ByteString.Equals checks MaxComparableSize on the left operand before checking for Null,
                    // so only rewrite when Stack-SSA proves the left operand cannot be an oversized ByteString.
                    if (prev.OpCode == OpCode.PUSHNULL && op is OpCode.EQUAL or OpCode.NOTEQUAL &&
                        flow.GetConsumedValues(ins) is [var nullCmpLeft, _] &&
                        IrOptimizer.CanEqualNullWithoutFault(nullCmpLeft))
                    {
                        dst[^1] = prev.CloneWith(opCode: OpCode.ISNULL, operand: ReadOnlyMemory<byte>.Empty);
                        if (op == OpCode.NOTEQUAL)
                        {
                            dst.Add(ins.CloneWith(opCode: OpCode.NOT, operand: ReadOnlyMemory<byte>.Empty));
                            rewritten = true;
                        }
                        else
                        {
                            instructionsEliminated++;
                        }
                        continue;
                    }

                    // Stack permutation simplifications and producer reordering.
                    if (op == OpCode.SWAP)
                    {
                        if (prev.OpCode == OpCode.SWAP)
                        {
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (prev.OpCode == OpCode.DUP)
                        {
                            // DUP; SWAP -> DUP.
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            IsReorderablePurePush(dst[^2].OpCode) &&
                            IsReorderablePurePush(dst[^1].OpCode))
                        {
                            (dst[^2], dst[^1]) = (dst[^1], dst[^2]);
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            dst[^2].OpCode == OpCode.DUP &&
                            IsReorderablePurePush(dst[^1].OpCode))
                        {
                            // DUP; X; SWAP -> X; OVER.
                            dst.RemoveAt(dst.Count - 2);
                            dst.Add(ins.CloneWith(opCode: OpCode.OVER, operand: ReadOnlyMemory<byte>.Empty));
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            dst[^2].OpCode == OpCode.SWAP &&
                            IsReorderablePurePush(dst[^1].OpCode))
                        {
                            // SWAP; X; SWAP -> X; ROT.
                            dst.RemoveAt(dst.Count - 2);
                            dst.Add(ins.CloneWith(opCode: OpCode.ROT, operand: ReadOnlyMemory<byte>.Empty));
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            IsReorderablePurePush(dst[^2].OpCode) &&
                            dst[^1].OpCode == OpCode.OVER)
                        {
                            // X; OVER; SWAP -> DUP; X.
                            IrInstruction producer = dst[^2];
                            dst[^2] = ins.CloneWith(opCode: OpCode.DUP, operand: ReadOnlyMemory<byte>.Empty);
                            dst[^1] = producer;
                            instructionsEliminated++;
                            continue;
                        }
                    }

                    if (op == OpCode.OVER && prev.OpCode == OpCode.SWAP)
                    {
                        dst[^1] = ins.CloneWith(opCode: OpCode.TUCK);
                        instructionsEliminated++;
                        continue;
                    }

                    if (op == OpCode.TUCK && prev.OpCode == OpCode.SWAP)
                    {
                        dst[^1] = ins.CloneWith(opCode: OpCode.OVER);
                        instructionsEliminated++;
                        continue;
                    }

                    if (op == OpCode.ROT)
                    {
                        if (prev.OpCode == OpCode.SWAP)
                        {
                            // SWAP; ROT -> REVERSE3.
                            dst[^1] = ins.CloneWith(opCode: OpCode.REVERSE3, operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            dst[^2].OpCode == OpCode.ROT &&
                            prev.OpCode == OpCode.ROT &&
                            HasProvenStackDepth(block.Id, dst, dst.Count - 2, flow, minDepth: 3))
                        {
                            // ROT; ROT; ROT -> empty (when stack depth >= 3).
                            dst.RemoveRange(dst.Count - 2, 2);
                            instructionsEliminated += 3;
                            continue;
                        }
                    }

                    if (op == OpCode.REVERSE3)
                    {
                        if (prev.OpCode is OpCode.OVER or OpCode.TUCK)
                        {
                            // OVER; REVERSE3 -> OVER, TUCK; REVERSE3 -> TUCK.
                            instructionsEliminated++;
                            continue;
                        }
                        if (prev.OpCode == OpCode.SWAP)
                        {
                            // SWAP; REVERSE3 -> ROT.
                            dst[^1] = ins.CloneWith(opCode: OpCode.ROT, operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }
                        if (prev.OpCode == OpCode.REVERSE3 &&
                            HasProvenStackDepth(block.Id, dst, dst.Count - 1, flow, minDepth: 3))
                        {
                            // REVERSE3; REVERSE3 -> empty (when stack depth >= 3).
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (AreTrailingReorderablePurePushes(dst, dst.Count, count: 3))
                        {
                            dst.Reverse(dst.Count - 3, 3);
                            instructionsEliminated++;
                            continue;
                        }
                    }

                    if (op == OpCode.REVERSE4)
                    {
                        if (prev.OpCode == OpCode.REVERSE4 &&
                            HasProvenStackDepth(block.Id, dst, dst.Count - 1, flow, minDepth: 4))
                        {
                            // REVERSE4; REVERSE4 -> empty (when stack depth >= 4).
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (AreTrailingReorderablePurePushes(dst, dst.Count, count: 4))
                        {
                            dst.Reverse(dst.Count - 4, 4);
                            instructionsEliminated++;
                            continue;
                        }
                    }

                    if (op == OpCode.REVERSEN &&
                        IrOpStackEffect.TryDecodePushInteger(prev.OpCode, prev.Operand.Span, out BigInteger revCount) &&
                        revCount >= 2 &&
                        revCount <= dst.Count - 1)
                    {
                        int n = (int)revCount;
                        if (AreTrailingReorderablePurePushes(dst, dst.Count - 1, count: n))
                        {
                            dst.RemoveAt(dst.Count - 1);
                            dst.Reverse(dst.Count - n, n);
                            instructionsEliminated += 2;
                            continue;
                        }
                    }

                    // DROP cancellations and stack-op fusions.
                    if (op == OpCode.DROP)
                    {
                        if (CanDropPureProducer(prev.OpCode))
                        {
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (prev.OpCode == OpCode.ISNULL ||
                            (prev.OpCode == OpCode.SIZE &&
                             originalSet.Contains(prev) &&
                             flow.GetConsumedValues(prev) is [{ Kind: var sizeDropKind }] &&
                             IrOptimizer.IsNonFaultingSizeKind(sizeDropKind)))
                        {
                            // Pure non-faulting 1->1 op whose result is discarded -> drop its input directly.
                            dst.RemoveAt(dst.Count - 1);
                            instructionsEliminated++;
                            if (dst.Count >= 1 && CanDropPureProducer(dst[^1].OpCode))
                            {
                                dst.RemoveAt(dst.Count - 1);
                                instructionsEliminated += 2;
                            }
                            else
                            {
                                dst.Add(ins);
                            }
                            continue;
                        }
                        if (prev.OpCode == OpCode.SWAP)
                        {
                            dst[^1] = ins.CloneWith(opCode: OpCode.NIP);
                            instructionsEliminated++;
                            continue;
                        }
                        if (prev.OpCode == OpCode.TUCK)
                        {
                            dst[^1] = ins.CloneWith(opCode: OpCode.SWAP);
                            instructionsEliminated++;
                            continue;
                        }
                        if (dst.Count >= 2 &&
                            dst[^2].OpCode == OpCode.DUP &&
                            (prev.OpCode is OpCode.REVERSEITEMS or OpCode.CLEARITEMS ||
                             (IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out _, out bool midIsStore, out _) &&
                              midIsStore)))
                        {
                            // DUP; STLOC/STARG/STSFLD/REVERSEITEMS/CLEARITEMS; DROP -> middle op directly.
                            dst.RemoveAt(dst.Count - 2);
                            instructionsEliminated += 2;
                            continue;
                        }
                        if (dst.Count >= 3 &&
                            IsReorderablePurePush(dst[^3].OpCode) &&
                            dst[^2].OpCode == OpCode.SWAP &&
                            IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out _, out bool swapStore, out _) &&
                            swapStore)
                        {
                            // PurePush; SWAP; STLOC/STARG/STSFLD; DROP -> STLOC/STARG/STSFLD.
                            dst.RemoveRange(dst.Count - 3, 2);
                            instructionsEliminated += 3;
                            continue;
                        }
                        if (dst.Count >= 3 &&
                            dst[^3].OpCode == OpCode.DUP &&
                            dst[^2].OpCode is OpCode.INC or OpCode.DEC or OpCode.NEGATE or OpCode.INVERT or OpCode.ABS or OpCode.SIGN or OpCode.NOT or OpCode.NZ &&
                            IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out _, out bool postIncStore, out _) &&
                            postIncStore)
                        {
                            // Post-increment/decrement statement pattern: DUP; INC/DEC; STLOC/STARG/STSFLD; DROP -> INC/DEC; STLOC/STARG/STSFLD.
                            dst.RemoveAt(dst.Count - 3);
                            instructionsEliminated += 2;
                            continue;
                        }
                    }

                    // Intra-block STLOC k; LDLOC k -> DUP; STLOC k ONLY when it either eliminates the sole read
                    // of slot k (exposing the whole slot for compaction) or replaces a 2-byte LDLOC (slot >= 7).
                    if (IrOpStackEffect.TryDecodeSlotAccess(prev.OpCode, prev.Operand.Span, out var prevKind, out bool prevStore, out int prevSlot) &&
                        prevKind == IrSlotKind.Local && prevStore &&
                        IrOpStackEffect.TryDecodeSlotAccess(op, ins.Operand.Span, out var curKind, out bool curStore, out int curSlot) &&
                        curKind == IrSlotKind.Local && !curStore && prevSlot == curSlot)
                    {
                        bool worthForwarding = prevSlot >= 7 ||
                            (prevSlot >= 0 && prevSlot < localReadCounts.Length && localReadCounts[prevSlot] == 1);
                        bool precededByDupOrDepth = dst.Count >= 2 && dst[^2].OpCode is OpCode.DUP or OpCode.DEPTH;
                        if (worthForwarding && !precededByDupOrDepth)
                        {
                            dst.RemoveAt(dst.Count - 1);
                            dst.Add(new IrInstruction(0, prev.Offset, OpCode.DUP) { SourceLocation = prev.SourceLocation });
                            dst.Add(prev);
                            rewritten = true;
                            continue;
                        }
                    }

                    // Constant unary folding, empty collection opcodes, and binary/algebraic folding on integer push.
                    if (IrOpStackEffect.TryDecodePushInteger(prev.OpCode, prev.Operand.Span, out BigInteger unaryConst))
                    {
                        if (unaryConst.IsZero)
                        {
                            OpCode? emptyCollectionOp = op switch
                            {
                                OpCode.PACK or OpCode.NEWARRAY => OpCode.NEWARRAY0,
                                OpCode.PACKSTRUCT or OpCode.NEWSTRUCT => OpCode.NEWSTRUCT0,
                                OpCode.PACKMAP => OpCode.NEWMAP,
                                _ => null,
                            };
                            if (emptyCollectionOp.HasValue)
                            {
                                dst[^1] = prev.CloneWith(opCode: emptyCollectionOp.Value, operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated++;
                                continue;
                            }

                            if (op == OpCode.NUMNOTEQUAL)
                            {
                                dst[^1] = prev.CloneWith(opCode: OpCode.NZ, operand: ReadOnlyMemory<byte>.Empty);
                                instructionsEliminated++;
                                continue;
                            }
                            if (op == OpCode.NUMEQUAL)
                            {
                                if (i + 1 < src.Count && src[i + 1].OpCode == OpCode.NOT)
                                {
                                    // PUSH0; NUMEQUAL; NOT -> NZ.
                                    dst[^1] = prev.CloneWith(opCode: OpCode.NZ, operand: ReadOnlyMemory<byte>.Empty);
                                    instructionsEliminated += 2;
                                    i++;
                                    continue;
                                }

                                // PUSH0; NUMEQUAL -> NZ; NOT (cheaper in both eras and unlocks NOT; JMPIF -> JMPIFNOT).
                                dst[^1] = prev.CloneWith(opCode: OpCode.NZ, operand: ReadOnlyMemory<byte>.Empty);
                                dst.Add(ins.CloneWith(opCode: OpCode.NOT, operand: ReadOnlyMemory<byte>.Empty));
                                rewritten = true;
                                continue;
                            }
                        }

                        if (op == OpCode.NZ)
                        {
                            dst[^1] = prev.CloneWith(
                                opCode: unaryConst != BigInteger.Zero ? OpCode.PUSHT : OpCode.PUSHF,
                                operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }

                        if (op == OpCode.NOT)
                        {
                            dst[^1] = prev.CloneWith(
                                opCode: unaryConst.IsZero ? OpCode.PUSHT : OpCode.PUSHF,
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
                            OpCode.SIZE => IrOpStackEffect.GetSignedIntegerByteSize(unaryConst),
                            _ => null,
                        };

                        if (foldedUnary.HasValue &&
                            IrOpStackEffect.TryEncodePushInteger(foldedUnary.Value, out OpCode newPushOp, out ReadOnlyMemory<byte> newOperand) &&
                            newOperand.Length <= prev.Operand.Length + 1)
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
                                OpCode.DIV when !unaryConst.IsZero => BigInteger.Divide(leftConst, unaryConst),
                                OpCode.MOD when !unaryConst.IsZero => BigInteger.Remainder(leftConst, unaryConst),
                                OpCode.AND => leftConst & unaryConst,
                                OpCode.OR => leftConst | unaryConst,
                                OpCode.XOR => leftConst ^ unaryConst,
                                OpCode.MIN => BigInteger.Min(leftConst, unaryConst),
                                OpCode.MAX => BigInteger.Max(leftConst, unaryConst),
                                OpCode.SHL when unaryConst >= BigInteger.Zero && unaryConst <= 256 => leftConst << (int)unaryConst,
                                OpCode.SHR when unaryConst >= BigInteger.Zero && unaryConst <= 256 => leftConst >> (int)unaryConst,
                                _ => null,
                            };

                            // A short shift can expand to a 33-byte PUSHINT256. Count the two
                            // opcodes saved by folding when comparing the encoded operands.
                            if (foldedBin.HasValue &&
                                IrOpStackEffect.TryEncodePushInteger(foldedBin.Value, out OpCode binPushOp, out ReadOnlyMemory<byte> binOperand) &&
                                binOperand.Length <= dst[^2].Operand.Length + prev.Operand.Length + 2)
                            {
                                IrInstruction first = dst[^2];
                                dst.RemoveAt(dst.Count - 1);
                                dst[^1] = first.CloneWith(opCode: binPushOp, operand: binOperand);
                                instructionsEliminated++;
                                continue;
                            }
                        }

                        // Unconditionally sound NeoVM strength reductions (equivalent across all stack item types).
                        if (unaryConst == BigInteger.One && op is OpCode.ADD or OpCode.SUB)
                        {
                            dst[^1] = ins.CloneWith(
                                opCode: op == OpCode.ADD ? OpCode.INC : OpCode.DEC,
                                operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }
                        if (unaryConst == BigInteger.MinusOne && op is OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.XOR)
                        {
                            OpCode reducedOp = op switch
                            {
                                OpCode.ADD => OpCode.DEC,
                                OpCode.SUB => OpCode.INC,
                                OpCode.MUL or OpCode.DIV => OpCode.NEGATE,
                                _ => OpCode.INVERT,
                            };
                            dst[^1] = ins.CloneWith(opCode: reducedOp, operand: ReadOnlyMemory<byte>.Empty);
                            instructionsEliminated++;
                            continue;
                        }

                        // Type-safe algebraic identities on proven Integer left operand.
                        var binInputs = flow.GetConsumedValues(ins);
                        if (binInputs.Count == 2 && binInputs[0].Kind == IrValueKind.Integer)
                        {
                            if (unaryConst == BigInteger.Zero && op is OpCode.ADD or OpCode.SUB or OpCode.OR or OpCode.XOR or OpCode.SHL or OpCode.SHR)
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
            InitSlotsEliminated: 0,
            InstructionsRewritten: rewritten ? Math.Max(instructionsRewritten, 1) : 0);

        if (!rewritten && !report.HasChanges)
            return (function, default);

        return (IrOptimizer.RebuildFunction(function, blocks, function.HasInitSlot, function.LocalSlotCount, function.Locals), report);
    }

}
