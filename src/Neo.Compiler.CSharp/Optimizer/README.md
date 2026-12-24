# Neo Smart Contract Optimizer

The Neo Compiler includes a powerful bytecode optimizer that reduces contract size and gas consumption. This document describes the available optimization strategies.

## Overview

Optimization happens in two layers:

1. **In-codegen cleanup** — applied while bytecode is generated, regardless of the optimization level (except `None`): NOP removal, short-form jump encoding (preferring 1-byte `JMP` over `JMP_L` when the target is in range), and pruning of unused local slots.
2. **Post-codegen strategy passes** — the strategies described below. These run **only** at the `Experimental` and `All` levels; the default `Basic` level does *not* run them.

## Optimization Types

The compiler supports different optimization levels through the `OptimizationType` enum:

```csharp
[Flags]
public enum OptimizationType : byte
{
    None = 0,
    Basic = 1,
    Experimental = 2,
    All = Basic | Experimental
}
```

### Available Options

| Option | Value | Description |
|--------|-------|-------------|
| `None` | 0 | No optimization at all, including the in-codegen cleanup. Outputs raw compiled bytecode. |
| `Basic` | 1 | **Default.** In-codegen cleanup only (NOP removal and short-form jump encoding). The post-codegen strategy passes below are not run. |
| `Experimental` | 2 | Runs the post-codegen strategy passes (peephole, reachability/dead-code, jump folding & compression) in addition to the in-codegen cleanup. |
| `All` | 3 | `Basic \| Experimental` — the full set of optimizations. Currently equivalent to `Experimental` plus the in-codegen cleanup. |

### Usage Examples

```csharp
// Programmatic usage
var options = new CompilationOptions
{
    Optimize = OptimizationType.Basic  // Safe optimizations only
};

var options = new CompilationOptions
{
    Optimize = OptimizationType.All    // Maximum optimization
};

var options = new CompilationOptions
{
    Optimize = OptimizationType.None   // No optimization
};
```

```bash
# Command line usage
nccs MyContract.csproj --optimize none         # No optimization
nccs MyContract.csproj --optimize basic        # Basic optimizations (default)
nccs MyContract.csproj --optimize experimental # Experimental only
nccs MyContract.csproj --optimize all          # All optimizations
```

## Optimization Strategies

> These strategy passes run only at the `Experimental` and `All` levels (see the table above).

### 1. Peephole Optimization (`Peephole.cs`)

**Purpose**: Pattern-based local optimizations that replace inefficient instruction sequences with more efficient equivalents.

**Key Optimizations**:
- **Dead local stores** (`RemoveDeadLocalStores`) propagates liveness backwards across branches and loops with an unambiguous `INITSLOT` frame. It removes literal or in-range slot loads and their stores when the destination is overwritten before a read or dies at `RET`. At unknown exits and potential faults it assumes every slot may be read. Calls, arithmetic, allocations and field reads are never discarded by this rule.
- **Push/drop removal** (`RemovePushDrop`): removes a stack-producing instruction whose result is immediately discarded by `DROP`
- **Stack-operation fusion** (`StackOpFusion`): combines equivalent adjacent stack permutations such as `SWAP DROP -> NIP`, and rewrites in place around a stack-independent producer (`DUP X SWAP -> X OVER`, one-byte `X OVER SWAP -> DUP X`, and `SWAP X SWAP -> X ROT`)
- **Redundant DUP/DROP removal** (`RemoveDupDrop`): eliminates a `DUP` whose value is immediately dropped or overwritten
- **Arithmetic strength reduction** (`StrengthReduceArithmetic`): rewrites constant arithmetic to cheaper equivalents such as `PUSH1 ADD`/`SUB` to `INC`/`DEC`, `PUSHM1 MUL`/`DIV` to `NEGATE`, `PUSHM1 XOR` to `INVERT`, and `PUSH2 POW` to `DUP MUL`
- **Non-zero simplification** (`UseNz`): collapses compare-against-zero sequences
- **Boolean-negation folding** (`FoldNotInEqual`, `FoldNotInJmp`): folds a `NOT` into the following `EQUAL`/`NOTEQUAL` or conditional jump

Arithmetic constant folding runs as a separate strategy pass (see `ConstantFold.cs` below); `PUSH1 PUSH2 ADD` is folded to `PUSH3` at the `Experimental` and `All` levels.

### 2. Jump Compression (`JumpCompresser.cs`)

**Purpose**: Optimizes jump instructions by using shorter jump variants when possible.

**Key Optimizations**:
- Converts `JMP_L` (5 bytes) to `JMP` (2 bytes) when target is within range
- Removes redundant jumps (jump to next instruction)
- Chains consecutive jumps
- Inverts a conditional jump followed by an unconditional jump when the conditional target falls through after the jump (`Jcc T; JMP U; T:` becomes `J!cc U; T:`), removing the unconditional jump from both paths and generated code. The rewrite is limited to forward targets with no external entry, pointer target, or exception handling context.

**Benefits**: Significant size reduction in contracts with many branches.

### 3. Reachability Analysis (`Reachability.cs`)

**Purpose**: Identifies and removes unreachable code paths.

**Key Optimizations**:
- Detects dead code after unconditional jumps/returns
- Removes unused exception handlers
- Eliminates unreachable branches

#### Conditional propagation through locals

Before folding conditional jumps, the optimizer summarizes each block using
entry parameters, literal truth values and local copies. A copy binds to the
value at the time of the load. A join keeps a fact only when all executable
incoming edges agree. Newly reachable edges and loop back edges can invalidate
facts, so the optimizer waits for the worklist to settle before rewriting.

The analysis only replaces local loads used directly by boolean branches.
It never substitutes a boolean for an integer in data uses. Method entries,
handler targets and continuations after a possible finally start without facts.

### 4. Miscellaneous Optimizations (`Miscellaneous.cs`)

**Purpose**: Various small optimizations that don't fit other categories.

**Key Optimizations**:
- **Method-token rewriting** (`RemoveMethodToken`): drops unused method tokens and renumbers `CALLT` operands accordingly
- **Producer canonicalization**: before final layout, reorders adjacent stack-independent constant/slot loads followed by `SWAP`, `REVERSE3`, `REVERSE4` or a positive constant-count `REVERSEN` into the resulting order and removes the reversal (for example `LDARG0 LDARG1 SWAP -> LDARG1 LDARG0`); running after the instruction-generating passes also covers patterns exposed by scalar inlining, constant folding and control-flow rewrites

(NOP removal is part of the in-codegen cleanup, not a strategy pass.)

#### Reusing stored expressions

The optimizer records ordered binary scalar expressions of arguments and
locals that have already been stored in a local. A later evaluation can load
that slot if every incoming path agrees. Writes invalidate dependent facts.
Calls, mutations, unknown operations, method entries, exception handlers and
unresolved back edges prevent reuse. This introduces no new slots.

### 5. Constant Folding (`ConstantFold.cs`)

**Purpose**: Folds operations whose operands are both constant pushes into a single constant push.

**Key Optimizations**:
- **Arithmetic folding** (`FoldConstants`): `PUSH7 PUSH5 ADD` becomes `PUSH12`; also `SUB`, `MUL`, `DIV`, `MOD`, `MIN`, `MAX`
- **Bitwise folding**: `AND`, `OR`, `XOR`, `SHL`, `SHR` on constant pairs
- **Comparison folding**: `NUMEQUAL`, `NUMNOTEQUAL`, `LT`, `LE`, `GT`, `GE` on constant pairs produce `PUSHT`/`PUSHF`
- **Boolean folding**: `NOT` on a constant, `BOOLAND`/`BOOLOR` on constant boolean pairs
- **Byte-string folding**: `SIZE` of a constant byte string, `EQUAL`/`NOTEQUAL` of constant byte strings
- **Unary numeric folding**: `ABS` on constant integers

**Notes**:
- Runs after `InitStaticToConst`, so combinations of statically initialized fields (for example `static readonly int A = 7, B = 5; A + B`) are folded.
- Runs before `FoldConstantConditionalJump`, so comparisons folded to `PUSHT`/`PUSHF` then feed constant-conditional jump folding.
- Division by a constant zero is left unfolded to preserve the runtime fault.
- `CAT` is left unfolded because its mutable `Buffer` result cannot be replaced by an immutable `ByteString` push.
- Patterns whose operands or operation are jump or exception-handler targets are left unfolded.

### 6. Local value numbering (`LocalValueNumbering.cs`)

After unreachable code is removed, the optimizer numbers ordered expressions
within each basic block. If an identical scalar result is still one of the
top two stack items, the repeated calculation becomes `DUP` or `OVER`.
For example, `(x - y) * (x - y)` requires one subtraction and a duplicate.
The first evaluation stays in place, including any fault it may raise.
Stores, calls, unsupported operations and control-flow boundaries end reuse.
Field reads may occur inside a scalar expression, but the pass never
duplicates the result of `PICKITEM` directly.

## Usage

The in-codegen cleanup runs by default (level `Basic`). The post-codegen strategy
passes require the `Experimental` or `All` level. Control it via compiler options:

```bash
# Default: Basic — in-codegen cleanup only
nccs MyContract.csproj

# Disable all optimization (including the in-codegen cleanup)
nccs MyContract.csproj --optimize none

# Run the post-codegen strategy passes
nccs MyContract.csproj --optimize experimental
nccs MyContract.csproj --optimize all
```

## Measuring individual passes

`PassManager.OptimizeWithReport` runs on private copies of a valid NEF, manifest
and optional debug data. A failed pass throws without changing the supplied
assets. The regular compiler uses the same schedule without copying the inputs
or recording timings.

```csharp
var report = PassManager.OptimizeWithReport(nef, manifest, debugInfo,
    OptimizationPass.Peephole | OptimizationPass.ConstantFolding);
foreach (var step in report.Measurements)
    Console.WriteLine($"{step.Pass} {step.InputBytes} -> {step.OutputBytes} bytes in {step.Elapsed}");
```

The fixed order is peephole rewriting, static-field simplification, constant
folding and control-flow cleanup. Every nonempty selection includes the last
stage for compaction, token cleanup and offset repair. Byte counts include any
pending NOP padding, so a local rewrite can show savings only at compaction.
`OptimizationPass.None` returns copies without executing passes. Timings measure
compiler work and have no effect on the emitted contract.

## Architecture

```
Optimizer/
├── Analysers/           # Code analysis utilities
│   ├── InstructionCoverage.cs
│   └── TryCatchFinallyCoverage.cs
├── AssetBuilder/        # Output generation
│   ├── DebugInfoBuilder.cs
│   └── OptimizedScriptBuilder.cs
├── Strategies/          # Optimization strategies
│   ├── ScriptGraph.cs          # Persistent graph, rewrites, reachability, final layout
│   ├── Peephole.cs    # Fixed-length local rewrites using NOP placeholders
│   └── Strategies.cs # Ordered built-in transformations
├── BasicOptimizer.cs    # Main optimizer entry point
└── DumpNef.cs           # NEF file utilities
```

## Adding New Optimizations

1. Add local fixed-width rewrites to `NPeephole`, or graph transformations to
   `ScriptGraph` without emitting assets midway.
2. Invoke the transformation from `Strategies.Run` in the required semantic phase.
3. Add VM differential tests and artifact-level offset/debug checks.

## Performance Impact

Typical optimization results:
- **Size reduction**: 10-30% smaller bytecode
- **Gas savings**: 5-20% lower execution cost
- **Compilation time**: Minimal overhead (~100ms)

## See Also

- [Neo Compiler Documentation](../../docs/)
- [NeoVM Instruction Reference](https://docs.neo.org/docs/n3/reference/neo_vm)
