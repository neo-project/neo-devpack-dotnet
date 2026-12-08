// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NullableConditionalAccess.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_NullableConditionalAccess
{
    private const string Source = """
using Neo.SmartContract.Framework;
using System.ComponentModel;

public class Contract : SmartContract
{
    private sealed class Node
    {
        public Node? Child { get; set; }
        public int Value { get; set; }
    }

    private static int _fallbackCalls;

    [DisplayName("nestedValue")]
    public static int? NestedValue(bool hasRoot, bool hasChild)
    {
        Node? root = hasRoot ? new Node { Child = hasChild ? new Node { Value = 42 } : null } : null;
        return root?.Child?.Value;
    }

    [DisplayName("nestedValueOrDefault")]
    public static int NestedValueOrDefault(bool hasRoot, bool hasChild)
    {
        Node? root = hasRoot ? new Node { Child = hasChild ? new Node { Value = 42 } : null } : null;
        return root?.Child?.Value ?? Fallback();
    }

    [DisplayName("fallbackEvaluation")]
    public static int FallbackEvaluation(bool hasRoot, bool hasChild)
    {
        _fallbackCalls = 0;
        Node? root = hasRoot ? new Node { Child = hasChild ? new Node { Value = 42 } : null } : null;
        _ = root?.Child?.Value ?? Fallback();
        return _fallbackCalls;
    }

    private static int Fallback()
    {
        _fallbackCalls++;
        return 99;
    }
}
""";

    private const string ConditionalMethodSource = """
using Neo.SmartContract.Framework;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

public static class StringExtensions
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasSegment(this string receiver, string segment) => receiver.Contains(segment);
}

public class Contract : SmartContract
{
    [Flags]
    public enum SampleFlags { None = 0, First = 1, Second = 2 }

    [DisplayName("contains")]
    public static bool Contains(string? value) => value?.Contains("neo") == true;

    [DisplayName("startsWith")]
    public static bool StartsWith(string? value, string prefix) => value?.StartsWith(prefix) == true;

    [DisplayName("endsWith")]
    public static bool EndsWith(string? value, string suffix) => value?.EndsWith(suffix) == true;

    [DisplayName("indexOf")]
    public static int IndexOf(string? value) => value?.IndexOf("neo") ?? -1;

    [DisplayName("lastIndexOf")]
    public static int LastIndexOf(string? value) => value?.LastIndexOf(":") ?? -1;

    [DisplayName("replace")]
    public static string? Replace(string? value) => value?.Replace("a", "X");

    [DisplayName("insert")]
    public static string? Insert(string? value) => value?.Insert(1, "X");

    [DisplayName("substring")]
    public static string? Substring(string? value) => value?.Substring(1, 2);

    [DisplayName("toLower")]
    public static string? ToLower(string? value) => value?.ToLower();

    [DisplayName("nestedContains")]
    public static bool NestedContains(string? value) => value?.ToLower()?.Contains("neo") == true;

    [DisplayName("hasFlag")]
    public static bool HasFlag(bool present, int mask)
    {
        SampleFlags? flags = present ? (SampleFlags)mask : null;
        return flags?.HasFlag(SampleFlags.Second) == true;
    }

    [DisplayName("append")]
    public static string Append(bool present, string suffix)
    {
        StringBuilder? builder = present ? new StringBuilder("neo") : null;
        builder?.Append(suffix);
        return builder is null ? "" : builder.ToString();
    }

    [DisplayName("inlineExtension")]
    public static bool InlineExtension(string? value) => value?.HasSegment("neo") == true;
}
""";

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConditionalAccessAndCoalescingMatchCSharp(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<NullableConditionalAccessContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.IsNull(contract.NestedValue(false, false));
        Assert.IsNull(contract.NestedValue(true, false));
        Assert.AreEqual(new BigInteger(42), contract.NestedValue(true, true));

        Assert.AreEqual(new BigInteger(99), contract.NestedValueOrDefault(false, false));
        Assert.AreEqual(new BigInteger(99), contract.NestedValueOrDefault(true, false));
        Assert.AreEqual(new BigInteger(42), contract.NestedValueOrDefault(true, true));

        Assert.AreEqual(BigInteger.One, contract.FallbackEvaluation(false, false));
        Assert.AreEqual(BigInteger.One, contract.FallbackEvaluation(true, false));
        Assert.AreEqual(BigInteger.Zero, contract.FallbackEvaluation(true, true));

    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConditionalInstanceMethodsPreserveReceiverAndArguments(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(ConditionalMethodSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ConditionalMethodContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.IsFalse(contract.Contains(null));
        Assert.IsFalse(contract.Contains("a"));
        Assert.IsTrue(contract.Contains("super_neo"));

        Assert.IsFalse(contract.StartsWith(null, "neo"));
        Assert.IsFalse(contract.StartsWith("", "neo"));
        Assert.IsTrue(contract.StartsWith("neo_vm", "neo"));
        Assert.IsFalse(contract.EndsWith(null, ".neo"));
        Assert.IsFalse(contract.EndsWith("", ".neo"));
        Assert.IsTrue(contract.EndsWith("wallet.neo", ".neo"));

        Assert.AreEqual(new BigInteger(-1), contract.IndexOf(null));
        Assert.AreEqual(new BigInteger(6), contract.IndexOf("super_neo"));
        Assert.AreEqual(new BigInteger(-1), contract.LastIndexOf(null));
        Assert.AreEqual(new BigInteger(3), contract.LastIndexOf("a:b:c"));
        Assert.IsNull(contract.Replace(null));
        Assert.AreEqual("XbcXbc", contract.Replace("abcabc"));
        Assert.IsNull(contract.Insert(null));
        Assert.AreEqual("aXbc", contract.Insert("abc"));
        Assert.IsNull(contract.Substring(null));
        Assert.AreEqual("bc", contract.Substring("abcd"));
        Assert.IsNull(contract.ToLower(null));
        Assert.AreEqual("neo", contract.ToLower("NEO"));
        Assert.IsFalse(contract.NestedContains(null));
        Assert.IsTrue(contract.NestedContains("SUPER_NEO"));

        Assert.IsFalse(contract.HasFlag(false, 3));
        Assert.IsFalse(contract.HasFlag(true, 1));
        Assert.IsTrue(contract.HasFlag(true, 3));
        Assert.AreEqual("", contract.Append(false, "-n3"));
        Assert.AreEqual("neo-n3", contract.Append(true, "-n3"));
        Assert.IsFalse(contract.InlineExtension(null));
        Assert.IsFalse(contract.InlineExtension("a"));
        Assert.IsTrue(contract.InlineExtension("super_neo"));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConditionalAccessOnReceiverlessSmartContractPreservesStackAndVirtualDispatch(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class StatelessContract : SmartContract
            {
                private static int _counter;

                public class VirtualBox
                {
                    public virtual int VProp => 1;
                    public virtual int VDouble(int x) => x;
                }

                public class DerivedBox : VirtualBox
                {
                    public override int VProp => 21;
                    public override int VDouble(int x) => x * 3;
                }

                public int Prop => 42;
                public int ZeroArg() => 7;
                public int Double(int x) => x * 2;
                public virtual int VirtualProp => 1;
                public virtual int VirtualDouble(int x) => x;
                public virtual void VirtualIncrement() { }
                public int SelfConditionalVirtual(int x) => (this?.VirtualProp ?? -1) + (this?.VirtualDouble(x) ?? -1);
                public int SelfPlainVirtual(int x) => this.VirtualDouble(x);
                public int SelfPlainVirtualProp() => this.VirtualProp;
                public void Increment() { _counter++; }
                public int this[int index] => index + 10;

                public int SelfConditional(int x) => (this?.Prop ?? -1) + (this?.Double(x) ?? -1);
                public int SelfConditionalVirtualProp() => this?.VirtualProp ?? -1;
                public void SelfConditionalVirtualVoid() { _counter++; this?.VirtualIncrement(); }

                [DisplayName("testProp")]
                public static int TestProp(bool present)
                {
                    StatelessContract? c = present ? new StatelessContract() : null;
                    return (c?.Prop ?? -1) + (c?.Prop ?? -1);
                }

                [DisplayName("testMethod")]
                public static int TestMethod(bool present, int x)
                {
                    StatelessContract? c = present ? new StatelessContract() : null;
                    return (c?.ZeroArg() ?? -1) + (c?.Double(x) ?? -1);
                }

                [DisplayName("testVoid")]
                public static int TestVoid(bool present)
                {
                    _counter = 0;
                    StatelessContract? c = present ? new StatelessContract() : null;
                    c?.Increment();
                    c?.Increment();
                    return _counter;
                }

                [DisplayName("testIndex")]
                public static int TestIndex(bool present, int index)
                {
                    StatelessContract? c = present ? new StatelessContract() : null;
                    return c?[index] ?? -1;
                }

                [DisplayName("testVirtual")]
                public static int TestVirtual(bool present, int x)
                {
                    VirtualBox? b = present ? new DerivedBox() : null;
                    return (b?.VProp ?? -1) + (b?.VDouble(x) ?? -1);
                }

                [DisplayName("testThis")]
                public static int TestThis(int x) => new StatelessContract().SelfConditional(x);

                [DisplayName("testThisVirtualProp")]
                public static int TestThisVirtualProp() => new StatelessContract().SelfConditionalVirtualProp();

                [DisplayName("testThisVirtual")]
                public static int TestThisVirtual(int x) => new StatelessContract().SelfConditionalVirtual(x);

                [DisplayName("testPlainVirtual")]
                public static int TestPlainVirtual(int x) => new StatelessContract().SelfPlainVirtual(x);

                [DisplayName("testPlainVirtualProp")]
                public static int TestPlainVirtualProp() => new StatelessContract().SelfPlainVirtualProp();

                [DisplayName("testThisVirtualVoid")]
                public static int TestThisVirtualVoid()
                {
                    _counter = 0;
                    new StatelessContract().SelfConditionalVirtualVoid();
                    return _counter;
                }

                [DisplayName("testReceiverVirtual")]
                public static int TestReceiverVirtual(bool present, int x)
                {
                    StatelessContract? c = present ? new StatelessContract() : null;
                    return c?.VirtualDouble(x) ?? -1;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<StatelessConditionalContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(-2), contract.TestProp(false));
        Assert.AreEqual(new BigInteger(84), contract.TestProp(true));
        Assert.AreEqual(new BigInteger(-2), contract.TestMethod(false, 5));
        Assert.AreEqual(new BigInteger(17), contract.TestMethod(true, 5));
        Assert.AreEqual(BigInteger.Zero, contract.TestVoid(false));
        Assert.AreEqual(new BigInteger(2), contract.TestVoid(true));
        Assert.AreEqual(new BigInteger(-1), contract.TestIndex(false, 5));
        Assert.AreEqual(new BigInteger(15), contract.TestIndex(true, 5));
        Assert.AreEqual(new BigInteger(-2), contract.TestVirtual(false, 5));
        Assert.AreEqual(new BigInteger(36), contract.TestVirtual(true, 5));
        Assert.AreEqual(new BigInteger(54), contract.TestThis(6));

        // Virtual members on a receiverless contract need a receiver that carries the vtable.
        Assert.AreEqual(new BigInteger(1), contract.TestThisVirtualProp());
        Assert.AreEqual(new BigInteger(6), contract.TestThisVirtual(5));
        Assert.AreEqual(new BigInteger(5), contract.TestPlainVirtual(5));
        Assert.AreEqual(new BigInteger(1), contract.TestPlainVirtualProp());
        Assert.AreEqual(BigInteger.One, contract.TestThisVirtualVoid());
        Assert.AreEqual(new BigInteger(-1), contract.TestReceiverVirtual(false, 5));
        Assert.AreEqual(new BigInteger(5), contract.TestReceiverVirtual(true, 5));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void MultidimensionalArrayLengthWorksInConditionalAccessAndPatterns(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class MatrixLengthContract : SmartContract
            {
                [DisplayName("matrix2D")]
                public static int Matrix2D(bool present)
                {
                    int[,]? m = present ? new int[2, 3] : null;
                    return m?.Length ?? -1;
                }

                [DisplayName("matrixChained")]
                public static string MatrixChained(bool present)
                {
                    int[,]? m = present ? new int[2, 3] : null;
                    return m?.Length.ToString() ?? "null";
                }

                [DisplayName("matrix3D")]
                public static int Matrix3D()
                {
                    int[,,]? cube = new int[2, 3, 4];
                    return cube?.Length ?? -1;
                }

                [DisplayName("zeroDims")]
                public static int ZeroDims(bool emptyOuter)
                {
                    int[,]? m = emptyOuter ? new int[0, 3] : new int[2, 0];
                    return m?.Length ?? -1;
                }

                [DisplayName("patternLength")]
                public static bool PatternLength(int expected)
                {
                    int[,] m = new int[2, 3];
                    return expected == 6 ? m is { Length: 6 } : m is { Length: 2 };
                }

                [DisplayName("jaggedAnd1D")]
                public static int JaggedAnd1D()
                {
                    int[]? a = new int[5];
                    int[][]? j = new int[2][];
                    return (a?.Length ?? 0) * 10 + (j?.Length ?? 0);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<MatrixLengthContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(-1), contract.Matrix2D(false));
        Assert.AreEqual(new BigInteger(6), contract.Matrix2D(true));
        Assert.AreEqual("null", contract.MatrixChained(false));
        Assert.AreEqual("6", contract.MatrixChained(true));
        Assert.AreEqual(new BigInteger(24), contract.Matrix3D());
        Assert.AreEqual(BigInteger.Zero, contract.ZeroDims(true));
        Assert.AreEqual(BigInteger.Zero, contract.ZeroDims(false));
        Assert.IsTrue(contract.PatternLength(6));
        Assert.IsFalse(contract.PatternLength(2));
        Assert.AreEqual(new BigInteger(52), contract.JaggedAnd1D());
    }

    public abstract class NullableConditionalAccessContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("nestedValue")] public abstract BigInteger? NestedValue(bool hasRoot, bool hasChild);
        [DisplayName("nestedValueOrDefault")] public abstract BigInteger? NestedValueOrDefault(bool hasRoot, bool hasChild);
        [DisplayName("fallbackEvaluation")] public abstract BigInteger? FallbackEvaluation(bool hasRoot, bool hasChild);
    }

    public abstract class ConditionalMethodContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("contains")] public abstract bool Contains(string? value);
        [DisplayName("startsWith")] public abstract bool StartsWith(string? value, string prefix);
        [DisplayName("endsWith")] public abstract bool EndsWith(string? value, string suffix);
        [DisplayName("indexOf")] public abstract BigInteger? IndexOf(string? value);
        [DisplayName("lastIndexOf")] public abstract BigInteger? LastIndexOf(string? value);
        [DisplayName("replace")] public abstract string? Replace(string? value);
        [DisplayName("insert")] public abstract string? Insert(string? value);
        [DisplayName("substring")] public abstract string? Substring(string? value);
        [DisplayName("toLower")] public abstract string? ToLower(string? value);
        [DisplayName("nestedContains")] public abstract bool NestedContains(string? value);
        [DisplayName("hasFlag")] public abstract bool HasFlag(bool present, int mask);
        [DisplayName("append")] public abstract string Append(bool present, string suffix);
        [DisplayName("inlineExtension")] public abstract bool InlineExtension(string? value);
    }

    public abstract class StatelessConditionalContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("testProp")] public abstract BigInteger? TestProp(bool present);
        [DisplayName("testMethod")] public abstract BigInteger? TestMethod(bool present, int x);
        [DisplayName("testVoid")] public abstract BigInteger? TestVoid(bool present);
        [DisplayName("testIndex")] public abstract BigInteger? TestIndex(bool present, int index);
        [DisplayName("testVirtual")] public abstract BigInteger? TestVirtual(bool present, int x);
        [DisplayName("testThis")] public abstract BigInteger? TestThis(int x);
        [DisplayName("testThisVirtualProp")] public abstract BigInteger? TestThisVirtualProp();
        [DisplayName("testThisVirtual")] public abstract BigInteger? TestThisVirtual(int x);
        [DisplayName("testPlainVirtual")] public abstract BigInteger? TestPlainVirtual(int x);
        [DisplayName("testPlainVirtualProp")] public abstract BigInteger? TestPlainVirtualProp();
        [DisplayName("testThisVirtualVoid")] public abstract BigInteger? TestThisVirtualVoid();
        [DisplayName("testReceiverVirtual")] public abstract BigInteger? TestReceiverVirtual(bool present, int x);
    }

    public abstract class MatrixLengthContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("matrix2D")] public abstract BigInteger? Matrix2D(bool present);
        [DisplayName("matrixChained")] public abstract string? MatrixChained(bool present);
        [DisplayName("matrix3D")] public abstract BigInteger? Matrix3D();
        [DisplayName("zeroDims")] public abstract BigInteger? ZeroDims(bool emptyOuter);
        [DisplayName("patternLength")] public abstract bool PatternLength(int expected);
        [DisplayName("jaggedAnd1D")] public abstract BigInteger? JaggedAnd1D();
    }
}
