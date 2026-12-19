# Gas snapshots

`GasSnapshot` provides deterministic gas measurements for testing compiler and contract changes. Measurements are stored by name, serialized in ordinal name order, and compared against a checked-in or generated baseline.

```csharp
var baseline = GasSnapshot.Load("baselines/transfer.json");
var current = GasSnapshot.Capture([
    ("transfer", MeasureTransfer()),
    ("mint", MeasureMint())
]);

current.AssertGasWithin(baseline, tolerance: 5);
```

`AssertGasWithin` fails when a measurement is missing, unexpectedly added, or outside the absolute tolerance. Use `Compare` when a test needs to inspect the individual differences instead of throwing.

Snapshots can be persisted with `Save` and restored with `Load`. Names should identify stable operations so that a baseline remains meaningful when the test suite evolves.

## Markdown differences

Write `current.ToMarkdown(baseline, tolerance: 100)` to a report file to compare
GAS measurements in CI. The table lists added, removed and out-of-tolerance
operations in ordinal order, with absolute changes in datoshi. Equal measurements
and changes within the tolerance are omitted. An empty comparison still includes
the table header. Numbers and line endings are independent of machine culture;
operation names are escaped for Markdown tables.

JSON baselines reject duplicate operation names, including escaped spellings of
the same name. `Measurements` is a live read-only view; use `Record` to add values
so nonnegative values and unique names remain enforced.

## CI regression reports

Baselines live in `tests/Neo.Compiler.CSharp.UnitTests/GasBaselines/*.json` under
version control. The project copies them to the test output directory, and the
representative test loads them relative to `AppContext.BaseDirectory`, not the
working directory. Missing or invalid baselines fail the test; tests never
rewrite them.

`GasRegressionReport.Evaluate(baseline, current, tolerance: 0)` applies a separate
CI policy:

| Measurement | Policy result |
| --- | --- |
| Equal GAS | Pass, unchanged |
| Lower GAS | Pass, improvement |
| Higher GAS within tolerance | Pass, within tolerance (not unchanged) |
| Higher GAS above tolerance | Fail, regression |
| Missing or unexpected operation | Fail, intentional baseline review required |

Tolerance is absolute datoshi and defaults to zero, not a percentage. Comparisons
use `Int128` to avoid overflow. The report captures private copies of both
snapshots at evaluation time and exposes read-only changes. Later calls to
`Record()` on the original snapshots cannot change the comparison or published
files. Add all measurements before evaluating.

`GasSnapshot.AssertGasWithin()` remains symmetric: a decrease beyond tolerance
also fails that API. **The regression policy does not override other tests.**
For the three representative StringBuilder operations, `UnitTest_String` checks
functional results while `UnitTest_GasSnapshotBaseline` measures GAS and applies
the regression policy. Their former duplicate exact-GAS assertions are removed,
so improvements to these operations no longer fail an exact-match check.
The checked-in JSON is their single GAS baseline. Other operations retain their
existing strict assertions; those may still fail if their own GAS changes.
Do not disable strict assertions globally.

### CI artifacts and context

When `NEO_GAS_REPORT_DIR` is set, `WriteReportIfConfiguredAndAssert()` writes
`baseline.json`, `current.json` and `gas-regression-report.md` **before** asserting
the policy. Without this variable, normal local execution creates no reports.
Publication uses the evaluated snapshots, not replacements supplied by a caller.

The `Test` job sets this directory for its full compiler and framework test
steps; it does not run those suites again. The summary step runs after the last
tracked suite and uses `always()` with the existing full-scope condition, so a
GAS assertion failure does not prevent publication. Documentation-only
selection remains unchanged.

The report is published in the job summary of the workflow run. No artifact is
uploaded. To inspect exact datoshi values, run the tests locally with
`NEO_GAS_REPORT_DIR` set and compare `baseline.json` with `current.json`. An
unavailable report is noted in the summary if tests never reached report
generation, for example because the baseline was missing.

The representative report records the loaded Neo Core assembly version, actual
compiler optimization, benchmark contract, and the engine's hardfork activation
heights. Currently these tests use Neo Core 3.10.2, optimization `All`,
`Contract_String`, and `TestEngine` protocol settings. Branch and checkout
revision are included in CI (shown as `local` outside CI); baseline history
remains in Git. Measurements and metadata are ordered ordinally and rendered
with invariant numbers, escaped Markdown and LF line endings, without timestamps.

For example, the existing representative measurements produce these rows:

| Operation | Baseline | Current | Difference | Status |
| --- | ---: | ---: | ---: | --- |
| string-builder-basic | 2600550 | 2600550 | 0 | Unchanged |
| string-builder-clear | 1916460 | 1916460 | 0 | Unchanged |
| string-builder-length | 2665110 | 2665110 | 0 | Unchanged |

The report also includes the overall result, tolerance and classification counts.

### Reproduce locally

PowerShell (reports are outside the source tree):

```powershell
$previous = $env:NEO_GAS_REPORT_DIR
try {
    $env:NEO_GAS_REPORT_DIR = Join-Path $env:TEMP "neo-gas-report"
    dotnet test tests/Neo.Compiler.CSharp.UnitTests --filter "FullyQualifiedName~UnitTest_GasSnapshotBaseline"
} finally {
    $env:NEO_GAS_REPORT_DIR = $previous
}
```

Bash:

```sh
NEO_GAS_REPORT_DIR="${TMPDIR:-/tmp}/neo-gas-report" dotnet test tests/Neo.Compiler.CSharp.UnitTests --filter "FullyQualifiedName~UnitTest_GasSnapshotBaseline"
```

### Intentional baseline updates

Investigate any change using the report and its configuration. Compiler
optimizations, Neo Core/NeoVM dependencies and protocol/hardfork updates can
change GAS; elapsed time, CPU use and allocations are not regression inputs.
Edit the checked-in JSON explicitly in a reviewed change, using `current.json`
as evidence rather than automatically accepting it. Explain every changed value,
added operation or removed operation. For other operations with strict GAS
assertions, review those assertions too if affected by a legitimate change.
Never copy an increased measurement into the baseline merely to make CI pass.

This integration adds baseline comparison and automated reporting only.
Persistent historical trend storage across runs and automated baseline governance
are not implemented, so Issue #8 is not fully complete.

## Automatic tracking in unit tests

`TestEngine.Execute` records the GAS of every execution (`ApplicationEngine.FeeConsumed`,
HALT and FAULT) into a per-test `AsyncLocal` scope (`GasExecutionTracker`). Automatic tracking is
**opt-in**: `TestBase<T>` does not track GAS and never fails because of a baseline. Inherit
`TestBaseWithGasTracking<T>` to enable it:

```csharp
public class MyTests : TestBase<MyContract> { }                   // no automatic GAS tracking
public class MyGasTests : TestBaseWithGasTracking<MyContract> { } // automatic GAS tracking
```

The internal compiler and framework suites keep tracking because their `DebugAndTestBase<T>`
inherits `TestBaseWithGasTracking<T>`. Automatic tracking is unrelated to explicit
`AssertGasConsumed` checks (and the `TestGasConsume` flag), which assert a value in the test itself.

### Tracking the standard tests (`OwnableTests<T>`, `Nep17Tests<T>`)

`OwnableTests<T>` and `Nep17Tests<T>` derive from `TestBase<T>` and stay untracked for every consumer.
A test class that inherits them (or any other base) and wants tracking implements the marker
`IGasTrackedTest` and delegates to `GasTrackingLifecycle`, the same helper used by
`TestBaseWithGasTracking<T>`, so the inherited tests are tracked without being duplicated:

```csharp
[TestClass]
public class Nep17ContractTests : Nep17Tests<Nep17ContractTemplate>, IGasTrackedTest
{
    private readonly GasTrackingLifecycle _gasTracking = new();

    [TestInitialize]
    public void BeginGasTracking() => _gasTracking.Begin(this, TestContext);

    [TestCleanup]
    public void CompleteGasTracking() => _gasTracking.Complete(this, TestContext);
}
```

`Begin` opens exactly one scope per test (it is idempotent) and `Complete` closes it. Only `[TestClass]` types
that implement `IGasTrackedTest` are part of the run inventory used to decide whether a run was complete, so
untracked classes of the same assembly never cause a false incomplete run.

`TestBaseWithGasTracking<T>`
starts the scope in `[TestInitialize]`, after the constructor has deployed the contract, so
deployment is never measured. In `[TestCleanup]` the measurements are compared with
`GasBaselines/<test assembly>/*.json` (one file per test class; large classes are split into `<Class>.partNN.json`, and all files are merged on load):

With an unmanaged baseline copied to the test output, passing tests are compared at cleanup:
an increase or a missing or unexpected execution fails the test; a decrease is an improvement.
Unexecuted tests are not compared. Without a copied baseline or managed configuration, there is no tracking.
Managed projects use the assembly-wide Update and Verify rules below instead.

Execution identifiers are `<Class>.<Method>[<case>]#<n>`, or `:<label>` when
`GasExecutionTracker.Label(...)` is used. Use `GasExecutionTracker.Exclude()` around
nondeterministic executions.

### Baselines of this repository (like `dotnet format`)

The Compiler, Framework and Template unit test projects own their baselines under `tests/<Project>/GasBaselines`.
In the Template project the NEP-11 and NEP-17 template tests (including their inherited standard tests) are
tracked; they replaced the former hardcoded `AssertGasConsumedCore` values. The project declares the `Neo.GasBaselines.Directory` and
`Neo.GasBaselines.Mode` assembly metadata in its `.csproj`. Its `[AssemblyCleanup]` calls
`GasTrackingSession.Finish` once for the assembly and still runs coverage reporting and merging if GAS verification fails.

- **Locally**, a normal `dotnet test` rewrites the committed JSON files in the source tree when the
  assembly finishes (`NEO_GAS_BASELINE_MODE=Update`, set through assembly metadata). Review and commit the
  diff. Nothing is ever pushed automatically.
- Only tests that **passed** update their entries. Failed, invalid, unstable, ignored or unexecuted tests
  keep their committed values, and obsolete entries are pruned only when the run executed every test.
  Filtered or partial runs therefore only touch what they ran. Files are written atomically under a
  per-directory lock, with deterministic UTF-8/LF/no-BOM output.
- **In CI** (`CI`/`GITHUB_ACTIONS` set, or `NEO_GAS_BASELINE_MODE=Verify`) the files are regenerated into a
  temporary directory (`NEO_GAS_BASELINE_OUTPUT_DIR`) and the run fails if they differ from the committed
  ones. CI has read-only permissions and never writes or pushes.
- The PR run also publishes, in the job summary and as the `gas-baseline-diff` artifact, every GAS difference
  against the PR target branch (`scripts/gas/compare_baselines.py <base-sha>`).
- `NEO_GAS_BASELINE_MODE=Off` disables the mechanism. External consumers of `Neo.SmartContract.Testing`
  are unaffected: it is off unless a test project opts in.

`Ownable2StepTest` starts its tracking scope before deployment so its baseline includes `_deploy`
and the native deployment fee, not just the ownership methods. It also tracks calls through
native contract update, whose GAS includes the size-dependent update fee. Use an unfiltered
framework test run to verify this baseline in `Verify` mode.

`Storage.Get`, `Put`, and `Delete` accept a `byte` key for both local and explicit contexts.
These overloads use a one-byte buffer for every key, including `00` and `80`–`FF`.

`Ownable2Step` uses `LocalStorageMap` for the owner (`FD`), pending owner (`FC`) and
initialization flag (`FB`). `Get()`, `GetBoolean()`, `Put(value)` and `Delete()` use the
exact prefix without concatenating `ByteString.Empty`. Deleting that entry leaves keys
with a suffix intact. Transfer, cancellation and renunciation reuse the authorized owner
for notifications instead of reading `FD` again.

A GAS increase is accepted by committing the regenerated baseline; reviewers see it in the diff and in the
PR summary.

#### Template baselines

The template tests compile the templates themselves (`EnsureArtifactsUpToDate`); CI additionally packs and
instantiates them first (see `.github/workflows/main.yml`). If starting without any baseline files,
create `tests/Neo.SmartContract.Template.UnitTests/GasBaselines` before the first Update run.
Generate or verify the baselines with:

```powershell
$env:NEO_GAS_BASELINE_MODE = "Update"   # regenerate tests/Neo.SmartContract.Template.UnitTests/GasBaselines
dotnet test tests/Neo.SmartContract.Template.UnitTests -c Debug

$env:NEO_GAS_BASELINE_MODE = "Verify"   # compare against the committed files without modifying them
dotnet test tests/Neo.SmartContract.Template.UnitTests -c Debug

Remove-Item Env:NEO_GAS_BASELINE_MODE
```

- `Update` rewrites the entries of the tests that passed and keeps the entries of tests that did not run.
- `Verify` fails when the configured baseline parent directory is missing, when regenerated baselines
  differ from the committed files (including GAS increases and decreases), or when any expected tracked
  test did not run and pass.
- `Off` disables automatic tracking even when baseline files were copied to the test output.

### Reports

With `NEO_GAS_REPORT_DIR` set, each tracked test writes its own `tracked-<assembly>/tests/*.tsv`.
CI runs `.github/scripts/gas/aggregate-report.ps1` even when tests fail.

#### GAS improvements

The aggregated report (`gas-tracking-report.md` / `.json`) lists every `Improvement` per assembly:

| Execution | Baseline | Current | GAS saved | Reduction |
|---|---:|---:|---:|---:|

`GAS saved = Baseline - Current` (datoshi) and `Reduction = (Baseline - Current) / Baseline * 100`
(two decimals, `0.00%` for a zero baseline). Rows are sorted by GAS saved (descending), then by
execution id. The JSON keeps `executions`, `regressions`, `improvements`, `missing` and `unexpected`,
and adds `totalGasSaved`, `largestGasSaved` and `improvementDetails` (`execution`, `baseline`,
`current`, `gasSaved`, `reductionPercent`) per assembly, plus `_totals.totalGasSaved`.

The totals are the sum of savings over measured test executions; they are not a transaction fee
estimate nor a percentage of real contract costs. Improvements pass because only a GAS increase
beyond tolerance is a regression and fails the test.

In GitHub Actions the report appears in the workflow run **Summary**. Locally, set
`NEO_GAS_REPORT_DIR`, run the tests and execute the script above, then open
`gas-tracking-report.md`.
