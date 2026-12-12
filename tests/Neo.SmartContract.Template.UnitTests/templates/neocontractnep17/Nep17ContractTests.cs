// Copyright (C) 2015-2026 The Neo Project.
//
// Nep17ContractTests.cs file belongs to the neo project and is free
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
using Neo.SmartContract.Testing.Exceptions;
using Neo.SmartContract.Testing.InvalidTypes;
using System.Numerics;
using Neo.SmartContract.Testing.TestingStandards;
using Neo.VM.Types;

namespace Neo.SmartContract.Template.UnitTests.templates.neocontractnep17
{
    /// <summary>
    /// You need to build the solution to resolve Nep17Contract class.
    /// </summary>
    [TestClass]
    public class Nep17ContractTests : Nep17Tests<Nep17ContractTemplate>
    {
        #region Expected values in base tests

        public override BigInteger ExpectedTotalSupply => 0;
        public override string ExpectedSymbol => "EXAMPLE";
        public override byte ExpectedDecimals => 8;

        #endregion

        /// <summary>
        /// Initialize Test
        /// </summary>
        public Nep17ContractTests() : base(Nep17ContractTemplate.Nef, Nep17ContractTemplate.Manifest) { }

        [TestMethod]
        public void TestMyMethod()
        {
            Assert.AreEqual("World", Contract.MyMethod());
        }

        [TestMethod]
        public override void TestTransfer()
        {
            Engine.SetTransactionSigners(Alice);

            // Test mint
            Assert.AreEqual(0, Contract.TotalSupply);
            AssertGasConsumedCore(474995);

            // Alice is the owner
            Engine.SetTransactionSigners(Alice);

            Contract.Mint(Alice.Account, 10);
            AssertGasConsumedCore(5947815);

            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));
            AssertGasConsumedCore(475477);

            Assert.AreEqual(10, Contract.TotalSupply);
            AssertTransferEvent(null, Alice.Account, 10);

            // Transfer is done between alice balance to bob
            base.TestTransfer();

            // Test Burn
            Engine.SetTransactionSigners(Alice);

            Contract.Burn(Alice.Account, Contract.BalanceOf(Alice.Account));
            AssertGasConsumedCore(2956100);
            Contract.Burn(Bob.Account, Contract.BalanceOf(Bob.Account));
            AssertGasConsumedCore(507051);

            Assert.AreEqual(0, Contract.TotalSupply);
        }

        [TestMethod]
        public void TestSelfTransfer()
        {
            Engine.SetTransactionSigners(Alice);
            Contract.Mint(Alice.Account, 10);
            AssertTransferEvent(null, Alice.Account, 10);

            Assert.IsTrue(Contract.Transfer(Alice.Account, Alice.Account, 3));
            AssertGasConsumedCore(1171261);
            AssertTransferEvent(Alice.Account, Alice.Account, 3);
            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));

            Assert.IsTrue(Contract.Transfer(Alice.Account, Alice.Account, 10));
            AssertGasConsumedCore(1171261);
            AssertTransferEvent(Alice.Account, Alice.Account, 10);
            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));

            Assert.IsFalse(Contract.Transfer(Alice.Account, Alice.Account, 11));
            AssertNoTransferEvent();

            Engine.SetTransactionSigners(Bob);
            Assert.IsFalse(Contract.Transfer(Alice.Account, Alice.Account, 1));
            Assert.IsFalse(Contract.Transfer(Alice.Account, Alice.Account, 0));
            Assert.IsFalse(Contract.Transfer(Bob.Account, Bob.Account, 1));
            AssertNoTransferEvent();

            Assert.IsTrue(Contract.Transfer(Bob.Account, Bob.Account, 0));
            AssertTransferEvent(Bob.Account, Bob.Account, 0);
            Assert.AreEqual(0, Contract.BalanceOf(Bob.Account));
            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));
            Assert.AreEqual(10, Contract.TotalSupply);
        }

        [TestMethod]
        public void TestSelfTransferToContract()
        {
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
            var receiver = Engine.Deploy<onNEP17PaymentContract>(NefFile, manifest, null, mock => mock
                .Setup(contract => contract.onNEP17Payment(It.IsAny<UInt160>(), It.IsAny<BigInteger?>(), It.IsAny<object>()))
                .Callback<UInt160?, BigInteger?, object?>((from, amount, data) =>
                    callbacks.Add((from, amount, ((ByteString)data!).GetString()))));

            Assert.IsTrue(Contract.Transfer(Alice.Account, receiver.Hash, 10, "regular"));
            AssertGasConsumedCore(5610615);
            AssertTransferEvent(Alice.Account, receiver.Hash, 10);
            Assert.AreEqual(0, Contract.BalanceOf(Alice.Account));
            Assert.AreEqual(10, Contract.BalanceOf(receiver.Hash));

            Engine.SetTransactionSigners(receiver.Hash);
            Assert.IsFalse(Contract.Transfer(receiver.Hash, receiver.Hash, 11, "insufficient"));
            AssertNoTransferEvent();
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

        [TestMethod]
        public void TestMintAndBurn()
        {
            // Alice is the owner
            Engine.SetTransactionSigners(Alice);

            // Test mint -1
            Assert.ThrowsExactly<TestException>(() => Contract.Mint(Alice.Account, -1));
            AssertGasConsumedCore(506982);

            // Test mint 0
            Contract.Mint(Alice.Account, 0);
            AssertGasConsumedCore(507051);

            Assert.AreEqual(0, Contract.BalanceOf(Alice.Account));
            AssertGasConsumedCore(475537);
            Assert.AreEqual(0, Contract.TotalSupply);
            AssertNoTransferEvent();

            // test mint
            Contract.Mint(Alice.Account, 10);
            AssertGasConsumedCore(5947815);

            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));
            AssertGasConsumedCore(475477);
            Assert.AreEqual(10, Contract.TotalSupply);
            AssertTransferEvent(null, Alice.Account, 10);

            // Test burn -1
            Assert.ThrowsExactly<TestException>(() => Contract.Burn(Alice.Account, -1));
            AssertGasConsumedCore(506982);

            // Test burn 0
            Contract.Burn(Alice.Account, 0);
            AssertGasConsumedCore(507051);

            Assert.AreEqual(10, Contract.BalanceOf(Alice.Account));
            Assert.AreEqual(10, Contract.TotalSupply);
            AssertNoTransferEvent();

            // Test burn
            Contract.Burn(Alice.Account, 10);
            AssertGasConsumedCore(2956100);

            Assert.AreEqual(0, Contract.BalanceOf(Alice.Account));
            Assert.AreEqual(0, Contract.TotalSupply);
            AssertTransferEvent(Alice.Account, null, 10);

            // Can't burn more than the BalanceOf
            Assert.ThrowsExactly<TestException>(() => Contract.Burn(Alice.Account, 1));
            Assert.ThrowsExactly<TestException>(() => Contract.Burn(Bob.Account, 1));

            // Now check with Bob
            Engine.SetTransactionSigners(Bob);
            Assert.ThrowsExactly<TestException>(() => Contract.Mint(Alice.Account, 10));
            Assert.ThrowsExactly<TestException>(() => Contract.Burn(Alice.Account, 10));

            // Clean
            Assert.AreEqual(0, Contract.TotalSupply);
        }

        [TestMethod]
        public void TestUpdate()
        {
            // Alice is the deployer

            Engine.SetTransactionSigners(Bob);

            Assert.ThrowsExactly<TestException>(() => Contract.Update(NefFile.ToArray(), Manifest.ToJson().ToString()));

            Engine.SetTransactionSigners(Alice);

            // Test Update with the same script

            Contract.Update(NefFile.ToArray(), Manifest.ToJson().ToString());

            // Ensure that it works with the same script

            TestTotalSupply();
        }

        [TestMethod]
        public void TestDeployWithOwner()
        {
            // Alice is the deployer

            Engine.SetTransactionSigners(Bob);

            // Try with invalid owners

            Assert.ThrowsExactly<TestException>(() => Engine.Deploy<Nep17ContractTemplate>(NefFile, Manifest, UInt160.Zero));
            Assert.ThrowsExactly<TestException>(() => Engine.Deploy<Nep17ContractTemplate>(NefFile, Manifest, InvalidUInt160.InvalidLength));
            Assert.ThrowsExactly<TestException>(() => Engine.Deploy<Nep17ContractTemplate>(NefFile, Manifest, InvalidUInt160.InvalidType));

            // Test SetOwner notification

            UInt160? previousOwnerRaised = null;
            UInt160? newOwnerRaised = null;

            var expectedHash = Engine.GetDeployHash(NefFile, Manifest);
            var check = Engine.FromHash<Nep17ContractTemplate>(expectedHash, false);
            check.OnSetOwner += (previous, newOwner) =>
            {
                previousOwnerRaised = previous;
                newOwnerRaised = newOwner;
            };

            // Deploy with another owner, we can use the same storage
            // because the contract hash contains the Sender

            var owner = TestEngine.CharlieAccount;
            var nep17 = Engine.Deploy<Nep17ContractTemplate>(NefFile, Manifest, owner);
            Assert.AreEqual(check.Hash, nep17.Hash);

            Coverage?.Join(nep17.GetCoverage());

            Assert.AreEqual(owner, nep17.Owner);
            Assert.IsNull(previousOwnerRaised);
            Assert.AreEqual(newOwnerRaised, nep17.Owner);
            Assert.AreEqual(newOwnerRaised, owner);
        }
    }
}
