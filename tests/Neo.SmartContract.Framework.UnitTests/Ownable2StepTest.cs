// Copyright (C) 2015-2026 The Neo Project.
//
// Ownable2StepTest.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Coverage;
using Neo.SmartContract.Testing.Exceptions;
using Neo.SmartContract.Testing.TestingStandards;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using CompilationOptions = Neo.Compiler.CompilationOptions;

namespace Neo.SmartContract.Framework.UnitTests;

[TestClass]
public class Ownable2StepTest
{
    private static readonly Signer Alice = TestEngine.Alice;
    private static readonly Signer Bob = TestEngine.Bob;
    private static readonly Signer Charlie = TestEngine.Charlie;

    private static (NefFile nef, ContractManifest manifest, NeoDebugInfo debugInfo) _compiled;
    private static readonly Lazy<(NefFile nef, ContractManifest manifest, NeoDebugInfo debugInfo)> LegacyCompiled
        = new(() => CompileContract(LegacySource));
    private GasExecutionScope? _gasScope;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static void ClassInitialize(TestContext _) => _compiled = CompileContract();

    [TestInitialize]
    public void StartGasTracking()
    {
        // Start before deployment so the baseline covers InitializeOwner inside _deploy.
        _gasScope = GasTrackingSession.Begin(GetType().Assembly,
            GasExecutionTracker.CreateTestId(GetType().FullName!, TestContext.TestName!, null));
    }

    [TestCleanup]
    public void FinishGasTracking()
    {
        if (_gasScope is not null)
            GasTrackingSession.Complete(GetType().Assembly, _gasScope, TestContext.CurrentTestOutcome == UnitTestOutcome.Passed);
    }

    [TestMethod]
    public void Deploy_InitializesOwnerToSender_NoPending()
    {
        var engine = CreateEngine();
        var notifications = new List<(UInt160 Sender, string Name, Neo.VM.Types.Array State)>();
        engine.OnRuntimeNotify += (sender, name, state) => notifications.Add((sender, name, state));
        var contract = Deploy(engine, out _, out _);

        var notification = notifications.Single(n => n.Sender == contract.Hash);
        Assert.AreEqual("OwnershipTransferred", notification.Name);
        Assert.HasCount(2, notification.State);
        Assert.IsTrue(notification.State[0].IsNull);
        CollectionAssert.AreEqual(Alice.Account.ToArray(), notification.State[1].GetSpan().ToArray());
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Assert.IsTrue(contract.IsOwnerForTest());
        engine.SetTransactionSigners(Bob);
        Assert.IsFalse(contract.IsOwnerForTest());
        Merge(contract);
    }

    [TestMethod]
    public void Deploy_WithExplicitOwner_InitializesOwnerFromData()
    {
        var engine = CreateEngine();
        var contract = engine.Deploy<OwnableTwoStepProxy>(_compiled.nef, _compiled.manifest, Bob.Account);

        Assert.AreEqual(Bob.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void HappyPath_TwoStepTransfer()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        // Step 1: owner proposes Bob — owner unchanged, pending == Bob.
        contract.TransferOwnership(Bob.Account);
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());

        // Step 2: Bob accepts — Bob is the owner, pending cleared.
        engine.SetTransactionSigners(Bob);
        contract.AcceptOwnership();
        Assert.AreEqual(Bob.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void TransferOwnership_ByNonOwner_Throws()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Charlie.Account);
        engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => contract.TransferOwnership(Bob.Account));
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Charlie.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void TransferOwnership_ToSelf_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        Assert.ThrowsExactly<TestException>(() => contract.TransferOwnership(Alice.Account));
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void TransferOwnership_ToZero_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        Assert.ThrowsExactly<TestException>(() => contract.TransferOwnership(UInt160.Zero));
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void AcceptOwnership_NoPending_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void AcceptOwnership_InvalidStoredPending_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.SetPendingOwnerForTest(UInt160.Zero);

        Assert.AreEqual(UInt160.Zero, contract.GetPendingOwner());
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(UInt160.Zero, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void AcceptOwnership_ByWrongAccount_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);

        // Current owner cannot accept on the pending owner's behalf.
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());

        // A third party cannot accept either.
        engine.SetTransactionSigners(Charlie);
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());

        // Pending is still Bob; the offer survives the failed attempts.
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void AcceptOwnership_Twice_SecondAborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        engine.SetTransactionSigners(Bob);
        contract.AcceptOwnership();

        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());
        Assert.AreEqual(Bob.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void Renounce_ThenStaleAccept_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        contract.RenounceOwnership();

        Assert.IsNull(contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());

        // Bob can no longer seize the abandoned contract.
        engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());
        Merge(contract);
    }

    [TestMethod]
    public void CancelOwnershipTransfer_ClearsPending_OwnerKept()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);
        var cancellations = new List<(UInt160?, UInt160?)>();
        contract.OnOwnershipTransferCanceled += (owner, pending) => cancellations.Add((owner, pending));

        contract.TransferOwnership(Bob.Account);
        contract.CancelOwnershipTransfer();

        Assert.AreEqual((Alice.Account, Bob.Account), cancellations.Single());
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());

        // The formerly-pending account can no longer accept.
        engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());
        Merge(contract);
    }

    [TestMethod]
    public void CancelOwnershipTransfer_NothingPending_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        Assert.ThrowsExactly<TestException>(() => contract.CancelOwnershipTransfer());
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void CancelOwnershipTransfer_ByNonOwner_Throws()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        engine.SetTransactionSigners(Charlie);
        Assert.ThrowsExactly<TestException>(() => contract.CancelOwnershipTransfer());
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void RenounceOwnership_RemovesOwner_AndLocksOut()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.RenounceOwnership();
        Assert.IsNull(contract.GetOwner());
        Assert.IsFalse(contract.IsOwnerForTest());

        // Every owner-gated method is now permanently uncallable.
        Assert.ThrowsExactly<TestException>(() => contract.TransferOwnership(Bob.Account));
        Assert.ThrowsExactly<TestException>(() => contract.CancelOwnershipTransfer());
        Assert.ThrowsExactly<TestException>(() => contract.RenounceOwnership());
        Merge(contract);
    }

    [TestMethod]
    public void RenounceOwnership_ByNonOwner_Throws()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => contract.RenounceOwnership());
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void OwnerGatedMethods_WithNoStoredOwner_Throw()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.ClearOwnerForTest();

        Assert.IsNull(contract.GetOwner());
        Assert.ThrowsExactly<TestException>(() => contract.TransferOwnership(Bob.Account));
        Merge(contract);
    }

    [TestMethod]
    public void InitializeOwner_UpdateIsNoOp_AndInvalidOwnerAborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        contract.InitializeForTest(Charlie.Account, true);

        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());

        Assert.ThrowsExactly<TestException>(() => contract.InitializeForTest(UInt160.Zero, false));
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void InitializeOwner_UpdateInitializesWhenOwnerMissing()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.ClearOwnershipStateForTest();
        Assert.IsNull(contract.GetOwner());

        contract.InitializeForTest(Bob.Account, true);

        Assert.AreEqual(Bob.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void InitializeOwner_UpdateWithUnmarkedOwner_Aborts()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.SetOwnerWithoutInitializedForTest(Bob.Account);

        Assert.ThrowsExactly<TestException>(() => contract.InitializeForTest(Charlie.Account, true));
        Assert.AreEqual(Bob.Account, contract.GetOwner());
        Merge(contract);
    }

    [TestMethod]
    public void InitializeOwner_UpdateDoesNotReinitializeAfterRenounce()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out var nef, out var manifest);

        contract.RenounceOwnership();
        contract.UpdateForTest(nef.ToArray(), manifest.ToJson().ToString(), Bob.Account);

        Assert.IsNull(contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        Assert.ThrowsExactly<TestException>(() => contract.TransferOwnership(Charlie.Account));
        Merge(contract);
    }

    [TestMethod]
    public void ContractUpdate_PreservesExistingOwnerAndPendingOwner()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out var nef, out var manifest);
        contract.TransferOwnership(Bob.Account);
        contract.OnOwnershipTransferred += (_, _) => Assert.Fail("Updating must not transfer ownership.");

        contract.UpdateForTest(nef.ToArray(), manifest.ToJson().ToString(), Charlie.Account);

        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        Merge(contract);
    }

    [TestMethod]
    public void ContractUpdate_FromLegacy_PreservesOwnerAndLetsPendingOwnerAccept()
    {
        var engine = CreateEngine();
        var contract = DeployLegacy(engine);
        contract.TransferOwnership(Bob.Account);
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        CollectionAssert.AreEqual(new byte[] { 1 }, contract.Storage.Get(0xFB).ToArray());

        UpdateFromLegacy(engine, contract);

        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        CollectionAssert.AreEqual(new byte[] { 1 }, contract.Storage.Get(0xFB).ToArray());

        engine.SetTransactionSigners(Bob);
        contract.AcceptOwnership();
        Assert.AreEqual(Bob.Account, contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
    }

    [TestMethod]
    public void ContractUpdate_FromLegacy_DoesNotReviveRenouncedOwnership()
    {
        var engine = CreateEngine();
        var contract = DeployLegacy(engine);
        contract.TransferOwnership(Bob.Account);
        contract.RenounceOwnership();
        Assert.IsNull(contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        CollectionAssert.AreEqual(new byte[] { 1 }, contract.Storage.Get(0xFB).ToArray());

        UpdateFromLegacy(engine, contract);

        Assert.IsFalse(contract.IsOwnerForTest());
        Assert.ThrowsExactly<TestException>(() => contract.TransferOwnership(Bob.Account));
        engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());

        Assert.IsNull(contract.GetOwner());
        Assert.IsNull(contract.GetPendingOwner());
        CollectionAssert.AreEqual(new byte[] { 1 }, contract.Storage.Get(0xFB).ToArray());
    }

    [TestMethod]
    public void ContractUpdate_FromLegacy_UsesMarkerTruthinessRatherThanPresenceOrExactValue()
    {
        var engine = CreateEngine();
        var contract = DeployLegacy(engine);
        contract.TransferOwnership(Bob.Account);

        // A present but false marker leaves the existing owner inconsistent, so the update rolls back.
        contract.Storage.Put(0xFB, new byte[] { 0 });
        Assert.ThrowsExactly<TestException>(() => contract.UpdateForTest(
            _compiled.nef.ToArray(), _compiled.manifest.ToJson().ToString(), Charlie.Account));
        var state = engine.Native.ContractManagement.GetContract(contract.Hash)!;
        Assert.AreEqual(0, state.UpdateCounter);
        Assert.AreEqual(LegacyCompiled.Value.nef.CheckSum, state.Nef.CheckSum);
        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        CollectionAssert.AreEqual(new byte[] { 0 }, contract.Storage.Get(0xFB).ToArray());

        // The legacy VM boolean conversion accepts nonzero bytes, not just the canonical one.
        contract.Storage.Put(0xFB, new byte[] { 2 });
        UpdateFromLegacy(engine, contract);

        Assert.AreEqual(Alice.Account, contract.GetOwner());
        Assert.AreEqual(Bob.Account, contract.GetPendingOwner());
        CollectionAssert.AreEqual(new byte[] { 2 }, contract.Storage.Get(0xFB).ToArray());
    }

    [TestMethod]
    public void StorageLayout_PreservesLegacyKeysAndValues()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);
        var storage = contract.Storage;

        CollectionAssert.AreEqual(Alice.Account.ToArray(), storage.Get(0xFD).ToArray());
        CollectionAssert.AreEqual(new byte[] { 1 }, storage.Get(0xFB).ToArray());
        Assert.IsFalse(storage.Contains(0xFC));

        // Seed the exact legacy layout, without going through the getters or setters under test.
        storage.Put(0xFD, Bob.Account.ToArray());
        storage.Put(0xFC, Charlie.Account.ToArray());
        Assert.AreEqual(Bob.Account, contract.GetOwner());
        Assert.AreEqual(Charlie.Account, contract.GetPendingOwner());

        engine.SetTransactionSigners(Bob);
        contract.CancelOwnershipTransfer();
        Assert.IsFalse(storage.Contains(0xFC));
        contract.TransferOwnership(Alice.Account);
        CollectionAssert.AreEqual(Alice.Account.ToArray(), storage.Get(0xFC).ToArray());

        engine.SetTransactionSigners(Alice);
        contract.AcceptOwnership();
        CollectionAssert.AreEqual(Alice.Account.ToArray(), storage.Get(0xFD).ToArray());
        Assert.IsFalse(storage.Contains(0xFC));

        contract.TransferOwnership(Bob.Account);
        contract.RenounceOwnership();
        Assert.IsFalse(storage.Contains(0xFD));
        Assert.IsFalse(storage.Contains(0xFC));
        CollectionAssert.AreEqual(new byte[] { 1 }, storage.Get(0xFB).ToArray());
        Merge(contract);
    }

    [TestMethod]
    public void RePropose_SupersedesPending()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        contract.TransferOwnership(Bob.Account);
        contract.TransferOwnership(Charlie.Account);

        Assert.AreEqual(Charlie.Account, contract.GetPendingOwner());

        // Bob's offer was superseded; he can no longer accept.
        engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => contract.AcceptOwnership());

        // Charlie can.
        engine.SetTransactionSigners(Charlie);
        contract.AcceptOwnership();
        Assert.AreEqual(Charlie.Account, contract.GetOwner());
        Merge(contract);
    }

    [TestMethod]
    public void Events_StartedAcceptedCanceledRenounced_AreRaised()
    {
        var engine = CreateEngine();
        var contract = Deploy(engine, out _, out _);

        UInt160? startedPrev = null, startedNew = null;
        UInt160? transferredPrev = null, transferredNew = null;
        UInt160? canceledOwner = null, canceledPending = null;
        bool transferredRaised = false;
        var order = new List<string>();
        contract.OnOwnershipTransferStarted += (p, n) => { startedPrev = p; startedNew = n; order.Add("started"); };
        contract.OnOwnershipTransferred += (p, n) => { transferredPrev = p; transferredNew = n; transferredRaised = true; };
        contract.OnOwnershipTransferCanceled += (o, c) => { canceledOwner = o; canceledPending = c; order.Add("canceled"); };

        // Propose -> Started(Alice, Bob)
        contract.TransferOwnership(Bob.Account);
        Assert.AreEqual(Alice.Account, startedPrev);
        Assert.AreEqual(Bob.Account, startedNew);

        // Re-propose -> Canceled(Alice, Bob) then Started(Alice, Charlie)
        order.Clear();
        contract.TransferOwnership(Charlie.Account);
        CollectionAssert.AreEqual(new[] { "canceled", "started" }, order);
        Assert.AreEqual(Alice.Account, canceledOwner);
        Assert.AreEqual(Bob.Account, canceledPending);
        Assert.AreEqual(Charlie.Account, startedNew);

        // Accept -> Transferred(Alice, Charlie)
        engine.SetTransactionSigners(Charlie);
        contract.AcceptOwnership();
        Assert.IsTrue(transferredRaised);
        Assert.AreEqual(Alice.Account, transferredPrev);
        Assert.AreEqual(Charlie.Account, transferredNew);

        // Renounce -> Transferred(Charlie, null)
        transferredRaised = false;
        contract.RenounceOwnership();
        Assert.IsTrue(transferredRaised);
        Assert.AreEqual(Charlie.Account, transferredPrev);
        Assert.IsNull(transferredNew);
        Merge(contract);
    }

    [TestMethod]
    public void Manifest_SafeFlags_GettersSafe_MutatorsUnsafe()
    {
        var (_, manifest, _) = _compiled;
        var abi = manifest.Abi.Methods;

        foreach (var safe in new[] { "getOwner", "getPendingOwner" })
            Assert.IsTrue(abi.Single(m => m.Name == safe).Safe, $"{safe} must be safe");

        foreach (var mutator in new[] { "transferOwnership", "acceptOwnership", "cancelOwnershipTransfer", "renounceOwnership" })
            Assert.IsFalse(abi.Single(m => m.Name == mutator).Safe, $"{mutator} must not be safe");
    }

    private static OwnableTwoStepProxy Deploy(TestEngine engine, out NefFile nef, out ContractManifest manifest)
    {
        nef = _compiled.nef;
        manifest = _compiled.manifest;
        return engine.Deploy<OwnableTwoStepProxy>(nef, manifest, null);
    }

    private static void Merge(OwnableTwoStepProxy contract)
        => DynamicCoverageMergeHelper.Merge(contract, _compiled.debugInfo);

    private static OwnableTwoStepProxy DeployLegacy(TestEngine engine)
    {
        // Legacy and replacement scripts run under the same hash but have different instruction offsets.
        engine.EnableCoverageCapture = false;
        var (nef, manifest, _) = LegacyCompiled.Value;
        return engine.Deploy<OwnableTwoStepProxy>(nef, manifest);
    }

    private static void UpdateFromLegacy(TestEngine engine, OwnableTwoStepProxy contract)
    {
        var notifications = new List<string>();
        void OnNotify(UInt160 sender, string name, Neo.VM.Types.Array _)
        {
            if (sender == contract.Hash)
                notifications.Add(name);
        }

        engine.OnRuntimeNotify += OnNotify;
        try
        {
            contract.UpdateForTest(_compiled.nef.ToArray(), _compiled.manifest.ToJson().ToString(), Charlie.Account);
        }
        finally
        {
            engine.OnRuntimeNotify -= OnNotify;
        }

        Assert.HasCount(0, notifications, "The update must not emit an ownership notification.");
        var state = engine.Native.ContractManagement.GetContract(contract.Hash)!;
        Assert.AreEqual(1, state.UpdateCounter);
        Assert.AreNotEqual(LegacyCompiled.Value.nef.CheckSum, state.Nef.CheckSum);
        Assert.AreEqual(_compiled.nef.CheckSum, state.Nef.CheckSum);
    }

    private static TestEngine CreateEngine()
    {
        var engine = new TestEngine(true);
        engine.SetTransactionSigners(Alice);
        return engine;
    }

    private static (NefFile nef, ContractManifest manifest, NeoDebugInfo debugInfo) CompileContract()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;
using Neo.SmartContract.Framework.Native;

[ContractPermissionAttribute(""0xfffdc93764dbaddd97c48f252a53ea4643faa3fd"", ""update"")]
public class Contract : Ownable2Step
{
    public static void _deploy(object data, bool update)
    {
        InitializeOwner(data, update);
    }

    public static void InitializeForTest(object data, bool update)
    {
        InitializeOwner(data, update);
    }

    public static bool IsOwnerForTest() => IsOwner();

    public static void UpdateForTest(ByteString nef, string manifest, object data)
    {
        ContractManagement.Update(nef, manifest, data);
    }

    public static void SetPendingOwnerForTest(UInt160 pendingOwner)
    {
        Storage.Put(new byte[] { 0xFC }, pendingOwner);
    }

    public static void ClearOwnerForTest()
    {
        Storage.Delete(new byte[] { 0xFD });
    }

    public static void ClearOwnershipStateForTest()
    {
        Storage.Delete(new byte[] { 0xFD });
        Storage.Delete(new byte[] { 0xFB });
    }

    public static void SetOwnerWithoutInitializedForTest(UInt160 owner)
    {
        Storage.Put(new byte[] { 0xFD }, owner);
        Storage.Delete(new byte[] { 0xFB });
    }
}";

        return CompileContract(source);
    }

    private static (NefFile nef, ContractManifest manifest, NeoDebugInfo debugInfo) CompileContract(string source)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cs");
        File.WriteAllText(tempFile, source);
        try
        {
            var options = new CompilationOptions
            {
                Optimize = CompilationOptions.OptimizationType.All,
                Nullable = NullableContextOptions.Enable,
                SkipRestoreIfAssetsPresent = true
            };
            var engine = new CompilationEngine(options);
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");

            var contexts = engine.CompileSources(new CompilationSourceReferences { Projects = new[] { frameworkProject } }, tempFile);
            Assert.AreEqual(1, contexts.Count, "Expected exactly one contract compilation context.");
            var context = contexts[0];
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var (nef, manifest, debugInfoJson) = context.CreateResults(repoRoot);
            return (nef, manifest, NeoDebugInfo.FromDebugInfoJson(debugInfoJson));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    // The exercised Ownable2Step methods from upstream master-n3 (b01f6af5), with a native update entry point.
    private const string LegacySource = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Native;
        using Neo.SmartContract.Framework.Services;
        using System.ComponentModel;

        [ContractPermissionAttribute("0xfffdc93764dbaddd97c48f252a53ea4643faa3fd", "update")]
        public class Contract : SmartContract
        {
            private static LocalStorageMap OwnerStorage => new(0xFD);
            private static LocalStorageMap PendingOwnerStorage => new(0xFC);
            private static LocalStorageMap OwnerInitializedStorage => new(0xFB);

            [Safe]
            public static UInt160? GetOwner() => (UInt160)OwnerStorage.Get(ByteString.Empty)!;

            [Safe]
            public static UInt160? GetPendingOwner() => (UInt160)PendingOwnerStorage.Get(ByteString.Empty)!;

            private static bool IsOwner()
            {
                UInt160? owner = GetOwner();
                return owner is not null && Runtime.CheckWitness(owner);
            }

            public delegate void OwnershipChange(UInt160? previousOwner, UInt160? newOwner);

            [DisplayName("OwnershipTransferStarted")]
            public static event OwnershipChange OnOwnershipTransferStarted = null!;

            [DisplayName("OwnershipTransferred")]
            public static event OwnershipChange OnOwnershipTransferred = null!;

            [DisplayName("OwnershipTransferCanceled")]
            public static event OwnershipChange OnOwnershipTransferCanceled = null!;

            public static void _deploy(object? data, bool update)
            {
                if (update)
                {
                    if (OwnerInitializedStorage.GetBoolean(ByteString.Empty))
                        return;

                    ExecutionEngine.Assert(GetOwner() is null, "owner initialization state is inconsistent");
                }

                data ??= Runtime.Transaction.Sender;
                UInt160 initialOwner = (UInt160)data;
                ExecutionEngine.Assert(initialOwner.IsValidAndNotZero, "owner must be valid");

                OwnerStorage.Put(ByteString.Empty, initialOwner);
                OwnerInitializedStorage.Put(ByteString.Empty, true);
                OnOwnershipTransferred(null, initialOwner);
            }

            public static void TransferOwnership(UInt160 newOwner)
            {
                if (!IsOwner())
                    throw new System.InvalidOperationException("No Authorization!");

                ExecutionEngine.Assert(newOwner.IsValidAndNotZero, "owner must be valid");
                UInt160? previousOwner = GetOwner();
                ExecutionEngine.Assert(previousOwner != newOwner, "owner must change");

                var pendingOwnerStorage = PendingOwnerStorage;
                UInt160? oldPending = (UInt160)pendingOwnerStorage.Get(ByteString.Empty)!;
                if (oldPending is not null)
                    OnOwnershipTransferCanceled(previousOwner, oldPending);

                pendingOwnerStorage.Put(ByteString.Empty, newOwner);
                OnOwnershipTransferStarted(previousOwner, newOwner);
            }

            public static void RenounceOwnership()
            {
                if (!IsOwner())
                    throw new System.InvalidOperationException("No Authorization!");

                UInt160? previousOwner = GetOwner();
                OwnerStorage.Delete(ByteString.Empty);
                OwnerInitializedStorage.Put(ByteString.Empty, true);
                PendingOwnerStorage.Delete(ByteString.Empty);
                OnOwnershipTransferred(previousOwner, null);
            }

            public static void UpdateForTest(ByteString nef, string manifest, object data)
            {
                ContractManagement.Update(nef, manifest, data);
            }
        }
        """;

    public abstract class OwnableTwoStepProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public delegate void OwnershipTransferStartedDelegate(UInt160? previousOwner, UInt160? newOwner);
        public delegate void OwnershipTransferredDelegate(UInt160? previousOwner, UInt160? newOwner);
        public delegate void OwnershipTransferCanceledDelegate(UInt160? currentOwner, UInt160? canceledPendingOwner);

        [DisplayName("OwnershipTransferStarted")]
        public event OwnershipTransferStartedDelegate? OnOwnershipTransferStarted;

        [DisplayName("OwnershipTransferred")]
        public event OwnershipTransferredDelegate? OnOwnershipTransferred;

        [DisplayName("OwnershipTransferCanceled")]
        public event OwnershipTransferCanceledDelegate? OnOwnershipTransferCanceled;

        [DisplayName("getOwner")]
        public abstract UInt160? GetOwner();

        [DisplayName("getPendingOwner")]
        public abstract UInt160? GetPendingOwner();

        [DisplayName("initializeForTest")]
        public abstract void InitializeForTest(object data, bool update);

        [DisplayName("isOwnerForTest")]
        public abstract bool IsOwnerForTest();

        [DisplayName("updateForTest")]
        public abstract void UpdateForTest(byte[] nef, string manifest, UInt160 data);

        [DisplayName("setPendingOwnerForTest")]
        public abstract void SetPendingOwnerForTest(UInt160 pendingOwner);

        [DisplayName("clearOwnerForTest")]
        public abstract void ClearOwnerForTest();

        [DisplayName("clearOwnershipStateForTest")]
        public abstract void ClearOwnershipStateForTest();

        [DisplayName("setOwnerWithoutInitializedForTest")]
        public abstract void SetOwnerWithoutInitializedForTest(UInt160 owner);

        [DisplayName("transferOwnership")]
        public abstract void TransferOwnership(UInt160 newOwner);

        [DisplayName("acceptOwnership")]
        public abstract void AcceptOwnership();

        [DisplayName("cancelOwnershipTransfer")]
        public abstract void CancelOwnershipTransfer();

        [DisplayName("renounceOwnership")]
        public abstract void RenounceOwnership();
    }
}
