// Copyright (C) 2015-2026 The Neo Project.
//
// LambdaExpression.Forwarding.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    // A helper that returns its callback passes the lifetime decision to the
    // caller. Validate the use of the returned value just like the lambda itself.
    private static SyntaxNode FollowForwardedCapture(SemanticModel model, LambdaExpressionSyntax expression)
    {
        SyntaxNode value = expression;
        while (true)
        {
            while (value.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
                value = value.Parent;

            if (value.Parent is not ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } argument ||
                model.GetOperation(argument) is not IArgumentOperation { Parameter: { } parameter } ||
                !ReturnsCallback(model.Compilation, parameter, new HashSet<IParameterSymbol>(SymbolEqualityComparer.Default)))
                return value;

            value = call;
        }
    }

    private static bool ReturnsCallback(Compilation compilation, IParameterSymbol parameter, HashSet<IParameterSymbol> path)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol method || method.ReturnsVoid || method.ReturnType.IsValueType ||
            !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
            return false;

        parameter = parameter.OriginalDefinition;
        if (!path.Add(parameter))
            return false;
        var aliases = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        try
        {
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax() is not MethodDeclarationSyntax declaration)
                    continue;

                var model = compilation.GetSemanticModel(declaration.SyntaxTree);
                if (model.GetOperation(declaration) is { } body && ReturnsValue(body))
                    return true;
            }
            return false;
        }
        finally
        {
            path.Remove(parameter);
        }

        // Both expression bodies and explicit return statements have a return
        // operation. Returns in nested functions belong to a different call.
        bool ReturnsValue(IOperation operation) => operation switch
        {
            IReturnOperation result => Forwards(result.ReturnedValue),
            IAnonymousFunctionOperation or ILocalFunctionOperation => false,
            _ => operation.ChildOperations.Any(ReturnsValue)
        };

        bool Forwards(IOperation? value) => value switch
        {
            ILocalReferenceOperation local when local.Local.DeclaringSyntaxReferences.FirstOrDefault() is { } declaration &&
                local.SemanticModel?.GetOperation(declaration.GetSyntax()) is IVariableDeclaratorOperation variable
                => ForwardsAlias(local, variable),
            IParameterReferenceOperation p => SymbolEqualityComparer.Default.Equals(p.Parameter, parameter),
            IConversionOperation conversion when !conversion.Conversion.IsUserDefined => Forwards(conversion.Operand),
            IParenthesizedOperation parentheses => Forwards(parentheses.Operand),
            IConditionalOperation conditional => Forwards(conditional.WhenTrue) || Forwards(conditional.WhenFalse),
            ICoalesceOperation coalesce => Forwards(coalesce.Value) || Forwards(coalesce.WhenNull),
            IInvocationOperation call => call.Arguments.Any(a => a.Parameter is not null && Forwards(a.Value) &&
                ReturnsCallback(compilation, a.Parameter, path)),
            _ => false
        };

        // A local alias forwards the value of the assignment that reaches the
        // reference. A reassignment that is skipped, that runs in another
        // branch or in a loop, or that keeps the previous value lets an
        // earlier value through, so then any forwarding assignment counts.
        bool ForwardsAlias(ILocalReferenceOperation reference, IVariableDeclaratorOperation variable)
        {
            if (!aliases.Add(reference.Local)) return false;
            try
            {
                var model = reference.SemanticModel!;
                var block = Statement(reference.Syntax).Parent as BlockSyntax;
                var body = variable.Syntax.Ancestors().OfType<BlockSyntax>().LastOrDefault();
                var assignments = body?.DescendantNodes().OfType<AssignmentExpressionSyntax>() ??
                    Enumerable.Empty<AssignmentExpressionSyntax>();
                var writes = assignments
                    .Where(a => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(a.Left).Symbol, reference.Local))
                    .Select(a => (Node: (SyntaxNode)a, Value: model.GetOperation(a.Right),
                        Compound: a.OperatorToken.ValueText != "="))
                    .Append((Node: (SyntaxNode)variable.Syntax, Value: variable.Initializer?.Value, Compound: false))
                    .OrderBy(w => w.Node.SpanStart)
                    .ToArray();
                var before = writes.Where(w => w.Node.Span.End <= reference.Syntax.SpanStart).ToArray();
                if (before.Length == 0) return false;
                var last = before[^1];
                return before.Length == writes.Length && !last.Compound && !ReadsAlias(last.Value) &&
                    AlwaysRuns(last.Node, block)
                    ? Forwards(last.Value)
                    : writes.Any(w => Forwards(w.Value));
            }
            finally
            {
                aliases.Remove(reference.Local);
            }

            // A write that reads the alias keeps whatever it held before.
            bool ReadsAlias(IOperation? value) => value?.Syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                .Any(i => SymbolEqualityComparer.Default.Equals(reference.SemanticModel!.GetSymbolInfo(i).Symbol, reference.Local)) == true;
        }

        // The write runs before the reference only when it belongs to a
        // statement of the same block and is not nested in a branch, a loop or
        // a conditional expression.
        static bool AlwaysRuns(SyntaxNode node, BlockSyntax? block)
        {
            for (var current = node; block is not null && current.Parent is not null && current is not BlockSyntax;
                current = current.Parent)
            {
                switch (current.Parent)
                {
                    case LambdaExpressionSyntax or AnonymousMethodExpressionSyntax or LocalFunctionStatementSyntax:
                    case ConditionalExpressionSyntax or SwitchExpressionSyntax:
                        return false;
                }
                // A write below a statement is nested in a branch or a loop.
                if (current is StatementSyntax) return current.Parent == block;
            }
            return false;
        }

        static SyntaxNode Statement(SyntaxNode node)
        {
            while (node.Parent is not null and not BlockSyntax and not ElseClauseSyntax and not SwitchSectionSyntax)
                node = node.Parent;
            return node;
        }
    }
}
