// Copyright (C) 2015-2026 The Neo Project.
//
// GasTrackingLifecycleTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing.TestingStandards;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace Neo.SmartContract.Testing.UnitTests.TestingStandards;

[TestClass]
[DoNotParallelize]
public class GasTrackingLifecycleTests
{
    public abstract class LifecycleContract(SmartContractInitialize initialize) : SmartContract(initialize), IContractInfo
    {
        public static Neo.SmartContract.Manifest.ContractManifest Manifest => null!;
        public static Neo.SmartContract.NefFile Nef => null!;
    }

    private sealed class FakeTestContext(string name, UnitTestOutcome outcome) : TestContext
    {
        public override IDictionary<string, object?> Properties { get; } = new Dictionary<string, object?> { ["TestName"] = name };
        public override void Write(string? message) { }
        public override void Write(string format, params object?[] args) { }
        public override void WriteLine(string? message) { }
        public override void WriteLine(string format, params object?[] args) { }
        public override void AddResultFile(string fileName) { }
        public override void DisplayMessage(MessageLevel messageLevel, string message) { }
        public override string TestName => name;
        public override UnitTestOutcome CurrentTestOutcome => outcome;
    }

    private static TestContext CreateContext(string name, UnitTestOutcome outcome = UnitTestOutcome.Passed) =>
        new FakeTestContext(name, outcome);

    private static void WithMode(string? mode, Action action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "gas-lifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousMode = Environment.GetEnvironmentVariable(GasTrackingSession.ModeVariable);
        var previousDirectory = Environment.GetEnvironmentVariable(GasTrackingSession.DirectoryVariable);
        Environment.SetEnvironmentVariable(GasTrackingSession.ModeVariable, mode);
        Environment.SetEnvironmentVariable(GasTrackingSession.DirectoryVariable, directory);
        GasTrackingSession.Reset();
        try
        {
            action();
        }
        finally
        {
            while (GasExecutionTracker.Current is { } leaked) leaked.Dispose();
            Environment.SetEnvironmentVariable(GasTrackingSession.ModeVariable, previousMode);
            Environment.SetEnvironmentVariable(GasTrackingSession.DirectoryVariable, previousDirectory);
            GasTrackingSession.Reset();
            Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public void WithoutOptInNothingIsTracked()
    {
        var lifecycle = new GasTrackingLifecycle();

        lifecycle.Begin(this, CreateContext("Test"));
        lifecycle.Complete(this, CreateContext("Test"));

        Assert.IsFalse(lifecycle.IsActive);
        Assert.IsNull(GasExecutionTracker.Current);
    }

    [TestMethod]
    public void OffModeDisablesTracking()
    {
        WithMode("off", () =>
        {
            var lifecycle = new GasTrackingLifecycle();

            lifecycle.Begin(this, CreateContext("Test"));

            Assert.IsFalse(lifecycle.IsActive);
            Assert.IsNull(GasExecutionTracker.Current);
        });
    }

    [TestMethod]
    public void BeginWithoutTestContextDoesNotStartAScope()
    {
        WithMode("update", () =>
        {
            var lifecycle = new GasTrackingLifecycle();

            lifecycle.Begin(this, null);

            Assert.IsFalse(lifecycle.IsActive);
            Assert.IsNull(GasExecutionTracker.Current);
        });
    }

    [TestMethod]
    public void EachTestOpensAndClosesExactlyOneScope()
    {
        WithMode("update", () =>
        {
            var lifecycle = new GasTrackingLifecycle();
            var context = CreateContext("TestMethod");

            lifecycle.Begin(this, context);
            var scope = GasExecutionTracker.Current;
            lifecycle.Begin(this, context);

            Assert.IsNotNull(scope);
            Assert.IsTrue(lifecycle.IsActive);
            Assert.AreSame(scope, GasExecutionTracker.Current, "A second Begin must not open another scope.");
            Assert.AreEqual(typeof(GasTrackingLifecycleTests).FullName + ".TestMethod", scope.TestId);

            lifecycle.Complete(this, context);
            Assert.IsFalse(lifecycle.IsActive);
            Assert.IsNull(GasExecutionTracker.Current, "The only scope must be closed.");

            lifecycle.Complete(this, context);
            Assert.IsNull(GasExecutionTracker.Current);
        });
    }

    [TestMethod]
    public void FailedTestsDoNotRaiseGasFailures()
    {
        WithMode("update", () =>
        {
            var lifecycle = new GasTrackingLifecycle();
            lifecycle.Begin(this, CreateContext("TestMethod"));

            lifecycle.Complete(this, CreateContext("TestMethod", outcome: UnitTestOutcome.Failed));

            Assert.IsNull(GasExecutionTracker.Current);
        });
    }

    [TestMethod]
    public void StandardBasesStayOptIn()
    {
        foreach (var type in new[] { typeof(TestBase<>), typeof(OwnableTests<>), typeof(Nep17Tests<>) })
        {
            Assert.IsFalse(typeof(IGasTrackedTest).IsAssignableFrom(type), type.Name);
            var declared = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            Assert.IsFalse(declared.Any(m => m.GetCustomAttribute<TestInitializeAttribute>() is not null), type.Name);
        }

        Assert.IsTrue(typeof(IGasTrackedTest).IsAssignableFrom(typeof(TestBaseWithGasTracking<LifecycleContract>)));
    }

    [TestMethod]
    public void MarkedClassesOfOtherStandardBasesAreInTheRunInventory()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("GasLifecycleInventoryFixture"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("Main");
        var testMethod = typeof(GasTrackingLifecycleTests).GetMethod(nameof(MarkedClassesOfOtherStandardBasesAreInTheRunInventory))!
            .CustomAttributes.Single(a => a.AttributeType == typeof(TestMethodAttribute));

        foreach (var (name, marked) in new[] { ("Marked", true), ("Unmarked", false) })
        {
            var type = module.DefineType(name, TypeAttributes.Public, typeof(TestBase<LifecycleContract>),
                marked ? [typeof(IGasTrackedTest)] : Type.EmptyTypes);
            type.SetCustomAttribute(new CustomAttributeBuilder(typeof(TestClassAttribute).GetConstructor(Type.EmptyTypes)!, []));
            var method = type.DefineMethod("Check", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
            method.SetCustomAttribute(new CustomAttributeBuilder(testMethod.Constructor, testMethod.ConstructorArguments.Select(a => a.Value).ToArray()));
            method.GetILGenerator().Emit(OpCodes.Ret);
            type.CreateType();
        }

        var inventory = GasTrackingSession.BuildInventory(assembly);

        Assert.HasCount(1, inventory.ExpectedMethods);
        Assert.IsTrue(inventory.ExpectedMethods.ContainsKey("Marked.Check"));
    }
}
