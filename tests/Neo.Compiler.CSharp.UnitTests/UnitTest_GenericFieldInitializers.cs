// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_GenericFieldInitializers.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_GenericFieldInitializers
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConstructedFieldInitializersAndNestedCalls(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public struct Point { public int X; public int Y; }

            public class GenericHolder<T> where T : struct
            {
                public static T StaticDefault = default;
                public T InstanceDefault = default(T);
                public T[] ArrayDefault = new T[3];
            }

            public class Contract : SmartContract
            {
                public static int StaticIntPlusOne() => GenericHolder<int>.StaticDefault + 1;
                public static int InstanceIntPlusOne() => new GenericHolder<int>().InstanceDefault + 1;
                public static int ArrayIntElemPlusOne() => new GenericHolder<int>().ArrayDefault[0] + 1;
                public static int NestedIntPlusOne() => Outer<int>() + 1;
                public static int StaticPointX() => GenericHolder<Point>.StaticDefault.X;
                public static int InstancePointX() => new GenericHolder<Point>().InstanceDefault.X;

                private static T Outer<T>() where T : struct => DefaultValue<T>();
                private static T DefaultValue<T>() where T : struct => default(T);
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<GenericFieldInitializersContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(BigInteger.One, contract.StaticIntPlusOne());
        Assert.AreEqual(BigInteger.One, contract.InstanceIntPlusOne());
        Assert.AreEqual(BigInteger.One, contract.ArrayIntElemPlusOne());
        Assert.AreEqual(BigInteger.One, contract.NestedIntPlusOne());
        Assert.AreEqual(BigInteger.Zero, contract.StaticPointX());
        Assert.AreEqual(BigInteger.Zero, contract.InstancePointX());
    }

    public abstract class GenericFieldInitializersContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("staticIntPlusOne")] public abstract BigInteger? StaticIntPlusOne();
        [DisplayName("instanceIntPlusOne")] public abstract BigInteger? InstanceIntPlusOne();
        [DisplayName("arrayIntElemPlusOne")] public abstract BigInteger? ArrayIntElemPlusOne();
        [DisplayName("nestedIntPlusOne")] public abstract BigInteger? NestedIntPlusOne();
        [DisplayName("staticPointX")] public abstract BigInteger? StaticPointX();
        [DisplayName("instancePointX")] public abstract BigInteger? InstancePointX();
    }
}
