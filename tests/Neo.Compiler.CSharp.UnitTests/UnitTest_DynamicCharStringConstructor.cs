// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_DynamicCharStringConstructor.cs file belongs to the neo project and is free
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
public class UnitTest_DynamicCharStringConstructor
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.ComponentModel;
        using System.Text;

        public class Contract : SmartContract
        {
            [DisplayName("repeat")]
            public static string Repeat(int value) => new string((char)value, 2);

            [DisplayName("toString")]
            public static string ToString(int value) => ((char)value).ToString();

            [DisplayName("append")]
            public static string Append(int value) => new StringBuilder("neo-").Append((char)value).ToString();

            [DisplayName("constantRepeat")]
            public static string ConstantRepeat() => new string('\ud800', 2);

            [DisplayName("constantToString")]
            public static string ConstantToString() => '\ud800'.ToString();

            [DisplayName("constantAppend")]
            public static string ConstantAppend() => new StringBuilder("neo-").Append('\udfff').ToString();

            [DisplayName("pair")]
            public static string Pair(int high, int low) => ((char)high).ToString() + ((char)low).ToString();
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void DynamicCharConstructorEncodesUtf8(CompilationOptions.OptimizationType optimization, bool useNeoIr)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.UseNeoIr = useNeoIr;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var engine = new TestEngine(true);
        var contract = engine.Deploy<DynamicCharStringContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual("AA", contract.Repeat('A'), optimization.ToString());
        Assert.AreEqual("éé", contract.Repeat('é'), optimization.ToString());
        Assert.AreEqual("ΩΩ", contract.Repeat('Ω'), optimization.ToString());
        Assert.AreEqual("中中", contract.Repeat('中'), optimization.ToString());
        Assert.AreEqual("\0\0", contract.Repeat('\0'), optimization.ToString());
        Assert.AreEqual("é", contract.ToString('é'), optimization.ToString());
        Assert.AreEqual("Ω", contract.ToString('Ω'), optimization.ToString());
        Assert.AreEqual("中", contract.ToString('中'), optimization.ToString());
        Assert.AreEqual("neo-é", contract.Append('é'), optimization.ToString());
        Assert.AreEqual("neo-Ω", contract.Append('Ω'), optimization.ToString());
        Assert.AreEqual("neo-中", contract.Append('中'), optimization.ToString());
        Assert.AreEqual("\u007f", contract.ToString('\u007f'), optimization.ToString());
        Assert.AreEqual("\u0080", contract.ToString('\u0080'), optimization.ToString());
        Assert.AreEqual("\u07ff", contract.ToString('\u07ff'), optimization.ToString());
        Assert.AreEqual("\u0800", contract.ToString('\u0800'), optimization.ToString());
        Assert.AreEqual("\ud7ff", contract.ToString('\ud7ff'), optimization.ToString());
        Assert.AreEqual("\ue000", contract.ToString('\ue000'), optimization.ToString());
        Assert.AreEqual("\uffff", contract.ToString('\uffff'), optimization.ToString());
        Assert.AreEqual("\ufffd", contract.ToString('\ud800'), optimization.ToString());
        Assert.AreEqual("\ufffd", contract.ToString('\udfff'), optimization.ToString());
        Assert.AreEqual("\ufffd\ufffd", contract.Repeat('\ud800'), optimization.ToString());
        Assert.AreEqual("neo-\ufffd", contract.Append('\udfff'), optimization.ToString());
        Assert.AreEqual("\ufffd\ufffd", contract.ConstantRepeat(), optimization.ToString());
        Assert.AreEqual("\ufffd", contract.ConstantToString(), optimization.ToString());
        Assert.AreEqual("neo-\ufffd", contract.ConstantAppend(), optimization.ToString());
        Assert.AreEqual("\ufffd\ufffd", contract.Pair('\ud83d', '\ude00'), optimization.ToString());

        if (optimization == CompilationOptions.OptimizationType.All)
        {
            // Regression guard for the UTF-8 encoder: multi-byte characters are encoded with
            // arithmetic and CONVERT only, and the replacement path skips its CONVERT.
            contract.ToString('A');
            Assert.AreEqual(271_203, engine.FeeConsumed.Value, "ascii");
            contract.ToString('\u0080');
            Assert.AreEqual(useNeoIr ? 272_151 : 272_183, engine.FeeConsumed.Value, "2 bytes");
            contract.ToString('\u0800');
            Assert.AreEqual(useNeoIr ? 273_294 : 273_326, engine.FeeConsumed.Value, "3 bytes");
            contract.ToString('\0');
            Assert.AreEqual(useNeoIr ? 271_230 : 271_261, engine.FeeConsumed.Value, "NUL");
            contract.ToString('\ud800');
            Assert.AreEqual(useNeoIr ? 271_579 : 271_611, engine.FeeConsumed.Value, "surrogate");
        }
    }

    public abstract class DynamicCharStringContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("repeat")]
        public abstract string? Repeat(BigInteger value);

        [DisplayName("toString")]
        public abstract string? ToString(BigInteger value);

        [DisplayName("append")]
        public abstract string? Append(BigInteger value);

        [DisplayName("constantRepeat")]
        public abstract string? ConstantRepeat();

        [DisplayName("constantToString")]
        public abstract string? ConstantToString();

        [DisplayName("constantAppend")]
        public abstract string? ConstantAppend();

        [DisplayName("pair")]
        public abstract string? Pair(BigInteger high, BigInteger low);
    }
}
