// Copyright (C) 2015-2027 The Neo Project.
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

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnusedLambdaDoesNotTriggerStaticInitializer(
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
                    System.Func<int> unused = () => Helper.Ping();
                    System.Func<int> used = () => 1;
                    _ = used();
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
    public void UnusedMethodGroupDoesNotTriggerStaticInitializer(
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
                    System.Func<int> unused = Helper.Ping;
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
    public void UnreachableSwitchExpressionArmsDoNotTriggerStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        string[] arms =
        [
            "int n = 1 switch { 1 when false => Helper.Ping(), _ => 0 };",
            "int n = 1 switch { 2 or 3 => Helper.Ping(), _ => 0 };",
            "int n = 1 switch { > 1 => Helper.Ping(), _ => 0 };",
        ];

        foreach (string armStmt in arms)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            var context = TestHelper.CompileSingleContract($$"""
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
                        {{armStmt}}
                        _ = n;
                        return (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                    }
                }
                """, options);
            Assert.IsTrue(context.Success, $"{optimization} ({armStmt}): {string.Join(Environment.NewLine, context.Diagnostics)}");

            var (nef, manifest, _) = context.CreateResults();
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
            Assert.AreEqual(BigInteger.Zero, contract.Get(), $"{optimization}: {armStmt}");
        }
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnconditionalBreakSkipsForIncrementAndDoConditionStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        string[] loops =
        [
            "for (int i = 0; i < 10; i += Helper.Ping()) { break; }",
            "do { break; } while (Helper.Ping() > 0);",
        ];

        foreach (string loopStmt in loops)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            var context = TestHelper.CompileSingleContract($$"""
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
                        {{loopStmt}}
                        return (BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                    }
                }
                """, options);
            Assert.IsTrue(context.Success, $"{optimization} ({loopStmt}): {string.Join(Environment.NewLine, context.Diagnostics)}");

            var (nef, manifest, _) = context.CreateResults();
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
            Assert.AreEqual(BigInteger.Zero, contract.Get(), $"{optimization}: {loopStmt}");
        }
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void OnlyInvokedFactoryResultsTriggerStaticInitializers(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        foreach (var (unused, invoked, writesFlag) in new[]
        {
            ("Dead()", "Live()", false),
            ("Live()", "Dead()", true),
            ("DeadProperty", "LiveProperty", false),
            ("LiveProperty", "DeadProperty", true),
            ("DeadGetter", "LiveGetter", false),
            ("LiveGetter", "DeadGetter", true),
            ("DeadProperty", "InvokeLiveLocal", false),
            ("LiveProperty", "InvokeDeadLocal", true),
            ("Forward(Dead())", "Forward(Live())", false),
            ("Forward(Live())", "Forward(Dead())", true),
            ("Dead().Pass()", "Live().Pass()", false),
            ("Live().Pass()", "Dead().Pass()", true),
            ("Dead()", "Forward(saved = Live())", false),
            ("Live()", "Forward(saved = Dead())", true)
        })
        {
            var context = TestHelper.CompileSingleContract($$"""
                using Neo.SmartContract.Framework;
                using Neo.SmartContract.Framework.Services;
                using System;

                public static class Helper
                {
                    private static readonly int Boot = Mark();
                    private static int Mark() { Storage.Put(Storage.CurrentContext, "flag", 99); return 99; }
                    public static int Ping() => 42;
                }

                public static class Extensions
                {
                    public static Func<int> Pass(this Func<int> f) => f;
                }

                public class Contract : SmartContract
                {
                    private static Func<int> saved;
                    private static Func<int> Dead() { return () => Helper.Ping(); }
                    private static Func<int> Live() => () => 1;
                    private static Func<int> DeadProperty => () => Helper.Ping();
                    private static Func<int> LiveProperty => () => 1;
                    private static Func<int> DeadGetter { get { return () => Helper.Ping(); } }
                    private static Func<int> LiveGetter { get { return () => 1; } }
                    private static int InvokeDeadLocal() { var f = DeadProperty; return f(); }
                    private static int InvokeLiveLocal() { var f = LiveProperty; return f(); }
                    private static Func<int> Forward(Func<int> f) => f;

                    public static int Get()
                    {
                        var unused = {{unused}};
                        return {{invoked}}();
                    }
                }
                """, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var (nef, manifest, _) = context.CreateResults();
            var contract = new TestEngine(true).Deploy<StaticInitializerContract>(nef, manifest);
            Assert.AreEqual<BigInteger?>(writesFlag ? 42 : 1, contract.Get(), invoked);
            Assert.AreEqual(writesFlag, contract.Storage.Contains("flag"), invoked);
            if (writesFlag)
                Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span), invoked);
        }
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void InvokedDelegatesTriggerStaticInitializersWhileUnusedDelegatesDoNot(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public static class DelegateLog
            {
                public static int Mark(string key, int value)
                {
                    Storage.Put(Storage.CurrentContext, key, value);
                    return value;
                }
            }

            public static class DeadLambda { private static readonly int B = DelegateLog.Mark("dl1", 1); public static int Ping() => 1; }
            public static class DeadMethodGroup { private static readonly int B = DelegateLog.Mark("dl2", 1); public static int Ping() => 1; }
            public static class DeadIgnoredArg { private static readonly int B = DelegateLog.Mark("dl3", 1); public static int Ping() => 1; }
            public static class DeadLocalFunc { private static readonly int B = DelegateLog.Mark("dl4", 1); public static int Ping() => 1; }
            public static class DeadWrappedNew { private static readonly int B = DelegateLog.Mark("dl5", 1); public static int Ping() => 1; }
            public static class DeadCast { private static readonly int B = DelegateLog.Mark("dl6", 1); public static int Ping() => 1; }
            public static class DeadEventAction { private static readonly int B = DelegateLog.Mark("dl7", 1); public static void Ping() { } }

            public static class LiveLambda { private static readonly int B = DelegateLog.Mark("ll1", 2); public static int Ping() => 1; }
            public static class LiveMethodGroup { private static readonly int B = DelegateLog.Mark("ll2", 3); public static int Ping() => 1; }
            public static class LiveInvokeMethod { private static readonly int B = DelegateLog.Mark("ll3", 4); public static int Ping() => 1; }
            public static class LiveCondInvoke { private static readonly int B = DelegateLog.Mark("ll4", 5); public static int Ping() => 1; }
            public static class LiveArgLambda { private static readonly int B = DelegateLog.Mark("ll5", 6); public static int Ping() => 1; }
            public static class LiveArgMethod { private static readonly int B = DelegateLog.Mark("ll6", 7); public static int Ping() => 1; }
            public static class LiveReturned { private static readonly int B = DelegateLog.Mark("ll7", 8); public static int Ping() => 1; }
            public static class LiveFieldDelegate { private static readonly int B = DelegateLog.Mark("ll8", 9); public static int Ping() => 1; }
            public static class LiveAlias { private static readonly int B = DelegateLog.Mark("ll9", 10); public static int Ping() => 1; }
            public static class LiveDirectCast { private static readonly int B = DelegateLog.Mark("ll10", 11); public static int Ping() => 1; }
            public static class LiveStaticInit { public static readonly int Seed = DelegateLog.Mark("ll11", 12); public static int Ping() => Seed; }
            public static class LiveOutParam { private static readonly int B = DelegateLog.Mark("ll12", 13); public static int Ping() => 1; }
            public static class LiveRefParam { private static readonly int B = DelegateLog.Mark("ll13", 14); public static int Ping() => 1; }
            public static class LiveReassign { private static readonly int B = DelegateLog.Mark("ll14", 15); public static int Ping() => 1; }
            public static class LiveInvokeWrap { private static readonly int B = DelegateLog.Mark("ll15", 16); public static int Ping() => 1; }
            public static class LiveGeneric<T> { private static readonly int B = DelegateLog.Mark("ll16", 17); public static int Ping() => 1; }

            public class Sample : SmartContract
            {
                public static event Action OnPing = null!;

                private static readonly Func<int> s_initFn = LiveStaticInit.Ping;
                private static readonly int s_initResult = s_initFn();
                private static readonly Func<int> s_fieldFn = LiveFieldDelegate.Ping;

                private static int Ignore(Action<int> unused) => 0;
                private static int Run(Func<int> cb) => cb();
                private static Func<int> MakeReturned() => () => LiveReturned.Ping();
                private static void ProvideOut(out Func<int> fn) => fn = LiveOutParam.Ping;
                private static void SwapRef(ref Func<int> fn) => fn = LiveRefParam.Ping;
                private static int RunGeneric<T>()
                {
                    Func<int> g = () => LiveGeneric<T>.Ping();
                    return g();
                }

                public static BigInteger Get()
                {
                    // Unused delegates must not trigger static initializers.
                    Func<int> unusedLambda = () => DeadLambda.Ping();
                    Func<int> unusedMethod = DeadMethodGroup.Ping;
                    Func<int> unusedNew = new Func<int>(DeadWrappedNew.Ping);
                    Func<int> unusedCast = (Func<int>)DeadCast.Ping;
                    static int LocalDead() => DeadLocalFunc.Ping();
                    Func<int> unusedLocal = LocalDead;
                    Action unusedAction = DeadEventAction.Ping;
                    _ = Ignore(x => _ = DeadIgnoredArg.Ping());
                    OnPing();

                    // Invoked delegates must trigger static initializers.
                    int acc = s_initResult;
                    Func<int> liveLambda = (() => LiveLambda.Ping());
                    acc += liveLambda();

                    Func<int> liveMethod = LiveMethodGroup.Ping;
                    acc += liveMethod();

                    Func<int> liveInvoke = LiveInvokeMethod.Ping;
                    acc += liveInvoke.Invoke();

                    Func<int>? liveCond = LiveCondInvoke.Ping;
                    acc += liveCond?.Invoke() ?? 0;
                    acc += liveCond!() - 1;

                    acc += Run(() => LiveArgLambda.Ping());
                    acc += Run(LiveArgMethod.Ping);
                    acc += MakeReturned()();
                    acc += s_fieldFn();

                    Func<int> aliasSrc = LiveAlias.Ping;
                    Func<int> aliasDst = aliasSrc;
                    acc += aliasDst();

                    acc += ((Func<int>)LiveDirectCast.Ping)();

                    ProvideOut(out Func<int> outFn);
                    acc += outFn();

                    Func<int> refFn = () => 0;
                    SwapRef(ref refFn);
                    acc += refFn();

                    Func<int>? reassigned = null;
                    reassigned ??= () => LiveReassign.Ping();
                    reassigned = () => LiveReassign.Ping();
                    acc += reassigned();

                    Func<int>[] delegateArray = [() => LiveInvokeWrap.Ping()];
                    acc += delegateArray[0]();

                    acc += RunGeneric<int>();
                    acc += RunGeneric<string>() - 1;
                    acc += RunGeneric<int>() - 1;

                    BigInteger dead =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "dl1")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dl2")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dl3")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dl4")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dl5")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dl6")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dl7");

                    BigInteger live =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "ll1")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll2")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll3")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll4")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll5")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll6")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll7")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll8")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll9")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll10")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll11")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll12")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll13")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll14")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll15")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ll16");

                    // dead == 0; acc = 12 + 15*1 = 27; live = 2+3+...+17 = 152 -> 179
                    return dead * 10000 + acc + live;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(179), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void SwitchPatternsGuardsAndLoopContinuationReachabilityWorkAccurately(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class FlowLog
            {
                public static int Mark(string key, int value)
                {
                    Storage.Put(Storage.CurrentContext, key, value);
                    return value;
                }
            }

            public static class DeadWhenFalse { private static readonly int B = FlowLog.Mark("ds1", 1); public static int Ping() => 1; }
            public static class DeadOrPattern { private static readonly int B = FlowLog.Mark("ds2", 1); public static int Ping() => 1; }
            public static class DeadRelGt { private static readonly int B = FlowLog.Mark("ds3", 1); public static int Ping() => 1; }
            public static class DeadRelGe { private static readonly int B = FlowLog.Mark("ds4", 1); public static int Ping() => 1; }
            public static class DeadRelLt { private static readonly int B = FlowLog.Mark("ds5", 1); public static int Ping() => 1; }
            public static class DeadRelLe { private static readonly int B = FlowLog.Mark("ds6", 1); public static int Ping() => 1; }
            public static class DeadNotPattern { private static readonly int B = FlowLog.Mark("ds7", 1); public static int Ping() => 1; }
            public static class DeadAndPattern { private static readonly int B = FlowLog.Mark("ds8", 1); public static int Ping() => 1; }
            public static class DeadAfterTrueGuard { private static readonly int B = FlowLog.Mark("ds9", 1); public static int Ping() => 1; }
            public static class DeadGuardOnMiss { private static readonly int B = FlowLog.Mark("ds10", 1); public static bool Check() => true; }
            public static class DeadGuardAndFalseBody { private static readonly int B = FlowLog.Mark("ds11", 1); public static int Ping() => 1; }
            public static class DeadNullRel { private static readonly int B = FlowLog.Mark("ds12", 1); public static int Ping() => 1; }
            public static class DeadCharRel { private static readonly int B = FlowLog.Mark("ds13", 1); public static int Ping() => 1; }
            public static class DeadRuntimeWhenFalse { private static readonly int B = FlowLog.Mark("ds14", 1); public static int Ping() => 1; }
            public static class DeadSwitchStmtArm { private static readonly int B = FlowLog.Mark("ds15", 1); public static int Ping() => 1; }
            public static class DeadForBreak { private static readonly int B = FlowLog.Mark("ds16", 1); public static int Ping() => 1; }
            public static class DeadForNestedContinue { private static readonly int B = FlowLog.Mark("ds17", 1); public static int Ping() => 1; }
            public static class DeadForDeadContinue { private static readonly int B = FlowLog.Mark("ds18", 1); public static int Ping() => 1; }
            public static class DeadDoBreak { private static readonly int B = FlowLog.Mark("ds19", 1); public static int Ping() => 1; }
            public static class DeadDoNestedContinue { private static readonly int B = FlowLog.Mark("ds20", 1); public static int Ping() => 1; }

            public static class LiveGuardBeforeFalse { private static readonly int B = FlowLog.Mark("ls1", 2); public static bool Check() => true; }
            public static class LiveRuntimeGuard { private static readonly int B = FlowLog.Mark("ls2", 3); public static bool Check() => Runtime.Time >= 0; }
            public static class LiveMatchOr { private static readonly int B = FlowLog.Mark("ls3", 4); public static int Ping() => 1; }
            public static class LiveMatchAnd { private static readonly int B = FlowLog.Mark("ls4", 5); public static int Ping() => 1; }
            public static class LiveMatchVar { private static readonly int B = FlowLog.Mark("ls5", 6); public static int Ping() => 1; }
            public static class LiveSwitchStmtMatch { private static readonly int B = FlowLog.Mark("ls6", 7); public static int Ping() => 1; }
            public static class LiveForContinue { private static readonly int B = FlowLog.Mark("ls7", 8); public static int Ping() => 1; }
            public static class LiveDoContinue { private static readonly int B = FlowLog.Mark("ls8", 9); public static int Ping() => 1; }
            public static class LiveForFallthrough { private static readonly int B = FlowLog.Mark("ls9", 10); public static int Ping() => 1; }
            public static class LiveDoFallthrough { private static readonly int B = FlowLog.Mark("ls10", 11); public static int Ping() => 1; }

            public class Sample : SmartContract
            {
                public static BigInteger Get()
                {
                    bool runtimeFlag = Runtime.Time >= 0;
                    int runtimeInt = runtimeFlag ? 1 : 2;
                    int acc = 0;

                    // Switch expression constant pattern & guard pruning
                    acc += 1 switch
                    {
                        1 when false => DeadWhenFalse.Ping(),
                        2 or 3 => DeadOrPattern.Ping(),
                        > 1 => DeadRelGt.Ping(),
                        < 1 => DeadRelLt.Ping(),
                        1 when LiveGuardBeforeFalse.Check() && false => DeadGuardAndFalseBody.Ping(),
                        1 when LiveRuntimeGuard.Check() => LiveMatchOr.Ping(),
                        _ => 0
                    };
                    acc += 1 switch
                    {
                        (2 or 3) => DeadOrPattern.Ping(),
                        >= 2 => DeadRelGe.Ping(),
                        <= 0 => DeadRelLe.Ping(),
                        _ => 0
                    };
                    acc += 1 switch
                    {
                        not 1 => DeadNotPattern.Ping(),
                        _ => 0
                    };
                    acc += 1 switch
                    {
                        > 1 and < 5 => DeadAndPattern.Ping(),
                        >= 0 and < 1 => DeadAndPattern.Ping(),
                        _ => 0
                    };
                    acc += 1 switch
                    {
                        2 when DeadGuardOnMiss.Check() => DeadWhenFalse.Ping(),
                        _ => 0
                    };
                    acc += 1 switch
                    {
                        1 when runtimeFlag || true => 1,
                        _ => DeadAfterTrueGuard.Ping()
                    };
                    acc += 1 switch
                    {
                        1 or 2 => 1,
                        _ => DeadAfterTrueGuard.Ping()
                    };
                    acc += 1 switch
                    {
                        2 or 1 => 0,
                        _ => DeadAfterTrueGuard.Ping()
                    };
                    acc += 1 switch
                    {
                        > 0 and < 5 => LiveMatchAnd.Ping(),
                        _ => DeadAfterTrueGuard.Ping()
                    };
                    acc += 1 switch
                    {
                        int v => LiveMatchVar.Ping() + v - 1
                    };
                    acc += ((string?)null) switch
                    {
                        not null => DeadNullRel.Ping(),
                        _ => 0
                    };
                    acc += 'a' switch
                    {
                        > 'b' => DeadCharRel.Ping(),
                        _ => 0
                    };
                    acc += runtimeInt switch
                    {
                        1 when false => DeadRuntimeWhenFalse.Ping(),
                        _ => 0
                    };

                    // Switch statement constant pattern & guard pruning
                    switch (1)
                    {
                        case 1 when false:
                            acc += DeadSwitchStmtArm.Ping();
                            break;
                        case 2 or 3:
                            acc += DeadSwitchStmtArm.Ping();
                            break;
                        case > 1:
                            acc += DeadSwitchStmtArm.Ping();
                            break;
                        case 1 when true:
                            acc += LiveSwitchStmtMatch.Ping();
                            break;
                        default:
                            acc += DeadSwitchStmtArm.Ping();
                            break;
                    }
                    switch (runtimeInt)
                    {
                        case 1 when false:
                            acc += DeadSwitchStmtArm.Ping();
                            break;
                        case int n when n > 0:
                            acc += 1;
                            break;
                    }

                    // Loop continuation reachability (negative)
                    for (int i = 0; i < 10; i += DeadForBreak.Ping())
                    {
                        break;
                    }
                    for (int i = 0; i < 10; i += DeadForNestedContinue.Ping())
                    {
                        for (int j = 0; j < 2; j++)
                        {
                            continue;
                        }
                        break;
                    }
                    for (int i = 0; i < 10; i += DeadForDeadContinue.Ping())
                    {
                        if (false)
                            continue;
                        break;
                    }
                    do
                    {
                        break;
                    }
                    while (DeadDoBreak.Ping() > 0);
                    do
                    {
                        for (int j = 0; j < 2; j++)
                        {
                            continue;
                        }
                        break;
                    }
                    while (DeadDoNestedContinue.Ping() > 0);

                    // Loop continuation reachability (positive: continue and fallthrough)
                    for (int i = 0; i < 1; i += LiveForContinue.Ping())
                    {
                        if (runtimeFlag)
                            continue;
                        break;
                    }
                    int doStep = 0;
                    do
                    {
                        if (doStep++ == 0)
                            continue;
                        break;
                    }
                    while (LiveDoContinue.Ping() < 0);

                    for (int i = 0; i < 1; i += LiveForFallthrough.Ping())
                    {
                        if (!runtimeFlag)
                            break;
                    }
                    do
                    {
                        acc += 1;
                    }
                    while (LiveDoFallthrough.Ping() < 0);

                    BigInteger dead =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "ds1")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds2")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds3")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds4")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds5")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds6")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds7")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds8")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds9")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds10")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds11")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds12")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds13")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds14")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds15")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds16")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds17")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds18")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds19")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ds20");

                    BigInteger live =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "ls1")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls2")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls3")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls4")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls5")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls6")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls7")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls8")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls9")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "ls10");

                    // dead == 0; acc = 1+1+1+1+1+1+1+1 = 8; live = 2+3+4+5+6+7+8+9+10+11 = 65 -> 73
                    return dead * 10000 + acc + live;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(73), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DelegateReachingAssignmentsAndParameterTrackingWorkAccurately(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public static class ReachLog
            {
                public static int Mark(string key, int value)
                {
                    Storage.Put(Storage.CurrentContext, key, value);
                    return value;
                }
            }

            public static class DeadOverwritten { private static readonly int B = ReachLog.Mark("dr1", 1); public static int Ping() => 1; }
            public static class DeadAfterCall { private static readonly int B = ReachLog.Mark("dr2", 1); public static int Ping() => 1; }
            public static class DeadBothBranches { private static readonly int B = ReachLog.Mark("dr3", 1); public static int Ping() => 1; }
            public static class DeadAfterLoop { private static readonly int B = ReachLog.Mark("dr4", 1); public static int Ping() => 1; }
            public static class DeadSwitchOverwritten { private static readonly int B = ReachLog.Mark("dr5", 1); public static int Ping() => 1; }
            public static class DeadParamPositional { private static readonly int B = ReachLog.Mark("dr6", 1); public static int Ping() => 1; }
            public static class DeadParamNamed { private static readonly int B = ReachLog.Mark("dr7", 1); public static int Ping() => 1; }
            public static class DeadParamLocal { private static readonly int B = ReachLog.Mark("dr8", 1); public static int Ping() => 1; }
            public static class DeadParamForwarded { private static readonly int B = ReachLog.Mark("dr9", 1); public static int Ping() => 1; }
            public static class DeadParamReturned { private static readonly int B = ReachLog.Mark("dr10", 1); public static int Ping() => 1; }
            public static class DeadParamVirtual { private static readonly int B = ReachLog.Mark("dr11", 1); public static int Ping() => 1; }
            public static class DeadParamCtor { private static readonly int B = ReachLog.Mark("dr12", 1); public static int Ping() => 1; }
            public static class DeadParamOverwritten { private static readonly int B = ReachLog.Mark("dr13", 1); public static int Ping() => 1; }
            public static class DeadDiscard { private static readonly int B = ReachLog.Mark("dr14", 1); public static int Ping() => 1; }
            public static class DeadNullCheckOnly { private static readonly int B = ReachLog.Mark("dr15", 1); public static int Ping() => 1; }

            public static class LiveOverwritten { private static readonly int B = ReachLog.Mark("lr1", 2); public static int Ping() => 1; }
            public static class LiveBeforeDeadAssign { private static readonly int B = ReachLog.Mark("lr2", 3); public static int Ping() => 1; }
            public static class LiveBranchKeep { private static readonly int B = ReachLog.Mark("lr3", 4); public static int Ping() => 1; }
            public static class LiveBranchReplace { private static readonly int B = ReachLog.Mark("lr4", 5); public static int Ping() => 1; }
            public static class LiveIfTrue { private static readonly int B = ReachLog.Mark("lr5", 6); public static int Ping() => 1; }
            public static class LiveIfFalse { private static readonly int B = ReachLog.Mark("lr6", 7); public static int Ping() => 1; }
            public static class LiveForFirst { private static readonly int B = ReachLog.Mark("lr7", 8); public static int Ping() => 1; }
            public static class LiveForSecond { private static readonly int B = ReachLog.Mark("lr8", 9); public static int Ping() => 1; }
            public static class LiveWhileFirst { private static readonly int B = ReachLog.Mark("lr9", 10); public static int Ping() => 1; }
            public static class LiveWhileSecond { private static readonly int B = ReachLog.Mark("lr10", 11); public static int Ping() => 1; }
            public static class LiveDoFirst { private static readonly int B = ReachLog.Mark("lr11", 12); public static int Ping() => 1; }
            public static class LiveDoSecond { private static readonly int B = ReachLog.Mark("lr12", 13); public static int Ping() => 1; }
            public static class LiveSwitch1 { private static readonly int B = ReachLog.Mark("lr13", 14); public static int Ping() => 1; }
            public static class LiveSwitch2 { private static readonly int B = ReachLog.Mark("lr14", 15); public static int Ping() => 1; }
            public static class LiveTryFirst { private static readonly int B = ReachLog.Mark("lr15", 16); public static int Ping() => 1; }
            public static class LiveTrySecond { private static readonly int B = ReachLog.Mark("lr16", 17); public static int Ping() => 1; }
            public static class LiveParamPositional { private static readonly int B = ReachLog.Mark("lr17", 18); public static int Ping() => 1; }
            public static class LiveParamNamed { private static readonly int B = ReachLog.Mark("lr18", 19); public static int Ping() => 1; }
            public static class LiveParamLocal { private static readonly int B = ReachLog.Mark("lr19", 20); public static int Ping() => 1; }
            public static class LiveParamForwarded { private static readonly int B = ReachLog.Mark("lr20", 21); public static int Ping() => 1; }
            public static class LiveParamReturned { private static readonly int B = ReachLog.Mark("lr21", 22); public static int Ping() => 1; }
            public static class LiveParamVirtual { private static readonly int B = ReachLog.Mark("lr22", 23); public static int Ping() => 1; }
            public static class LiveParamCtor { private static readonly int B = ReachLog.Mark("lr23", 24); public static int Ping() => 1; }
            public static class LiveParamOverrideBody { private static readonly int B = ReachLog.Mark("lr24", 25); public static int Ping() => 1; }
            public static class LiveHigherOrder { private static readonly int B = ReachLog.Mark("lr25", 26); public static int Ping() => 1; }
            public static class LiveCapturedBefore { private static readonly int B = ReachLog.Mark("lr26", 27); public static int Ping() => 1; }
            public static class LiveCapturedAfter { private static readonly int B = ReachLog.Mark("lr27", 28); public static int Ping() => 1; }
            public static class LiveTernaryA { private static readonly int B = ReachLog.Mark("lr28", 29); public static int Ping() => 1; }
            public static class LiveTernaryB { private static readonly int B = ReachLog.Mark("lr29", 30); public static int Ping() => 1; }
            public static class LiveCoalesce { private static readonly int B = ReachLog.Mark("lr30", 31); public static int Ping() => 1; }

            public class BaseRunner
            {
                public virtual int Run(Func<int> a, Func<int> b) => 0;
            }

            public class DerivedRunner : BaseRunner
            {
                public override int Run(Func<int> a, Func<int> b) => a();
            }

            public class DelegateBox
            {
                private readonly Func<int> _live;
                public DelegateBox(Func<int> live, Func<int> dead)
                {
                    _live = live;
                }
                public int Call() => _live();
            }

            public class Sample : SmartContract
            {
                private static int Use(Func<int> a, Func<int> b) => a();
                private static int Forward(Func<int> x, Func<int> y) => Use(y, x);
                private static Func<int> PickFirst(Func<int> a, Func<int> b) => a;
                private static int Apply(Func<int> cb) => cb();
                private static int OverwriteParam(Func<int> a)
                {
                    a = () => LiveParamOverrideBody.Ping();
                    return a();
                }

                public static BigInteger Get()
                {
                    bool runtimeFlag = Runtime.Time >= 0;
                    int runtimeInt = runtimeFlag ? 1 : 2;
                    int acc = 0;

                    // 1. Overwritten delegate local: DeadOverwritten must not run.
                    Func<int> f1 = () => DeadOverwritten.Ping();
                    f1 = () => LiveOverwritten.Ping();
                    acc += f1();

                    // 2. Assignment after last call: DeadAfterCall must not run.
                    Func<int> f2 = () => LiveBeforeDeadAssign.Ping();
                    acc += f2();
                    f2 = () => DeadAfterCall.Ping();

                    // 3. Single-sided conditional branch: both LiveBranchKeep and LiveBranchReplace may reach call.
                    Func<int> f3 = () => LiveBranchKeep.Ping();
                    if (!runtimeFlag)
                        f3 = () => LiveBranchReplace.Ping();
                    acc += f3();

                    // 4. Both branches overwrite: DeadBothBranches must not run; both branch targets must run.
                    Func<int> f4 = () => DeadBothBranches.Ping();
                    if (runtimeFlag)
                        f4 = () => LiveIfTrue.Ping();
                    else
                        f4 = () => LiveIfFalse.Ping();
                    acc += f4();

                    // 5. Loop reassignment (for / while / do) + assignment after loop.
                    Func<int> fFor = () => LiveForFirst.Ping();
                    for (int i = 0; i < 2; i++)
                    {
                        acc += fFor();
                        fFor = () => LiveForSecond.Ping();
                    }
                    fFor = () => DeadAfterLoop.Ping();

                    Func<int> fWhile = () => LiveWhileFirst.Ping();
                    int w = 0;
                    while (w < 2)
                    {
                        acc += fWhile();
                        fWhile = () => LiveWhileSecond.Ping();
                        w++;
                    }

                    Func<int> fDo = () => LiveDoFirst.Ping();
                    int d = 0;
                    do
                    {
                        acc += fDo();
                        fDo = () => LiveDoSecond.Ping();
                        d++;
                    }
                    while (d < 2);

                    // 6. Switch overwriting on all paths.
                    Func<int> fSwitch = () => DeadSwitchOverwritten.Ping();
                    switch (runtimeInt)
                    {
                        case 1:
                            fSwitch = () => LiveSwitch1.Ping();
                            break;
                        default:
                            fSwitch = () => LiveSwitch2.Ping();
                            break;
                    }
                    acc += fSwitch();

                    // 7. Try/catch conservative throw environment.
                    Func<int> fTry = () => LiveTryFirst.Ping();
                    try
                    {
                        if (!runtimeFlag)
                            throw new Exception("boom");
                        fTry = () => LiveTrySecond.Ping();
                    }
                    catch
                    {
                        acc += fTry();
                    }
                    finally
                    {
                        acc += fTry();
                    }

                    // 8. Parameter-index tracking: positional, named, locals, forwarding, escaped return, virtual, ctor, overwritten param.
                    acc += Use(() => LiveParamPositional.Ping(), () => DeadParamPositional.Ping());
                    acc += Use(b: () => DeadParamNamed.Ping(), a: () => LiveParamNamed.Ping());

                    Func<int> localLive = () => LiveParamLocal.Ping();
                    Func<int> localDead = () => DeadParamLocal.Ping();
                    acc += Use(localLive, localDead);

                    acc += Forward(() => DeadParamForwarded.Ping(), () => LiveParamForwarded.Ping());
                    acc += PickFirst(() => LiveParamReturned.Ping(), () => DeadParamReturned.Ping())();

                    BaseRunner runner = new DerivedRunner();
                    acc += runner.Run(() => LiveParamVirtual.Ping(), () => DeadParamVirtual.Ping());

                    DelegateBox box = new DelegateBox(() => LiveParamCtor.Ping(), () => DeadParamCtor.Ping());
                    acc += box.Call();

                    acc += OverwriteParam(() => DeadParamOverwritten.Ping());

                    // 9. Method group passed as higher-order delegate still triggers its argument's initializer.
                    Func<Func<int>, int> higher = Apply;
                    acc += higher(() => LiveHigherOrder.Ping());

                    // 10. Captured local in lambda preserves all assignments soundly.
                    Func<int> captured = () => LiveCapturedBefore.Ping();
                    Func<int> invokeCaptured = () => captured();
                    captured = () => LiveCapturedAfter.Ping();
                    acc += invokeCaptured();

                    // 11. Ternary, coalesce, discard, and null-check without invocation.
                    Func<int> ternary = runtimeFlag ? () => LiveTernaryA.Ping() : () => LiveTernaryB.Ping();
                    acc += ternary();

                    Func<int>? nullable = null;
                    acc += (nullable ?? (() => LiveCoalesce.Ping()))();

                    _ = (Func<int>)(() => DeadDiscard.Ping());
                    Func<int>? onlyChecked = () => DeadNullCheckOnly.Ping();
                    if (onlyChecked != null && onlyChecked is not null)
                        acc += 0;

                    BigInteger dead =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "dr1")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr2")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr3")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr4")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr5")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr6")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr7")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr8")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr9")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr10")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr11")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr12")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr13")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr14")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "dr15");

                    BigInteger live =
                        (BigInteger)Storage.Get(Storage.CurrentContext, "lr1")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr2")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr3")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr4")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr5")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr6")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr7")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr8")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr9")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr10")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr11")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr12")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr13")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr14")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr15")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr16")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr17")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr18")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr19")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr20")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr21")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr22")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr23")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr24")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr25")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr26")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr27")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr28")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr29")
                        + (BigInteger)Storage.Get(Storage.CurrentContext, "lr30");

                    // dead == 0; acc = 24; live = sum(2..31) - lr26 (27, overwritten captured local) = 468 -> 492
                    return dead * 10000 + acc + live;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(492), contract.Get());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "break")]
    [DataRow(CompilationOptions.OptimizationType.None, "continue")]
    [DataRow(CompilationOptions.OptimizationType.None, "straight")]
    [DataRow(CompilationOptions.OptimizationType.None, "literal")]
    [DataRow(CompilationOptions.OptimizationType.None, "loop")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "break")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "continue")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "straight")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "literal")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "loop")]
    [DataRow(CompilationOptions.OptimizationType.All, "break")]
    [DataRow(CompilationOptions.OptimizationType.All, "continue")]
    [DataRow(CompilationOptions.OptimizationType.All, "straight")]
    [DataRow(CompilationOptions.OptimizationType.All, "literal")]
    [DataRow(CompilationOptions.OptimizationType.All, "loop")]
    public void TryFinallyDelegateAssignmentsPropagateAcrossJumpExits(
        CompilationOptions.OptimizationType optimization, string path)
    {
        var statement = path switch
        {
            "break" => "while (true) { try { break; } finally { f = () => B.Read(); } }",
            "continue" => "int i = 0; while (i < 1) { try { i++; continue; } finally { f = () => B.Read(); } }",
            "straight" => "try { } finally { f = () => B.Read(); }",
            "loop" => "while (true) { f = () => B.Read(); break; }",
            "literal" => "while (true) { try { break; } finally { f = () => 7; } }",
            _ => throw new ArgumentException(nameof(path))
        };
        string src = $$"""
            using Neo.SmartContract.Framework;
            using System;
            public class A { public static int N = 5; public static int Read() => N; }
            public class B { public static int N = 7; public static int Read() => N; }
            public class Contract : SmartContract
            {
                public static int Get()
                {
                    Func<int> f = () => A.Read();
                    {{statement}}
                    return f() + 1;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}/{path}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<StaticInitializerContract>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(8, actual);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void NestedTryFinallyAndCatchJumpExitsPreserveStaticInitializers(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using System;

            public class InitA { public static int N = 1; public static int Read() => N; }
            public class InitB { public static int N = 2; public static int Read() => N; }
            public class InitC { public static int N = 3; public static int Read() => N; }
            public class InitD { public static int N = 4; public static int Read() => N; }
            public class InitE { public static int N = 5; public static int Read() => N; }
            public class InitF { public static int N = 6; public static int Read() => N; }
            public class InitG { public static int N = 7; public static int Read() => N; }
            public class InitH { public static int N = 8; public static int Read() => N; }
            public class InitI { public static int N = 9; public static int Read() => N; }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    int total = 0;

                    // 1. Nested try/finally break where outer finally does not overwrite inner finally.
                    Func<int> f1;
                    while (true)
                    {
                        try
                        {
                            try { break; }
                            finally { f1 = () => InitB.Read(); }
                        }
                        finally { _ = 0; }
                    }
                    total += f1(); // 2

                    // 2. Nested try/finally continue where outer finally assigns delegate.
                    Func<int> f2 = () => InitA.Read();
                    for (int i = 0; i < 1; i++)
                    {
                        try
                        {
                            try { continue; }
                            finally { f2 = () => InitA.Read(); }
                        }
                        finally { f2 = () => InitC.Read(); }
                    }
                    total += f2(); // 3

                    // 3. Catch break through finally.
                    Func<int> f3 = () => InitA.Read();
                    while (true)
                    {
                        try { throw new Exception("x"); }
                        catch { break; }
                        finally { f3 = () => InitD.Read(); }
                    }
                    total += f3(); // 4

                    // 4. Catch continue through finally inside do/while.
                    Func<int> f4 = () => InitA.Read();
                    int d = 0;
                    do
                    {
                        d++;
                        try { throw new Exception("y"); }
                        catch { continue; }
                        finally { f4 = () => InitE.Read(); }
                    }
                    while (d < 1);
                    total += f4(); // 5

                    // 5. Switch break through try/finally.
                    Func<int> f5 = () => InitA.Read();
                    switch (d)
                    {
                        case 1:
                            try { break; }
                            finally { f5 = () => InitF.Read(); }
                        default:
                            break;
                    }
                    total += f5(); // 6

                    // 6. Foreach break through try/finally.
                    Func<int> f6 = () => InitA.Read();
                    int[] arr = new int[] { 10 };
                    foreach (int item in arr)
                    {
                        try { break; }
                        finally { f6 = () => InitG.Read(); }
                    }
                    total += f6(); // 7

                    // 7. Catch assigns before rethrow; finally invokes delegate.
                    Func<int> f7 = () => InitA.Read();
                    try
                    {
                        try { throw new Exception("z"); }
                        catch
                        {
                            f7 = () => InitH.Read();
                            throw;
                        }
                        finally
                        {
                            total += f7(); // 8
                        }
                    }
                    catch
                    {
                    }

                    // 8. Non-falling-through finally still invokes delegate from break path.
                    Func<int> f8 = () => InitA.Read();
                    try
                    {
                        while (true)
                        {
                            try
                            {
                                f8 = () => InitI.Read();
                                break;
                            }
                            finally
                            {
                                total += f8(); // 9
                                throw new Exception("stop");
                            }
                        }
                    }
                    catch
                    {
                    }

                    // 2 + 3 + 4 + 5 + 6 + 7 + 8 + 9 = 44
                    return total;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<StaticInitializerContract>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(44, actual);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void BackwardGotoDelegateAssignmentPreservesStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class InitA
            {
                public static int N = 42;
                public static int Read() => N;
            }

            public class UnusedInit
            {
                public static int M = Mark();
                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "unused_goto", 1);
                    return 1;
                }
                public static int Read() => M;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    Func<int> unused = () => UnusedInit.Read();
                    Func<int> f = () => 0;
                    int i = 0;
                next:
                    if (i == 1) return f() + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "unused_goto");
                    i++;
                    f = () => InitA.Read();
                    goto next;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<StaticInitializerContract>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(42, actual);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void NestedGotoAndSwitchGotoCasePropagateDelegateInitializers(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class InitNested { public static int N = 1; public static int Read() => N; }
            public class InitTryExit { public static int N = 2; public static int Read() => N; }
            public class InitTryInternal { public static int N = 4; public static int Read() => N; }
            public class InitGotoCase { public static int N = 8; public static int Read() => N; }
            public class InitGotoDefault { public static int N = 16; public static int Read() => N; }
            public class InitSwitchTryFinally { public static int N = 32; public static int Read() => N; }
            public class InitDeadSwitchCase
            {
                public static int N = Mark();
                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "dead_sw_case", 1000);
                    return 1000;
                }
                public static int Read() => N;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    int total = 0;

                    // 1. Nested-block backward goto.
                    Func<int> f1 = () => 0;
                    int i1 = 0;
                nestedLoop:
                    if (i1 == 1)
                    {
                        total += f1(); // 1
                    }
                    else
                    {
                        {
                            i1++;
                            f1 = () => InitNested.Read();
                            goto nestedLoop;
                        }
                    }

                    // 2. Goto exiting try/finally where finally assigns delegate.
                    Func<int> f2 = () => 0;
                    try
                    {
                        goto afterTry;
                    }
                    finally
                    {
                        f2 = () => InitTryExit.Read();
                    }
                afterTry:
                    total += f2(); // 2

                    // 3. Backward goto staying inside try block (does not exit try).
                    Func<int> f3 = () => 0;
                    int i3 = 0;
                    try
                    {
                    insideTry:
                        if (i3 == 1)
                        {
                            total += f3(); // 4
                        }
                        else
                        {
                            i3++;
                            f3 = () => InitTryInternal.Read();
                            goto insideTry;
                        }
                    }
                    finally
                    {
                        _ = 0;
                    }

                    // 4. Backward goto case inside switch (plus uninvoked case delegate pruned).
                    Func<int> f4 = () => 0;
                    int step4 = 2;
                    switch (step4)
                    {
                        case 1:
                            total += f4(); // 8
                            break;
                        case 2:
                            f4 = () => InitGotoCase.Read();
                            goto case 1;
                        case 3:
                            f4 = () => InitDeadSwitchCase.Read();
                            return -1;
                    }

                    // 5. Backward goto default inside switch.
                    Func<int> f5 = () => 0;
                    int step5 = 1;
                    switch (step5)
                    {
                        default:
                            total += f5(); // 16
                            break;
                        case 1:
                            f5 = () => InitGotoDefault.Read();
                            goto default;
                    }

                    // 6. Goto case exiting try/finally inside switch.
                    Func<int> f6 = () => 0;
                    int step6 = 2;
                    switch (step6)
                    {
                        case 1:
                            total += f6(); // 32
                            break;
                        case 2:
                            try
                            {
                                goto case 1;
                            }
                            finally
                            {
                                f6 = () => InitSwitchTryFinally.Read();
                            }
                    }

                    // 1 + 2 + 4 + 8 + 16 + 32 = 63, dead_sw_case == 0
                    return total + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "dead_sw_case");
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<StaticInitializerContract>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(63, actual);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, 8)]
    [DataRow(CompilationOptions.OptimizationType.None, 9)]
    [DataRow(CompilationOptions.OptimizationType.None, 10)]
    [DataRow(CompilationOptions.OptimizationType.Basic, 8)]
    [DataRow(CompilationOptions.OptimizationType.Basic, 9)]
    [DataRow(CompilationOptions.OptimizationType.Basic, 10)]
    [DataRow(CompilationOptions.OptimizationType.All, 8)]
    [DataRow(CompilationOptions.OptimizationType.All, 9)]
    [DataRow(CompilationOptions.OptimizationType.All, 10)]
    public void LoopDelegateShiftChainsConvergeBeyondEightIterations(
        CompilationOptions.OptimizationType optimization, int chainLength)
    {
        var decls = new System.Text.StringBuilder();
        var shifts = new System.Text.StringBuilder();
        for (int i = 0; i < chainLength; i++)
            decls.AppendLine($"            Func<int> f{i} = () => 0;");
        decls.AppendLine($"            Func<int> f{chainLength} = () => InitA.Read();");
        for (int i = 0; i < chainLength; i++)
            shifts.AppendLine($"                f{i} = f{i + 1};");

        string src = $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class InitA
            {
                public static int N = 42;
                public static int Read() => N;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
            {{decls}}
                    for (int i = 0; i < {{chainLength}}; i++)
                    {
            {{shifts}}
                    }
                    return f0();
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}/{chainLength}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<StaticInitializerContract>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(42, actual);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "loop")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "loop")]
    [DataRow(CompilationOptions.OptimizationType.All, "loop")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "do")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "goto")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "switch")]
    public void FixpointIterationCapFallbackPreservesRequiredStaticInitializer(
        CompilationOptions.OptimizationType optimization, string kind)
    {
        const int chainLength = 66;
        var decls = new System.Text.StringBuilder();
        var shifts = new System.Text.StringBuilder();
        for (int i = 0; i < chainLength; i++)
            decls.AppendLine($"            Func<int> f{i} = () => 0;");
        decls.AppendLine($"            Func<int> f{chainLength} = () => InitA.Read();");
        for (int i = 0; i < chainLength; i++)
            shifts.AppendLine($"                f{i} = f{i + 1};");

        string loopBody = kind switch
        {
            "loop" => $$"""
                    for (int i = 0; i < {{chainLength}}; i++)
                    {
            {{shifts}}
                    }
                    return f0() + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "unused_cap");
            """,
            "do" => $$"""
                    int i = 0;
                    do
                    {
            {{shifts}}
                        i++;
                    }
                    while (i < {{chainLength}});
                    return f0() + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "unused_cap");
            """,
            "goto" => $$"""
                    int i = 0;
                shiftLoop:
                    if (i == {{chainLength}}) return f0();
            {{shifts}}
                    i++;
                    goto shiftLoop;
            """,
            "switch" => $$"""
                    int i = 0;
                    switch (0)
                    {
                        case 0:
                            if (i == {{chainLength}}) break;
            {{shifts}}
                            i++;
                            goto case 0;
                    }
                    return f0() + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "unused_cap");
            """,
            _ => throw new ArgumentException(nameof(kind))
        };

        string src = $$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class InitA
            {
                public static int N = 42;
                public static int Read() => N;
            }

            public class UnusedCap
            {
                public static int M = Mark();
                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "unused_cap", 100);
                    return 100;
                }
                public static int Read() => M;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    Func<int> unused = () => UnusedCap.Read();
            {{decls}}
            {{loopBody}}
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}/{kind}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<StaticInitializerContract>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(42, actual);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GotoOverwriteBeforeForwardGotoSkipsOverwrittenStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class Helper
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag", 99); return 42; }
                public static int Ping() => Seed;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    Func<int> f = Helper.Ping;
                    f = () => 1;
                    int n = f();
                    if (n == 1) goto done;
                    n = 2;
                done:
                    return n + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual<BigInteger?>(1, contract.Get());
        Assert.IsFalse(contract.Storage.Contains("flag"));
        Assert.IsTrue(contract.Storage.Get("flag").IsEmpty);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GotoOverwriteBeforeBackwardGotoBeforeCallPreservesStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;

            public class InitA
            {
                public static int N = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag", 99); return 42; }
                public static int Read() => N;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    Func<int> f = () => 0;
                    int i = 0;
                next:
                    if (i == 1) return f();
                    i++;
                    f = () => InitA.Read();
                    goto next;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual<BigInteger?>(42, contract.Get());
        Assert.IsTrue(contract.Storage.Contains("flag"));
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GotoOverwriteAfterLabelBeforeBackwardGotoSkipsOverwrittenStaticInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class Helper
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag", 99); return 42; }
                public static int Ping() => Seed;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    Func<int> f = Helper.Ping;
                    int i = 0;
                loop:
                    f = () => 1;
                    int n = f();
                    if (i++ == 0) goto loop;
                    return n + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual<BigInteger?>(1, contract.Get());
        Assert.IsFalse(contract.Storage.Contains("flag"));
        Assert.IsTrue(contract.Storage.Get("flag").IsEmpty);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, true, 141)]
    [DataRow(CompilationOptions.OptimizationType.None, false, 100)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true, 141)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false, 100)]
    [DataRow(CompilationOptions.OptimizationType.All, true, 141)]
    [DataRow(CompilationOptions.OptimizationType.All, false, 100)]
    public void GotoJumpingOverOverwritePreservesStaticInitializer(
        CompilationOptions.OptimizationType optimization, bool flag, int expected)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class Helper
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag", 99); return 42; }
                public static int Ping() => Seed;
            }

            public class Contract : SmartContract
            {
                public static int Run(bool flag)
                {
                    Func<int> f = Helper.Ping;
                    if (flag) goto call;
                    f = () => 1;
                call:
                    return f() + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}/{flag}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var contract = engine.Deploy<StaticInitializerFlagContract>(nef, manifest);
        Assert.AreEqual<BigInteger?>(expected, contract.Run(flag));
        Assert.IsTrue(contract.Storage.Contains("flag"));
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GotoDeadFallthroughAndSwitchCaseOverwritePreserveSoundnessAndPrecision(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class Helper
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag", 99); return 42; }
                public static int Ping() => Seed;
            }

            public class LiveInTry { public static int N = 8; public static int Read() => N; }
            public class LiveInSwitchLabel { public static int N = 16; public static int Read() => N; }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    bool runtimeFlag = Runtime.Time >= 0;
                    int total = 0;

                    // 1. Dead fallthrough after non-falling-through if/else must not leak Helper.Ping into done1.
                    Func<int> f1 = Helper.Ping;
                    if (runtimeFlag)
                    {
                        f1 = () => 1;
                        goto done1;
                    }
                    else
                    {
                        return -1;
                    }
                done1:
                    total += f1(); // 1

                    // 2. Unconditional goto skips dead overwrite before label.
                    Func<int> f2 = Helper.Ping;
                    f2 = () => 2;
                    goto afterDead;
                    f2 = Helper.Ping;
                afterDead:
                    total += f2(); // 2

                    // 3. Switch with goto case after overwrite must not revive Helper.Ping.
                    Func<int> f3 = Helper.Ping;
                    f3 = () => 4;
                    int step = runtimeFlag ? 2 : 1;
                    switch (step)
                    {
                        case 1:
                            total += f3(); // 4
                            break;
                        case 2:
                            goto case 1;
                    }

                    // 4. Goto inside try block across dead return propagates delegate into catch.
                    Func<int> fTry = () => 0;
                    try
                    {
                        fTry = () => LiveInTry.Read();
                        goto inTry;
                        return -2;
                    inTry:
                        throw new Exception("boom");
                    }
                    catch
                    {
                        total += fTry(); // 8
                    }

                    // 5. Cross-section labeled goto inside switch revives label after return.
                    Func<int> fSwitchLbl = Helper.Ping;
                    switch (step)
                    {
                        case 2:
                            fSwitchLbl = () => LiveInSwitchLabel.Read();
                            goto switchTarget;
                        default:
                            return -3;
                        switchTarget:
                            total += fSwitchLbl(); // 16
                            break;
                    }

                    // 1 + 2 + 4 + 8 + 16 = 31; flag must not be written.
                    return total + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual<BigInteger?>(31, contract.Get());
        Assert.IsFalse(contract.Storage.Contains("flag"));
        Assert.IsTrue(contract.Storage.Get("flag").IsEmpty);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void TryFinallyNormalOverwriteDoesNotLeakPreTryDelegate(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class Helper
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag", 99); return 42; }
                public static int Ping() => Seed;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    int total = 0;

                    Func<int> f1 = Helper.Ping;
                    try
                    {
                        f1 = () => 1;
                    }
                    finally
                    {
                    }
                    total += f1(); // 1

                    int delta = 0;
                    Func<int> f2 = Helper.Ping;
                    try
                    {
                        f2 = () => 2;
                    }
                    finally
                    {
                        delta++;
                    }
                    total += f2() + (delta - 1); // 2

                    Func<int> f3 = Helper.Ping;
                    try
                    {
                        f3 = () => 4;
                    }
                    catch
                    {
                        f3 = () => 8;
                    }
                    finally
                    {
                    }
                    total += f3(); // 4

                    // 1 + 2 + 4 = 7; flag must not be written.
                    return total + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag");
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual<BigInteger?>(7, contract.Get());
        Assert.IsFalse(contract.Storage.Contains("flag"));
        Assert.IsTrue(contract.Storage.Get("flag").IsEmpty);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void TryFinallyExceptionAndNestedPathsPreserveLiveDelegateInitializer(
        CompilationOptions.OptimizationType optimization)
    {
        string src = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public class HelperExceptionFinally
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag1", 10); return 1; }
                public static int Ping() => Seed;
            }

            public class HelperNestedFinally
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag2", 20); return 2; }
                public static int Ping() => Seed;
            }

            public class HelperUnusedReturnTry
            {
                public static int Seed = InitSeed();
                private static int InitSeed() { Storage.Put(Storage.CurrentContext, "flag3", 99); return 4; }
                public static int Ping() => Seed;
            }

            public class Contract : SmartContract
            {
                private static int ReturnFromTry()
                {
                    Func<int> f = HelperUnusedReturnTry.Ping;
                    try
                    {
                        f = () => 8;
                        return f();
                    }
                    finally
                    {
                    }
                }

                public static int Run(bool flag)
                {
                    int total = 0;

                    Func<int> f1 = HelperExceptionFinally.Ping;
                    try
                    {
                        try
                        {
                            if (flag)
                                throw new Exception("boom");
                            f1 = () => 100;
                        }
                        finally
                        {
                            total += f1();
                        }
                    }
                    catch
                    {
                    }

                    Func<int> f2 = () => 0;
                    try
                    {
                        try
                        {
                            throw new Exception("inner");
                        }
                        finally
                        {
                            f2 = HelperNestedFinally.Ping;
                        }
                    }
                    catch
                    {
                        total += f2();
                    }

                    total += ReturnFromTry();
                    return total
                        + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag1")
                        + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag2")
                        + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "flag3");
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();

        var engineTrue = new TestEngine(true) { Fee = 200_00000000 };
        var contractTrue = engineTrue.Deploy<StaticInitializerFlagContract>(nef, manifest);
        // 1 (HelperExceptionFinally.Ping) + 2 (HelperNestedFinally.Ping) + 8 (ReturnFromTry) + 10 + 20 + 0 = 41
        Assert.AreEqual<BigInteger?>(41, contractTrue.Run(true));
        Assert.IsTrue(contractTrue.Storage.Contains("flag1"));
        Assert.IsTrue(contractTrue.Storage.Contains("flag2"));
        Assert.IsFalse(contractTrue.Storage.Contains("flag3"));

        var engineFalse = new TestEngine(true) { Fee = 200_00000000 };
        var contractFalse = engineFalse.Deploy<StaticInitializerFlagContract>(nef, manifest);
        // 100 + 2 + 8 + 10 + 20 + 0 = 140
        Assert.AreEqual<BigInteger?>(140, contractFalse.Run(false));
        Assert.IsFalse(contractFalse.Storage.Contains("flag3"));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "int[][][][][][][]")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "int[][][][][][][]")]
    [DataRow(CompilationOptions.OptimizationType.All, "int[][][][][][][]")]
    [DataRow(CompilationOptions.OptimizationType.None, "int[][][][][][][][]")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "int[][][][][][][][]")]
    [DataRow(CompilationOptions.OptimizationType.All, "int[][][][][][][][]")]
    public void DeepClosedGenericStaticFieldInitializes(CompilationOptions.OptimizationType optimization, string typeArg)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper<T>
            {
                public static readonly int Boot = Mark();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                public static BigInteger Get() => Helper<{{typeArg}}>.Boot;
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization} {typeArg}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(99), contract.Get());
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DeepGenericStaticFieldForwardedThroughGenericMethodInitializes(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper<T>
            {
                public static readonly int Boot = Mark();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                private static int Read<T>() => Helper<T>.Boot;
                public static BigInteger Get() => Read<int[][][][][][][][]>();
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(99), contract.Get());
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span));
    }

    [TestMethod]
    public void PolymorphicRecursiveStaticInitializerReportsDiagnostic()
    {
        var options = TestHelper.CreateDefaultOptions();
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public static class Loop<T>
            {
                public static readonly int Boot = Loop<T[]>.Boot;
            }

            public class Contract : SmartContract
            {
                public static BigInteger Get() => Loop<int>.Boot;
            }
            """, options);
        Assert.IsFalse(context.Success);
        Assert.IsTrue(
            context.Diagnostics.Any(d => d.Id == DiagnosticId.SyntaxNotSupported),
            $"Expected {DiagnosticId.SyntaxNotSupported}, got: {string.Join(Environment.NewLine, context.Diagnostics)}");
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void FiniteGenericCallChainBeyondDepthLimitInitializes(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper<T>
            {
                public static readonly int Boot = Mark();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                private static int Read0<T>() => Read1<T[]>();
                private static int Read1<T>() => Read2<T[]>();
                private static int Read2<T>() => Read3<T[]>();
                private static int Read3<T>() => Read4<T[]>();
                private static int Read4<T>() => Read5<T[]>();
                private static int Read5<T>() => Read6<T[]>();
                private static int Read6<T>() => Read7<T[]>();
                private static int Read7<T>() => Read8<T[]>();
                private static int Read8<T>() => Read9<T[]>();
                private static int Read9<T>() => Helper<T>.Boot;
                public static BigInteger Get() => Read0<int>();
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(99), contract.Get());
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span));
    }

    [TestMethod]
    public void PolymorphicRecursiveGenericMethodReachingStaticFieldReportsDiagnostic()
    {
        var options = TestHelper.CreateDefaultOptions();
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public static class Helper<T>
            {
                public static readonly int Boot = Mark();

                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
            }

            public class Contract : SmartContract
            {
                private static int Boom<T>(int n) => n <= 0 ? Helper<T>.Boot : Boom<T[]>(n - 1);
                public static BigInteger Get() => Boom<int>(10);
            }
            """, options);
        Assert.IsFalse(context.Success, "Expected compilation failure for polymorphic recursion reaching a generic static field.");
        Assert.IsTrue(
            context.Diagnostics.Any(d => d.Id == DiagnosticId.SyntaxNotSupported),
            $"Expected {DiagnosticId.SyntaxNotSupported}, got: {string.Join(Environment.NewLine, context.Diagnostics)}");
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "saved = Dead(); saved = Live(); return saved();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "saved = Dead(); saved = Live(); return saved();")]
    [DataRow(CompilationOptions.OptimizationType.All, "saved = Dead(); saved = Live(); return saved();")]
    [DataRow(CompilationOptions.OptimizationType.None, "saved = Live(); int x = saved(); saved = Dead(); return x;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "saved = Live(); int x = saved(); saved = Dead(); return x;")]
    [DataRow(CompilationOptions.OptimizationType.All, "saved = Live(); int x = saved(); saved = Dead(); return x;")]
    [DataRow(CompilationOptions.OptimizationType.None, "saved = Dead(); other = Live(); return other();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "saved = Dead(); other = Live(); return other();")]
    [DataRow(CompilationOptions.OptimizationType.All, "saved = Dead(); other = Live(); return other();")]
    [DataRow(CompilationOptions.OptimizationType.None, "Saved = Dead(); Saved = Live(); return Saved();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "Saved = Dead(); Saved = Live(); return Saved();")]
    [DataRow(CompilationOptions.OptimizationType.All, "Saved = Dead(); Saved = Live(); return Saved();")]
    [DataRow(CompilationOptions.OptimizationType.None, "var f = Dead(); Func<int> g = () => f(); f = Live(); return g();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "var f = Dead(); Func<int> g = () => f(); f = Live(); return g();")]
    [DataRow(CompilationOptions.OptimizationType.All, "var f = Dead(); Func<int> g = () => f(); f = Live(); return g();")]
    [DataRow(CompilationOptions.OptimizationType.None, "var fs = new Func<int>[] { Live(), Dead() }; return fs[0]();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "var fs = new Func<int>[] { Live(), Dead() }; return fs[0]();")]
    [DataRow(CompilationOptions.OptimizationType.All, "var fs = new Func<int>[] { Live(), Dead() }; return fs[0]();")]
    [DataRow(CompilationOptions.OptimizationType.None, "return Choose(true, Live(), Dead())();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "return Choose(true, Live(), Dead())();")]
    [DataRow(CompilationOptions.OptimizationType.All, "return Choose(true, Live(), Dead())();")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { if (false) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { if (false) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { if (false) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { while (false) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { while (false) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { while (false) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { for (int i = 0; false; i++) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (int i = 0; false; i++) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { for (int i = 0; false; i++) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (; false;) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "int i; try { for (i = 0; false; i++) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { } while (false); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { while (true) break; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (; true; Helper.Ping()) break; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (;; Helper.Ping()) return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { break; } while (Helper.Ping() > 0 && false); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { return 1; } while (Helper.Ping() > 0); } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { if (false) continue; break; } while (Helper.Ping() > 0); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { outer: do { do { continue outer; } while (Helper.Ping() < 0); } while (false); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "outer: do { while (true) { break outer; } } while (Helper.Ping() < 0); return 1;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { while (true) return 1; } finally { } return Helper.Ping();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "var f = Dead(); outer: while (true) { while (true) { try { break outer; } finally { f = Live(); } } } return f();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { if (true) return 1; else throw new Exception(); } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return 1; throw new Exception(); } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { if (false && Helper.Ping() > 0) throw new Exception(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return true ? 1 : throw new Exception(); } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { switch (1) { case 1: return 1; default: throw new Exception(); } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { switch (1) { case 1: return 1; default: throw new Exception(); } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { switch (1) { case 1: return 1; default: throw new Exception(); } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { switch (1) { case 1 when false: throw new Exception(); case 1: return 1; default: throw new Exception(); } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { switch (2) { case 1: throw new Exception(); default: return 1; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { return 1 switch { 1 => 1, _ => throw new Exception() }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return 1 switch { 1 => 1, _ => throw new Exception() }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { return 1 switch { 1 => 1, _ => throw new Exception() }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return 1 switch { 1 when false => throw new Exception(), _ => 1 }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "return Probe(false);")]
    [DataRow(CompilationOptions.OptimizationType.None, "string s = \"x\"; s ??= Helper.Ping().ToString(); return 1;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "string s = \"x\"; s ??= Helper.Ping().ToString(); return 1;")]
    [DataRow(CompilationOptions.OptimizationType.All, "string s = \"x\"; s ??= Helper.Ping().ToString(); return 1;")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { checked { return 1; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { checked { return 1; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { checked { return 1; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { unchecked { return 1; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { unchecked { return 1; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { unchecked { return 1; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { int x = 1; return checked(x); } catch { return Helper.Ping(); }")]
    public void UnusedDelegateTargetsAndUnreachableCallsSkipStaticInitializer(
        CompilationOptions.OptimizationType optimization,
        string body)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;

            public static class Helper
            {
                private static readonly int Boot = Mark();
                private static int Mark() { Storage.Put(Storage.CurrentContext, "flag", 99); return 99; }
                public static int Ping() => 42;
            }

            public class Contract : SmartContract
            {
                private static Func<int> saved, other;
                private static Func<int> Saved { get; set; }
                private static int Probe(bool fail)
                {
                    try { if (fail) throw new Exception(); return 1; }
                    catch { return Helper.Ping(); }
                }
                private static Func<int> Choose(bool test, Func<int> a, Func<int> b) => test ? a : b;
                private static Func<int> Dead() { return () => Helper.Ping(); }
                private static Func<int> Live() => () => 1;

                public static int Get()
                {
                    {{body}}
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization} [{body}]: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(1), contract.Get(), $"{optimization} [{body}]");
        Assert.IsTrue(contract.Storage.Get("flag").IsEmpty, $"{optimization} [{body}]: expected storage flag to remain absent.");
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "saved = Dead(); return CallSaved();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "saved = Dead(); return CallSaved();")]
    [DataRow(CompilationOptions.OptimizationType.All, "saved = Dead(); return CallSaved();")]
    [DataRow(CompilationOptions.OptimizationType.None, "var f = Dead(); Func<int> g = () => f(); int x = g(); f = Live(); return x;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "var f = Dead(); Func<int> g = () => f(); int x = g(); f = Live(); return x;")]
    [DataRow(CompilationOptions.OptimizationType.All, "var f = Dead(); Func<int> g = () => f(); int x = g(); f = Live(); return x;")]
    [DataRow(CompilationOptions.OptimizationType.None, "var fs = new Func<int>[] { Live(), Dead() }; return fs[GetIndex()]();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "var fs = new Func<int>[] { Live(), Dead() }; return fs[GetIndex()]();")]
    [DataRow(CompilationOptions.OptimizationType.All, "var fs = new Func<int>[] { Live(), Dead() }; return fs[GetIndex()]();")]
    [DataRow(CompilationOptions.OptimizationType.None, "return Choose(false, Live(), Dead())();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "return Choose(false, Live(), Dead())();")]
    [DataRow(CompilationOptions.OptimizationType.All, "return Choose(false, Live(), Dead())();")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { ThrowHelper(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { ThrowHelper(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { ThrowHelper(); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "Value v = default; try { return v; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "Value v = default; try { return v; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "Value v = default; try { return v; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "Value v = default; try { int n = v; return n; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "Value v = default; try { int n; n = v; return n; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { Value v = 1; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { if (Fail() && false) return 0; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { while (Fail() && false) return 0; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (bool b = Fail(); false;) return 0; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (ThrowHelper(); false;) return 0; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (; Fail() && false;) return 0; return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { ThrowHelper(); } while (false); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { } while (Fail() && false); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { switch (1) { case 1: ThrowHelper(); return 0; default: return 0; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { switch (1) { case 1: ThrowHelper(); return 0; default: return 0; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { switch (1) { case 1: ThrowHelper(); return 0; default: return 0; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { switch (1) { case 1 when Fail(): return 0; default: return 0; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { switch (2) { case 1: return 0; default: ThrowHelper(); return 0; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { return 1 switch { 1 => throw new Exception(), _ => 0 }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return 1 switch { 1 => throw new Exception(), _ => 0 }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { return 1 switch { 1 => throw new Exception(), _ => 0 }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return 1 switch { 1 when Fail() => 0, _ => 0 }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { return 2 switch { 1 => 0 }; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { while (true) ThrowHelper(); } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (;; ThrowHelper()) continue; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (;; ThrowHelper()) { } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { for (; true;) { Value v = 1; break; } return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { continue; } while (Fail() && false); return 1; } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "outer: do { while (true) { continue outer; } } while (Helper.Ping() < 0); return 42;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "int i = 0; outer: for (; i == 0; i = Helper.Ping()) { while (true) { continue outer; } } return i;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "outer: while (true) { while (true) { break outer; } } return Helper.Ping();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { while (true) return 42; } finally { Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { try { for (;;) return 42; } finally { } } finally { Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { do { return 42; } while (false); } finally { Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "var f = Live(); outer: while (true) { while (true) { try { break outer; } finally { f = Dead(); } } } return f();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "var f = Live(); outer: do { while (true) { try { continue outer; } finally { f = Dead(); } } } while (false); return f();")]
    [DataRow(CompilationOptions.OptimizationType.None, "string? s = null; s ??= Helper.Ping().ToString(); return s == null ? 0 : 42;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "string? s = null; s ??= Helper.Ping().ToString(); return s == null ? 0 : 42;")]
    [DataRow(CompilationOptions.OptimizationType.All, "string? s = null; s ??= Helper.Ping().ToString(); return s == null ? 0 : 42;")]
    [DataRow(CompilationOptions.OptimizationType.None, "try { checked { int x = 1; return x + 2147483647; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "try { checked { int x = 1; return x + 2147483647; } } catch { return Helper.Ping(); }")]
    [DataRow(CompilationOptions.OptimizationType.All, "try { checked { int x = 1; return x + 2147483647; } } catch { return Helper.Ping(); }")]
    public void ReachableDelegateTargetsAndHandlersRunStaticInitializer(
        CompilationOptions.OptimizationType optimization,
        string body)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;

            public static class Helper
            {
                private static readonly int Boot = Mark();
                private static int Mark() { Storage.Put(Storage.CurrentContext, "flag", 99); return 99; }
                public static int Ping() => 42;
            }

            public struct Value
            {
                public static implicit operator int(Value v) => throw new Exception("conversion");
                public static implicit operator Value(int n) => throw new Exception("conversion");
            }

            public class Contract : SmartContract
            {
                private static Func<int> saved;
                private static int CallSaved() => saved();
                private static int GetIndex() => 1;
                private static void ThrowHelper() => throw new Exception("boom");
                private static bool Fail() => throw new Exception("condition");
                private static Func<int> Choose(bool test, Func<int> a, Func<int> b) => test ? a : b;
                private static Func<int> Dead() { return () => Helper.Ping(); }
                private static Func<int> Live() => () => 1;

                public static int Get()
                {
                    {{body}}
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization} [{body}]: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(42), contract.Get(), $"{optimization} [{body}]");
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span), $"{optimization} [{body}]");
    }

    [TestMethod]
    [DataRow("try { while (test) throw new Exception(); return 1; } catch { return Helper.Ping(); }", 1)]
    [DataRow("try { for (; test;) throw new Exception(); return 1; } catch { return Helper.Ping(); }", 1)]
    [DataRow("while (test) return Helper.Ping(); return 1;", 1)]
    [DataRow("for (; test;) return Helper.Ping(); return 1;", 1)]
    [DataRow("switch (test) { case true: return Helper.Ping(); default: return 1; }", 1)]
    [DataRow("return test switch { true => Helper.Ping(), _ => 1 };", 1)]
    [DataRow("switch (1) { case 1 when test: return Helper.Ping(); default: return 1; }", 1)]
    [DataRow("return 1 switch { 1 when test => Helper.Ping(), _ => 1 };", 1)]
    [DataRow("try { switch (test) { case true: throw new Exception(); default: return 1; } } catch { return Helper.Ping(); }", 1)]
    [DataRow("try { return test switch { true => throw new Exception(), _ => 1 }; } catch { return Helper.Ping(); }", 1)]
    [DataRow("SetTrue(ref test); switch (test) { case true: return Helper.Ping(); default: return 1; }", 42)]
    [DataRow("SetTrue(ref test); return test switch { true => Helper.Ping(), _ => 1 };", 42)]
    [DataRow("try { return test switch { false => throw new Exception(), _ => 1 }; } catch { return Helper.Ping(); }", 42)]
    [DataRow("switch (text) { case null: return 1; default: return Helper.Ping(); }", 1)]
    [DataRow("try { return text switch { null => 1, _ => throw new Exception() }; } catch { return Helper.Ping(); }", 1)]
    [DataRow("text = \"yes\"; return text switch { null => 1, _ => Helper.Ping() };", 42)]
    [DataRow("test = true; return 1 switch { 1 when test => Helper.Ping(), _ => 1 };", 42)]
    [DataRow("do { return Helper.Ping(); } while (test);", 42)]
    [DataRow("for (test = true; test;) return Helper.Ping(); return 1;", 42)]
    [DataRow("(test, _) = (true, false); while (test) return Helper.Ping(); return 1;", 42)]
    [DataRow("SetTrue(ref (test)); while (test) return Helper.Ping(); return 1;", 42)]
    [DataRow("ref bool alias = ref test; alias = true; for (; test;) return Helper.Ping(); return 1;", 42)]
    [DataRow("if (text != null) return Helper.Ping(); return 1;", 1)]
    [DataRow("if (null == text) return 1; return Helper.Ping();", 1)]
    [DataRow("return text is null ? 1 : Helper.Ping();", 1)]
    [DataRow("return text is not null ? Helper.Ping() : 1;", 1)]
    [DataRow("try { if (text != null) throw new Exception(); return 1; } catch { return Helper.Ping(); }", 1)]
    [DataRow("return text != null && Helper.Ping() == 42 ? 42 : 1;", 1)]
    [DataRow("text = \"yes\"; if (text != null) return Helper.Ping(); return 1;", 42)]
    [DataRow("ref bool alias = ref test; alias = true; return test switch { true => Helper.Ping(), _ => 1 };", 42)]
    [DataRow("try { if (text is not null) throw new Exception(); return 1; } catch { return Helper.Ping(); }", 1)]
    [DataRow("return Forward(text);", 1)]
    [DataRow("return Check(test);", 42)]
    public void ReachabilityUsesOnlyUnmodifiedConstantArguments(string body, int expected)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.Basic;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;

            public static class Helper
            {
                private static readonly int Boot = Mark();
                private static int Mark() { Storage.Put(Storage.CurrentContext, "flag", 99); return 99; }
                public static int Ping() => 42;
            }

            public struct Flag
            {
                public static implicit operator Flag(bool b) => new Flag();
                public static implicit operator bool(Flag flag) => true;
            }

            public class Contract : SmartContract
            {
                private static int Forward(string? value) => value == null ? 1 : Helper.Ping();
                private static int Check(Flag b) { if (b) return Helper.Ping(); return 1; }
                private static void SetTrue(ref bool target) => target = true;
                private static int Probe(bool test, string? text) { {{body}} }
                public static int Get() => Probe(false, null);
            }
            """, options);
        Assert.IsTrue(context.Success, $"{body}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(expected), contract.Get(), body);
        var flag = contract.Storage.Get("flag");
        if (expected == 1)
            Assert.IsTrue(flag.IsEmpty, body);
        else
            Assert.AreEqual(new BigInteger(99), new BigInteger(flag.Span), body);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void CrossAssemblyFrameworkCallWithConstantArgumentsCompilesAndRuns(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using System.Numerics;

            public class Token : Nep17Token
            {
                [Safe]
                public override string Symbol => "TOK";
                [Safe]
                public override byte Decimals => 8;

                public static int Get()
                {
                    PostTransfer(null, null, 0, null);
                    return 42;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(42), contract.Get(), $"{optimization}");
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void TestBoxedStaticFieldInit(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public delegate void RefAction(ref int value);

            public class Worker
            {
                public virtual void Bump(ref int value) => value += 10;
            }

            public static class BoxHelper
            {
                public static int CctorBoxed = Init();
                public static int DefaultBoxed;
                private static int Init()
                {
                    Storage.Put(Storage.CurrentContext, "helper", 1);
                    return 5;
                }
            }

            public static class GenericBox<T>
            {
                public static int Value = Init();
                private static int Init()
                {
                    BigInteger count = (BigInteger)Storage.Get(Storage.CurrentContext, "gen");
                    Storage.Put(Storage.CurrentContext, "gen", count + 1);
                    return typeof(T) == typeof(int) ? 7 : 11;
                }
            }

            public class Contract : SmartContract
            {
                private static int _explicit = InitExplicit();
                private static int _defaultOnly;

                static Contract()
                {
                    RefAction inc = (ref int x) => x += 2;
                    inc(ref BoxHelper.CctorBoxed);
                    inc(ref BoxHelper.DefaultBoxed);
                }

                private static int InitExplicit()
                {
                    Storage.Put(Storage.CurrentContext, "explicit", 1);
                    return 3;
                }

                private static void AddViaDelegate(ref int target)
                {
                    RefAction inc = (ref int x) => x += 4;
                    inc(ref target);
                }

                public static int Get()
                {
                    RefAction inc = (ref int x) => x += 1;
                    inc(ref _explicit);
                    inc(ref _defaultOnly);
                    Worker w = new();
                    w.Bump(ref _explicit);
                    bool ok = int.TryParse("2", out _defaultOnly);
                    AddViaDelegate(ref GenericBox<int>.Value);
                    AddViaDelegate(ref GenericBox<string>.Value);
                    int helperFlag = (int)(BigInteger)Storage.Get(Storage.CurrentContext, "helper");
                    int explicitFlag = (int)(BigInteger)Storage.Get(Storage.CurrentContext, "explicit");
                    int genCount = (int)(BigInteger)Storage.Get(Storage.CurrentContext, "gen");
                    // _explicit: 3 + 1 + 10 = 14
                    // _defaultOnly: (0 + 1) -> TryParse "2" = 2
                    // BoxHelper.CctorBoxed: 5 + 2 = 7
                    // BoxHelper.DefaultBoxed: 0 + 2 = 2
                    // GenericBox<int>.Value: 7 + 4 = 11
                    // GenericBox<string>.Value: 11 + 4 = 15
                    return (ok ? 1 : 0) * 1000000
                        + helperFlag * 100000
                        + explicitFlag * 10000
                        + genCount * 1000
                        + _explicit + _defaultOnly + BoxHelper.CctorBoxed + BoxHelper.DefaultBoxed
                        + GenericBox<int>.Value + GenericBox<string>.Value;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(1112051), contract.Get(), $"{optimization}");
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "TakeRef(ref Value); return Value;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "TakeRef(ref Value); return Value;")]
    [DataRow(CompilationOptions.OptimizationType.All, "TakeRef(ref Value); return Value;")]
    [DataRow(CompilationOptions.OptimizationType.None, "int.TryParse(\"9\", out Value); return Value;")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "int.TryParse(\"9\", out Value); return Value;")]
    [DataRow(CompilationOptions.OptimizationType.All, "int.TryParse(\"9\", out Value); return Value;")]
    public void TestUsingStaticRefOutInit(
        CompilationOptions.OptimizationType optimization,
        string body)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using static Helper;

            public static class Helper
            {
                public static int Value = Init();
                private static int Init()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 77);
                    return 8;
                }
            }

            public class Contract : SmartContract
            {
                private static void TakeRef(ref int x) => x += 1;

                public static int Get()
                {
                    {{body}}
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization} [{body}]: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(9), contract.Get(), $"{optimization} [{body}]");
        Assert.AreEqual(new BigInteger(77), new BigInteger(contract.Storage.Get("flag").Span), $"{optimization} [{body}]");
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "AssignOut(out DelegateHolder.Callback); return DelegateHolder.Callback();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "AssignOut(out DelegateHolder.Callback); return DelegateHolder.Callback();")]
    [DataRow(CompilationOptions.OptimizationType.All, "AssignOut(out DelegateHolder.Callback); return DelegateHolder.Callback();")]
    [DataRow(CompilationOptions.OptimizationType.None, "Func<int> local = () => 1; AssignRef(ref local); return local();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "Func<int> local = () => 1; AssignRef(ref local); return local();")]
    [DataRow(CompilationOptions.OptimizationType.All, "Func<int> local = () => 1; AssignRef(ref local); return local();")]
    [DataRow(CompilationOptions.OptimizationType.None, "Func<int> local = () => 1; DelegateMutator mut = (ref Func<int> f) => f = () => Helper.Ping(); mut(ref local); return local();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "Func<int> local = () => 1; DelegateMutator mut = (ref Func<int> f) => f = () => Helper.Ping(); mut(ref local); return local();")]
    [DataRow(CompilationOptions.OptimizationType.All, "Func<int> local = () => 1; DelegateMutator mut = (ref Func<int> f) => f = () => Helper.Ping(); mut(ref local); return local();")]
    [DataRow(CompilationOptions.OptimizationType.None, "DelegateHolder.Callback = () => 1; DelegateMutator mut = (ref Func<int> f) => f = () => Helper.Ping(); mut(ref DelegateHolder.Callback); return DelegateHolder.Callback();")]
    [DataRow(CompilationOptions.OptimizationType.Basic, "DelegateHolder.Callback = () => 1; DelegateMutator mut = (ref Func<int> f) => f = () => Helper.Ping(); mut(ref DelegateHolder.Callback); return DelegateHolder.Callback();")]
    [DataRow(CompilationOptions.OptimizationType.All, "DelegateHolder.Callback = () => 1; DelegateMutator mut = (ref Func<int> f) => f = () => Helper.Ping(); mut(ref DelegateHolder.Callback); return DelegateHolder.Callback();")]
    public void TestDelegateRefOutInit(
        CompilationOptions.OptimizationType optimization,
        string body)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;

            public delegate void DelegateMutator(ref Func<int> target);

            public static class Helper
            {
                private static readonly int Boot = Mark();
                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
                public static int Ping() => 42;
            }

            public static class DelegateHolder
            {
                public static Func<int> Callback = () => 1;
            }

            public class Contract : SmartContract
            {
                private static void AssignOut(out Func<int> target) => target = () => Helper.Ping();
                private static void AssignRef(ref Func<int> target) => target = () => Helper.Ping();

                public static int Get()
                {
                    {{body}}
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization} [{body}]: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(42), contract.Get(), $"{optimization} [{body}]");
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span), $"{optimization} [{body}]");
    }

    [TestMethod]
    public void TestGenericBoxedDelegateNotSafe()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.All;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;

            public delegate void CallbackMutator(ref Func<int> target);

            public static class GenericCarrier<T>
            {
                public static Func<int> Callback = () => 1;
            }

            public class Contract : SmartContract
            {
                public static int Get()
                {
                    return GenericCarrier<int>.Callback();
                }

                public static void Mutate(bool flag)
                {
                    CallbackMutator m = (ref Func<int> f) =>
                    {
                        if (flag)
                            f = () => { Storage.Put(Storage.CurrentContext, "k", 1); return 2; };
                    };
                    m(ref GenericCarrier<int>.Callback);
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (_, manifest, _) = context.CreateResults();
        var getMethod = manifest.Abi.Methods.Single(m => m.Name == "get");
        Assert.IsFalse(getMethod.Safe);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void TestRecursiveConstantSpecialization(
        CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public static class Helper
            {
                private static readonly int Boot = Mark();
                private static int Mark()
                {
                    Storage.Put(Storage.CurrentContext, "flag", 99);
                    return 99;
                }
                public static int Ping() => 42;
            }

            public class Contract : SmartContract
            {
                private static BigInteger Probe(BigInteger depth)
                {
                    if (depth == 0)
                        return Probe(1);
                    return depth;
                }

                private static Func<int> Count(int n)
                {
                    if (n <= 0)
                        return () => Helper.Ping();
                    return Count(n - 1);
                }

                public static int Get()
                {
                    BigInteger p = Probe(0);
                    Func<int> fn = Count(100);
                    return (int)p + fn() - 1;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
        Assert.AreEqual(new BigInteger(42), contract.Get(), $"{optimization}");
        Assert.AreEqual(new BigInteger(99), new BigInteger(contract.Storage.Get("flag").Span), $"{optimization}");
    }

    public abstract class StaticInitializerContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")]
        public abstract BigInteger? Get();
    }

    public abstract class StaticInitializerFlagContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")]
        public abstract BigInteger? Run(bool flag);
    }
}
