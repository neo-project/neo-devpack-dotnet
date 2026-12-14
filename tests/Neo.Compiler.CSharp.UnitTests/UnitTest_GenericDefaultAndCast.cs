// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_GenericDefaultAndCast.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_GenericDefaultAndCast
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConstructedGenericDefaultsAndCasts(CompilationOptions.OptimizationType optimization)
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
                public void SetX(int x) => X = x;
            }

            public class GenericHelper<T> where T : struct
            {
                public static T Default() => default;
                public static T Unpack(object raw) => (T)raw;
                public static T LambdaDefault()
                {
                    Func<T> get = () => default;
                    return get();
                }
            }

            public class Contract : SmartContract
            {
                public static bool DefaultBool() => DefaultValue<bool>();
                public static bool ClassDefaultBool() => GenericHelper<bool>.Default();
                public static bool InlineDefaultBool() => InlineDefault<bool>();
                public static bool LambdaDefaultBool() => LambdaDefault<bool>();
                public static bool ClassLambdaDefaultBool() => GenericHelper<bool>.LambdaDefault();
                public static bool InlineLambdaDefaultBool() => InlineLambdaDefault<bool>();
                public static bool NestedLambdaDefaultBool() => NestedLambdaDefault<bool>();
                public static int DefaultIntPlusOne() => DefaultValue<int>() + 1;
                public static int DefaultPointX() => DefaultValue<Point>().X;
                public static BigInteger NegativeAsUint() => Unpack<uint>((object)(-100));
                public static BigInteger ClassNegativeAsUint() => GenericHelper<uint>.Unpack((object)(-100));
                public static BigInteger LambdaNegativeAsUint() => LambdaCast<uint>((object)(-100));
                public static bool ShortUInt160() => Unpack<UInt160>((object)(ByteString)new byte[] { 1 }) is not null;
                public static bool ArrayAsBool() => Unpack<bool>((object)new int[0]);
                public static object NullAsInt() => Unpack<int>(null!);
                public static bool NullableNull() => Unpack<uint?>(null!) is null;
                public static int StructUnboxCopy()
                {
                    object boxed = Box(new Point { X = 10 });
                    Unpack<Point>(boxed).SetX(999);
                    return Unpack<Point>(boxed).X;
                }

                private static T DefaultValue<T>() where T : struct => default(T);
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static T InlineDefault<T>() where T : struct => default;
                private static T Unpack<T>(object raw) => (T)raw;
                private static object Box<T>(T value) where T : notnull => (object)value;
                private static T LambdaDefault<T>() where T : struct
                {
                    Func<T> get = () => default;
                    return get();
                }
                private static T LambdaCast<T>(object raw) where T : struct
                {
                    Func<object, T> convert = x => (T)x;
                    return convert(raw);
                }
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static T InlineLambdaDefault<T>() where T : struct
                {
                    Func<T> get = () => default;
                    return get();
                }
                private static T NestedLambdaDefault<T>() where T : struct
                {
                    Func<Func<T>> get = () => () => default;
                    Func<T> inner = get();
                    return inner();
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<GenericDefaultAndCastContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(false, contract.DefaultBool());
        Assert.AreEqual(false, contract.ClassDefaultBool());
        Assert.AreEqual(false, contract.InlineDefaultBool());
        Assert.AreEqual(false, contract.LambdaDefaultBool());
        Assert.AreEqual(false, contract.ClassLambdaDefaultBool());
        Assert.AreEqual(false, contract.InlineLambdaDefaultBool());
        Assert.AreEqual(false, contract.NestedLambdaDefaultBool());
        Assert.AreEqual(BigInteger.One, contract.DefaultIntPlusOne());
        Assert.AreEqual(BigInteger.Zero, contract.DefaultPointX());
        Assert.ThrowsExactly<TestException>(() => contract.NegativeAsUint());
        Assert.ThrowsExactly<TestException>(() => contract.ClassNegativeAsUint());
        Assert.ThrowsExactly<TestException>(() => contract.LambdaNegativeAsUint());
        Assert.ThrowsExactly<TestException>(() => contract.ShortUInt160());
        Assert.ThrowsExactly<TestException>(() => contract.ArrayAsBool());
        Assert.ThrowsExactly<TestException>(() => contract.NullAsInt());
        Assert.AreEqual(true, contract.NullableNull());
        Assert.AreEqual(new BigInteger(10), contract.StructUnboxCopy());
    }

    public abstract class GenericDefaultAndCastContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("defaultBool")] public abstract bool? DefaultBool();
        [DisplayName("classDefaultBool")] public abstract bool? ClassDefaultBool();
        [DisplayName("inlineDefaultBool")] public abstract bool? InlineDefaultBool();
        [DisplayName("lambdaDefaultBool")] public abstract bool? LambdaDefaultBool();
        [DisplayName("classLambdaDefaultBool")] public abstract bool? ClassLambdaDefaultBool();
        [DisplayName("inlineLambdaDefaultBool")] public abstract bool? InlineLambdaDefaultBool();
        [DisplayName("nestedLambdaDefaultBool")] public abstract bool? NestedLambdaDefaultBool();
        [DisplayName("defaultIntPlusOne")] public abstract BigInteger? DefaultIntPlusOne();
        [DisplayName("defaultPointX")] public abstract BigInteger? DefaultPointX();
        [DisplayName("negativeAsUint")] public abstract BigInteger? NegativeAsUint();
        [DisplayName("classNegativeAsUint")] public abstract BigInteger? ClassNegativeAsUint();
        [DisplayName("lambdaNegativeAsUint")] public abstract BigInteger? LambdaNegativeAsUint();
        [DisplayName("shortUInt160")] public abstract bool? ShortUInt160();
        [DisplayName("arrayAsBool")] public abstract bool? ArrayAsBool();
        [DisplayName("nullAsInt")] public abstract object? NullAsInt();
        [DisplayName("nullableNull")] public abstract bool? NullableNull();
        [DisplayName("structUnboxCopy")] public abstract BigInteger? StructUnboxCopy();
    }
}
