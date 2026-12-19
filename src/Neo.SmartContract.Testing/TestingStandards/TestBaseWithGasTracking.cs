// Copyright (C) 2015-2026 The Neo Project.
//
// TestBaseWithGasTracking.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing.Coverage;

namespace Neo.SmartContract.Testing.TestingStandards;

/// <summary>
/// Test base that opts in to automatic GAS regression tracking against version-controlled baselines.
/// </summary>
public class TestBaseWithGasTracking<T> : TestBase<T>, IGasTrackedTest where T : SmartContract, IContractInfo
{
    private readonly GasTrackingLifecycle _gasTracking = new();

    /// <summary>
    /// Empty constructor
    /// </summary>
    public TestBaseWithGasTracking() : base() { }

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="nefFile">Nef file</param>
    /// <param name="manifestFile">Manifest file</param>
    /// <param name="debugInfoFile">Debug info file</param>
    public TestBaseWithGasTracking(string nefFile, string manifestFile, string? debugInfoFile = null) :
        base(nefFile, manifestFile, debugInfoFile)
    { }

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="nefFile">Nef file</param>
    /// <param name="manifestFile">Manifest</param>
    /// <param name="debugInfo">Debug info</param>
    public TestBaseWithGasTracking(NefFile nefFile, ContractManifest manifestFile, NeoDebugInfo? debugInfo = null) :
        base(nefFile, manifestFile, debugInfo)
    { }

    /// <summary>
    /// Whether a GAS tracking scope is currently active for this test instance
    /// </summary>
    protected bool IsGasTrackingActive => _gasTracking.IsActive;

    [TestInitialize]
    public void OnGasTrackingInitialize() => _gasTracking.Begin(this, TestContext);

    /// <summary>
    /// Runs the base cleanup exactly once (inherited [TestCleanup] discovery) and then completes GAS tracking.
    /// </summary>
    [TestCleanup]
    public override void OnCleanup()
    {
        try
        {
            base.OnCleanup();
        }
        finally
        {
            _gasTracking.Complete(this, TestContext);
        }
    }
}
