// Copyright (C) 2015-2026 The Neo Project.
//
// IrOpStackEffect.Encoding.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.ControlFlow;
using Neo.VM;
using System;
using System.Buffers.Binary;
using System.Numerics;

namespace Neo.Compiler.IR;

public static partial class IrOpStackEffect
{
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
}
