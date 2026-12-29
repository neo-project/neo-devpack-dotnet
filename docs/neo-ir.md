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

## Default Pipeline & Switches

NeoIR optimization and compile-time `NC5002` stack verification are **enabled by default** whenever `--optimize` is not `None` (including default `Basic` and `All`). When `--optimize=All` is enabled, the post-NEF optimizer runs after NeoIR for additional layout, peephole, CSE, and token/permission cleanup.

You can control NeoIR with any of four mechanisms:

1. **CLI flags (`--no-neoir` / `--neoir`)**:
   ```shell
   dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
       path/to/Contract.csproj --no-neoir
   ```
   Compose with post-NEF control-flow cleanup as well:
   ```shell
   dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
       path/to/Contract.csproj --optimize=All
   ```
2. **Optimization level flag (`--optimize=NeoIr` / `--optimize=All,NeoIr`)**:
   ```shell
   dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
       path/to/Contract.csproj --optimize=All,NeoIr
   ```
3. **Environment variable (`NEO_COMPILER_USE_NEOIR=0` / `1`)**:
   Overrides the default NeoIR setting across scripts, CI jobs, or builds when `UseNeoIr`, `OptimizeIr`, and `VerifyIr` are not set explicitly (`0`/`false`/`no`/`off` disables; `1`/`true`/`yes`/`on` enables).
4. **C# API (`CompilationOptions.UseNeoIr`)**:
   ```csharp
   var options = new CompilationOptions { UseNeoIr = false };
   ```

## CLI Options

| Flag | Description |
|------|-------------|
| `--neoir` | Explicitly enables the full NeoIR pipeline (`OptimizeIr` + `VerifyIr`; already default when `--optimize` is not `None`). |
| `--no-neoir` | Disables default NeoIR optimization and verification. |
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

| Suite | `Basic` -> `Basic + NeoIR` | `All` -> `All + NeoIR` | Static Opcode GAS (`Basic`) | `OpCode.CONVERT` (`Basic`) | `VerifyIr` (`NC5002`) |
|---|---:|---:|---:|---:|---:|
| 117 `TestContracts` | 118,090 -> 76,945 B (**-34.84%**, 110/0) | 108,790 -> 77,022 B (**-29.20%**, 89/0) | **-14.51%** (-2,377,855 datoshi) | 338 -> 227 (**-32.84%**) | **117 / 117 PASS** |
| 16 `examples/` contracts | 18,083 -> 14,363 B (**-20.57%**, 16/0) | 15,792 -> 14,339 B (**-9.20%**, 11/0) | **-37.37%** (-2,170,862 datoshi) | 162 -> 81 (**-50.00%**) | **16 / 16 PASS** |

In both suites, `Basic + NeoIR` alone produces significantly smaller scripts than classic `--optimize=All` (31,845 B smaller on `TestContracts`, 1,429 B smaller on `examples/`), eliminates a third of `CONVERT` opcodes on `TestContracts` and half on `examples/`, and comes within ~0.2% of `All + NeoIR` while preserving exact debug info with zero regressions.

## Components (`Neo.Compiler.IR`)

- **`IrModule` / `IrFunction` / `IrBasicBlock` / `IrInstruction` / `IrTypes` / `IrIntRange` / `IrOptimizationReport`**: Typed contract IR preserving static fields, method tokens, ABI export flags, basic-block edges (`FallThrough`, `UnconditionalBranch`, `ConditionalTrue`, `ConditionalFalse`, `TryCatch`, `TryFinally`, `EndTryResume`), synthesized cold outlined helpers (`IrFunctionKind.OutlinedHelper`), value-kind/interval types, optimization metrics (including rewrite-only counts and verifier rollback flags), and source locations.
- **`IrOpStackEffect` / `IrOpStackEffect.Encoding`**: Shared NeoVM opcode stack-effect metadata, operand decoding, and encoding helpers.
- **`IrBuilder`**: Lowers compiled `CompilationContext` method units (including synthesized outlined helpers) into `IrModule`, resolving direct calls, `PUSHA` pointers, ABI forwarder tail jumps, `SYSCALL` / `CALLT` / `CALLA` signatures, and sound non-null Roslyn return kinds.
- **`IrStackVerifier` / `IrStackVerifier.ExceptionFlow` / `IrStackVerifier.Execution` (`NC5002`)**: Abstractly checks evaluation-stack height balance, underflow, join-point depth consistency (including disjoint `Exact` vs `AtLeast` states), `RET` return arity, `ENDFINALLY` net zero stack delta and absolute-depth guards, nested `TRY`/`ENDTRY` exception scopes, `INITSSLOT`/`INITSLOT` uniqueness and ordering, tail-jump double-initialization, operand encodings, `StackItemType` validity, and direct `CALL` signature matches, reporting exact C# source locations when available.
- **`IrCallGraph`**: Computes rooted module reachability first (so dead-function references cannot pollute live call edges or address-taken sets), iterative post-order traversal, address-taken (`PUSHA`) targets, direct/indirect (`CALLA`) recursion, and interprocedural `NoReturn` functions (`IsNoReturn`).
- **`IrDominatorTree` / `IrLoopInfo`**: Computes Cooper-Harvey-Kennedy immediate dominators, O(1) Euler-tour dominance queries, dominance frontiers, natural loops via back-edges, loop preheaders, and per-block loop nesting depths.
- **`IrFunctionDataFlow` / `IrDataFlow` / `IrDataFlow.StateMerge` / `IrDataFlow.BranchNarrowing` / `IrDataFlow.Transfer` / `IrDataFlow.Evaluation` / `IrDataFlow.RangeEval`**: Reconstructs Stack-SSA value identities, block-entry stack phis, Def-Use chains, NeoVM value-kind lattice (`IrValueKind`), `PUSHA` pointer targets, `ByteString` constants (respecting `MaxItemSize`/`MaxComparableSize`), signed integer interval ranges (`IrIntRange`) with landmark widening, exact `ROLL`/`XDROP`/`REVERSEN`/`PICKITEM`/`WITHIN` semantics, sound `CONVERT`/`ISTYPE` nullability rules, and SCCP-style provably-dead edge pruning with path-sensitive branch-edge narrowing (including `ISTYPE` checks). External ABI parameters remain conservatively `Unknown`.
- **`IrDevirtualizer`**: Closed-world monomorphic `CALLA` devirtualization using `IrDataFlow` pointer targets (including interprocedurally seeded private-helper arguments), non-escaping immutable `_initialize` vtable arrays, and monomorphic C# `virtual`/`override` vtables, rewriting indirect `CALLA` into direct `CALL_L` to unlock downstream inlining and dead-function elimination.
- **`IrInliner` / `IrLeafInliner`**: Bottom-up multi-block CFG inlining for single-caller private helpers and single-block leaf inlining (including single-caller `SYSCALL`/`CALLT` wrappers, with reachable-only caller counting, exact zero-bloat byte budgets, and dual-era static/runtime opcode GAS non-inflation guards for multi-caller and non-private leaves so expensive opcodes such as `CONVERT`/`SETITEM`/`CAT`/`CALLT` are never duplicated), with caller/callee slot remapping, sound entry-live `PUSHNULL` local initialization, `RET -> JMP` continuation rewriting, and guards against `TRY`/`ENDTRY`, handler entries, `OutlinedHelper`, and tail-jumping ABI forwarders.
- **`IrOpCodeCostModel`**: Dual-era Pareto NeoVM opcode cost model combining pre-Huyao (`ApplicationEngine.OpCodePriceTable` datoshi prices) and Huyao hardfork base opcode weights alongside encoded byte size and instruction count (`IrSequenceCost`), providing `SelectCheapest`, `MeasureSequence`/`MeasureFunction`/`MeasureModule`, and `EstimateCallOverheadGas`.
- **`IrPriceGuidedRewriter` / `IrPriceGuidedRewriter.Conversions`**: Cost-model-guided rewriter consulting `IrOpCodeCostModel` to select strictly cheaper, Pareto-non-regressing realizations across both pricing eras. Performs aggressive `OpCode.CONVERT` elimination and strength reduction (all-8-kind identity `CONVERT`, `Null -> CONVERT`, constant and truthiness `CONVERT` folding, consumer-driven `CONVERT Boolean` and `CONVERT Integer` elision with single-block SSA copy-conservation and fault-timing guards, `Integer -> CONVERT Boolean -> NZ`, and unaliased `Buffer <-> ByteString` elision across read-only span ops, syscalls, and single-write locals), alongside Boolean/null equality simplifications, `POW 0/1/2`, power-of-2 `MUL`/`DIV`/`MOD` -> `SHL`/`SHR`/`AND`, constant-index `ROLL`/`XDROP`/`REVERSEN`/`PICK`, `PUSH0; NEWARRAY_T -> NEWARRAY0`, and minimal `PUSHDATA`/`PUSHINT` canonicalization.
- **`IrGvn` / `IrLicm`**: Dominator-tree copy propagation, mutation-aware pure unary/binary/immutable-`CONVERT` CSE/GVN (including commutative canonicalization), single-use temporary stackification (`STLOC; LDLOC` removal and `STLOC; P; LDLOC -> P; SWAP`), and zero-bloat fault-safe loop-invariant code motion (LICM) for repeated loop-header `SIZE` expressions.
- **`IrSlotAllocator`**: Chaitin-Briggs interference-graph local-slot coloring with Appel-George move coalescing (`LDLOC a; STLOC b` elimination), frame-private non-`try` backward liveness, loop-depth-weighted packing of hot locals into 1-byte `LDLOC0..6`/`STLOC0..6`, debug-info slot remap composition, and unused `INITSLOT 0, 0` removal.
- **`IrTailMerger`**: PC-relative-canonicalized identical-block deduplication and O(C * L) reversed suffix-trie cross-jumping tail merging across terminating and joining blocks.
- **`IrOutliner` / `IrOutliner.RegionAnalysis`**: Cold-path outlining for repeated guard slow paths (such as signed 32-bit/64-bit integer wraparound normalization blocks) into shared `INITSLOT`-free `IrFunctionKind.OutlinedHelper` functions with zero hot-path GAS overhead, unique helper naming across repeated runs, and exact inferred return kinds.
- **`IrOptimizer` / `IrStaticFieldOptimizer` / `IrInterproceduralSummary` / `IrPeepholeOptimizer` / `IrPeepholeOptimizer.Helpers` / `IrControlFlowSimplifier` / `IrDeadStoreEliminator`**: Orchestrates the full multi-pass optimization pipeline:
  - Interprocedural unreachable function elimination (plus `MethodToken` and inferred permission compaction on lowering).
  - Read-only static-field constant propagation (including multi-block `_initialize`), hot-frequency static-slot reordering into 1-byte `LDSFLD0..6`/`STSFLD0..6` (preserving `.nefdbgnfo` `static-variables`), and empty `_initialize` elimination.
  - Devirtualization, leaf + multi-block single-caller inlining, and interprocedural argument/return kind/constant/range/pointer summaries (with bottom-up return-kind refinement) for non-exported, non-address-taken, non-recursive private helpers.
  - DataFlow-driven constant materialization, all-8-kind identity `CONVERT` and `NZ` elimination, `ISNULL`/`ISTYPE`/`SIZE`/`SHL`/`SHR`/`PICKITEM`/`WITHIN`/`ByteString` equality folding, unconditional NeoVM strength reductions (`INC`/`DEC`/`NEGATE`/`INVERT`), typed comparison-branch fusion (`LT`/`LE`/`GT`/`GE` and homogeneous `(Integer, Integer)`/`(Boolean, Boolean)` `EQUAL`/`NOTEQUAL` + `JMPIF`/`JMPIFNOT`), stack peepholes (including post-increment `DUP; INC/DEC; ST*; DROP` and `PurePush; SWAP; ST*; DROP`), dominator-tree GVN/LICM, range-driven branch folding, `NoReturn` dead-tail pruning, jump threading, adjacent-return collapse, suffix-trie tail merging, backward live-local dead-store elimination, interference-graph slot allocation, and cold-path outlining.
  - Automatic `IrStackVerifier` rollback guard (reported via `RolledBackOnVerificationFailure`) so an invalid transformation is never emitted.
- **`IrLowerer`**: Materializes optimized IR (including synthesized outlined helpers) back into `MethodConvert` streams, rebuilds jump targets and `_callees`, preserves `.nefdbgnfo` static/local slot indices and sequence points, and relaxes jumps.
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
IrDominatorTree domTree = ir.Functions[0].BuildDominatorTree();
IrLoopInfo loopInfo = ir.Functions[0].BuildLoopInfo();
IrFunctionDataFlow flow = ir.Functions[0].AnalyzeDataFlow();
string dump = ir.Dump(includeDataFlow: true);
```
