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

    private const string AbortInCalledMethod = """
        using Neo.SmartContract.Framework;

        public class Cases : SmartContract
        {
            public static int Run(int i)
            {
                return Read(i) + 100;
            }

            private static int Read(int i)
            {
                int[] a = new int[] { 1, 2 };
                int v = 0;
                try { v = a[i]; ExecutionEngine.Abort(); }
                catch { v = 7; }
                return v;
            }
        }
        """;

    private const string AbortInCalledMethodInsideTry = """
        using Neo.SmartContract.Framework;

        public class Cases : SmartContract
        {
            public static int Run(int i)
            {
                int r = 0;
                try { r = Read(i); }
                finally { r += 100; }
                return r;
            }

            private static int Read(int i)
            {
                try { Fail(i); }
                catch { return 7; }
                return 8;
            }

            private static void Fail(int i)
            {
                int[] a = new int[] { 1, 2 };
                int v = a[i];
                ExecutionEngine.Abort();
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void CatchInFinallyPreservesPendingException(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Cases : SmartContract
            {
                public static int Run(int i)
                {
                    int result = 2;
                    try
                    {
                        try
                        {
                            if (i != 0) throw new Exception();
                        }
                        finally
                        {
                            try { throw new Exception(); }
                            catch { result++; }
                        }
                    }
                    catch { result += 123; }
                    return result;
                }
            }
            """;

        var contract = Deploy(source, optimization);
        Assert.AreEqual(new BigInteger(3), contract.Run(0));
        Assert.AreEqual(new BigInteger(126), contract.Run(1));
    }

    [TestMethod]
    [DataRow(AbortInCalledMethod, CompilationOptions.OptimizationType.None)]
    [DataRow(AbortInCalledMethod, CompilationOptions.OptimizationType.All)]
    [DataRow(AbortInCalledMethodInsideTry, CompilationOptions.OptimizationType.None)]
    [DataRow(AbortInCalledMethodInsideTry, CompilationOptions.OptimizationType.All)]
    public void CallerContinuesAfterCalledMethodCatchesFault(string source, CompilationOptions.OptimizationType optimization)
    {
        Assert.AreEqual(new BigInteger(107), Deploy(source, optimization).Run(5));
    }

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

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void FaultInEndlessLoopReachesCatchWithVerification(CompilationOptions.OptimizationType optimization, bool useNeoIr)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.UseNeoIr = useNeoIr;
        options.VerifyIr = true;
        Assert.AreEqual(new BigInteger(7), Deploy(EndlessLoop, options).Run(1));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void LoopCanReturnToItsOwnFinallyEntry(CompilationOptions.OptimizationType optimization, bool useNeoIr)
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class Cases : SmartContract
            {
                public static int Run(int i)
                {
                    int v = 5;
                    try { v = 0; }
                    finally { while (i > 0) { v++; i--; } }
                    return v;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.UseNeoIr = useNeoIr;
        options.VerifyIr = true;
        var contract = Deploy(source, options);
        Assert.AreEqual(BigInteger.Zero, contract.Run(0));
        Assert.AreEqual(new BigInteger(2), contract.Run(2));
    }

    private static CasesContract Deploy(string source, CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        return Deploy(source, options);
    }

    private static CasesContract Deploy(string source, CompilationOptions options)
    {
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
