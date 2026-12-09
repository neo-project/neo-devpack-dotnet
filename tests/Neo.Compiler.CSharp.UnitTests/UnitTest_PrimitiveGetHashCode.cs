// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_PrimitiveGetHashCode.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_PrimitiveGetHashCode
{
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void PrimitiveGetHashCodeMatchesDotNet(CompilationOptions.OptimizationType optimization)
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                [DisplayName("bool")]
                public static int HashBool(bool value) => value.GetHashCode();

                [DisplayName("char")]
                public static int HashChar(char value) => value.GetHashCode();

                [DisplayName("sbyte")]
                public static int HashSByte(sbyte value) => value.GetHashCode();

                [DisplayName("byte")]
                public static int HashByte(byte value) => value.GetHashCode();

                [DisplayName("short")]
                public static int HashShort(short value) => value.GetHashCode();

                [DisplayName("ushort")]
                public static int HashUShort(ushort value) => value.GetHashCode();

                [DisplayName("int")]
                public static int HashInt(int value) => value.GetHashCode();

                [DisplayName("uint")]
                public static int HashUInt(uint value) => value.GetHashCode();

                [DisplayName("long")]
                public static int HashLong(long value) => value.GetHashCode();

                [DisplayName("ulong")]
                public static int HashULong(ulong value) => value.GetHashCode();

                [DisplayName("charConstants")]
                public static int[] CharConstants() => new[]
                {
                    ((char)0x0000).GetHashCode(), ((char)0x0001).GetHashCode(), 'A'.GetHashCode(),
                    ((char)0x7FFE).GetHashCode(), ((char)0x7FFF).GetHashCode(), ((char)0x8000).GetHashCode(),
                    ((char)0x8001).GetHashCode(), ((char)0xD800).GetHashCode(), ((char)0xDFFF).GetHashCode(),
                    ((char)0xFFFE).GetHashCode(), ((char)0xFFFF).GetHashCode(),
                };

                [DisplayName("charLocals")]
                public static int[] CharLocals()
                {
                    char a = (char)0x7FFF;
                    char b = (char)0x8000;
                    char c = (char)0xFFFF;
                    char d = 'A';
                    return new[] { a.GetHashCode(), b.GetHashCode(), c.GetHashCode(), d.GetHashCode(), b.GetHashCode() };
                }

                [DisplayName("charCached")]
                public static int[] CharCached(char value)
                {
                    char cached = value;
                    int first = cached.GetHashCode();
                    return new[] { first, cached.GetHashCode() };
                }

                [DisplayName("constants")]
                public static int[] Constants() => new[]
                {
                    true.GetHashCode(), 'A'.GetHashCode(), ((short)-2).GetHashCode(),
                    uint.MaxValue.GetHashCode(), (-5L).GetHashCode(), ulong.MaxValue.GetHashCode(),
                };
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<PrimitiveGetHashCodeContract>(context.CreateExecutable(), context.CreateManifest());

        foreach (var value in new[] { true, false })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Bool(value)!);
        foreach (var value in CharBoundaryValues.Concat(Enumerable.Range(0, 65536 / 257 + 1).Select(i => (char)(i * 257))))
            Assert.AreEqual(value.GetHashCode(), (int)contract.Char((int)value)!);
        CollectionAssert.AreEqual(
            CharBoundaryValues.Select(p => p.GetHashCode()).ToArray(),
            contract.CharConstants()!.Select(p => (int)(BigInteger)p).ToArray());
        CollectionAssert.AreEqual(
            new[] { (char)0x7FFF, (char)0x8000, (char)0xFFFF, 'A', (char)0x8000 }.Select(p => p.GetHashCode()).ToArray(),
            contract.CharLocals()!.Select(p => (int)(BigInteger)p).ToArray());
        foreach (var value in CharBoundaryValues)
            CollectionAssert.AreEqual(
                new[] { value.GetHashCode(), value.GetHashCode() },
                contract.CharCached((int)value)!.Select(p => (int)(BigInteger)p).ToArray());
        foreach (var value in new sbyte[] { sbyte.MinValue, -1, 0, 42, sbyte.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.SByte(value)!);
        foreach (var value in new byte[] { byte.MinValue, 42, byte.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Byte(value)!);
        foreach (var value in new short[] { short.MinValue, -1, 0, 1234, short.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Short(value)!);
        foreach (var value in new ushort[] { ushort.MinValue, 0x7FFF, 0x8000, ushort.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.UShort(value)!);
        foreach (var value in new[] { int.MinValue, -1, 0, 123456, int.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Int(value)!);
        foreach (var value in new[] { uint.MinValue, 123456u, (uint)int.MaxValue, (uint)int.MaxValue + 1, uint.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.UInt(value)!);
        foreach (var value in new[] { long.MinValue, -1L, 0L, 0x1_0000_0001L, -0x1_0000_0000L, 0x1234_5678_9ABC_DEF0L, long.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Long(value)!);
        foreach (var value in new[] { ulong.MinValue, 0x8000_0000UL, 0x8000_0000_0000_0000UL, 0x1234_5678_9ABC_DEF0UL, ulong.MaxValue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.ULong(value)!);

        var expected = new[]
        {
            true.GetHashCode(), 'A'.GetHashCode(), ((short)-2).GetHashCode(),
            uint.MaxValue.GetHashCode(), (-5L).GetHashCode(), ulong.MaxValue.GetHashCode(),
        };
        CollectionAssert.AreEqual(expected, contract.Constants()!.Select(p => (int)(BigInteger)p).ToArray());
    }

    private static readonly char[] CharBoundaryValues =
    [
        '\u0000', '\u0001', 'A', '\u7FFE', '\u7FFF', '\u8000', '\u8001', '\uD800', '\uDFFF', '\uFFFE', '\uFFFF'
    ];

    [TestMethod]
    public void CharHashMultiplicationMatchesDotNetForAllValues()
    {
        for (var i = 0; i <= char.MaxValue; i++)
        {
            var c = (char)i;
            var product = new BigInteger(i) * 65537;
            if (product >= BigInteger.One << 31) product -= BigInteger.One << 32;
            Assert.AreEqual(c.GetHashCode(), (int)product, $"char 0x{i:X4}");
        }
    }

    [DataRow("System.Numerics.BigInteger value = 1; return value.GetHashCode();")]
    [DataRow("int? value = 1; return value.GetHashCode();")]
    [TestMethod]
    public void GetHashCodeWithoutDeterministicDotNetResultReportsCompilationError(string body)
    {
        var source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                public static int Test()
                {
                    BODY
                }
            }
            """.Replace("BODY", body);

        var context = TestHelper.CompileSingleContract(source);
        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()));
        Assert.IsFalse(context.Success, diagnostics);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.ExternMethod), diagnostics);
        Assert.IsFalse(context.Diagnostics.Any(d => d.Id == DiagnosticId.UnexpectedCompilerError), diagnostics);
    }

    public abstract class PrimitiveGetHashCodeContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("bool")]
        public abstract BigInteger? Bool(bool? value);

        [DisplayName("char")]
        public abstract BigInteger? Char(BigInteger? value);

        [DisplayName("charConstants")]
        public abstract IList<object>? CharConstants();

        [DisplayName("charLocals")]
        public abstract IList<object>? CharLocals();

        [DisplayName("charCached")]
        public abstract IList<object>? CharCached(BigInteger? value);

        [DisplayName("sbyte")]
        public abstract BigInteger? SByte(BigInteger? value);

        [DisplayName("byte")]
        public abstract BigInteger? Byte(BigInteger? value);

        [DisplayName("short")]
        public abstract BigInteger? Short(BigInteger? value);

        [DisplayName("ushort")]
        public abstract BigInteger? UShort(BigInteger? value);

        [DisplayName("int")]
        public abstract BigInteger? Int(BigInteger? value);

        [DisplayName("uint")]
        public abstract BigInteger? UInt(BigInteger? value);

        [DisplayName("long")]
        public abstract BigInteger? Long(BigInteger? value);

        [DisplayName("ulong")]
        public abstract BigInteger? ULong(BigInteger? value);

        [DisplayName("constants")]
        public abstract IList<object>? Constants();
    }
}
