// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NumericBoundaryMatrix.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_NumericBoundaryMatrix
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.ComponentModel;

        public class Contract : SmartContract
        {
            [DisplayName("addLongUnchecked")]
            public static long AddLongUnchecked(long value, long delta) => unchecked(value + delta);

            [DisplayName("addLongChecked")]
            public static long AddLongChecked(long value, long delta) => checked(value + delta);

            [DisplayName("addULongUnchecked")]
            public static ulong AddULongUnchecked(ulong value, ulong delta) => unchecked(value + delta);

            [DisplayName("addULongChecked")]
            public static ulong AddULongChecked(ulong value, ulong delta) => checked(value + delta);

            [DisplayName("subULongUnchecked")]
            public static ulong SubULongUnchecked(ulong value, ulong delta) => unchecked(value - delta);

            [DisplayName("subULongChecked")]
            public static ulong SubULongChecked(ulong value, ulong delta) => checked(value - delta);

            [DisplayName("divideInt")]
            public static int DivideInt(int value, int divisor) => value / divisor;

            [DisplayName("remainderInt")]
            public static int RemainderInt(int value, int divisor) => value % divisor;

            [DisplayName("divideLong")]
            public static long DivideLong(long value, long divisor) => value / divisor;

            [DisplayName("remainderLong")]
            public static long RemainderLong(long value, long divisor) => value % divisor;

            [DisplayName("castLongToCheckedInt")]
            public static int CastLongToCheckedInt(long value) => checked((int)value);

            [DisplayName("castLongToUncheckedInt")]
            public static int CastLongToUncheckedInt(long value) => unchecked((int)value);

            [DisplayName("castIntToCheckedLong")]
            public static long CastIntToCheckedLong(int value) => checked((long)value);

            [DisplayName("castIntToUncheckedLong")]
            public static long CastIntToUncheckedLong(int value) => unchecked((long)value);

            [DisplayName("castLongToCheckedUInt")]
            public static uint CastLongToCheckedUInt(long value) => checked((uint)value);

            [DisplayName("castLongToUncheckedUInt")]
            public static uint CastLongToUncheckedUInt(long value) => unchecked((uint)value);

            [DisplayName("castIntToCheckedUInt")]
            public static uint CastIntToCheckedUInt(int value) => checked((uint)value);

            [DisplayName("castIntToUncheckedUInt")]
            public static uint CastIntToUncheckedUInt(int value) => unchecked((uint)value);

            [DisplayName("castUIntToCheckedInt")]
            public static int CastUIntToCheckedInt(uint value) => checked((int)value);

            [DisplayName("castUIntToUncheckedInt")]
            public static int CastUIntToUncheckedInt(uint value) => unchecked((int)value);

            [DisplayName("castULongToCheckedLong")]
            public static long CastULongToCheckedLong(ulong value) => checked((long)value);

            [DisplayName("castULongToUncheckedLong")]
            public static long CastULongToUncheckedLong(ulong value) => unchecked((long)value);

            [DisplayName("castULongToCheckedUInt")]
            public static uint CastULongToCheckedUInt(ulong value) => checked((uint)value);

            [DisplayName("castULongToUncheckedUInt")]
            public static uint CastULongToUncheckedUInt(ulong value) => unchecked((uint)value);
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void SignedAndUnsigned64BitArithmeticMatchCSharpBoundaries(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var engine = new TestEngine(true);
        var contract = engine.Deploy<NumericBoundaryContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(long.MinValue), contract.AddLongUnchecked(long.MaxValue, 1));
        Assert.AreEqual(new BigInteger(long.MaxValue), contract.AddLongUnchecked(long.MinValue, -1));
        Assert.ThrowsExactly<TestException>(() => contract.AddLongChecked(long.MaxValue, 1));
        Assert.ThrowsExactly<TestException>(() => contract.AddLongChecked(long.MinValue, -1));

        Assert.AreEqual(BigInteger.Zero, contract.AddULongUnchecked(ulong.MaxValue, 1));
        Assert.AreEqual(new BigInteger(ulong.MaxValue), contract.SubULongUnchecked(0, 1));
        Assert.ThrowsExactly<TestException>(() => contract.AddULongChecked(ulong.MaxValue, 1));
        Assert.ThrowsExactly<TestException>(() => contract.SubULongChecked(0, 1));

        Assert.AreEqual(new BigInteger(-2), contract.DivideInt(-7, 3));
        Assert.AreEqual(new BigInteger(-1), contract.RemainderInt(-7, 3));
        Assert.AreEqual(new BigInteger(-2), contract.DivideInt(7, -3));
        Assert.AreEqual(new BigInteger(1), contract.RemainderInt(7, -3));
        Assert.AreEqual(new BigInteger(long.MinValue), contract.DivideLong(long.MinValue, 1));
        Assert.AreEqual(BigInteger.Zero, contract.RemainderLong(long.MinValue, 1));
        Assert.AreEqual(new BigInteger(long.MinValue + 1), contract.DivideLong(long.MinValue + 1, 1));
        Assert.AreEqual(new BigInteger(-1), contract.RemainderLong(long.MinValue + 1, 2));

        // long -> int: narrowing. checked throws on overflow, unchecked truncates.
        Assert.ThrowsExactly<TestException>(() => contract.CastLongToCheckedInt(long.MaxValue));
        Assert.ThrowsExactly<TestException>(() => contract.CastLongToCheckedInt(long.MinValue));
        Assert.AreEqual(-1, contract.CastLongToUncheckedInt(long.MaxValue));
        Assert.AreEqual(0, contract.CastLongToUncheckedInt(long.MinValue));
        Assert.AreEqual(42, contract.CastLongToCheckedInt(42));

        // int -> long: widening. checked and unchecked never overflow.
        Assert.AreEqual(new BigInteger(int.MaxValue), contract.CastIntToCheckedLong(int.MaxValue));
        Assert.AreEqual(new BigInteger(int.MinValue), contract.CastIntToCheckedLong(int.MinValue));
        Assert.AreEqual(new BigInteger(int.MaxValue), contract.CastIntToUncheckedLong(int.MaxValue));

        // long -> uint: narrowing. checked throws on overflow/negative, unchecked truncates.
        Assert.ThrowsExactly<TestException>(() => contract.CastLongToCheckedUInt(-1));
        Assert.ThrowsExactly<TestException>(() => contract.CastLongToCheckedUInt(long.MaxValue));
        Assert.AreEqual(uint.MaxValue, contract.CastLongToUncheckedUInt(-1));
        Assert.AreEqual(0, contract.CastLongToUncheckedUInt(long.MinValue));
        Assert.AreEqual(7u, contract.CastLongToCheckedUInt(7));

        // int -> uint: checked throws on negative, unchecked wraps.
        Assert.ThrowsExactly<TestException>(() => contract.CastIntToCheckedUInt(-1));
        Assert.AreEqual(uint.MaxValue, contract.CastIntToUncheckedUInt(-1));
        Assert.AreEqual(0u, contract.CastIntToCheckedUInt(0));
        Assert.AreEqual(int.MaxValue, contract.CastIntToCheckedUInt(int.MaxValue));

        // uint -> int: checked throws above int.MaxValue, unchecked wraps.
        Assert.ThrowsExactly<TestException>(() => contract.CastUIntToCheckedInt(uint.MaxValue));
        Assert.AreEqual(-1, contract.CastUIntToUncheckedInt(uint.MaxValue));
        Assert.AreEqual(0, contract.CastUIntToCheckedInt(0));
        Assert.AreEqual(int.MaxValue, contract.CastUIntToCheckedInt(int.MaxValue));

        // ulong -> long: checked throws above long.MaxValue, unchecked wraps.
        Assert.ThrowsExactly<TestException>(() => contract.CastULongToCheckedLong(ulong.MaxValue));
        Assert.AreEqual(-1L, contract.CastULongToUncheckedLong(ulong.MaxValue));
        Assert.AreEqual(long.MaxValue, contract.CastULongToCheckedLong(long.MaxValue));

        // ulong -> uint: checked throws above uint.MaxValue, unchecked truncates.
        Assert.ThrowsExactly<TestException>(() => contract.CastULongToCheckedUInt(ulong.MaxValue));
        Assert.AreEqual(uint.MaxValue, contract.CastULongToUncheckedUInt(ulong.MaxValue));
        Assert.AreEqual(0u, contract.CastULongToCheckedUInt(0));
    }

    public abstract class NumericBoundaryContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("addLongUnchecked")] public abstract BigInteger? AddLongUnchecked(BigInteger value, BigInteger delta);
        [DisplayName("addLongChecked")] public abstract BigInteger? AddLongChecked(BigInteger value, BigInteger delta);
        [DisplayName("addULongUnchecked")] public abstract BigInteger? AddULongUnchecked(BigInteger value, BigInteger delta);
        [DisplayName("addULongChecked")] public abstract BigInteger? AddULongChecked(BigInteger value, BigInteger delta);
        [DisplayName("subULongUnchecked")] public abstract BigInteger? SubULongUnchecked(BigInteger value, BigInteger delta);
        [DisplayName("subULongChecked")] public abstract BigInteger? SubULongChecked(BigInteger value, BigInteger delta);
        [DisplayName("divideInt")] public abstract BigInteger? DivideInt(BigInteger value, BigInteger divisor);
        [DisplayName("remainderInt")] public abstract BigInteger? RemainderInt(BigInteger value, BigInteger divisor);
        [DisplayName("divideLong")] public abstract BigInteger? DivideLong(BigInteger value, BigInteger divisor);
        [DisplayName("remainderLong")] public abstract BigInteger? RemainderLong(BigInteger value, BigInteger divisor);
        [DisplayName("castLongToCheckedInt")] public abstract BigInteger? CastLongToCheckedInt(BigInteger value);
        [DisplayName("castLongToUncheckedInt")] public abstract BigInteger? CastLongToUncheckedInt(BigInteger value);
        [DisplayName("castIntToCheckedLong")] public abstract BigInteger? CastIntToCheckedLong(BigInteger value);
        [DisplayName("castIntToUncheckedLong")] public abstract BigInteger? CastIntToUncheckedLong(BigInteger value);
        [DisplayName("castLongToCheckedUInt")] public abstract BigInteger? CastLongToCheckedUInt(BigInteger value);
        [DisplayName("castLongToUncheckedUInt")] public abstract BigInteger? CastLongToUncheckedUInt(BigInteger value);
        [DisplayName("castIntToCheckedUInt")] public abstract BigInteger? CastIntToCheckedUInt(BigInteger value);
        [DisplayName("castIntToUncheckedUInt")] public abstract BigInteger? CastIntToUncheckedUInt(BigInteger value);
        [DisplayName("castUIntToCheckedInt")] public abstract BigInteger? CastUIntToCheckedInt(BigInteger value);
        [DisplayName("castUIntToUncheckedInt")] public abstract BigInteger? CastUIntToUncheckedInt(BigInteger value);
        [DisplayName("castULongToCheckedLong")] public abstract BigInteger? CastULongToCheckedLong(BigInteger value);
        [DisplayName("castULongToUncheckedLong")] public abstract BigInteger? CastULongToUncheckedLong(BigInteger value);
        [DisplayName("castULongToCheckedUInt")] public abstract BigInteger? CastULongToCheckedUInt(BigInteger value);
        [DisplayName("castULongToUncheckedUInt")] public abstract BigInteger? CastULongToUncheckedUInt(BigInteger value);
    }
}
