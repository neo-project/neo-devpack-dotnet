// Copyright (C) 2015-2026 The Neo Project.
//
// IrBasicBlock.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Collections.Generic;

namespace Neo.Compiler.IR;

/// <summary>
/// Single-entry, single-exit basic block within an <see cref="IrFunction"/> control-flow graph.
/// </summary>
public sealed class IrBasicBlock
{
    private readonly List<IrControlFlowEdge> _outgoingEdges = [];
    private readonly List<int> _predecessorBlockIds = [];

    public IrBasicBlock(
        int id,
        int startOffset,
        int endOffset,
        IReadOnlyList<IrInstruction> instructions,
        bool isEntryBlock = false)
    {
        if (instructions is null || instructions.Count == 0)
            throw new ArgumentException("A basic block must contain at least one instruction.", nameof(instructions));

        Id = id;
        StartOffset = startOffset;
        EndOffset = endOffset;
        Instructions = instructions;
        IsEntryBlock = isEntryBlock;
    }

    public int Id { get; }
    public int StartOffset { get; }
    public int EndOffset { get; }
    public IReadOnlyList<IrInstruction> Instructions { get; }
    public bool IsEntryBlock { get; }
    public bool IsCatchHandlerEntry { get; internal set; }
    public bool IsFinallyHandlerEntry { get; internal set; }
    public IReadOnlyList<IrControlFlowEdge> OutgoingEdges => _outgoingEdges;
    public IReadOnlyList<int> PredecessorBlockIds => _predecessorBlockIds;
    public IrInstruction Terminator => Instructions[^1];

    public void AddEdge(IrControlFlowEdge edge)
    {
        if (!_outgoingEdges.Contains(edge))
            _outgoingEdges.Add(edge);
    }

    internal void AddPredecessor(int predecessorBlockId)
    {
        if (!_predecessorBlockIds.Contains(predecessorBlockId))
            _predecessorBlockIds.Add(predecessorBlockId);
    }
}
