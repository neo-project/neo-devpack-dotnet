// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_LocalFunctionSyntax.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.CSharp.UnitTests;
using Neo.Json;
using Neo.SmartContract.Testing;
using System;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests.Syntax;

[TestClass]
public class UnitTest_LocalFunctionSyntax
{
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void NonCapturingLocalFunctions_CompileAndRun(CompilationOptions.OptimizationType optimization)
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private int _unusedInstanceField = 7;

                private static void IncrementValue(ref int value)
                {
                    value++;
                }

                private static void AssignValue(int source, out int target)
                {
                    target = source * 3;
                }

                [DisplayName("BasicAndStatic")]
                public static int BasicAndStatic(int x, int y)
                {
                    int Add(int a, int b)
                    {
                        return a + b;
                    }

                    static int Double(int value) => value * 2;
                    return Double(Add(x, y));
                }

                [DisplayName("Recursive")]
                public static int Recursive(int n)
                {
                    static int Factorial(int value) => value <= 1 ? 1 : value * Factorial(value - 1);
                    return Factorial(n);
                }

                [DisplayName("VoidAndNested")]
                public static int VoidAndNested(int x)
                {
                    int result = 0;
                    void Set()
                    {
                        static int Compute(int v)
                        {
                            int Inc(int n) => n + 1;
                            return Inc(v) * 3;
                        }
                        _ = Compute(1);
                    }
                    Set();
                    int _helper(int v) => v + 5;
                    result = _helper(x);
                    return result;
                }

                [DisplayName("UnusedLocalFunction")]
                public static int UnusedLocalFunction()
                {
                    int Add(int a, int b) => a + b;
                    return 42;
                }

                [DisplayName("NonCapturingInInstanceMethod")]
                public int NonCapturingInInstanceMethod(int value)
                {
                    int Triple(int n) => n * 3;
                    return Triple(value) + _unusedInstanceField;
                }

                [DisplayName("CheckedOverflow")]
                public static int CheckedOverflow(int a, int b)
                {
                    checked
                    {
                        int CheckedAdd(int x, int y) => x + y;
                        return CheckedAdd(a, b);
                    }
                }

                [DisplayName("ForwardCallAndRefOut")]
                public static int ForwardCallAndRefOut(int value)
                {
                    int current = value;
                    Increment(ref current);
                    if (TryDouble(current, out int doubled))
                        return doubled;
                    return -1;

                    void Increment(ref int x) => x++;

                    static bool TryDouble(int input, out int output)
                    {
                        output = input * 2;
                        return input >= 0;
                    }
                }

                [DisplayName("NestedLambdaCapturingLocalFunctionParam")]
                public static int NestedLambdaCapturingLocalFunctionParam(int value)
                {
                    int Apply(int baseValue)
                    {
                        Func<int, int> adder = delta => baseValue + delta;
                        return adder(3);
                    }
                    int ExprApply(int baseValue) => ((Func<int, int>)(delta => baseValue + delta))(2);
                    Func<int, int> outerAdder = delta => value + delta;
                    return Apply(value) + ExprApply(value) + outerAdder(1);
                }

                [DisplayName("ConditionalRefInLocalFunction")]
                public static int ConditionalRefInLocalFunction(int value, bool change)
                {
                    static int Helper(int x, bool update)
                    {
                        if (update) IncrementValue(ref x);
                        return x;
                    }
                    return Helper(value, change);
                }

                [DisplayName("ConditionalLocalRefAndOutInLocalFunction")]
                public static int ConditionalLocalRefAndOutInLocalFunction(int value, bool change)
                {
                    int Helper(int seed, bool update)
                    {
                        int local = seed;
                        int assigned = seed + 10;
                        if (update)
                        {
                            IncrementValue(ref local);
                            AssignValue(seed, out assigned);
                        }
                        return local * 100 + assigned;
                    }
                    return Helper(value, change);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<LocalFunctionContract>(context.CreateExecutable(), context.CreateManifest());

        // Keep the executable optimized. Inspect the standalone helper signatures before inlining.
        var debugContext = context;
        if (context.LastIrOptimizationReport is { CallsInlined: > 0 })
        {
            var debugOptions = TestHelper.CreateDefaultOptions();
            debugOptions.Optimize = optimization;
            debugOptions.NoInline = true;
            debugContext = TestHelper.CompileSingleContract(source, debugOptions);
            Assert.IsTrue(debugContext.Success, string.Join(Environment.NewLine, debugContext.Diagnostics));
        }
        var debugMethods = (JArray)debugContext.CreateDebugInformation()["methods"]!;
        var addDebug = debugMethods.OfType<JObject>().Single(m => m["name"]!.AsString() == "Contract,Add");
        CollectionAssert.AreEqual(
            new[] { "a,Integer,0", "b,Integer,1" },
            ((JArray)addDebug["params"]!).Select(p => p!.AsString()).ToArray());
        var tripleDebug = debugMethods.OfType<JObject>().Single(m => m["name"]!.AsString() == "Contract,Triple");
        CollectionAssert.AreEqual(
            new[] { "n,Integer,0" },
            ((JArray)tripleDebug["params"]!).Select(p => p!.AsString()).ToArray());

        Assert.AreEqual(new BigInteger(14), contract.BasicAndStatic(3, 4));
        Assert.AreEqual(new BigInteger(120), contract.Recursive(5));
        Assert.AreEqual(new BigInteger(15), contract.VoidAndNested(10));
        Assert.AreEqual(new BigInteger(42), contract.UnusedLocalFunction());
        Assert.AreEqual(new BigInteger(19), contract.NonCapturingInInstanceMethod(4));
        Assert.AreEqual(new BigInteger(11), contract.CheckedOverflow(5, 6));
        Assert.AreEqual(new BigInteger(12), contract.ForwardCallAndRefOut(5));
        Assert.AreEqual(new BigInteger(27), contract.NestedLambdaCapturingLocalFunctionParam(7));
        Assert.AreEqual(new BigInteger(5), contract.ConditionalRefInLocalFunction(5, false));
        Assert.AreEqual(new BigInteger(6), contract.ConditionalRefInLocalFunction(5, true));
        Assert.AreEqual(new BigInteger(515), contract.ConditionalLocalRefAndOutInLocalFunction(5, false));
        Assert.AreEqual(new BigInteger(615), contract.ConditionalLocalRefAndOutInLocalFunction(5, true));
    }

    [TestMethod]
    public void UnsupportedLocalFunctions_AreRejectedByAnalyzerAndCompiler()
    {
        AssertRejectedByBoth("""
            public static int CapturesLocal(int x)
            {
                int Add(int y) => x + y;
                return Add(1);
            }
            """, "capture enclosing variables");

        AssertRejectedByBoth("""
            public static int ForwardCallCapturesLocal(int x)
            {
                return Add(1);
                int Add(int y) => x + y;
            }
            """, "capture enclosing variables");

        AssertRejectedByBoth("""
            public static int WriteOnlyCapture()
            {
                int x = 0;
                void Set() { x = 5; }
                Set();
                return x;
            }
            """, "capture enclosing variables");

        AssertRejectedByBoth("""
            private int _offset = 3;
            public int CapturesThis(int x)
            {
                int Add(int y) => y + _offset;
                return Add(x);
            }
            """, "capture enclosing variables");

        AssertRejectedByBoth("""
            public static int Generic(int x)
            {
                T Identity<T>(T value) => value;
                return Identity(x);
            }
            """, "Generic local functions are not supported");

        AssertRejectedByBoth("""
            private static T Echo<T>(T value)
            {
                static T Wrap(T input) => input;
                return Wrap(value);
            }
            public static int CallGeneric(int x) => Echo(x);
            """, "Local functions inside generic types or methods are not supported");

        AssertRejectedByBoth("""
            private class GenericBox<T>
            {
                public static T MakeDefault()
                {
                    static T Wrap() => default!;
                    return Wrap();
                }
            }
            public static int CallGenericType() => GenericBox<int>.MakeDefault();
            """, "Local functions inside generic types or methods are not supported");

        AssertRejectedByBoth("""
            public static int RefReturn(int x)
            {
                ref int Select(ref int value) => ref value;
                ref int alias = ref Select(ref x);
                return alias;
            }
            """, "returning by reference are not supported");

        AssertRejectedByBoth("""
            public static int RefReadonlyReturn(int x)
            {
                ref readonly int Select(ref int value) => ref value;
                ref readonly int alias = ref Select(ref x);
                return alias;
            }
            """, "returning by reference are not supported");

        AssertRejectedByBoth("""
            public static int ExternLocal()
            {
                [System.Runtime.InteropServices.DllImport("native")]
                static extern int NativeCall();
                return NativeCall();
            }
            """, "Extern local functions are not supported");

        AssertRejectedByBoth("""
            public static int AsyncLocal()
            {
                static async System.Threading.Tasks.Task Work()
                {
                    await System.Threading.Tasks.Task.CompletedTask;
                }
                _ = Work();
                return 0;
            }
            """, "Async local functions are not supported");
    }

    private static void AssertRejectedByBoth(string classMembers, string expectedCompilerMessage)
    {
        Helper.AssertClassCompilationFails(classMembers, expectedCompilerMessage);

        var source = $$"""
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                {{classMembers}}
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsFalse(context.Success, $"Expected compiler to reject:\n{classMembers}");
        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString()));
        StringAssert.Contains(diagnostics, expectedCompilerMessage);
    }

    public abstract class LocalFunctionContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract BigInteger? BasicAndStatic(BigInteger? x, BigInteger? y);
        public abstract BigInteger? Recursive(BigInteger? n);
        public abstract BigInteger? VoidAndNested(BigInteger? x);
        public abstract BigInteger? UnusedLocalFunction();
        public abstract BigInteger? NonCapturingInInstanceMethod(BigInteger? value);
        public abstract BigInteger? CheckedOverflow(BigInteger? a, BigInteger? b);
        public abstract BigInteger? ForwardCallAndRefOut(BigInteger? value);
        public abstract BigInteger? NestedLambdaCapturingLocalFunctionParam(BigInteger? value);
        public abstract BigInteger? ConditionalRefInLocalFunction(BigInteger? value, bool? change);
        public abstract BigInteger? ConditionalLocalRefAndOutInLocalFunction(BigInteger? value, bool? change);
    }
}
