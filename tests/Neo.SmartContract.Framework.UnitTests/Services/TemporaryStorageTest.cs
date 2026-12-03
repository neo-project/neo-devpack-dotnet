// Copyright (C) 2015-2026 The Neo Project.
//
// TemporaryStorageTest.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Native;
using Neo.SmartContract.Testing;
using System;
using System.Numerics;

namespace Neo.SmartContract.Framework.UnitTests.Services
{
    [TestClass]
    public class TemporaryStorageTest : DebugAndTestBase<Contract_TemporaryStorage>
    {
        [TestMethod]
        public void Test_HashAndPolicy()
        {
            Assert.AreEqual(NativeContract.TemporaryStorage.Hash, Contract.TemporaryStorageHash());
            Assert.AreEqual(new BigInteger(PolicyContract.MaxTemporaryStorageMaxTTL), Contract.PolicyMaxTtl());
            Assert.AreEqual(new BigInteger(0), Contract.PolicyHardforkHeight("Huyao"));
            Assert.IsNull(Contract.PolicyHardforkHeight("NotAFork"));
        }

        [TestMethod]
        public void Test_PutGetRenewDeleteAndFind()
        {
            Engine.Fee = 1_000_000_000_000_000;
            var now = (ulong)Engine.PersistingBlock.Timestamp.TotalMilliseconds;
            byte[] key = [0xAA, 0x01];
            byte[] other = [0xBB, 0x02];
            byte[] value = [0x01, 0x02];
            ulong validTill = now + 60_000;

            Assert.IsNull(Contract.Get(key));
            Assert.AreEqual(new BigInteger(0), Contract.GetExpiration(key));

            Contract.Put(key, value, validTill);
            Contract.Put(other, value, validTill + 1_000);

            CollectionAssert.AreEqual(value, Contract.Get(key));
            CollectionAssert.AreEqual(value, Contract.GetByHash(Contract.Hash, key));
            Assert.AreEqual(new BigInteger(validTill), Contract.GetExpiration(key));
            Assert.AreEqual(new BigInteger(validTill), Contract.GetExpirationByHash(Contract.Hash, key));
            Assert.AreEqual(new BigInteger(1), Contract.FindCount(new byte[] { 0xAA }));
            Assert.AreEqual(new BigInteger(1), Contract.FindCountByHash(Contract.Hash, new byte[] { 0xAA }));

            ulong renewed = validTill + 60_000;
            Contract.Renew(key, renewed);
            Assert.AreEqual(new BigInteger(renewed), Contract.GetExpiration(key));

            Contract.Delete(key);
            Assert.IsNull(Contract.Get(key));
            Assert.AreEqual(new BigInteger(0), Contract.GetExpiration(key));
            Assert.AreEqual(new BigInteger(0), Contract.FindCount(new byte[] { 0xAA }));
            CollectionAssert.AreEqual(value, Contract.Get(other));
        }

        [TestMethod]
        public void Test_ExpiredEntryIsHidden()
        {
            Engine.Fee = 1_000_000_000_000_000;
            var now = (ulong)Engine.PersistingBlock.Timestamp.TotalMilliseconds;
            byte[] key = [0xCC];
            Contract.Put(key, [0x07], now + 1_000);

            Engine.PersistingBlock.Advance(TimeSpan.FromMilliseconds(1_001));

            Assert.IsNull(Contract.Get(key));
            Assert.AreEqual(new BigInteger(0), Contract.GetExpiration(key));
            Assert.AreEqual(new BigInteger(0), Contract.FindCount(key));
        }
    }
}
