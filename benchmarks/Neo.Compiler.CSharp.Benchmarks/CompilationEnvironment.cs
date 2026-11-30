// Copyright (C) 2015-2026 The Neo Project.
//
// CompilationEnvironment.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Neo.Benchmarks;
using Neo.Compiler;
using System;
using System.IO;
using System.Linq;
using CompilationOptions = Neo.Compiler.CompilationOptions;

namespace Neo.Benchmarks;

/// <summary>
/// Prepares everything an in-process <see cref="CompilationEngine"/> run needs:
/// the contract sources on disk and the metadata references (including the
/// trusted framework reference), resolved once so that the measured time does
/// not include <c>dotnet restore</c>/<c>dotnet msbuild</c>, which the
/// project-based entry points spawn for every compilation.
/// </summary>
/// <remarks>
/// The references are built exactly like the compiler unit tests build them:
/// the framework project is loaded through <see cref="CompilationEngine.GetCompilation"/>
/// and its compilation is both the trusted framework reference and the source
/// of the common references.
/// </remarks>
internal sealed class CompilationEnvironment : IDisposable
{
    private static readonly string FrameworkProjectPath = Path.Combine("src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");

    public string SourceDirectory { get; } = Path.Combine(Path.GetTempPath(), $"neo-devpack-benchmark-{Guid.NewGuid():N}");
    public string[] SourceFiles { get; }
    public MetadataReference[] References { get; }
    public MetadataReference FrameworkReference { get; }

    public CompilationEnvironment(ContractSize size)
    {
        Directory.CreateDirectory(SourceDirectory);
        SourceFiles = ContractSources.Create(size)
            .Select(file => WriteSource(file.FileName, file.Source))
            .ToArray();

        var setupEngine = new CompilationEngine(CreateOptions());
        var frameworkCompilation = setupEngine.GetCompilation(FindFrameworkProject());
        FrameworkReference = frameworkCompilation.ToMetadataReference();
        References = [.. frameworkCompilation.References, FrameworkReference];
    }

    /// <summary>
    /// Compiles the sources with the given options and returns the single contract.
    /// </summary>
    public CompilationContext Compile(CompilationOptions options)
    {
        var contexts = new CompilationEngine(options).Compile(SourceFiles, References, FrameworkReference);
        var context = contexts.Single();
        if (!context.Success)
        {
            throw new InvalidOperationException(string.Join(
                Environment.NewLine,
                context.Diagnostics.Select(d => d.ToString())));
        }
        return context;
    }

    /// <summary>
    /// Options equivalent to the nccs defaults (extended debug information,
    /// basic optimization) with the analyzer pass toggled.
    /// </summary>
    public static CompilationOptions CreateOptions(bool runAnalyzers = false) => new()
    {
        Debug = CompilationOptions.DebugType.Extended,
        Optimize = CompilationOptions.OptimizationType.Basic,
        Nullable = Microsoft.CodeAnalysis.NullableContextOptions.Enable,
        SkipRestoreIfAssetsPresent = true,
        RunAnalyzers = runAnalyzers,
    };

    private string WriteSource(string fileName, string source)
    {
        var path = Path.Combine(SourceDirectory, fileName);
        File.WriteAllText(path, source);
        return path;
    }

    private static string FindFrameworkProject()
    {
        foreach (var root in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(root);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, FrameworkProjectPath);
                if (File.Exists(candidate))
                    return candidate;
                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException(
            $"Unable to locate '{FrameworkProjectPath}'. Run the benchmark from the repository root.",
            FrameworkProjectPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(SourceDirectory))
            Directory.Delete(SourceDirectory, recursive: true);
    }
}
