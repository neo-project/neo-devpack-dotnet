// Copyright (C) 2015-2026 The Neo Project.
//
// Nep11NewTokenIdTest.cs file belongs to the neo project and is free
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
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.SmartContract.Testing.Extensions;
using Neo.SmartContract.Testing.TestingStandards;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace Neo.SmartContract.Framework.UnitTests
{
    [TestClass]
    public class Nep11NewTokenIdTest : DebugAndTestBase<Contract_Nep11NewTokenId>
    {
        // Nep11Token.Prefix_TokenId
        private static readonly byte[] CounterKey = [0x02];

        private static byte[] Hex(string hex) => Convert.FromHexString(hex);

        /// <summary>
        /// Independent model of the id derivation: SHA256(salt) the first time, SHA256(salt || previous counter bytes) afterwards.
        /// </summary>
        private static byte[] ExpectedId(byte[] salt, byte[]? previousCounter) =>
            SHA256.HashData(previousCounter is null ? salt : salt.Concat(previousCounter).ToArray());

        private static byte[] CounterBytes(long counter) => new BigInteger(counter).ToByteArray();

        private static byte[]? StoredCounter(Contract_Nep11NewTokenId contract) =>
            contract.Storage.TryGet(CounterKey, out var value) ? value.ToArray() : null;

        private static (TestEngine Engine, Contract_Nep11NewTokenId Contract) DeployUpTo(Hardfork enabledUpTo)
        {
            var settings = TestEngine.Default with
            {
                Hardforks = TestEngine.Default.Hardforks.ToImmutableDictionary(
                    p => p.Key,
                    p => p.Key <= enabledUpTo ? 0u : uint.MaxValue)
            };
            var engine = new TestEngine(settings, true);
            engine.SetTransactionSigners(Alice);
            return (engine, engine.Deploy<Contract_Nep11NewTokenId>(Contract_Nep11NewTokenId.Nef, Contract_Nep11NewTokenId.Manifest));
        }

        [TestMethod]
        public void FirstTokenId_IsSha256OfSalt_AndPersistsCounterOne()
        {
            var salt = Hex("A1B2C3");
            Assert.IsFalse(Contract.Storage.Contains(CounterKey));

            var id = Contract.GenerateTokenIdWithSalt(salt);

            CollectionAssert.AreEqual(SHA256.HashData(salt), id);
            CollectionAssert.AreEqual(new byte[] { 0x01 }, StoredCounter(Contract));
            Assert.AreEqual(BigInteger.One, Contract.Storage.GetInteger(CounterKey));
        }

        [TestMethod]
        public void SuccessiveTokenIds_AreDifferent_MatchTheModel_AndTheCounterGrows()
        {
            var salt = Hex("0102");
            var ids = new List<byte[]>();
            byte[]? previous = null;

            for (int i = 1; i <= 6; i++)
            {
                var id = Contract.GenerateTokenIdWithSalt(salt)!;

                CollectionAssert.AreEqual(ExpectedId(salt, previous), id, $"Token id #{i}");
                previous = CounterBytes(i);
                CollectionAssert.AreEqual(previous, StoredCounter(Contract), $"Counter after token id #{i}");
                ids.Add(id);
            }

            Assert.HasCount(ids.Count, ids.Select(Convert.ToHexString).Distinct().ToArray());
        }

        [TestMethod]
        public void Counter_IsKeptBetweenIndependentInvocations()
        {
            var salt = Hex("0102");
            Contract.GenerateTokenIdWithSalt(salt);
            Contract.GenerateTokenIdWithSalt(salt);
            Contract.GenerateTokenIdWithSalt(salt);
            var checkpoint = Engine.Storage.Checkpoint();

            // A handle created independently over the same engine continues the persisted counter
            var other = Engine.FromHash<Contract_Nep11NewTokenId>(Contract.Hash, true);
            var fourth = other.GenerateTokenIdWithSalt(salt)!;
            CollectionAssert.AreEqual(ExpectedId(salt, CounterBytes(3)), fourth);
            CollectionAssert.AreEqual(CounterBytes(4), StoredCounter(Contract));

            // Replaying from the same persisted state gives the same id again
            Engine.Storage.Restore(checkpoint);
            CollectionAssert.AreEqual(CounterBytes(3), StoredCounter(Contract));
            CollectionAssert.AreEqual(fourth, Contract.GenerateTokenIdWithSalt(salt));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("42")]
        [DataRow("0102030405")]
        [DataRow("00")]
        [DataRow("00000000")]
        [DataRow("00FF00")]
        [DataRow("80")]
        [DataRow("FFFE80")]
        [DataRow("7F80FF")]
        public void TokenIds_MatchTheModel_ForDifferentSalts(string saltHex)
        {
            var salt = Hex(saltHex);
            byte[]? previous = null;

            for (int i = 1; i <= 3; i++)
            {
                CollectionAssert.AreEqual(ExpectedId(salt, previous), Contract.GenerateTokenIdWithSalt(salt), $"Token id #{i}");
                previous = CounterBytes(i);
                CollectionAssert.AreEqual(previous, StoredCounter(Contract));
            }
        }

        [TestMethod]
        [DataRow(0L, "", "01")]
        [DataRow(1L, "01", "02")]
        [DataRow(127L, "7F", "8000")]
        [DataRow(128L, "8000", "8100")]
        [DataRow(255L, "FF00", "0001")]
        [DataRow(256L, "0001", "0101")]
        [DataRow(32767L, "FF7F", "008000")]
        [DataRow(32768L, "008000", "018000")]
        public void CounterTransitions_KeepTheBinaryRepresentation(long previous, string previousHex, string nextHex)
        {
            var salt = Hex("A1B2C3");
            // 0 is not stored: the counter does not exist until the first token id
            if (previous != 0) Assert.IsTrue(Hex(previousHex).SequenceEqual(CounterBytes(previous)), "The test data must be the canonical representation");

            if (previous != 0) Contract.Storage.Put(CounterKey, new BigInteger(previous));
            CollectionAssert.AreEqual(previous == 0 ? null : Hex(previousHex), StoredCounter(Contract));

            var id = Contract.GenerateTokenIdWithSalt(salt);

            CollectionAssert.AreEqual(ExpectedId(salt, previous == 0 ? null : Hex(previousHex)), id);
            CollectionAssert.AreEqual(Hex(nextHex), StoredCounter(Contract));
            Assert.AreEqual(new BigInteger(previous + 1), Contract.Storage.GetInteger(CounterKey));
        }

        [TestMethod]
        public void DefaultSalt_IsTheExecutingScriptHash()
        {
            var hash = Contract.Hash.ToArray();
            var initial = Engine.Storage.Checkpoint();

            var first = Contract.GenerateTokenId();
            CollectionAssert.AreEqual(SHA256.HashData(hash), first);
            CollectionAssert.AreEqual(CounterBytes(1), StoredCounter(Contract));

            var second = Contract.GenerateTokenId();
            CollectionAssert.AreEqual(ExpectedId(hash, CounterBytes(1)), second);
            CollectionAssert.AreEqual(CounterBytes(2), StoredCounter(Contract));

            // The overload without parameters uses the contract hash as salt
            Engine.Storage.Restore(initial);
            Assert.IsNull(StoredCounter(Contract));
            CollectionAssert.AreEqual(first, Contract.GenerateTokenIdWithSalt(hash));
            CollectionAssert.AreEqual(second, Contract.GenerateTokenId());
        }

        [TestMethod]
        public void Storage_BelongsToTheExecutingContract()
        {
            var manifest = Contract_Nep11NewTokenId.Manifest;
            manifest.Name = "Contract_Nep11NewTokenId_Other";
            var other = Engine.Deploy<Contract_Nep11NewTokenId>(Contract_Nep11NewTokenId.Nef, manifest);
            Assert.AreNotEqual(Contract.Hash, other.Hash);
            Assert.AreNotEqual(Contract.Storage.Id, other.Storage.Id);

            var contractStorageBefore = Contract.Storage.Export().ToString();
            var otherId = other.GenerateTokenId();

            CollectionAssert.AreEqual(SHA256.HashData(other.Hash.ToArray()), otherId);
            CollectionAssert.AreEqual(CounterBytes(1), StoredCounter(other));
            Assert.IsFalse(Contract.Storage.Contains(CounterKey));
            Assert.AreEqual(contractStorageBefore, Contract.Storage.Export().ToString());

            var otherStorageBefore = other.Storage.Export().ToString();
            var id = Contract.GenerateTokenId();

            CollectionAssert.AreEqual(SHA256.HashData(Contract.Hash.ToArray()), id);
            CollectionAssert.AreNotEqual(otherId, id);
            CollectionAssert.AreEqual(CounterBytes(1), StoredCounter(Contract));
            Assert.AreEqual(otherStorageBefore, other.Storage.Export().ToString());
        }

        [TestMethod]
        [DataRow(CallFlags.AllowCall)]
        [DataRow(CallFlags.WriteStates | CallFlags.AllowCall)]
        [DataRow(CallFlags.ReadOnly)]
        public void MissingStatePermissions_StillFail(CallFlags flags)
        {
            var salt = Hex("A1B2C3");
            Contract.GenerateTokenIdWithSalt(salt);
            var counter = StoredCounter(Contract);
            var storage = Engine.Storage.Export().ToString();

            Engine.CallFlags = flags;
            var withSalt = Assert.ThrowsExactly<TestException>(() => Contract.GenerateTokenIdWithSalt(salt));
            var defaultSalt = Assert.ThrowsExactly<TestException>(() => Contract.GenerateTokenId());
            Engine.CallFlags = CallFlags.All;

            Assert.Contains("Cannot call this SYSCALL with the flag", withSalt.Message);
            Assert.Contains("Cannot call this SYSCALL with the flag", defaultSalt.Message);

            CollectionAssert.AreEqual(counter, StoredCounter(Contract));
            Assert.AreEqual(storage, Engine.Storage.Export().ToString());
        }

        [TestMethod]
        public void StatePermissions_AreEnough()
        {
            var salt = Hex("A1B2C3");

            Engine.CallFlags = CallFlags.States | CallFlags.AllowCall;
            var id = Contract.GenerateTokenIdWithSalt(salt);
            Engine.CallFlags = CallFlags.All;

            CollectionAssert.AreEqual(SHA256.HashData(salt), id);
            CollectionAssert.AreEqual(CounterBytes(1), StoredCounter(Contract));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void NewTokenId_ExecutesLocalStorageSyscalls(bool useDefaultSalt)
        {
            var salt = Hex("A1B2C3");
            using (GasExecutionTracker.Exclude())
            {
                for (int i = 0; i < 2; i++)
                {
                    _ = useDefaultSalt ? Contract.GenerateTokenId() : Contract.GenerateTokenIdWithSalt(salt);
                }
            }

            // Read only the syscalls hit by this overload, not those in unrelated inherited methods.
            var coverage = Contract.GetCoverage();
            Assert.IsNotNull(coverage);
            var syscalls = coverage.Lines
                .Where(hit => !hit.OutOfScript && hit.Hits > 0 && hit.Instruction.OpCode == OpCode.SYSCALL)
                .Select(hit => hit.Instruction.TokenU32)
                .ToHashSet();

            Assert.Contains(ApplicationEngine.System_Storage_Local_Get.Hash, syscalls);
            Assert.Contains(ApplicationEngine.System_Storage_Local_Put.Hash, syscalls);
            Assert.DoesNotContain(ApplicationEngine.System_Storage_GetContext.Hash, syscalls);
            Assert.DoesNotContain(ApplicationEngine.System_Storage_GetReadOnlyContext.Hash, syscalls);
            Assert.DoesNotContain(ApplicationEngine.System_Storage_Get.Hash, syscalls);
            Assert.DoesNotContain(ApplicationEngine.System_Storage_Put.Hash, syscalls);
        }

        // Fee (datoshi) of the three consecutive GenerateTokenIdWithSalt calls, measured before and after using local storage
        private static readonly Dictionary<Hardfork, (long[] Before, long[] After)> HardforkFees = new()
        {
            [Hardfork.HF_Faun] = ([5690630, 5898070, 5898070], [5689970, 5897410, 5897410]),
            [Hardfork.HF_Gorgon] = ([5690630, 5898070, 5898070], [5689970, 5897410, 5897410]),
            [Hardfork.HF_Huyao] = ([2742574, 2642996, 2642996], [2742068, 2642489, 2642489]),
            [Hardfork.HF_Iara] = ([2742574, 2642996, 2642996], [2742068, 2642489, 2642489]),
            [Hardfork.HF_Jackalope] = ([2742574, 2642996, 2642996], [2742068, 2642489, 2642489]),
        };

        [TestMethod]
        public void TokenIds_AreTheSame_InEveryHardforkWithLocalStorage()
        {
            var salt = Hex("A1B2C3");
            var hardforks = Enum.GetValues<Hardfork>().Where(h => h >= Hardfork.HF_Faun).ToArray();
            CollectionAssert.AreEquivalent(HardforkFees.Keys.ToArray(), hardforks, "A new hardfork needs its GAS expectations");

            foreach (var hardfork in hardforks)
            {
                var (engine, contract) = DeployUpTo(hardfork);
                byte[]? previous = null;

                for (int i = 1; i <= 3; i++)
                {
                    using (GasExecutionTracker.Label($"{hardfork}-{i}"))
                    {
                        CollectionAssert.AreEqual(ExpectedId(salt, previous), contract.GenerateTokenIdWithSalt(salt), $"{hardfork} token id #{i}");
                    }
                    var (before, after) = HardforkFees[hardfork];
                    Assert.AreEqual(after[i - 1], engine.FeeConsumed.Value, $"{hardfork} GAS #{i}");
                    Assert.IsLessThan(before[i - 1], engine.FeeConsumed.Value, $"{hardfork} GAS #{i} must stay below the pre-optimization cost");
                    previous = CounterBytes(i);
                    CollectionAssert.AreEqual(previous, StoredCounter(contract), $"{hardfork} counter #{i}");
                }
            }
        }

        private void GasScenario(string label, Action prepare, Action call, long before, long after)
        {
            var initial = Engine.Storage.Checkpoint();
            using (GasExecutionTracker.Exclude()) prepare();
            using (GasExecutionTracker.Label(label)) call();
            AssertGasConsumed(after);
            Assert.IsLessThan(before, Engine.FeeConsumed.Value, $"{label}: GAS must stay below the pre-optimization cost");
            Engine.Storage.Restore(initial);
        }

        // before = fee (datoshi) with Storage.CurrentContext + Get/Put, after = fee with Storage.Get/Put (local); both include the ~270621 Contract.Call overhead
        [TestMethod]
        public void Gas_Scenarios()
        {
            var salt = Hex("A1B2C3");
            var longSalt = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

            GasScenario("first", () => { }, () => Contract.GenerateTokenIdWithSalt(salt), 2742574, 2742068);
            GasScenario("second", () => Contract.GenerateTokenIdWithSalt(salt), () => Contract.GenerateTokenIdWithSalt(salt), 2642996, 2642489);
            GasScenario("existing-counter", () => Contract.Storage.Put(CounterKey, new BigInteger(1000)), () => Contract.GenerateTokenIdWithSalt(salt), 2642996, 2642489);
            GasScenario("empty-salt", () => { }, () => Contract.GenerateTokenIdWithSalt([]), 2742574, 2742068);
            GasScenario("multi-byte-salt", () => { }, () => Contract.GenerateTokenIdWithSalt(longSalt), 2742574, 2742068);
            GasScenario("transition-127-128", () => Contract.Storage.Put(CounterKey, new BigInteger(127)), () => Contract.GenerateTokenIdWithSalt(salt), 2742996, 2742489);
            GasScenario("transition-255-256", () => Contract.Storage.Put(CounterKey, new BigInteger(255)), () => Contract.GenerateTokenIdWithSalt(salt), 2642996, 2642489);
            GasScenario("transition-32767-32768", () => Contract.Storage.Put(CounterKey, new BigInteger(32767)), () => Contract.GenerateTokenIdWithSalt(salt), 2742996, 2742489);
            GasScenario("default-salt", () => { }, () => Contract.GenerateTokenId(), 2742741, 2742234);
            GasScenario("default-salt-second", () => Contract.GenerateTokenId(), () => Contract.GenerateTokenId(), 2643170, 2642663);
        }
    }
}
