// Copyright (C) 2015-2026 The Neo Project.
//
// UnsupportedSyntaxAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Neo.SmartContract.Analyzer;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnsupportedSyntaxAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "Syntax";
    private const string HelpLinkBase =
        "https://github.com/neo-project/neo-devpack-dotnet/blob/master-n3/docs/diagnostics/unsupported-syntax.md#";

    public const string UnsafeCodeRuleId = "NC4033";
    public const string AnonymousMethodRuleId = "NC4034";
    public const string IteratorRuleId = "NC4035";
    public const string QueryExpressionRuleId = "NC4036";
    public const string DynamicBindingRuleId = "NC4037";
    public const string AsyncMethodRuleId = "NC4038";
    public const string AwaitExpressionRuleId = "NC4039";
    public const string ExceptionFilterRuleId = "NC4040";
    public const string LocalFunctionRuleId = "NC4042";
    public const string AwaitForEachRuleId = "NC4045";
    public const string NativeIntRuleId = "NC4046";
    public const string TopLevelStatementRuleId = "NC4047";
    public const string FunctionPointerRuleId = "NC4048";
    public const string GlobalUsingRuleId = "NC4049";
    public const string ListPatternRuleId = "NC4050";
    public const string Utf8LiteralRuleId = "NC4051";
    public const string FileLocalTypeRuleId = "NC4053";
    public const string RefReadonlyParameterRuleId = "NC4054";
    public const string UsingStatementRuleId = "NC4059";

    private static readonly DiagnosticDescriptor UnsafeCodeRule = CreateDescriptor(
        UnsafeCodeRuleId,
        "Unsafe code is not supported",
        "Unsafe code blocks are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor AnonymousMethodRule = CreateDescriptor(
        AnonymousMethodRuleId,
        "Anonymous methods are not supported",
        "Anonymous methods (delegate statements) are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor IteratorRule = CreateDescriptor(
        IteratorRuleId,
        "Iterator blocks are not supported",
        "Yield-based iterator blocks are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor QueryExpressionRule = CreateDescriptor(
        QueryExpressionRuleId,
        "LINQ query expressions are not supported",
        "Query expression syntax is not supported; use explicit helper calls instead.");

    private static readonly DiagnosticDescriptor DynamicBindingRule = CreateDescriptor(
        DynamicBindingRuleId,
        "Dynamic binding is not supported",
        "The 'dynamic' type is not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor AsyncMethodRule = CreateDescriptor(
        AsyncMethodRuleId,
        "Async methods are not supported",
        "Methods marked with 'async' are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor AwaitExpressionRule = CreateDescriptor(
        AwaitExpressionRuleId,
        "Await expressions are not supported",
        "Await expressions are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor ExceptionFilterRule = CreateDescriptor(
        ExceptionFilterRuleId,
        "Exception filters are not supported",
        "Exception filters (when clauses) are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor LocalFunctionRule = CreateDescriptor(
        LocalFunctionRuleId,
        "Local function is not supported",
        "Only non-capturing, non-async, non-generic, non-ref-returning local functions are supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor AwaitForEachRule = CreateDescriptor(
        AwaitForEachRuleId,
        "Async streams are not supported",
        "'await foreach' loops are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor NativeIntRule = CreateDescriptor(
        NativeIntRuleId,
        "Native-sized integers are not supported",
        "'nint' and 'nuint' types are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor TopLevelStatementRule = CreateDescriptor(
        TopLevelStatementRuleId,
        "Top-level statements are not supported",
        "Top-level statements are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor FunctionPointerRule = CreateDescriptor(
        FunctionPointerRuleId,
        "Function pointers are not supported",
        "Function pointer syntax is not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor GlobalUsingRule = CreateDescriptor(
        GlobalUsingRuleId,
        "Global using directives are not supported",
        "Global using directives are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor ListPatternRule = CreateDescriptor(
        ListPatternRuleId,
        "List pattern is not supported",
        "List patterns are supported only on single-dimensional arrays, and a slice pattern ('..') cannot match or capture the slice.");

    private static readonly DiagnosticDescriptor Utf8LiteralRule = CreateDescriptor(
        Utf8LiteralRuleId,
        "UTF-8 string literals are not supported",
        "String literals with the 'u8' suffix are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor FileLocalTypeRule = CreateDescriptor(
        FileLocalTypeRuleId,
        "File-local types are not supported",
        "Types declared with the 'file' modifier are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor RefReadonlyParameterRule = CreateDescriptor(
        RefReadonlyParameterRuleId,
        "'ref readonly' or 'in' parameters are not supported",
        "'ref readonly' or 'in' parameters are not supported by the Neo compiler.");

    private static readonly DiagnosticDescriptor UsingStatementRule = CreateDescriptor(
        UsingStatementRuleId,
        "Using statements are not supported",
        "Using statements and using declarations are not supported because the Neo compiler does not emit deterministic Dispose calls.");

    private static DiagnosticDescriptor CreateDescriptor(string id, string title, string message) =>
        new(
            id,
            title,
            message,
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: message,
            helpLinkUri: HelpLinkBase + id.ToLowerInvariant());

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        UnsafeCodeRule,
        AnonymousMethodRule,
        IteratorRule,
        QueryExpressionRule,
        DynamicBindingRule,
        AsyncMethodRule,
        AwaitExpressionRule,
        ExceptionFilterRule,
        LocalFunctionRule,
        AwaitForEachRule,
        NativeIntRule,
        TopLevelStatementRule,
        FunctionPointerRule,
        GlobalUsingRule,
        ListPatternRule,
        Utf8LiteralRule,
        FileLocalTypeRule,
        RefReadonlyParameterRule,
        UsingStatementRule)
        .OrderBy(static descriptor => descriptor.Id, StringComparer.Ordinal)
        .ToImmutableArray();

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(UnsafeCodeRule), SyntaxKind.UnsafeStatement);
        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(AnonymousMethodRule), SyntaxKind.AnonymousMethodExpression);
        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(IteratorRule), SyntaxKind.YieldBreakStatement, SyntaxKind.YieldReturnStatement);
        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(QueryExpressionRule), SyntaxKind.QueryExpression);
        context.RegisterSyntaxNodeAction(AnalyzeDynamicBinding, SyntaxKind.IdentifierName);
        context.RegisterSyntaxNodeAction(AnalyzeMethodDeclaration, SyntaxKind.MethodDeclaration);
        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(AwaitExpressionRule), SyntaxKind.AwaitExpression);
        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(ExceptionFilterRule), SyntaxKind.CatchFilterClause);
        context.RegisterSyntaxNodeAction(AnalyzeLocalFunction, SyntaxKind.LocalFunctionStatement);
        context.RegisterSyntaxNodeAction(AnalyzeForEachStatement, SyntaxKind.ForEachStatement, SyntaxKind.ForEachVariableStatement);
        context.RegisterSyntaxNodeAction(AnalyzeNativeSizedIntegers, SyntaxKind.IdentifierName);
        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(TopLevelStatementRule), SyntaxKind.GlobalStatement);
        context.RegisterSyntaxNodeAction(ReportSimpleDiagnostic(FunctionPointerRule), SyntaxKind.FunctionPointerType);
        context.RegisterSyntaxNodeAction(AnalyzeUsingDirective, SyntaxKind.UsingDirective);
        context.RegisterSyntaxNodeAction(AnalyzeUsingStatement, SyntaxKind.UsingStatement);
        context.RegisterSyntaxNodeAction(AnalyzeUsingLocalDeclaration, SyntaxKind.LocalDeclarationStatement);
        context.RegisterSyntaxNodeAction(AnalyzeListPattern, SyntaxKind.ListPattern);
        context.RegisterSyntaxNodeAction(AnalyzeUtf8Literal, SyntaxKind.Utf8StringLiteralExpression, SyntaxKind.StringLiteralExpression);
        context.RegisterSyntaxNodeAction(AnalyzeTypeDeclaration, SyntaxKind.ClassDeclaration, SyntaxKind.StructDeclaration, SyntaxKind.InterfaceDeclaration, SyntaxKind.RecordDeclaration, SyntaxKind.RecordStructDeclaration, SyntaxKind.EnumDeclaration);
        context.RegisterSyntaxNodeAction(AnalyzeParameter, SyntaxKind.Parameter);
    }

    private static Action<SyntaxNodeAnalysisContext> ReportSimpleDiagnostic(DiagnosticDescriptor descriptor) =>
        context => context.ReportDiagnostic(Diagnostic.Create(descriptor, context.Node.GetLocation()));

    private static void AnalyzeDynamicBinding(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not IdentifierNameSyntax identifier ||
            !string.Equals(identifier.Identifier.ValueText, "dynamic", StringComparison.Ordinal))
        {
            return;
        }

        var type = context.SemanticModel.GetTypeInfo(identifier, context.CancellationToken).Type;
        if (type?.TypeKind == TypeKind.Dynamic)
        {
            context.ReportDiagnostic(Diagnostic.Create(DynamicBindingRule, identifier.GetLocation()));
        }
    }

    private static void AnalyzeMethodDeclaration(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not MethodDeclarationSyntax method)
            return;

        if (method.Modifiers.Any(SyntaxKind.AsyncKeyword))
        {
            context.ReportDiagnostic(Diagnostic.Create(AsyncMethodRule, method.Modifiers.First(m => m.IsKind(SyntaxKind.AsyncKeyword)).GetLocation()));
        }

    }

    private static void AnalyzeLocalFunction(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not LocalFunctionStatementSyntax localFunction)
            return;

        if (localFunction.Modifiers.Any(SyntaxKind.AsyncKeyword) ||
            localFunction.TypeParameterList is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(LocalFunctionRule, localFunction.GetLocation()));
            return;
        }

        if (context.SemanticModel.GetDeclaredSymbol(localFunction, context.CancellationToken) is not IMethodSymbol methodSymbol)
            return;

        if (IsContainedInGenericMethod(methodSymbol) ||
            methodSymbol.ReturnsByRef ||
            methodSymbol.ReturnsByRefReadonly)
        {
            context.ReportDiagnostic(Diagnostic.Create(LocalFunctionRule, localFunction.GetLocation()));
            return;
        }

        if (localFunction.Modifiers.Any(SyntaxKind.StaticKeyword))
            return;

        SyntaxNode? body = (SyntaxNode?)localFunction.Body ?? localFunction.ExpressionBody?.Expression;
        if (body is null)
            return;

        var dataFlow = context.SemanticModel.AnalyzeDataFlow(body);
        if (!dataFlow.Succeeded || CapturesEnclosingState(dataFlow, methodSymbol))
        {
            context.ReportDiagnostic(Diagnostic.Create(LocalFunctionRule, localFunction.GetLocation()));
        }
    }

    private static bool IsContainedInGenericMethod(IMethodSymbol localFunctionSymbol)
    {
        for (ISymbol? current = localFunctionSymbol.ContainingSymbol; current is IMethodSymbol method; current = method.ContainingSymbol)
        {
            if (method.IsGenericMethod)
                return true;
        }

        return false;
    }

    private static bool CapturesEnclosingState(DataFlowAnalysis dataFlow, IMethodSymbol localFunctionSymbol)
    {
        return dataFlow.ReadInside.Any(symbol => !IsDeclaredInLocalFunction(symbol, localFunctionSymbol))
            || dataFlow.WrittenInside.Any(symbol => !IsDeclaredInLocalFunction(symbol, localFunctionSymbol))
            || dataFlow.Captured.Any(symbol => !IsDeclaredInLocalFunction(symbol, localFunctionSymbol))
            || dataFlow.UnsafeAddressTaken.Any(symbol => !IsDeclaredInLocalFunction(symbol, localFunctionSymbol));
    }

    private static bool IsDeclaredInLocalFunction(ISymbol symbol, IMethodSymbol localFunctionSymbol)
    {
        if (symbol is IParameterSymbol { IsThis: true })
            return false;

        if (symbol is not ILocalSymbol and not IParameterSymbol)
            return true;

        for (ISymbol? current = symbol.ContainingSymbol; current is not null; current = current.ContainingSymbol)
        {
            if (SymbolEqualityComparer.Default.Equals(current, localFunctionSymbol))
                return true;
            if (current is IMethodSymbol { MethodKind: not MethodKind.LocalFunction and not MethodKind.AnonymousFunction })
                return false;
        }

        return false;
    }

    private static void AnalyzeForEachStatement(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not CommonForEachStatementSyntax forEach)
            return;

        if (!forEach.AwaitKeyword.IsKind(SyntaxKind.None))
        {
            context.ReportDiagnostic(Diagnostic.Create(AwaitForEachRule, forEach.AwaitKeyword.GetLocation()));
        }
    }

    private static void AnalyzeNativeSizedIntegers(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not IdentifierNameSyntax identifier)
            return;

        if (!string.Equals(identifier.Identifier.ValueText, "nint", StringComparison.Ordinal) &&
            !string.Equals(identifier.Identifier.ValueText, "nuint", StringComparison.Ordinal))
        {
            return;
        }

        // When used as identifiers (and not variable names), the symbol will be a type.
        var symbol = context.SemanticModel.GetSymbolInfo(identifier, context.CancellationToken).Symbol;
        if (symbol is ITypeSymbol)
        {
            context.ReportDiagnostic(Diagnostic.Create(NativeIntRule, identifier.GetLocation()));
        }
    }

    private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is UsingDirectiveSyntax directive && !directive.GlobalKeyword.IsKind(SyntaxKind.None))
        {
            context.ReportDiagnostic(Diagnostic.Create(GlobalUsingRule, directive.GlobalKeyword.GetLocation()));
        }
    }

    private static void AnalyzeUsingStatement(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not UsingStatementSyntax usingStatement)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(UsingStatementRule, usingStatement.UsingKeyword.GetLocation()));

        if (!usingStatement.AwaitKeyword.IsKind(SyntaxKind.None))
        {
            context.ReportDiagnostic(Diagnostic.Create(AwaitExpressionRule, usingStatement.AwaitKeyword.GetLocation()));
        }
    }

    private static void AnalyzeUsingLocalDeclaration(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not LocalDeclarationStatementSyntax localDeclaration)
        {
            return;
        }

        if (localDeclaration.UsingKeyword.IsKind(SyntaxKind.None))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(UsingStatementRule, localDeclaration.UsingKeyword.GetLocation()));

        var awaitToken = !localDeclaration.AwaitKeyword.IsKind(SyntaxKind.None)
            ? localDeclaration.AwaitKeyword
            : localDeclaration.DescendantTokens().FirstOrDefault(token => token.IsKind(SyntaxKind.AwaitKeyword));

        if (awaitToken.IsKind(SyntaxKind.None))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(AwaitExpressionRule, awaitToken.GetLocation()));
    }

    private static void AnalyzeListPattern(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not ListPatternSyntax listPattern)
        {
            return;
        }

        var operation = context.SemanticModel.GetOperation(listPattern, context.CancellationToken) as IListPatternOperation;
        bool arrayInput = operation?.InputType is IArrayTypeSymbol { IsSZArray: true };
        bool capturesSlice = listPattern.Patterns.Any(static p => p is SlicePatternSyntax { Pattern: not (null or DiscardPatternSyntax) });
        if (!arrayInput || capturesSlice)
        {
            context.ReportDiagnostic(Diagnostic.Create(ListPatternRule, listPattern.GetLocation()));
        }
    }

    private static void AnalyzeUtf8Literal(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not LiteralExpressionSyntax literal)
            return;

        var token = literal.Token;
        if (literal.IsKind(SyntaxKind.Utf8StringLiteralExpression) ||
            token.Text.EndsWith("u8", StringComparison.OrdinalIgnoreCase))
        {
            context.ReportDiagnostic(Diagnostic.Create(Utf8LiteralRule, literal.GetLocation()));
        }
    }

    private static void AnalyzeTypeDeclaration(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is TypeDeclarationSyntax typeDeclaration &&
            typeDeclaration.Modifiers.Any(SyntaxKind.FileKeyword))
        {
            context.ReportDiagnostic(Diagnostic.Create(FileLocalTypeRule, typeDeclaration.Modifiers.First(m => m.IsKind(SyntaxKind.FileKeyword)).GetLocation()));
        }
    }

    private static void AnalyzeParameter(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not ParameterSyntax parameter)
            return;

        var modifiers = parameter.Modifiers;
        bool hasRefReadonly = modifiers.Any(SyntaxKind.RefKeyword) && modifiers.Any(SyntaxKind.ReadOnlyKeyword);
        bool hasInModifier = modifiers.Any(SyntaxKind.InKeyword);

        if (!hasRefReadonly && !hasInModifier)
        {
            return;
        }

        if (IsDelegateOrLambdaParameter(parameter))
        {
            return;
        }

        var location = hasRefReadonly
            ? modifiers.First(m => m.IsKind(SyntaxKind.RefKeyword)).GetLocation()
            : modifiers.First(m => m.IsKind(SyntaxKind.InKeyword)).GetLocation();

        context.ReportDiagnostic(Diagnostic.Create(RefReadonlyParameterRule, location));
    }

    private static bool IsDelegateOrLambdaParameter(ParameterSyntax parameter)
    {
        return parameter.Parent switch
        {
            SimpleLambdaExpressionSyntax => true,
            ParameterListSyntax { Parent: DelegateDeclarationSyntax } => true,
            ParameterListSyntax { Parent: ParenthesizedLambdaExpressionSyntax } => true,
            _ => false
        };
    }
}
