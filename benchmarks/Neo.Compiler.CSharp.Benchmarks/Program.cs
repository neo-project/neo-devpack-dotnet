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
using Microsoft.CodeAnalysis.CSharp;
using Neo.Benchmarks;
using Neo.Compiler;
using Neo.Extensions;
using Neo.Json;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using System.IO;
using System.Linq;

// The compiler references the Neo toolchain assemblies, which are shipped as
// executable tooling and can trigger BenchmarkDotNet's dependency validator.
var config = DefaultConfig.Instance.WithOptions(ConfigOptions.DisableOptimizationsValidator);
// One switcher for both classes, so a filter can select any benchmark and a
// filter that matches nothing prints the available benchmarks instead of failing.
// Without a selection the switcher would prompt interactively, so a bare run
// selects everything.
if (!args.Any(a => a is "--filter" or "--list" or "--help" or "-h" or "--attribute" or "--categories" or "--anyCategories"))
{
    args = [.. args, "--filter", "*"];
}

BenchmarkSwitcher.FromTypes([typeof(CompileBenchmarks), typeof(OptimizerBenchmarks)]).Run(args, config);

/// <summary>
/// Measures the in-process compilation path of <see cref="CompilationEngine"/>
/// on contracts of different sizes: parsing, conversion to NeoVM instructions,
/// and the analyzer pass that nccs runs by default.
/// </summary>
[MemoryDiagnoser]
public class CompileBenchmarks
{
    [Params(ContractSize.Small, ContractSize.Medium, ContractSize.Large)]
    public ContractSize Size { get; set; }

    private CompilationEnvironment _environment = null!;

    [GlobalSetup]
    public void Setup() => _environment = new CompilationEnvironment(Size);

    /// <summary>
    /// Roslyn parsing only: the floor below which the compiler cannot go.
    /// </summary>
    [Benchmark(Baseline = true)]
    public int Parse()
    {
        var parseOptions = CompilationEnvironment.CreateOptions().GetParseOptions();
        return _environment.SourceFiles.Sum(path => CSharpSyntaxTree
            .ParseText(File.ReadAllText(path), options: parseOptions, path: path)
            .GetRoot().FullSpan.Length);
    }

    /// <summary>
    /// Full in-process compilation (semantic diagnostics, instruction
    /// generation, jump compression) up to a serialized nef, without analyzers.
    /// </summary>
    [Benchmark]
    public int Compile() => _environment.Compile(CompilationEnvironment.CreateOptions()).CreateExecutable().Script.Length;

    /// <summary>
    /// The path nccs runs by default: the analyzer suite, then compilation and
    /// artifact generation (nef, manifest and debug information) with the basic
    /// optimizer settings.
    /// </summary>
    [Benchmark]
    public int CompileWithAnalyzers() => _environment.Compile(CompilationEnvironment.CreateOptions(runAnalyzers: true)).CreateResults().nef.Script.Length;

    [GlobalCleanup]
    public void Cleanup() => _environment.Dispose();
}

/// <summary>
/// Measures artifact generation and the experimental (script-level) optimizer
/// on an already compiled contract, so their cost is visible separately from
/// the compile time.
/// </summary>
[MemoryDiagnoser]
public class OptimizerBenchmarks
{
    [Params(ContractSize.Small, ContractSize.Medium, ContractSize.Large)]
    public ContractSize Size { get; set; }

    private CompilationEnvironment _environment = null!;
    private CompilationContext _context = null!;
    private byte[] _nefBytes = [];
    private string _manifestJson = string.Empty;
    private string _debugInfoJson = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        _environment = new CompilationEnvironment(Size);
        // Compiled once with the basic optimizer: the benchmarks below must not
        // include the compile time.
        _context = _environment.Compile(CompilationEnvironment.CreateOptions());
        var (nef, manifest, debugInfo) = _context.CreateResults();
        _nefBytes = nef.ToArray();
        _manifestJson = manifest.ToJson().ToString(false);
        _debugInfoJson = debugInfo.ToString(false);
    }

    /// <summary>
    /// Generates nef, manifest and debug information without the experimental
    /// optimizer (what nccs does with the default <c>--optimize=Basic</c>).
    /// </summary>
    [Benchmark(Baseline = true)]
    public int CreateResults() => _context.CreateResults().nef.Script.Length;

    /// <summary>
    /// Runs the experimental optimizer (call graph analysis, jump threading,
    /// peephole, ...) on the compiled contract (<c>--optimize=All</c>), exactly
    /// as <c>CreateResults</c> does once the compile is done.
    /// </summary>
    [Benchmark]
    public int Optimize()
    {
        // The optimizer rewrites the nef, the manifest and the debug information
        // in place: every invocation starts from the serialized artifacts so it
        // always optimizes the same input.
        var (nef, _, _) = Optimizer.Optimize(
            NefFile.Parse(_nefBytes),
            ContractManifest.Parse(_manifestJson),
            (JObject)JObject.Parse(_debugInfoJson)!,
            CompilationOptions.OptimizationType.All);
        return nef.Script.Length;
    }

    [GlobalCleanup]
    public void Cleanup() => _environment.Dispose();
}
