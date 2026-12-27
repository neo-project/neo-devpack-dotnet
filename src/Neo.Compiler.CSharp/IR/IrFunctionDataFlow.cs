// Copyright (C) 2015-2026 The Neo Project.
//
// IrFunctionDataFlow.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Holds Stack-SSA value definitions, consumed inputs, block-entry stack phi nodes, and Def-Use maps for an <see cref="IrFunction"/>.
/// </summary>
public sealed class IrFunctionDataFlow
{
    private readonly Dictionary<int, IReadOnlyList<IrStackValue>> _consumedByInstructionIndex;
    private readonly Dictionary<int, IReadOnlyList<IrStackValue>> _producedByInstructionIndex;
    private readonly Dictionary<int, IReadOnlyList<IrBlockStackPhi>> _phisByBlockId;
    private readonly Dictionary<int, List<IrInstruction>> _usesByValueId;
    private readonly HashSet<int> _phiUsedValueIds;
    private readonly Dictionary<int, int> _entryStackDepthByBlockId;

    internal IrFunctionDataFlow(
        IrFunction function,
        Dictionary<int, IReadOnlyList<IrStackValue>> consumedByInstructionIndex,
        Dictionary<int, IReadOnlyList<IrStackValue>> producedByInstructionIndex,
        Dictionary<int, IReadOnlyList<IrBlockStackPhi>> phisByBlockId,
        Dictionary<int, List<IrInstruction>> usesByValueId,
        HashSet<int> phiUsedValueIds,
        Dictionary<int, int> entryStackDepthByBlockId)
    {
        Function = function;
        _consumedByInstructionIndex = consumedByInstructionIndex;
        _producedByInstructionIndex = producedByInstructionIndex;
        _phisByBlockId = phisByBlockId;
        _usesByValueId = usesByValueId;
        _phiUsedValueIds = phiUsedValueIds;
        _entryStackDepthByBlockId = entryStackDepthByBlockId;
    }

    public IrFunction Function { get; }

    internal int? GetBlockEntryStackDepth(int blockId)
        => _entryStackDepthByBlockId.TryGetValue(blockId, out int depth) ? depth : null;

    public IReadOnlyList<IrStackValue> GetConsumedValues(IrInstruction instruction)
        => _consumedByInstructionIndex.TryGetValue(instruction.Index, out var list) ? list : [];

    public IReadOnlyList<IrStackValue> GetProducedValues(IrInstruction instruction)
        => _producedByInstructionIndex.TryGetValue(instruction.Index, out var list) ? list : [];

    public IReadOnlyList<IrBlockStackPhi> GetBlockPhis(int blockId)
        => _phisByBlockId.TryGetValue(blockId, out var list) ? list : [];

    public IReadOnlyList<IrInstruction> GetUses(int valueId)
        => _usesByValueId.TryGetValue(valueId, out var list) ? list : [];

    public bool HasPhiUse(int valueId)
        => _phiUsedValueIds.Contains(valueId);

    internal bool IsInstructionReachable(IrInstruction instruction)
        => _consumedByInstructionIndex.ContainsKey(instruction.Index);

    /// <summary>
    /// Infers the common non-null NeoVM <see cref="IrValueKind"/> returned by every reachable <c>RET</c>
    /// in <see cref="Function"/>, or <see cref="IrValueKind.Unknown"/> when void, dynamic, or heterogeneous.
    /// </summary>
    public IrValueKind InferReturnValueKind()
    {
        if (!Function.ReturnsValue)
            return IrValueKind.Unknown;

        bool sawRet = false;
        IrValueKind inferred = IrValueKind.Unknown;

        foreach (IrBasicBlock block in Function.BasicBlocks)
        {
            if (block.Instructions.Count == 0)
                continue;

            IrInstruction term = block.Terminator;
            if (!_consumedByInstructionIndex.TryGetValue(term.Index, out var consumed))
                continue;

            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is not null &&
                block.OutgoingEdges.Count == 0)
            {
                return IrValueKind.Unknown;
            }

            if (term.OpCode != OpCode.RET)
                continue;

            if (consumed.Count != 1 || consumed[0].Kind == IrValueKind.Unknown)
                return IrValueKind.Unknown;

            if (!sawRet)
            {
                inferred = consumed[0].Kind;
                sawRet = true;
            }
            else
            {
                inferred = inferred.Meet(consumed[0].Kind);
                if (inferred == IrValueKind.Unknown)
                    return IrValueKind.Unknown;
            }
        }

        return sawRet ? inferred : IrValueKind.Unknown;
    }
}

/// <summary>
/// Abstract type, constant, and signed-integer range summary held in a local or argument slot during <see cref="IrDataFlow"/> analysis.
/// </summary>
internal readonly record struct IrSlotValue(
    IrValueKind Kind,
    BigInteger? IntConstant = null,
    bool? BoolConstant = null,
    IrIntRange? IntRange = null,
    bool KnownNonNull = false,
    IrByteStringConstant? ByteStringConstant = null,
    IrFunction? PointerTarget = null,
    ulong ObjectVtableSlotsMask = 0)
{
    public static readonly IrSlotValue Unknown = new(IrValueKind.Unknown);
    public static readonly IrSlotValue Null = new(IrValueKind.Null);

    public bool IsKnownNonNull => KnownNonNull || (Kind != IrValueKind.Unknown && Kind != IrValueKind.Null);

    public IrIntRange? EffectiveIntRange => IntConstant.HasValue ? IrIntRange.Exact(IntConstant.Value) : IntRange;

    public static IrSlotValue FromStackValue(IrStackValue value)
    {
        BigInteger? intConst = value.Kind == IrValueKind.Integer ? value.IntConstant : null;
        IrIntRange? intRange = !intConst.HasValue && value.Kind is IrValueKind.Integer or IrValueKind.Unknown ? value.IntRange : null;
        bool? boolConst = value.Kind == IrValueKind.Boolean ? value.BoolConstant : null;
        IrByteStringConstant? bsConst = value.Kind == IrValueKind.ByteString ? value.ByteStringConstant : null;
        IrFunction? ptrTarget = value.Kind == IrValueKind.Pointer ? value.PointerTarget : null;
        ulong vtableMask = value.Kind is IrValueKind.Array or IrValueKind.Struct ? value.ObjectVtableSlotsMask : 0;
        bool nonNull = value.Kind == IrValueKind.Unknown && value.IsKnownNonNull;
        return new IrSlotValue(value.Kind, intConst, boolConst, intRange, nonNull, bsConst, ptrTarget, vtableMask);
    }

    public IrSlotValue Meet(IrSlotValue other, bool widen = false)
    {
        IrValueKind metKind = Kind.Meet(other.Kind);
        BigInteger? metInt = metKind == IrValueKind.Integer && IntConstant.HasValue && IntConstant == other.IntConstant
            ? IntConstant
            : null;
        IrIntRange? metRange = null;
        if (metKind is IrValueKind.Integer or IrValueKind.Unknown && !metInt.HasValue &&
            EffectiveIntRange is { } r1 && other.EffectiveIntRange is { } r2)
        {
            IrIntRange joined = widen ? r1.WidenJoin(r2) : r1.Join(r2);
            if (metKind == IrValueKind.Integer && joined.IsConstant)
                metInt = joined.Min;
            else
                metRange = joined;
        }
        bool? metBool = metKind == IrValueKind.Boolean && BoolConstant.HasValue && BoolConstant == other.BoolConstant
            ? BoolConstant
            : null;
        IrByteStringConstant? metBs = metKind == IrValueKind.ByteString && ByteStringConstant.HasValue && ByteStringConstant == other.ByteStringConstant
            ? ByteStringConstant
            : null;
        IrFunction? metPtr = metKind == IrValueKind.Pointer && PointerTarget is not null && ReferenceEquals(PointerTarget, other.PointerTarget)
            ? PointerTarget
            : null;
        ulong metVtableMask = metKind is IrValueKind.Array or IrValueKind.Struct &&
            ObjectVtableSlotsMask != 0 && other.ObjectVtableSlotsMask != 0
            ? ObjectVtableSlotsMask | other.ObjectVtableSlotsMask
            : 0;
        bool metNonNull = metKind == IrValueKind.Unknown && IsKnownNonNull && other.IsKnownNonNull;
        return new IrSlotValue(metKind, metInt, metBool, metRange, metNonNull, metBs, metPtr, metVtableMask);
    }
}

