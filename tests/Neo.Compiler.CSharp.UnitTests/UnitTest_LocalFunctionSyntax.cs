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
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private int _unusedInstanceField = 7;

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
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<LocalFunctionContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(14), contract.BasicAndStatic(3, 4));
        Assert.AreEqual(new BigInteger(120), contract.Recursive(5));
        Assert.AreEqual(new BigInteger(15), contract.VoidAndNested(10));
        Assert.AreEqual(new BigInteger(42), contract.UnusedLocalFunction());
        Assert.AreEqual(new BigInteger(19), contract.NonCapturingInInstanceMethod(4));
        Assert.AreEqual(new BigInteger(11), contract.CheckedOverflow(5, 6));
    }

    [TestMethod]
    public void UnsupportedLocalFunctions_AreRejected()
    {
        Helper.AssertClassCompilationFails(@"
public static int CapturesLocal(int x)
{
    int Add(int y) => x + y;
    return Add(1);
}", "Capturing a parameter must be rejected.");

        Helper.AssertClassCompilationFails(@"
private int _offset = 3;
public int CapturesThis(int x)
{
    int Add(int y) => y + _offset;
    return Add(x);
}", "Capturing 'this' must be rejected.");

        Helper.AssertClassCompilationFails(@"
public static int Generic(int x)
{
    T Identity<T>(T value) => value;
    return Identity(x);
}", "Generic local functions must be rejected.");

        Helper.AssertClassCompilationFails(@"
public static int RefReturn(int x)
{
    ref int Select(ref int value) => ref value;
    ref int alias = ref Select(ref x);
    return alias;
}", "Ref-returning local functions must be rejected.");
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
    }
}
