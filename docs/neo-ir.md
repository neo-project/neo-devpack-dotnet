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

## CLI Options

| Flag | Description |
|------|-------------|
| `--ir` | Writes a deterministic, Stack-SSA annotated IR dump to `<Contract>.ir.txt`. |
| `--verify-ir` | Runs `IrStackVerifier` at compile time and reports stack, slot, or handler violations as `NC5002` errors. |
| `--optimize-ir` | Runs multi-pass NeoIR optimizations, verifies the result with `IrStackVerifier`, lowers back to `MethodConvert`, compacts unused `MethodToken` entries and inferred permissions, and prints a concise optimization summary. Respects `--no-inline`. |

Example:

```shell
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
    path/to/Contract.csproj \
    --optimize=All \
    --optimize-ir \
    --verify-ir \
    --ir
```

## Components (`Neo.Compiler.IR`)

- **`IrModule` / `IrFunction` / `IrBasicBlock` / `IrInstruction`**: Typed contract IR preserving static fields, method tokens, ABI export flags, basic-block edges (`FallThrough`, `UnconditionalBranch`, `ConditionalTrue`, `ConditionalFalse`, `TryCatch`, `TryFinally`, `EndTryResume`), and source locations.
- **`IrBuilder`**: Lowers compiled `CompilationContext` method units into `IrModule`, resolving direct calls, `PUSHA` pointers, ABI forwarder tail jumps, `SYSCALL` / `CALLT` / `CALLA` signatures, and sound non-null Roslyn return kinds.
- **`IrStackVerifier` (`NC5002`)**: Abstractly checks evaluation-stack height balance, underflow, join-point depth consistency, `RET` return arity, `ENDFINALLY` net zero stack delta, nested `TRY`/`ENDTRY` exception scopes, and static/local/argument slot bounds.
- **`IrCallGraph`**: Computes module root reachability, post-order traversal, address-taken (`PUSHA`) targets, and direct/indirect (`CALLA`) recursion.
- **`IrDataFlow`**: Reconstructs Stack-SSA value identities, block-entry stack phis, Def-Use chains, NeoVM value-kind lattice (`IrValueKind`), and intra-procedural local/argument type and constant flow. External ABI parameters remain conservatively `Unknown`.
- **`IrOptimizer`**:
  - Interprocedural unreachable function elimination (plus `MethodToken` and inferred permission compaction on lowering).
  - Small single-block leaf-function inlining (respecting `--no-inline`, guarding against code bloat and recursion).
  - Interprocedural argument and return kind/constant propagation for non-exported, non-address-taken, non-recursive private helpers.
  - DataFlow-driven constant materialization, `CONVERT`/`NZ` elimination, `ISNULL`/`ISTYPE` folding, typed comparison-branch fusion (`LT`/`LE`/`GT`/`GE` + `JMPIF`/`JMPIFNOT`), algebraic and stack peepholes.
  - Constant branch folding (single-predicate and relational), jump threading, jump-to-`RET` replacement, unreachable block pruning, and linear block coalescing.
  - Backward live-local dead-store elimination and hot local-slot compaction (preserving debug slot mappings and eliminating unused `INITSLOT 0, 0`).
  - Automatic `IrStackVerifier` rollback guard so an invalid transformation is never emitted.
- **`IrLowerer`**: Materializes optimized IR back into `MethodConvert` streams, rebuilds jump targets and `_callees`, preserves `.nefdbgnfo` local slot indices and sequence points, and relaxes jumps.
- **`IrPrinter`**: Emits deterministic textual dumps with optional Stack-SSA definitions, phis, and use annotations.

## Programmatic API

```csharp
CompilationContext context = engine.CompileSources("Contract.cs")[0];

IrModule ir = context.CreateIrModule();
IReadOnlyList<IrVerificationDiagnostic> diagnostics = ir.VerifyStack();
IrCallGraph callGraph = ir.BuildCallGraph();
IrFunctionDataFlow flow = ir.Functions[0].AnalyzeDataFlow();

IrOptimizationReport report = context.OptimizeIr();
string dump = context.CreateIrModule().Dump(includeDataFlow: true);
```
