// Copyright (C) 2015-2026 The Neo Project.
//
// Program.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Neo.Benchmarks;
using Neo.SmartContract.Analyzer;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

var config = DefaultConfig.Instance.WithOptions(ConfigOptions.DisableOptimizationsValidator);
// One switcher for both classes, so a filter can select any benchmark and a
// filter that matches nothing prints the available benchmarks instead of failing.
// Without a selection the switcher would prompt interactively, so a bare run
// selects everything.
if (!args.Any(a => a is "--filter" or "--list" or "--help" or "-h" or "--attribute" or "--categories" or "--anyCategories"))
{
    args = [.. args, "--filter", "*"];
}

BenchmarkSwitcher.FromTypes([typeof(AnalyzerBenchmarks), typeof(SingleAnalyzerBenchmarks)]).Run(args, config);

/// <summary>
/// Runs the complete <see cref="NeoAnalyzerSuite"/> against contracts of
/// different sizes, next to the plain semantic diagnostics of the same
/// sources, so the analyzer overhead is directly comparable to what the
/// compiler does without analyzers.
/// </summary>
[MemoryDiagnoser]
public class AnalyzerBenchmarks
{
    [Params(ContractSize.Small, ContractSize.Medium, ContractSize.Large)]
    public ContractSize Size { get; set; }

    private ImmutableArray<SyntaxTree> _syntaxTrees;
    private ImmutableArray<MetadataReference> _references;
    private ImmutableArray<DiagnosticAnalyzer> _analyzers;

    [GlobalSetup]
    public void Setup()
    {
        _syntaxTrees = AnalyzerWorkspace.Parse(Size);
        _references = AnalyzerWorkspace.CreateReferences();
        _analyzers = NeoAnalyzerSuite.Create();
    }

    /// <summary>
    /// Semantic diagnostics only, which is what the compiler computes when
    /// <c>RunAnalyzers</c> is off: the baseline for the analyzer overhead.
    /// </summary>
    [Benchmark(Baseline = true)]
    public int SemanticDiagnostics()
    {
        var compilation = CreateCompilation();
        return _syntaxTrees.Sum(tree => compilation.GetSemanticModel(tree).GetDiagnostics().Length);
    }

    /// <summary>
    /// The full analyzer suite, as run by nccs and by the IDE.
    /// </summary>
    [Benchmark]
    public int AnalyzeContract()
    {
        return CreateCompilation()
            .WithAnalyzers(_analyzers)
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult()
            .Length;
    }

    private CSharpCompilation CreateCompilation() =>
        AnalyzerWorkspace.CreateCompilation("NeoAnalyzerBenchmark", _syntaxTrees, _references);
}

/// <summary>
/// Runs each analyzer of the suite alone, on the large contract, to point at
/// the most expensive ones. Filter by name, e.g. <c>--filter *Linq*</c>.
/// </summary>
[MemoryDiagnoser]
public class SingleAnalyzerBenchmarks
{
    [ParamsSource(nameof(AnalyzerNames))]
    public string AnalyzerName { get; set; } = string.Empty;

    private ImmutableArray<SyntaxTree> _syntaxTrees;
    private ImmutableArray<MetadataReference> _references;
    private DiagnosticAnalyzer _analyzer = null!;

    public static IEnumerable<string> AnalyzerNames() => NeoAnalyzerSuite.Create()
        .Select(analyzer => analyzer.GetType().Name);

    [GlobalSetup]
    public void Setup()
    {
        _syntaxTrees = AnalyzerWorkspace.Parse(ContractSize.Large);
        _references = AnalyzerWorkspace.CreateReferences();
        _analyzer = NeoAnalyzerSuite.Create().Single(analyzer => analyzer.GetType().Name == AnalyzerName);
    }

    [Benchmark]
    public int AnalyzeWithSingleAnalyzer()
    {
        return AnalyzerWorkspace.CreateCompilation("NeoSingleAnalyzerBenchmark", _syntaxTrees, _references)
            .WithAnalyzers([_analyzer])
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult()
            .Length;
    }
}
