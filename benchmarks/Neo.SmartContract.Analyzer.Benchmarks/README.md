# Neo analyzer benchmarks

This project measures the complete `NeoAnalyzerSuite` (and each analyzer alone)
against contracts of representative sizes that reference the real Neo framework.
It is intentionally isolated from the normal test solution so performance runs do
not affect package or contract test timings.

Run a short smoke build with:

```shell
dotnet build benchmarks/Neo.SmartContract.Analyzer.Benchmarks/Neo.SmartContract.Analyzer.Benchmarks.csproj
```

Run from the repository root with:

```shell
dotnet run --project benchmarks/Neo.SmartContract.Analyzer.Benchmarks -c Release
```

Every BenchmarkDotNet option is passed through after `--`, for example:

```shell
# Only the full-suite benchmarks, with a shorter job
dotnet run --project benchmarks/Neo.SmartContract.Analyzer.Benchmarks -c Release -- --filter "AnalyzerBenchmarks.*" --job short

# Only the per-analyzer breakdown
dotnet run --project benchmarks/Neo.SmartContract.Analyzer.Benchmarks -c Release -- --filter "*SingleAnalyzer*"

# A single analyzer
dotnet run --project benchmarks/Neo.SmartContract.Analyzer.Benchmarks -c Release -- --filter "*LinqUsageAnalyzer*"
```

Filters are glob patterns over `Class.Method` names (without the namespace) and a
filter that matches nothing prints the list of available benchmarks.

## Contracts

The benchmarks take a `Size` parameter with three contracts, defined in
`benchmarks/Neo.Compiler.CSharp.Benchmarks/Contracts/ContractSources.cs` and linked
into this project, so the compiler and the analyzer benchmarks measure the same
input:

| Size | Content |
| --- | --- |
| `Small` | One class with two storage-backed methods (tens of lines). |
| `Medium` | An NEP-17 style token with events, a witness check, a helper class and a switch (hundreds of lines). |
| `Large` | A deterministic generated contract: 96 storage-backed methods mixing loops, `switch`, `try`/`catch` and events, plus 4 helper classes (thousands of lines). |

The compilation references `Neo.SmartContract.Framework` (project reference) next
to the platform assemblies, so every analyzer resolves Neo types (`SmartContract`,
`StorageMap`, attributes, natives) exactly as it does in a real project instead of
against stubs.

## What is measured

`AnalyzerBenchmarks` (per contract size, with `MemoryDiagnoser`):

| Benchmark | Measures |
| --- | --- |
| `SemanticDiagnostics` (baseline) | The semantic diagnostics of the compilation, which is what the compiler computes when `RunAnalyzers` is off: the baseline for the analyzer overhead. |
| `AnalyzeContract` | The full suite through `CompilationWithAnalyzers.GetAnalyzerDiagnosticsAsync()`, as run by nccs and by the IDE. |

`SingleAnalyzerBenchmarks` (on the large contract, one row per analyzer of the
suite): runs each analyzer alone so the most expensive ones stand out.

## Notes on the methodology

- The sources are parsed once in the setup; parsing is measured separately by the
  compiler benchmarks.
- A fresh `CSharpCompilation` is created for every invocation: Roslyn caches
  semantic information on the compilation instance, and reusing it would hide
  most of the cost.
- The analyzer overhead is the difference between `AnalyzeContract` and
  `SemanticDiagnostics` for the same size; the allocation columns show the same
  for memory.
