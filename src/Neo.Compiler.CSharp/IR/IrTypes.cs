// Copyright (C) 2015-2026 The Neo Project.
//
// IrTypes.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using Neo.VM;

namespace Neo.Compiler.IR;

/// <summary>
/// Categorizes the origin and calling model of an <see cref="IrFunction"/> inside an <see cref="IrModule"/>.
/// </summary>
public enum IrFunctionKind
{
    Ordinary,
    StaticInitializer,
    AbiForwarder,
    ContextualLambda,
    ByRefAlias,
}

/// <summary>
/// Identifies which NeoVM slot bank a load or store instruction accesses.
/// </summary>
public enum IrSlotKind
{
    Local,
    Argument,
    Static,
}

/// <summary>
/// Classifies a control-flow edge connecting two <see cref="IrBasicBlock"/> nodes.
/// </summary>
public enum IrEdgeKind
{
    FallThrough,
    UnconditionalBranch,
    ConditionalTrue,
    ConditionalFalse,
    TryCatch,
    TryFinally,
    EndTryResume,
    TailJump,
}

/// <summary>
/// Describes the evaluation-stack call contract of a direct, interop, token, or indirect call site.
/// For <see cref="OpCode.CALLA"/>, <see cref="ArgumentCount"/> excludes the target pointer popped from the top of the stack.
/// </summary>
public readonly record struct IrCallSignature(int ArgumentCount, bool ReturnsValue);

/// <summary>
/// Captures symbol-level metadata for a NeoVM parameter, local variable, or static field slot.
/// </summary>
public readonly record struct IrSlotDescriptor(string Name, byte Index, ContractParameterType ParameterType);

/// <summary>
/// Represents the evaluation-stack pop/push effect of a NeoVM instruction.
/// </summary>
public readonly record struct IrStackEffect(int PopCount, int PushCount, bool IsDynamic = false, bool ClearsStack = false)
{
    public int NetDelta => PushCount - PopCount;
}

/// <summary>
/// Directed control-flow edge from a basic block to <see cref="TargetBlockId"/> within the same <see cref="IrFunction"/>.
/// </summary>
public readonly record struct IrControlFlowEdge(int TargetBlockId, IrEdgeKind Kind);

/// <summary>
/// Diagnostic emitted by <see cref="IrStackVerifier"/> when an IR function violates stack or slot invariants.
/// </summary>
public readonly record struct IrVerificationDiagnostic(
    string FunctionName,
    int BlockId,
    int InstructionOffset,
    OpCode OpCode,
    string Message)
{
    public override string ToString()
        => $"{FunctionName} [bb{BlockId} @0x{InstructionOffset:X4} {OpCode}]: {Message}";
}
