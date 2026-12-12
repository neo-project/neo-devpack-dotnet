// Copyright (C) 2015-2026 The Neo Project.
//
// PassManager.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler;
using Neo.Extensions;
using Neo.Json;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Neo.Optimizer;

/// <summary>Selectable post-codegen passes, listed in execution order.</summary>
[Flags]
public enum OptimizationPass
{
    None = 0,
    Peephole = 1,
    StaticFields = 2,
    ConstantFolding = 4,
    ControlFlow = 8,
    All = Peephole | StaticFields | ConstantFolding | ControlFlow
}

/// <summary>Script sizes at pass boundaries, including any pending NOP padding.</summary>
public sealed record PassMeasurement(OptimizationPass Pass, int InputBytes, int OutputBytes, TimeSpan Elapsed);

/// <summary>Optimized copies and the measurements for the passes that actually ran.</summary>
public sealed record OptimizationReport(NefFile Nef, ContractManifest Manifest, JObject? DebugInfo,
    IReadOnlyList<PassMeasurement> Measurements);

/// <summary>Schedules post-codegen passes and their required finalization.</summary>
public static class PassManager
{
    private static readonly OptimizationPass[] Order =
    [
        OptimizationPass.Peephole,
        OptimizationPass.StaticFields,
        OptimizationPass.ConstantFolding,
        OptimizationPass.ControlFlow
    ];

    /// <summary>
    /// Runs the requested passes on private copies of a serialized contract and its metadata.
    /// A nonempty plan always ends with control-flow cleanup and layout. If any step fails
    /// the exception propagates and the caller retains the original inputs.
    /// </summary>
    public static OptimizationReport OptimizeWithReport(NefFile nef, ContractManifest manifest,
        JObject? debugInfo = null, OptimizationPass passes = OptimizationPass.All)
    {
        if ((passes & ~OptimizationPass.All) != 0)
            throw new ArgumentOutOfRangeException(nameof(passes));

        var copy = NefFile.Parse(nef.ToArray(), true);
        var metadata = ContractManifest.Parse(manifest.ToJson().ToString(false));
        var debug = (JObject?)debugInfo?.Clone();
        List<PassMeasurement> measurements = [];
        if (passes != OptimizationPass.None)
        {
            metadata.Extra ??= new JObject();
            var mode = (passes | OptimizationPass.ControlFlow) == OptimizationPass.All
                ? CompilationOptions.OptimizationType.All
                : CompilationOptions.OptimizationType.Experimental;
            metadata.Extra["nef"] = new JObject { ["optimization"] = mode.ToString() };
            (copy, metadata, debug) = Run(copy, metadata, debug, passes, measurements);
        }
        return new OptimizationReport(copy, metadata, debug, measurements.AsReadOnly());
    }

    internal static (NefFile, ContractManifest, JObject?) Run(NefFile nef, ContractManifest manifest,
        JObject? debugInfo, OptimizationPass passes = OptimizationPass.All, List<PassMeasurement>? measurements = null)
    {
        // Fixed-width rewrites leave padding and other passes may expose dead
        // paths. Keep compaction, token cleanup and offset repair together.
        if (passes != OptimizationPass.None) passes |= OptimizationPass.ControlFlow;
        foreach (var pass in Order)
        {
            if ((passes & pass) == 0) continue;
            int before = nef.Script.Length;
            long start = measurements is null ? 0 : Stopwatch.GetTimestamp();
            (nef, manifest, debugInfo) = pass switch
            {
                OptimizationPass.Peephole => (Peephole.Rewrite(nef, manifest, PeepholeRule.All), manifest, debugInfo),
                OptimizationPass.StaticFields => Strategies.ApplyStaticFields(nef, manifest, debugInfo),
                OptimizationPass.ConstantFolding => ConstantFold.FoldConstants(nef, manifest, debugInfo),
                OptimizationPass.ControlFlow => Strategies.ApplyControlFlow(nef, manifest, debugInfo),
                _ => throw new InvalidOperationException()
            };
            measurements?.Add(new PassMeasurement(pass, before, nef.Script.Length, Stopwatch.GetElapsedTime(start)));
        }
        return (nef, manifest, debugInfo);
    }
}
