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

    public abstract class StaticInitializerContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")]
        public abstract BigInteger? Get();
    }
}
