// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ValueTypeMemberDiagnostics.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ValueTypeMemberDiagnostics
{
    [DataRow("return new Point(1, 2).Equals((object)new Point(1, 2));")]
    [DataRow("return new Point(1, 2).GetHashCode() == new Point(1, 2).GetHashCode();")]
    [DataRow("return (1, 2).Equals((object)(1, 2));")]
    [DataRow("return Color.Red.Equals(1);")]
    [TestMethod]
    public void UnsupportedValueTypeMembersReportCompilationError(string expression)
    {
        var source = """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    private struct Point
    {
        public int X;
        public int Y;
        public Point(int x, int y) { X = x; Y = y; }
    }

    private enum Color { Red, Blue }

    public static bool Test()
    {
        EXPRESSION
    }
}
""".Replace("EXPRESSION", expression);

        var context = TestHelper.CompileSingleContract(source);
        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()));
        Assert.IsFalse(context.Success, diagnostics);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.ExternMethod), diagnostics);
        Assert.IsFalse(context.Diagnostics.Any(d => d.Id == DiagnosticId.UnexpectedCompilerError), diagnostics);
    }

    [TestMethod]
    public void UserDefinedStructEqualsStillCompiles()
    {
        var context = TestHelper.CompileSingleContract("""
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    private struct Point
    {
        public int X;
        public Point(int x) { X = x; }
        public bool Equals(Point other) => X == other.X;
    }

    public static bool Test() => new Point(1).Equals(new Point(1));
}
""");

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }
}
