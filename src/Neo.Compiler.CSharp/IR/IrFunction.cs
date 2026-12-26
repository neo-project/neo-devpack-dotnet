// Copyright (C) 2015-2026 The Neo Project.
//
// IrFunction.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using System;
using System.Collections.Generic;

namespace Neo.Compiler.IR;

/// <summary>
/// Represents a compiled method, static initializer, lambda, by-ref alias, or ABI forwarder as a typed CFG.
/// </summary>
public sealed class IrFunction
{
    private readonly Dictionary<int, IrBasicBlock> _blocksById = [];
    private readonly Dictionary<int, IrBasicBlock> _blocksByStartOffset = [];

    public IrFunction(
        string name,
        IrFunctionKind kind,
        int entryOffset,
        bool hasInitSlot,
        int localSlotCount,
        int parameterSlotCount,
        int entryStackDepth,
        bool returnsValue,
        ContractParameterType returnType,
        IReadOnlyList<IrBasicBlock> basicBlocks,
        IReadOnlyList<IrSlotDescriptor>? parameters = null,
        IReadOnlyList<IrSlotDescriptor>? locals = null,
        string? abiName = null,
        bool isExported = false,
        bool isSafe = false)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Function name cannot be empty.", nameof(name));
        if (basicBlocks is null || basicBlocks.Count == 0)
            throw new ArgumentException("An IR function must contain at least one basic block.", nameof(basicBlocks));

        Name = name;
        Kind = kind;
        EntryOffset = entryOffset;
        HasInitSlot = hasInitSlot;
        LocalSlotCount = localSlotCount;
        ParameterSlotCount = parameterSlotCount;
        EntryStackDepth = entryStackDepth;
        ReturnsValue = returnsValue;
        ReturnType = returnType;
        BasicBlocks = basicBlocks;
        Parameters = parameters ?? [];
        Locals = locals ?? [];
        AbiName = abiName;
        IsExported = isExported;
        IsSafe = isSafe;

        foreach (IrBasicBlock block in basicBlocks)
        {
            if (!_blocksById.TryAdd(block.Id, block))
                throw new ArgumentException($"Duplicate basic block id {block.Id} in function '{name}'.", nameof(basicBlocks));
            if (!_blocksByStartOffset.TryAdd(block.StartOffset, block))
                throw new ArgumentException($"Duplicate basic block start offset 0x{block.StartOffset:X4} in function '{name}'.", nameof(basicBlocks));
        }

        foreach (IrBasicBlock block in basicBlocks)
        {
            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (_blocksById.TryGetValue(edge.TargetBlockId, out IrBasicBlock? target))
                {
                    target.AddPredecessor(block.Id);
                    if (edge.Kind == IrEdgeKind.TryCatch)
                        target.IsCatchHandlerEntry = true;
                    else if (edge.Kind == IrEdgeKind.TryFinally)
                        target.IsFinallyHandlerEntry = true;
                }
            }
        }
    }

    public string Name { get; }
    public string? AbiName { get; }
    public bool IsExported { get; }
    public bool IsSafe { get; }
    public IrFunctionKind Kind { get; }
    public int EntryOffset { get; }
    public bool HasInitSlot { get; }
    public int LocalSlotCount { get; }
    public int ParameterSlotCount { get; }
    public int EntryStackDepth { get; }
    public bool ReturnsValue { get; }
    public ContractParameterType ReturnType { get; }
    public IReadOnlyList<IrSlotDescriptor> Parameters { get; }
    public IReadOnlyList<IrSlotDescriptor> Locals { get; }
    public IReadOnlyList<IrBasicBlock> BasicBlocks { get; }
    public IReadOnlyDictionary<int, IrBasicBlock> BlocksById => _blocksById;
    public IReadOnlyDictionary<int, IrBasicBlock> BlocksByStartOffset => _blocksByStartOffset;
    public IrBasicBlock EntryBlock => BasicBlocks[0];

    internal MethodConvert? SourceMethod { get; init; }
    internal IrValueKind ReturnValueKind { get; init; } = IrValueKind.Unknown;
    internal IReadOnlyDictionary<byte, byte>? LocalSlotRemap { get; init; }

    /// <summary>
    /// Computes Stack-SSA value definitions, uses, and NeoVM value types across all reachable blocks of this function.
    /// </summary>
    public IrFunctionDataFlow AnalyzeDataFlow()
        => IrDataFlow.Analyze(this);

    /// <summary>
    /// Computes the dominator tree, immediate dominators, and dominance frontiers for this function's CFG.
    /// </summary>
    public IrDominatorTree BuildDominatorTree()
        => IrDominatorTree.Build(this);

    /// <summary>
    /// Detects natural loops and per-block loop nesting depths from this function's dominator tree.
    /// </summary>
    public IrLoopInfo BuildLoopInfo()
        => IrLoopInfo.Build(this, BuildDominatorTree());
}
