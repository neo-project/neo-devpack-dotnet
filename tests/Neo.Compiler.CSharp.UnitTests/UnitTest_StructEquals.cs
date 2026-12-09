// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StructEquals.cs file belongs to the neo project and is free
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
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StructEquals
{
    [TestMethod]
    public void StructEqualsMatchesDotNet()
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;
            using System.Numerics;

            public class Contract : SmartContract
            {
                public enum Color { Red, Green, Blue }

                public struct Point
                {
                    public int X;
                    public int Y;
                    public Point(int x, int y) { X = x; Y = y; }
                }

                public struct Record
                {
                    public string? Name { get; set; }
                    public bool Flag;
                    public BigInteger Value;
                    public Color Color;
                }

                public struct Line
                {
                    public Point From;
                    public Point To;
                    public string Label;
                }

                [DisplayName("points")]
                public static bool Points(int a, int b, int c, int d) => new Point(a, b).Equals(new Point(c, d));

                [DisplayName("record")]
                public static bool RecordEquals(string? s, bool f, BigInteger n, int color, string? t, bool g, BigInteger m)
                {
                    var left = new Record { Name = s, Flag = f, Value = n, Color = (Color)color };
                    var right = new Record { Name = t, Flag = g, Value = m, Color = Color.Blue };
                    return left.Equals(right);
                }

                [DisplayName("nested")]
                public static bool Nested(int a, int b, string label)
                {
                    var left = new Line { From = new Point(1, 2), To = new Point(3, a), Label = "x" };
                    var right = new Line { From = new Point(1, 2), To = new Point(3, b), Label = label };
                    return left.Equals(right);
                }

                [DisplayName("defaults")]
                public static bool Defaults(int x) => default(Point).Equals(new Point(x, 0));

                [DisplayName("nestedDefault")]
                public static bool NestedDefault(int x)
                {
                    var right = new Line();
                    right.To.Y = x;
                    return default(Line).Equals(right);
                }

                [DisplayName("copy")]
                public static bool Copy(int x)
                {
                    var a = new Point(1, 2);
                    var b = a;
                    b.X = x;
                    return a.Equals(b);
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<StructEqualsContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.IsTrue(contract.Points(1, 2, 1, 2));
        Assert.IsFalse(contract.Points(1, 2, 1, 3));
        Assert.IsFalse(contract.Points(1, 2, 2, 1));
        Assert.IsTrue(contract.Record("a", true, 5, 2, "a", true, 5));
        Assert.IsFalse(contract.Record("a", true, 5, 2, "b", true, 5));
        Assert.IsFalse(contract.Record("a", true, 5, 2, "a", false, 5));
        Assert.IsFalse(contract.Record("a", true, 5, 2, "a", true, 6));
        Assert.IsFalse(contract.Record("a", true, 5, 1, "a", true, 5));
        Assert.IsTrue(contract.Record(null, false, 0, 2, null, false, 0));
        Assert.IsFalse(contract.Record(null, false, 0, 2, "a", false, 0));
        Assert.IsFalse(contract.Record("a", false, 0, 2, null, false, 0));
        Assert.IsTrue(contract.Nested(4, 4, "x"));
        Assert.IsFalse(contract.Nested(4, 5, "x"));
        Assert.IsFalse(contract.Nested(4, 4, "y"));
        Assert.IsTrue(contract.Defaults(0));
        Assert.IsFalse(contract.Defaults(1));
        Assert.IsTrue(contract.NestedDefault(0));
        Assert.IsFalse(contract.NestedDefault(1));
        Assert.IsTrue(contract.Copy(1));
        Assert.IsFalse(contract.Copy(2));
    }

    [TestMethod]
    public void StructEqualsReadsBoolFieldsAsTheContractDoes()
    {
        // A struct received from a caller can carry Integer 0/1 in a bool field. The contract reads
        // that field as false/true (JMPIF, BOOLAND), so Equals has to compare it the same way.
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                public struct Flagged
                {
                    public bool Flag;
                    public int N;
                }

                [DisplayName("equalsFlag")]
                public static bool EqualsFlag(Flagged value, bool flag) => value.Equals(new Flagged { Flag = flag, N = 1 });

                [DisplayName("equalsCopy")]
                public static bool EqualsCopy(Flagged value) => value.Equals(new Flagged { Flag = value.Flag ? true : false, N = value.N });
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<FlaggedContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.IsTrue(contract.EqualsFlag([true, BigInteger.One], true));
        Assert.IsFalse(contract.EqualsFlag([false, BigInteger.One], true));
        Assert.IsTrue(contract.EqualsFlag([BigInteger.One, BigInteger.One], true));
        Assert.IsFalse(contract.EqualsFlag([BigInteger.One, BigInteger.One], false));
        Assert.IsTrue(contract.EqualsFlag([BigInteger.Zero, BigInteger.One], false));
        Assert.IsFalse(contract.EqualsFlag([BigInteger.Zero, BigInteger.One], true));
        Assert.IsTrue(contract.EqualsCopy([BigInteger.One, new BigInteger(7)]));
        Assert.IsTrue(contract.EqualsCopy([BigInteger.Zero, new BigInteger(7)]));
        Assert.IsTrue(contract.EqualsCopy([true, new BigInteger(7)]));
    }

    [DataRow("var p = new Point(); return p.Equals((object)p);")]
    [DataRow("var p = new Point(); object o = p; return p.Equals(o);")]
    [DataRow("var p = new Point(); Point? q = p; return p.Equals(q);")]
    [DataRow("var p = new Point(); return p.GetHashCode() == 0;")]
    [DataRow("var w = new WithNullable(); return w.Equals(w);")]
    [DataRow("var w = new WithObject(); return w.Equals(w);")]
    [DataRow("var w = new WithClass(); return w.Equals(w);")]
    [DataRow("var w = new WithTuple(); return w.Equals(w);")]
    [DataRow("var w = new WithOverride(); return w.Equals(w);")]
    [DataRow("var w = new WithDeepOverride(); return w.Equals(w);")]
    [DataRow("var w = new WithNamedBigInteger(); return w.Equals(w);")]
    [TestMethod]
    public void StructEqualsWithUnsupportedFieldsReportsCompilationError(string statements)
    {
        var source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private struct Point { public int X; }
                private struct WithNullable { public int? X; }
                private struct WithObject { public object X; }
                private class Box { public int X; }
                private struct WithClass { public Box X; }
                private struct WithTuple { public (int, int) X; }
                private struct Parity
                {
                    public int X;
                    public override bool Equals(object? obj) => obj is Parity other && X % 2 == other.X % 2;
                    public override int GetHashCode() => X % 2;
                }
                private struct WithOverride { public Parity X; }
                private struct WithDeepOverride { public WithOverride X; }
                private class BigInteger { public int X; }
                private struct WithNamedBigInteger { public BigInteger X; }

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

    public abstract class FlaggedContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("equalsFlag")]
        public abstract bool? EqualsFlag(IList<object>? value, bool? flag);

        [DisplayName("equalsCopy")]
        public abstract bool? EqualsCopy(IList<object>? value);
    }

    public abstract class StructEqualsContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("points")]
        public abstract bool? Points(BigInteger? a, BigInteger? b, BigInteger? c, BigInteger? d);

        [DisplayName("record")]
        public abstract bool? Record(string? s, bool? f, BigInteger? n, BigInteger? color, string? t, bool? g, BigInteger? m);

        [DisplayName("nested")]
        public abstract bool? Nested(BigInteger? a, BigInteger? b, string? label);

        [DisplayName("defaults")]
        public abstract bool? Defaults(BigInteger? x);

        [DisplayName("nestedDefault")]
        public abstract bool? NestedDefault(BigInteger? x);

        [DisplayName("copy")]
        public abstract bool? Copy(BigInteger? x);
    }
}
