// Copyright (C) 2015-2026 The Neo Project.
//
// IrOptimizationReport.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;

namespace Neo.Compiler.IR;

/// <summary>
/// Diagnostic emitted by <see cref="IrStackVerifier"/> when an IR function violates stack or slot invariants.
/// </summary>
public readonly record struct IrVerificationDiagnostic(
    string FunctionName,
    int BlockId,
    int InstructionOffset,
    OpCode OpCode,
    string Message)
{
    internal LocationInformation? SourceLocation { get; init; }

    public override string ToString()
        => $"{FunctionName} [bb{BlockId} @0x{InstructionOffset:X4} {OpCode}]: {Message}";
}

/// <summary>
/// Summarizes structural, algebraic, conversion, inlining, slot, and script-size optimizations applied by <see cref="IrOptimizer"/>.
/// </summary>
public readonly record struct IrOptimizationReport(
    int UnreachableFunctionsRemoved,
    int UnreachableBlocksRemoved,
    int BlocksCoalesced,
    int BranchesSimplified,
    int InstructionsEliminated,
    int RedundantConversionsRemoved,
    int DeadLocalStoresRemoved,
    int LocalSlotsCompacted,
    int InitSlotsEliminated,
    int CallsInlined = 0,
    int ScriptBytesBefore = 0,
    int ScriptBytesAfter = 0,
    int InstructionsBefore = 0,
    int InstructionsAfter = 0,
    int FunctionsBefore = 0,
    int FunctionsAfter = 0,
    int MethodTokensBefore = 0,
    int MethodTokensAfter = 0,
    int InstructionsRewritten = 0,
    bool RolledBackOnVerificationFailure = false,
    long OpcodeGasBefore = 0,
    long OpcodeGasAfter = 0)
{
    public bool HasChanges =>
        UnreachableFunctionsRemoved > 0 ||
        UnreachableBlocksRemoved > 0 ||
        BlocksCoalesced > 0 ||
        BranchesSimplified > 0 ||
        InstructionsEliminated > 0 ||
        RedundantConversionsRemoved > 0 ||
        DeadLocalStoresRemoved > 0 ||
        LocalSlotsCompacted > 0 ||
        InitSlotsEliminated > 0 ||
        CallsInlined > 0 ||
        InstructionsRewritten > 0;

    public int ScriptBytesSaved => ScriptBytesBefore - ScriptBytesAfter;

    public int NetInstructionsSaved => InstructionsBefore - InstructionsAfter;

    public long OpcodeGasSaved => OpcodeGasBefore - OpcodeGasAfter;

    public double ScriptByteReductionPercent =>
        ScriptBytesBefore > 0 ? 100.0 * ScriptBytesSaved / ScriptBytesBefore : 0.0;

    public static IrOptimizationReport operator +(IrOptimizationReport a, IrOptimizationReport b) => new(
        a.UnreachableFunctionsRemoved + b.UnreachableFunctionsRemoved,
        a.UnreachableBlocksRemoved + b.UnreachableBlocksRemoved,
        a.BlocksCoalesced + b.BlocksCoalesced,
        a.BranchesSimplified + b.BranchesSimplified,
        a.InstructionsEliminated + b.InstructionsEliminated,
        a.RedundantConversionsRemoved + b.RedundantConversionsRemoved,
        a.DeadLocalStoresRemoved + b.DeadLocalStoresRemoved,
        a.LocalSlotsCompacted + b.LocalSlotsCompacted,
        a.InitSlotsEliminated + b.InitSlotsEliminated,
        a.CallsInlined + b.CallsInlined,
        InstructionsRewritten: a.InstructionsRewritten + b.InstructionsRewritten,
        RolledBackOnVerificationFailure: a.RolledBackOnVerificationFailure || b.RolledBackOnVerificationFailure);

    public string FormatSummary()
    {
        if (RolledBackOnVerificationFailure)
            return "rolled back on verification failure";
        if (!HasChanges)
            return "no changes";

        System.Collections.Generic.List<string> parts = [];
        if (UnreachableFunctionsRemoved > 0) parts.Add($"{UnreachableFunctionsRemoved} dead function(s)");
        if (CallsInlined > 0) parts.Add($"{CallsInlined} call(s) inlined");
        if (UnreachableBlocksRemoved > 0) parts.Add($"{UnreachableBlocksRemoved} dead block(s)");
        if (BlocksCoalesced > 0) parts.Add($"{BlocksCoalesced} block(s) coalesced");
        if (BranchesSimplified > 0) parts.Add($"{BranchesSimplified} branch(es) simplified");
        if (InstructionsEliminated > 0) parts.Add($"{InstructionsEliminated} instruction(s) eliminated");
        if (InstructionsRewritten > 0) parts.Add($"{InstructionsRewritten} instruction(s) rewritten");
        if (RedundantConversionsRemoved > 0) parts.Add($"{RedundantConversionsRemoved} conversion(s) removed");
        if (DeadLocalStoresRemoved > 0) parts.Add($"{DeadLocalStoresRemoved} dead store(s)");
        if (LocalSlotsCompacted > 0) parts.Add($"{LocalSlotsCompacted} local slot(s) compacted");
        if (InitSlotsEliminated > 0) parts.Add($"{InitSlotsEliminated} INITSLOT(s) removed");
        if (MethodTokensBefore > MethodTokensAfter) parts.Add($"{MethodTokensBefore - MethodTokensAfter} token(s) pruned");
        return string.Join(", ", parts);
    }

    public string FormatMetricsSummary(bool verified = false)
    {
        string verifyTag = verified ? ", verified (0 NC5002)" : string.Empty;
        if (ScriptBytesBefore > 0)
        {
            int delta = ScriptBytesAfter - ScriptBytesBefore;
            double pct = 100.0 * delta / ScriptBytesBefore;
            string instrPart = InstructionsBefore > 0
                ? string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    ", {0} -> {1} instrs ({2:+#;-#;0})",
                    InstructionsBefore,
                    InstructionsAfter,
                    InstructionsAfter - InstructionsBefore)
                : string.Empty;
            string gasPart = OpcodeGasBefore > 0 && OpcodeGasSaved != 0
                ? string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    ", {0:+#;-#;0} datoshi",
                    -OpcodeGasSaved)
                : string.Empty;
            string details = HasChanges || RolledBackOnVerificationFailure
                ? $" | {FormatSummary()}"
                : string.Empty;
            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0} -> {1} bytes ({2:+#;-#;0} B, {3:+0.0;-0.0;0.0}%){4}{5}{6}{7}",
                ScriptBytesBefore,
                ScriptBytesAfter,
                delta,
                pct,
                instrPart,
                gasPart,
                verifyTag,
                details);
        }

        if (RolledBackOnVerificationFailure)
            return $"{FormatSummary()}{verifyTag}";

        return HasChanges
            ? $"{FormatSummary()}{verifyTag}"
            : $"no changes{verifyTag}";
    }
}
