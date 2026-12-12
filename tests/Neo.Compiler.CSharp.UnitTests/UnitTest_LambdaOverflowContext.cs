// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_LambdaOverflowContext.cs file belongs to the neo project and is free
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
public class UnitTest_LambdaOverflowContext
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void LambdaUsesLexicalOverflowContext(CompilationOptions.OptimizationType optimization, bool checkOverflow)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int CheckedBlock(int x)
                {
                    checked
                    {
                        Func<int, int> add = n => n + 1;
                        return add(x);
                    }
                }

                public static int UncheckedBlock(int x)
                {
                    unchecked
                    {
                        Func<int> add = () => x + 1;
                        return add();
                    }
                }

                public static int Nested(int x)
                {
                    unchecked
                    {
                        Func<int, int> add = checked((Func<int, int>)(n => n + 1));
                        return add(x);
                    }
                }

                public static int ExplicitBody(int x)
                {
                    checked
                    {
                        Func<int, int> add = n => unchecked(n + 1);
                        return add(x);
                    }
                }

                public static int DefaultScope(int x)
                {
                    Func<int, int> add = n => n + 1;
                    return checked(add(x));
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.Checked = checkOverflow;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<OverflowContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(int.MaxValue, contract.CheckedBlock(int.MaxValue - 1));
        Assert.ThrowsExactly<TestException>(() => contract.CheckedBlock(int.MaxValue));
        Assert.AreEqual(int.MinValue, contract.UncheckedBlock(int.MaxValue));
        Assert.ThrowsExactly<TestException>(() => contract.Nested(int.MaxValue));
        Assert.AreEqual(int.MinValue, contract.ExplicitBody(int.MaxValue));
        if (checkOverflow)
            Assert.ThrowsExactly<TestException>(() => contract.DefaultScope(int.MaxValue));
        else
            Assert.AreEqual(int.MinValue, contract.DefaultScope(int.MaxValue));
    }

    public abstract class OverflowContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("checkedBlock")] public abstract BigInteger? CheckedBlock(BigInteger x);
        [DisplayName("uncheckedBlock")] public abstract BigInteger? UncheckedBlock(BigInteger x);
        [DisplayName("nested")] public abstract BigInteger? Nested(BigInteger x);
        [DisplayName("explicitBody")] public abstract BigInteger? ExplicitBody(BigInteger x);
        [DisplayName("defaultScope")] public abstract BigInteger? DefaultScope(BigInteger x);
    }
}
