// Copyright (C) 2015-2026 The Neo Project.
//
// AnalyzerWorkspace.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Neo.Benchmarks;
using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;

namespace Neo.Benchmarks;

/// <summary>
/// Builds compilations for the analyzer benchmarks the way an IDE or nccs
/// builds them: the contract sources parsed once and the real Neo framework
/// among the references, so every analyzer resolves Neo types exactly as it
/// does in a real project.
/// </summary>
internal static class AnalyzerWorkspace
{
    private static readonly CSharpCompilationOptions Options = new(
        OutputKind.DynamicallyLinkedLibrary,
        nullableContextOptions: NullableContextOptions.Enable);

    public static ImmutableArray<SyntaxTree> Parse(ContractSize size) =>
        ContractSources.Create(size)
            .Select(file => CSharpSyntaxTree.ParseText(file.Source, path: file.FileName))
            .ToImmutableArray();

    public static ImmutableArray<MetadataReference> CreateReferences()
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(Neo.SmartContract.Framework.SmartContract).Assembly.Location));
        return [.. references];
    }

    /// <summary>
    /// A fresh compilation every time: Roslyn caches semantic information on the
    /// compilation instance, and reusing it would hide most of the cost.
    /// </summary>
    public static CSharpCompilation CreateCompilation(string name, ImmutableArray<SyntaxTree> syntaxTrees, ImmutableArray<MetadataReference> references) =>
        CSharpCompilation.Create(name, syntaxTrees, references, Options);
}
