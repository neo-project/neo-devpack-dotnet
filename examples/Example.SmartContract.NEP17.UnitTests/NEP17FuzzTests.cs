using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Attributes;
using Neo.SmartContract.Testing.Exceptions;
using Neo.SmartContract.Testing.TestingStandards;
using System.Numerics;

namespace Example.SmartContract.NEP17.UnitTests
{
    /// <summary>
    /// Fuzz tests of the token entry points. The same body runs once per generated row and checks
    /// the NEP-17 invariants, so a bug behind any generated input fails its own, replayable row.
    /// </summary>
    /// <remarks>
    /// Every row gets a fresh <see cref="TestBase{T}"/> (a new TestEngine and a new deploy), and the
    /// generated sequence only depends on the seed: a failing row shows its values in the test name
    /// and is replayed by running the test again with the same seed. See
    /// <c>docs/testing/fuzz-testing.md</c> for the full guide.
    /// </remarks>
    [TestClass]
    public class NEP17FuzzTests : TestBase<SampleNep17Token>
    {
        // Distinct seeds per test keep the rows of the FuzzAmount tests independent of each other.
        private const int TransferSeed = 0x5EED, MintSeed = 0x5EED + 1, BurnSeed = 0x5EED + 2, CallerSeed = 0x5EED + 3;

        // The contract is deployed with a default minter; read it from the contract instead of
        // hard-coding an address, so the example keeps working when the contract is customized.
        private UInt160 Minter => Contract.Minter!;

        private static readonly UInt160 AliceAccount = TestEngine.AliceAccount;

        private static readonly UInt160 BobAccount = TestEngine.BobAccount;

        private void SignInAs(UInt160 account) =>
            Engine.SetTransactionSigners(new Signer { Account = account, Scopes = WitnessScope.Global });

        private List<(UInt160? from, UInt160? to, BigInteger? amount)> SubscribeToTransfer()
        {
            var transfers = new List<(UInt160?, UInt160?, BigInteger?)>();
            Contract.OnTransfer += (from, to, amount) => transfers.Add((from, to, amount));
            return transfers;
        }

        private static void AssertTransfer((UInt160? from, UInt160? to, BigInteger? amount) transfer, UInt160? from, UInt160? to, BigInteger amount)
        {
            Assert.AreEqual(from, transfer.from);
            Assert.AreEqual(to, transfer.to);
            Assert.AreEqual(amount, transfer.amount);
        }

        // The artifact returns BigInteger? because a faulty call returns nothing; fail loudly instead of computing with null.
        private BigInteger Balance(UInt160 account) => Contract.BalanceOf(account)!.Value;

        private BigInteger Supply() => Contract.TotalSupply!.Value;

        [FuzzAmount(count: 30, seed: TransferSeed, Min = "0", Max = "1000000")]
        public void Transfer_RandomAmount_MovesTheAmountOrNothing(BigInteger amount) => CheckTransfer(amount);

        // Explicit boundaries next to the fuzz test: random draws almost never produce them.
        // Attribute arguments cannot be BigInteger, so the rows pass the value as long.
        [TestMethod]
        [DataRow(0L)]
        [DataRow(1L)]
        [DataRow(500_000L)]  // The whole balance
        [DataRow(500_001L)]  // One above the balance
        public void Transfer_BoundaryCases(long amount) => CheckTransfer(amount);

        private void CheckTransfer(BigInteger amount)
        {
            // Alice holds half of the generated range, so both outcomes are exercised.
            SignInAs(Minter);
            Contract.Mint(AliceAccount, 500_000);
            SignInAs(AliceAccount);
            BigInteger supply = Supply();
            var transfers = SubscribeToTransfer();

            bool? result = Contract.Transfer(AliceAccount, BobAccount, amount);

            if (amount <= 500_000)
            {
                Assert.IsTrue(result, "A funded and signed transfer must succeed.");
                Assert.AreEqual(500_000 - amount, Balance(AliceAccount));
                Assert.AreEqual(amount, Balance(BobAccount));
                // NEP-17: the Transfer event is emitted even for a zero amount.
                Assert.AreEqual(1, transfers.Count);
                AssertTransfer(transfers[0], AliceAccount, BobAccount, amount);
            }
            else
            {
                // Insufficient balance: false, and nothing changed.
                Assert.IsFalse(result, "A transfer above the balance must be rejected.");
                Assert.AreEqual(500_000, Balance(AliceAccount));
                Assert.AreEqual(0, Balance(BobAccount));
                Assert.AreEqual(0, transfers.Count);
            }

            // Conservation law: a transfer never creates or destroys tokens.
            Assert.AreEqual(supply, Supply());
        }

        [FuzzUInt160(count: 30, seed: TransferSeed)]
        public void Transfer_RandomRecipient_GainsWhatTheSenderLoses(UInt160 recipient)
        {
            SignInAs(Minter);
            Contract.Mint(AliceAccount, 100);
            SignInAs(AliceAccount);
            BigInteger supply = Supply();

            Assert.IsTrue(Contract.Transfer(AliceAccount, recipient, 1));

            Assert.AreEqual(supply, Supply());
            BigInteger senderLoss = 100 - Balance(AliceAccount);
            BigInteger recipientGain = Balance(recipient) - (recipient == AliceAccount ? 100 : 0);
            Assert.AreEqual(recipient == AliceAccount ? 0 : 1, senderLoss);
            Assert.AreEqual(senderLoss, recipientGain);
        }

        [FuzzString(count: 20, seed: TransferSeed, MaxLength = 64)]
        public void Transfer_RandomData_DoesNotAffectTheTransfer(string data)
        {
            // The data argument is opaque to the token: for an account recipient it is ignored,
            // and nothing the caller passes there may change the outcome of the transfer.
            SignInAs(Minter);
            Contract.Mint(AliceAccount, 10);
            SignInAs(AliceAccount);

            Assert.IsTrue(Contract.Transfer(AliceAccount, BobAccount, 10, data));

            Assert.AreEqual(0, Balance(AliceAccount));
            Assert.AreEqual(10, Balance(BobAccount));
            Assert.AreEqual(10, Supply());
        }

        [FuzzAmount(count: 30, seed: MintSeed, Min = "1", Max = "1000000000000000000")]
        public void Mint_RandomAmount_CreditsTheAccountAndTheSupply(BigInteger amount)
        {
            SignInAs(Minter);
            BigInteger supply = Supply();
            var transfers = SubscribeToTransfer();

            Contract.Mint(BobAccount, amount);

            Assert.AreEqual(amount, Balance(BobAccount));
            Assert.AreEqual(supply + amount, Supply());
            // NEP-17: minting is a transfer from nobody.
            Assert.AreEqual(1, transfers.Count);
            AssertTransfer(transfers[0], null, BobAccount, amount);
        }

        [FuzzAmount(count: 40, seed: BurnSeed, Min = "0", Max = "2000")]
        public void Burn_RandomAmount_NeverUnderflows(BigInteger amount) => CheckBurn(amount);

        [TestMethod]
        [DataRow(0L)]
        [DataRow(1L)]
        [DataRow(1000L)]  // The whole balance
        [DataRow(1001L)]  // One above the balance
        public void Burn_BoundaryCases(long amount) => CheckBurn(amount);

        private void CheckBurn(BigInteger amount)
        {
            // Alice holds the middle of the generated range, so both outcomes are exercised.
            SignInAs(Minter);
            Contract.Mint(AliceAccount, 1000);
            BigInteger supply = Supply();
            var transfers = SubscribeToTransfer();

            if (amount <= 1000)
            {
                Contract.Burn(AliceAccount, amount);

                Assert.AreEqual(1000 - amount, Balance(AliceAccount));
                Assert.AreEqual(supply - amount, Supply());
                // NEP-17: burning is a transfer to nobody, except for a zero amount.
                Assert.AreEqual(amount.IsZero ? 0 : 1, transfers.Count);
                if (!amount.IsZero) AssertTransfer(transfers[0], AliceAccount, null, amount);
            }
            else
            {
                // Burning more than the balance is rejected and leaves the state untouched.
                Assert.ThrowsExactly<TestException>(() => Contract.Burn(AliceAccount, amount));

                Assert.AreEqual(1000, Balance(AliceAccount));
                Assert.AreEqual(supply, Supply());
                Assert.AreEqual(0, transfers.Count);
            }
        }

        [FuzzUInt160(count: 20, seed: CallerSeed)]
        public void Mint_RandomCaller_IsRejected(UInt160 caller)
        {
            // Only the owner or the minter may mint; any other signer is rejected without side effects.
            SignInAs(caller);

            Assert.ThrowsExactly<TestException>(() => Contract.Mint(BobAccount, 1));

            Assert.AreEqual(0, Balance(BobAccount));
            Assert.AreEqual(0, Supply());
        }
    }
}
