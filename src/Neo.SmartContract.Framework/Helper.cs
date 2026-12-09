// Copyright (C) 2015-2026 The Neo Project.
//
// Helper.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Framework.Attributes;
using System;
using System.Numerics;

namespace Neo.SmartContract.Framework
{
    public static class Helper
    {
        /// <summary>
        /// Converts byte to byte[] considering the byte as a BigInteger (0x00 at the end)
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.JMPIF, "06")]
        [OpCode(OpCode.DROP)]
        [OpCode(OpCode.PUSHDATA1, "0100")]
        [OpCode(OpCode.CONVERT, StackItemType.Buffer)]
        public extern static byte[] ToByteArray(this byte source);

        /// <summary>
        /// Converts sbyte to byte[].
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.JMPIF, "06")]
        [OpCode(OpCode.DROP)]
        [OpCode(OpCode.PUSHDATA1, "0100")]
        [OpCode(OpCode.PUSH1)]
        [OpCode(OpCode.LEFT)]
        public extern static byte[] ToByteArray(this sbyte source);

        /// <summary>
        /// Converts string to byte[]. Examples: "hello" -> [0x68656c6c6f]; "" -> []; "Neo" -> [0x4e656f]
        /// </summary>
        [OpCode(OpCode.CONVERT, StackItemType.Buffer)]
        public extern static byte[] ToByteArray(this string source);

        /// <summary>
        /// Converts byte[] to string. Examples: [0x68656c6c6f] -> "hello"; [] -> ""; [0x4e656f] -> "Neo"
        /// </summary>
        [OpCode(OpCode.CONVERT, StackItemType.ByteString)]
        public extern static string ToByteString(this byte[] source);

        /// <summary>
        /// Saves GAS (compared to OpCode.EQUAL); throw exception when any input is null
        /// </summary>
        [OpCode(OpCode.NUMEQUAL)]
        public extern static bool NumEqual(this BigInteger a, BigInteger b);

        /// <summary>
        /// Saves GAS (compared to OpCode.EQUAL); throw exception when any input is null
        /// </summary>
        [OpCode(OpCode.NUMNOTEQUAL)]
        public extern static bool NumNotEqual(this BigInteger a, BigInteger b);

        /// <summary>
        /// Returns true iff a <= x && x < b. Examples: x=5 a=5 b=15 is true; x=15 a=5 b=15 is false
        /// </summary>
        [OpCode(OpCode.WITHIN)]
        public extern static bool Within(this BigInteger x, BigInteger a, BigInteger b);

        /// <summary>
        /// Returns true iff a <= x && x < b. Examples: x=5 a=5 b=15 is true; x=15 a=5 b=15 is false
        /// </summary>
        [OpCode(OpCode.WITHIN)]
        public extern static bool Within(this int x, BigInteger a, BigInteger b);

        /// <summary>
        /// Ensures parameter source is a signed byte value in the range [-128, 127] and returns it unchanged; faults otherwise.
        /// Unlike <see cref="ToSbyte(BigInteger)"/>, no conversion is performed, so 128..255 fault instead of wrapping to -128..-1.
        /// Examples: -129 -> fault; -128 -> -128; -1 -> -1; 0 -> 0; 127 -> 127; 128 -> fault; 255 -> fault; 256 -> fault
        /// ScriptAttribute: DUP PUSHINT8(-128) PUSHINT16(128) WITHIN ASSERT
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "80")]
        [OpCode(OpCode.PUSHINT16, "8000")]
        [OpCode(OpCode.WITHIN)]
        [OpCode(OpCode.ASSERT)]
        public extern static sbyte AsSbyte(this BigInteger source);

        /// <summary>
        /// Ensures parameter source is a signed byte value in the range [-128, 127] and returns it unchanged; faults otherwise.
        /// Unlike <see cref="ToSbyte(int)"/>, no conversion is performed, so 128..255 fault instead of wrapping to -128..-1.
        /// Examples: -129 -> fault; -128 -> -128; -1 -> -1; 0 -> 0; 127 -> 127; 128 -> fault; 255 -> fault; 256 -> fault
        /// ScriptAttribute: DUP PUSHINT8(-128) PUSHINT16(128) WITHIN ASSERT
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "80")]
        [OpCode(OpCode.PUSHINT16, "8000")]
        [OpCode(OpCode.WITHIN)]
        [OpCode(OpCode.ASSERT)]
        public extern static sbyte AsSbyte(this int source);

        /// <summary>
        /// Ensures parameter source fits in a single signed byte, i.e. is in the range [-128, 127], and returns it unchanged; faults otherwise.
        /// Despite the unsigned C# return type, this is the historical behavior: the check is on the size of the VM integer (at most 1 byte),
        /// so negative values are accepted and 128..255 fault. Unlike <see cref="ToByte(BigInteger)"/>, no conversion is performed and the range is not 0..255.
        /// Examples: -129 -> fault; -128 -> -128; -1 -> -1; 0 -> 0; 127 -> 127; 128 -> fault; 255 -> fault; 256 -> fault
        /// ScriptAttribute: DUP SIZE PUSH1 LE ASSERT
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.SIZE)]
        [OpCode(OpCode.PUSH1)]
        [OpCode(OpCode.LE)]
        [OpCode(OpCode.ASSERT)]
        public extern static byte AsByte(this BigInteger source);

        /// <summary>
        /// Ensures parameter source fits in a single signed byte, i.e. is in the range [-128, 127], and returns it unchanged; faults otherwise.
        /// Despite the unsigned C# return type, this is the historical behavior: the check is on the size of the VM integer (at most 1 byte),
        /// so negative values are accepted and 128..255 fault. Unlike <see cref="ToByte(int)"/>, no conversion is performed and the range is not 0..255.
        /// Examples: -129 -> fault; -128 -> -128; -1 -> -1; 0 -> 0; 127 -> 127; 128 -> fault; 255 -> fault; 256 -> fault
        /// ScriptAttribute: DUP SIZE PUSH1 LE ASSERT
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.SIZE)]
        [OpCode(OpCode.PUSH1)]
        [OpCode(OpCode.LE)]
        [OpCode(OpCode.ASSERT)]
        public extern static byte AsByte(this int source);

        /// <summary>
        /// Converts parameter to sbyte from (big)integer range [-128, 255]; faults if out-of-range.
        /// Values in [128, 255] are converted to their signed byte representation [-128, -1].
        /// Examples: 256 -> fault; -129 -> fault; -1 -> -1 [0xff]; 255 -> -1 [0xff]; 0 -> 0 [0x00]; 10 -> 10 [0x0a]; 127 -> 127 [0x7f]; 128 -> -128 [0x80]
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "80")]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.WITHIN)]
        [OpCode(OpCode.ASSERT)]
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "7f")]
        [OpCode(OpCode.JMPLE, "06")]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.SUB)]
        public static extern sbyte ToSbyte(this BigInteger source);

        /// <summary>
        /// Converts parameter to sbyte from (big)integer range [-128, 255]; faults if out-of-range.
        /// Values in [128, 255] are converted to their signed byte representation [-128, -1].
        /// Examples: 256 -> fault; -129 -> fault; -1 -> -1 [0xff]; 255 -> -1 [0xff]; 0 -> 0 [0x00]; 10 -> 10 [0x0a]; 127 -> 127 [0x7f]; 128 -> -128 [0x80]
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "80")]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.WITHIN)]
        [OpCode(OpCode.ASSERT)]
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "7f")]
        [OpCode(OpCode.JMPLE, "06")]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.SUB)]
        public static extern sbyte ToSbyte(this int source);

        /// <summary>
        /// Converts parameter to byte from (big)integer range 0-255; faults if out-of-range.
        /// Examples: 256 -> fault; -1 -> fault; 255 -> -1 [0xff]; 0 -> 0 [0x00]; 10 -> 10 [0x0a]; 127 -> 127 [0x7f]; 128 -> -128 [0x80]
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSH0)]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.WITHIN)]
        [OpCode(OpCode.ASSERT)]
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "7f")]
        [OpCode(OpCode.JMPLE, "06")]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.SUB)]
        public static extern byte ToByte(this BigInteger source);

        /// <summary>
        /// Converts parameter to byte from (big)integer range 0-255; faults if out-of-range.
        /// Examples: 256 -> fault; -1 -> fault; 255 -> -1 [0xff]; 0 -> 0 [0x00]; 10 -> 10 [0x0a]; 127 -> 127 [0x7f]; 128 -> -128 [0x80]
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSH0)]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.WITHIN)]
        [OpCode(OpCode.ASSERT)]
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.PUSHINT8, "7f")]
        [OpCode(OpCode.JMPLE, "06")]
        [OpCode(OpCode.PUSHINT16, "0001")]
        [OpCode(OpCode.SUB)]
        public static extern byte ToByte(this int source);

        [OpCode(OpCode.CAT)]
        public extern static byte[] Concat(this byte[] first, byte[] second);

        [OpCode(OpCode.CAT)]
        public extern static byte[] Concat(this byte[] first, ByteString second);

        [OpCode(OpCode.SUBSTR)]
        public extern static byte[] Range(this byte[] source, int index, int count);

        /// <summary>
        /// Returns byte[] with first 'count' elements from 'source'. Faults if count < 0
        /// </summary>
        [OpCode(OpCode.LEFT)]
        public extern static byte[] Take(this byte[] source, int count);

        /// <summary>
        /// Returns byte[] with last 'count' elements from 'source'. Faults if count < 0
        /// </summary>
        [OpCode(OpCode.RIGHT)]
        public extern static byte[] Last(this byte[] source, int count);

        /// <summary>
        /// Reverses 'source' in place and returns the same reference.
        /// The argument is mutated, so do not keep using 'source' expecting its original order.
        /// Example: [0a,0b,0c,0d,0e] -> [0e,0d,0c,0b,0a]
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.REVERSEITEMS)]
        [Obsolete("Use Reverse(this byte[]) or Array.Reverse(Array) instead.")]
        public extern static byte[] Reverse(this Array source);

        /// <summary>
        /// Reverses 'source' in place and returns the same reference.
        /// The argument is mutated, so do not keep using 'source' expecting its original order.
        /// Example: [0a,0b,0c,0d,0e] -> [0e,0d,0c,0b,0a]
        /// </summary>
        [OpCode(OpCode.DUP)]
        [OpCode(OpCode.REVERSEITEMS)]
        public extern static byte[] Reverse(this byte[] source);

        /// <summary>
        /// Returns the square root of number x
        /// </summary>
        /// <param name="x"></param>
        /// <returns></returns>
        [OpCode(OpCode.SQRT)]
        public extern static BigInteger Sqrt(this BigInteger x);

        [OpCode(OpCode.MODMUL)]
        public extern static BigInteger ModMultiply(this BigInteger x, BigInteger y, BigInteger modulus);

        public static BigInteger ModInverse(this BigInteger value, BigInteger modulus)
        {
            return BigInteger.ModPow(value, -1, modulus);
        }
    }
}
