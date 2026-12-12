// Copyright (C) 2015-2026 The Neo Project.
//
// Nep17TransferGasTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Neo.Extensions;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.TestingStandards;
using Neo.VM.Types;
using System.Numerics;

namespace Neo.SmartContract.Template.UnitTests.templates.neocontractnep17
{
    [TestClass]
    public class Nep17TransferGasTests : TestBaseWithGasTracking<Nep17ContractTemplate>
    {
        private readonly List<(UInt160? From, UInt160? To, BigInteger? Amount)> _transfers = new();

        public Nep17TransferGasTests()
        {
            Contract.OnTransfer += (from, to, amount) => _transfers.Add((from, to, amount));
        }

        [TestMethod]
        public void TestSelfTransfer()
        {
            using var excluded = GasExecutionTracker.Exclude();
            Engine.SetTransactionSigners(Alice);
            Contract.Mint(Alice.Account, 10);
            AssertTransferEvent(null, Alice.Account, 10);

            using (GasExecutionTracker.Label("partial-self-transfer"))
                Assert.IsTrue(Contract.Transfer(Alice.Account, Alice.Account, 3));
            AssertTransferEvent(Alice.Account, Alice.Account, 3);
            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));

            using (GasExecutionTracker.Label("full-balance-self-transfer"))
                Assert.IsTrue(Contract.Transfer(Alice.Account, Alice.Account, 10));
            AssertTransferEvent(Alice.Account, Alice.Account, 10);
            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));

            Assert.IsFalse(Contract.Transfer(Alice.Account, Alice.Account, 11));
            Assert.IsEmpty(_transfers);

            Engine.SetTransactionSigners(Bob);
            Assert.IsFalse(Contract.Transfer(Alice.Account, Alice.Account, 1));
            Assert.IsFalse(Contract.Transfer(Alice.Account, Alice.Account, 0));
            Assert.IsFalse(Contract.Transfer(Bob.Account, Bob.Account, 1));
            Assert.IsEmpty(_transfers);

            Assert.IsTrue(Contract.Transfer(Bob.Account, Bob.Account, 0));
            AssertTransferEvent(Bob.Account, Bob.Account, 0);
            Assert.AreEqual(0, Contract.BalanceOf(Bob.Account));
            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));
            Assert.AreEqual(10, Contract.TotalSupply);
        }

        [TestMethod]
        public void TestSelfTransferToContract()
        {
            using var excluded = GasExecutionTracker.Exclude();
            Engine.SetTransactionSigners(Alice);
            Contract.Mint(Alice.Account, 10);
            AssertTransferEvent(null, Alice.Account, 10);

            var manifest = ContractManifest.Parse(Manifest.ToJson().ToString());
            manifest.Name = "Nep17PaymentReceiver";
            manifest.Abi.Methods =
            [
                new()
                {
                    Name = "onNEP17Payment",
                    ReturnType = ContractParameterType.Void,
                    Parameters =
                    [
                        new() { Name = "from", Type = ContractParameterType.Hash160 },
                        new() { Name = "amount", Type = ContractParameterType.Integer },
                        new() { Name = "data", Type = ContractParameterType.Any }
                    ]
                }
            ];

            var callbacks = new List<(UInt160? From, BigInteger? Amount, string? Data)>();
            var receiver = Engine.Deploy<Nep17Tests<Nep17ContractTemplate>.onNEP17PaymentContract>(NefFile, manifest, null, mock => mock
                .Setup(contract => contract.onNEP17Payment(It.IsAny<UInt160>(), It.IsAny<BigInteger?>(), It.IsAny<object>()))
                .Callback<UInt160?, BigInteger?, object?>((from, amount, data) =>
                    callbacks.Add((from, amount, ((ByteString)data!).GetString()))));

            using (GasExecutionTracker.Label("full-balance-transfer-to-another-contract"))
                Assert.IsTrue(Contract.Transfer(Alice.Account, receiver.Hash, 10, "regular"));
            AssertTransferEvent(Alice.Account, receiver.Hash, 10);
            Assert.AreEqual(0, Contract.BalanceOf(Alice.Account));
            Assert.AreEqual(10, Contract.BalanceOf(receiver.Hash));

            Engine.SetTransactionSigners(receiver.Hash);
            Assert.IsFalse(Contract.Transfer(receiver.Hash, receiver.Hash, 11, "insufficient"));
            Assert.IsEmpty(_transfers);
            Assert.IsTrue(Contract.Transfer(receiver.Hash, receiver.Hash, 10, "self"));
            AssertTransferEvent(receiver.Hash, receiver.Hash, 10);
            Assert.IsTrue(Contract.Transfer(receiver.Hash, receiver.Hash, 0, "zero"));
            AssertTransferEvent(receiver.Hash, receiver.Hash, 0);
            Assert.AreEqual(10, Contract.BalanceOf(receiver.Hash));
            Assert.AreEqual(10, Contract.TotalSupply);

            CollectionAssert.AreEqual(new (UInt160? From, BigInteger? Amount, string? Data)[]
            {
                (Alice.Account, 10, "regular"),
                (receiver.Hash, 10, "self"),
                (receiver.Hash, 0, "zero")
            }, callbacks);
        }

        private void AssertTransferEvent(UInt160? from, UInt160? to, BigInteger amount)
        {
            Assert.AreEqual((from, to, (BigInteger?)amount), Assert.ContainsSingle(_transfers));
            _transfers.Clear();
        }
    }
}
