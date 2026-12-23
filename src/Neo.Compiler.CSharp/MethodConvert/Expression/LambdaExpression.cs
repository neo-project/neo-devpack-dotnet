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
        var capturedOwners = model.AnalyzeDataFlow(expression)!.CapturedInside
            .Where(symbol => symbol is ILocalSymbol or IParameterSymbol &&
                             IsEnclosingSymbol(symbol.ContainingSymbol, Symbol))
            .Select(symbol => symbol.ContainingSymbol)
            .OfType<IMethodSymbol>()
            .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default)
            .ToList();
        if (capturedOwners.Count == 0)
            return;

        if (capturedOwners.Any(owner =>
                CanCallMethod(model, owner, owner, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default)) ||
                CanReenterThroughDelegateParameter(model, owner)))
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A lambda capturing local variables is not supported in a recursive method. Pass the values explicitly instead.");

        // A delegate is currently just a code pointer. It cannot carry the values
        // from the activation that created it when it leaves that activation.
        SyntaxNode value = FollowForwardedCapture(model, expression, out bool consumed);
        if (consumed)
            return;

        ISymbol? local = value.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } => model.GetDeclaredSymbol(variable),
            AssignmentExpressionSyntax assignment when assignment.Right == value &&
                (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
                 assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)) => model.GetSymbolInfo(assignment.Left).Symbol,
            _ => null
        };
        if (local is ILocalSymbol { IsRef: false } localSymbol &&
            capturedOwners.All(owner => IsEnclosingSymbol(owner, localSymbol.ContainingSymbol)))
        {
            if (AreLocalDelegateUsesSafe(model, localSymbol, capturedOwners, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)))
                return;
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A captured lambda can only be invoked locally. Pass captured values as explicit parameters before returning or storing the delegate.");
        }

        if (IsLocalDelegateUse(model, value, capturedOwners))
            return;

        // Tuple elements and factory arguments store the delegate rather than
        // consume it like a callback.
        if (value.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax } ||
            value.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax factoryCall } &&
            model.GetSymbolInfo(factoryCall).Symbol is IMethodSymbol factory && IsValueTupleFactory(model, factory))
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A captured lambda cannot be stored in a tuple. Pass captured values as explicit parameters.");

        if (value.Parent is InitializerExpressionSyntax
            {
                RawKind: (int)SyntaxKind.CollectionInitializerExpression,
                Parent: BaseObjectCreationExpressionSyntax
                {
                    Parent: EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax listDeclarator }
                }
            } &&
            model.GetDeclaredSymbol(listDeclarator) is ILocalSymbol { IsRef: false } initCollection &&
            IsLocalCaptureList(model, initCollection, capturedOwners))
            return;

        if (value.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } &&
            (model.GetSymbolInfo(call).Symbol as IMethodSymbol ??
             (model.GetOperation(call) as IInvocationOperation)?.TargetMethod) is { } targetMethod)
        {
            // Collection mutators store the delegate in their receiver. Only permit
            // a list created and consumed within the capturing method.
            if (IsCollectionMutator(model.Compilation, targetMethod))
            {
                ExpressionSyntax? receiver = GetCollectionReceiver(call);
                if (receiver is null || !IsLocalCaptureList(model, receiver, capturedOwners))
                    throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                        "A collection containing a captured lambda cannot leave its creating method. Pass captured values explicitly.");
            }

            // Calls such as Any(values, x => x > threshold) consume the callback
            // within the current activation and are already part of the supported
            // contract surface. A recursive call path is rejected above.
            return;
        }

        throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
            "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");
    }

    private List<SyntaxNode> GetScopeSyntaxNodes(ISymbol scopeSymbol)
    {
        if (SymbolEqualityComparer.Default.Equals(scopeSymbol, Symbol))
            return SyntaxNode is not null ? new List<SyntaxNode> { SyntaxNode } : new List<SyntaxNode>();
        return scopeSymbol.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).ToList();
    }

    private bool AreLocalDelegateUsesSafe(
        SemanticModel model,
        ILocalSymbol local,
        List<IMethodSymbol> capturedOwners,
        HashSet<ILocalSymbol> visited)
    {
        if (!visited.Add(local))
            return true;
        if (!capturedOwners.All(owner => IsEnclosingSymbol(owner, local.ContainingSymbol)))
            return false;
        var scopeNodes = GetScopeSyntaxNodes(local.ContainingSymbol);
        if (scopeNodes.Count == 0)
            return false;
        foreach (SyntaxNode scopeNode in scopeNodes)
        {
            SemanticModel scopeModel = scopeNode.SyntaxTree == model.SyntaxTree
                ? model
                : model.Compilation.GetSemanticModel(scopeNode.SyntaxTree);
            foreach (IdentifierNameSyntax use in scopeNode.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(scopeModel.GetSymbolInfo(use).Symbol, local))
                    continue;
                SyntaxNode current = use;
                while (current.Parent is ParenthesizedExpressionSyntax ||
                       current.Parent is PostfixUnaryExpressionSyntax postfix &&
                       postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
                    current = current.Parent;
                if (IsDirectDelegateConsumption(scopeModel, current,
                        loc => AreLocalDelegateUsesSafe(scopeModel, loc, capturedOwners, visited)))
                    continue;
                if (current.Parent is AssignmentExpressionSyntax assignment &&
                    assignment.Left == current &&
                    (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
                     assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)) &&
                    assignment.Parent is ExpressionStatementSyntax)
                    continue;
                return false;
            }
        }
        return true;
    }

    private static bool IsEnclosingSymbol(ISymbol owner, ISymbol current)
    {
        ISymbol ownerDef = owner.OriginalDefinition;
        for (ISymbol? symbol = current; symbol is not null; symbol = symbol.ContainingSymbol)
            if (SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, ownerDef))
                return true;
        return false;
    }

    private static ExpressionSyntax? GetCollectionReceiver(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Expression,
        MemberBindingExpressionSyntax when call.Parent is ConditionalAccessExpressionSyntax conditional &&
            conditional.WhenNotNull == call => conditional.Expression,
        _ => null
    };

    private bool IsLocalDelegateUse(SemanticModel model, SyntaxNode value, List<IMethodSymbol> capturedOwners)
    {
        if (value.Parent is InvocationExpressionSyntax invocationExpression && invocationExpression.Expression == value)
            return true;

        if (GetReceiverInvocationOperation(model, value) is { } receiverCall &&
            SymbolEqualityComparer.Default.Equals(receiverCall.TargetMethod.ContainingAssembly, model.Compilation.Assembly))
            return true;

        if (GetArgumentOperation(model, value) is { Parent: var argParent } &&
            (argParent is IInvocationOperation extCall &&
             SymbolEqualityComparer.Default.Equals(extCall.TargetMethod.ContainingAssembly, model.Compilation.Assembly) &&
             !IsValueTupleFactory(model, extCall.TargetMethod) &&
             !IsCollectionMutator(model.Compilation, extCall.TargetMethod) ||
             argParent is IObjectCreationOperation { Constructor: { } ctor } &&
             SymbolEqualityComparer.Default.Equals(ctor.ContainingAssembly, model.Compilation.Assembly) ||
             argParent is IPropertyReferenceOperation propRef &&
             SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingAssembly, model.Compilation.Assembly)))
            return true;

        return value is InvocationExpressionSyntax or ConditionalAccessExpressionSyntax or
            BaseObjectCreationExpressionSyntax { Initializer: null } or LambdaExpressionSyntax or
            ParenthesizedExpressionSyntax or CastExpressionSyntax or PostfixUnaryExpressionSyntax &&
            IsDirectDelegateConsumption(model, value,
                loc => AreLocalDelegateUsesSafe(model, loc, capturedOwners, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)));
    }

    private static bool IsDirectDelegateConsumption(
        SemanticModel model,
        SyntaxNode value,
        System.Func<ILocalSymbol, bool>? isSafePatternLocal = null)
    {
        SyntaxNode current = value;
        while (true)
        {
            if (current.Parent is ParenthesizedExpressionSyntax ||
                current.Parent is PostfixUnaryExpressionSyntax postfix &&
                postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                current = current.Parent;
                continue;
            }
            if (current.Parent is ConditionalExpressionSyntax cond &&
                (cond.WhenTrue == current || cond.WhenFalse == current))
            {
                current = cond;
                continue;
            }
            if (current.Parent is BinaryExpressionSyntax coalesce &&
                coalesce.IsKind(SyntaxKind.CoalesceExpression))
            {
                current = coalesce;
                continue;
            }
            break;
        }

        if (current.Parent is InvocationExpressionSyntax invocation && invocation.Expression == current)
            return true;

        if (current.Parent is MemberAccessExpressionSyntax
            {
                Expression: var receiver,
                Parent: InvocationExpressionSyntax invoke
            } member &&
            receiver == current &&
            invoke.Expression == member &&
            model.GetSymbolInfo(member).Symbol is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke })
            return true;

        if (current.Parent is ConditionalAccessExpressionSyntax
            {
                Expression: var condReceiver,
                WhenNotNull: InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax } condInvoke
            } &&
            condReceiver == current &&
            model.GetSymbolInfo(condInvoke).Symbol is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke })
            return true;

        if (current.Parent is IsPatternExpressionSyntax isPattern &&
            isPattern.Expression == current &&
            IsSafeDelegatePattern(model, isPattern.Pattern, isSafePatternLocal))
            return true;

        if (current.Parent is SwitchExpressionSyntax switchExpr &&
            switchExpr.GoverningExpression == current &&
            switchExpr.Arms.All(arm => IsSafeDelegatePattern(model, arm.Pattern, isSafePatternLocal)))
            return true;

        if (current.Parent is BinaryExpressionSyntax binary &&
            (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression)) &&
            ((binary.Left == current && binary.Right.IsKind(SyntaxKind.NullLiteralExpression)) ||
             (binary.Right == current && binary.Left.IsKind(SyntaxKind.NullLiteralExpression))) &&
            model.GetOperation(binary) is IBinaryOperation
            {
                OperatorMethod: null or { ContainingType.SpecialType: SpecialType.System_Delegate }
            })
            return true;

        return false;
    }

    private static bool IsSafeDelegatePattern(
        SemanticModel model,
        PatternSyntax pattern,
        System.Func<ILocalSymbol, bool>? isSafePatternLocal) => pattern switch
        {
            ConstantPatternSyntax { Expression: var expr } => expr.IsKind(SyntaxKind.NullLiteralExpression),
            DiscardPatternSyntax => true,
            UnaryPatternSyntax { Pattern: var inner } unary when unary.OperatorToken.IsKind(SyntaxKind.NotKeyword) =>
                IsSafeDelegatePattern(model, inner, isSafePatternLocal),
            ParenthesizedPatternSyntax paren => IsSafeDelegatePattern(model, paren.Pattern, isSafePatternLocal),
            BinaryPatternSyntax bin when bin.IsKind(SyntaxKind.AndPattern) || bin.IsKind(SyntaxKind.OrPattern) =>
                IsSafeDelegatePattern(model, bin.Left, isSafePatternLocal) &&
                IsSafeDelegatePattern(model, bin.Right, isSafePatternLocal),
            DeclarationPatternSyntax decl => IsSafeDesignation(model, decl.Designation, isSafePatternLocal),
            VarPatternSyntax varPat => IsSafeDesignation(model, varPat.Designation, isSafePatternLocal),
            RecursivePatternSyntax { PositionalPatternClause: null, PropertyPatternClause: null or { Subpatterns.Count: 0 } } rec =>
                rec.Designation is null || IsSafeDesignation(model, rec.Designation, isSafePatternLocal),
            _ => false
        };

    private static bool IsSafeDesignation(
        SemanticModel model,
        VariableDesignationSyntax designation,
        System.Func<ILocalSymbol, bool>? isSafePatternLocal) => designation switch
        {
            DiscardDesignationSyntax => true,
            SingleVariableDesignationSyntax single when isSafePatternLocal is not null =>
                model.GetDeclaredSymbol(single) is ILocalSymbol local && isSafePatternLocal(local),
            _ => false
        };

    private static bool IsValueTupleFactory(SemanticModel model, IMethodSymbol method) =>
        method is { Name: "Create", IsStatic: true } &&
        SymbolEqualityComparer.Default.Equals(method.ContainingType,
            model.Compilation.GetTypeByMetadataName("System.ValueTuple"));

    private bool IsLocalCaptureList(SemanticModel model, ExpressionSyntax receiver, List<IMethodSymbol> capturedOwners) =>
        model.GetSymbolInfo(receiver).Symbol is ILocalSymbol { IsRef: false } collection &&
        IsLocalCaptureList(model, collection, capturedOwners);

    private bool IsLocalCaptureList(SemanticModel model, ILocalSymbol collection, List<IMethodSymbol> capturedOwners)
    {
        if (!capturedOwners.All(owner => IsEnclosingSymbol(owner, collection.ContainingSymbol)) ||
            collection.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax
            { Initializer.Value: BaseObjectCreationExpressionSyntax })
            return false;

        var scopeNodes = GetScopeSyntaxNodes(collection.ContainingSymbol);
        if (scopeNodes.Count == 0)
            return false;

        var listType = model.Compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.List`1");

        // Reject aliases, reassignment, forwarding and extraction of a delegate
        // that is not invoked locally. Preserve local index and foreach calls.
        foreach (SyntaxNode scopeNode in scopeNodes)
        {
            SemanticModel scopeModel = scopeNode.SyntaxTree == model.SyntaxTree
                ? model
                : model.Compilation.GetSemanticModel(scopeNode.SyntaxTree);
            foreach (var use in scopeNode.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(scopeModel.GetSymbolInfo(use).Symbol, collection))
                    continue;

                if (use.Parent is MemberAccessExpressionSyntax member && member.Expression == use)
                {
                    var memberSymbol = scopeModel.GetSymbolInfo(member).Symbol;
                    if (memberSymbol is not null &&
                        SymbolEqualityComparer.Default.Equals(memberSymbol.ContainingType.OriginalDefinition, listType) &&
                        (memberSymbol is IPropertySymbol { Name: "Count" } ||
                         memberSymbol is IMethodSymbol { Name: "Add" or "Clear" or "RemoveAt" } &&
                         member.Parent is InvocationExpressionSyntax invocation && invocation.Expression == member))
                        continue;
                }
                if (use.Parent is ConditionalAccessExpressionSyntax conditional &&
                    conditional.Expression == use &&
                    conditional.WhenNotNull is InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax } condCall &&
                    scopeModel.GetSymbolInfo(condCall).Symbol is IMethodSymbol { Name: "Add" or "Clear" or "RemoveAt" } condMethod &&
                    SymbolEqualityComparer.Default.Equals(condMethod.ContainingType.OriginalDefinition, listType))
                    continue;
                if (use.Parent is ElementAccessExpressionSyntax element && element.Expression == use &&
                    IsInvokedDirectly(element))
                    continue;
                if (use.Parent is ForEachStatementSyntax loop && loop.Expression == use &&
                    scopeModel.GetDeclaredSymbol(loop) is ILocalSymbol item &&
                    loop.Statement.DescendantNodes().OfType<IdentifierNameSyntax>()
                        .Where(identifier => SymbolEqualityComparer.Default.Equals(scopeModel.GetSymbolInfo(identifier).Symbol, item))
                        .All(IsInvokedDirectly))
                    continue;

                return false;
            }
        }
        return true;

        static bool IsInvokedDirectly(ExpressionSyntax value)
        {
            while (value.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax)
                value = (ExpressionSyntax)value.Parent;
            return value.Parent is InvocationExpressionSyntax invocation && invocation.Expression == value;
        }
    }
    private static bool CanCallMethod(SemanticModel model, IMethodSymbol current, IMethodSymbol target,
        HashSet<IMethodSymbol> visited)
    {
        if (!visited.Add(current.OriginalDefinition))
            return false;
        foreach (SyntaxReference reference in current.DeclaringSyntaxReferences)
        {
            SyntaxNode syntax = reference.GetSyntax();
            SemanticModel methodModel = model.Compilation.GetSemanticModel(syntax.SyntaxTree);
            // Conservatively include calls inside nested anonymous functions:
            // invoking a local delegate can re-enter a method with shared capture slots.
            foreach (InvocationExpressionSyntax call in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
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
            // A delegate parameter can also be invoked by a nested lambda.
            foreach (InvocationExpressionSyntax call in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                ExpressionSyntax target = call.Expression is MemberAccessExpressionSyntax member &&
                    member.Name.Identifier.ValueText == "Invoke" ? member.Expression : call.Expression;
                if (SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(target).Symbol?.OriginalDefinition, parameter.OriginalDefinition))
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
        foreach (LambdaExpressionSyntax nested in expression.DescendantNodes().OfType<LambdaExpressionSyntax>())
            if (FollowForwardedCapture(model, nested) == expression)
                return nested;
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
