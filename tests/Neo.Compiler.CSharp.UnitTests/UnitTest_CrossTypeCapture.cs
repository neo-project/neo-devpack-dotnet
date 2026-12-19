// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_CrossTypeCapture.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System.Linq;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_CrossTypeCapture
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void InterfaceImplementationRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    ICall next = new Handler();
                    return n == 0 ? current() : next.Call(n - 1) + current();
                }
            }

            public interface ICall
            {
                int Call(int n);
            }

            public class Handler : ICall
            {
                public int Call(int n) => Contract.Run(n);
            }
            """;
        AssertReportsCapture(source, optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ExplicitInterfaceImplementationRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    ICall next = new Handler();
                    return n == 0 ? current() : next.Call(n - 1) + current();
                }
            }

            public interface ICall
            {
                int Call(int n);
            }

            public class Handler : ICall
            {
                int ICall.Call(int n) => Contract.Run(n);
            }
            """;
        AssertReportsCapture(source, optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void VirtualOverrideRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    Base next = new Derived();
                    return n == 0 ? current() : next.Call(n - 1) + current();
                }
            }

            public class Base
            {
                public virtual int Call(int n) => 0;
            }

            public class Derived : Base
            {
                public override int Call(int n) => Contract.Run(n);
            }
            """;
        AssertReportsCapture(source, optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DelegateBodyRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    Func<int, int> next = value => Run(value);
                    return n == 0 ? current() : next(n - 1) + current();
                }
            }
            """;
        AssertReportsCapture(source, optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnusedDelegateBodyDoesNotReportRecursion(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    Func<int> unused = () => Run(n);
                    return current();
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DelegateArgumentRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    return n == 0 ? current() : Invoke(() => Run(n - 1)) + current();
                }

                private static int Invoke(Func<int> callback) => callback();
            }
            """;
        AssertReportsCapture(source, optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConstructorRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    return n == 0 ? current() : new Helper(n - 1).Value + current();
                }
            }

            public class Helper
            {
                public int Value;
                public Helper(int n) { Value = Contract.Run(n); }
            }
            """;
        AssertReportsCapture(source, optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void IndirectDelegateTargetsReportCapture(CompilationOptions.OptimizationType optimization)
    {
        (string members, string setup, string invocation)[] cases =
        [
            ("", "Func<int, int> next = Run;", "next(n - 1)"),
            ("private static T Apply<T>(Func<T, T> f, T x) => f(x);", "", "Apply<int>(Run, n - 1)"),
            ("", "Func<int, int> next = v => v; next = v => Run(v);", "next(n - 1)"),
            ("", "Func<int, int> next = v => v; next = Run;", "next(n - 1)"),
            ("private static Func<int, int> Next = v => Run(v);", "", "Next(n - 1)"),
            ("private static Func<int, int> Next; private static void Set() => Next = Run;", "Set();", "Next(n - 1)"),
            ("private static Func<int, int> Next => Run;", "", "Next(n - 1)"),
            ("private static Func<int, int> Next() => Run;", "", "Next()(n - 1)"),
            ("private static Func<int, int> Next() { return Run; }", "", "Next()(n - 1)"),
            ("private static Func<int, int> Next { get; set; }", "Next = Run;", "Next(n - 1)"),
            ("", "Func<int, int> next = Run; Func<int, int> alias = next;", "alias.Invoke(n - 1)"),
        ];
        foreach (var (members, setup, invocation) in cases)
        {
            string source = $$"""
                using Neo.SmartContract.Framework;
                using System;

                public class Contract : SmartContract
                {
                    {{members}}
                    public static int Run(int n)
                    {
                        Func<int> current = () => n;
                        {{setup}}
                        return n == 0 ? current() : {{invocation}} + current();
                    }
                }
                """;
            AssertReportsCapture(source, optimization);
        }
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void NonRecursiveDelegateTargetsDoNotReportCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                private static int Identity(int n) => n;
                private static Func<int, int> Next = Identity;
                private static Func<int, int> Property => Next;
                private static Func<int, int> Factory() => Property;
                private static int Apply(Func<int, int> f, int n) => f(n);

                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    Func<int, int> unused = Run;
                    Func<int, int> alsoUnused = v => v;
                    alsoUnused = v => Run(v);
                    var callbacks = new Neo.SmartContract.Framework.List<Func<int>>();
                    callbacks.Add(() => n);
                    int sum = 0;
                    foreach (var callback in callbacks)
                        sum += callback();
                    return Apply(Factory(), n) + current() + sum;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }

    private static void AssertReportsCapture(string source, CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsFalse(context.Success, source);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void CrossTypeRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    return n == 0 ? 0 : Other.Next(n - 1) + current();
                }
            }

            public static class Other
            {
                public static int Next(int n) => Contract.Run(n);
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsFalse(context.Success, source);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnrelatedRecursiveHelperCanStillRun(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    return Other.Run(n) + current();
                }
            }

            public static class Other
            {
                public static int Run(int n) => n == 0 ? 0 : 1 + Run(n - 1);
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<RecursiveContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(6, contract.Run(3));
    }

    public abstract class RecursiveContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run(BigInteger n);
    }
}
