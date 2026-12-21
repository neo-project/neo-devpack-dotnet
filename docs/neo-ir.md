# NeoIR (Typed Intermediate Representation)

NeoIR is a structured, typed control-flow-graph (CFG) and Stack-SSA intermediate representation built into `Neo.Compiler.CSharp`. It sits directly between C# method lowering (`MethodConvert`) and final NEF script emission, preserving exact method boundaries, ABI metadata, slot descriptors, exception handler edges, indirect call (`CALLA`) signatures, and source sequence points.

## Pipeline Position

```text
C# / Roslyn AST
  -> MethodConvert (typed method units + sequence points)
  -> [Safe] validation
  -> NeoIR (IrBuilder -> IrCallGraph / IrDataFlow -> IrOptimizer -> IrStackVerifier -> IrLowerer)
  -> NEF / Manifest / DebugInfo (.nefdbgnfo)
  -> Optional post-NEF Neo.Optimizer (--optimize=Experimental / All)
```

Because NeoIR operates before NEF serialization, it has direct access to Roslyn types, method call contracts, and debug slot mappings without reconstructing method boundaries from flat bytecode.

## One-Click Switch to NeoIR

You can enable the full NeoIR pipeline (multi-pass IR optimization + compile-time `NC5002` stack verification + live size/instruction summary) with any of four single-switch mechanisms:

1. **CLI flag (`--neoir`)**:
   ```shell
   dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
       path/to/Contract.csproj --neoir
   ```
   Compose with post-NEF optimization as well:
   ```shell
   dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
       path/to/Contract.csproj --optimize=All --neoir
   ```
2. **Optimization level flag (`--optimize=NeoIr` / `--optimize=All,NeoIr`)**:
   ```shell
   dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
       path/to/Contract.csproj --optimize=All,NeoIr
   ```
3. **Environment variable (`NEO_COMPILER_USE_NEOIR=1`)**:
   Enables NeoIR globally across existing scripts, CI jobs, or builds without modifying CLI arguments (`1`, `true`, `yes`, or `on`).
4. **C# API (`CompilationOptions.UseNeoIr`)**:
   ```csharp
   var options = new CompilationOptions { UseNeoIr = true };
   ```

## CLI Options

| Flag | Description |
|------|-------------|
| `--neoir` | One-click switch to the full NeoIR pipeline (`OptimizeIr` + `VerifyIr`) with a live before/after metrics summary. |
| `--compare-ir` | Benchmarks each compiled contract across `Basic`, `Basic+NeoIR`, `All`, and `All+NeoIR` and prints a side-by-side comparison table. |
| `--ir` | Writes a deterministic, Stack-SSA annotated IR dump to `<Contract>.ir.txt`. |
| `--verify-ir` | Runs `IrStackVerifier` at compile time and reports stack, slot, or handler violations as `NC5002` errors. |
| `--optimize-ir` | Runs multi-pass NeoIR optimizations, verifies the result with `IrStackVerifier`, lowers back to `MethodConvert`, compacts unused `MethodToken` entries and inferred permissions, and prints a concise summary. Respects `--no-inline`. |
| `--optimize=NeoIr` | Selects `OptimizationType.NeoIr` (combinable with `Basic`, `Experimental`, or `All`). |

Example side-by-side superiority report on any project:

```shell
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
    examples/Example.SmartContract.SampleRoyaltyNEP11Token/Example.SmartContract.SampleRoyaltyNEP11Token.csproj \
    --neoir --compare-ir
```

## Measured Benchmarks

Across the repository's 117 compilable `TestContracts` and 16 `examples/Example.SmartContract.*` contracts (133/133 compiling and passing `NC5002` verification with 0 regressions):

| Suite | `Basic` -> `Basic + NeoIR` | `All` -> `All + NeoIR` | Static Opcode GAS (`Basic`) | `VerifyIr` (`NC5002`) |
|---|---:|---:|---:|---:|
| 117 `TestContracts` | 118,090 -> 102,072 B (**-13.56%**, 110/0) | 108,790 -> 101,971 B (**-6.27%**, 71/0) | **-13.93%** (-2,282,512 datoshi) | **117 / 117 PASS** |
| 16 `examples/` contracts | 18,083 -> 15,179 B (**-16.06%**, 16/0) | 15,792 -> 15,171 B (**-3.93%**, 11/0) | **-1,845,294 datoshi** | **16 / 16 PASS** |

In both suites, `Basic + NeoIR` alone produces significantly smaller scripts than classic `--optimize=All` (6,718 B smaller on `TestContracts`, 613 B smaller on `examples/`) while coming within 0.1% of `All + NeoIR` and preserving exact debug info with zero regressions.

## Components (`Neo.Compiler.IR`)

- **`IrModule` / `IrFunction` / `IrBasicBlock` / `IrInstruction`**: Typed contract IR preserving static fields, method tokens, ABI export flags, basic-block edges (`FallThrough`, `UnconditionalBranch`, `ConditionalTrue`, `ConditionalFalse`, `TryCatch`, `TryFinally`, `EndTryResume`), and source locations.
- **`IrBuilder`**: Lowers compiled `CompilationContext` method units into `IrModule`, resolving direct calls, `PUSHA` pointers, ABI forwarder tail jumps, `SYSCALL` / `CALLT` / `CALLA` signatures, and sound non-null Roslyn return kinds.
- **`IrStackVerifier` (`NC5002`)**: Abstractly checks evaluation-stack height balance, underflow, join-point depth consistency, `RET` return arity, `ENDFINALLY` net zero stack delta, nested `TRY`/`ENDTRY` exception scopes, and static/local/argument slot bounds, reporting exact C# source locations when available.
- **`IrCallGraph`**: Computes module root reachability, post-order traversal, address-taken (`PUSHA`) targets, direct/indirect (`CALLA`) recursion, and interprocedural `NoReturn` functions (`IsNoReturn`).
- **`IrDataFlow`**: Reconstructs Stack-SSA value identities, block-entry stack phis, Def-Use chains, NeoVM value-kind lattice (`IrValueKind`), `ByteString` constants, signed integer interval ranges (`IrIntRange`) with landmark widening at join points, and SCCP-style provably-dead edge pruning with path-sensitive branch-edge narrowing. External ABI parameters remain conservatively `Unknown`.
- **`IrOptimizer`**:
  - Interprocedural unreachable function elimination (plus `MethodToken` and inferred permission compaction on lowering).
  - Read-only static-field constant propagation, static-slot compaction (preserving `.nefdbgnfo` `static-variables`), and empty `_initialize` elimination.
  - Small single-block leaf-function inlining (respecting `--no-inline`, guarding against code bloat and recursion).
  - Interprocedural argument and return kind/constant/range propagation for non-exported, non-address-taken, non-recursive private helpers.
  - DataFlow-driven constant materialization, `CONVERT`/`NZ` elimination, `ISNULL`/`ISTYPE`/`SIZE`/`SHL`/`SHR`/`ByteString` equality folding, unconditional NeoVM strength reductions (`INC`/`DEC`/`NEGATE`/`INVERT`), typed comparison-branch fusion (`LT`/`LE`/`GT`/`GE` + `JMPIF`/`JMPIFNOT`), and stack peepholes (including post-increment `DUP; INC/DEC; ST*; DROP`).
  - Range- and constant-driven conditional branch folding (automatically eliminating provably safe 32-bit/64-bit integer wraparound guards while preserving true overflow behavior), interprocedural `NoReturn` dead-tail pruning, jump threading, adjacent-return collapse, unreachable block pruning, and linear block coalescing.
  - Backward live-local dead-store elimination and hot local-slot compaction (preserving debug slot mappings and eliminating unused `INITSLOT 0, 0`).
  - Automatic `IrStackVerifier` rollback guard so an invalid transformation is never emitted.
- **`IrLowerer`**: Materializes optimized IR back into `MethodConvert` streams, rebuilds jump targets and `_callees`, preserves `.nefdbgnfo` static/local slot indices and sequence points, and relaxes jumps.
- **`IrComparisonReporter`**: Benchmarks compiled contracts across `Basic`, `Basic+NeoIR`, `All`, and `All+NeoIR` (bytes, instructions, method tokens, static opcode GAS via `ApplicationEngine.OpCodePriceTable`, and `NC5002` verification) without mutating the original `CompilationContext`.
- **`IrPrinter`**: Emits deterministic textual dumps with optional Stack-SSA definitions, phis, and use annotations.

## Programmatic API

```csharp
var options = new CompilationOptions { UseNeoIr = true };
CompilationContext context = new CompilationEngine(options).CompileSources("Contract.cs")[0];

IrOptimizationReport? report = context.LastIrOptimizationReport;
IrComparisonEntry comparison = context.CompareWithNeoIr();
IrComparisonReporter.Print(new IrComparisonSummary([comparison]), Console.Out);

IrModule ir = context.CreateIrModule();
IReadOnlyList<IrVerificationDiagnostic> diagnostics = ir.VerifyStack();
IrCallGraph callGraph = ir.BuildCallGraph();
IrFunctionDataFlow flow = ir.Functions[0].AnalyzeDataFlow();
string dump = ir.Dump(includeDataFlow: true);
```
