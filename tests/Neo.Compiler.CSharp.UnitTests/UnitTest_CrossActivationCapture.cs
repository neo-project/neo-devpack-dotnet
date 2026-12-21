// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_CrossActivationCapture.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_CrossActivationCapture
{
    [TestMethod]
    [DataRow("public static System.Func<int> Factory(int n) => () => n;")]
    [DataRow("public static int Recursive(int n) { System.Func<int> f = () => n; return n == 0 ? 0 : Recursive(n - 1) + f(); }")]
    [DataRow("public static int RecursiveRead(int n) { System.Func<int> f = () => n; return n == 0 ? 0 : RecursiveRead(n - 1) + n; }")]
    [DataRow("public static System.Func<int> Factory(int n) { System.Func<int> f = () => n; return f; }")]
    [DataRow("public static Neo.SmartContract.Framework.List<System.Func<int>> Factory(int n) { var list = new Neo.SmartContract.Framework.List<System.Func<int>>(); list.Add(() => n); return list; }")]
    public void CrossActivationCapture_ReportsError(string method)
    {
        var source = "using Neo.SmartContract.Framework; public class Contract : SmartContract { " + method + " }";
        var context = TestHelper.CompileSingleContract(source);
        Assert.IsFalse(context.Success);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join("\n", context.Diagnostics.Select(d => d.ToString())));
    }

    [TestMethod]
    public void LocalCapture_RemainsSupported()
    {
        const string source = "using Neo.SmartContract.Framework; public class Contract : SmartContract { public static int Local(int n) { System.Func<int> f = () => n; return f(); } }";
        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics.Select(d => d.ToString())));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DelegateCallbackReentry_ReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Probe() => WithCallback(() => WithCallback(null, 100), 1);

                private static int WithCallback(Func<int> callback, int value)
                {
                    int captured = value;
                    Func<int> read = () => captured;
                    if (callback is not null) callback();
                    return read();
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsFalse(context.Success);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void GenericDelegateCallbackReentry_ReportsCapture(CompilationOptions.OptimizationType optimization, bool genericType)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(CreateGenericCallbackContract(genericType, true), options);
        Assert.IsFalse(context.Success);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join("\n", context.Diagnostics.Select(d => d.ToString())));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GenericNonRecursiveCallback_RemainsSupported(bool genericType)
    {
        var context = TestHelper.CompileSingleContract(CreateGenericCallbackContract(genericType, false));
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics.Select(d => d.ToString())));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void GenericLocalLambdaReentry_ReportsCapture(CompilationOptions.OptimizationType optimization, bool genericType)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(CreateLocalLambdaContract(genericType, true), options);
        Assert.IsFalse(context.Success);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GenericNonRecursiveLocalLambda_RemainsSupported(bool genericType)
    {
        var context = TestHelper.CompileSingleContract(CreateLocalLambdaContract(genericType, false));
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }

    private static string CreateLocalLambdaContract(bool genericType, bool reenter)
    {
        var outer = genericType ? "Helper<string>.Read" : "Helper.Read<string>";
        var inner = genericType ? "Helper<int>.Read" : "Helper.Read<int>";
        var callback = reenter ? $"() => {inner}(100, false)" : "() => 5";
        return $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Probe() => {{outer}}("hello", true).Length;
            }

            public static class {{(genericType ? "Helper<T>" : "Helper")}}
            {
                public static T {{(genericType ? "Read" : "Read<T>")}}(T value, bool recurse)
                {
                    Func<T> read = () => value;
                    Func<int> callback = {{callback}};
                    if (recurse) callback();
                    return read();
                }
            }
            """;
    }

    [TestMethod]
    public void GenericCallbackAfterIndirectInvocation_RemainsSupported()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Probe() => Read(() => 5, 1);

                private static T Read<T>(Func<int> callback, T value)
                {
                    Func<T> read = () => value;
                    Func<int>[] delegates = new Func<int>[] { callback };
                    delegates[0]();
                    callback.Invoke();
                    return read();
                }
            }
            """;
        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    public void GenericUnusedDelegateParameter_RemainsSupported()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Probe() => Read(() => Read<int>(null, 100), 1);

                private static T Read<T>(Func<int>? callback, T value)
                {
                    Func<T> read = () => value;
                    return read();
                }
            }
            """;
        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GenericDelegateParameterInvokedByLocalLambda_ReportsCapture(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Probe() => Read(() => Read<int>(null, 100), "hello").Length;

                private static T Read<T>(Func<int>? callback, T value)
                {
                    Func<T> read = () => value;
                    Func<int> invoke = () => callback!.Invoke();
                    if (callback is not null) invoke();
                    return read();
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsFalse(context.Success);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join(Environment.NewLine, context.Diagnostics));
    }

    private static string CreateGenericCallbackContract(bool genericType, bool reenter)
    {
        var helperType = genericType ? "Helper<int>" : "Helper";
        var callback = reenter ? $"() => {helperType}.WithCallback(null, 100)" : "() => 5";
        return $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Probe() => {{helperType}}.WithCallback({{callback}}, 1);
            }

            public static class {{(genericType ? "Helper<T>" : "Helper")}}
            {
                public static T {{(genericType ? "WithCallback" : "WithCallback<T>")}}(Func<T>? callback, T value)
                {
                    Func<T> read = () => value;
                    if (callback is not null) callback();
                    return read();
                }
            }
            """;
    }

    [TestMethod]
    public void NonRecursiveCallback_RemainsSupported()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Probe() => WithCallback(() => 5, 1);

                private static int WithCallback(Func<int> callback, int value)
                {
                    int captured = value;
                    Func<int> read = () => captured;
                    callback();
                    return read();
                }
            }
            """;
        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }
}
