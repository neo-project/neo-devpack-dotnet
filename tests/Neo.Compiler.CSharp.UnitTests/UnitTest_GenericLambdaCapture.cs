// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_GenericLambdaCapture.cs file belongs to the neo project and is free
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
public class UnitTest_GenericLambdaCapture
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    public void CapturedParametersAreInitialized(CompilationOptions.OptimizationType optimization, bool helperFirst)
    {
        const string helpers = """
            private static T Read<T>(T value)
            {
                Func<T> read = () => value;
                return read();
            }

            private static T Replace<T>(T value, T replacement)
            {
                Func<int, T> read = _ => value;
                value = replacement;
                return read(0);
            }

            private static object Box<T>(T value) where T : notnull
            {
                Func<object> read = () => (object)value;
                return read();
            }
            """;
        const string entries = """
            public static int ReadInt() => Read(42);
            public static int ReadStringLength() => Read("hello").Length;
            public static int ReadTwice() => Read(3) + Read(7);
            public static int ReplaceInt() => Replace(1, 2);
            public static int BoxInt() => (int)Box(5);
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                {{(helperFirst ? helpers : entries)}}
                {{(helperFirst ? entries : helpers)}}
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<GenericLambdaCaptureContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(42), contract.ReadInt());
        Assert.AreEqual(new BigInteger(5), contract.ReadStringLength());
        Assert.AreEqual(new BigInteger(10), contract.ReadTwice());
        Assert.AreEqual(new BigInteger(2), contract.ReplaceInt());
        Assert.AreEqual(new BigInteger(5), contract.BoxInt());
    }

    public abstract class GenericLambdaCaptureContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("readInt")] public abstract BigInteger? ReadInt();
        [DisplayName("readStringLength")] public abstract BigInteger? ReadStringLength();
        [DisplayName("readTwice")] public abstract BigInteger? ReadTwice();
        [DisplayName("replaceInt")] public abstract BigInteger? ReplaceInt();
        [DisplayName("boxInt")] public abstract BigInteger? BoxInt();
    }
}
