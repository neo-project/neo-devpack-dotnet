// Copyright (C) 2015-2026 The Neo Project.
//
// IrOpStackEffect.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System;
using System.Buffers.Binary;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Provides NeoVM instruction classification, constant operand encoding/decoding, slot encoding/decoding,
/// branch inversion, and evaluation-stack effect specifications for NeoIR passes.
/// </summary>
public static class IrOpStackEffect
{
    public static bool IsConditionalBranch(OpCode opCode) => opCode switch
    {
        OpCode.JMPIF or OpCode.JMPIF_L or
        OpCode.JMPIFNOT or OpCode.JMPIFNOT_L or
        OpCode.JMPEQ or OpCode.JMPEQ_L or
        OpCode.JMPNE or OpCode.JMPNE_L or
        OpCode.JMPGT or OpCode.JMPGT_L or
        OpCode.JMPGE or OpCode.JMPGE_L or
        OpCode.JMPLT or OpCode.JMPLT_L or
        OpCode.JMPLE or OpCode.JMPLE_L => true,
        _ => false,
    };

    public static bool IsSinglePredicateBranch(OpCode opCode)
        => opCode is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L;

    public static bool IsRelationalBranch(OpCode opCode)
        => IsConditionalBranch(opCode) && !IsSinglePredicateBranch(opCode);

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="value"/> fits within NeoVM's 32-byte signed integer range.
    /// </summary>
    internal static bool FitsNeoVmInteger(BigInteger value)
        => value.GetByteCount() <= 32;

    /// <summary>
    /// Returns the NeoVM <c>SIZE</c> (two's-complement byte length) of signed integer <paramref name="value"/>.
    /// Zero has size 0; non-zero integers have size <c>value.GetByteCount(isUnsigned: false)</c>.
    /// </summary>
    internal static int GetSignedIntegerByteSize(BigInteger value)
        => value.IsZero ? 0 : value.GetByteCount(isUnsigned: false);

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="opCode"/> pushes an immutable primitive literal
    /// (integer, boolean, null, or byte string) that can be safely duplicated without allocation aliasing.
    /// </summary>
    internal static bool IsImmutableLiteralPush(OpCode opCode)
        => (opCode is >= OpCode.PUSHINT8 and <= OpCode.PUSH16) && opCode != OpCode.PUSHA;

    /// <summary>
    /// Decodes the raw byte payload of a <c>PUSHDATA1</c>, <c>PUSHDATA2</c>, or <c>PUSHDATA4</c> instruction operand.
    /// </summary>
    public static bool TryDecodePushData(OpCode opCode, ReadOnlyMemory<byte> operand, out ReadOnlyMemory<byte> payload)
    {
        int prefixLength;
        int declaredLength;
        ReadOnlySpan<byte> span = operand.Span;

        switch (opCode)
        {
            case OpCode.PUSHDATA1 when span.Length >= 1:
                prefixLength = 1;
                declaredLength = span[0];
                break;
            case OpCode.PUSHDATA2 when span.Length >= 2:
                prefixLength = 2;
                declaredLength = BinaryPrimitives.ReadUInt16LittleEndian(span);
                break;
            case OpCode.PUSHDATA4 when span.Length >= 4:
                prefixLength = 4;
                declaredLength = BinaryPrimitives.ReadInt32LittleEndian(span);
                break;
            default:
                payload = default;
                return false;
        }

        if (declaredLength < 0 || span.Length - prefixLength != declaredLength)
        {
            payload = default;
            return false;
        }

        payload = operand[prefixLength..];
        return true;
    }

    public static bool TryInvertConditionalBranch(OpCode opCode, out OpCode inverted)
    {
        inverted = opCode switch
        {
            OpCode.JMPIF => OpCode.JMPIFNOT,
            OpCode.JMPIF_L => OpCode.JMPIFNOT_L,
            OpCode.JMPIFNOT => OpCode.JMPIF,
            OpCode.JMPIFNOT_L => OpCode.JMPIF_L,
            OpCode.JMPEQ => OpCode.JMPNE,
            OpCode.JMPEQ_L => OpCode.JMPNE_L,
            OpCode.JMPNE => OpCode.JMPEQ,
            OpCode.JMPNE_L => OpCode.JMPEQ_L,
            OpCode.JMPGT => OpCode.JMPLE,
            OpCode.JMPGT_L => OpCode.JMPLE_L,
            OpCode.JMPLE => OpCode.JMPGT,
            OpCode.JMPLE_L => OpCode.JMPGT_L,
            OpCode.JMPGE => OpCode.JMPLT,
            OpCode.JMPGE_L => OpCode.JMPLT_L,
            OpCode.JMPLT => OpCode.JMPGE,
            OpCode.JMPLT_L => OpCode.JMPGE_L,
            _ => OpCode.NOP,
        };
        return inverted != OpCode.NOP;
    }

    public static bool IsUnconditionalBranch(OpCode opCode)
        => opCode is OpCode.JMP or OpCode.JMP_L;

    public static bool IsDirectCall(OpCode opCode)
        => opCode is OpCode.CALL or OpCode.CALL_L;

    public static bool IsTry(OpCode opCode)
        => opCode is OpCode.TRY or OpCode.TRY_L;

    public static bool IsEndTry(OpCode opCode)
        => opCode is OpCode.ENDTRY or OpCode.ENDTRY_L;

    public static bool TerminatesSequentialFallThrough(OpCode opCode) => opCode switch
    {
        OpCode.JMP or OpCode.JMP_L or
        OpCode.RET or
        OpCode.THROW or
        OpCode.ABORT or OpCode.ABORTMSG or
        OpCode.ENDTRY or OpCode.ENDTRY_L or
        OpCode.ENDFINALLY => true,
        _ => false,
    };

    public static bool SplitsBasicBlockAfter(OpCode opCode)
        => TerminatesSequentialFallThrough(opCode) || IsConditionalBranch(opCode) || IsTry(opCode);

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="opCode"/> pops 0 items, pushes 1 item,
    /// has no side effects, and cannot fault when slot indices are valid.
    /// </summary>
    public static bool IsPureSinglePushProducer(OpCode opCode)
    {
        if (opCode is >= OpCode.PUSHINT8 and <= OpCode.PUSH16)
            return true;

        return opCode switch
        {
            OpCode.DEPTH or
            OpCode.NEWARRAY0 or
            OpCode.NEWSTRUCT0 or
            OpCode.NEWMAP or
            >= OpCode.LDSFLD0 and <= OpCode.LDSFLD or
            >= OpCode.LDLOC0 and <= OpCode.LDLOC or
            >= OpCode.LDARG0 and <= OpCode.LDARG => true,
            _ => false,
        };
    }

    public static bool TryEncodePushInteger(BigInteger value, out OpCode opCode, out ReadOnlyMemory<byte> operand)
    {
        if (value == BigInteger.MinusOne)
        {
            opCode = OpCode.PUSHM1;
            operand = ReadOnlyMemory<byte>.Empty;
            return true;
        }

        if (value >= BigInteger.Zero && value <= 16)
        {
            opCode = (OpCode)((int)OpCode.PUSH0 + (int)value);
            operand = ReadOnlyMemory<byte>.Empty;
            return true;
        }

        int byteCount = value.GetByteCount(isUnsigned: false);
        int targetWidth = byteCount switch
        {
            <= 1 => 1,
            <= 2 => 2,
            <= 4 => 4,
            <= 8 => 8,
            <= 16 => 16,
            <= 32 => 32,
            _ => 0,
        };

        if (targetWidth == 0)
        {
            opCode = default;
            operand = default;
            return false;
        }

        byte[] buffer = new byte[targetWidth];
        if (value.Sign < 0)
            Array.Fill(buffer, (byte)0xFF);
        value.TryWriteBytes(buffer, out _, isUnsigned: false, isBigEndian: false);

        opCode = targetWidth switch
        {
            1 => OpCode.PUSHINT8,
            2 => OpCode.PUSHINT16,
            4 => OpCode.PUSHINT32,
            8 => OpCode.PUSHINT64,
            16 => OpCode.PUSHINT128,
            _ => OpCode.PUSHINT256,
        };
        operand = buffer;
        return true;
    }

    public static (OpCode OpCode, ReadOnlyMemory<byte> Operand) EncodeSlotAccess(IrSlotKind kind, bool isStore, byte slotIndex)
    {
        if (slotIndex <= 6)
        {
            OpCode compact = (kind, isStore) switch
            {
                (IrSlotKind.Local, false) => OpCode.LDLOC0 + slotIndex,
                (IrSlotKind.Local, true) => OpCode.STLOC0 + slotIndex,
                (IrSlotKind.Argument, false) => OpCode.LDARG0 + slotIndex,
                (IrSlotKind.Argument, true) => OpCode.STARG0 + slotIndex,
                (IrSlotKind.Static, false) => OpCode.LDSFLD0 + slotIndex,
                _ => OpCode.STSFLD0 + slotIndex,
            };
            return (compact, ReadOnlyMemory<byte>.Empty);
        }

        OpCode wide = (kind, isStore) switch
        {
            (IrSlotKind.Local, false) => OpCode.LDLOC,
            (IrSlotKind.Local, true) => OpCode.STLOC,
            (IrSlotKind.Argument, false) => OpCode.LDARG,
            (IrSlotKind.Argument, true) => OpCode.STARG,
            (IrSlotKind.Static, false) => OpCode.LDSFLD,
            _ => OpCode.STSFLD,
        };
        return (wide, new byte[] { slotIndex });
    }

    public static bool TryDecodePushInteger(OpCode opCode, ReadOnlySpan<byte> operand, out BigInteger value)
    {
        if (opCode == OpCode.PUSHM1)
        {
            value = BigInteger.MinusOne;
            return true;
        }

        if (opCode >= OpCode.PUSH0 && opCode <= OpCode.PUSH16)
        {
            value = (int)(opCode - OpCode.PUSH0);
            return true;
        }

        int expectedBytes = opCode switch
        {
            OpCode.PUSHINT8 => 1,
            OpCode.PUSHINT16 => 2,
            OpCode.PUSHINT32 => 4,
            OpCode.PUSHINT64 => 8,
            OpCode.PUSHINT128 => 16,
            OpCode.PUSHINT256 => 32,
            _ => 0,
        };

        if (expectedBytes > 0 && operand.Length >= expectedBytes)
        {
            value = new BigInteger(operand[..expectedBytes], isUnsigned: false, isBigEndian: false);
            return true;
        }

        value = BigInteger.Zero;
        return false;
    }

    public static bool TryDecodeSlotAccess(
        OpCode opCode,
        ReadOnlySpan<byte> operand,
        out IrSlotKind kind,
        out bool isStore,
        out int slotIndex)
    {
        if (opCode >= OpCode.LDSFLD0 && opCode <= OpCode.LDSFLD6)
        {
            kind = IrSlotKind.Static;
            isStore = false;
            slotIndex = opCode - OpCode.LDSFLD0;
            return true;
        }
        if (opCode == OpCode.LDSFLD && operand.Length >= 1)
        {
            kind = IrSlotKind.Static;
            isStore = false;
            slotIndex = operand[0];
            return true;
        }
        if (opCode >= OpCode.STSFLD0 && opCode <= OpCode.STSFLD6)
        {
            kind = IrSlotKind.Static;
            isStore = true;
            slotIndex = opCode - OpCode.STSFLD0;
            return true;
        }
        if (opCode == OpCode.STSFLD && operand.Length >= 1)
        {
            kind = IrSlotKind.Static;
            isStore = true;
            slotIndex = operand[0];
            return true;
        }

        if (opCode >= OpCode.LDLOC0 && opCode <= OpCode.LDLOC6)
        {
            kind = IrSlotKind.Local;
            isStore = false;
            slotIndex = opCode - OpCode.LDLOC0;
            return true;
        }
        if (opCode == OpCode.LDLOC && operand.Length >= 1)
        {
            kind = IrSlotKind.Local;
            isStore = false;
            slotIndex = operand[0];
            return true;
        }
        if (opCode >= OpCode.STLOC0 && opCode <= OpCode.STLOC6)
        {
            kind = IrSlotKind.Local;
            isStore = true;
            slotIndex = opCode - OpCode.STLOC0;
            return true;
        }
        if (opCode == OpCode.STLOC && operand.Length >= 1)
        {
            kind = IrSlotKind.Local;
            isStore = true;
            slotIndex = operand[0];
            return true;
        }

        if (opCode >= OpCode.LDARG0 && opCode <= OpCode.LDARG6)
        {
            kind = IrSlotKind.Argument;
            isStore = false;
            slotIndex = opCode - OpCode.LDARG0;
            return true;
        }
        if (opCode == OpCode.LDARG && operand.Length >= 1)
        {
            kind = IrSlotKind.Argument;
            isStore = false;
            slotIndex = operand[0];
            return true;
        }
        if (opCode >= OpCode.STARG0 && opCode <= OpCode.STARG6)
        {
            kind = IrSlotKind.Argument;
            isStore = true;
            slotIndex = opCode - OpCode.STARG0;
            return true;
        }
        if (opCode == OpCode.STARG && operand.Length >= 1)
        {
            kind = IrSlotKind.Argument;
            isStore = true;
            slotIndex = operand[0];
            return true;
        }

        kind = default;
        isStore = false;
        slotIndex = -1;
        return false;
    }

    /// <summary>
    /// Returns the fixed evaluation-stack effect of <paramref name="opCode"/> when independent of operand/call context.
    /// Context-dependent opcodes (<c>INITSLOT</c>, calls, and variable-count stack/collection operations) return <c>IsDynamic = true</c>.
    /// </summary>
    public static bool TryGetStaticEffect(OpCode opCode, out IrStackEffect effect)
    {
        switch (opCode)
        {
            case OpCode.PUSHINT8:
            case OpCode.PUSHINT16:
            case OpCode.PUSHINT32:
            case OpCode.PUSHINT64:
            case OpCode.PUSHINT128:
            case OpCode.PUSHINT256:
            case OpCode.PUSHT:
            case OpCode.PUSHF:
            case OpCode.PUSHA:
            case OpCode.PUSHNULL:
            case OpCode.PUSHDATA1:
            case OpCode.PUSHDATA2:
            case OpCode.PUSHDATA4:
            case OpCode.PUSHM1:
            case OpCode.PUSH0:
            case OpCode.PUSH1:
            case OpCode.PUSH2:
            case OpCode.PUSH3:
            case OpCode.PUSH4:
            case OpCode.PUSH5:
            case OpCode.PUSH6:
            case OpCode.PUSH7:
            case OpCode.PUSH8:
            case OpCode.PUSH9:
            case OpCode.PUSH10:
            case OpCode.PUSH11:
            case OpCode.PUSH12:
            case OpCode.PUSH13:
            case OpCode.PUSH14:
            case OpCode.PUSH15:
            case OpCode.PUSH16:
            case OpCode.DEPTH:
            case OpCode.NEWARRAY0:
            case OpCode.NEWSTRUCT0:
            case OpCode.NEWMAP:
            case OpCode.LDSFLD0:
            case OpCode.LDSFLD1:
            case OpCode.LDSFLD2:
            case OpCode.LDSFLD3:
            case OpCode.LDSFLD4:
            case OpCode.LDSFLD5:
            case OpCode.LDSFLD6:
            case OpCode.LDSFLD:
            case OpCode.LDLOC0:
            case OpCode.LDLOC1:
            case OpCode.LDLOC2:
            case OpCode.LDLOC3:
            case OpCode.LDLOC4:
            case OpCode.LDLOC5:
            case OpCode.LDLOC6:
            case OpCode.LDLOC:
            case OpCode.LDARG0:
            case OpCode.LDARG1:
            case OpCode.LDARG2:
            case OpCode.LDARG3:
            case OpCode.LDARG4:
            case OpCode.LDARG5:
            case OpCode.LDARG6:
            case OpCode.LDARG:
                effect = new IrStackEffect(0, 1);
                return true;

            case OpCode.NOP:
            case OpCode.JMP:
            case OpCode.JMP_L:
            case OpCode.RET:
            case OpCode.TRY:
            case OpCode.TRY_L:
            case OpCode.ENDTRY:
            case OpCode.ENDTRY_L:
            case OpCode.ENDFINALLY:
            case OpCode.ABORT:
            case OpCode.INITSSLOT:
                effect = new IrStackEffect(0, 0);
                return true;

            case OpCode.JMPIF:
            case OpCode.JMPIF_L:
            case OpCode.JMPIFNOT:
            case OpCode.JMPIFNOT_L:
            case OpCode.THROW:
            case OpCode.ABORTMSG:
            case OpCode.ASSERT:
            case OpCode.DROP:
            case OpCode.CLEARITEMS:
            case OpCode.REVERSEITEMS:
            case OpCode.STSFLD0:
            case OpCode.STSFLD1:
            case OpCode.STSFLD2:
            case OpCode.STSFLD3:
            case OpCode.STSFLD4:
            case OpCode.STSFLD5:
            case OpCode.STSFLD6:
            case OpCode.STSFLD:
            case OpCode.STLOC0:
            case OpCode.STLOC1:
            case OpCode.STLOC2:
            case OpCode.STLOC3:
            case OpCode.STLOC4:
            case OpCode.STLOC5:
            case OpCode.STLOC6:
            case OpCode.STLOC:
            case OpCode.STARG0:
            case OpCode.STARG1:
            case OpCode.STARG2:
            case OpCode.STARG3:
            case OpCode.STARG4:
            case OpCode.STARG5:
            case OpCode.STARG6:
            case OpCode.STARG:
                effect = new IrStackEffect(1, 0);
                return true;

            case OpCode.ISNULL:
            case OpCode.ISTYPE:
            case OpCode.CONVERT:
            case OpCode.NEWBUFFER:
            case OpCode.NEWARRAY:
            case OpCode.NEWARRAY_T:
            case OpCode.NEWSTRUCT:
            case OpCode.SIZE:
            case OpCode.KEYS:
            case OpCode.VALUES:
            case OpCode.POPITEM:
            case OpCode.INVERT:
            case OpCode.SIGN:
            case OpCode.ABS:
            case OpCode.NEGATE:
            case OpCode.INC:
            case OpCode.DEC:
            case OpCode.NOT:
            case OpCode.NZ:
            case OpCode.SQRT:
                effect = new IrStackEffect(1, 1);
                return true;

            case OpCode.DUP:
                effect = new IrStackEffect(1, 2);
                return true;
            case OpCode.NIP:
                effect = new IrStackEffect(2, 1);
                return true;
            case OpCode.OVER:
            case OpCode.TUCK:
                effect = new IrStackEffect(2, 3);
                return true;
            case OpCode.SWAP:
                effect = new IrStackEffect(2, 2);
                return true;
            case OpCode.ROT:
            case OpCode.REVERSE3:
                effect = new IrStackEffect(3, 3);
                return true;
            case OpCode.REVERSE4:
                effect = new IrStackEffect(4, 4);
                return true;
            case OpCode.CLEAR:
                effect = new IrStackEffect(0, 0, ClearsStack: true);
                return true;

            case OpCode.JMPEQ:
            case OpCode.JMPEQ_L:
            case OpCode.JMPNE:
            case OpCode.JMPNE_L:
            case OpCode.JMPGT:
            case OpCode.JMPGT_L:
            case OpCode.JMPGE:
            case OpCode.JMPGE_L:
            case OpCode.JMPLT:
            case OpCode.JMPLT_L:
            case OpCode.JMPLE:
            case OpCode.JMPLE_L:
            case OpCode.ASSERTMSG:
            case OpCode.APPEND:
            case OpCode.REMOVE:
                effect = new IrStackEffect(2, 0);
                return true;

            case OpCode.CAT:
            case OpCode.LEFT:
            case OpCode.RIGHT:
            case OpCode.AND:
            case OpCode.OR:
            case OpCode.XOR:
            case OpCode.EQUAL:
            case OpCode.NOTEQUAL:
            case OpCode.ADD:
            case OpCode.SUB:
            case OpCode.MUL:
            case OpCode.DIV:
            case OpCode.MOD:
            case OpCode.POW:
            case OpCode.SHL:
            case OpCode.SHR:
            case OpCode.BOOLAND:
            case OpCode.BOOLOR:
            case OpCode.NUMEQUAL:
            case OpCode.NUMNOTEQUAL:
            case OpCode.LT:
            case OpCode.LE:
            case OpCode.GT:
            case OpCode.GE:
            case OpCode.MIN:
            case OpCode.MAX:
            case OpCode.HASKEY:
            case OpCode.PICKITEM:
                effect = new IrStackEffect(2, 1);
                return true;

            case OpCode.SETITEM:
                effect = new IrStackEffect(3, 0);
                return true;
            case OpCode.SUBSTR:
            case OpCode.MODMUL:
            case OpCode.MODPOW:
            case OpCode.WITHIN:
                effect = new IrStackEffect(3, 1);
                return true;

            case OpCode.MEMCPY:
                effect = new IrStackEffect(5, 0);
                return true;

            case OpCode.INITSLOT:
            case OpCode.CALL:
            case OpCode.CALL_L:
            case OpCode.CALLA:
            case OpCode.CALLT:
            case OpCode.SYSCALL:
            case OpCode.PACK:
            case OpCode.PACKSTRUCT:
            case OpCode.PACKMAP:
            case OpCode.UNPACK:
            case OpCode.PICK:
            case OpCode.ROLL:
            case OpCode.XDROP:
            case OpCode.REVERSEN:
                effect = new IrStackEffect(0, 0, IsDynamic: true);
                return true;

            default:
                effect = default;
                return false;
        }
    }
}
