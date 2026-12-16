// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ByteArrayStringEvaluation.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ByteArrayStringEvaluation
{
    [TestMethod]
    public void ByteArrayOperandsAreEvaluatedBeforeStringConversion()
    {
        var context = TestHelper.CompileSingleContract("""
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    private static byte[] Check(bool allowed)
    {
        ExecutionEngine.Assert(allowed);
        return new byte[] { 7 };
    }

    public static string Concat(bool allowed) => "x" + Check(allowed);
    public static string Interpolate(bool allowed) => $"{Check(allowed)}";

    public static string AddAssign(bool allowed)
    {
        string value = "x";
        value += Check(allowed);
        return value;
    }
}
""");

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ByteArrayStringContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual("xSystem.Byte[]", contract.Concat(true));
        Assert.AreEqual("System.Byte[]", contract.Interpolate(true));
        Assert.AreEqual("xSystem.Byte[]", contract.AddAssign(true));

        Assert.ThrowsExactly<TestException>(() => contract.Concat(false));
        Assert.ThrowsExactly<TestException>(() => contract.Interpolate(false));
        Assert.ThrowsExactly<TestException>(() => contract.AddAssign(false));
    }

    public abstract class ByteArrayStringContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("concat")]
        public abstract string? Concat(bool? allowed);

        [DisplayName("interpolate")]
        public abstract string? Interpolate(bool? allowed);

        [DisplayName("addAssign")]
        public abstract string? AddAssign(bool? allowed);
    }
}
