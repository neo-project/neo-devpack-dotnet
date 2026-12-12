// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_InlineCaptures.cs file belongs to the neo project and is free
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
public class UnitTest_InlineCaptures
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void RepeatedCallsUseCurrentLocals(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Runtime.CompilerServices;

            public class Contract : SmartContract
            {
                public static int Sum(int a, int b) => WithLambda(a) + WithLambda(b);
                public static int Pattern() => Length("neo") + Length("ab");
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int WithLambda(int x)
                {
                    int y = x * 2;
                    Func<int> f = () => y + 1;
                    return f();
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int Length(object o) => o is string s ? Invoke(() => s.Length) : -1;

                private static int Invoke(Func<int> f) => f();
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<CaptureContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(16, contract.Sum(3, 4));
        Assert.AreEqual(-4, contract.Sum(2, -5));
        Assert.AreEqual(5, contract.Pattern());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConditionalWritesUseCurrentParameter(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Runtime.CompilerServices;

            public class Contract : SmartContract
            {
                public static int Parameter() => Update(3, true) + Update(4, false);

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int Update(int value, bool increment)
                {
                    if (increment)
                    {
                        Func<int> f = () => ++value;
                        f();
                    }
                    return value;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<ParameterContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(8, contract.Parameter());
    }

    public abstract class CaptureContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sum")] public abstract BigInteger? Sum(BigInteger a, BigInteger b);
        [DisplayName("pattern")] public abstract BigInteger? Pattern();
    }

    public abstract class ParameterContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("parameter")] public abstract BigInteger? Parameter();
    }
}
