# Fuzz testing smart contracts

`Neo.SmartContract.Testing` ships a small, dependency-free set of fuzz attributes that run a test
method once per generated input. They are meant for the entry points where hand-written examples
tend to miss the odd input: token `Transfer`/`Mint`/`Burn`, ownership and role checks, parsing of
`data` payloads, and arithmetic over `BigInteger` balances.

The generator is deterministic by design. A row that fails prints its values in the test name and
is replayed exactly by re-running the test with the same seed, so every finding becomes a
reproducible regression test instead of a flaky failure.

## How it works

The attributes live in the `Neo.SmartContract.Testing.Attributes` namespace and derive from
`TestMethodAttribute`, so a fuzz method is a normal MSTest test: do **not** add `[TestMethod]` to it.
Each attribute implements `ITestDataSource` and expands into one test row per generated value.

- Every row is an independent test with its own display name, for example
  `Burn_RandomAmount_NeverUnderflows (1234)`. A failing row shows the exact input in the test
  output and in the TRX report.
- MSTest creates a new instance of the test class per row. With `TestBase<T>` that means a new
  `TestEngine` and a fresh deploy for every row, so rows never observe each other's state.
- The generated sequence only depends on the seed. The same seed always produces the same rows,
  on every machine and in every CI run.

## Attributes

| Attribute | Generates | Named properties |
|-----------|-----------|------------------|
| `[FuzzTest(iterations, seed)]` | One value per method parameter, chosen from the parameter type | `iterations` (default 20), `seed` (default `FuzzGenerator.DefaultSeed`) |
| `[FuzzInt(count, seed)]` | `int` in the inclusive range `[Min, Max]` | `Min` (`int.MinValue`), `Max` (`int.MaxValue`) |
| `[FuzzAmount(count, seed)]` | `BigInteger` in the inclusive range `[Min, Max]` | `Min` (`"0"`), `Max` (`"1000000000000000000"`), both decimal strings |
| `[FuzzString(count, seed)]` | `string` of at most `MaxLength` characters: empty, short, printable ASCII, hex-like, lowercase letters and non-ASCII content | `MaxLength` (64) |
| `[FuzzUInt160(count, seed)]` | Random script hash (`UInt160`) for recipients, callers and other accounts | - |

`count` defaults to 10 for the single-value attributes. Use a distinct `seed` per test so the rows of
two tests fuzzing the same type are not identical.

`FuzzTest` supports `int`, `uint`, `long`, `ulong`, `short`, `ushort`, `sbyte`, `byte`, `bool`,
`string`, `byte[]`, `System.Numerics.BigInteger`, `UInt160` and `UInt256`. Any other parameter type
throws `NotSupportedException` when the rows are generated.

The static `Neo.SmartContract.Testing.Fuzzing.FuzzGenerator` class exposes the same primitives
(`NextValue`, `NextInt32`, `NextInt64`, `NextAmount`, `NextString`, `NextBytes`, `NextUInt160`,
`NextUInt256`) together with `DefaultSeed` (`0x5EED`), `DefaultMaxAmount` (10^18) and
`DefaultMaxLength` (64). Use it directly when a test needs generated values inside the method body
instead of as parameters.

## Quick start

```csharp
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing.Attributes;
using System.Numerics;

[TestClass]
public class MathContractFuzzTests : TestBase<MathContract>
{
    // 50 rows, each one a different amount in [0, 10^18]
    [FuzzAmount(count: 50, seed: 0x5EED, Min = "0", Max = "1000000000000000000")]
    public void Double_NeverChangesSign(BigInteger amount)
    {
        Assert.AreEqual(amount * 2, Contract.Double(amount));
    }

    // Every parameter is fuzzed from its type
    [FuzzTest(iterations: 100, seed: 42)]
    public void Sum_IsCommutative(int a, int b)
    {
        Assert.AreEqual(Contract.Sum(a, b), Contract.Sum(b, a));
    }
}
```

Run them like any other test:

```shell
dotnet test --filter "FullyQualifiedName~FuzzTests"
```

## Example: NEP-17 Transfer, Mint and Burn

The NEP-17 example ships with
[NEP17FuzzTests.cs](../../examples/Example.SmartContract.NEP17.UnitTests/NEP17FuzzTests.cs), which
fuzzes the three token entry points of `SampleNep17Token`. Each test sets up a known state, calls
the contract with the generated input and checks the NEP-17 invariants that must hold for *every*
input.

| Test | Generated input | Invariants checked |
|------|-----------------|--------------------|
| `Transfer_RandomAmount_MovesTheAmountOrNothing` | amount in `[0, 1_000_000]` with a balance of `500_000` | funded transfer moves exactly the amount and emits one `Transfer`; an amount above the balance returns `false` and changes nothing; total supply is conserved |
| `Transfer_RandomRecipient_GainsWhatTheSenderLoses` | random `UInt160` recipient | what the sender loses is what the recipient gains, for any recipient account |
| `Transfer_RandomData_DoesNotAffectTheTransfer` | random `string` data | the `data` argument is opaque: it never changes balances or supply |
| `Mint_RandomAmount_CreditsTheAccountAndTheSupply` | amount in `[1, 10^18]` | balance and supply grow by the amount; one `Transfer(null, to, amount)` event |
| `Burn_RandomAmount_NeverUnderflows` | amount in `[0, 2000]` with a balance of `1000` | burning up to the balance reduces balance and supply; burning more throws and leaves the state untouched |
| `Mint_RandomCaller_IsRejected` | random `UInt160` used as the transaction signer | only the owner or the minter can mint; any other signer fails without side effects |
| `Transfer_BoundaryCases`, `Burn_BoundaryCases` | fixed rows: `0`, `1`, the whole balance and one above it | the same invariants as the fuzz tests, on the exact boundaries |

The core of the burn test shows the pattern: branch on the expected outcome, then assert the state,
the supply and the emitted events for that branch. The fuzz test and the boundary rows share the
same body, so a boundary case can never drift away from the invariant.

```csharp
[FuzzAmount(count: 40, seed: 0x5EED + 2, Min = "0", Max = "2000")]
public void Burn_RandomAmount_NeverUnderflows(BigInteger amount) => CheckBurn(amount);

private void CheckBurn(BigInteger amount)
{
    SignInAs(Minter);
    Contract.Mint(AliceAccount, 1000);
    BigInteger supply = Supply();
    var transfers = SubscribeToTransfer();

    if (amount <= 1000)
    {
        Contract.Burn(AliceAccount, amount);

        Assert.AreEqual(1000 - amount, Balance(AliceAccount));
        Assert.AreEqual(supply - amount, Supply());
        Assert.AreEqual(amount.IsZero ? 0 : 1, transfers.Count);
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
```

## Reproducing and pinning a failure

1. **Read the row.** The failed test name contains the generated values, for example
   `Burn_RandomAmount_NeverUnderflows (1001)`. Include the values in assertion messages when a
   row has several inputs.
2. **Replay it.** Re-run the test with the same seed; the same rows are generated in the same order,
   so the failure reproduces on every machine.
3. **Pin it.** Once the contract is fixed, keep the exact input as a plain `[DataRow]` test next to
   the fuzz test. It documents the bug and runs in every CI build, independent of the generator.

```csharp
// Attribute arguments cannot be BigInteger: pass the value as long and convert in the body
[TestMethod]
[DataRow(0L)]
[DataRow(1001L)]  // The value found by the fuzz test
public void Burn_BoundaryCases(long amount) => CheckBurn(amount);
```

Do not change the seed to make a failure disappear. Either the contract is wrong, and the test found
a real bug, or the test asserts something the contract is not supposed to guarantee, and the
assertion is wrong.

## Best practices

**Assert invariants, not examples.** A fuzz test runs one body against many inputs, so the body
must describe what is true for *all* of them: conservation of the total supply, a rejected call
changes no state and emits no event, a successful call emits exactly one event with the expected
arguments, `senderLoss == recipientGain`. Checking a single expected value only works when the
value can be computed from the input.

**Bound the domain to what the contract can reach.** `FuzzAmount` draws uniformly from `[Min, Max]`;
with the default `Max` of 10^18 almost every row is a huge number. Set `Min`/`Max` around the
interesting region, and set up the fixture so both outcomes are reachable. In the burn example the
balance is `1000` and the range is `[0, 2000]`, so roughly half of the rows exercise the success
path and half the rejection path. A range where one branch is unreachable tests nothing.

**Add explicit boundary rows.** Random draws almost never produce the exact boundaries. Cover
`0`, `1`, the full balance, the balance plus one and the maximum amount with `[DataRow]` tests, and
let the fuzz test explore everything in between. Put the shared body in a helper that both the fuzz
test and the boundary rows call, as `CheckBurn` in the example does.

**Keep everything seeded.** Never use `Random` without a seed, `DateTime.Now`, `Guid.NewGuid()` or
unordered collections to generate inputs: a failure that cannot be replayed cannot be fixed. Use a
different seed per test method; the default seed is the same for every attribute instance, so two
`FuzzUInt160` tests without an explicit seed would receive identical accounts.

**Fuzz the caller, not only the arguments.** Access-control bugs are found by combining a generated
account with `Engine.SetTransactionSigners`, as `Mint_RandomCaller_IsRejected` does. Generate one
account per row and assert that every caller that is not authorized fails without side effects,
including the zero address, the contract itself and existing accounts.

**Check side effects of failed calls.** Subscribe to the contract events before the call and compare
the balances and the supply after it. For a rejected call assert `0` events and unchanged state;
this is where reentrancy and partial-update bugs show up.

**Expect exceptions through the testing layer.** An exception thrown by the contract surfaces as
`Neo.SmartContract.Testing.Exceptions.TestException`; assert it with
`Assert.ThrowsExactly<TestException>`. Calls that return `false` instead of throwing must be
asserted on the returned value.

**Treat nullable artifact results as a signal.** Generated artifacts return `BigInteger?`, `bool?`
and so on because a faulty call returns nothing. Dereference with `!.Value` only after the call was
expected to succeed; an `InvalidOperationException` from `null` means the contract faulted.

**Keep CI runs small, run deep locally.** Each row deploys the contract, so the 178 rows of the
NEP-17 example take about four seconds. Twenty to fifty rows per test is a good default for CI. For
a deeper exploration raise `count` or loop over `FuzzGenerator` with several seeds in a local run, and
promote any finding to a `[DataRow]` regression test.

```csharp
// Local exploration: 10 000 rows over 100 seeds, not meant for CI.
[TestMethod]
public void Burn_DeepLocalRun()
{
    for (int seed = 0; seed < 100; seed++)
    {
        var random = new Random(seed);
        for (int i = 0; i < 100; i++)
        {
            TestBaseSetup(NefFile, Manifest); // Fresh engine and deploy, like a new row
            // ... sign in again: the new engine starts with the default signers
            BigInteger amount = FuzzGenerator.NextAmount(random, 0, 2000);
            // ... the same body as Burn_RandomAmount_NeverUnderflows
        }
    }
}
```

**Fuzzing does not replace gas checks.** Fuzz rows assert behaviour, not cost. Keep
`AssertGasConsumed` and gas snapshots (see [gas-snapshots.md](gas-snapshots.md)) on fixed
scenarios, so a change that makes a path more expensive is still detected.

## Limitations

- The generator is purely generative: it does not use coverage feedback and does not mutate the
  input of a previous row. Steer it with `Min`/`Max`, `MaxLength` and the fixture state.
- `FuzzTest` only supports the parameter types listed above. Arrays of other types, enums, classes
  and structs need a single-value attribute and a manual mapping, or `FuzzGenerator` inside the test.
- Rows are independent: a row cannot build on the state of the previous row. Sequences of calls
  must be generated inside the method body with `FuzzGenerator`.

## The compiler fuzz harness

The fuzz attributes test a contract against generated inputs. The `neofuzz` harness in
`tests/Neo.Compiler.CSharp.Fuzzing` tests the compiler itself: it generates and mutates C# sources,
compiles each one with the optimizer on and off, executes generated calls against both artifacts in a
`TestEngine`, and compares the results with each other and with the same calls executed on the CLR by
a separate worker process. The search is coverage guided over the emitted instructions, and a
`--corpus` directory persists the inputs that reached new coverage across campaigns.

```shell
dotnet run --project tests/Neo.Compiler.CSharp.Fuzzing -- --seed 7 --iterations 1000 --output artifacts/fuzz
dotnet run --project tests/Neo.Compiler.CSharp.Fuzzing -- --help
```

| Option | Meaning |
|--------|---------|
| `--seed <n>` | Seed of the campaign (default 20261021) |
| `--iterations <n>` | Number of fuzz iterations (default 500) |
| `--timeout <sec>` | Wall-clock budget of the whole campaign |
| `--iteration-timeout <sec>` | Budget per iteration (default 30) |
| `--output <dir>` | Directory for `findings.json` and the reproducer files |
| `--corpus <dir>` | Directory that persists the coverage corpus |
| `--no-coverage-guidance` | Keep every compiled source in the corpus instead of only those reaching new coverage |
| `--analyzer-probe` | Fuzz the analyzer suite instead of the compiler: generated, mutated and incomplete sources must not crash an analyzer, and the diagnostics must be deterministic and well formed |

The exit code is `0` when no defect was found, `1` when at least one was, and `2` on a harness
failure. Every iteration is classified as `Clean` or `Rejected` (a normal compiler diagnostic, which is
expected for most generated sources), or as one of the defect outcomes: `InternalError` (NC5001),
`CompilerCrash`, `Hang`, `NonDeterministic`, `DifferentialMismatch`, `SlowExecution`,
`SuspiciousFailure` and `DeploymentFailure`.

Findings that differ only in concrete numbers are grouped by signature and counted, so a systematic
defect is reported once with an occurrence count instead of thousands of times. With `--output` the
run writes `findings.json` (`outcome`, `occurrences`, `detail`, `exception` and `source` per finding)
and one standalone `repro-NNN-<Outcome>.cs` file per finding, ready to be pasted into a compiler unit
test. A clean run deletes the previous `findings.json` and reproducers from the directory, so a stale
report never reads as a live finding. Beyond the default campaign the harness has focused probes
(ABI, rejection, structs, tuples, events, operators, control flow, storage maps, cross-contract);
`Program.cs` lists them all. Findings that match an already-reported defect are counted as suppressed,
and a campaign stops early after three consecutive iterations over the per-iteration budget.

A finding is fixed like any other compiler bug: paste the reproducer into `tests/Neo.Compiler.CSharp.UnitTests`
as a test that asserts the correct output, fix the compiler and keep the test. The reproducer is
regenerated by re-running the harness with the same seed.

## See also

- [Neo.SmartContract.Testing README](../../src/Neo.SmartContract.Testing/README.md): `TestBase<T>`,
  forged signatures, event testing and coverage.
- [Gas snapshots](gas-snapshots.md): deterministic GAS measurements and baselines.
- [Security testing guide](../security/security-testing.md): access-control, overflow and
  reentrancy test planning.
