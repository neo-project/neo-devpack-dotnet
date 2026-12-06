// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_MethodNameConflict.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_MethodNameConflict
{
    [TestMethod]
    public void SameClassOverloadsWithSameArityFailWithNC3003WithoutAnalyzers()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class ConflictContract : SmartContract
            {
                public static int Foo(int x) => x;
                public static string Foo(string s) => s;
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.RunAnalyzers = false;
        var context = TestHelper.CompileSingleContract(source, options);

        Assert.IsFalse(context.Success, "Same-class public overloads with identical name and arity must fail compilation.");
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == "NC3003"),
            string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));
    }

    [TestMethod]
    public void HelperClassOverloadsAndDerivedNewHidingCompileCleanly()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public static class HelperOverloads
            {
                public static int Format(int x) => x + 1;
                public static int Format(string s) => s.Length;
            }

            public abstract class BaseContract : SmartContract
            {
                public static int Read() => 1;
                public static int read() => 2;
            }

            public class DerivedContract : BaseContract
            {
                [DisplayName("other")]
                public new static int Read() => HelperOverloads.Format(10) + HelperOverloads.Format("abc");
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.RunAnalyzers = false;
        var context = TestHelper.CompileSingleContract(source, options);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));
        var manifest = context.CreateManifest();
        var exportedNames = manifest.Abi.Methods.Select(m => m.Name).OrderBy(n => n).ToArray();
        CollectionAssert.AreEqual(new[] { "other", "read" }, exportedNames);

        var engine = new TestEngine(true);
        var contract = engine.Deploy<DerivedContractProxy>(context.CreateExecutable(), manifest);
        Assert.AreEqual(14, contract.Other());
        Assert.AreEqual(2, contract.Read());
    }

    public abstract class DerivedContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("other")]
        public abstract int? Other();

        [DisplayName("read")]
        public abstract int? Read();
    }
}
