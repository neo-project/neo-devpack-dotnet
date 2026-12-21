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

    public static IrValueKind FromContractParameterType(ContractParameterType type) => type switch
    {
        ContractParameterType.Boolean => IrValueKind.Boolean,
        ContractParameterType.Integer => IrValueKind.Integer,
        ContractParameterType.ByteArray or
        ContractParameterType.String or
        ContractParameterType.Hash160 or
        ContractParameterType.Hash256 or
        ContractParameterType.PublicKey or
        ContractParameterType.Signature => IrValueKind.ByteString,
        ContractParameterType.Array => IrValueKind.Array,
        ContractParameterType.Map => IrValueKind.Map,
        ContractParameterType.InteropInterface => IrValueKind.InteropInterface,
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

/// <summary>
/// Closed signed integer interval <c>[Min, Max]</c> within NeoVM's 32-byte signed integer domain.
/// </summary>
public readonly record struct IrIntRange(BigInteger Min, BigInteger Max)
{
    public static readonly BigInteger NeoVmMin = -(BigInteger.One << 255);
    public static readonly BigInteger NeoVmMax = (BigInteger.One << 255) - BigInteger.One;
    public static readonly IrIntRange Full = new(NeoVmMin, NeoVmMax);
    public static readonly IrIntRange Int32 = new(int.MinValue, int.MaxValue);
    public static readonly IrIntRange NonNegativeInt32 = new(BigInteger.Zero, int.MaxValue);

    public bool IsConstant => Min == Max;

    public static IrIntRange Exact(BigInteger value) => new(value, value);

    public static IrIntRange? ClampToNeoVm(BigInteger min, BigInteger max)
    {
        BigInteger lo = BigInteger.Max(min, NeoVmMin);
        BigInteger hi = BigInteger.Min(max, NeoVmMax);
        return lo <= hi ? new IrIntRange(lo, hi) : null;
    }

    public IrIntRange Join(IrIntRange other)
        => new(BigInteger.Min(Min, other.Min), BigInteger.Max(Max, other.Max));

    public IrIntRange WidenJoin(IrIntRange incoming)
    {
        BigInteger nextMin = incoming.Min < Min ? WidenDown(incoming.Min) : Min;
        BigInteger nextMax = incoming.Max > Max ? WidenUp(incoming.Max) : Max;
        return new IrIntRange(nextMin, nextMax);
    }

    public IrIntRange? Intersect(IrIntRange other)
    {
        BigInteger lo = BigInteger.Max(Min, other.Min);
        BigInteger hi = BigInteger.Min(Max, other.Max);
        return lo <= hi ? new IrIntRange(lo, hi) : null;
    }

    public IrIntRange ToByteSizeRange()
    {
        int minBytes = IrOpStackEffect.GetSignedIntegerByteSize(Min);
        int maxBytes = IrOpStackEffect.GetSignedIntegerByteSize(Max);
        int lo = (Min <= BigInteger.Zero && Max >= BigInteger.Zero) ? 0 : Math.Min(minBytes, maxBytes);
        int hi = Math.Max(minBytes, maxBytes);
        return new IrIntRange(lo, hi);
    }

    public static IrIntRange? FromMaxByteSize(int maxBytes)
    {
        if (maxBytes < 0)
            return null;
        if (maxBytes == 0)
            return new IrIntRange(BigInteger.Zero, BigInteger.Zero);
        if (maxBytes >= 32)
            return Full;
        BigInteger limit = BigInteger.One << (maxBytes * 8 - 1);
        return new IrIntRange(-limit, limit - BigInteger.One);
    }

    private static BigInteger WidenDown(BigInteger value)
    {
        if (value >= BigInteger.Zero) return BigInteger.Zero;
        if (value >= int.MinValue) return int.MinValue;
        if (value >= long.MinValue) return long.MinValue;
        return NeoVmMin;
    }

    private static BigInteger WidenUp(BigInteger value)
    {
        if (value <= BigInteger.Zero) return BigInteger.Zero;
        if (value <= int.MaxValue) return int.MaxValue;
        if (value <= long.MaxValue) return long.MaxValue;
        return NeoVmMax;
    }

    public override string ToString() => $"[{Min}..{Max}]";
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
    bool CompareToSize = false)
{
    public IrBranchPredicate Negate() => this with
    {
        Kind = Kind switch
        {
            IrBranchPredicateKind.IsNull => IrBranchPredicateKind.IsNotNull,
            IrBranchPredicateKind.IsNotNull => IrBranchPredicateKind.IsNull,
            IrBranchPredicateKind.IntEqual => IrBranchPredicateKind.IntNotEqual,
            IrBranchPredicateKind.IntNotEqual => IrBranchPredicateKind.IntEqual,
            IrBranchPredicateKind.IntLessThan => IrBranchPredicateKind.IntGreaterOrEqual,
            IrBranchPredicateKind.IntLessOrEqual => IrBranchPredicateKind.IntGreaterThan,
            IrBranchPredicateKind.IntGreaterThan => IrBranchPredicateKind.IntLessOrEqual,
            _ => IrBranchPredicateKind.IntLessThan,
        }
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
    internal IrSlotRef? SourceSlot { get; init; }
    internal int? SizeOfValueId { get; init; }
    internal IrSlotRef? SizeOfSlot { get; init; }
    internal IrBranchPredicate? Predicate { get; init; }

    public bool IsKnownNonNull => KnownNonNull || (Kind != IrValueKind.Unknown && Kind != IrValueKind.Null);

    public IrIntRange? EffectiveIntRange => IntConstant.HasValue ? IrIntRange.Exact(IntConstant.Value) : IntRange;

    internal IrStackValue StripBlockLocalMetadata()
    {
        if (SourceSlot is null && SizeOfValueId is null && SizeOfSlot is null && Predicate is null)
            return this;
        return this with
        {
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
        if (IntRange is { } range && (range.Min > BigInteger.Zero || range.Max < BigInteger.Zero))
        {
            truthy = true;
            return true;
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
public readonly record struct IrBlockStackPhi(int BlockId, int StackDepthIndex, IrStackValue Value);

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
    internal LocationInformation? SourceLocation { get; init; }

    public override string ToString()
        => $"{FunctionName} [bb{BlockId} @0x{InstructionOffset:X4} {OpCode}]: {Message}";
}

/// <summary>
/// Summarizes structural, algebraic, conversion, inlining, slot, and script-size optimizations applied by <see cref="IrOptimizer"/>.
/// </summary>
public readonly record struct IrOptimizationReport(
    int UnreachableFunctionsRemoved,
    int UnreachableBlocksRemoved,
    int BlocksCoalesced,
    int BranchesSimplified,
    int InstructionsEliminated,
    int RedundantConversionsRemoved,
    int DeadLocalStoresRemoved,
    int LocalSlotsCompacted,
    int InitSlotsEliminated,
    int CallsInlined = 0,
    int ScriptBytesBefore = 0,
    int ScriptBytesAfter = 0,
    int InstructionsBefore = 0,
    int InstructionsAfter = 0,
    int FunctionsBefore = 0,
    int FunctionsAfter = 0,
    int MethodTokensBefore = 0,
    int MethodTokensAfter = 0)
{
    public bool HasChanges =>
        UnreachableFunctionsRemoved > 0 ||
        UnreachableBlocksRemoved > 0 ||
        BlocksCoalesced > 0 ||
        BranchesSimplified > 0 ||
        InstructionsEliminated > 0 ||
        RedundantConversionsRemoved > 0 ||
        DeadLocalStoresRemoved > 0 ||
        LocalSlotsCompacted > 0 ||
        InitSlotsEliminated > 0 ||
        CallsInlined > 0;

    public int ScriptBytesSaved => ScriptBytesBefore - ScriptBytesAfter;

    public int NetInstructionsSaved => InstructionsBefore - InstructionsAfter;

    public double ScriptByteReductionPercent =>
        ScriptBytesBefore > 0 ? 100.0 * ScriptBytesSaved / ScriptBytesBefore : 0.0;

    public static IrOptimizationReport operator +(IrOptimizationReport a, IrOptimizationReport b) => new(
        a.UnreachableFunctionsRemoved + b.UnreachableFunctionsRemoved,
        a.UnreachableBlocksRemoved + b.UnreachableBlocksRemoved,
        a.BlocksCoalesced + b.BlocksCoalesced,
        a.BranchesSimplified + b.BranchesSimplified,
        a.InstructionsEliminated + b.InstructionsEliminated,
        a.RedundantConversionsRemoved + b.RedundantConversionsRemoved,
        a.DeadLocalStoresRemoved + b.DeadLocalStoresRemoved,
        a.LocalSlotsCompacted + b.LocalSlotsCompacted,
        a.InitSlotsEliminated + b.InitSlotsEliminated,
        a.CallsInlined + b.CallsInlined);

    public string FormatSummary()
    {
        if (!HasChanges)
            return "no changes";

        System.Collections.Generic.List<string> parts = [];
        if (UnreachableFunctionsRemoved > 0) parts.Add($"{UnreachableFunctionsRemoved} dead function(s)");
        if (CallsInlined > 0) parts.Add($"{CallsInlined} call(s) inlined");
        if (UnreachableBlocksRemoved > 0) parts.Add($"{UnreachableBlocksRemoved} dead block(s)");
        if (BlocksCoalesced > 0) parts.Add($"{BlocksCoalesced} block(s) coalesced");
        if (BranchesSimplified > 0) parts.Add($"{BranchesSimplified} branch(es) simplified");
        if (InstructionsEliminated > 0) parts.Add($"{InstructionsEliminated} instruction(s) eliminated");
        if (RedundantConversionsRemoved > 0) parts.Add($"{RedundantConversionsRemoved} conversion(s) removed");
        if (DeadLocalStoresRemoved > 0) parts.Add($"{DeadLocalStoresRemoved} dead store(s)");
        if (LocalSlotsCompacted > 0) parts.Add($"{LocalSlotsCompacted} local slot(s) compacted");
        if (InitSlotsEliminated > 0) parts.Add($"{InitSlotsEliminated} INITSLOT(s) removed");
        if (MethodTokensBefore > MethodTokensAfter) parts.Add($"{MethodTokensBefore - MethodTokensAfter} token(s) pruned");
        return string.Join(", ", parts);
    }

    public string FormatMetricsSummary(bool verified = false)
    {
        string verifyTag = verified ? ", verified (0 NC5002)" : string.Empty;
        if (ScriptBytesBefore > 0)
        {
            int delta = ScriptBytesAfter - ScriptBytesBefore;
            double pct = 100.0 * delta / ScriptBytesBefore;
            string instrPart = InstructionsBefore > 0
                ? string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    ", {0} -> {1} instrs ({2:+#;-#;0})",
                    InstructionsBefore,
                    InstructionsAfter,
                    InstructionsAfter - InstructionsBefore)
                : string.Empty;
            string details = HasChanges ? $" | {FormatSummary()}" : string.Empty;
            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0} -> {1} bytes ({2:+#;-#;0} B, {3:+0.0;-0.0;0.0}%){4}{5}{6}",
                ScriptBytesBefore,
                ScriptBytesAfter,
                delta,
                pct,
                instrPart,
                verifyTag,
                details);
        }

        return HasChanges
            ? $"{FormatSummary()}{verifyTag}"
            : $"no changes{verifyTag}";
    }
}
