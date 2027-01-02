// Copyright (C) 2015-2026 The Neo Project.
//
// MirTypes.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Neo.Compiler.MIR;

internal enum MirIntWidth : byte
{
    None = 0,
    SByte,
    Byte,
    Int16,
    UInt16,
    Char,
    Int32,
    UInt32,
    Int64,
    UInt64,
    BigInt,
}

internal enum MirTypeKind : byte
{
    Void,
    Bool,
    Int,
    String,
    Bytes,
    ByteString,
    Array,
    Null,
    Aggregate,
    Unknown,
}

internal sealed class MirType : IEquatable<MirType>
{
    public static readonly MirType Void = new(MirTypeKind.Void);
    public static readonly MirType Bool = new(MirTypeKind.Bool);
    public static readonly MirType String = new(MirTypeKind.String);
    public static readonly MirType Bytes = new(MirTypeKind.Bytes);
    public static readonly MirType ByteString = new(MirTypeKind.ByteString);
    public static readonly MirType Null = new(MirTypeKind.Null);
    public static readonly MirType Unknown = new(MirTypeKind.Unknown);
    public static readonly MirType BigInt = new(MirTypeKind.Int, MirIntWidth.BigInt);
    public static readonly MirType Int32 = new(MirTypeKind.Int, MirIntWidth.Int32);
    public static readonly MirType UInt32 = new(MirTypeKind.Int, MirIntWidth.UInt32);
    public static readonly MirType Int64 = new(MirTypeKind.Int, MirIntWidth.Int64);
    public static readonly MirType UInt64 = new(MirTypeKind.Int, MirIntWidth.UInt64);
    public static readonly MirType Byte = new(MirTypeKind.Int, MirIntWidth.Byte);
    public static readonly MirType SByte = new(MirTypeKind.Int, MirIntWidth.SByte);
    public static readonly MirType Int16 = new(MirTypeKind.Int, MirIntWidth.Int16);
    public static readonly MirType UInt16 = new(MirTypeKind.Int, MirIntWidth.UInt16);
    public static readonly MirType Char = new(MirTypeKind.Int, MirIntWidth.Char);

    private MirType(
        MirTypeKind kind,
        MirIntWidth intWidth = MirIntWidth.None,
        MirType[]? fields = null,
        string? name = null,
        MirType? elementType = null)
    {
        Kind = kind;
        IntWidth = intWidth;
        Fields = fields ?? [];
        Name = name;
        ElementType = elementType;
    }

    public MirTypeKind Kind { get; }
    public MirIntWidth IntWidth { get; }
    public IReadOnlyList<MirType> Fields { get; }
    public string? Name { get; }
    public MirType? ElementType { get; }
    public bool IsScalar => Kind is
        MirTypeKind.Bool or MirTypeKind.Int or MirTypeKind.String or
        MirTypeKind.Bytes or MirTypeKind.ByteString or MirTypeKind.Array or
        MirTypeKind.Null or MirTypeKind.Unknown;
    public bool IsAggregate => Kind == MirTypeKind.Aggregate;

    public static MirType FromIntWidth(MirIntWidth width) => width switch
    {
        MirIntWidth.SByte => SByte,
        MirIntWidth.Byte => Byte,
        MirIntWidth.Int16 => Int16,
        MirIntWidth.UInt16 => UInt16,
        MirIntWidth.Char => Char,
        MirIntWidth.Int32 => Int32,
        MirIntWidth.UInt32 => UInt32,
        MirIntWidth.Int64 => Int64,
        MirIntWidth.UInt64 => UInt64,
        MirIntWidth.BigInt => BigInt,
        _ => Unknown,
    };

    public static MirType Aggregate(string name, MirType[] fields) => new(MirTypeKind.Aggregate, MirIntWidth.None, fields, name);

    public static MirType ArrayOf(MirType elem) => new(MirTypeKind.Array, MirIntWidth.None, elementType: elem);

    public static bool TryGetIntRange(MirIntWidth width, out BigInteger min, out BigInteger max, out BigInteger mask)
    {
        switch (width)
        {
            case MirIntWidth.SByte:
                min = sbyte.MinValue; max = sbyte.MaxValue; mask = 0xff; return true;
            case MirIntWidth.Byte:
                min = byte.MinValue; max = byte.MaxValue; mask = 0xff; return true;
            case MirIntWidth.Int16:
                min = short.MinValue; max = short.MaxValue; mask = 0xffff; return true;
            case MirIntWidth.UInt16:
            case MirIntWidth.Char:
                min = ushort.MinValue; max = ushort.MaxValue; mask = 0xffff; return true;
            case MirIntWidth.Int32:
                min = int.MinValue; max = int.MaxValue; mask = 0xffffffff; return true;
            case MirIntWidth.UInt32:
                min = uint.MinValue; max = uint.MaxValue; mask = 0xffffffff; return true;
            case MirIntWidth.Int64:
                min = long.MinValue; max = long.MaxValue; mask = 0xffffffffffffffff; return true;
            case MirIntWidth.UInt64:
                min = ulong.MinValue; max = ulong.MaxValue; mask = 0xffffffffffffffff; return true;
            default:
                min = default; max = default; mask = default; return false;
        }
    }

    public static bool IsUnsigned(MirIntWidth width) =>
        width is MirIntWidth.Byte or MirIntWidth.UInt16 or MirIntWidth.Char or MirIntWidth.UInt32 or MirIntWidth.UInt64;

    public static bool IsWideningInt(MirIntWidth src, MirIntWidth dst)
    {
        if (src == MirIntWidth.None || dst == MirIntWidth.None)
            return false;
        if (dst == MirIntWidth.BigInt)
            return true;
        if (src == MirIntWidth.BigInt || src == MirIntWidth.Char || dst == MirIntWidth.Char)
            return false;
        return TryGetIntRange(src, out BigInteger sMin, out BigInteger sMax, out _) &&
            TryGetIntRange(dst, out BigInteger dMin, out BigInteger dMax, out _) &&
            sMin >= dMin && sMax <= dMax;
    }

    public static bool TryGetUnsignedShiftMask(MirIntWidth width, out BigInteger mask)
    {
        switch (width)
        {
            case MirIntWidth.SByte:
            case MirIntWidth.Int16:
            case MirIntWidth.Int32:
                mask = uint.MaxValue;
                return true;
            case MirIntWidth.Int64:
                mask = ulong.MaxValue;
                return true;
            default:
                mask = default;
                return false;
        }
    }

    public static bool TryFromRoslyn(ITypeSymbol? symbol, out MirType type) =>
        TryFromRoslyn(symbol, allowAggregate: true, out type);

    private static bool TryFromRoslyn(ITypeSymbol? symbol, bool allowAggregate, out MirType type)
    {
        type = Unknown;
        if (symbol is null)
            return false;

        if (symbol.SpecialType == SpecialType.System_Void)
        {
            type = Void;
            return true;
        }
        if (symbol.SpecialType == SpecialType.System_Boolean)
        {
            type = Bool;
            return true;
        }
        if (symbol.SpecialType == SpecialType.System_String)
        {
            type = String;
            return true;
        }
        if (symbol.SpecialType == SpecialType.System_Object)
        {
            type = Unknown;
            return true;
        }
        if (symbol is IArrayTypeSymbol { Rank: 1 } arrSym)
        {
            if (arrSym.ElementType.SpecialType == SpecialType.System_Byte)
            {
                type = Bytes;
                return true;
            }
            if (TryFromRoslyn(arrSym.ElementType, allowAggregate: false, out MirType elemType) && elemType.IsScalar)
            {
                type = ArrayOf(elemType);
                return true;
            }
            return false;
        }
        string? ns = symbol.ContainingNamespace?.ToDisplayString();
        if (ns == "Neo.SmartContract.Framework" &&
            symbol.Name is "ByteString" or "UInt160" or "UInt256" or "ECPoint")
        {
            type = ByteString;
            return true;
        }
        if (ns == "Neo.SmartContract.Framework.Services" &&
            symbol.Name is "StorageContext" or "StorageMap")
        {
            type = Unknown;
            return true;
        }
        if (symbol.TypeKind == TypeKind.Enum && symbol is INamedTypeSymbol { EnumUnderlyingType: not null } enumSym)
            return TryFromRoslyn(enumSym.EnumUnderlyingType, allowAggregate: false, out type);

        switch (symbol.SpecialType)
        {
            case SpecialType.System_SByte: type = SByte; return true;
            case SpecialType.System_Byte: type = Byte; return true;
            case SpecialType.System_Int16: type = Int16; return true;
            case SpecialType.System_UInt16: type = UInt16; return true;
            case SpecialType.System_Char: type = Char; return true;
            case SpecialType.System_Int32: type = Int32; return true;
            case SpecialType.System_UInt32: type = UInt32; return true;
            case SpecialType.System_Int64: type = Int64; return true;
            case SpecialType.System_UInt64: type = UInt64; return true;
        }

        if (symbol.Name == "BigInteger" && symbol.ContainingNamespace?.ToDisplayString() == "System.Numerics")
        {
            type = BigInt;
            return true;
        }

        // Array elements and aggregate fields must be scalar. Reject a nested
        // aggregate before walking its fields, including back through an array.
        if (allowAggregate && symbol is INamedTypeSymbol { IsValueType: true } named &&
            symbol.SpecialType == SpecialType.None &&
            named.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
        {
            if (named.IsTupleType)
            {
                var fields = new MirType[named.TupleElements.Length];
                for (int i = 0; i < named.TupleElements.Length; i++)
                {
                    if (!TryFromRoslyn(named.TupleElements[i].Type, allowAggregate: false, out MirType elemType) || !elemType.IsScalar)
                        return false;
                    fields[i] = elemType;
                }
                type = Aggregate($"({string.Join(",", fields.Select(static f => f.ToString()))})", fields);
                return true;
            }

            if (named.TypeKind == TypeKind.Struct)
            {
                IFieldSymbol[] instanceFields = named.GetFields();
                if (instanceFields.Length == 0 || instanceFields.Length > 32)
                    return false;
                var fields = new MirType[instanceFields.Length];
                for (int i = 0; i < instanceFields.Length; i++)
                {
                    if (!TryFromRoslyn(instanceFields[i].Type, allowAggregate: false, out MirType fieldType) || !fieldType.IsScalar)
                        return false;
                    fields[i] = fieldType;
                }
                type = Aggregate(named.Name, fields);
                return true;
            }
        }

        return false;
    }

    public bool Equals(MirType? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || Kind != other.Kind || IntWidth != other.IntWidth) return false;
        if (Kind == MirTypeKind.Array)
            return ElementType is not null && ElementType.Equals(other.ElementType);
        if (Kind != MirTypeKind.Aggregate) return true;
        if (Fields.Count != other.Fields.Count) return false;
        for (int i = 0; i < Fields.Count; i++)
            if (!Fields[i].Equals(other.Fields[i])) return false;
        return string.Equals(Name, other.Name, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is MirType other && Equals(other);

    public override int GetHashCode()
    {
        HashCode hc = new();
        hc.Add(Kind);
        hc.Add(IntWidth);
        hc.Add(Name, StringComparer.Ordinal);
        hc.Add(ElementType);
        foreach (MirType f in Fields)
            hc.Add(f);
        return hc.ToHashCode();
    }

    public override string ToString() => Kind switch
    {
        MirTypeKind.Void => "void",
        MirTypeKind.Bool => "bool",
        MirTypeKind.Int => IntWidth.ToString(),
        MirTypeKind.String => "string",
        MirTypeKind.Bytes => "bytes",
        MirTypeKind.ByteString => "bytestring",
        MirTypeKind.Array => $"{ElementType}[]",
        MirTypeKind.Null => "null",
        MirTypeKind.Aggregate => Name ?? "struct",
        _ => "any",
    };
}

internal readonly record struct MirConst(MirType Type, object? Value)
{
    public static MirConst Null => new(MirType.Null, null);
    public static MirConst FromBool(bool value) => new(MirType.Bool, value);
    public static MirConst FromInt(BigInteger value, MirIntWidth width) => new(MirType.FromIntWidth(width), value);
    public static MirConst FromString(string value) => new(MirType.String, value);
    public static MirConst FromByteString(string value) => new(MirType.ByteString, value);

    public static MirConst DefaultFor(MirType type) => type.Kind switch
    {
        MirTypeKind.Bool => FromBool(false),
        MirTypeKind.Int => FromInt(BigInteger.Zero, type.IntWidth),
        _ => Null,
    };

    public override string ToString() => Value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        BigInteger bi => bi.ToString(CultureInfo.InvariantCulture),
        string s => $"\"{s}\"",
        _ => Convert.ToString(Value, CultureInfo.InvariantCulture) ?? "null",
    };
}

internal enum MirOp : byte
{
    Const,
    Param,
    LoadLocal,
    StoreLocal,
    Phi,
    Copy,

    Add,
    Sub,
    Mul,
    Div,
    Mod,
    And,
    Or,
    Xor,
    Shl,
    Shr,
    UShr,

    Eq,
    Ne,
    Lt,
    Le,
    Gt,
    Ge,

    Neg,
    Not,
    BitNot,
    Convert,

    AllocAggregate,
    CopyAggregate,
    FieldGet,
    FieldSet,

    Len,
    ElemGet,
    ElemSet,

    CallDirect,
    CallExtern,

    Br,
    BrIf,
    Ret,
    Throw,
}

internal sealed class MirLocal(int id, string name, MirType type, ILocalSymbol? symbol = null)
{
    public int Id { get; } = id;
    public string Name { get; } = name;
    public MirType Type { get; } = type;
    public ILocalSymbol? Symbol { get; } = symbol;
    public bool IsAggregate => Type.IsAggregate;
}

internal sealed class MirInst
{
    public int Result { get; set; } = -1;
    public MirOp Op { get; set; }
    public MirType Type { get; set; } = MirType.Void;
    public List<int> Args { get; } = [];
    public List<int> PhiBlocks { get; } = [];
    public MirConst? ConstValue { get; set; }
    public int LocalId { get; set; } = -1;
    public int ParamIndex { get; set; } = -1;
    public int FieldIndex { get; set; } = -1;
    public MirIntWidth CastWidth { get; set; }
    public bool IsChecked { get; set; }
    public bool SkipDivOverflow { get; set; }
    public bool SkipDivZero { get; set; }
    public bool SkipRangeCheck { get; set; }
    public IMethodSymbol? CalleeSymbol { get; set; }
    public int TrueBlock { get; set; } = -1;
    public int FalseBlock { get; set; } = -1;
    public LocationInformation? Location { get; set; }

    public bool IsTerminator => Op is MirOp.Br or MirOp.BrIf or MirOp.Ret or MirOp.Throw;
    public bool HasResult => Result >= 0;

    // Unchecked signed negation returns the original stack item at the width minimum.
    public bool MayPreserveMinimum => Op == MirOp.Neg && !SkipRangeCheck && !IsChecked &&
        Type.IntWidth is MirIntWidth.Int32 or MirIntWidth.Int64;

    // A declared parameter type does not prove the runtime stack item type.
    public bool ProducesScalar => !MayPreserveMinimum && Type.Kind is MirTypeKind.Int or MirTypeKind.Bool &&
        Op is MirOp.Const or MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Div or MirOp.Mod
            or MirOp.Eq or MirOp.Ne or MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge
            or MirOp.Not or MirOp.Neg or MirOp.BitNot;

    public bool HasScalarInputs(Dictionary<int, MirInst> definitions, HashSet<int>? converted = null)
    {
        foreach (int arg in Args)
            if (converted?.Contains(arg) != true &&
                (!definitions.TryGetValue(arg, out var operand) || !operand.ProducesScalar))
                return false;
        return Args.Count != 0;
    }

    // The VM checks intermediate integer sizes before fixed-width narrowing.
    private bool HasBoundedResult => Op switch
    {
        MirOp.Const => ConstValue?.Value is BigInteger n && n >= long.MinValue && n <= ulong.MaxValue,
        MirOp.Add or MirOp.Sub or MirOp.Mul => !SkipRangeCheck && Type.Kind == MirTypeKind.Int &&
            Type.IntWidth is not (MirIntWidth.None or MirIntWidth.BigInt),
        _ => ProducesScalar && Type.Kind == MirTypeKind.Bool
    };

    public bool MayFaultOnInput(Dictionary<int, MirInst> definitions)
    {
        if (Op is MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Neg or MirOp.Shl)
        {
            foreach (int arg in Args)
                if (!definitions.TryGetValue(arg, out var operand) || !operand.HasBoundedResult)
                    return true;
        }
        return Op is MirOp.Div or MirOp.Mod or MirOp.Shr or MirOp.UShr or MirOp.Convert or
            MirOp.And or MirOp.Or or MirOp.Xor or MirOp.Not or MirOp.BitNot or
            MirOp.Eq or MirOp.Ne or MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge &&
            !HasScalarInputs(definitions);
    }

    public bool IsPure => Op is
        MirOp.Const or MirOp.Param or MirOp.Phi or MirOp.Copy or
        MirOp.And or MirOp.Or or MirOp.Xor or
        MirOp.Eq or MirOp.Ne or MirOp.Lt or MirOp.Le or MirOp.Gt or MirOp.Ge or
        MirOp.Not or MirOp.BitNot or
        MirOp.FieldGet ||
        (Op == MirOp.Convert && SkipRangeCheck) ||
        (Op is MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Neg or MirOp.Convert && !IsChecked);
}

internal sealed class MirBlock(int id)
{
    public int Id { get; set; } = id;
    public List<MirInst> Insts { get; } = [];
    public List<int> Preds { get; } = [];
    public List<int> Succs { get; } = [];

    // An argument declared as bytes or a string may be a mutable VM collection.
    // Calls and stores may change its length or contents through an alias.
    public bool MayMutateStorage => Insts.Exists(static i =>
        i.Op is MirOp.CallDirect or MirOp.CallExtern or MirOp.ElemSet or MirOp.FieldSet);

    public MirInst? Terminator => Insts.Count > 0 && Insts[^1].IsTerminator ? Insts[^1] : null;
}

internal sealed class MirFunction(
    string name,
    MirType returnType,
    IReadOnlyList<MirType> paramTypes,
    IReadOnlyList<string> paramNames)
{
    private int _nextBlockId;

    public string Name { get; } = name;
    public MirType ReturnType { get; } = returnType;
    public IReadOnlyList<MirType> ParamTypes { get; } = paramTypes;
    public IReadOnlyList<string> ParamNames { get; } = paramNames;
    public List<MirLocal> Locals { get; } = [];
    public List<MirBlock> Blocks { get; } = [];
    public int NextValueId { get; set; }
    public bool IsCheckedDefault { get; set; }

    public int NewValue() => NextValueId++;

    public MirBlock NewBlock()
    {
        // Pruning leaves gaps in the IDs before critical edges are split.
        var block = new MirBlock(_nextBlockId++);
        Blocks.Add(block);
        return block;
    }

    public MirLocal NewLocal(string name, MirType type, ILocalSymbol? symbol = null)
    {
        var local = new MirLocal(Locals.Count, name, type, symbol);
        Locals.Add(local);
        return local;
    }

    public void RebuildCfgEdges()
    {
        foreach (MirBlock b in Blocks)
        {
            b.Preds.Clear();
            b.Succs.Clear();
        }
        Dictionary<int, MirBlock> map = [];
        foreach (MirBlock b in Blocks)
            map[b.Id] = b;

        foreach (MirBlock b in Blocks)
        {
            MirInst? term = b.Terminator;
            if (term is null)
                continue;
            if (term.Op == MirOp.Br && map.TryGetValue(term.TrueBlock, out MirBlock? target))
                AddEdge(b, target);
            else if (term.Op == MirOp.BrIf)
            {
                if (map.TryGetValue(term.TrueBlock, out MirBlock? tb))
                    AddEdge(b, tb);
                if (term.FalseBlock != term.TrueBlock && map.TryGetValue(term.FalseBlock, out MirBlock? fb))
                    AddEdge(b, fb);
            }
        }
    }

    private static void AddEdge(MirBlock from, MirBlock to)
    {
        if (!from.Succs.Contains(to.Id))
            from.Succs.Add(to.Id);
        if (!to.Preds.Contains(from.Id))
            to.Preds.Add(from.Id);
    }

    public string Print()
    {
        StringBuilder sb = new();
        sb.Append($"fn {Name}(");
        for (int i = 0; i < ParamTypes.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append($"{ParamNames[i]}: {ParamTypes[i]}");
        }
        sb.Append($") -> {ReturnType}\n");
        foreach (MirLocal l in Locals)
            sb.Append($"  local l{l.Id} {l.Name}: {l.Type}\n");
        foreach (MirBlock b in Blocks)
        {
            sb.Append($"bb{b.Id}:\n");
            foreach (MirInst ins in b.Insts)
            {
                sb.Append("  ");
                if (ins.HasResult)
                    sb.Append($"v{ins.Result}: {ins.Type} = ");
                sb.Append(ins.Op.ToString());
                if (ins.IsChecked)
                    sb.Append(".chk");
                switch (ins.Op)
                {
                    case MirOp.Const:
                        sb.Append($" {ins.ConstValue}");
                        break;
                    case MirOp.Param:
                        sb.Append($" p{ins.ParamIndex}");
                        break;
                    case MirOp.LoadLocal:
                        sb.Append($" l{ins.LocalId}");
                        break;
                    case MirOp.StoreLocal:
                        sb.Append($" l{ins.LocalId}, v{ins.Args[0]}");
                        break;
                    case MirOp.Phi:
                        sb.Append(' ');
                        for (int i = 0; i < ins.Args.Count; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append($"[bb{ins.PhiBlocks[i]}: v{ins.Args[i]}]");
                        }
                        break;
                    case MirOp.Convert:
                        sb.Append($" {ins.CastWidth} v{ins.Args[0]}");
                        break;
                    case MirOp.FieldGet:
                        sb.Append($" v{ins.Args[0]}.{ins.FieldIndex}");
                        break;
                    case MirOp.FieldSet:
                        sb.Append($" v{ins.Args[0]}.{ins.FieldIndex} = v{ins.Args[1]}");
                        break;
                    case MirOp.Len:
                        sb.Append($" v{ins.Args[0]}");
                        break;
                    case MirOp.ElemGet:
                        sb.Append($" v{ins.Args[0]}[v{ins.Args[1]}]");
                        break;
                    case MirOp.ElemSet:
                        sb.Append($" v{ins.Args[0]}[v{ins.Args[1]}] = v{ins.Args[2]}");
                        break;
                    case MirOp.CallDirect:
                    case MirOp.CallExtern:
                        sb.Append($" {ins.CalleeSymbol?.Name}(");
                        for (int i = 0; i < ins.Args.Count; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append($"v{ins.Args[i]}");
                        }
                        sb.Append(')');
                        break;
                    case MirOp.Br:
                        sb.Append($" bb{ins.TrueBlock}");
                        break;
                    case MirOp.BrIf:
                        sb.Append($" v{ins.Args[0]}, bb{ins.TrueBlock}, bb{ins.FalseBlock}");
                        break;
                    case MirOp.Ret:
                        if (ins.Args.Count > 0)
                            sb.Append($" v{ins.Args[0]}");
                        break;
                    default:
                        if (ins.Args.Count > 0)
                        {
                            sb.Append(' ');
                            for (int i = 0; i < ins.Args.Count; i++)
                            {
                                if (i > 0) sb.Append(", ");
                                sb.Append($"v{ins.Args[i]}");
                            }
                        }
                        break;
                }
                sb.Append('\n');
            }
        }
        return sb.ToString();
    }
}
