// Copyright (C) 2015-2026 The Neo Project.
//
// IrComparisonReporter.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.Json;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Neo.Compiler.IR;

/// <summary>
/// Captures a side-by-side size, instruction, token, and verification comparison for a single contract
/// across classic <c>Basic</c>, <c>Basic + NeoIR</c>, classic <c>All</c>, and <c>All + NeoIR</c>.
/// </summary>
public readonly record struct IrComparisonEntry(
    string ContractName,
    int BasicBytes,
    int BasicInstructions,
    int BasicTokens,
    int BasicNeoIrBytes,
    int BasicNeoIrInstructions,
    int BasicNeoIrTokens,
    int AllBytes,
    int AllInstructions,
    int AllTokens,
    int AllNeoIrBytes,
    int AllNeoIrInstructions,
    int AllNeoIrTokens,
    int VerificationDiagnosticsCount,
    IrOptimizationReport Report,
    long BasicOpcodeGas = 0,
    long BasicNeoIrOpcodeGas = 0,
    long AllOpcodeGas = 0,
    long AllNeoIrOpcodeGas = 0)
{
    public int BasicBytesSaved => BasicBytes - BasicNeoIrBytes;
    public int AllBytesSaved => AllBytes - AllNeoIrBytes;
    public long BasicOpcodeGasSaved => BasicOpcodeGas - BasicNeoIrOpcodeGas;
    public long AllOpcodeGasSaved => AllOpcodeGas - AllNeoIrOpcodeGas;
    public bool VerificationPassed => VerificationDiagnosticsCount == 0;
}

/// <summary>
/// Aggregates side-by-side NeoIR comparison entries across one or more compiled contracts.
/// </summary>
public sealed class IrComparisonSummary
{
    public IrComparisonSummary(IReadOnlyList<IrComparisonEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries;
    }

    public IReadOnlyList<IrComparisonEntry> Entries { get; }
    public int TotalBasicBytes => Entries.Sum(static e => e.BasicBytes);
    public int TotalBasicNeoIrBytes => Entries.Sum(static e => e.BasicNeoIrBytes);
    public int TotalAllBytes => Entries.Sum(static e => e.AllBytes);
    public int TotalAllNeoIrBytes => Entries.Sum(static e => e.AllNeoIrBytes);
    public int TotalBasicInstructions => Entries.Sum(static e => e.BasicInstructions);
    public int TotalBasicNeoIrInstructions => Entries.Sum(static e => e.BasicNeoIrInstructions);
    public int TotalAllInstructions => Entries.Sum(static e => e.AllInstructions);
    public int TotalAllNeoIrInstructions => Entries.Sum(static e => e.AllNeoIrInstructions);
    public long TotalBasicOpcodeGas => Entries.Sum(static e => e.BasicOpcodeGas);
    public long TotalBasicNeoIrOpcodeGas => Entries.Sum(static e => e.BasicNeoIrOpcodeGas);
    public long TotalAllOpcodeGas => Entries.Sum(static e => e.AllOpcodeGas);
    public long TotalAllNeoIrOpcodeGas => Entries.Sum(static e => e.AllNeoIrOpcodeGas);
    public int BasicImprovedCount => Entries.Count(static e => e.BasicNeoIrBytes < e.BasicBytes);
    public int BasicRegressedCount => Entries.Count(static e => e.BasicNeoIrBytes > e.BasicBytes);
    public int AllImprovedCount => Entries.Count(static e => e.AllNeoIrBytes < e.AllBytes);
    public int AllRegressedCount => Entries.Count(static e => e.AllNeoIrBytes > e.AllBytes);
    public int VerifiedPassCount => Entries.Count(static e => e.VerificationPassed);
}

/// <summary>
/// Benchmarks compiled contracts across classic and NeoIR pipelines and renders a comparison report.
/// </summary>
public static class IrComparisonReporter
{
    public static IrComparisonEntry Compare(CompilationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.CompareWithNeoIr();
    }

    public static IrComparisonSummary Compare(IEnumerable<CompilationContext> contexts)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        List<IrComparisonEntry> entries = [];
        foreach (CompilationContext context in contexts)
        {
            if (context.Success)
                entries.Add(context.CompareWithNeoIr());
        }
        return new IrComparisonSummary(entries);
    }

    internal static IrComparisonEntry MeasureFreshBaselineContext(CompilationContext freshBasic)
    {
        NefFile basicNef = freshBasic.CreateExecutable();
        ContractManifest basicManifest = freshBasic.CreateManifest();
        JObject basicDebug = freshBasic.CreateDebugInformation();

        (NefFile allNef, _, _) = Neo.Optimizer.Optimizer.Optimize(
            NefFile.Parse(basicNef.ToArray(), true),
            ContractManifest.Parse(basicManifest.ToJson().ToString(false)),
            (JObject?)basicDebug.Clone(),
            CompilationOptions.OptimizationType.All);

        int preVerifyCount = freshBasic.CreateIrModule().VerifyStack().Count;
        IrOptimizationReport report = freshBasic.OptimizeIr();
        int postVerifyCount = freshBasic.CreateIrModule().VerifyStack().Count + (report.RolledBackOnVerificationFailure ? 1 : 0);
        int verifyCount = Math.Max(preVerifyCount, postVerifyCount);

        NefFile basicIrNef = freshBasic.CreateExecutable();
        ContractManifest basicIrManifest = freshBasic.CreateManifest();
        JObject basicIrDebug = freshBasic.CreateDebugInformation();

        (NefFile allIrNef, _, _) = Neo.Optimizer.Optimizer.Optimize(
            NefFile.Parse(basicIrNef.ToArray(), true),
            ContractManifest.Parse(basicIrManifest.ToJson().ToString(false)),
            (JObject?)basicIrDebug.Clone(),
            CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr);

        (int basicInstrs, long basicGas) = MeasureScript(basicNef);
        (int basicIrInstrs, long basicIrGas) = MeasureScript(basicIrNef);
        (int allInstrs, long allGas) = MeasureScript(allNef);
        (int allIrInstrs, long allIrGas) = MeasureScript(allIrNef);

        return new IrComparisonEntry(
            ContractName: freshBasic.ContractName ?? freshBasic.TargetContract.Name,
            BasicBytes: basicNef.Script.Length,
            BasicInstructions: basicInstrs,
            BasicTokens: basicNef.Tokens.Length,
            BasicNeoIrBytes: basicIrNef.Script.Length,
            BasicNeoIrInstructions: basicIrInstrs,
            BasicNeoIrTokens: basicIrNef.Tokens.Length,
            AllBytes: allNef.Script.Length,
            AllInstructions: allInstrs,
            AllTokens: allNef.Tokens.Length,
            AllNeoIrBytes: allIrNef.Script.Length,
            AllNeoIrInstructions: allIrInstrs,
            AllNeoIrTokens: allIrNef.Tokens.Length,
            VerificationDiagnosticsCount: verifyCount,
            Report: report,
            BasicOpcodeGas: basicGas,
            BasicNeoIrOpcodeGas: basicIrGas,
            AllOpcodeGas: allGas,
            AllNeoIrOpcodeGas: allIrGas);
    }

    public static void Print(IrComparisonSummary summary, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(output);

        if (summary.Entries.Count == 0)
        {
            output.WriteLine("NeoIR Comparison Report: no compiled contracts.");
            return;
        }

        IReadOnlyList<IrComparisonEntry> ordered = summary.Entries
            .OrderByDescending(static e => e.BasicBytesSaved)
            .ThenBy(static e => e.ContractName, StringComparer.Ordinal)
            .ToArray();

        int nameWidth = Math.Clamp(ordered.Max(static e => e.ContractName.Length), 12, 36);
        output.WriteLine();
        output.WriteLine($"NeoIR Comparison Report ({ordered.Count} contract(s))");
        string header = string.Format(
            CultureInfo.InvariantCulture,
            "{0}  {1,7}  {2,17}  {3,7}  {4,17}  {5,-7}  {6}",
            "Contract".PadRight(nameWidth),
            "Basic",
            "Basic+NeoIR",
            "All",
            "All+NeoIR",
            "Verify",
            "Highlights");
        output.WriteLine(header);
        output.WriteLine(new string('-', Math.Max(header.Length + 16, 92)));

        foreach (IrComparisonEntry entry in ordered)
        {
            string name = entry.ContractName.Length > nameWidth
                ? entry.ContractName[..(nameWidth - 1)] + "~"
                : entry.ContractName.PadRight(nameWidth);
            string basicIrCol = FormatSizeWithDelta(entry.BasicNeoIrBytes, entry.BasicBytes);
            string allIrCol = FormatSizeWithDelta(entry.AllNeoIrBytes, entry.AllBytes);
            string verifyCol = entry.VerificationPassed
                ? "PASS"
                : $"FAIL({entry.VerificationDiagnosticsCount})";
            string highlights = BuildHighlights(entry);

            output.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0}  {1,7}  {2,17}  {3,7}  {4,17}  {5,-7}  {6}",
                name,
                entry.BasicBytes,
                basicIrCol,
                entry.AllBytes,
                allIrCol,
                verifyCol,
                highlights));
        }

        output.WriteLine(new string('-', Math.Max(header.Length + 16, 92)));

        if (ordered.Count > 1)
        {
            string totalBasicIr = FormatSizeWithDelta(summary.TotalBasicNeoIrBytes, summary.TotalBasicBytes);
            string totalAllIr = FormatSizeWithDelta(summary.TotalAllNeoIrBytes, summary.TotalAllBytes);
            string totalVerify = $"{summary.VerifiedPassCount}/{ordered.Count}";
            output.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0}  {1,7}  {2,17}  {3,7}  {4,17}  {5,-7}",
                "TOTAL".PadRight(nameWidth),
                summary.TotalBasicBytes,
                totalBasicIr,
                summary.TotalAllBytes,
                totalAllIr,
                totalVerify));
        }

        int basicDelta = summary.TotalBasicNeoIrBytes - summary.TotalBasicBytes;
        double basicPct = summary.TotalBasicBytes > 0 ? 100.0 * basicDelta / summary.TotalBasicBytes : 0.0;
        int allDelta = summary.TotalAllNeoIrBytes - summary.TotalAllBytes;
        double allPct = summary.TotalAllBytes > 0 ? 100.0 * allDelta / summary.TotalAllBytes : 0.0;
        int basicIrVsAll = summary.TotalBasicNeoIrBytes - summary.TotalAllBytes;

        string vsAllNote = basicIrVsAll < 0
            ? $"; Basic+NeoIR is {-basicIrVsAll} B smaller than classic All alone"
            : basicIrVsAll == 0
                ? "; Basic+NeoIR matches classic All size"
                : string.Empty;

        string gasNote = string.Empty;
        if (summary.TotalBasicOpcodeGas > 0)
        {
            long basicGasDelta = summary.TotalBasicNeoIrOpcodeGas - summary.TotalBasicOpcodeGas;
            double basicGasPct = 100.0 * basicGasDelta / summary.TotalBasicOpcodeGas;
            gasNote = string.Format(
                CultureInfo.InvariantCulture,
                "; Static opcode GAS {0:+#;-#;0} datoshi ({1:+0.00;-0.00;0.00}%)",
                basicGasDelta,
                basicGasPct);
        }

        output.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "Summary: Basic+NeoIR {0:+#;-#;0} B ({1:+0.00;-0.00;0.00}%, {2} improved, {3} regressed){4}; All+NeoIR {5:+#;-#;0} B ({6:+0.00;-0.00;0.00}%, {7} improved, {8} regressed){9}; Verify {10}/{11} PASS.",
            basicDelta,
            basicPct,
            summary.BasicImprovedCount,
            summary.BasicRegressedCount,
            vsAllNote,
            allDelta,
            allPct,
            summary.AllImprovedCount,
            summary.AllRegressedCount,
            gasNote,
            summary.VerifiedPassCount,
            ordered.Count));
    }

    private static string FormatSizeWithDelta(int after, int before)
    {
        int delta = after - before;
        double pct = before > 0 ? 100.0 * delta / before : 0.0;
        return string.Format(CultureInfo.InvariantCulture, "{0} ({1:+0.0;-0.0;0.0}%)", after, pct);
    }

    private static string BuildHighlights(IrComparisonEntry entry)
    {
        List<string> parts = [];
        int savedB = entry.BasicBytes - entry.BasicNeoIrBytes;
        if (savedB != 0)
            parts.Add(string.Format(CultureInfo.InvariantCulture, "{0:+#;-#;0}B", -savedB));
        int savedInstrs = entry.BasicInstructions - entry.BasicNeoIrInstructions;
        if (savedInstrs != 0)
            parts.Add(string.Format(CultureInfo.InvariantCulture, "{0:+#;-#;0} ins", -savedInstrs));
        if (entry.Report.UnreachableFunctionsRemoved > 0)
            parts.Add($"{entry.Report.UnreachableFunctionsRemoved} dead fn");
        if (entry.Report.CallsInlined > 0)
            parts.Add($"{entry.Report.CallsInlined} inlined");
        if (entry.Report.DeadLocalStoresRemoved > 0)
            parts.Add($"{entry.Report.DeadLocalStoresRemoved} dead st");
        if (entry.Report.LocalSlotsCompacted > 0)
            parts.Add($"{entry.Report.LocalSlotsCompacted} slots");
        if (entry.BasicTokens > entry.BasicNeoIrTokens)
            parts.Add($"{entry.BasicTokens - entry.BasicNeoIrTokens} tok");
        return parts.Count > 0 ? string.Join(", ", parts) : "unchanged";
    }

    internal static int CountInstructions(NefFile nef)
        => MeasureScript(nef).InstructionCount;

    internal static (int InstructionCount, long OpcodeGas) MeasureScript(NefFile nef)
    {
        Script script = new(nef.Script);
        int count = 0;
        long opcodeGas = 0;
        int ip = 0;
        while (ip < script.Length)
        {
            VM.Instruction ins = script.GetInstruction(ip);
            count++;
            opcodeGas += IrOpCodeCostModel.GetOpCodePrice(ins.OpCode);
            ip += ins.Size;
        }
        return (count, opcodeGas);
    }
}
