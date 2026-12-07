// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_EnumGetHashCode.cs file belongs to the neo project and is free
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
public class UnitTest_EnumGetHashCode
{
    public enum Color { Red, Green, Blue = -5 }
    public enum Tiny : sbyte { Min = sbyte.MinValue, Max = sbyte.MaxValue }
    public enum Short : short { Min = short.MinValue, Max = short.MaxValue }
    public enum Wide : uint { Zero = 0, Top = uint.MaxValue }
    public enum Long : long { Min = long.MinValue, Max = long.MaxValue }
    public enum ULong : ulong { Max = ulong.MaxValue }

    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void EnumGetHashCodeMatchesDotNet(CompilationOptions.OptimizationType optimization)
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                public enum Color { Red, Green, Blue = -5 }
                public enum Tiny : sbyte { Min = sbyte.MinValue, Max = sbyte.MaxValue }
                public enum Short : short { Min = short.MinValue, Max = short.MaxValue }
                public enum Wide : uint { Zero = 0, Top = uint.MaxValue }
                public enum Long : long { Min = long.MinValue, Max = long.MaxValue }
                public enum ULong : ulong { Max = ulong.MaxValue }

                [DisplayName("color")]
                public static int HashColor(Color value) => value.GetHashCode();

                [DisplayName("tiny")]
                public static int HashTiny(Tiny value) => value.GetHashCode();

                [DisplayName("short")]
                public static int HashShort(Short value) => value.GetHashCode();

                [DisplayName("wide")]
                public static int HashWide(Wide value) => value.GetHashCode();

                [DisplayName("long")]
                public static int HashLong(Long value) => value.GetHashCode();

                [DisplayName("ulong")]
                public static int HashULong(ULong value) => value.GetHashCode();

                [DisplayName("constant")]
                public static bool Constant() =>
                    Color.Green.GetHashCode() == Color.Green.GetHashCode()
                    && Color.Red.GetHashCode() != Color.Green.GetHashCode();
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<EnumGetHashCodeContract>(context.CreateExecutable(), context.CreateManifest());

        foreach (var value in new[] { Color.Red, Color.Green, Color.Blue })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Color((int)value)!);
        foreach (var value in new[] { Tiny.Min, Tiny.Max, (Tiny)(-1) })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Tiny((sbyte)value)!);
        foreach (var value in new[] { Short.Min, Short.Max, (Short)(-1) })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Short((short)value)!);
        foreach (var value in new[] { Wide.Zero, Wide.Top, (Wide)int.MaxValue, (Wide)((uint)int.MaxValue + 1) })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Wide((uint)value)!);
        foreach (var value in new[] { Long.Min, Long.Max, (Long)(-1), (Long)0x1_0000_0001, (Long)(-0x1_0000_0000) })
            Assert.AreEqual(value.GetHashCode(), (int)contract.Long((long)value)!);
        foreach (var value in new[] { ULong.Max, (ULong)0, (ULong)0x8000_0000_0000_0000, (ULong)0x1234_5678_9abc_def0 })
            Assert.AreEqual(value.GetHashCode(), (int)contract.ULong((ulong)value)!);
        Assert.IsTrue(contract.Constant());
    }

    [DataRow("return ((System.Enum)Color.Red).GetHashCode() == 0;")]
    [DataRow("Color? c = Color.Red; return c.GetHashCode() == 0;")]
    [TestMethod]
    public void EnumGetHashCodeOnOtherReceiversReportsCompilationError(string expression)
    {
        var source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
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

    public abstract class EnumGetHashCodeContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("color")]
        public abstract BigInteger? Color(BigInteger? value);

        [DisplayName("tiny")]
        public abstract BigInteger? Tiny(BigInteger? value);

        [DisplayName("short")]
        public abstract BigInteger? Short(BigInteger? value);

        [DisplayName("wide")]
        public abstract BigInteger? Wide(BigInteger? value);

        [DisplayName("long")]
        public abstract BigInteger? Long(BigInteger? value);

        [DisplayName("ulong")]
        public abstract BigInteger? ULong(BigInteger? value);

        [DisplayName("constant")]
        public abstract bool? Constant();
    }
}
