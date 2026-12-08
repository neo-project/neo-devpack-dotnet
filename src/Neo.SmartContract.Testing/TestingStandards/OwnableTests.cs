// Copyright (C) 2015-2026 The Neo Project.
//
// OwnableTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing.Coverage;
using Neo.SmartContract.Testing.Exceptions;
using Neo.SmartContract.Testing.InvalidTypes;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace Neo.SmartContract.Testing.TestingStandards;

[SuppressMessage("Usage", "MSTEST0030:Type with test methods should be marked with the test class attribute", Justification = "This is a generic base class meant to be inherited by concrete test classes, not run directly.")]
public class OwnableTests<T> : TestBase<T>
    where T : SmartContract, IOwnable, IContractInfo
{
    #region Transfer event checks

    private List<(UInt160? from, UInt160? to)> raisedOnChangeOwner = new();

    #endregion

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="nefFile">Nef file</param>
    /// <param name="manifestFile">Manifest file</param>
    /// <param name="debugInfoFile">Debug info file</param>
    public OwnableTests(string nefFile, string manifestFile, string? debugInfoFile = null)
        : base(File.ReadAllBytes(nefFile).AsSerializable<NefFile>(),
            ContractManifest.Parse(File.ReadAllText(manifestFile)),
            !string.IsNullOrEmpty(debugInfoFile) && NeoDebugInfo.TryLoad(debugInfoFile, out var debugInfo) ? debugInfo : null)
    {
        Contract.OnSetOwner += onSetOwner;
    }

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="nefFile">Nef file</param>
    /// <param name="manifestFile">Manifest</param>
    /// <param name="debugInfo">Debug info</param>
    public OwnableTests(NefFile nefFile, ContractManifest manifestFile, NeoDebugInfo? debugInfo = null)
        : base(nefFile, manifestFile, debugInfo)
    {
        Contract.OnSetOwner += onSetOwner;
    }

    void onSetOwner(UInt160? from, UInt160? to)
    {
        raisedOnChangeOwner.Add((from, to));
    }

    #region Asserts

    /// <summary>
    /// Assert that OnChangeOwner event was raised
    /// </summary>
    /// <param name="from">From</param>
    /// <param name="to">To</param>
    public void AssertOnChangeOwnerEvent(UInt160? from, UInt160? to)
    {
        var expected = new[] { (from, to) };
        var message = $"Expected owner change events: {FormatDiagnosticSequence(expected, FormatOwnerChangeEvent)}; actual: {FormatDiagnosticSequence(raisedOnChangeOwner, FormatOwnerChangeEvent)}.";

        Assert.AreEqual(expected.Length, raisedOnChangeOwner.Count, message);
        CollectionAssert.AreEqual(expected, raisedOnChangeOwner.ToArray(), message);
        raisedOnChangeOwner.Clear();
    }

    /// <summary>
    /// Assert that Transfer event was NOT raised
    /// </summary>
    public void AssertNoOnChangeOwnerEvent()
    {
        Assert.AreEqual(0, raisedOnChangeOwner.Count, $"Expected no owner change events, but captured: {FormatDiagnosticSequence(raisedOnChangeOwner, FormatOwnerChangeEvent)}.");
    }

    private static string FormatOwnerChangeEvent((UInt160? from, UInt160? to) ownerChange)
    {
        return $"(from: {FormatDiagnosticValue(ownerChange.from)}, to: {FormatDiagnosticValue(ownerChange.to)})";
    }

    #endregion

    #region Tests

    /// <summary>
    /// Assert that the owner can sign as the contract, and that nobody else can.
    /// This only shows that an owner verify works. For a contract that holds other people's
    /// assets, the right test is that the ABI has no verify at all.
    /// </summary>
    [TestMethod]
    public virtual void TestVerify()
    {
        if (Contract is IVerifiable verificable)
        {
            Engine.SetTransactionSigners(Alice);
            Assert.IsTrue(verificable.Verify);
            Engine.SetTransactionSigners(Bob);
            Assert.IsFalse(verificable.Verify);
        }
    }

    [TestMethod]
    public virtual void TestSenderAsDefaultOwner()
    {
        Engine.SetTransactionSigners(Charlie);

        var expectedHash = Engine.GetDeployHash(NefFile, Manifest);
        var check = Engine.FromHash<T>(expectedHash, false);

        check.OnSetOwner += onSetOwner;
        var ownable = Engine.Deploy<T>(NefFile, Manifest, null);
        Assert.AreEqual(check.Hash, ownable.Hash);
        check.OnSetOwner -= onSetOwner;

        AssertOnChangeOwnerEvent(null, Charlie.Account);
        Assert.AreEqual(Charlie.Account, ownable.Owner);
    }

    [TestMethod]
    public virtual void TestSetGetOwner()
    {
        // Alice is the deployer

        Assert.AreEqual(Alice.Account, Contract.Owner);
        Engine.SetTransactionSigners(Bob);
        Assert.ThrowsExactly<TestException>(() => Contract.Owner = Bob.Account);

        Engine.SetTransactionSigners(Alice);
        Assert.ThrowsExactly<TestException>(() => Contract.Owner = UInt160.Zero);
        var exception = Assert.ThrowsExactly<TestException>(() => Contract.Owner = InvalidUInt160.Null);
        // not InvalidOperationExcpetion, because no SIZE operation on null
        Assert.IsInstanceOfType<Exception>(exception.InnerException);
        Assert.ThrowsExactly<TestException>(() => Contract.Owner = InvalidUInt160.InvalidLength);
        Assert.ThrowsExactly<TestException>(() => Contract.Owner = InvalidUInt160.InvalidType);

        Contract.Owner = Bob.Account;
        Assert.AreEqual(Bob.Account, Contract.Owner);
        Assert.ThrowsExactly<TestException>(() => Contract.Owner = Bob.Account);

        Engine.SetTransactionSigners(Bob);

        Contract.Owner = Alice.Account;
        Assert.AreEqual(Alice.Account, Contract.Owner);
    }

    #endregion
}
