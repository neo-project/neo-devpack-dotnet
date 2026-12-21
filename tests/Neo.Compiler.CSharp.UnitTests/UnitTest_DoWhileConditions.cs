// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_DoWhileConditions.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_DoWhileConditions
{
    private const string Source = """
        using Neo.SmartContract.Framework;

        public class Contract : SmartContract
        {
            public static int EqualsZeroRight(int n)
            {
                int count = 0;
                do { count++; n++; } while (n == 0);
                return count;
            }

            public static int EqualsZeroLeft(int n)
            {
                int count = 0;
                do { count++; n++; } while (0 == n);
                return count;
            }

            public static int NotEqualsZeroRight(int n)
            {
                int count = 0;
                do { count++; n--; } while (n != 0);
                return count;
            }

            public static int NotEqualsZeroLeft(int n)
            {
                int count = 0;
                do { count++; n--; } while (0 != n);
                return count;
            }

            public static int EqualsFalseRight(bool flag)
            {
                int count = 0;
                do { count++; flag = !flag; } while (flag == false);
                return count;
            }

            public static int EqualsFalseLeft(bool flag)
            {
                int count = 0;
                do { count++; flag = !flag; } while (false == flag);
                return count;
            }

            public static int NotEqualsFalseRight(bool flag)
            {
                int count = 0;
                do { count++; flag = !flag; } while (flag != false);
                return count;
            }

            public static int NotEqualsFalseLeft(bool flag)
            {
                int count = 0;
                do { count++; flag = !flag; } while (false != flag);
                return count;
            }

            public static int GreaterThanZero(int n)
            {
                int count = 0;
                do { count++; n--; } while (n > 0);
                return count;
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DoWhileConditionsMatchCSharp(CompilationOptions.OptimizationType optimization)
    {
        var contract = Deploy(Compile(optimization));

        foreach (int n in new[] { -2, -1, 0, 1, 3 })
        {
            int expected = n == -1 ? 2 : 1;
            Assert.AreEqual(expected, contract.EqualsZeroRight(n), $"n == 0: {n}");
            Assert.AreEqual(expected, contract.EqualsZeroLeft(n), $"0 == n: {n}");
        }

        foreach (int n in new[] { 1, 2, 3 })
        {
            Assert.AreEqual(n, contract.NotEqualsZeroRight(n), $"n != 0: {n}");
            Assert.AreEqual(n, contract.NotEqualsZeroLeft(n), $"0 != n: {n}");
        }

        foreach (bool flag in new[] { false, true })
        {
            int equalsExpected = flag ? 2 : 1;
            int notEqualsExpected = flag ? 1 : 2;
            Assert.AreEqual(equalsExpected, contract.EqualsFalseRight(flag), $"flag == false: {flag}");
            Assert.AreEqual(equalsExpected, contract.EqualsFalseLeft(flag), $"false == flag: {flag}");
            Assert.AreEqual(notEqualsExpected, contract.NotEqualsFalseRight(flag), $"flag != false: {flag}");
            Assert.AreEqual(notEqualsExpected, contract.NotEqualsFalseLeft(flag), $"false != flag: {flag}");
        }

        foreach (int n in new[] { 0, 1, 3 })
            Assert.AreEqual(Math.Max(1, n), contract.GreaterThanZero(n), $"n > 0: {n}");
    }

    private static CompilationContext Compile(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");
        return context;
    }

    private static DoWhileConditionContract Deploy(CompilationContext context)
    {
        var engine = new TestEngine(true);
        return engine.Deploy<DoWhileConditionContract>(context.CreateExecutable(), context.CreateManifest());
    }

    public abstract class DoWhileConditionContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("equalsZeroRight")]
        public abstract int EqualsZeroRight(int n);

        [DisplayName("equalsZeroLeft")]
        public abstract int EqualsZeroLeft(int n);

        [DisplayName("notEqualsZeroRight")]
        public abstract int NotEqualsZeroRight(int n);

        [DisplayName("notEqualsZeroLeft")]
        public abstract int NotEqualsZeroLeft(int n);

        [DisplayName("equalsFalseRight")]
        public abstract int EqualsFalseRight(bool flag);

        [DisplayName("equalsFalseLeft")]
        public abstract int EqualsFalseLeft(bool flag);

        [DisplayName("notEqualsFalseRight")]
        public abstract int NotEqualsFalseRight(bool flag);

        [DisplayName("notEqualsFalseLeft")]
        public abstract int NotEqualsFalseLeft(bool flag);

        [DisplayName("greaterThanZero")]
        public abstract int GreaterThanZero(int n);
    }
}
