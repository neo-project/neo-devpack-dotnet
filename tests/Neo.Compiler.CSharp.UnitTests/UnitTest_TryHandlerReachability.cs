// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_TryHandlerReachability.cs file belongs to the neo project and is free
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
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

/// <summary>
/// The optimizer must keep the handlers of a try block that never leaves normally.
/// </summary>
[TestClass]
public class UnitTest_TryHandlerReachability
{
    private const string AbortInInnerTry = """
        using Neo.SmartContract.Framework;

        public class Cases : SmartContract
        {
            public static int Run(int i)
            {
                int[] a = new int[] { 1, 2 };
                int v = 0;
                try
                {
                    try { v = a[i]; ExecutionEngine.Abort(); }
                    finally { v = 3; }
                }
                catch { return 7; }
                return 8;
            }
        }
        """;

    private const string AbortInInnerCatch = """
        using System;
        using Neo.SmartContract.Framework;

        public class Cases : SmartContract
        {
            public static int Run(int i)
            {
                int[] a = new int[] { 1, 2 };
                int v = 0;
                try
                {
                    try { throw new Exception(); }
                    catch { v = a[i]; ExecutionEngine.Abort(); }
                }
                catch { return 7; }
                return 8;
            }
        }
        """;

    private const string EndlessLoop = """
        using Neo.SmartContract.Framework;

        public class Cases : SmartContract
        {
            public static int Run(int i)
            {
                int[] a = new int[] { 1, 2 };
                int v = 0;
                try
                {
                    while (true) { v = a[i]; i = 5; }
                }
                catch { return 7; }
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void FaultBeforeAbortInInnerTryReachesOuterCatch(CompilationOptions.OptimizationType optimization)
    {
        Assert.AreEqual(new BigInteger(7), Deploy(AbortInInnerTry, optimization).Run(5));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void FaultBeforeAbortInInnerCatchReachesOuterCatch(CompilationOptions.OptimizationType optimization)
    {
        Assert.AreEqual(new BigInteger(7), Deploy(AbortInInnerCatch, optimization).Run(5));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void FaultInEndlessLoopReachesCatch(CompilationOptions.OptimizationType optimization)
    {
        Assert.AreEqual(new BigInteger(7), Deploy(EndlessLoop, optimization).Run(1));
    }

    private static CasesContract Deploy(string source, CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        return engine.Deploy<CasesContract>(nef, manifest);
    }

    public abstract class CasesContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run(BigInteger? i);
    }
}
