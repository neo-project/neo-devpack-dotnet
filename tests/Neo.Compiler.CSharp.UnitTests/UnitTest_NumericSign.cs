// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NumericSign.cs file belongs to the neo project and is free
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
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_NumericSign
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void StaticSignEvaluatesItsArgument(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class Contract : SmartContract
            {
                public static int IntSign(int x) => int.Sign(x);
                public static int LongSign(long x) => long.Sign(x);
                public static int ShortSign(short x) => short.Sign(x);
                public static int SByteSign(sbyte x) => sbyte.Sign(x);
                public static int ByteSign(byte x) => byte.Sign(x);
                public static int UShortSign(ushort x) => ushort.Sign(x);
                public static int UIntSign(uint x) => uint.Sign(x);
                public static int ULongSign(ulong x) => ulong.Sign(x);
                public static int SignInExpression(int a, int b) => int.Sign(a - b) * 10 + int.Sign(b);
                public static int BigIntegerSign(BigInteger x) => x.Sign;
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<NumericSignContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(BigInteger.MinusOne, contract.IntSign(-7));
        Assert.AreEqual(BigInteger.Zero, contract.IntSign(0));
        Assert.AreEqual(BigInteger.One, contract.IntSign(int.MaxValue));
        Assert.AreEqual(BigInteger.MinusOne, contract.LongSign(long.MinValue));
        Assert.AreEqual(BigInteger.One, contract.LongSign(5));
        Assert.AreEqual(BigInteger.MinusOne, contract.ShortSign(-1));
        Assert.AreEqual(BigInteger.MinusOne, contract.SByteSign(sbyte.MinValue));
        Assert.AreEqual(BigInteger.Zero, contract.ByteSign(0));
        Assert.AreEqual(BigInteger.One, contract.ByteSign(byte.MaxValue));
        Assert.AreEqual(BigInteger.One, contract.UShortSign(ushort.MaxValue));
        Assert.AreEqual(BigInteger.One, contract.UIntSign(uint.MaxValue));
        Assert.AreEqual(BigInteger.Zero, contract.ULongSign(0));
        Assert.AreEqual(BigInteger.One, contract.ULongSign(ulong.MaxValue));
        Assert.AreEqual(new BigInteger(-9), contract.SignInExpression(2, 5));
        Assert.AreEqual(BigInteger.Zero, contract.SignInExpression(0, 0));
        Assert.AreEqual(BigInteger.MinusOne, contract.BigIntegerSign(-100));
    }

    public abstract class NumericSignContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("intSign")] public abstract BigInteger? IntSign(BigInteger? x);
        [DisplayName("longSign")] public abstract BigInteger? LongSign(BigInteger? x);
        [DisplayName("shortSign")] public abstract BigInteger? ShortSign(BigInteger? x);
        [DisplayName("sByteSign")] public abstract BigInteger? SByteSign(BigInteger? x);
        [DisplayName("byteSign")] public abstract BigInteger? ByteSign(BigInteger? x);
        [DisplayName("uShortSign")] public abstract BigInteger? UShortSign(BigInteger? x);
        [DisplayName("uIntSign")] public abstract BigInteger? UIntSign(BigInteger? x);
        [DisplayName("uLongSign")] public abstract BigInteger? ULongSign(BigInteger? x);
        [DisplayName("signInExpression")] public abstract BigInteger? SignInExpression(BigInteger? a, BigInteger? b);
        [DisplayName("bigIntegerSign")] public abstract BigInteger? BigIntegerSign(BigInteger? x);
    }
}
