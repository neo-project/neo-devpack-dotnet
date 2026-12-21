// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StaticInitializerOptimization.cs file belongs to the neo project and is free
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

[TestClass]
public class UnitTest_StaticInitializerOptimization
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, 0, false)]
    [DataRow(CompilationOptions.OptimizationType.None, 1, false)]
    [DataRow(CompilationOptions.OptimizationType.Experimental, 0, false)]
    [DataRow(CompilationOptions.OptimizationType.Experimental, 1, false)]
    [DataRow(CompilationOptions.OptimizationType.All, 0, false)]
    [DataRow(CompilationOptions.OptimizationType.All, 1, false)]
    [DataRow(CompilationOptions.OptimizationType.None, 0, true)]
    [DataRow(CompilationOptions.OptimizationType.None, 1, true)]
    [DataRow(CompilationOptions.OptimizationType.Experimental, 0, true)]
    [DataRow(CompilationOptions.OptimizationType.Experimental, 1, true)]
    [DataRow(CompilationOptions.OptimizationType.All, 0, true)]
    [DataRow(CompilationOptions.OptimizationType.All, 1, true)]
    public void ConditionalRewritePreservesStaticInitializer(
        CompilationOptions.OptimizationType optimization, int timeParity, bool computedRewrite)
    {
        string replacement = computedRewrite ? "(int)(Runtime.Time % 2) + 1" : "2";
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;

            public class Contract : SmartContract
            {
                private static int value = 1;

                static Contract()
                {
                    if (Runtime.Time % 2 != 0)
                        value = {{replacement}};
                }

                public static int Get() => value;
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        int currentParity = (int)((ulong)engine.PersistingBlock.Timestamp.TotalMilliseconds % 2);
        if (currentParity != timeParity)
            engine.PersistingBlock.Advance(TimeSpan.FromMilliseconds(1));

        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(timeParity == 0 ? 1 : 2), contract.Get());
    }

    [TestMethod]
    public void UnreferencedSideEffectingStaticInitializersExecuteInBaseToDerivedOrder()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public abstract class BaseContract : SmartContract
            {
                private static readonly int s_baseBoot = Record(10);

                protected static int Record(int step)
                {
                    BigInteger current = (BigInteger)Storage.Get(Storage.CurrentContext, "trace");
                    BigInteger next = current * 100 + step;
                    Storage.Put(Storage.CurrentContext, "trace", next);
                    return (int)next;
                }
            }

            public class Contract : BaseContract
            {
                private static readonly int s_derivedBoot = Record(20);
                private static int BootProperty { get; } = Record(30);

                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "trace");
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // _initialize runs on every call; a single Get() invocation runs base (10), derived (20), and auto-property (30).
        Assert.AreEqual(new BigInteger(102030), contract.Get());
    }

    [TestMethod]
    public void StaticFieldsReferencedOnlyInsideStaticConstructorAreInitializedBeforeBody()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper
            {
                public static readonly int Seed = 40;
            }

            public class Contract : SmartContract
            {
                private static readonly int LocalOffset = 2;

                static Contract()
                {
                    Storage.Put(Storage.CurrentContext, "boot", Helper.Seed + LocalOffset);
                }

                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "boot");
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(42), contract.Get());
    }

    [TestMethod]
    public void StaticFieldsReferencedViaImplicitCtorInstanceInitializerInStaticConstructorAreInitialized()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class SeedProvider
            {
                public static readonly int BaseValue = 37;
            }

            public class Holder
            {
                public int Value = SeedProvider.BaseValue + 5;
            }

            public class Contract : SmartContract
            {
                static Contract()
                {
                    var holder = new Holder();
                    Storage.Put(Storage.CurrentContext, "boot", holder.Value);
                }

                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "boot");
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(42), contract.Get());
    }

    [TestMethod]
    public void MultiContractCompilationIsolatesUnreferencedStaticInitializersPerContract()
    {
        string tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}.cs");
        System.IO.File.WriteAllText(tempFile, """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class ContractClean : SmartContract
            {
                private static readonly int s_pureUnused = 7;

                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
            }

            public class ContractSideEffect : SmartContract
            {
                private static readonly int s_boot = Mark();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }

                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
            }
            """);

        try
        {
            var references = TestHelper.CompilerReferences.Value;
            var contexts = new CompilationEngine(TestHelper.CreateDefaultOptions())
                .Compile([tempFile], references.All, references.Framework);
            Assert.AreEqual(2, contexts.Count);

            var cleanContext = System.Linq.Enumerable.Single(contexts, c => c.ContractName == "ContractClean");
            var sideEffectContext = System.Linq.Enumerable.Single(contexts, c => c.ContractName == "ContractSideEffect");
            Assert.IsTrue(cleanContext.Success, string.Join(Environment.NewLine, cleanContext.Diagnostics));
            Assert.IsTrue(sideEffectContext.Success, string.Join(Environment.NewLine, sideEffectContext.Diagnostics));

            var (cleanNef, cleanManifest, _) = cleanContext.CreateResults();
            Assert.IsFalse(System.Linq.Enumerable.Any(cleanManifest.Abi.Methods, m => m.Name == "_initialize"),
                "Pure unreferenced constant static fields and sibling contract initializers must not emit _initialize.");

            var cleanEngine = new TestEngine(true);
            var cleanContract = cleanEngine.Deploy<StaticInitializerContract>(cleanNef, cleanManifest);
            Assert.AreEqual(BigInteger.Zero, cleanContract.Get());

            var (sideNef, sideManifest, _) = sideEffectContext.CreateResults();
            var sideEngine = new TestEngine(true);
            var sideContract = sideEngine.Deploy<StaticInitializerContract>(sideNef, sideManifest);
            Assert.AreEqual(new BigInteger(99), sideContract.Get());
        }
        finally
        {
            if (System.IO.File.Exists(tempFile))
                System.IO.File.Delete(tempFile);
        }
    }

    [TestMethod]
    public void ReadingPropertyDoesNotTriggerSetterOnlyTypeStaticInitializer()
    {
        var readContext = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class SetterOnlyHelper
            {
                private static readonly int s_boot = Mark();
                public static int Value => 7;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public static class Holder
            {
                private static int s_value = 5;
                public static int Prop
                {
                    get => s_value;
                    set => s_value = value + SetterOnlyHelper.Value;
                }
            }

            public class Contract : SmartContract
            {
                public static BigInteger Get()
                {
                    _ = Holder.Prop;
                    return (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """);
        Assert.IsTrue(readContext.Success, string.Join(Environment.NewLine, readContext.Diagnostics));
        var (readNef, readManifest, _) = readContext.CreateResults();
        var readEngine = new TestEngine(true);
        var readContract = readEngine.Deploy<StaticInitializerContract>(readNef, readManifest);
        Assert.AreEqual(BigInteger.Zero, readContract.Get());

        var writeContext = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class SetterOnlyHelper
            {
                private static readonly int s_boot = Mark();
                public static int Value => 7;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public static class Holder
            {
                private static int s_value = 5;
                public static int Prop
                {
                    get => s_value;
                    set => s_value = value + SetterOnlyHelper.Value;
                }
            }

            public class Contract : SmartContract
            {
                public static BigInteger Get()
                {
                    Holder.Prop = 1;
                    return (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """);
        Assert.IsTrue(writeContext.Success, string.Join(Environment.NewLine, writeContext.Diagnostics));
        var (writeNef, writeManifest, _) = writeContext.CreateResults();
        var writeEngine = new TestEngine(true);
        var writeContract = writeEngine.Deploy<StaticInitializerContract>(writeNef, writeManifest);
        Assert.AreEqual(new BigInteger(99), writeContract.Get());
    }

    [TestMethod]
    public void UnreachablePrivateMethodDoesNotTriggerHelperStaticInitializer()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper
            {
                private static readonly int s_boot = Mark();
                public static int Ping() => 42;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                private static int Unused() => Helper.Ping();
                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(BigInteger.Zero, contract.Get());
    }

    [TestMethod]
    public void TypeFirstInstantiatedInStaticConstructorRunsItsStaticInitializer()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class Holder
            {
                private static readonly int s_boot = Mark();
                public int Value = 42;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                static Contract()
                {
                    var holder = new Holder();
                    Storage.Put(Storage.CurrentContext, "value", holder.Value);
                }

                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(99), contract.Get());
    }

    public abstract class StaticInitializerContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")]
        public abstract BigInteger? Get();
    }
}
