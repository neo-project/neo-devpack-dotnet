// Copyright (C) 2015-2026 The Neo Project.
//
// TestPolicyHuyao.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using Neo.SmartContract.Testing.Exceptions;
using System.Numerics;

namespace Neo.SmartContract.Testing.UnitTests
{
    [TestClass]
    public class TestPolicyHuyao
    {
        private TestEngine _engine = null!;

        [TestInitialize]
        public void Setup()
        {
            _engine = new TestEngine(true) { Fee = 1_000_000_000_000_000 };
        }

        [TestMethod]
        public void TestReadHardforkHeightAndTemporaryStorageLimit()
        {
            Assert.AreEqual(PolicyContract.MaxTemporaryStorageMaxTTL, _engine.Native.Policy.GetTemporaryStorageMaxTTL());
            Assert.IsNull(_engine.Native.Policy.GetHardforkActivationHeight("NotAFork"));
            Assert.AreEqual(new BigInteger(0), _engine.Native.Policy.GetHardforkActivationHeight("Huyao"));
            Assert.IsNull(_engine.Native.Policy.GetHardforkActivationHeight("Iara"));
        }

        [TestMethod]
        public void TestCommitteeUpdatesTemporaryStorageLimit()
        {
            _engine.SetTransactionSigners(TestEngine.Alice);
            Assert.ThrowsExactly<TestException>(() => _engine.Native.Policy.SetTemporaryStorageMaxTTL(1_000));

            SignAsCommittee();
            Assert.ThrowsExactly<TestException>(() =>
                _engine.Native.Policy.SetTemporaryStorageMaxTTL(PolicyContract.MaxTemporaryStorageMaxTTL + 1));

            const ulong updated = 86_400_000;
            _engine.Native.Policy.SetTemporaryStorageMaxTTL(updated);
            Assert.AreEqual(updated, _engine.Native.Policy.GetTemporaryStorageMaxTTL());
        }

        [TestMethod]
        public void TestCommitteeSchedulesPostHuyaoHardfork()
        {
            var raised = 0;
            string? scheduled = null;
            BigInteger? height = null;
            _engine.Native.Policy.OnHardforkActivationScheduled += (hardfork, activationHeight) =>
            {
                raised++;
                scheduled = hardfork;
                height = activationHeight;
            };

            SignAsCommittee();
            Assert.ThrowsExactly<TestException>(() => _engine.Native.Policy.ActivateHardfork("Iara", 0));
            Assert.ThrowsExactly<TestException>(() => _engine.Native.Policy.ActivateHardfork("Huyao", 1));
            Assert.ThrowsExactly<TestException>(() => _engine.Native.Policy.ActivateHardfork("NotAFork", 1));
            Assert.AreEqual(0, raised);

            const uint delay = 10;
            _engine.Native.Policy.ActivateHardfork("Iara", delay);

            var expected = new BigInteger(_engine.PersistingBlock.Index + delay);
            Assert.AreEqual(1, raised);
            Assert.AreEqual("Iara", scheduled);
            Assert.AreEqual(expected, height);
            Assert.AreEqual(expected, _engine.Native.Policy.GetHardforkActivationHeight("Iara"));
        }

        [TestMethod]
        public void WhitelistMethodsLeaveThePersistedPolicyManifestAtIara()
        {
            SignAsCommittee();
            _engine.Native.Policy.ActivateHardfork("Iara", 2);
            var activation = _engine.Native.Policy.GetHardforkActivationHeight("Iara");
            Assert.AreEqual(new BigInteger(_engine.PersistingBlock.Index + 2), activation);

            _engine.PersistingBlock.Persist();
            for (int offset = -1; offset <= 1; offset++)
            {
                var block = _engine.PersistingBlock.Persist();
                Assert.AreEqual(activation + offset, new BigInteger(block.Index));
                var state = _engine.Native.ContractManagement.GetContract(_engine.Native.Policy.Hash);
                Assert.IsNotNull(state);
                var abi = state.Manifest.Abi;
                Assert.AreEqual(offset < 0, abi.GetMethod("getWhitelistFeeContracts", 0) is not null);
                Assert.AreEqual(offset < 0, abi.GetMethod("setWhitelistFeeContract", 4) is not null);
                Assert.AreEqual(offset < 0, abi.GetMethod("removeWhitelistFeeContract", 3) is not null);
                Assert.IsNotNull(abi.GetMethod("getHardforkActivationHeight", 1));
            }
        }

        private void SignAsCommittee()
        {
            _engine.SetTransactionSigners(new Signer
            {
                Account = _engine.CommitteeAddress,
                Scopes = WitnessScope.Global
            });
        }
    }
}
