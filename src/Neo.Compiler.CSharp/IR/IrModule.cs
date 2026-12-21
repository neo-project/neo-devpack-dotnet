// Copyright (C) 2015-2026 The Neo Project.
//
// IrModule.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using System;
using System.Collections.Generic;

namespace Neo.Compiler.IR;

/// <summary>
/// Top-level NeoIR container for a compiled Neo N3 smart contract, holding static slot metadata,
/// external method tokens, and all intra-contract <see cref="IrFunction"/> control-flow graphs.
/// </summary>
public sealed class IrModule
{
    private readonly Dictionary<int, IrFunction> _functionsByEntryOffset = [];

    public IrModule(
        string contractName,
        int staticSlotCount,
        IReadOnlyList<IrFunction> functions,
        IReadOnlyList<IrSlotDescriptor>? staticFields = null,
        IReadOnlyList<MethodToken>? methodTokens = null)
    {
        if (string.IsNullOrWhiteSpace(contractName))
            throw new ArgumentException("Contract name cannot be empty.", nameof(contractName));
        ArgumentNullException.ThrowIfNull(functions);

        ContractName = contractName;
        StaticSlotCount = staticSlotCount;
        Functions = functions;
        StaticFields = staticFields ?? [];
        MethodTokens = methodTokens ?? [];

        foreach (IrFunction function in functions)
        {
            _functionsByEntryOffset[function.EntryOffset] = function;
        }
    }

    public string ContractName { get; }
    public int StaticSlotCount { get; }
    public IReadOnlyList<IrSlotDescriptor> StaticFields { get; }
    public IReadOnlyList<MethodToken> MethodTokens { get; }
    public IReadOnlyList<IrFunction> Functions { get; }
    public IReadOnlyDictionary<int, IrFunction> FunctionsByEntryOffset => _functionsByEntryOffset;

    /// <summary>
    /// Optional mapping from original static slot indices to compacted static slot indices after optimization.
    /// </summary>
    internal IReadOnlyDictionary<byte, byte>? StaticSlotRemap { get; init; }

    /// <summary>
    /// Runs abstract evaluation-stack and slot-bounds verification across every function in the module.
    /// </summary>
    public IReadOnlyList<IrVerificationDiagnostic> VerifyStack()
        => IrStackVerifier.Verify(this);

    /// <summary>
    /// Constructs the interprocedural call and function-pointer reference graph for this module.
    /// </summary>
    public IrCallGraph BuildCallGraph()
        => IrCallGraph.Build(this);

    /// <summary>
    /// Runs multi-pass NeoIR optimizations (dead-function pruning, leaf inlining, interprocedural type/constant
    /// propagation, type-driven conversion/algebraic peepholes, CFG simplification/coalescing, liveness-based
    /// dead-store elimination, and dead local-slot compaction) and returns a verified optimized module.
    /// </summary>
    public (IrModule Module, IrOptimizationReport Report) Optimize(int maxIterations = 4, bool enableInlining = true)
        => IrOptimizer.Optimize(this, maxIterations, enableInlining);

    /// <summary>
    /// Formats a deterministic human-readable representation of the module's functions and CFGs.
    /// </summary>
    public string Dump(bool includeDataFlow = false)
        => IrPrinter.Print(this, includeDataFlow);
}
