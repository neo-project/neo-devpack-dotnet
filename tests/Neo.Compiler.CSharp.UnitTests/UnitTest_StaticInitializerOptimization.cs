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
using System.Linq;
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

    [TestMethod]
    public void VirtualPropertyAndStaticCtorPolymorphismInit()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class Seed
            {
                public static readonly int Bonus = 40;
            }

            public class SetterDep
            {
                public static readonly int Boot = InitSetterDep();
                private static int InitSetterDep()
                {
                    Storage.Put(Storage.CurrentContext, "setterDep", 7);
                    return 7;
                }
            }

            public struct StructWithStaticSideEffect
            {
                private static readonly int s_boot = InitStruct();
                public int Prop => 5;
                private static int InitStruct()
                {
                    Storage.Put(Storage.CurrentContext, "structDep", 11);
                    return 11;
                }
            }

            public class ModDep
            {
                public static readonly int Tag = 13;
            }

            public class TrackModifierAttribute : ModifierAttribute
            {
                public override void Enter() => Storage.Put(Storage.CurrentContext, "modDep", ModDep.Tag);
                public override void Exit() { }
            }

            public class BaseBox
            {
                public virtual int Amount => 2;
                public virtual int Eval() => 1;
            }

            public class DerivedBox : BaseBox
            {
                public override int Amount => Seed.Bonus + 2;
            }

            public class StaticCtorPoly : BaseBox
            {
                public override int Eval() => 100;
            }

            public static class DeconstructHolder
            {
                private static int s_val;
                public static int Prop
                {
                    get => s_val;
                    set => s_val = value + SetterDep.Boot;
                }
            }

            public class Contract : SmartContract
            {
                private static readonly BaseBox s_box = new DerivedBox();
                private static readonly int s_fromVirtProp = s_box.Amount;

                static Contract()
                {
                    BaseBox poly = new StaticCtorPoly();
                    Storage.Put(Storage.CurrentContext, "poly", poly.Eval());
                }

                [TrackModifier]
                public static BigInteger Get()
                {
                    StructWithStaticSideEffect st = default;
                    int unused;
                    (DeconstructHolder.Prop, unused) = (3, st.Prop);
                    return s_fromVirtProp
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "poly")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "setterDep")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "structDep")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "modDep");
                }
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // 42 (s_fromVirtProp) + 100 (poly) + 7 (setterDep) + 11 (structDep) + 13 (modDep) = 173
        Assert.AreEqual(new BigInteger(173), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void StaticInitializerSkipsBaseConstructorVTables(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public abstract class Animal
            {
                public abstract int Legs();
                public virtual int Eyes() => 2;
            }

            public abstract class Mammal : Animal
            {
                public override int Legs() => 4;
                public virtual int Fur() => 1;
            }

            public class Dog : Mammal
            {
                public override int Eyes() => 3;
            }

            public class Contract : SmartContract
            {
                private static readonly Dog D = new Dog();
                public static int Get() => D.Legs() + D.Eyes();
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var contract = new TestEngine(true).Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(7), contract.Get());
        CollectionAssert.AreEqual(new[] { "Dog" }, context.VTables.Select(table => table.Item2.Name).ToArray());
    }

    [TestMethod]
    public void StaticConstructorRegistersPreviouslyScannedBaseTypeWhenCreated()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public class Base
            {
                public virtual int Value() => 1;
            }

            public class Derived : Base
            {
                public Derived() : base() { }
                public override int Value() => 2;
            }

            public class Contract : SmartContract
            {
                private static readonly Base First = new Derived();
                private static readonly int Result;

                static Contract()
                {
                    Base second = new();
                    Result = First.Value() * 10 + second.Value();
                }

                public static int Get() => Result;
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var contract = new TestEngine(true).Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(21), contract.Get());
        CollectionAssert.AreEquivalent(new[] { "Base", "Derived" }, context.VTables.Select(table => table.Item2.Name).ToArray());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DeferredVTableOverrideInit(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper2
            {
                private static readonly int s_boot = Mark();
                public static readonly int Seed = 40;
                public static int Touch() => Seed + 2;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "helper2", 99);
                    return 99;
                }
            }

            public static class FieldPolyHelper
            {
                private static readonly int s_boot = Mark();
                public static readonly int Offset = 10;
                public static int Touch() => Offset + 5;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "fieldPoly", 77);
                    return 77;
                }
            }

            public static class MethodHelper
            {
                private static readonly int s_boot = Mark();
                public static int Touch() => 8;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "methodHelper", 66);
                    return 66;
                }
            }

            public class BaseItem
            {
                public virtual int Value => 1;
                public virtual int Compute() => 0;
            }

            public class MidItem : BaseItem
            {
                public override int Value => Helper2.Touch();
            }

            public class DerivedItem : MidItem
            {
                public override int Compute() => MethodHelper.Touch();
            }

            public class FieldDerivedItem : BaseItem
            {
                public override int Value => FieldPolyHelper.Touch();
            }

            public static class Factory
            {
                public static BaseItem Create() => new DerivedItem();
                public static BaseItem CreateForField() => new FieldDerivedItem();
            }

            public class Contract : SmartContract
            {
                private static readonly int s_fieldValue = ReadValue(Factory.CreateForField());

                private static int ReadValue(BaseItem item) => item.Value + item.Compute();

                static Contract()
                {
                    Storage.Put(Storage.CurrentContext, "val", ReadValue(Factory.Create()));
                }

                public static BigInteger Get() =>
                    (BigInteger)Storage.Get(Storage.CurrentContext, "val")
                    + (BigInteger)Storage.Get(Storage.CurrentContext, "helper2")
                    + (BigInteger)Storage.Get(Storage.CurrentContext, "methodHelper")
                    + s_fieldValue
                    + (BigInteger)Storage.Get(Storage.CurrentContext, "fieldPoly");
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // 50 (val = 42 + 8) + 99 (helper2) + 66 (methodHelper) + 15 (s_fieldValue) + 77 (fieldPoly) = 307
        Assert.AreEqual(new BigInteger(307), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ImplicitConversionAndCollectionInit(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Collections;
            using System.Numerics;

            public static class ConvHelper
            {
                private static readonly int s_boot = Mark();
                public static int Bonus => 5;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "conv", 30);
                    return 30;
                }
            }

            public static class CastHelper
            {
                private static readonly int s_boot = Mark();
                public static int Scale => 2;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "cast", 40);
                    return 40;
                }
            }

            public static class BagHelper
            {
                private static readonly int s_boot = Mark();
                public static int Step => 3;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "bag", 50);
                    return 50;
                }
            }

            public static class EnumHelper
            {
                private static readonly int s_boot = Mark();
                public static int Ping() => 1;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "foreach", 60);
                    return 60;
                }
            }

            public static class DisposeHelper
            {
                private static readonly int s_boot = Mark();
                public static int Ping() => 1;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "using", 70);
                    return 70;
                }
            }

            public static class RefDisposeHelper
            {
                private static readonly int s_boot = Mark();
                public static int Ping() => 1;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "refUsing", 90);
                    return 90;
                }
            }

            public static class DeconstructHelper
            {
                private static readonly int s_boot = Mark();
                public static int Ping() => 1;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "deconstruct", 80);
                    return 80;
                }
            }

            public class SourceAmount
            {
                public int Raw;

                public static implicit operator TargetAmount(SourceAmount src) =>
                    new TargetAmount { Value = src.Raw + ConvHelper.Bonus };

                public static explicit operator ScaledAmount(SourceAmount src) =>
                    new ScaledAmount { Value = src.Raw * CastHelper.Scale };
            }

            public class TargetAmount
            {
                public int Value;
            }

            public class ScaledAmount
            {
                public int Value;
            }

            public class CustomBag : IEnumerable
            {
                public int Total;

                public void Add(TargetAmount item)
                {
                    Total += item.Value + BagHelper.Step;
                }

                public IEnumerator GetEnumerator() => null!;
            }

            public struct CustomPair
            {
                public int Left;
                public int Right;

                public void Deconstruct(out int left, out int right)
                {
                    left = Left + DeconstructHelper.Ping();
                    right = Right;
                }
            }

            public struct CustomEnumerator : IDisposable
            {
                public CustomPair Current => new CustomPair { Left = EnumHelper.Ping(), Right = 0 };
                public bool MoveNext() => false;
                public void Dispose() { }
            }

            public class CustomSequence
            {
                public CustomEnumerator GetEnumerator() => default;
            }

            public class BaseGuard
            {
                public virtual int Level => 1;
            }

            public class CustomGuard : BaseGuard, IDisposable
            {
                public void Dispose() => _ = DisposeHelper.Ping();
            }

            public ref struct RefGuard
            {
                public void Dispose() => _ = RefDisposeHelper.Ping();
            }

            public class Contract : SmartContract
            {
                public static BigInteger Get()
                {
                    using IDisposable guard = new CustomGuard();
                    using var refGuard = new RefGuard();
                    var src = new SourceAmount { Raw = 10 };
                    TargetAmount converted = src;
                    ScaledAmount scaled = (ScaledAmount)src;
                    var bag = new CustomBag { new SourceAmount { Raw = 4 } };
                    foreach (var (a, _) in new CustomSequence())
                    {
                    }
                    var (left, right) = new CustomPair { Left = 6, Right = 9 };
                    return converted.Value
                        + scaled.Value
                        + bag.Total
                        + left + right
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "conv")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "cast")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "bag")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "foreach")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "using")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "refUsing")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "deconstruct");
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // 15 + 20 + 12 + (6 + 9) + 30 + 40 + 50 + 60 + 70 + 90 + 80 = 482
        Assert.AreEqual(new BigInteger(482), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void NonEvaluatedSyntaxSkipsStaticInit(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public static class BootLog
            {
                public static int Mark(string key, int value)
                {
                    Storage.Put(Storage.CurrentContext, key, value);
                    return value;
                }
            }

            public static class UnrefPropHelper
            {
                private static readonly int s_boot = BootLog.Mark("prop", 1);
                public static bool Flag => true;
            }

            public static class UnrefFieldHelper
            {
                private static readonly int s_boot = BootLog.Mark("field", 1);
                public static int Value = 7;
            }

            public static class UnrefMethodHelper
            {
                private static readonly int s_boot = BootLog.Mark("method", 1);
                public static int Touch() => 1;
            }

            public class ChainLeaf
            {
                public int Item;
            }

            public static class UnrefChainHelper
            {
                private static readonly int s_boot = BootLog.Mark("chain", 1);
                public static ChainLeaf Box => new ChainLeaf();
            }

            [AttributeUsage(AttributeTargets.All)]
            public class CustomMetaAttrAttribute : Attribute
            {
                private static readonly int s_boot = BootLog.Mark("attr", 1);
            }

            public static class UnrefLocalHelper
            {
                private static readonly int s_boot = BootLog.Mark("unusedLocal", 1);
                public static int Touch() => 9;
            }

            public static class UsedLocalHelper
            {
                private static readonly int s_boot = BootLog.Mark("usedLocal", 10);
                public static int Touch() => 5;
            }

            public static class NameConvHelper
            {
                private static readonly int s_boot = BootLog.Mark("nameConv", 20);
                public static int Offset => 3;
            }

            public class NameBox
            {
                public int Score;

                public static implicit operator NameBox(string text) =>
                    new NameBox { Score = text.Length + NameConvHelper.Offset };
            }

            public class Contract : SmartContract
            {
                private static readonly string s_fieldName = nameof(UnrefFieldHelper.Value);

                [CustomMetaAttr]
                public static BigInteger Get()
                {
                    int UnusedLocal() => UnrefLocalHelper.Touch();
                    int UsedLocal() => UsedLocalHelper.Touch();

                    NameBox box = nameof(UnrefPropHelper.Flag);
                    string labels = s_fieldName + nameof(UnrefMethodHelper.Touch) + nameof(UnrefChainHelper.Box.Item);
                    _ = labels;

                    BigInteger skipped =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "prop")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "field")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "method")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "chain")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "attr")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "unusedLocal");

                    return skipped * 1000
                        + box.Score
                        + UsedLocal()
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "nameConv")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "usedLocal");
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // skipped == 0; box.Score (4 + 3) + UsedLocal (5) + nameConv (20) + usedLocal (10) = 42
        Assert.AreEqual(new BigInteger(42), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void InstanceFieldInitRescannedForStaticCtorVTable(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class WorkerHelper
            {
                private static readonly int s_boot = Mark();
                public static readonly int Seed = 40;
                public static int Touch() => Seed + 2;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "workerHelper", 50);
                    return 50;
                }
            }

            public class Worker
            {
                public virtual int Run() => 1;
            }

            public class RealWorker : Worker
            {
                public override int Run() => WorkerHelper.Touch();
            }

            public class Holder
            {
                public Worker W = new RealWorker();
                public int Tag = 10;
            }

            public class BaseFactory
            {
                public virtual Holder Create() => null!;
            }

            public class RealFactory : BaseFactory
            {
                public override Holder Create() => new Holder();
            }

            public class Contract : SmartContract
            {
                private static Holder Build(BaseFactory factory) => factory.Create();

                static Contract()
                {
                    Storage.Put(Storage.CurrentContext, "boot", Build(new RealFactory()).W.Run());
                }

                public static BigInteger Get()
                {
                    var holder = new Holder();
                    return holder.Tag
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "boot")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "workerHelper");
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // 10 (holder.Tag) + 42 (boot) + 50 (workerHelper) = 102
        Assert.AreEqual(new BigInteger(102), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void NestedMemberInitializerScansGetterOnly(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Collections;
            using System.Numerics;

            public static class SubGetterHelper
            {
                private static readonly int s_boot = Mark();
                public static Inner Create() => new Inner();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "subGetter", 30);
                    return 30;
                }
            }

            public static class ItemsGetterHelper
            {
                private static readonly int s_boot = Mark();
                public static CustomList Create() => new CustomList();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "itemsGetter", 40);
                    return 40;
                }
            }

            public static class SubSetterHelper
            {
                private static readonly int s_boot = Mark();
                public static void Ignore() { }

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "subSetter", 999);
                    return 999;
                }
            }

            public class Inner
            {
                public int X { get; set; }
            }

            public class CustomList : IEnumerable
            {
                public void Add(int item) { }
                public IEnumerator GetEnumerator() => null!;
            }

            public class Outer
            {
                public Inner Sub
                {
                    get => SubGetterHelper.Create();
                    set => SubSetterHelper.Ignore();
                }

                public CustomList Items
                {
                    get => ItemsGetterHelper.Create();
                    set => SubSetterHelper.Ignore();
                }
            }

            public class BaseProbe
            {
                public virtual int Run()
                {
                    _ = new Outer { Sub = { X = 1 }, Items = { 1, 2 } };
                    return 0;
                }
            }

            public class LiveProbe : BaseProbe
            {
                public override int Run() => 12;
            }

            public class Contract : SmartContract
            {
                public static BigInteger Get()
                {
                    BaseProbe probe = new LiveProbe();
                    return probe.Run()
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "subGetter")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "itemsGetter")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "subSetter");
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // 12 (probe.Run) + 30 (subGetter) + 40 (itemsGetter) + 0 (subSetter) = 82
        Assert.AreEqual(new BigInteger(82), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnreachablePrivateMethodReadingHelperFieldDoesNotTriggerStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper
            {
                public static int Value = 42;
                private static readonly int Boot = Mark();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                private static int Unused() => Helper.Value;
                public static BigInteger Get() => (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(BigInteger.Zero, contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ClosedGenericDependencyInsideGenericMethodRunsStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper<T>
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 42;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                private static int Call<T>() => Helper<T>.Ping();
                public static BigInteger Get() =>
                    Call<int>() - 42 + (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(99), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void NestedGenericForwardingAndGenericContainingTypeRunStaticInitializers(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class NestedHelper<T>
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 10;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "nested", 20);
                    return 20;
                }
            }

            public static class TypeHelper<T>
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 5;
                public static int Prop => 7;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "typeHelper", 30);
                    return 30;
                }
            }

            public static class FieldHelper<T>
            {
                public static int Value = Mark();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "fieldHelper", 50);
                    return 50;
                }
            }

            public static class ArrayHelper<T>
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 3;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "arrayHelper", 40);
                    return 40;
                }
            }

            public class Box<T>
            {
                public static int Call()
                {
                    _ = FieldHelper<T>.Value;
                    return TypeHelper<T>.Ping() + TypeHelper<T>.Prop;
                }

                public class Inner
                {
                    public static int Ping() => ArrayHelper<T[]>.Ping();
                }
            }

            public class RecursiveNode<T>
            {
                private static readonly int Seed = 1;
                public static int Depth(int n) => n <= 0 ? 1 : RecursiveNode<RecursiveNode<T>>.Depth(n - 1);
            }

            public class Contract : SmartContract
            {
                private static int Inner<T>() => NestedHelper<T>.Ping();
                private static int Outer<T>() => Inner<T>();
                private static int CallNestedType<T>() => Box<T>.Inner.Ping();

                public static BigInteger Get() =>
                    Outer<int>()
                    + Box<int>.Call()
                    + CallNestedType<int>()
                    + RecursiveNode<int>.Depth(0)
                    + (BigInteger)Storage.Get(Storage.CurrentContext, "nested")
                    + (BigInteger)Storage.Get(Storage.CurrentContext, "typeHelper")
                    + (BigInteger)Storage.Get(Storage.CurrentContext, "fieldHelper")
                    + (BigInteger)Storage.Get(Storage.CurrentContext, "arrayHelper");
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // 10 + (5 + 7) + 3 + 1 + 20 + 30 + 50 + 40 = 166
        Assert.AreEqual(new BigInteger(166), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GenericStaticFieldReadThroughTypeParameterMatchesInitializedSlot(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper<T>
            {
                public static int Value = Mark();
                public static int Ping() => 42;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Sample : SmartContract
            {
                static int Read<T>() => Helper<T>.Value;
                public static BigInteger Get() => Read<int>();
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(99), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GenericStaticFieldSlotsWorkForNestedGenericsArraysMethodsPropertiesAndMutations(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;
            using System.Runtime.CompilerServices;

            public static class SlotHelper<T>
            {
                public static int Seed = 10;
                public static int Value = Seed + 5;
                public static int Prop { get; set; } = 7;
                public static int GetValue() => Value;
            }

            public static class Outer<T>
            {
                public static class Inner
                {
                    public static int Value = 11;
                }

                public static class Inner<U>
                {
                    public static int Value = 13;
                }
            }

            public static class ArraySlotHelper<T>
            {
                public static int Value = 17;
            }

            public class Sample : SmartContract
            {
                private static void AddTwo(ref int target) => target += 2;

                private static int ReadAndBump<T>(int delta)
                {
                    SlotHelper<T>.Value += delta;
                    AddTwo(ref SlotHelper<T>.Value);
                    Func<int> lambda = () => SlotHelper<T>.Value;
                    return lambda() + SlotHelper<T>.GetValue() + SlotHelper<T>.Prop;
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int ReadInline<T>() => Outer<T>.Inner.Value;

                private static int ReadNested<T, U>() =>
                    ReadInline<T>() + Outer<T>.Inner<U>.Value + ArraySlotHelper<T[]>.Value;

                public static BigInteger Get()
                {
                    // SlotHelper<int>.Value: 15 + 3 + 2 = 20 -> 20 + 20 + 7 = 47
                    int a = ReadAndBump<int>(3);
                    // SlotHelper<string>.Value is a distinct slot: 15 + 10 + 2 = 27 -> 27 + 27 + 7 = 61
                    int b = ReadAndBump<string>(10);
                    // Outer<int>.Inner.Value (11) + Outer<int>.Inner<string>.Value (13) + ArraySlotHelper<int[]>.Value (17) = 41
                    int c = ReadNested<int, string>();
                    // Confirm SlotHelper<int>.Value was not overwritten by SlotHelper<string>.Value
                    return a + b + c + SlotHelper<int>.Value;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // 47 + 61 + 41 + 20 = 169
        Assert.AreEqual(new BigInteger(169), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConstantFalseBranchDoesNotTriggerStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 42;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Sample : SmartContract
            {
                public static BigInteger Get()
                {
                    if (false) return Helper.Ping();
                    return (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(BigInteger.Zero, contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void StaticallyUnreachableBranchesSkipStaticInitializersAndPreserveGotoTargets(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class DeadElse { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d1", 1); return 1; } }
            public static class DeadTernaryTrue { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d2", 1); return 1; } }
            public static class DeadTernaryFalse { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d3", 1); return 1; } }
            public static class DeadAnd { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d4", 1); return 1; } }
            public static class DeadOr { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d5", 1); return 1; } }
            public static class DeadWhile { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d6", 1); return 1; } }
            public static class DeadForBody { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d7", 1); return 1; } }
            public static class DeadForIncr { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d8", 1); return 1; } }
            public static class DeadSwitchStmt { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d9", 1); return 1; } }
            public static class DeadSwitchExpr { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d10", 1); return 1; } }
            public static class DeadAfterReturn { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d11", 1); return 1; } }
            public static class DeadBeforeGoto { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d12", 1); return 1; } }
            public static class DeadTypeOf { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d13", 1); return 1; } }
            public static class DeadNameOf { private static readonly int B = Mark(); public static int Ping() => 1; private static int Mark() { Storage.Put(Storage.CurrentContext, "d14", 1); return 1; } }
            public static class LiveGotoTarget { private static readonly int B = Mark(); public static int Ping() => 7; private static int Mark() { Storage.Put(Storage.CurrentContext, "live", 30); return 30; } }

            public class Sample : SmartContract
            {
                private const bool Disabled = false;

                private static int HelperMethod()
                {
                    if (true) return 5;
                    return DeadAfterReturn.Ping();
                }

                public static BigInteger Get()
                {
                    int acc = 0;
                    if (true) acc += 1; else acc += DeadElse.Ping();
                    acc += false ? DeadTernaryTrue.Ping() : 0;
                    acc += true ? 0 : DeadTernaryFalse.Ping();
                    if (Disabled && DeadAnd.Ping() > 0) acc += 100;
                    if (true || DeadOr.Ping() > 0) acc += 2;
                    while (false) acc += DeadWhile.Ping();
                    for (int i = 0; false; i += DeadForIncr.Ping()) acc += DeadForBody.Ping();
                    switch (1)
                    {
                        case 1:
                            acc += 3;
                            break;
                        case 2:
                            acc += DeadSwitchStmt.Ping();
                            break;
                    }
                    acc += 1 switch { 1 => 4, _ => DeadSwitchExpr.Ping() };
                    _ = typeof(DeadTypeOf);
                    _ = nameof(DeadNameOf.Ping);
                    acc += HelperMethod();

                    goto LiveLabel;
                    acc += DeadBeforeGoto.Ping();
                    LiveLabel:
                    acc += LiveGotoTarget.Ping();

                    BigInteger deadFlags =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "d1")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d2")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d3")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d4")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d5")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d6")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d7")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d8")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d9")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d10")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d11")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d12")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d13")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "d14");

                    return deadFlags * 1000 + acc + (BigInteger)Storage.Get(Storage.CurrentContext, "live");
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // deadFlags == 0; acc = 1 + 2 + 3 + 4 + 5 + 7 = 22; live = 30 -> 52
        Assert.AreEqual(new BigInteger(52), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnusedOverrideDoesNotTriggerStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 42;

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class A { public virtual int Get() => 42; }
            public class B : A { public override int Get() => Helper.Ping(); }

            public class Sample : SmartContract
            {
                private static int Unused() => new B().Get();
                public static BigInteger Get() =>
                    new A().Get() - 42 + (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(BigInteger.Zero, contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ReachableReceiverTypesFilterVirtualOverridesAccurately(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class DeadOverrideHelper
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 1;
                private static int Mark() { Storage.Put(Storage.CurrentContext, "deadOverride", 1); return 1; }
            }

            public static class LiveDirectHelper
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 10;
                private static int Mark() { Storage.Put(Storage.CurrentContext, "liveDirect", 20); return 20; }
            }

            public static class LiveFactoryHelper
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 5;
                private static int Mark() { Storage.Put(Storage.CurrentContext, "liveFactory", 30); return 30; }
            }

            public static class SiblingHelper
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 1;
                private static int Mark() { Storage.Put(Storage.CurrentContext, "sibling", 1); return 1; }
            }

            public static class GenericOverrideHelper<T>
            {
                private static readonly int Boot = Mark();
                public static int Ping() => 7;
                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, typeof(T) == typeof(int) ? "genInt" : "genStr", 40);
                    return 40;
                }
            }

            public class BaseA { public virtual int Get() => 2; }
            public class DeadB : BaseA { public override int Get() => DeadOverrideHelper.Ping(); }
            public class LiveB : BaseA { public override int Get() => LiveDirectHelper.Ping(); }
            public class LiveC : BaseA { public override int Get() => LiveFactoryHelper.Ping(); }

            public class SiblingBase { public virtual int Eval() => 3; public int Other() => 4; }
            public class SiblingClean : SiblingBase { }
            public class SiblingDirty : SiblingBase { public override int Eval() => SiblingHelper.Ping(); }

            public class GenBase<T> { public virtual int Get() => 1; }
            public class GenDerived<T> : GenBase<T> { public override int Get() => GenericOverrideHelper<T>.Ping(); }

            public class Sample : SmartContract
            {
                private static int Unused() => new DeadB().Get();
                private static BaseA MakeC() => new LiveC();

                public static BigInteger Get()
                {
                    BaseA a = new BaseA();
                    if (false) a = new DeadB();
                    BaseA direct = new LiveB();
                    BaseA fromFactory = MakeC();

                    SiblingDirty dirty = new SiblingDirty();
                    SiblingClean clean = new SiblingClean();
                    int siblingPart = dirty.Other() + clean.Eval();

                    GenBase<int> genInt = new GenDerived<int>();
                    GenDerived<string> unusedStr = new GenDerived<string>();
                    _ = unusedStr;

                    BigInteger unexpected =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "deadOverride")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "sibling")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "genStr");

                    return unexpected * 1000
                        + a.Get()
                        + direct.Get()
                        + fromFactory.Get()
                        + siblingPart
                        + genInt.Get()
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "liveDirect")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "liveFactory")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "genInt");
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        // unexpected == 0;
        // a.Get() (2) + direct.Get() (10) + fromFactory.Get() (5) + siblingPart (4 + 3) + genInt.Get() (7)
        // + liveDirect (20) + liveFactory (30) + genInt (40) = 121
        Assert.AreEqual(new BigInteger(121), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GenericStaticFieldAssignmentsFieldKeywordAndCompoundOutConversionsWork(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public static class PlainHelper
            {
                public static int Value = 4;
            }

            public static class FieldKeywordHolder<T>
            {
                public static int BackedProp
                {
                    get => field;
                    set => field = value;
                }
            }

            public static class ArrayHolder<T>
            {
                public static int Prop { get; set; } = 3;
                public static int OutField = 0;
            }

            public static class MutHolder<T>
            {
                public static int Seed = 10;
                public static int Value = 5;
                public static string? Text = null;

                public static void MutateInside()
                {
                    Value += 2;
                    Text ??= "a";
                    ++Seed;
                    Seed++;
                }
            }

            public class GenericBox<T>
            {
                public int Item;
                public GenericBox(int item) { Item = item; }
            }

            public struct SumResult
            {
                public int Total;
                public static implicit operator NumBox(SumResult s) => new NumBox { Value = s.Total };
            }

            public struct NumBox
            {
                public int Value;
                public static SumResult operator +(NumBox a, NumBox b) => new SumResult { Total = a.Value + b.Value };
            }

            public struct NullableOutSum
            {
                public int Total;
                public static implicit operator NullableOutBox(NullableOutSum s) => new NullableOutBox { Value = s.Total };
            }

            public struct NullableOutBox
            {
                public int Value;
                public static NullableOutSum? operator +(NullableOutBox? a, NullableOutBox? b) =>
                    a is { } av && b is { } bv ? new NullableOutSum { Total = av.Value + bv.Value } : null;
            }

            public class Sample : SmartContract
            {
                private static void SetOut(out int target) => target = 8;
                private static int PlainGeneric<U>() => 2;
                private static int RecMethod<U>(int n) => n <= 0 ? 1 : RecMethod<GenericBox<U>>(n - 1);

                private static int RunGeneric<T>()
                {
                    MutHolder<T>.MutateInside();
                    MutHolder<T>.Seed = 20;
                    (MutHolder<T>.Seed, MutHolder<T>.Value) = (3, 4);
                    MutHolder<T>.Value += 6;
                    MutHolder<T>.Text = null;
                    MutHolder<T>.Text ??= "bc";
                    ++MutHolder<T>.Value;
                    MutHolder<T>.Value++;

                    FieldKeywordHolder<T>.BackedProp = 9;
                    int kw = FieldKeywordHolder<T>.BackedProp;

                    ArrayHolder<T[]>.Prop = 5;
                    SetOut(out ArrayHolder<T[]>.OutField);
                    ref int arrayRef = ref ArrayHolder<T[]>.OutField;
                    arrayRef += 1;

                    var box = new GenericBox<T>(7);
                    _ = typeof(GenericBox<>);
                    _ = typeof(int[]);

                    return MutHolder<T>.Seed
                        + MutHolder<T>.Value
                        + MutHolder<T>.Text.Length
                        + kw
                        + ArrayHolder<T[]>.Prop
                        + ArrayHolder<T[]>.OutField
                        + box.Item
                        + PlainHelper.Value
                        + PlainGeneric<int>()
                        + RecMethod<T>(0);
                }

                public static BigInteger Get()
                {
                    // 3 (Seed) + 12 (Value: 4+6+1+1) + 2 (Text.Length) + 9 (kw) + 5 (Prop)
                    // + 9 (OutField: 8+1) + 7 (box) + 4 (PlainHelper) + 2 (PlainGeneric) + 1 (RecMethod) = 54
                    int g = RunGeneric<int>();

                    NumBox n1 = new NumBox { Value = 2 };
                    n1 += new NumBox { Value = 3 };
                    NumBox? n2 = new NumBox { Value = 4 };
                    n2 += new NumBox { Value = 5 };
                    NumBox? n3 = new NumBox { Value = 6 };
                    NumBox? n4 = new NumBox { Value = 7 };
                    n3 += n4;
                    NullableOutBox? n5 = new NullableOutBox { Value = 1 };
                    n5 += new NullableOutBox { Value = 2 };

                    // 54 + 5 + 9 + 13 + 3 = 84
                    return g + n1.Value + n2!.Value.Value + n3!.Value.Value + n5!.Value.Value;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(84), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConstantControlFlowVirtualDispatchAndPropertyMutationScans(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public static class LogHelper
            {
                public static int Mark(string key, int val)
                {
                    Storage.Put(Storage.CurrentContext, key, val);
                    return val;
                }
            }

            public static class DeadCoalesce { private static readonly int B = LogHelper.Mark("dc", 1); public static string Ping() => "bad"; }
            public static class DeadParen { private static readonly int B = LogHelper.Mark("dp", 1); public static int Ping() => 1; }
            public static class DeadNot { private static readonly int B = LogHelper.Mark("dn", 1); public static int Ping() => 1; }
            public static class DeadSwitchDefault { private static readonly int B = LogHelper.Mark("dsd", 1); public static int Ping() => 1; }
            public static class DeadLongSwitch { private static readonly int B = LogHelper.Mark("dls", 1); public static int Ping() => 1; }
            public static class DeadNullSwitch { private static readonly int B = LogHelper.Mark("dns", 1); public static int Ping() => 1; }
            public static class DeadStrSwitch { private static readonly int B = LogHelper.Mark("dss", 1); public static int Ping() => 1; }
            public static class DeadBaseSub { private static readonly int B = LogHelper.Mark("dbs", 1); public static int Ping() => 1; }
            public static class DeadCondNull { private static readonly int B = LogHelper.Mark("dcn", 1); public static int Ping() => 1; }

            public static class LiveCoalesce { private static readonly int B = LogHelper.Mark("lc", 2); public static string Ping() => "ok"; }
            public static class LiveSwitchLabel { private static readonly int B = LogHelper.Mark("lsl", 3); public static int Ping() => 1; }
            public static class LiveGotoCase { private static readonly int B = LogHelper.Mark("lgc", 4); public static int Ping() => 1; }
            public static class LiveGotoDefault { private static readonly int B = LogHelper.Mark("lgd", 5); public static int Ping() => 1; }
            public static class LiveSwitchDefault { private static readonly int B = LogHelper.Mark("lsd", 6); public static int Ping() => 1; }
            public static class LivePatternSwitch { private static readonly int B = LogHelper.Mark("lps", 7); public static int Ping() => 1; }
            public static class LiveDispHelper { private static readonly int B = LogHelper.Mark("liop", 8); public static int Ping() => 1; }
            public static class CustomBoolHelper { private static readonly int B = LogHelper.Mark("cbh", 10); public static bool Flag() => true; }
            public static class PropMutSetterHelper { private static readonly int B = LogHelper.Mark("pms", 11); public static int Delta() => 0; }
            public static class PropMutGetterHelper { private static readonly int B = LogHelper.Mark("pmg", 12); public static int Delta() => 0; }
            public static class InstFieldDep { public static readonly int Seed = 13; }

            public struct DefaultStruct
            {
                public int X;
            }

            public struct CustomFlag
            {
                public bool On;
                public static bool operator true(CustomFlag f) => f.On;
                public static bool operator false(CustomFlag f) => !f.On;
                public static CustomFlag operator &(CustomFlag a, CustomFlag b) => new CustomFlag { On = a.On && b.On };
                public static CustomFlag operator |(CustomFlag a, CustomFlag b) => new CustomFlag { On = a.On || b.On };
            }

            public class LiveDisposable : IDisposable
            {
                public void Dispose() => _ = LiveDispHelper.Ping();
            }

            public class BaseOp
            {
                public virtual int Tag => 1;
                public virtual int Eval() => 1;
                public virtual int NullOnly() => DeadCondNull.Ping();
            }

            public class MidOp : BaseOp
            {
                public override int Tag => 2;
                public override int Eval() => base.Eval() + 1;
            }

            public class DeadSubOp : MidOp
            {
                public override int Eval() => DeadBaseSub.Ping();
            }

            public static class PropMutHolder
            {
                private static int s_val = 1;
                public static int Prop
                {
                    get => s_val + PropMutGetterHelper.Delta();
                    set => s_val = value + PropMutSetterHelper.Delta();
                }
            }

            public class Sample : SmartContract
            {
                private readonly int _instanceSeed = InstFieldDep.Seed;

                private static int CallConstrained<T>(T op) where T : BaseOp => op.Eval();

                public BigInteger Get()
                {
                    int acc = _instanceSeed;
                    bool runtimeFlag = Runtime.Time >= 0;
                    int runtimeInt = runtimeFlag ? 1 : 2;

                    string s1 = "ok" ?? DeadCoalesce.Ping();
                    string s2 = ((string?)null) ?? LiveCoalesce.Ping();
                    acc += s1.Length + s2.Length;

                    int? skipped = ((BaseOp?)null)?.NullOnly();
                    _ = skipped;
                    BaseOp? liveOp = new MidOp();
                    acc += (liveOp?.Eval() ?? 0) + (liveOp?.Tag ?? 0);
                    acc += (liveOp!).Eval();
                    acc += CallConstrained(new MidOp());

                    using IDisposable disp = new LiveDisposable();

                    if ((false)) acc += DeadParen.Ping();
                    if (!true) acc += DeadNot.Ping();
                    if (!(false && runtimeFlag)) acc += 1; else acc += DeadNot.Ping();
                    if (!runtimeFlag) acc += 100;
                    if (false || runtimeFlag) acc += 1;
                    if (runtimeFlag && true) acc += 1;
                    if (true || runtimeFlag) acc += 1;

                    CustomFlag cf1 = new CustomFlag { On = true } && new CustomFlag { On = CustomBoolHelper.Flag() };
                    CustomFlag cf2 = new CustomFlag { On = false } || new CustomFlag { On = CustomBoolHelper.Flag() };
                    if (cf1.On && cf2.On) acc += 1;

                    switch (runtimeInt)
                    {
                        case 1: acc += 1; break;
                        default: acc += 2; break;
                    }
                    switch (1)
                    {
                        case 1: goto SwLabel;
                        case 2:
                        SwLabel:
                            acc += LiveSwitchLabel.Ping();
                            break;
                    }
                    switch (1)
                    {
                        case 1: goto case 2;
                        case 2: acc += LiveGotoCase.Ping(); break;
                    }
                    switch (1)
                    {
                        case 1: goto default;
                        default: acc += LiveGotoDefault.Ping(); break;
                    }
                    switch (99)
                    {
                        case 1: acc += DeadSwitchDefault.Ping(); break;
                        default: acc += LiveSwitchDefault.Ping(); break;
                    }
                    switch (1)
                    {
                        case > 0: acc += LivePatternSwitch.Ping(); break;
                    }
                    switch (1L)
                    {
                        case 1: acc += 1; break;
                        case 2: acc += DeadLongSwitch.Ping(); break;
                    }
                    switch ((string?)null)
                    {
                        case null: acc += 1; break;
                        case "x": acc += DeadNullSwitch.Ping(); break;
                    }
                    switch ("a")
                    {
                        case null: acc += DeadNullSwitch.Ping(); break;
                        case "b": acc += DeadStrSwitch.Ping(); break;
                        case "a": acc += 1; break;
                    }
                    switch ('a')
                    {
                        case 'b': acc += DeadStrSwitch.Ping(); break;
                        case 'a': acc += 1; break;
                    }

                    acc += runtimeInt switch { 1 => 1, _ => 2 };
                    acc += 1 switch
                    {
                        1 when false => 100,
                        1 when runtimeFlag => 1,
                        _ when runtimeFlag => 1,
                        > 0 => 2,
                        _ => 3
                    };
                    acc += 2 switch
                    {
                        1 => 100,
                        _ when !runtimeFlag => 2,
                        > 0 => 1,
                        _ => 3
                    };

                    _ = sizeof(int);
                    DefaultStruct ds = default(DefaultStruct);
                    acc += ds.X;

                    PropMutHolder.Prop += 1;
                    ++PropMutHolder.Prop;
                    --PropMutHolder.Prop;
                    PropMutHolder.Prop++;
                    PropMutHolder.Prop--;
                    acc += PropMutHolder.Prop;

                    BigInteger dead =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "dc")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dp")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dn")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dsd")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dls")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dns")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dss")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dbs")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dcn");

                    BigInteger live =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "lc")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lsl")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lgc")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lgd")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lsd")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lps")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "liop")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "cbh")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "pms")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "pmg");

                    // dead == 0; live = 2+3+4+5+6+7+8+10+11+12 = 68
                    // acc = 13 + 4 + 4 + 2 + 2 + 4 + 1 + 1 + 5 + 4 + 3 + 2 = 45 -> 45 + 68 = 113
                    return dead * 10000 + acc + live;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(113), contract.Get());
    }

    public abstract class StaticInitializerContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")]
        public abstract BigInteger? Get();
    }
}
