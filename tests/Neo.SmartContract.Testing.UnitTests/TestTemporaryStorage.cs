// Copyright (C) 2015-2026 The Neo Project.
//
// TestTemporaryStorage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Native;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.Linq;

namespace Neo.SmartContract.Testing.UnitTests
{
    [TestClass]
    public class TestTemporaryStorage
    {
        private TestEngine _engine = null!;

        [TestInitialize]
        public void Setup()
        {
            _engine = new TestEngine(true) { Fee = 1_000_000_000_000_000 };
            // put/delete/renew record the calling contract id. The test script is not deployed,
            // so attribute those calls to GAS, which is a native contract present in the snapshot.
            var owner = _engine.Native.GAS.Hash;
            _engine.OnGetCallingScriptHash = (_, _) => owner;
        }

        [TestMethod]
        public void TestContractIsRegisteredAtHuyao()
        {
            Assert.IsNotNull(_engine.Native.TemporaryStorage);
            Assert.AreEqual(NativeContract.TemporaryStorage.Hash, _engine.Native.TemporaryStorage.Hash);
            Assert.AreEqual(Hardfork.HF_Huyao, NativeContract.TemporaryStorage.ActiveIn);
            Assert.IsTrue(NativeContract.Contracts.Any(contract => contract.Hash == _engine.Native.TemporaryStorage.Hash));

            var manifest = Native.TemporaryStorage.Manifest;
            Assert.AreEqual("TemporaryStorage", manifest.Name);
            foreach (var method in new[] { "put", "get", "getExpiration", "delete", "find", "renew" })
                Assert.IsTrue(manifest.Abi.Methods.Any(candidate => candidate.Name == method), method);
        }

        [TestMethod]
        public void TestPutGetRenewDeleteAndFind()
        {
            var storage = _engine.Native.TemporaryStorage;
            var owner = _engine.Native.GAS.Hash;
            var now = (ulong)_engine.PersistingBlock.Timestamp.TotalMilliseconds;
            byte[] key = [0xAA, 0x01];
            byte[] other = [0xBB, 0x01];
            byte[] value = [0x01, 0x02];
            byte[] replaced = [0x03];
            ulong validTill = now + 60_000;

            Assert.IsNull(storage.Get(key));
            Assert.AreEqual(0ul, storage.GetExpiration(key));

            storage.Put(key, value, validTill);
            storage.Put(other, value, validTill);

            CollectionAssert.AreEqual(value, storage.Get(key));
            CollectionAssert.AreEqual(value, storage.Get(owner, key));
            Assert.AreEqual(validTill, storage.GetExpiration(key));
            Assert.AreEqual(validTill, storage.GetExpiration(owner, key));

            storage.Put(key, replaced, validTill);
            CollectionAssert.AreEqual(replaced, storage.Get(key));

            ulong renewed = validTill + 60_000;
            storage.Renew(key, renewed);
            Assert.AreEqual(renewed, storage.GetExpiration(key));

            // The iterator is bound to the execution snapshot, which is committed when the call
            // returns, so the entries are consumed by the contract test rather than here.
            using (var values = storage.Find([0xAA], FindOptions.ValuesOnly))
                Assert.IsNotNull(values);
            using (var keys = storage.Find(owner, [0xAA], FindOptions.KeysOnly))
                Assert.IsNotNull(keys);

            storage.Delete(key);
            Assert.IsNull(storage.Get(key));
            Assert.AreEqual(0ul, storage.GetExpiration(key));
            CollectionAssert.AreEqual(value, storage.Get(other));
        }

        [TestMethod]
        public void TestExpiredEntryIsHidden()
        {
            var storage = _engine.Native.TemporaryStorage;
            var now = (ulong)_engine.PersistingBlock.Timestamp.TotalMilliseconds;
            byte[] key = [0xCC];
            storage.Put(key, [0x01], now + 1_000);

            _engine.PersistingBlock.Advance(TimeSpan.FromMilliseconds(1_001));

            Assert.IsNull(storage.Get(key));
            Assert.AreEqual(0ul, storage.GetExpiration(key));
        }

        [TestMethod]
        public void TestPutAndRenewRejectInvalidLifetime()
        {
            var storage = _engine.Native.TemporaryStorage;
            var now = (ulong)_engine.PersistingBlock.Timestamp.TotalMilliseconds;
            byte[] key = [0xDD];

            Assert.ThrowsExactly<TestException>(() => storage.Put(key, [0x01], now - 1));
            Assert.ThrowsExactly<TestException>(() => storage.Renew(key, now + 1_000));
        }
    }
}
