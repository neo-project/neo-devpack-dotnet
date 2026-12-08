// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_TupleEquals.cs file belongs to the neo project and is free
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
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_TupleEquals
{
    [TestMethod]
    public void TupleEqualsMatchesDotNet()
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;
            using System.Numerics;

            public class Contract : SmartContract
            {
                public enum Color { Red, Green, Blue }

                [DisplayName("ints")]
                public static bool Ints(int a, int b, int c, int d) => (a, b).Equals((c, d));

                [DisplayName("mixed")]
                public static bool Mixed(string s, bool f, BigInteger n, string t, bool g, BigInteger m)
                {
                    (string Name, bool Flag, BigInteger Value) left = (s, f, n);
                    (string, bool, BigInteger) right = (t, g, m);
                    return left.Equals(right);
                }

                [DisplayName("nullString")]
                public static bool NullString(bool leftNull, bool rightNull)
                {
                    (string?, int) left = (leftNull ? null : "a", 1);
                    (string?, int) right = (rightNull ? null : "a", 1);
                    return left.Equals(right);
                }

                [DisplayName("nested")]
                public static bool Nested(int a, int b) => ((a, Color.Green), "x").Equals(((b, Color.Green), "x"));

                [DisplayName("widened")]
                public static bool Widened(long a) => (a, 2L).Equals((1, 2));

                [DisplayName("eight")]
                public static bool Eight(int last) => (1, 2, 3, 4, 5, 6, 7, 8).Equals((1, 2, 3, 4, 5, 6, 7, last));
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<TupleEqualsContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.IsTrue(contract.Ints(1, 2, 1, 2));
        Assert.IsFalse(contract.Ints(1, 2, 1, 3));
        Assert.IsFalse(contract.Ints(1, 2, 2, 1));
        Assert.IsTrue(contract.Mixed("a", true, 5, "a", true, 5));
        Assert.IsFalse(contract.Mixed("a", true, 5, "b", true, 5));
        Assert.IsFalse(contract.Mixed("a", true, 5, "a", false, 5));
        Assert.IsFalse(contract.Mixed("a", true, 5, "a", true, 6));
        Assert.IsTrue(contract.NullString(true, true));
        Assert.IsFalse(contract.NullString(true, false));
        Assert.IsFalse(contract.NullString(false, true));
        Assert.IsTrue(contract.NullString(false, false));
        Assert.IsTrue(contract.Nested(7, 7));
        Assert.IsFalse(contract.Nested(7, 8));
        Assert.IsTrue(contract.Widened(1));
        Assert.IsFalse(contract.Widened(3));
        Assert.IsTrue(contract.Eight(8));
        Assert.IsFalse(contract.Eight(9));
    }

    [DataRow("return (1, 2).Equals((object)(1, 2));")]
    [DataRow("return (1, 2).GetHashCode() == 0;")]
    [DataRow("int? x = 1; return (x, 2).Equals((x, 2));")]
    [DataRow("var p = new Point(); return (p, 1).Equals((p, 1));")]
    [DataRow("var o = new object(); return (o, 1).Equals((o, 1));")]
    [DataRow("var b = new BigInteger(); return (b, 1).Equals((b, 1));")]
    [TestMethod]
    public void TupleEqualsWithUnsupportedElementsReportsCompilationError(string statements)
    {
        var source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private struct Point { public int X; }

                private struct BigInteger { public int X; }

                public static bool Test()
                {
                    STATEMENTS
                }
            }
            """.Replace("STATEMENTS", statements);

        var context = TestHelper.CompileSingleContract(source);
        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()));
        Assert.IsFalse(context.Success, diagnostics);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.ExternMethod), diagnostics);
        Assert.IsFalse(context.Diagnostics.Any(d => d.Id == DiagnosticId.UnexpectedCompilerError), diagnostics);
    }

    [TestMethod]
    public void TupleEqualsWithSourceDefinedSystemNumericsBigIntegerReportsCompilationError()
    {
        var source = """
            using Neo.SmartContract.Framework;

            namespace System.Numerics
            {
                public struct BigInteger { public int X; }
            }

            public class Contract : SmartContract
            {
                public static bool Test()
                {
                    System.Numerics.BigInteger b = default;
                    return (b, 1).Equals((b, 1));
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()));
        Assert.IsFalse(context.Success, diagnostics);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.ExternMethod), diagnostics);
        Assert.IsFalse(context.Diagnostics.Any(d => d.Id == DiagnosticId.UnexpectedCompilerError), diagnostics);
    }

    public abstract class TupleEqualsContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("ints")]
        public abstract bool? Ints(BigInteger? a, BigInteger? b, BigInteger? c, BigInteger? d);

        [DisplayName("mixed")]
        public abstract bool? Mixed(string? s, bool? f, BigInteger? n, string? t, bool? g, BigInteger? m);

        [DisplayName("nullString")]
        public abstract bool? NullString(bool? leftNull, bool? rightNull);

        [DisplayName("nested")]
        public abstract bool? Nested(BigInteger? a, BigInteger? b);

        [DisplayName("widened")]
        public abstract bool? Widened(BigInteger? a);

        [DisplayName("eight")]
        public abstract bool? Eight(BigInteger? last);
    }
}
