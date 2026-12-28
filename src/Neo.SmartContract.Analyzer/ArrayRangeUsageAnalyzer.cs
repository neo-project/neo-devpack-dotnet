// Copyright (C) 2015-2026 The Neo Project.
//
// ArrayRangeUsageAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Neo.SmartContract.Analyzer;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ArrayRangeUsageAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "NC2010";
    public const string Message = "Range access is not supported for '{0}'. Use ranges only with one-dimensional array or string receivers.";

    private static readonly DiagnosticDescriptor Rule = DiagnosticDescriptorFactory.Create(
        DiagnosticId,
        "Range receiver is not supported",
        Message,
        "Syntax",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Neo supports range access only for one-dimensional arrays and strings.",
        helpLinkUri: "https://github.com/neo-project/neo-devpack-dotnet/blob/master-n3/docs/diagnostics/NC2010.md");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeElementAccess, SyntaxKind.ElementAccessExpression);
        context.RegisterSyntaxNodeAction(AnalyzeElementBinding, SyntaxKind.ElementBindingExpression);
    }

    private static void AnalyzeElementAccess(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not ElementAccessExpressionSyntax elementAccess ||
            elementAccess.ArgumentList.Arguments.Count != 1 ||
            UnwrapParentheses(elementAccess.ArgumentList.Arguments[0].Expression) is not RangeExpressionSyntax range)
        {
            return;
        }

        if (context.SemanticModel.GetSymbolInfo(elementAccess, context.CancellationToken).Symbol is IPropertySymbol)
        {
            return;
        }

        AnalyzeReceiverType(
            context,
            context.SemanticModel.GetTypeInfo(elementAccess.Expression, context.CancellationToken).Type,
            range);
    }

    private static void AnalyzeElementBinding(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not ElementBindingExpressionSyntax elementBinding ||
            elementBinding.ArgumentList.Arguments.Count != 1 ||
            UnwrapParentheses(elementBinding.ArgumentList.Arguments[0].Expression) is not RangeExpressionSyntax range ||
            elementBinding.Parent is not ConditionalAccessExpressionSyntax conditionalAccess)
        {
            return;
        }

        if (context.SemanticModel.GetSymbolInfo(elementBinding, context.CancellationToken).Symbol is IPropertySymbol)
        {
            return;
        }

        AnalyzeReceiverType(
            context,
            context.SemanticModel.GetTypeInfo(conditionalAccess.Expression, context.CancellationToken).Type,
            range);
    }

    private static void AnalyzeReceiverType(
        SyntaxNodeAnalysisContext context,
        ITypeSymbol? receiverType,
        RangeExpressionSyntax range)
    {
        if (receiverType is null or IErrorTypeSymbol)
        {
            return;
        }

        if (receiverType.SpecialType == SpecialType.System_String ||
            receiverType is IArrayTypeSymbol { Rank: 1 })
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            range.GetLocation(),
            receiverType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)));
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;
        return expression;
    }
}
