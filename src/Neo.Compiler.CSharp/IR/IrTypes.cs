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

using Microsoft.CodeAnalysis;
using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Numerics;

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
    OutlinedHelper,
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
}

/// <summary>
/// Abstract NeoVM evaluation-stack value type lattice used by <see cref="IrDataFlow"/> and <see cref="IrOptimizer"/>.
/// </summary>
public enum IrValueKind
{
    Unknown = 0,
    Null,
    Boolean,
    Integer,
    ByteString,
    Buffer,
    Array,
    Struct,
    Map,
    Pointer,
    InteropInterface,
}

public static class IrValueKindExtensions
{
    public static IrValueKind Meet(this IrValueKind left, IrValueKind right)
        => left == right ? left : IrValueKind.Unknown;

    public static IrValueKind FromStackItemType(StackItemType type) => type switch
    {
        StackItemType.Boolean => IrValueKind.Boolean,
        StackItemType.Integer => IrValueKind.Integer,
        StackItemType.ByteString => IrValueKind.ByteString,
        StackItemType.Buffer => IrValueKind.Buffer,
        StackItemType.Array => IrValueKind.Array,
        StackItemType.Struct => IrValueKind.Struct,
        StackItemType.Map => IrValueKind.Map,
        StackItemType.Pointer => IrValueKind.Pointer,
        StackItemType.InteropInterface => IrValueKind.InteropInterface,
        _ => IrValueKind.Unknown,
    };

    /// <summary>
    /// Maps a Roslyn <see cref="ITypeSymbol"/> to a sound, non-null runtime NeoVM <see cref="IrValueKind"/>.
    /// Reference types, <see cref="System.Nullable{T}"/>, and <c>byte[]</c> return <see cref="IrValueKind.Unknown"/>
    /// because they may evaluate to <c>StackItem.Null</c> or <c>Buffer</c> at runtime.
    /// </summary>
    internal static IrValueKind FromRoslynType(ITypeSymbol? type)
    {
        if (type is null)
            return IrValueKind.Unknown;

        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return IrValueKind.Unknown;

        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                return IrValueKind.Boolean;
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_IntPtr:
            case SpecialType.System_UIntPtr:
            case SpecialType.System_Char:
                return IrValueKind.Integer;
        }

        if (type.TypeKind == TypeKind.Enum)
            return IrValueKind.Integer;

        if (type is INamedTypeSymbol named &&
            named.Name == nameof(BigInteger) &&
            named.ContainingNamespace?.ToDisplayString() == "System.Numerics")
        {
            return IrValueKind.Integer;
        }

        if (type.IsTupleType ||
            (type.IsStructArray() &&
             !string.Equals(type.ContainingAssembly?.Name, "Neo.SmartContract.Framework", StringComparison.Ordinal)))
        {
            return IrValueKind.Struct;
        }

        return IrValueKind.Unknown;
    }
}


internal readonly struct IrByteStringConstant : IEquatable<IrByteStringConstant>
{
    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly int _hashCode;

    public IrByteStringConstant(ReadOnlyMemory<byte> bytes)
    {
        _bytes = bytes;
        HashCode hc = new();
        hc.Add(bytes.Length);
        hc.AddBytes(bytes.Span);
        _hashCode = hc.ToHashCode();
    }

    public ReadOnlyMemory<byte> Bytes => _bytes;
    public int Length => _bytes.Length;

    public bool Equals(IrByteStringConstant other)
        => _hashCode == other._hashCode && _bytes.Span.SequenceEqual(other._bytes.Span);

    public override bool Equals(object? obj) => obj is IrByteStringConstant other && Equals(other);
    public override int GetHashCode() => _hashCode;
    public static bool operator ==(IrByteStringConstant left, IrByteStringConstant right) => left.Equals(right);
    public static bool operator !=(IrByteStringConstant left, IrByteStringConstant right) => !left.Equals(right);
}

internal readonly record struct IrSlotRef(IrSlotKind Kind, int Index, int Generation);

internal enum IrBranchPredicateKind
{
    IsNull,
    IsNotNull,
    IsType,
    IsNotType,
    IntEqual,
    IntNotEqual,
    IntLessThan,
    IntLessOrEqual,
    IntGreaterThan,
    IntGreaterOrEqual,
}

internal readonly record struct IrBranchPredicate(
    IrBranchPredicateKind Kind,
    IrSlotRef? TargetSlot,
    int? TargetValueId,
    IrIntRange? CompareRange = null,
    bool CompareToSize = false,
    IrValueKind TargetKind = IrValueKind.Unknown,
    bool NonNullProven = true,
    bool NegatedNonNullProven = true)
{
    public IrBranchPredicate Negate() => this with
    {
        Kind = Kind switch
        {
            IrBranchPredicateKind.IsNull => IrBranchPredicateKind.IsNotNull,
            IrBranchPredicateKind.IsNotNull => IrBranchPredicateKind.IsNull,
            IrBranchPredicateKind.IsType => IrBranchPredicateKind.IsNotType,
            IrBranchPredicateKind.IsNotType => IrBranchPredicateKind.IsType,
            IrBranchPredicateKind.IntEqual => IrBranchPredicateKind.IntNotEqual,
            IrBranchPredicateKind.IntNotEqual => IrBranchPredicateKind.IntEqual,
            IrBranchPredicateKind.IntLessThan => IrBranchPredicateKind.IntGreaterOrEqual,
            IrBranchPredicateKind.IntLessOrEqual => IrBranchPredicateKind.IntGreaterThan,
            IrBranchPredicateKind.IntGreaterThan => IrBranchPredicateKind.IntLessOrEqual,
            _ => IrBranchPredicateKind.IntLessThan,
        },
        NonNullProven = NegatedNonNullProven,
        NegatedNonNullProven = NonNullProven,
    };
}

/// <summary>
/// Represents an SSA stack value produced either by an <see cref="IrInstruction"/> or a block-entry stack phi join.
/// </summary>
public readonly record struct IrStackValue(
    int Id,
    IrValueKind Kind,
    BigInteger? IntConstant = null,
    bool? BoolConstant = null,
    int? DefiningInstructionIndex = null,
    int? PhiBlockId = null,
    IrIntRange? IntRange = null,
    bool KnownNonNull = false)
{
    internal IrByteStringConstant? ByteStringConstant { get; init; }
    internal IrFunction? PointerTarget { get; init; }
    internal int? LoadedStaticSlot { get; init; }
    internal ulong ObjectVtableSlotsMask { get; init; }
    internal IrSlotRef? SourceSlot { get; init; }
    internal int? SizeOfValueId { get; init; }
    internal IrSlotRef? SizeOfSlot { get; init; }
    internal IrBranchPredicate? Predicate { get; init; }

    public bool IsKnownNonNull => KnownNonNull || (Kind != IrValueKind.Unknown && Kind != IrValueKind.Null);

    public IrIntRange? EffectiveIntRange => IntConstant.HasValue ? IrIntRange.Exact(IntConstant.Value) : IntRange;

    internal IrStackValue StripBlockLocalMetadata()
    {
        if (LoadedStaticSlot is null && SourceSlot is null && SizeOfValueId is null && SizeOfSlot is null && Predicate is null)
            return this;
        return this with
        {
            LoadedStaticSlot = null,
            SourceSlot = null,
            SizeOfValueId = null,
            SizeOfSlot = null,
            Predicate = null,
        };
    }

    public bool TryGetTruthiness(out bool truthy)
    {
        if (BoolConstant.HasValue)
        {
            truthy = BoolConstant.Value;
            return true;
        }
        if (IntConstant.HasValue)
        {
            truthy = IntConstant.Value != BigInteger.Zero;
            return true;
        }
        if (IntRange is { } range)
        {
            if (range.Min > BigInteger.Zero || range.Max < BigInteger.Zero)
            {
                truthy = true;
                return true;
            }
            if (range.Min.IsZero && range.Max.IsZero)
            {
                truthy = false;
                return true;
            }
        }
        if (Kind == IrValueKind.Null)
        {
            truthy = false;
            return true;
        }
        truthy = false;
        return false;
    }

    public override string ToString()
    {
        string suffix = BoolConstant.HasValue
            ? $"({(BoolConstant.Value ? "true" : "false")})"
            : IntConstant.HasValue
                ? $"({IntConstant.Value})"
                : IntRange.HasValue
                    ? IntRange.Value.ToString()
                    : string.Empty;
        return $"%v{Id}:{Kind}{suffix}";
    }
}

/// <summary>
/// Block-entry SSA stack parameter merging stack position <see cref="StackDepthIndex"/> across predecessors.
/// </summary>
public readonly record struct IrBlockStackPhi(int BlockId, int StackDepthIndex, IrStackValue Value)
{
    public System.Collections.Generic.IReadOnlyList<int> IncomingValueIds { get; init; } = [];
}

/// <summary>
/// Describes the evaluation-stack call contract of a direct, interop, token, or indirect call site.
/// For <see cref="OpCode.CALLA"/>, <see cref="ArgumentCount"/> excludes the target pointer popped from the top of the stack.
/// </summary>
public readonly record struct IrCallSignature(
    int ArgumentCount,
    bool ReturnsValue,
    IrValueKind ReturnValueKind = IrValueKind.Unknown);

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
