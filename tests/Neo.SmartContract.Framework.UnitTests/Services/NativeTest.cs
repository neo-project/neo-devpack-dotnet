// Copyright (C) 2015-2026 The Neo Project.
//
// NativeTest.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.ECC;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Extensions;
using Neo.VM.Types;
using System.Linq;

namespace Neo.SmartContract.Framework.UnitTests.Services
{
    [TestClass]
    public class NativeTest : DebugAndTestBase<Contract_Native>
    {
        [TestMethod]
        public void Test_NEO()
        {
            Assert.AreEqual(0, Contract.NEO_Decimals());
            Assert.AreEqual(5_0000_0000, Contract.NEO_GetGasPerBlock());
            Assert.IsNull(Contract.NEO_GetAccountState(Bob.Account));
            Assert.AreEqual(100_000_000, Contract.NEO_BalanceOf(Engine.ValidatorsAddress));
            // The fourth NeoAccountState field (LastGasPerVote) is now readable; it is 0 for an
            // account whose vote reward has never been settled.
            Assert.AreEqual(0, Contract.NEO_GetAccountStateLastGasPerVote(Engine.ValidatorsAddress));
            Assert.AreEqual(0, Contract.NEO_UnclaimedGas(Bob.Account, 1));
            Assert.IsFalse(Contract.NEO_Transfer(Bob.Account, Bob.Account, 0));

            // Before RegisterCandidate
            Assert.AreEqual(0, Contract.NEO_GetCandidates()?.Count);
            // RegisterCandidate
            Engine.Fee = 1005_0000_0000;
            var pubKey = ECPoint.Parse("03b209fd4f53a7170ea4444e0cb0a6bb6a53c2bd016926989cf85f9b0fba17a70c", ECCurve.Secp256r1);
            Engine.SetTransactionSigners(WitnessScope.Global, pubKey);
            Assert.IsTrue(Contract.NEO_RegisterCandidate(pubKey));
            // After RegisterCandidate
            Assert.AreEqual(1, Contract.NEO_GetCandidates()?.Count);
            Assert.AreEqual(pubKey, ((Testing.Native.Models.Candidate)Contract.NEO_GetCandidates()?
                .Cast<StackItem>().First().ConvertTo(typeof(Testing.Native.Models.Candidate))!).PublicKey);
        }

        [TestMethod]
        public void Test_NEO_UnregisterCandidate()
        {
            Engine.Fee = 1005_0000_0000;
            var pubKey = ECPoint.Parse("03b209fd4f53a7170ea4444e0cb0a6bb6a53c2bd016926989cf85f9b0fba17a70c", ECCurve.Secp256r1);
            Engine.SetTransactionSigners(WitnessScope.Global, pubKey);
            Assert.IsTrue(Contract.NEO_RegisterCandidate(pubKey));
            Assert.AreEqual(1, Contract.NEO_GetCandidates()?.Count);

            Assert.IsTrue(Contract.NEO_UnregisterCandidate(pubKey));
            Assert.AreEqual(0, Contract.NEO_GetCandidates()?.Count);

            // The obsolete UnRegisterCandidate spelling forwards to the same native method.
            Assert.IsTrue(Contract.NEO_RegisterCandidate(pubKey));
            Assert.IsTrue(Contract.NEO_UnRegisterCandidateObsolete(pubKey));
            Assert.AreEqual(0, Contract.NEO_GetCandidates()?.Count);
        }

        [TestMethod]
        public void Test_GAS()
        {
            Assert.AreEqual(8, Contract.GAS_Decimals());
        }

        [TestMethod]
        public void Test_Policy()
        {
            Assert.AreEqual(1000L, Contract.Policy_GetFeePerByte());
            Assert.IsFalse(Contract.Policy_IsBlocked(Alice.Account));
        }

        [TestMethod]
        public void Test_ContractManagementIsContract()
        {
            Assert.IsFalse(Contract.ContractManagement_IsContract(Alice.Account));

            var contractManagementHash = UInt160.Parse("0xfffdc93764dbaddd97c48f252a53ea4643faa3fd");
            Assert.IsTrue(Contract.ContractManagement_IsContract(contractManagementHash));
        }
    }
}
