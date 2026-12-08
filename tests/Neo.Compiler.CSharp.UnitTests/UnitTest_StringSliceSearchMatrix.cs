// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StringSliceSearchMatrix.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the repository or
// http://www.opensource.org/licenses/mit-license.php for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StringSliceSearchMatrix
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.ComponentModel;

        public class Contract : SmartContract
        {
            [DisplayName("substring")]
            public static string Substring(string value, int start, int length) => value.Substring(start, length);

            [DisplayName("substringToEnd")]
            public static string SubstringToEnd(string value, int start) => value.Substring(start);

            [DisplayName("constantBoundsCase")]
            public static string ConstantBoundsCase(string value, int mode) => mode switch
            {
                0 => value.Substring(1, 2),
                1 => value.Substring(1, 0),
                2 => value.Substring(1, 3),
                3 => value.Substring(-1, 1),
                4 => value.Substring(1, -1),
                _ => value.Substring(4, 0)
            };

            [DisplayName("constantStart")]
            public static string ConstantStart(string value, int length) => value.Substring(1, length);

            [DisplayName("constantNegativeStart")]
            public static string ConstantNegativeStart(string value, int length) => value.Substring(-1, length);

            [DisplayName("constantLength")]
            public static string ConstantLength(string value, int start) => value.Substring(start, 2);

            [DisplayName("constantNegativeLength")]
            public static string ConstantNegativeLength(string value, int start) => value.Substring(start, -1);

            [DisplayName("constantEmptyLength")]
            public static string ConstantEmptyLength(string value, int start) => value.Substring(start, 0);

            [DisplayName("indexOf")]
            public static int IndexOf(string value, string search) => value.IndexOf(search);

            [DisplayName("lastIndexOf")]
            public static int LastIndexOf(string value, string search) => value.LastIndexOf(search);
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void SubstringAndSearchBoundariesMatchCSharp(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<StringSliceSearchContract>(
            context.CreateExecutable(), context.CreateManifest());

        foreach (var (value, start, length) in new[]
        {
            ("", 0, 0),
            ("neo", 0, 3),
            ("neo", 1, 0),
            ("neo", 1, 2),
            ("neo compiler", 5, 7),
            ("aaaa", 1, 2)
        })
        {
            Assert.AreEqual(value.Substring(start, length), contract.Substring(value, start, length),
                $"Substring({value}, {start}, {length}), {optimization}");
        }

        foreach (var (value, start) in new[]
        {
            ("", 0),
            ("neo", 0),
            ("neo", 1),
            ("neo compiler", 5),
            ("aaaa", 4)
        })
        {
            Assert.AreEqual(value.Substring(start), contract.SubstringToEnd(value, start),
                $"SubstringToEnd({value}, {start}), {optimization}");
        }

        Assert.AreEqual("bc", contract.ConstantBoundsCase("abc", 0));
        Assert.AreEqual("", contract.ConstantBoundsCase("abc", 1));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantBoundsCase("abc", 2));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantBoundsCase("abc", 3));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantBoundsCase("abc", 4));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantBoundsCase("abc", 5));

        Assert.AreEqual("bc", contract.ConstantStart("abc", 2));
        Assert.AreEqual("", contract.ConstantStart("abc", 0));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantStart("abc", -1));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantStart("abc", 3));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantNegativeStart("abc", 1));

        Assert.AreEqual("bc", contract.ConstantLength("abc", 1));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantLength("abc", -1));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantLength("abc", 2));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantNegativeLength("abc", 1));

        Assert.AreEqual("", contract.ConstantEmptyLength("abc", 3));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantEmptyLength("abc", -1));
        Assert.ThrowsExactly<TestException>(() => contract.ConstantEmptyLength("abc", 4));

        foreach (var (value, search) in new[]
        {
            ("", ""),
            ("", "a"),
            ("aaaa", "aa"),
            ("aaaa", "aaa"),
            ("neo compiler", "compiler"),
            ("neo compiler", "compiler"),
            ("neo compiler", "x")
        })
        {
            Assert.AreEqual(value.IndexOf(search), contract.IndexOf(value, search),
                $"IndexOf({value}, {search}), {optimization}");
            Assert.AreEqual(value.LastIndexOf(search), contract.LastIndexOf(value, search),
                $"LastIndexOf({value}, {search}), {optimization}");
        }
    }

    public abstract class StringSliceSearchContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("substring")] public abstract string? Substring(string value, int start, int length);
        [DisplayName("substringToEnd")] public abstract string? SubstringToEnd(string value, int start);
        [DisplayName("constantBoundsCase")] public abstract string? ConstantBoundsCase(string value, BigInteger? mode);
        [DisplayName("constantStart")] public abstract string? ConstantStart(string value, BigInteger? length);
        [DisplayName("constantNegativeStart")] public abstract string? ConstantNegativeStart(string value, BigInteger? length);
        [DisplayName("constantLength")] public abstract string? ConstantLength(string value, BigInteger? start);
        [DisplayName("constantNegativeLength")] public abstract string? ConstantNegativeLength(string value, BigInteger? start);
        [DisplayName("constantEmptyLength")] public abstract string? ConstantEmptyLength(string value, BigInteger? start);
        [DisplayName("indexOf")] public abstract BigInteger? IndexOf(string value, string search);
        [DisplayName("lastIndexOf")] public abstract BigInteger? LastIndexOf(string value, string search);
    }
}
