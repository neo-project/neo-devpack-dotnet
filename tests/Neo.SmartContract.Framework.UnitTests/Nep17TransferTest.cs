// Copyright (C) 2015-2026 The Neo Project.
//
// Nep17TransferTest.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.SmartContract.Testing.TestingStandards;
using Neo.VM;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.SmartContract.Framework.UnitTests;

[TestClass]
public class Nep17TransferTest : DebugAndTestBase<Contract_SupportedStandard17Enum>
{
    private readonly List<(string Event, UInt160? From, UInt160? To, BigInteger? Amount, string? Data)> _events = [];

    public Nep17TransferTest()
    {
        Contract.OnTransfer += (from, to, amount) => _events.Add(("Transfer", from, to, amount, null));
        Contract.OnPayment += (from, amount, data) => _events.Add(("Payment", from, null, amount, data));
    }

    [TestMethod]
    public void SelfTransfersPreserveBalanceAndSupply()
    {
        SeedBalance(Alice.Account);
        using var excluded = GasExecutionTracker.Exclude();

        AssertSelfTransferStorage("partial-self", Alice.Account, 3, 10);
        AssertSelfTransferStorage("full-self", Alice.Account, 10, 10);
        AssertSelfTransferStorage("zero-self-funded", Alice.Account, 0, 10);

        Engine.SetTransactionSigners(Bob);
        AssertSelfTransferStorage("zero-self-unfunded", Bob.Account, 0, 0);
        AssertBalance(Alice.Account, 10);
    }

    [TestMethod]
    public void RejectedSelfTransfersHaveNoSideEffects()
    {
        SeedBalance(Alice.Account);
        var initial = Engine.Storage.Export().ToString();
        using var excluded = GasExecutionTracker.Exclude();

        Reject("insufficient-self", Alice.Account, Alice.Account, 11, initial);
        Engine.SetTransactionSigners(Bob);
        Reject("missing-balance-self", Bob.Account, Bob.Account, 1, initial);
        Reject("unauthorized-self", Alice.Account, Alice.Account, 1, initial);
        Reject("unauthorized-zero-self", Alice.Account, Alice.Account, 0, initial);

        Engine.SetTransactionSigners(Alice);
        Fault("negative-self", Alice.Account, Alice.Account, -1, "The amount cannot be negative.", initial);
        Fault("invalid-sender", null, Contract.Hash, 1, "The argument \"from\" is invalid.", initial);
        Fault("invalid-recipient", Alice.Account, null, 1, "The argument \"to\" is invalid.", initial);
    }

    [TestMethod]
    public void ContractTransfersNotifyBeforePayment()
    {
        SeedBalance(Alice.Account);
        using var excluded = GasExecutionTracker.Exclude();

        Transfer("full-to-contract", Alice.Account, Contract.Hash, 10, (2, 1, 1), "regular");
        AssertBalance(Alice.Account, 0);
        AssertBalance(Contract.Hash, 10);

        Engine.SetTransactionSigners(Contract.Hash);
        AssertSelfTransferStorage("partial-contract-self", Contract.Hash, 3, 10, "partial");
        AssertSelfTransferStorage("full-contract-self", Contract.Hash, 10, 10, "full");
        AssertSelfTransferStorage("zero-contract-self", Contract.Hash, 0, 10, "zero");
        Reject("insufficient-contract-self", Contract.Hash, Contract.Hash, 11, Engine.Storage.Export().ToString());
        Assert.AreEqual((BigInteger?)10, Contract.TotalSupply);
    }

    [TestMethod]
    public void FaultingPaymentRollsBackStorage()
    {
        SeedBalance(Contract.Hash);
        using var excluded = GasExecutionTracker.Exclude();
        Engine.SetTransactionSigners(Contract.Hash);
        AssertPaymentRollback("faulting-self-payment", Contract.Hash, 10);

        // Unlike a self-transfer, this path also writes both token balances before faulting.
        SeedBalance(Alice.Account);
        Engine.SetTransactionSigners(Alice);
        AssertPaymentRollback("faulting-regular-payment", Alice.Account, 10);
    }

    [TestMethod]
    public void RegularTransfersPreserveBalanceUpdatesAndAuthorization()
    {
        SeedBalance(Alice.Account);
        using var excluded = GasExecutionTracker.Exclude();

        Transfer("partial-regular-new-account", Alice.Account, Bob.Account, 3, (2, 2, 0));
        AssertBalance(Alice.Account, 7);
        AssertBalance(Bob.Account, 3);
        Reject("insufficient-funded", Alice.Account, Contract.Hash, 8, Engine.Storage.Export().ToString());
        Transfer("full-regular-existing-account", Alice.Account, Bob.Account, 7, (2, 1, 1));
        AssertBalance(Alice.Account, 0);
        AssertBalance(Bob.Account, 10);
        Transfer("zero-regular", Alice.Account, Bob.Account, 0, (0, 0, 0));
        AssertBalance(Alice.Account, 0);
        AssertBalance(Bob.Account, 10);
        Assert.AreEqual((BigInteger?)10, Contract.TotalSupply);

        var initial = Engine.Storage.Export().ToString();
        Reject("insufficient-regular", Alice.Account, Contract.Hash, 1, initial);
        Reject("unauthorized-regular", Bob.Account, Contract.Hash, 1, initial);
    }

    [TestMethod]
    public void RegularTransferCrossesIntegerEncodingBoundary()
    {
        Contract.Storage.Put(BalanceKey(Alice.Account), new BigInteger(128));
        Contract.Storage.Put(BalanceKey(Bob.Account), new BigInteger(127));
        Contract.Storage.Put(0x00, new BigInteger(255));
        using var excluded = GasExecutionTracker.Exclude();

        Transfer("regular-integer-boundary", Alice.Account, Bob.Account, 1, (2, 2, 0));
        AssertBalance(Alice.Account, 127);
        AssertBalance(Bob.Account, 128);
        Assert.AreEqual((BigInteger?)255, Contract.TotalSupply);
    }

    [TestMethod]
    public void RecipientOverflowRollsBackDebit()
    {
        var max = (BigInteger.One << 255) - 1;
        SeedBalance(Alice.Account);
        Contract.Storage.Put(BalanceKey(Bob.Account), max - 1);
        using var excluded = GasExecutionTracker.Exclude();

        Transfer("regular-max", Alice.Account, Bob.Account, 1, (2, 2, 0));
        Assert.AreEqual((BigInteger?)max, Contract.BalanceOf(Bob.Account));
        var initial = Engine.Storage.Export().ToString();
        using (GasExecutionTracker.Label("regular-overflow"))
            Assert.ThrowsExactly<TestException>(() => Contract.Transfer(Alice.Account, Bob.Account, 1));
        Assert.IsEmpty(_events);
        Assert.AreEqual(initial, Engine.Storage.Export().ToString());
    }

    [TestMethod]
    public void NegativeRecipientBalanceRetainsUpdateBalanceSemantics()
    {
        SeedBalance(Alice.Account);
        Contract.Storage.Put(BalanceKey(Bob.Account), new BigInteger(-2));
        using var excluded = GasExecutionTracker.Exclude();

        Transfer("negative-recipient", Alice.Account, Bob.Account, 1, (2, 1, 0));
        AssertBalance(Bob.Account, -2);
        Transfer("zeroed-recipient", Alice.Account, Bob.Account, 2, (2, 1, 1));
        AssertBalance(Bob.Account, 0);
        AssertBalance(Alice.Account, 7);
    }

    private void SeedBalance(UInt160 account)
    {
        Contract.Storage.Put(BalanceKey(account), new BigInteger(10));
        Contract.Storage.Put(0x00, Contract.Storage.GetInteger(0x00) + 10);
    }

    private static byte[] BalanceKey(UInt160 account) => [0x01, .. account.ToArray()];

    private void AssertSelfTransferStorage(string label, UInt160 account, int amount, int balance, string? data = null)
    {
        Transfer(label, account, account, amount, (amount == 0 ? 0 : 1, 0, 0), data);
        AssertBalance(account, balance);
        Assert.AreEqual((BigInteger?)10, Contract.TotalSupply);
    }

    private (int Reads, int Puts, int Deletes) StorageHits()
    {
        int Hits(params uint[] hashes) => Contract.GetCoverage()!.Lines
            .Where(hit => !hit.OutOfScript && hit.Instruction.OpCode == OpCode.SYSCALL && hashes.Contains(hit.Instruction.TokenU32))
            .Sum(hit => hit.Hits);

        return (Hits(ApplicationEngine.System_Storage_Get.Hash, ApplicationEngine.System_Storage_Local_Get.Hash),
            Hits(ApplicationEngine.System_Storage_Put.Hash, ApplicationEngine.System_Storage_Local_Put.Hash),
            Hits(ApplicationEngine.System_Storage_Delete.Hash, ApplicationEngine.System_Storage_Local_Delete.Hash));
    }

    private void AssertBalance(UInt160 account, int amount)
    {
        Assert.AreEqual((BigInteger?)amount, Contract.BalanceOf(account));
        Assert.AreEqual(amount != 0, Contract.Storage.Contains(BalanceKey(account)));
    }

    private void Transfer(string label, UInt160 from, UInt160 to, int amount,
        (int Reads, int Puts, int Deletes) expected, string? data = null)
    {
        var before = StorageHits();
        using (GasExecutionTracker.Label(label))
            Assert.IsTrue(Contract.Transfer(from, to, amount, data));
        var after = StorageHits();
        Assert.AreEqual(expected, (after.Reads - before.Reads, after.Puts - before.Puts, after.Deletes - before.Deletes));
        AssertEvents(from, to, amount, data);
    }

    private void Reject(string label, UInt160 from, UInt160 to, int amount, string initial)
    {
        using (GasExecutionTracker.Label(label))
            Assert.IsFalse(Contract.Transfer(from, to, amount));
        Assert.IsEmpty(_events);
        Assert.AreEqual(initial, Engine.Storage.Export().ToString());
    }

    private void Fault(string label, UInt160? from, UInt160? to, int amount, string message, string initial)
    {
        using (GasExecutionTracker.Label(label))
            StringAssert.Contains(Assert.ThrowsExactly<TestException>(() => Contract.Transfer(from, to, amount)).Message, message);
        Assert.IsEmpty(_events);
        Assert.AreEqual(initial, Engine.Storage.Export().ToString());
    }

    private void AssertPaymentRollback(string label, UInt160 from, int amount)
    {
        var initial = Engine.Storage.Export().ToString();
        using (GasExecutionTracker.Label(label))
            StringAssert.Contains(Assert.ThrowsExactly<TestException>(() => Contract.Transfer(from, Contract.Hash, amount, "fault")).Message, "Payment rejected.");
        // TestEngine observes notifications during execution, even when the transaction later faults.
        AssertEvents(from, Contract.Hash, amount, "fault");
        Assert.AreEqual(initial, Engine.Storage.Export().ToString());
        Assert.IsFalse(Contract.Storage.Contains("callback"));
    }

    private void AssertEvents(UInt160 from, UInt160 to, int amount, string? data)
    {
        (string, UInt160?, UInt160?, BigInteger?, string?) transfer = ("Transfer", from, to, amount, null);
        if (to == Contract.Hash)
            CollectionAssert.AreEqual(new (string, UInt160?, UInt160?, BigInteger?, string?)[] { transfer, ("Payment", from, null, amount, data) }, _events);
        else
            Assert.AreEqual(transfer, Assert.ContainsSingle(_events));
        _events.Clear();
    }
}
