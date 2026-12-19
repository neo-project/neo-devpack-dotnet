// Copyright (C) 2015-2026 The Neo Project.
//
// LambdaExpression.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Neo.VM;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Convert a simple lambda expression to a method call
    /// </summary>
    /// <param name="model">The semantic model of the method</param>
    /// <param name="expression">The lambda expression to convert</param>
    /// <example>
    /// <code>
    /// public void MyMethod()
    /// {
    ///     var lambda = x => x + 1;
    ///     lambda(1);
    /// }
    /// </code>
    /// </example>
    private void ConvertSimpleLambdaExpression(SemanticModel model, SimpleLambdaExpressionSyntax expression)
    {
        RejectCapturedInstance(model, expression);
        var symbol = (IMethodSymbol)model.GetSymbolInfo(expression).Symbol!;
        var mc = ConvertLambdaMethod(model, expression, symbol);
        ValidateCapturedLambda(model, expression);
        ConvertLocalToStaticFields(mc);
        InvokeMethod(mc, model.GetTypeInfo(expression).ConvertedType);
    }

    /// <summary>
    /// Convert a parenthesized lambda expression to a method call
    /// </summary>
    /// <param name="model">The semantic model of the method</param>
    /// <param name="expression">The lambda expression to convert</param>
    /// <example>
    /// <code>
    /// public void MyMethod()
    /// {
    ///     var lambda = (int x, int y) => x + y;
    ///     var result = lambda(1, 2);
    ///     Console.WriteLine(result);
    /// }
    /// </code>
    /// </example>
    private void ConvertParenthesizedLambdaExpression(SemanticModel model, ParenthesizedLambdaExpressionSyntax expression)
    {
        RejectCapturedInstance(model, expression);
        var symbol = (IMethodSymbol)model.GetSymbolInfo(expression).Symbol!;
        var mc = ConvertLambdaMethod(model, expression, symbol);
        ValidateCapturedLambda(model, expression);
        ConvertLocalToStaticFields(mc);
        InvokeMethod(mc, model.GetTypeInfo(expression).ConvertedType);
    }

    private MethodConvert ConvertLambdaMethod(SemanticModel model, LambdaExpressionSyntax expression, IMethodSymbol symbol)
    {
        IMethodSymbol caller = _inlineMethodSymbols.Count > 0
            ? _inlineMethodSymbols.Peek()
            : _typeOfContext as IMethodSymbol ?? Symbol;
        bool isGeneric = caller.IsGenericMethod || caller.ContainingType.IsGenericType;
        bool needsContext = expression.DescendantNodes().Any(n =>
            n is TypeOfExpressionSyntax or ArrayCreationExpressionSyntax or DefaultExpressionSyntax or CastExpressionSyntax ||
            n.IsKind(SyntaxKind.DefaultLiteralExpression));
        return isGeneric && needsContext
            ? _context.ConvertContextualLambda(model, symbol, caller)
            : _context.ConvertMethod(model, symbol);
    }

    private void ValidateCapturedLambda(SemanticModel model, LambdaExpressionSyntax expression)
    {
        if (!model.AnalyzeDataFlow(expression.Body).Captured.Any(symbol =>
            symbol is ILocalSymbol or IParameterSymbol &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingSymbol, Symbol)))
            return;

        if (CanCallMethod(model, Symbol, Symbol, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default)) ||
            CanReenterThroughDelegateParameter(model, Symbol))
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A lambda capturing local variables is not supported in a recursive method. Pass the values explicitly instead.");

        // A delegate is currently just a code pointer. It cannot carry the values
        // from the activation that created it when it leaves that activation.
        SyntaxNode value = FollowForwardedCapture(model, expression);

        ISymbol? local = value.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } => model.GetDeclaredSymbol(variable),
            AssignmentExpressionSyntax assignment when assignment.Right == value => model.GetSymbolInfo(assignment.Left).Symbol,
            _ => null
        };
        if (local is ILocalSymbol && SyntaxNode is not null)
        {
            foreach (IdentifierNameSyntax use in SyntaxNode.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(use).Symbol, local))
                    continue;
                SyntaxNode current = use;
                while (current.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax)
                    current = current.Parent;
                if (current.Parent is InvocationExpressionSyntax invocation && invocation.Expression == current)
                    continue;
                if (current.Parent is AssignmentExpressionSyntax assignment && assignment.Left == current)
                    continue;
                throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                    "A captured lambda can only be invoked locally. Pass captured values as explicit parameters before returning or storing the delegate.");
            }
            return;
        }

        if (IsLocalDelegateUse(model, value))
            return;

        // A local collection can retain the delegate. Reject it when the
        // collection itself is returned, while preserving local loop uses.
        if (value.Parent is ArgumentSyntax
            {
                Parent: ArgumentListSyntax
                {
                    Parent: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax
                        { Expression: IdentifierNameSyntax receiver }
                    }
                }
            } &&
            model.GetSymbolInfo(receiver).Symbol is ILocalSymbol collection && SyntaxNode is not null &&
            SyntaxNode.DescendantNodes().OfType<ReturnStatementSyntax>().Any(ret =>
                ret.Expression is IdentifierNameSyntax returned &&
                SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(returned).Symbol, collection)))
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A collection containing a captured lambda cannot leave its creating method. Pass captured values explicitly.");

        // Calls such as Any(values, x => x > threshold) consume the callback
        // within the current activation and are already part of the supported
        // contract surface. A recursive call path is rejected above.
        if (value.Parent is ArgumentSyntax)
            return;

        throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
            "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");
    }

    private static bool IsLocalDelegateUse(SemanticModel model, SyntaxNode value)
    {
        if (value.Parent is InvocationExpressionSyntax invocationExpression && invocationExpression.Expression == value)
            return true;

        if (value is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax))
            return false;

        if (value.Parent is MemberAccessExpressionSyntax
            {
                Expression: var receiver,
                Parent: InvocationExpressionSyntax invoke
            } member &&
            receiver == value &&
            invoke.Expression == member &&
            model.GetSymbolInfo(member).Symbol is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke })
            return true;

        if (value.Parent is IsPatternExpressionSyntax isPattern &&
            isPattern.Expression == value &&
            IsNullPattern(isPattern.Pattern))
            return true;

        if (value.Parent is BinaryExpressionSyntax binary &&
            (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression)) &&
            ((binary.Left == value && binary.Right.IsKind(SyntaxKind.NullLiteralExpression)) ||
             (binary.Right == value && binary.Left.IsKind(SyntaxKind.NullLiteralExpression))))
            return true;

        return false;
    }

    private static bool IsNullPattern(PatternSyntax pattern) => pattern switch
    {
        ConstantPatternSyntax { Expression: var expr } => expr.IsKind(SyntaxKind.NullLiteralExpression),
        UnaryPatternSyntax { Pattern: var inner } unary when unary.OperatorToken.IsKind(SyntaxKind.NotKeyword) => IsNullPattern(inner),
        _ => false
    };

    private static bool CanCallMethod(SemanticModel model, IMethodSymbol current, IMethodSymbol target,
        HashSet<IMethodSymbol> visited)
    {
        if (!visited.Add(current.OriginalDefinition))
            return false;
        foreach (SyntaxReference reference in current.DeclaringSyntaxReferences)
        {
            SyntaxNode syntax = reference.GetSyntax();
            SemanticModel methodModel = model.Compilation.GetSemanticModel(syntax.SyntaxTree);
            foreach (InvocationExpressionSyntax call in syntax.DescendantNodes(descendIntoChildren: node =>
                node == syntax || node is not LambdaExpressionSyntax).OfType<InvocationExpressionSyntax>())
            {
                if (methodModel.GetSymbolInfo(call).Symbol is not IMethodSymbol callee)
                    continue;
                // A helper in another type can call back into the capturing method.
                // Only follow bodies belonging to this compilation.
                callee = (callee.ReducedFrom ?? callee).OriginalDefinition;
                if (SymbolEqualityComparer.Default.Equals(callee, target.OriginalDefinition))
                    return true;
                if (SymbolEqualityComparer.Default.Equals(callee.ContainingAssembly, model.Compilation.Assembly) &&
                    CanCallMethod(model, callee, target, visited))
                    return true;
            }
        }
        return false;
    }

    private static bool CanReenterThroughDelegateParameter(SemanticModel model, IMethodSymbol method)
    {
        // Captures use shared static fields. A callback can enter the same method
        // before its outer activation reads those fields again.
        foreach (IParameterSymbol parameter in method.Parameters)
        {
            if (parameter.Type.TypeKind != TypeKind.Delegate || !IsDelegateParameterInvoked(model, method, parameter))
                continue;

            foreach (SyntaxTree tree in model.Compilation.SyntaxTrees)
            {
                SemanticModel callModel = model.Compilation.GetSemanticModel(tree);
                foreach (InvocationExpressionSyntax call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (callModel.GetOperation(call) is not IInvocationOperation invocation ||
                        !SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.OriginalDefinition, method.OriginalDefinition))
                        continue;

                    foreach (IArgumentOperation argument in invocation.Arguments)
                    {
                        if (!SymbolEqualityComparer.Default.Equals(argument.Parameter?.OriginalDefinition, parameter.OriginalDefinition) ||
                            argument.Syntax is not ArgumentSyntax syntax ||
                            GetCallbackLambda(callModel, syntax.Expression) is not { } callback)
                            continue;

                        IMethodSymbol? callbackMethod = callModel.GetSymbolInfo(callback).Symbol as IMethodSymbol;
                        if (callbackMethod is not null &&
                            CanCallMethod(model, callbackMethod, method,
                                new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default)))
                            return true;
                    }
                }
            }
        }
        return false;
    }

    private static bool IsDelegateParameterInvoked(SemanticModel model, IMethodSymbol method, IParameterSymbol parameter)
    {
        foreach (SyntaxReference reference in method.DeclaringSyntaxReferences)
        {
            SyntaxNode syntax = reference.GetSyntax();
            SemanticModel methodModel = model.Compilation.GetSemanticModel(syntax.SyntaxTree);
            foreach (InvocationExpressionSyntax call in syntax.DescendantNodes(descendIntoChildren: node =>
                node == syntax || node is not AnonymousFunctionExpressionSyntax).OfType<InvocationExpressionSyntax>())
            {
                ExpressionSyntax target = call.Expression is MemberAccessExpressionSyntax member &&
                    member.Name.Identifier.ValueText == "Invoke" ? member.Expression : call.Expression;
                if (SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(target).Symbol, parameter))
                    return true;
            }
        }
        return false;
    }

    private static LambdaExpressionSyntax? GetCallbackLambda(SemanticModel model, ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax or CastExpressionSyntax)
            expression = expression is ParenthesizedExpressionSyntax parenthesized
                ? parenthesized.Expression
                : ((CastExpressionSyntax)expression).Expression;

        if (expression is LambdaExpressionSyntax lambda)
            return lambda;
        if (model.GetSymbolInfo(expression).Symbol is not ILocalSymbol local)
            return null;
        foreach (SyntaxReference reference in local.DeclaringSyntaxReferences)
            if (reference.GetSyntax() is VariableDeclaratorSyntax
                { Initializer.Value: LambdaExpressionSyntax initializer })
                return initializer;
        return null;
    }

    private static void RejectCapturedInstance(SemanticModel model, LambdaExpressionSyntax expression)
    {
        if (model.GetOperation(expression) is not { } operation) return;

        if (UsesContainingInstance(operation))
            throw new CompilationException(expression, DiagnosticId.SyntaxNotSupported,
                "Capturing 'this' or 'base' in a lambda is not supported.");
    }

    private static bool UsesContainingInstance(IOperation operation)
    {
        if (operation is INameOfOperation) return false;

        if (operation is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance })
            return true;

        foreach (var child in operation.ChildOperations)
            if (UsesContainingInstance(child)) return true;

        return false;
    }

    /// <summary>
    /// Convert captured local variables/parameters to static fields
    /// Assign values of captured local variables/parameters to related static fields
    /// </summary>
    /// <param name="mc">The method convert context</param>
    private void ConvertLocalToStaticFields(MethodConvert mc)
    {
        if (mc.CapturedLocalSymbols.Count <= 0) return;
        foreach (var local in mc.CapturedLocalSymbols)
        {
            // copy captured local variable/parameter value to related static fields
            var staticFieldIndex = _context.GetOrAddCapturedStaticField(local);
            switch (local)
            {
                case ILocalSymbol localSymbol:
                    if (_byRefCapturedSymbols.Contains(localSymbol))
                    {
                        LdLocSlot(localSymbol);
                    }
                    else
                    {
                        var localIndex = _localVariables[localSymbol];
                        AccessSlot(OpCode.LDLOC, localIndex);
                    }
                    break;
                case IParameterSymbol parameterSymbol:
                    if (_byRefCapturedSymbols.Contains(parameterSymbol))
                    {
                        LdArgSlot(parameterSymbol);
                    }
                    else
                    {
                        var paraIndex = _parameters[parameterSymbol];
                        AccessSlot(OpCode.LDARG, paraIndex);
                    }
                    break;
            }
            AccessSlot(OpCode.STSFLD, staticFieldIndex);
        }
    }
}
