// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_GenericArrayCreation.cs file belongs to the neo project and is free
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
public class UnitTest_GenericArrayCreation
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ArrayOfTypeParameterUsesConstructedElementDefault(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;
            using System.Runtime.CompilerServices;

            public struct Point
            {
                public int X;
                public int Y;
            }

            public class Helper<T>
            {
                public static T[] Make(int n) => new T[n];
            }

            public class Contract : SmartContract
            {
                public static int IntDefault() => Contract.Make<int>(2)[1] + 1;
                public static bool BoolDefault() => Contract.Make<bool>(1)[0];
                public static BigInteger BigIntegerDefault() => Contract.Make<BigInteger>(1)[0] + 1;
                public static int ByteDefault() => Contract.Make<byte>(3)[2] + 1;
                public static bool StringDefault() => Contract.Make<string>(1)[0] is null;
                public static int StructDefault() => Contract.Make<Point>(1)[0].X + 1;
                public static int InlineIntDefault() => Contract.InlineMake<int>(2)[0] + 1;
                public static int ClassIntDefault() => Helper<int>.Make(2)[0] + 1;
                public static int MultiDimensionalIntDefault() => Contract.Make2D<int>()[1, 1] + 1;
                public static int LambdaIntDefault() => Contract.LambdaMake<int>(2)[0] + 1;

                private static T[] Make<T>(int n) => new T[n];

                private static T[,] Make2D<T>() => new T[2, 2];

                private static T[] LambdaMake<T>(int n)
                {
                    Func<T[]> make = () => new T[n];
                    return make();
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static T[] InlineMake<T>(int n) => new T[n];
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<GenericArrayCreationContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(BigInteger.One, contract.IntDefault());
        Assert.AreEqual(false, contract.BoolDefault());
        Assert.AreEqual(BigInteger.One, contract.BigIntegerDefault());
        Assert.AreEqual(BigInteger.One, contract.ByteDefault());
        Assert.AreEqual(true, contract.StringDefault());
        Assert.AreEqual(BigInteger.One, contract.StructDefault());
        Assert.AreEqual(BigInteger.One, contract.InlineIntDefault());
        Assert.AreEqual(BigInteger.One, contract.ClassIntDefault());
        Assert.AreEqual(BigInteger.One, contract.MultiDimensionalIntDefault());
        Assert.AreEqual(BigInteger.One, contract.LambdaIntDefault());
    }

    public abstract class GenericArrayCreationContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("intDefault")] public abstract BigInteger? IntDefault();
        [DisplayName("boolDefault")] public abstract bool? BoolDefault();
        [DisplayName("bigIntegerDefault")] public abstract BigInteger? BigIntegerDefault();
        [DisplayName("byteDefault")] public abstract BigInteger? ByteDefault();
        [DisplayName("stringDefault")] public abstract bool? StringDefault();
        [DisplayName("structDefault")] public abstract BigInteger? StructDefault();
        [DisplayName("inlineIntDefault")] public abstract BigInteger? InlineIntDefault();
        [DisplayName("classIntDefault")] public abstract BigInteger? ClassIntDefault();
        [DisplayName("multiDimensionalIntDefault")] public abstract BigInteger? MultiDimensionalIntDefault();
        [DisplayName("lambdaIntDefault")] public abstract BigInteger? LambdaIntDefault();
    }
}
