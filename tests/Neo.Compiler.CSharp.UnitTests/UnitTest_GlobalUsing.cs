// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_GlobalUsing.cs file belongs to the neo project and is free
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
using System.IO;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_GlobalUsing
{
    [TestMethod]
    public void GlobalUsing_NamespaceStaticAndAlias_CompileAndRun()
    {
        var source = """
            global using System.Numerics;
            global using static GlobalMathHelpers;
            global using Amount = System.Numerics.BigInteger;

            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public static class GlobalMathHelpers
            {
                public static BigInteger Double(BigInteger value) => value * 2;
            }

            public class Contract : SmartContract
            {
                [DisplayName("Compute")]
                public static Amount Compute(Amount value) => Double(value) + 1;
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<GlobalUsingContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new System.Numerics.BigInteger(43), contract.Compute(21));
    }

    [TestMethod]
    public void GlobalUsing_AcrossMultipleFiles_CompilesAndRuns()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "neo-devpack-global-using-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var globalUsingsPath = Path.Combine(tempDir, "GlobalUsings.cs");
            var contractPath = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(globalUsingsPath, """
                global using Neo.SmartContract.Framework;
                global using Amount = System.Numerics.BigInteger;
                """);

            File.WriteAllText(contractPath, """
                public class Contract : SmartContract
                {
                    [System.ComponentModel.DisplayName("Compute")]
                    public static Amount Compute(Amount value) => value + 7;
                }
                """);

            var engine = new CompilationEngine(TestHelper.CreateDefaultOptions());
            var context = engine.CompileSources(globalUsingsPath, contractPath).Single();
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var testEngine = new TestEngine(true);
            var contract = testEngine.Deploy<GlobalUsingContract>(context.CreateExecutable(), context.CreateManifest());
            Assert.AreEqual(new System.Numerics.BigInteger(12), contract.Compute(5));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    public abstract class GlobalUsingContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract System.Numerics.BigInteger? Compute(System.Numerics.BigInteger? value);
    }
}
