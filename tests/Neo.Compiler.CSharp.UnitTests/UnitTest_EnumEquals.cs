// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_EnumEquals.cs file belongs to the neo project and is free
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
public class UnitTest_EnumEquals
{
    [TestMethod]
    public void EnumEqualsMatchesDotNet()
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                public enum Color { Red, Green, Blue }
                public enum Small : byte { Low = 1, High = 200 }

                [DisplayName("same")]
                public static bool Same(Color a, Color b) => a.Equals(b);

                [DisplayName("constant")]
                public static bool Constant() => Color.Red.Equals(Color.Red) && !Color.Red.Equals(Color.Blue);

                [DisplayName("nullable")]
                public static bool Nullable(Color a, bool isNull)
                {
                    Color? b = isNull ? null : Color.Green;
                    return a.Equals(b);
                }

                [DisplayName("withNull")]
                public static bool WithNull(Color a) => a.Equals(null);

                [DisplayName("element")]
                public static bool Element(Small[] values, Small b) => values[0].Equals(b);
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<EnumEqualsContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.IsTrue(contract.Same(1, 1));
        Assert.IsFalse(contract.Same(1, 2));
        Assert.IsTrue(contract.Constant());
        Assert.IsTrue(contract.Nullable(1, false));
        Assert.IsFalse(contract.Nullable(2, false));
        Assert.IsFalse(contract.Nullable(1, true));
        Assert.IsFalse(contract.WithNull(0));
        Assert.IsTrue(contract.Element([new BigInteger(200)], 200));
        Assert.IsFalse(contract.Element([new BigInteger(200)], 1));
    }

    [DataRow("return Color.Red.Equals(0);")]
    [DataRow("return Color.Red.Equals((object)Color.Red);")]
    [DataRow("return Color.Red.Equals(Shade.Dark);")]
    [DataRow("return Color.Red.GetHashCode() == 0;")]
    [TestMethod]
    public void EnumEqualsWithOtherArgumentTypesReportsCompilationError(string expression)
    {
        var source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private enum Color { Red, Blue }
                private enum Shade { Dark }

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

    public abstract class EnumEqualsContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("same")]
        public abstract bool? Same(BigInteger? a, BigInteger? b);

        [DisplayName("constant")]
        public abstract bool? Constant();

        [DisplayName("nullable")]
        public abstract bool? Nullable(BigInteger? a, bool? isNull);

        [DisplayName("withNull")]
        public abstract bool? WithNull(BigInteger? a);

        [DisplayName("element")]
        public abstract bool? Element(IList<object>? values, BigInteger? b);
    }
}
