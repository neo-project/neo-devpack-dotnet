// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_Log2.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_Log2
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.Numerics;

        public class Contract : SmartContract
        {
            public static BigInteger Big(BigInteger value) => BigInteger.Log2(value);
            public static int Int(int value) => int.Log2(value);
            public static uint UInt(uint value) => uint.Log2(value);
            public static long Long(long value) => long.Log2(value);
            public static ulong ULong(ulong value) => ulong.Log2(value);
            public static short Short(short value) => short.Log2(value);
            public static ushort UShort(ushort value) => ushort.Log2(value);
            public static byte Byte(byte value) => byte.Log2(value);
            public static sbyte SByte(sbyte value) => sbyte.Log2(value);
            public static int Bit32(uint value) => System.Numerics.BitOperations.Log2(value);
            public static int Bit64(ulong value) => System.Numerics.BitOperations.Log2(value);

            public static BigInteger Local(BigInteger value)
            {
                BigInteger local = value + 0;
                return BigInteger.Log2(local);
            }

            public static uint ConstUInt() => uint.Log2(0x80000000u);
            public static ulong ConstULong() => ulong.Log2(0x8000000000000000UL);
            public static BigInteger ConstBig() => BigInteger.Log2(BigInteger.One << 254);

            private static int _evaluations;
            private static BigInteger Evaluate(BigInteger value) { _evaluations++; return value; }

            public static BigInteger Once(BigInteger value)
            {
                _evaluations = 0;
                BigInteger result = BigInteger.Log2(Evaluate(value));
                return result * 10 + _evaluations;
            }
        }
        """;

    private static readonly ConcurrentDictionary<CompilationOptions.OptimizationType, (NefFile Nef, ContractManifest Manifest)> Cache = new();

    private static readonly BigInteger MaxNeoVmInteger = (BigInteger.One << 255) - 1;

    public static IEnumerable<object[]> Optimizations =>
    [
        [CompilationOptions.OptimizationType.None],
        [CompilationOptions.OptimizationType.Basic],
        [CompilationOptions.OptimizationType.All]
    ];

    private static Log2Contract Deploy(CompilationOptions.OptimizationType optimization)
    {
        var (nef, manifest) = Cache.GetOrAdd(optimization, o =>
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = o;
            var context = TestHelper.CompileSingleContract(Source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var (n, m, _) = context.CreateResults();
            return (n, m);
        });
        return new TestEngine(true).Deploy<Log2Contract>(nef, manifest);
    }

    private static IEnumerable<BigInteger> BoundaryValues()
    {
        var values = new HashSet<BigInteger> { 0, 1, 2, 3, 4, 5, 7, 8, 9, 10, 255, 256, 257, 65535, 65536 };
        foreach (int bit in new[] { 7, 8, 15, 16, 31, 32, 63, 64, 127, 128, 129, 253, 254 })
        {
            var power = BigInteger.One << bit;
            values.Add(power - 1);
            values.Add(power);
            values.Add(power + 1);
        }
        values.Add(MaxNeoVmInteger);
        // Powers of two and adjacent values for every valid bit position
        for (int bit = 0; bit <= 254; bit++)
        {
            var power = BigInteger.One << bit;
            values.Add(power);
            values.Add(power - 1);
            values.Add(power + 1);
        }
        return values.Where(v => v >= 0 && v <= MaxNeoVmInteger);
    }

    [TestMethod]
    [DynamicData(nameof(Optimizations))]
    public void BigIntegerMatchesClr(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(optimization);
        foreach (var value in BoundaryValues())
        {
            Assert.AreEqual((BigInteger)BigInteger.Log2(value), contract.Big(value), $"value={value}");
            Assert.AreEqual((BigInteger)BigInteger.Log2(value), contract.Local(value), $"local value={value}");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Optimizations))]
    public void RandomBigIntegersMatchClr(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(optimization);
        var random = new Random(20240607);
        var buffer = new byte[32];
        for (int i = 0; i < 200; i++)
        {
            random.NextBytes(buffer);
            buffer[31] &= 0x7F; // keep within the NeoVM positive range
            int keepBits = random.Next(1, 256);
            var value = new BigInteger(buffer, isUnsigned: true) & ((BigInteger.One << keepBits) - 1);
            Assert.AreEqual((BigInteger)BigInteger.Log2(value), contract.Big(value), $"value={value}");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Optimizations))]
    public void LargestNeoVmIntegerIs254(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(optimization);
        Assert.AreEqual(new BigInteger(254), contract.Big(MaxNeoVmInteger));
        Assert.AreEqual(new BigInteger(254), contract.Big(BigInteger.One << 254));
        Assert.AreEqual(new BigInteger(253), contract.Big((BigInteger.One << 254) - 1));
        Assert.AreEqual(new BigInteger(254), contract.ConstBig());
    }

    [TestMethod]
    [DynamicData(nameof(Optimizations))]
    public void SignedTypesMatchClrAndRejectNegatives(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(optimization);
        foreach (int value in new[] { 0, 1, 2, 3, 255, 256, 65535, 65536, int.MaxValue })
            Assert.AreEqual(new BigInteger(int.Log2(value)), contract.Int(value), $"int {value}");
        foreach (long value in new[] { 0, 1, 2, 3, uint.MaxValue, 1L << 32, long.MaxValue })
            Assert.AreEqual(new BigInteger(long.Log2(value)), contract.Long(value), $"long {value}");
        foreach (short value in new short[] { 0, 1, 2, 3, 255, 256, short.MaxValue })
            Assert.AreEqual(new BigInteger(short.Log2(value)), contract.Short(value), $"short {value}");
        foreach (sbyte value in new sbyte[] { 0, 1, 2, 3, 64, sbyte.MaxValue })
            Assert.AreEqual(new BigInteger(sbyte.Log2(value)), contract.SByte(value), $"sbyte {value}");

        Assert.ThrowsExactly<TestException>(() => contract.Int(-1));
        Assert.ThrowsExactly<TestException>(() => contract.Int(int.MinValue));
        Assert.ThrowsExactly<TestException>(() => contract.Long(-1));
        Assert.ThrowsExactly<TestException>(() => contract.Long(long.MinValue));
        Assert.ThrowsExactly<TestException>(() => contract.Short(-1));
        Assert.ThrowsExactly<TestException>(() => contract.Short(short.MinValue));
        Assert.ThrowsExactly<TestException>(() => contract.SByte(-1));
        Assert.ThrowsExactly<TestException>(() => contract.SByte(sbyte.MinValue));
        Assert.ThrowsExactly<TestException>(() => contract.Big(-1));
        Assert.ThrowsExactly<TestException>(() => contract.Big(-MaxNeoVmInteger));
    }

    [TestMethod]
    [DynamicData(nameof(Optimizations))]
    public void UnsignedTypesMatchClr(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(optimization);
        foreach (uint value in new uint[] { 0, 1, 2, 3, 255, 256, 65535, 65536, 0x7FFFFFFF, 0x80000000, uint.MaxValue })
        {
            Assert.AreEqual(new BigInteger(uint.Log2(value)), contract.UInt(value), $"uint {value}");
            Assert.AreEqual(new BigInteger(System.Numerics.BitOperations.Log2(value)), contract.Bit32(value), $"bit32 {value}");
        }

        foreach (ulong value in new ulong[] { 0, 1, 2, 3, uint.MaxValue, 1UL << 32, long.MaxValue, 1UL << 63, ulong.MaxValue })
        {
            Assert.AreEqual(new BigInteger(ulong.Log2(value)), contract.ULong(value), $"ulong {value}");
            Assert.AreEqual(new BigInteger(System.Numerics.BitOperations.Log2(value)), contract.Bit64(value), $"bit64 {value}");
        }

        foreach (ushort value in new ushort[] { 0, 1, 2, 3, 255, 256, ushort.MaxValue })
            Assert.AreEqual(new BigInteger(ushort.Log2(value)), contract.UShort(value), $"ushort {value}");
        foreach (byte value in new byte[] { 0, 1, 2, 3, 127, 128, byte.MaxValue })
            Assert.AreEqual(new BigInteger(byte.Log2(value)), contract.Byte(value), $"byte {value}");
    }

    [TestMethod]
    [DynamicData(nameof(Optimizations))]
    public void ConstantsMatchClr(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(optimization);
        Assert.AreEqual(new BigInteger(31), contract.ConstUInt());
        Assert.AreEqual(new BigInteger(63), contract.ConstULong());
    }

    [TestMethod]
    [DynamicData(nameof(Optimizations))]
    public void OperandIsEvaluatedOnce(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(optimization);
        foreach (var value in new BigInteger[] { 0, 1, 2, 255, 256, BigInteger.One << 128, MaxNeoVmInteger })
            Assert.AreEqual((BigInteger)BigInteger.Log2(value) * 10 + 1, contract.Once(value), $"value={value}");
    }

    public abstract class Log2Contract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("big")] public abstract BigInteger? Big(BigInteger value);
        [DisplayName("int")] public abstract BigInteger? Int(BigInteger value);
        [DisplayName("uInt")] public abstract BigInteger? UInt(BigInteger value);
        [DisplayName("long")] public abstract BigInteger? Long(BigInteger value);
        [DisplayName("uLong")] public abstract BigInteger? ULong(BigInteger value);
        [DisplayName("short")] public abstract BigInteger? Short(BigInteger value);
        [DisplayName("uShort")] public abstract BigInteger? UShort(BigInteger value);
        [DisplayName("byte")] public abstract BigInteger? Byte(BigInteger value);
        [DisplayName("sByte")] public abstract BigInteger? SByte(BigInteger value);
        [DisplayName("bit32")] public abstract BigInteger? Bit32(BigInteger value);
        [DisplayName("bit64")] public abstract BigInteger? Bit64(BigInteger value);
        [DisplayName("local")] public abstract BigInteger? Local(BigInteger value);
        [DisplayName("constUInt")] public abstract BigInteger? ConstUInt();
        [DisplayName("constULong")] public abstract BigInteger? ConstULong();
        [DisplayName("constBig")] public abstract BigInteger? ConstBig();
        [DisplayName("once")] public abstract BigInteger? Once(BigInteger value);
    }
}
