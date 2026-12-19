// Copyright (C) 2015-2026 The Neo Project.
// Distributed under the MIT license; see LICENSE in the project root.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ConditionalExpression
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.ComponentModel;
        using System.Numerics;

        public class Contract : SmartContract
        {
            [DisplayName("equalsRight")]
            public static int EqualsRight(int value) => value == 0 ? 10 : 20;

            [DisplayName("equalsLeft")]
            public static int EqualsLeft(int value) => 0 == value ? 10 : 20;

            [DisplayName("notEqualsRight")]
            public static int NotEqualsRight(int value) => value != 0 ? 10 : 20;

            [DisplayName("notEqualsLeft")]
            public static int NotEqualsLeft(int value) => 0 != value ? 10 : 20;

            [DisplayName("longEquals")]
            public static int LongEquals(long value) => value == 0 ? 10 : 20;

            [DisplayName("bigIntegerEquals")]
            public static int SystemBigIntegerEquals(BigInteger value) => value == 0 ? 10 : 20;

            [DisplayName("equalsFalse")]
            public static int EqualsFalse(bool value) => value == false ? 10 : 20;

            [DisplayName("falseEquals")]
            public static int FalseEquals(bool value) => false == value ? 10 : 20;

            [DisplayName("notEqualsFalse")]
            public static int NotEqualsFalse(bool value) => value != false ? 10 : 20;

            [DisplayName("falseNotEquals")]
            public static int FalseNotEquals(bool value) => false != value ? 10 : 20;

            [DisplayName("nullableEquals")]
            public static int NullableEquals(int? value) => value == 0 ? 10 : 20;

            [DisplayName("nullableNotEquals")]
            public static int NullableNotEquals(int? value) => value != 0 ? 10 : 20;
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConditionalResultsMatchCSharp(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(Compile(optimization));
        foreach (var value in new[] { -1, 0, 1, int.MinValue, int.MaxValue })
        {
            Assert.AreEqual(Expected(value == 0), contract.EqualsRight(value));
            Assert.AreEqual(Expected(0 == value), contract.EqualsLeft(value));
            Assert.AreEqual(Expected(value != 0), contract.NotEqualsRight(value));
            Assert.AreEqual(Expected(0 != value), contract.NotEqualsLeft(value));
        }

        foreach (var value in new[] { long.MinValue, -1L, 0L, 1L, long.MaxValue })
            Assert.AreEqual(Expected(value == 0), contract.LongEquals(value));

        foreach (var value in new[] { BigInteger.MinusOne << 100, BigInteger.Zero, BigInteger.One << 100 })
            Assert.AreEqual(Expected(value == 0), contract.SystemBigIntegerEquals(value));

        foreach (var value in new[] { false, true })
        {
            Assert.AreEqual(Expected(value == false), contract.EqualsFalse(value));
            Assert.AreEqual(Expected(false == value), contract.FalseEquals(value));
            Assert.AreEqual(Expected(value != false), contract.NotEqualsFalse(value));
            Assert.AreEqual(Expected(false != value), contract.FalseNotEquals(value));
        }
        Assert.AreEqual(Expected(0 == 0), contract.NullableEquals(0));
        Assert.AreEqual(Expected(-1 == 0), contract.NullableEquals(-1));
        Assert.AreEqual(Expected(1 != 0), contract.NullableNotEquals(1));
        Assert.AreEqual(Expected(0 != 0), contract.NullableNotEquals(0));
        Assert.AreEqual(Expected(true), contract.NullableNotEquals(null));
    }

    private static int Expected(bool condition) => condition ? 10 : 20;

    private static CompilationContext Compile(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");
        return context;
    }

    private static ConditionalContract Deploy(CompilationContext context)
    {
        var engine = new TestEngine(true);
        return engine.Deploy<ConditionalContract>(context.CreateExecutable(), context.CreateManifest());
    }

    public abstract class ConditionalContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("equalsRight")] public abstract BigInteger? EqualsRight(BigInteger value);
        [DisplayName("equalsLeft")] public abstract BigInteger? EqualsLeft(BigInteger value);
        [DisplayName("notEqualsRight")] public abstract BigInteger? NotEqualsRight(BigInteger value);
        [DisplayName("notEqualsLeft")] public abstract BigInteger? NotEqualsLeft(BigInteger value);
        [DisplayName("longEquals")] public abstract BigInteger? LongEquals(long value);
        [DisplayName("bigIntegerEquals")] public abstract BigInteger? SystemBigIntegerEquals(BigInteger value);
        [DisplayName("equalsFalse")] public abstract BigInteger? EqualsFalse(bool value);
        [DisplayName("falseEquals")] public abstract BigInteger? FalseEquals(bool value);
        [DisplayName("notEqualsFalse")] public abstract BigInteger? NotEqualsFalse(bool value);
        [DisplayName("falseNotEquals")] public abstract BigInteger? FalseNotEquals(bool value);
        [DisplayName("nullableEquals")] public abstract BigInteger? NullableEquals(BigInteger? value);
        [DisplayName("nullableNotEquals")] public abstract BigInteger? NullableNotEquals(BigInteger? value);
    }
}
