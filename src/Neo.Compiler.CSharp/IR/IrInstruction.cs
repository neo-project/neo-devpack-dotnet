// Copyright (C) 2015-2026 The Neo Project.
//
// IrInstruction.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System;

namespace Neo.Compiler.IR;

/// <summary>
/// Typed intermediate-representation node for a single NeoVM instruction inside an <see cref="IrBasicBlock"/>.
/// Preserves resolved branch/exception target offsets, intra-contract call edges, static call signatures,
/// and source sequence-point locations for round-trip lowering.
/// </summary>
public sealed class IrInstruction
{
    public IrInstruction(
        int index,
        int offset,
        OpCode opCode,
        ReadOnlyMemory<byte> operand = default,
        int? branchTargetOffset = null,
        int? secondaryBranchTargetOffset = null,
        IrCallSignature? callSignature = null,
        string? interopMethodName = null)
    {
        Index = index;
        Offset = offset;
        OpCode = opCode;
        Operand = operand;
        BranchTargetOffset = branchTargetOffset;
        SecondaryBranchTargetOffset = secondaryBranchTargetOffset;
        CallSignature = callSignature;
        InteropMethodName = interopMethodName;
    }

    public int Index { get; }
    public int Offset { get; }
    public OpCode OpCode { get; }
    public ReadOnlyMemory<byte> Operand { get; }

    /// <summary>
    /// Primary target byte offset for branches, direct calls, <c>PUSHA</c>, <c>ENDTRY</c>, or <c>TRY</c> catch handlers.
    /// </summary>
    public int? BranchTargetOffset { get; }

    /// <summary>
    /// Secondary target byte offset for <c>TRY</c> / <c>TRY_L</c> finally handlers, when present.
    /// </summary>
    public int? SecondaryBranchTargetOffset { get; }

    /// <summary>
    /// Resolved intra-contract target function for <c>CALL</c>, <c>CALL_L</c>, <c>PUSHA</c>, or ABI forwarder tail jumps.
    /// </summary>
    public IrFunction? TargetFunction { get; internal set; }

    /// <summary>
    /// Resolved stack call contract for <c>CALL</c>, <c>CALL_L</c>, <c>CALLA</c>, <c>CALLT</c>, and <c>SYSCALL</c>.
    /// </summary>
    public IrCallSignature? CallSignature { get; internal set; }

    /// <summary>
    /// Resolved interop service name (for <c>SYSCALL</c>) or contract method token name (for <c>CALLT</c>).
    /// </summary>
    public string? InteropMethodName { get; }

    /// <summary>
    /// Original compiler debug sequence-point information preserved across IR optimizations and lowering.
    /// </summary>
    internal LocationInformation? SourceLocation { get; init; }

    internal IrInstruction CloneWith(
        int? index = null,
        int? offset = null,
        OpCode? opCode = null,
        ReadOnlyMemory<byte>? operand = null,
        int? branchTargetOffset = null,
        bool clearBranchTarget = false,
        int? secondaryBranchTargetOffset = null,
        bool clearSecondaryBranchTarget = false,
        LocationInformation? sourceLocation = null,
        bool overrideSourceLocation = false)
    {
        return new IrInstruction(
            index ?? Index,
            offset ?? Offset,
            opCode ?? OpCode,
            operand ?? Operand,
            clearBranchTarget ? null : (branchTargetOffset ?? BranchTargetOffset),
            clearSecondaryBranchTarget ? null : (secondaryBranchTargetOffset ?? SecondaryBranchTargetOffset),
            CallSignature,
            InteropMethodName)
        {
            TargetFunction = TargetFunction,
            SourceLocation = overrideSourceLocation ? sourceLocation : (sourceLocation ?? SourceLocation),
        };
    }
}
