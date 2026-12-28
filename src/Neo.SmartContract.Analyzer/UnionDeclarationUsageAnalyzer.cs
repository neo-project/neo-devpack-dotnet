// Copyright (C) 2015-2026 The Neo Project.
//
// UnionDeclarationUsageAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Neo.SmartContract.Analyzer;

// C# 15 union declarations are exposed through experimental Roslyn APIs.
#pragma warning disable RSEXPERIMENTAL006

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnionDeclarationUsageAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "NC4067";

    private static readonly DiagnosticDescriptor Rule = DiagnosticDescriptorFactory.Create(
        DiagnosticId,
        "Union declarations are not supported",
        "Union declaration '{0}' is not supported; model the closed set of values with an explicit type hierarchy or a tagged struct instead",
        "Syntax",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Reports C# 15 union declarations before they reach unsupported Neo compiler lowering.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static startContext =>
        {
            // Roslyn 5.9 can visit a union twice. The same tree can also belong to later compilations.
            var reported = new ConcurrentDictionary<(SyntaxTree Tree, TextSpan Span), byte>();
            startContext.RegisterSyntaxNodeAction(syntaxContext =>
            {
                var union = (UnionDeclarationSyntax)syntaxContext.Node;
                if (reported.TryAdd((union.SyntaxTree, union.Span), 0))
                    syntaxContext.ReportDiagnostic(Diagnostic.Create(Rule, union.GetLocation(), union.Identifier.ValueText));
            }, SyntaxKind.UnionDeclaration);
        });
    }
}
#pragma warning restore RSEXPERIMENTAL006
