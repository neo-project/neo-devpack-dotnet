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
    public void ImplicitBaseConstructorRecursionReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> current = () => n;
                    if (n > 0) new Derived();
                    return current();
                }
            }

            public class Base
            {
                protected Base() { Contract.Run(0); }
            }

            public class Middle : Base { }
            public class Derived : Middle { }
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
            ("private static int Apply(Func<int, int> f, int x) => f(x);", "Apply(v => v, n);", "Apply(Run, n - 1)"),
            ("""
                private static int Identity(int x) => x;
                private static int Apply(Func<int, int> f, int x) => f(x);
                private static Func<int, int>[] Next = { Run };
                """, "Apply(Identity, n);", "Apply(Next[0], n - 1)"),
            ("""
                private static int Identity(int x) => x;
                private static int Apply(Func<int, int> f, int x) => f(x);
                private static int Forward(int x) => Apply(Run, x);
                """, "Apply(Identity, n);", "Apply(Forward, n - 1)"),
            ("private static void Set(out Func<int, int> f) => f = Run;", "Func<int, int> next = v => v; Set(out next);", "next(n - 1)"),
            ("private static void Set(ref Func<int, int> f) => f = Run;", "Func<int, int> next = v => v; Set(ref next);", "next(n - 1)"),
            ("private static Func<int, int> Next = v => v; private static void Set(out Func<int, int> f) => f = Run;", "Set(out Next);", "Next(n - 1)"),
            ("", "Func<int, int> next = v => v; (next, _) = ((Func<int, int>)Run, 0);", "next(n - 1)"),
            ("private static Func<int, int> Next = v => v;", "(_, Next) = (0, (Func<int, int>)Run);", "Next(n - 1)"),
            ("", "Func<int, int>[] callbacks = { Run };", "callbacks[0](n - 1)"),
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

    [TestMethod]
    [DataRow("public int Value => Contract.Run(0);", "int result = helper.Value;")]
    [DataRow("public int Value { set { Contract.Run(value); } }", "helper.Value = 0;")]
    [DataRow("public int this[int n] => Contract.Run(n);", "int result = helper[0];")]
    [DataRow("public int this[int n] { set => Contract.Run(value); }", "helper[0] = 0;")]
    [DataRow("public static int operator +(Helper h, int n) => Contract.Run(n);", "int result = helper + 0;")]
    [DataRow("public static int operator -(Helper h) => Contract.Run(0);", "int result = -helper;")]
    [DataRow("public static implicit operator int(Helper h) => Contract.Run(0);", "int result = helper;")]
    [DataRow("private int value = Contract.Run(0);", "")]
    [DataRow("public int Value { get; } = Contract.Run(0); public Helper() { }", "")]
    public void ImplicitCallsReportRecursion(string members, string statement)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> read = () => n;
                    var helper = new Helper();
                    {{statement}}
                    return read();
                }
            }

            public class Helper { {{members}} }
            """;
        AssertReportsCapture(source, CompilationOptions.OptimizationType.All);
    }

    [TestMethod]
    [DataRow("interface", "", "", false)]
    [DataRow("interface", "", "", true)]
    [DataRow("abstract class", "public abstract", "override", false)]
    [DataRow("abstract class", "public abstract", "override", true)]
    public void DelegateFactoriesFollowConcreteImplementations(string kind, string declaration, string implementation, bool recursive)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> read = () => n;
                    Provider p = new Helper();
                    return p.Get()() + read();
                }
            }

            public {{kind}} Provider { {{declaration}} Func<int> Get(); }
            public class Helper : Provider { public {{implementation}} Func<int> Get() => () => {{(recursive ? "Contract.Run(0)" : "1")}}; }
            """;
        if (recursive)
        {
            AssertReportsCapture(source, CompilationOptions.OptimizationType.All);
            return;
        }

        var context = TestHelper.CompileSingleContract(source);
        if (kind == "interface")
        {
            // Interface dispatch is still unsupported by the VM lowering step.
            Assert.IsFalse(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture));
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.InterfaceCall),
                string.Join(Environment.NewLine, context.Diagnostics));
            return;
        }

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<RecursiveContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(4, contract.Run(3));
    }

    [TestMethod]
    [DataRow("Set(out next);")]
    [DataRow("Replace(ref next);")]
    [DataRow("(next, _) = ((Func<int>)One, 0);")]
    public void NonRecursiveDelegateWritesRemainSupported(string statement)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                private static int One() => 1;
                private static void Set(out Func<int> f) => f = One;
                private static void Replace(ref Func<int> f) => f = One;

                public static int Run(int n)
                {
                    Func<int> read = () => n;
                    Func<int> next = () => 0;
                    {{statement}}
                    return next() + read();
                }
            }
            """;
        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    [DataRow("foreach (var callback in callbacks) return callback() + read(); return read();")]
    [DataRow("return callbacks[0]() + read();")]
    public void UnresolvedListElementsReportCapture(string statement)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Run(Func<int>[] arr, int n)
                {
                    Func<int> read = () => n;
                    var callbacks = new List<Func<int>>();
                    callbacks.Add(arr[0]);
                    {{statement}}
                }
            }
            """;
        AssertReportsCapture(source, CompilationOptions.OptimizationType.All);
    }

    [TestMethod]
    [DataRow("Set(out var next);")]
    [DataRow("Set(out Func<int, int> next);")]
    [DataRow("(var next, _) = ((Func<int, int>)Run, 0);")]
    [DataRow("var (next, _) = ((Func<int, int>)Run, 0);")]
    [DataRow("var (_, (next, _)) = (0, ((Func<int, int>)Run, 1));")]
    public void DelegateDeclarationWritesReportCapture(string statement)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                private static void Set(out Func<int, int> f) => f = Run;

                public static int Run(int n)
                {
                    Func<int> read = () => n;
                    {{statement}}
                    if (n < 0) next = v => v;
                    return n == 0 ? read() : next(n - 1) + read();
                }
            }
            """;
        AssertReportsCapture(source, CompilationOptions.OptimizationType.All);
    }

    [TestMethod]
    [DataRow("class Base { protected Base() { Contract.Run(0); } } class Derived() : Base", "new Derived()")]
    [DataRow("class Base(int x) { } class Derived(int x) : Base(Contract.Run(x))", "new Derived(n - 1)")]
    [DataRow("class Base { protected Base(int x) { Contract.Run(x); } } class Derived(int x) : Base(x)", "new Derived(n - 1)")]
    public void PrimaryConstructorRecursionReportsCapture(string types, string creation)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;

            {{types}} { }
            public class Contract : SmartContract
            {
                public static int Run(int n)
                {
                    Func<int> read = () => n;
                    if (n > 0) _ = {{creation}};
                    return read();
                }
            }
            """;
        AssertReportsCapture(source, CompilationOptions.OptimizationType.All);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void SecondHelperCallWithCastDelegateReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                private static int Identity(int x) => x;
                private static int Apply(Func<int, int> f, int x) => f(x);
                private static int Step(int x) => Run(x, (Func<int, int>)Step);

                private static int Run(int n, object cbObj)
                {
                    Func<int> current = () => n;
                    if (n == 0) return current();
                    int a = Apply(Identity, 0);
                    int b = Apply((Func<int, int>)cbObj, n - 1);
                    return a + b + current();
                }

                public static int Entry(int n) => Run(n, (Func<int, int>)Step);
            }
            """;
        AssertReportsCapture(source, optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnrelatedAndUnusedDelegateArgumentsDoNotReportRecursion(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                private static int Identity(int n) => n;
                private static int Apply(Func<int, int> f, int n) => f(n);
                private static int Ignore(Func<int, int> f, int n) => n;
                public static int Other(int n) => Apply(Run, n);

                public static int Run(int n)
                {
                    Func<int> read = () => n;
                    return Apply(Identity, Ignore(Run, n)) + read();
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<RecursiveContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(6, contract.Run(3));
    }

    private static void AssertReportsCapture(string source, CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsFalse(context.Success, source);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture &&
            d.GetMessage().Contains("recursive method", StringComparison.Ordinal)),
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
