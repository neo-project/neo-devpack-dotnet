// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_InlineOverflow.cs file belongs to the neo project and is free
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
public class UnitTest_InlineOverflow
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void OverflowContextIsLexical(CompilationOptions.OptimizationType optimization, bool checkOverflow)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Runtime.CompilerServices;

            public class Contract : SmartContract
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int AddOne(int x) => x + 1;

                public static int CheckedCall(int x) => checked(AddOne(x));
                public static int UncheckedCall(int x) => unchecked(AddOne(x));
                public static int Argument(int x) => checked(AddOne(x + 1));
                public static int After(int x) => checked(AddOne(0) + x);
                public static int Nested(int x) => unchecked(Twice(x));

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int Twice(int x) { checked { return AddOne(x) * 2; } }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.Checked = checkOverflow;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<OverflowContract>(context.CreateExecutable(), context.CreateManifest());
        if (checkOverflow)
        {
            Assert.ThrowsExactly<TestException>(() => contract.UncheckedCall(int.MaxValue));
            Assert.AreEqual(int.MaxValue, contract.UncheckedCall(int.MaxValue - 1));
        }
        else
        {
            Assert.AreEqual(int.MinValue, contract.CheckedCall(int.MaxValue));
            Assert.AreEqual(int.MaxValue, contract.CheckedCall(int.MaxValue - 1));
        }

        Assert.ThrowsExactly<TestException>(() => contract.Nested(int.MaxValue / 2));
        Assert.ThrowsExactly<TestException>(() => contract.Argument(int.MaxValue));
        Assert.ThrowsExactly<TestException>(() => contract.After(int.MaxValue));
    }

    public abstract class OverflowContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("checkedCall")] public abstract BigInteger? CheckedCall(BigInteger x);
        [DisplayName("uncheckedCall")] public abstract BigInteger? UncheckedCall(BigInteger x);
        [DisplayName("argument")] public abstract BigInteger? Argument(BigInteger x);
        [DisplayName("nested")] public abstract BigInteger? Nested(BigInteger x);
        [DisplayName("after")] public abstract BigInteger? After(BigInteger x);
    }
}
