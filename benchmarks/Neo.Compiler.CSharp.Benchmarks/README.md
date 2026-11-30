# Compiler benchmarks

BenchmarkDotNet entry points for the in-process compilation path of
`CompilationEngine` and for the experimental (script-level) optimizer. They are
intentionally outside the production solution and are run explicitly so normal
library and test builds do not pay the benchmark dependency or execution cost.

Run from the repository root (the setup locates `src/Neo.SmartContract.Framework`
by walking up from the current directory):

```shell
dotnet run --project benchmarks/Neo.Compiler.CSharp.Benchmarks -c Release
```

Every BenchmarkDotNet option is passed through after `--`, for example:

```shell
# List the benchmarks
dotnet run --project benchmarks/Neo.Compiler.CSharp.Benchmarks -c Release -- --list flat

# Only the compile benchmarks, with a shorter job
dotnet run --project benchmarks/Neo.Compiler.CSharp.Benchmarks -c Release -- --filter "*CompileBenchmarks*" --job short

# Only the optimizer benchmarks
dotnet run --project benchmarks/Neo.Compiler.CSharp.Benchmarks -c Release -- --filter "*OptimizerBenchmarks*"
```

Filters are glob patterns over `Class.Method` names (without the namespace) and a
filter that matches nothing prints the list of available benchmarks.

## Contracts

All benchmarks take a `Size` parameter with three representative contracts, defined
in `Contracts/ContractSources.cs` and shared with the analyzer benchmarks (the file
is linked into `Neo.SmartContract.Analyzer.Benchmarks`):

| Size | Content |
| --- | --- |
| `Small` | One class with two storage-backed methods (tens of lines). |
| `Medium` | An NEP-17 style token with events, a witness check, a helper class and a switch (hundreds of lines). |
| `Large` | A deterministic generated contract: 96 storage-backed methods mixing loops, `switch`, `try`/`catch` and events, plus 4 helper classes (thousands of lines). |

## What is measured

`CompileBenchmarks` (per contract size, with `MemoryDiagnoser`):

| Benchmark | Measures |
| --- | --- |
| `Parse` (baseline) | Roslyn parsing of the source files only: the floor below which the compiler cannot go. |
| `Compile` | `CompilationEngine.Compile`: semantic diagnostics, instruction generation, jump compression and the serialized nef, without analyzers. |
| `CompileWithAnalyzers` | The path nccs runs by default: the analyzer suite, then compilation and artifact generation (nef, manifest, extended debug information) with `--optimize=Basic`. |

`OptimizerBenchmarks` (per contract size, on a contract compiled once in the setup):

| Benchmark | Measures |
| --- | --- |
| `CreateResults` (baseline) | Artifact generation alone (nef, manifest and extended debug information). |
| `Optimize` | `Neo.Optimizer.Optimizer.Optimize` with `OptimizationType.All`, i.e. what `--optimize=All` adds after the compile. The optimizer rewrites its inputs in place, so every invocation re-parses the serialized artifacts and always optimizes the same script. |

## Notes on the methodology

- References (including the trusted framework reference) are resolved once in the
  setup through `CompilationEngine.GetCompilation`, exactly like the compiler unit
  tests do. The measured time therefore excludes `dotnet restore`/`dotnet msbuild`,
  which the project-based entry points spawn for every compilation.
- Every benchmark returns the length of the produced script, so a broken
  compilation (or an optimizer that produces a different script) is visible in the
  results, and a contract that fails to compile throws instead of being measured.
- The analyzer overhead is the difference between `CompileWithAnalyzers` and
  `Compile` plus `CreateResults`; the optimizer cost is the `Optimize` row next to
  the `CreateResults` baseline.
