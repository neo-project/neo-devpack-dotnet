// Copyright (C) 2015-2026 The Neo Project.
//
// GasTrackingSessionTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing.GasRegression;
using Neo.SmartContract.Testing.TestingStandards;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace Neo.SmartContract.Testing.UnitTests.TestingStandards
{
    [TestClass]
    [DoNotParallelize]
    public class GasTrackingSessionTests
    {
        [TestMethod]
        public void ExternalConsumersDoNotTrackNorWriteWithoutOptIn()
        {
            Assert.IsNull(Environment.GetEnvironmentVariable(GasTrackingSession.ModeVariable));
            var assembly = typeof(GasTrackingSessionTests).Assembly;
            Assert.IsNull(GasTrackingSession.Begin(assembly, "X.Y"));
            Assert.IsNull(GasExecutionTracker.Current);
            GasTrackingSession.Finish(assembly);
        }

        [TestMethod]
        public void InventoryOnlyListsTestBaseClasses()
        {
            var inventory = GasTrackingSession.BuildInventory(typeof(GasTrackingSessionTests).Assembly);
            Assert.IsFalse(inventory.ExpectedMethods.ContainsKey(typeof(GasTrackingSessionTests).FullName + "." + nameof(ExternalConsumersDoNotTrackNorWriteWithoutOptIn)));
        }

        [TestMethod]
        public void IgnoredTestsRemainInInventoryAndKeepTheirBaselines()
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("GasInventoryFixture"), AssemblyBuilderAccess.Run);
            var module = assembly.DefineDynamicModule("Main");
            var testMethod = typeof(GasTrackingSessionTests).GetMethod(nameof(IgnoredTestsRemainInInventoryAndKeepTheirBaselines))!
                .CustomAttributes.Single(a => a.AttributeType == typeof(TestMethodAttribute));
            foreach (var classIgnored in new[] { false, true })
            {
                var type = module.DefineType(classIgnored ? "IgnoredClass" : "TrackedClass", TypeAttributes.Public,
                    typeof(TestBaseWithGasTracking<InventoryContract>));
                type.SetCustomAttribute(new CustomAttributeBuilder(typeof(TestClassAttribute).GetConstructor(Type.EmptyTypes)!, []));
                if (classIgnored)
                    type.SetCustomAttribute(new CustomAttributeBuilder(typeof(IgnoreAttribute).GetConstructor(Type.EmptyTypes)!, []));
                foreach (var name in new[] { "Active", "Ignored" })
                {
                    var method = type.DefineMethod(name, MethodAttributes.Public, typeof(void), Type.EmptyTypes);
                    method.SetCustomAttribute(new CustomAttributeBuilder(testMethod.Constructor, testMethod.ConstructorArguments.Select(a => a.Value).ToArray()));
                    if (name == "Ignored")
                        method.SetCustomAttribute(new CustomAttributeBuilder(typeof(IgnoreAttribute).GetConstructor(Type.EmptyTypes)!, []));
                    method.GetILGenerator().Emit(OpCodes.Ret);
                }
                type.CreateType();
            }
            var inventory = GasTrackingSession.BuildInventory(assembly);
            Assert.HasCount(1, inventory.ExpectedMethods);
            Assert.HasCount(3, inventory.IgnoredMethods);
            var baseline = new Dictionary<string, long>
            {
                ["TrackedClass.Active#1"] = 1,
                ["TrackedClass.Ignored#1"] = 2,
                ["IgnoredClass.Active#1"] = 3,
                ["IgnoredClass.Ignored#1"] = 4,
                ["RemovedClass.Removed#1"] = 5
            };
            var reconciled = GasBaselineStore.Reconcile(baseline,
                [new GasTestResult("TrackedClass.Active", GasTestStatus.Passed, new Dictionary<string, long> { ["TrackedClass.Active#1"] = 1 })], inventory);
            Assert.IsTrue(reconciled.IsCompleteRun);
            Assert.HasCount(4, reconciled.Measurements);
            Assert.AreEqual(2L, reconciled.Measurements["TrackedClass.Ignored#1"]);
            Assert.AreEqual(3L, reconciled.Measurements["IgnoredClass.Active#1"]);
            Assert.AreEqual(4L, reconciled.Measurements["IgnoredClass.Ignored#1"]);
        }

        public abstract class InventoryContract(SmartContractInitialize initialize) : SmartContract(initialize), IContractInfo
        {
            public static Neo.SmartContract.Manifest.ContractManifest Manifest => null!;
            public static Neo.SmartContract.NefFile Nef => null!;
        }

        [TestMethod]
        public void VerifyDetectsStaleBaselinesWhenNoTrackedTestProducedResults()
        {
            var dir = Path.Combine(Path.GetTempPath(), "gas-verify-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "Stale.Class.json"), "{\n  \"Stale.Class.Method#1\": 1\n}");
            var previousMode = Environment.GetEnvironmentVariable(GasTrackingSession.ModeVariable);
            var previousDir = Environment.GetEnvironmentVariable(GasTrackingSession.DirectoryVariable);
            Environment.SetEnvironmentVariable(GasTrackingSession.ModeVariable, "verify");
            Environment.SetEnvironmentVariable(GasTrackingSession.DirectoryVariable, dir);
            GasTrackingSession.Reset();
            try
            {
                Assert.ThrowsExactly<AssertFailedException>(() => GasTrackingSession.Finish(typeof(GasTrackingSessionTests).Assembly));
            }
            finally
            {
                Environment.SetEnvironmentVariable(GasTrackingSession.ModeVariable, previousMode);
                Environment.SetEnvironmentVariable(GasTrackingSession.DirectoryVariable, previousDir);
                GasTrackingSession.Reset();
                Directory.Delete(dir, true);
            }
        }

        [TestMethod]
        public void VerifyRejectsMissingBaselineParentEvenWhenNoTrackedTestRuns()
        {
            var root = Path.Combine(Path.GetTempPath(), "neo-gas-" + Guid.NewGuid().ToString("N"));
            var baseline = Path.Combine(root, "GasBaselines", "Fixture");

            WithGasConfiguration("Verify", baseline, root, () =>
            {
                var error = Assert.ThrowsExactly<InvalidOperationException>(() => GasTrackingSession.Finish(typeof(GasTrackingSessionTests).Assembly));
                Assert.Contains("parent directory", error.Message);
                Assert.Contains(baseline, error.Message);
                Assert.IsFalse(Directory.Exists(root));
            });
        }

        [TestMethod]
        [DataRow(null, true)]
        [DataRow("Off", false)]
        public void ExplicitOffSkipsCopiedBaselineButUnmanagedModeUsesIt(string? mode, bool tracks)
        {
            var name = "GasOutputFixture" + Guid.NewGuid().ToString("N");
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run);
            var directory = Path.Combine(AppContext.BaseDirectory, "GasBaselines", name);
            Directory.CreateDirectory(directory);
            try
            {
                File.WriteAllText(Path.Combine(directory, "Fixture.json"), "{\"Fixture.Check#1\": 10}");
                WithGasConfiguration(mode, null, null, () =>
                {
                    using var scope = GasTrackingSession.Begin(assembly, "Fixture.Check");
                    if (tracks)
                        Assert.IsNotNull(scope);
                    else
                        Assert.IsNull(scope);
                });
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        public void UpdateCreatesBaselineAndVerifyRejectsMissingOrChangedMeasurements()
        {
            var assembly = CreateManagedFixture();
            var root = Directory.CreateTempSubdirectory("neo-gas-");
            var baseline = Path.Combine(root.FullName, "Fixture");
            var output = Path.Combine(root.FullName, "generated");
            try
            {
                WithGasConfiguration("Update", baseline, output, () =>
                {
                    RecordExecution(assembly, 10);
                    GasTrackingSession.Finish(assembly);
                });
                Assert.AreEqual(10L, GasBaselineStore.Load(baseline)["TrackedClass.Active#1"]);

                WithGasConfiguration("Verify", baseline, output, () =>
                {
                    RecordExecution(assembly, 10);
                    GasTrackingSession.Finish(assembly);
                });

                WithGasConfiguration("Verify", baseline, output, () =>
                {
                    var incomplete = Assert.ThrowsExactly<AssertFailedException>(() => GasTrackingSession.Finish(assembly));
                    Assert.Contains("run was not complete", incomplete.Message);
                });

                WithGasConfiguration("Verify", baseline, output, () =>
                {
                    RecordExecution(assembly, 11);
                    var regression = Assert.ThrowsExactly<AssertFailedException>(() => GasTrackingSession.Finish(assembly));
                    Assert.Contains("TrackedClass.Active#1: 10 -> 11", regression.Message);
                });
                Assert.AreEqual(10L, GasBaselineStore.Load(baseline)["TrackedClass.Active#1"]);

                File.Delete(Path.Combine(baseline, "TrackedClass.json"));
                WithGasConfiguration("Verify", baseline, output, () =>
                {
                    RecordExecution(assembly, 10);
                    var missing = Assert.ThrowsExactly<AssertFailedException>(() => GasTrackingSession.Finish(assembly));
                    Assert.Contains("out of date", missing.Message);
                });
                Assert.IsEmpty(GasBaselineStore.Load(baseline));
            }
            finally
            {
                root.Delete(true);
            }
        }

        private static Assembly CreateManagedFixture()
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("GasManagedFixture"), AssemblyBuilderAccess.Run);
            var module = assembly.DefineDynamicModule("Main");
            var type = module.DefineType("TrackedClass", TypeAttributes.Public, typeof(TestBaseWithGasTracking<InventoryContract>));
            type.SetCustomAttribute(new CustomAttributeBuilder(typeof(TestClassAttribute).GetConstructor(Type.EmptyTypes)!, []));
            var attribute = typeof(GasTrackingSessionTests).GetMethod(nameof(UpdateCreatesBaselineAndVerifyRejectsMissingOrChangedMeasurements))!
                .CustomAttributes.Single(a => a.AttributeType == typeof(TestMethodAttribute));
            var method = type.DefineMethod("Active", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
            method.SetCustomAttribute(new CustomAttributeBuilder(attribute.Constructor, attribute.ConstructorArguments.Select(a => a.Value).ToArray()));
            method.GetILGenerator().Emit(OpCodes.Ret);
            type.CreateType();
            return assembly;
        }

        private static void RecordExecution(Assembly assembly, long gas)
        {
            using var scope = GasTrackingSession.Begin(assembly, "TrackedClass.Active");
            Assert.IsNotNull(scope);
            GasExecutionTracker.Record(gas, halted: true);
            GasTrackingSession.Complete(assembly, scope, testCompleted: true);
        }

        private static void WithGasConfiguration(string? mode, string? baseline, string? output, Action action)
        {
            (string Name, string? Value)[] variables =
            [
                (GasTrackingSession.ModeVariable, mode),
                (GasTrackingSession.DirectoryVariable, baseline),
                (GasTrackingSession.OutputDirectoryVariable, output),
                (GasRegressionReport.ReportDirectoryVariable, null),
            ];
            var previous = variables.Select(v => Environment.GetEnvironmentVariable(v.Name)).ToArray();
            GasTrackingSession.Reset();
            try
            {
                foreach (var (name, value) in variables)
                    Environment.SetEnvironmentVariable(name, value);
                action();
            }
            finally
            {
                for (var i = 0; i < variables.Length; i++)
                    Environment.SetEnvironmentVariable(variables[i].Name, previous[i]);
                GasTrackingSession.Reset();
            }
        }

        [TestMethod]
        public void ModeWithoutDirectoryIsRejected()
        {
            var previous = Environment.GetEnvironmentVariable(GasTrackingSession.ModeVariable);
            Environment.SetEnvironmentVariable(GasTrackingSession.ModeVariable, "update");
            GasTrackingSession.Reset();
            try
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => GasTrackingSession.Begin(typeof(GasTrackingSessionTests).Assembly, "X.Y"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(GasTrackingSession.ModeVariable, previous);
                GasTrackingSession.Reset();
            }
        }
    }
}
