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
using System.Runtime.CompilerServices;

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
        ITypeSymbol? delegateType = model.GetTypeInfo(expression).ConvertedType;
        InvokeMethod(mc, delegateType is null ? null : ResolveTypeParameters(model, delegateType));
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
        ITypeSymbol? delegateType = model.GetTypeInfo(expression).ConvertedType;
        InvokeMethod(mc, delegateType is null ? null : ResolveTypeParameters(model, delegateType));
    }

    private MethodConvert ConvertLambdaMethod(SemanticModel model, LambdaExpressionSyntax expression, IMethodSymbol symbol)
    {
        IMethodSymbol caller = _inlineMethodSymbols.Count > 0
            ? _inlineMethodSymbols.Peek()
            : _typeOfContext as IMethodSymbol ?? Symbol;
        bool isGeneric = caller.IsGenericMethod || caller.ContainingType.IsGenericType;
        bool needsContext = isGeneric && expression.DescendantNodes().Any(n =>
            n is TypeOfExpressionSyntax or ArrayCreationExpressionSyntax or DefaultExpressionSyntax or CastExpressionSyntax or GenericNameSyntax ||
            n.IsKind(SyntaxKind.DefaultLiteralExpression) ||
            (n is SimpleNameSyntax && model.GetSymbolInfo(n).Symbol is { ContainingType: { } containing } && ContainsTypeParameters(containing)));
        return isGeneric && needsContext
            ? _context.ConvertContextualLambda(model, symbol, caller)
            : _context.ConvertMethod(model, symbol);
    }

    private void ValidateCapturedLambda(SemanticModel model, LambdaExpressionSyntax expression)
    {
        var capturedOwners = model.AnalyzeDataFlow((SyntaxNode)expression)!.CapturedInside
            .Where(symbol => symbol is ILocalSymbol or IParameterSymbol &&
                             IsEnclosingSymbol(symbol.ContainingSymbol, Symbol))
            .Select(symbol => symbol.ContainingSymbol)
            .OfType<IMethodSymbol>()
            .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default)
            .ToList();
        if (capturedOwners.Count == 0)
            return;

        if (capturedOwners.Any(owner => new RecursiveCallAnalysis(model.Compilation, owner).IsRecursive()))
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

    private static bool TryGetLocalCallbacks(SemanticModel model, SyntaxNode scope, ExpressionSyntax receiver,
        out List<ExpressionSyntax> callbacks, HashSet<ILocalSymbol>? visitedCollections = null)
    {
        callbacks = [];
        visitedCollections ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        if (model.GetSymbolInfo(receiver).Symbol is not ILocalSymbol collection)
            return false;

        var aliasTrace = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        while (collection.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is VariableDeclaratorSyntax
            { Initializer.Value: { } init } decl && scope.Contains(decl))
        {
            ExpressionSyntax unwrapped = init;
            while (unwrapped is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax
                { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
                unwrapped = unwrapped is ParenthesizedExpressionSyntax paren
                    ? paren.Expression
                    : ((PostfixUnaryExpressionSyntax)unwrapped).Operand;
            if (unwrapped is IdentifierNameSyntax &&
                model.GetSymbolInfo(unwrapped).Symbol is ILocalSymbol origin &&
                aliasTrace.Add(collection))
            {
                collection = origin;
                continue;
            }
            break;
        }

        if (!visitedCollections.Add(collection))
            return false;

        if (collection.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax
            { Initializer.Value: { } initializer } declaration || !scope.Contains(declaration))
            return false;

        var listType = model.Compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.List`1");
        var mapType = model.Compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.Map`2");
        bool isArray = collection.Type is IArrayTypeSymbol;
        bool isList = SymbolEqualityComparer.Default.Equals(collection.Type.OriginalDefinition, listType);
        bool isMap = SymbolEqualityComparer.Default.Equals(collection.Type.OriginalDefinition, mapType);

        if (isArray)
        {
            if (initializer is CollectionExpressionSyntax collectionExpr)
            {
                foreach (var element in collectionExpr.Elements)
                {
                    if (element is ExpressionElementSyntax exprElem)
                        callbacks.Add(exprElem.Expression);
                    else if (element is SpreadElementSyntax spreadElem &&
                        TryGetLocalCallbacks(model, scope, spreadElem.Expression, out var spreadCallbacks, visitedCollections))
                        callbacks.AddRange(spreadCallbacks);
                    else
                        return false;
                }
            }
            else
            {
                var elements = initializer switch
                {
                    ArrayCreationExpressionSyntax array => array.Initializer,
                    ImplicitArrayCreationExpressionSyntax array => array.Initializer,
                    InitializerExpressionSyntax values => values,
                    _ => null
                };
                if (elements is not null)
                    callbacks.AddRange(elements.Expressions);
                else if (initializer is not ArrayCreationExpressionSyntax)
                    return false;
            }
        }
        else if (isList)
        {
            if (initializer is not BaseObjectCreationExpressionSyntax objectCreation)
                return false;
            if (objectCreation.Initializer is { } initExpr)
            {
                if (!initExpr.IsKind(SyntaxKind.CollectionInitializerExpression))
                    return false;
                foreach (var expr in initExpr.Expressions)
                {
                    if (expr is InitializerExpressionSyntax)
                        return false;
                    callbacks.Add(expr);
                }
            }
        }
        else if (isMap)
        {
            if (initializer is not BaseObjectCreationExpressionSyntax objectCreation)
                return false;
            if (objectCreation.Initializer is { } initExpr)
            {
                if (!initExpr.IsKind(SyntaxKind.ObjectInitializerExpression))
                    return false;
                foreach (var expr in initExpr.Expressions)
                {
                    if (expr is not AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax, Right: var value } assignment ||
                        !assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                        return false;
                    callbacks.Add(value);
                }
            }
        }
        else
            return false;

        // Reject aliases that escape, reassignment, forwarding and extraction of a delegate
        // that is not invoked locally. Preserve local aliases, index and foreach calls.
        var aliases = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default) { collection };
        var queue = new Queue<ILocalSymbol>();
        queue.Enqueue(collection);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var use in scope.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(use).Symbol, current))
                    continue;

                if (use.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax aliasDecl } &&
                    scope.Contains(aliasDecl) &&
                    model.GetDeclaredSymbol(aliasDecl) is ILocalSymbol { IsRef: false } aliasLocal)
                {
                    if (aliases.Add(aliasLocal))
                        queue.Enqueue(aliasLocal);
                    continue;
                }
                if (use.Parent is SpreadElementSyntax { Parent: CollectionExpressionSyntax })
                    continue;
                if (use.Parent is MemberAccessExpressionSyntax member && member.Expression == use)
                {
                    var memberSymbol = model.GetSymbolInfo(member).Symbol;
                    if (isArray && member.Name.Identifier.ValueText == "Length")
                        continue;
                    if (isList && memberSymbol is not null &&
                        SymbolEqualityComparer.Default.Equals(memberSymbol.ContainingType.OriginalDefinition, listType))
                    {
                        if (memberSymbol is IPropertySymbol { Name: "Count" })
                            continue;
                        if (memberSymbol is IMethodSymbol { Name: "Add" or "Clear" or "RemoveAt" } &&
                            member.Parent is InvocationExpressionSyntax invocation && invocation.Expression == member)
                        {
                            if (memberSymbol.Name == "Add" && invocation.ArgumentList.Arguments.Count > 0)
                                callbacks.Add(invocation.ArgumentList.Arguments[0].Expression);
                            continue;
                        }
                    }
                    if (isMap && memberSymbol is not null &&
                        SymbolEqualityComparer.Default.Equals(memberSymbol.ContainingType.OriginalDefinition, mapType) &&
                        memberSymbol is IMethodSymbol { Name: "HasKey" or "Delete" } &&
                        member.Parent is InvocationExpressionSyntax mapInvocation && mapInvocation.Expression == member)
                        continue;
                    return false;
                }
                if (isList && use.Parent is ConditionalAccessExpressionSyntax conditional &&
                    conditional.Expression == use &&
                    conditional.WhenNotNull is InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax } condCall &&
                    model.GetSymbolInfo(condCall).Symbol is IMethodSymbol { Name: "Add" or "Clear" or "RemoveAt" } condMethod &&
                    SymbolEqualityComparer.Default.Equals(condMethod.ContainingType.OriginalDefinition, listType))
                {
                    if (condMethod.Name == "Add" && condCall.ArgumentList.Arguments.Count > 0)
                        callbacks.Add(condCall.ArgumentList.Arguments[0].Expression);
                    continue;
                }
                if (use.Parent is ElementAccessExpressionSyntax element && element.Expression == use)
                {
                    if (IsInvokedDirectly(element))
                        continue;
                    if ((isArray || isMap) && element.Parent is AssignmentExpressionSyntax assignment &&
                        assignment.Left == element && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                    {
                        callbacks.Add(assignment.Right);
                        continue;
                    }
                }
                if (use.Parent is ForEachStatementSyntax loop && loop.Expression == use &&
                    model.GetDeclaredSymbol(loop) is ILocalSymbol item &&
                    loop.Statement.DescendantNodes().OfType<IdentifierNameSyntax>()
                        .Where(identifier => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier).Symbol, item))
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

    private sealed class RecursiveCallAnalysis(Compilation compilation, IMethodSymbol target)
    {
        private readonly HashSet<IMethodSymbol> _visitedMethods = new(SymbolEqualityComparer.Default);
        private readonly HashSet<(SyntaxTree, int, int, bool)> _visitedDelegates = new();
        private readonly HashSet<SyntaxNode> _reachedCalls = new();
        private readonly HashSet<SyntaxNode> _deferredCalls = new();
        private readonly Dictionary<IParameterSymbol, HashSet<SyntaxNode>> _delegateParamArgs = new(SymbolEqualityComparer.Default);
        private bool _delegateArgsChanged;
        // All captured lambdas in the same immutable compilation share the source index.
        private static readonly ConditionalWeakTable<Compilation, Dictionary<ISymbol, List<SyntaxNode?>>> DelegateSources = new();

        public bool IsRecursive()
        {
            // A later call to an already visited helper can supply a new delegate.
            // Keep reached calls across passes and retry only if a skipped argument became reachable
            // or a delegate-invoked target received a newly reached argument.
            do
            {
                _visitedMethods.Clear();
                _visitedDelegates.Clear();
                _deferredCalls.Clear();
                _delegateArgsChanged = false;
                if (CanCallMethod(target))
                    return true;
            }
            while (_deferredCalls.Overlaps(_reachedCalls) || _delegateArgsChanged);
            return false;
        }

        private bool CanCallMethod(IMethodSymbol current)
        {
            if (!_visitedMethods.Add(current.OriginalDefinition))
                return false;
            if (current.MethodKind == MethodKind.Constructor)
            {
                if (CanCallFromInitializers(current.ContainingType))
                    return true;

                // A primary constructor is declared on the type. Only its base clause runs here.
                var declaration = current.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() as TypeDeclarationSyntax;
                if (current.ContainingType.TypeKind == TypeKind.Class && (current.IsImplicitlyDeclared || declaration is not null))
                {
                    if (declaration?.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault() is { } initializer)
                    {
                        var model = compilation.GetSemanticModel(initializer.SyntaxTree);
                        return CanReachTarget(model.GetSymbolInfo(initializer).Symbol as IMethodSymbol) ||
                            initializer.ArgumentList.Arguments.Any(argument => CanCallMethodInSyntax(argument.Expression));
                    }
                    return CanReachTarget(current.ContainingType.BaseType?.InstanceConstructors
                        .FirstOrDefault(ctor => ctor.Parameters.IsEmpty));
                }
            }
            return current.DeclaringSyntaxReferences.Any(reference => CanCallMethodInSyntax(reference.GetSyntax()));
        }

        private bool CanCallFromInitializers(INamedTypeSymbol type)
        {
            foreach (var member in type.GetMembers())
            {
                if (member.IsStatic || member is not (IFieldSymbol or IPropertySymbol))
                    continue;
                foreach (var reference in member.DeclaringSyntaxReferences)
                {
                    var initializer = reference.GetSyntax() switch
                    {
                        VariableDeclaratorSyntax variable => variable.Initializer,
                        PropertyDeclarationSyntax property => property.Initializer,
                        _ => null
                    };
                    if (initializer is not null && CanCallMethodInSyntax(initializer))
                        return true;
                }
            }
            return false;
        }

        private bool CanCallMethodInSyntax(SyntaxNode syntax)
        {
            var model = compilation.GetSemanticModel(syntax.SyntaxTree);
            return model.GetOperation(syntax) switch
            {
                ILocalFunctionOperation local => local.Body is not null && CanCallFrom(local.Body),
                IAnonymousFunctionOperation lambda => CanCallFrom(lambda.Body),
                { } body => CanCallFrom(body),
                _ => false
            };
        }

        private bool CanCallFrom(IOperation operation)
        {
            if (operation is IInvocationOperation or IObjectCreationOperation or IPropertyReferenceOperation)
                _reachedCalls.Add(operation.Syntax);
            // Walk executable operations so implicit calls (including conversions) are visible.
            // Nested bodies run only when the corresponding function is invoked.
            switch (operation)
            {
                case IAnonymousFunctionOperation or ILocalFunctionOperation:
                    return false;
                case IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke, Instance: { } instance } delegateInvoke:
                    BindDelegateInvocationArguments(instance, delegateInvoke.Arguments);
                    if (CanInvokeDelegate(instance, unknownIsRecursive: true))
                        return true;
                    break;
                case IArgumentOperation { Value.Type.TypeKind: TypeKind.Delegate, Parameter.RefKind: RefKind.None } argument:
                    // For source helpers, follow the parameter where it is invoked.
                    // Passing a callback to a helper that ignores it does not execute it.
                    if (argument.Parameter.ContainingSymbol is IMethodSymbol
                        { IsExtern: false, IsAbstract: false, DeclaringSyntaxReferences.Length: > 0 })
                        break;
                    if (CanInvokeDelegate(argument.Value, unknownIsRecursive: false))
                        return true;
                    break;
                case IPropertyReferenceOperation property:
                    bool writes = operation.Parent is IAssignmentOperation assignment && assignment.Target == operation ||
                        operation.Parent is IIncrementOrDecrementOperation;
                    if (writes && CanReachTarget(property.Property.SetMethod) ||
                        (!writes || operation.Parent is not ISimpleAssignmentOperation) && CanReachTarget(property.Property.GetMethod))
                        return true;
                    break;
                case IConversionOperation { OperatorMethod: { Parameters.Length: 1 } convOp } conversion:
                    BindOperatorParameter(convOp.OriginalDefinition.Parameters[0], conversion.Operand.Syntax);
                    if (CanReachTarget(convOp))
                        return true;
                    break;
                default:
                    if (CanReachTarget(operation switch
                    {
                        IInvocationOperation invocation => invocation.TargetMethod,
                        IObjectCreationOperation creation => creation.Constructor,
                        IBinaryOperation binary => binary.OperatorMethod,
                        IUnaryOperation unary => unary.OperatorMethod,
                        IIncrementOrDecrementOperation increment => increment.OperatorMethod,
                        ICompoundAssignmentOperation compound => compound.OperatorMethod,
                        _ => null
                    }))
                        return true;
                    break;
            }
            foreach (var child in operation.ChildOperations)
                if (CanCallFrom(child))
                    return true;
            return false;
        }

        private bool CanReachTarget(IMethodSymbol? callee)
        {
            if (callee is null)
                return false;
            callee = (callee.ReducedFrom ?? callee).OriginalDefinition;
            return GetRecursiveDispatchTargets(compilation, callee).Any(possibleCallee =>
                SymbolEqualityComparer.Default.Equals(possibleCallee, target.OriginalDefinition) ||
                SymbolEqualityComparer.Default.Equals(possibleCallee.ContainingAssembly, compilation.Assembly) &&
                CanCallMethod(possibleCallee));
        }

        private bool CanInvokeExpression(ExpressionSyntax expression, bool unknownIsRecursive)
        {
            while (expression is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax
                { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
                expression = expression is ParenthesizedExpressionSyntax paren
                    ? paren.Expression
                    : ((PostfixUnaryExpressionSyntax)expression).Operand;

            var model = compilation.GetSemanticModel(expression.SyntaxTree);
            if (model.GetOperation(expression) is { } operation)
                return CanInvokeDelegate(operation, unknownIsRecursive);
            // Some method group references are exposed only through symbol information.
            if (expression is not InvocationExpressionSyntax && model.GetSymbolInfo(expression).Symbol is IMethodSymbol method)
                return CanReachTarget(method);
            return unknownIsRecursive;
        }

        private bool CanInvokeDelegate(IOperation operation, bool unknownIsRecursive)
        {
            // Conversions and delegate creations may have the same syntax as their operand.
            switch (operation)
            {
                case IDelegateCreationOperation creation:
                    return CanInvokeDelegate(creation.Target, unknownIsRecursive);
                case IConversionOperation conversion:
                    return CanInvokeDelegate(conversion.Operand, unknownIsRecursive);
                case IParenthesizedOperation parenthesized:
                    return CanInvokeDelegate(parenthesized.Operand, unknownIsRecursive);
            }
            if (!_visitedDelegates.Add((operation.Syntax.SyntaxTree, operation.Syntax.SpanStart, operation.Syntax.Span.Length, unknownIsRecursive)))
                return false;

            if (operation is IInvocationOperation or IPropertyReferenceOperation)
                _reachedCalls.Add(operation.Syntax);
            return operation switch
            {
                IAnonymousFunctionOperation lambda => CanCallFrom(lambda.Body),
                IMethodReferenceOperation method => CanReachTarget(method.Method),
                IConditionalAccessInstanceOperation => ResolveConditionalAccessReceiver(operation) is { } condReceiver
                    ? CanInvokeDelegate(condReceiver, unknownIsRecursive)
                    : unknownIsRecursive,
                IConditionalAccessOperation condAccess => CanInvokeDelegate(condAccess.WhenNotNull, unknownIsRecursive),
                IConditionalOperation conditional => CanInvokeDelegate(conditional.WhenTrue, unknownIsRecursive) ||
                    conditional.WhenFalse is { } whenFalse && CanInvokeDelegate(whenFalse, unknownIsRecursive),
                ICoalesceOperation coalesce => CanInvokeDelegate(coalesce.Value, unknownIsRecursive) ||
                    CanInvokeDelegate(coalesce.WhenNull, unknownIsRecursive),
                ILocalReferenceOperation local => CanInvokeSources(local.Local, unknownIsRecursive),
                IFieldReferenceOperation { Instance: { Type.IsTupleType: true } tupleInstance, Field: { } tupleField } =>
                    CanInvokeTupleField(tupleInstance, tupleField, unknownIsRecursive),
                IFieldReferenceOperation field => CanInvokeSources(field.Field, unknownIsRecursive),
                IParameterReferenceOperation parameter => CanInvokeSources(parameter.Parameter, unknownIsRecursive),
                IArrayElementReferenceOperation array => CanInvokeElement(array.ArrayReference.Syntax, unknownIsRecursive),
                IPropertyReferenceOperation { Property.IsIndexer: true, Instance: { } receiver } property
                    when SymbolEqualityComparer.Default.Equals(property.Property.ContainingType.OriginalDefinition,
                            compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.List`1")) ||
                        SymbolEqualityComparer.Default.Equals(property.Property.ContainingType.OriginalDefinition,
                            compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.Map`2")) =>
                    CanInvokeElement(receiver.Syntax, unknownIsRecursive),
                IPropertyReferenceOperation { Property.GetMethod: { } getter } =>
                    CanReachTarget(getter) || CanInvokeResult(getter, unknownIsRecursive),
                IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke, Instance: { } instance } =>
                    CanInvokeDelegateResult(instance, unknownIsRecursive),
                IInvocationOperation invocation => CanInvokeResult(invocation.TargetMethod, unknownIsRecursive),
                // An unresolved delegate invocation can re-enter the capturing method.
                _ => unknownIsRecursive && operation.ConstantValue is not { HasValue: true, Value: null }
            };
        }

        private static IOperation? ResolveConditionalAccessReceiver(IOperation operation)
        {
            for (IOperation? current = operation; current?.Parent is { } parent; current = parent)
                if (parent is IConditionalAccessOperation condAccess && condAccess.WhenNotNull == current)
                    return condAccess.Operation;
            return null;
        }

        private bool CanInvokeTupleField(IOperation instance, IFieldSymbol tupleField, bool unknownIsRecursive)
        {
            var visited = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
            string targetName = (tupleField.CorrespondingTupleField ?? tupleField).Name;
            return TraceTupleField(instance, targetName, visited);

            bool TraceTupleField(IOperation current, string fieldName, HashSet<ILocalSymbol> seenLocals)
            {
                while (current is IParenthesizedOperation or IConversionOperation)
                    current = current is IParenthesizedOperation p ? p.Operand : ((IConversionOperation)current).Operand;

                if (current is ITupleOperation tuple && tuple.Type is INamedTypeSymbol tupleType)
                {
                    var elements = tupleType.TupleElements;
                    for (int i = 0; i < elements.Length && i < tuple.Elements.Length; i++)
                    {
                        if ((elements[i].CorrespondingTupleField ?? elements[i]).Name == fieldName)
                            return CanInvokeDelegate(tuple.Elements[i], unknownIsRecursive);
                    }
                }

                if (current is IWithOperation withOp)
                {
                    if (withOp.Initializer is { } init)
                    {
                        foreach (var assignment in init.Initializers.OfType<ISimpleAssignmentOperation>())
                        {
                            if (assignment.Target is IFieldReferenceOperation { Field: { } assignedField } &&
                                (assignedField.CorrespondingTupleField ?? assignedField).Name == fieldName)
                                return CanInvokeDelegate(assignment.Value, unknownIsRecursive);
                        }
                    }
                    return TraceTupleField(withOp.Operand, fieldName, seenLocals);
                }

                if (current is ILocalReferenceOperation { Local: { IsRef: false } local } &&
                    seenLocals.Add(local) &&
                    local.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is VariableDeclaratorSyntax
                    { Initializer.Value: { } initExpr } &&
                    local.ContainingSymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is { } scope)
                {
                    var model = compilation.GetSemanticModel(scope.SyntaxTree);
                    bool mutated = scope.DescendantNodes().OfType<IdentifierNameSyntax>().Any(id =>
                        SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol, local) &&
                        (id.Parent is AssignmentExpressionSyntax assign && assign.Left == id ||
                         id.Parent is ArgumentSyntax arg && !arg.RefKindKeyword.IsKind(SyntaxKind.None) ||
                         id.Parent is RefExpressionSyntax));
                    if (!mutated && model.GetOperation(initExpr) is { } initOp)
                        return TraceTupleField(initOp, fieldName, seenLocals);
                }

                return unknownIsRecursive;
            }
        }

        private bool CanInvokeDelegateResult(IOperation delegateOp, bool unknownIsRecursive)
        {
            var seen = new HashSet<(SyntaxTree, int, int)>();
            return TraceResult(delegateOp);

            bool TraceResult(IOperation op)
            {
                while (op is IDelegateCreationOperation or IConversionOperation or IParenthesizedOperation)
                    op = op switch
                    {
                        IDelegateCreationOperation creation => creation.Target,
                        IConversionOperation conversion => conversion.Operand,
                        IParenthesizedOperation paren => paren.Operand,
                        _ => op
                    };

                if (!seen.Add((op.Syntax.SyntaxTree, op.Syntax.SpanStart, op.Syntax.Span.Length)))
                    return false;

                return op switch
                {
                    IAnonymousFunctionOperation lambda => CanInvokeSources(lambda.Symbol, unknownIsRecursive),
                    IMethodReferenceOperation method => CanInvokeResult(method.Method, unknownIsRecursive),
                    IConditionalOperation cond => TraceResult(cond.WhenTrue) ||
                        cond.WhenFalse is { } wf && TraceResult(wf),
                    ICoalesceOperation coal => TraceResult(coal.Value) || TraceResult(coal.WhenNull),
                    IConditionalAccessInstanceOperation => ResolveConditionalAccessReceiver(op) is { } recv
                        ? TraceResult(recv)
                        : unknownIsRecursive,
                    ILocalReferenceOperation local => TraceResultSources(local.Local),
                    IFieldReferenceOperation field => TraceResultSources(field.Field),
                    IParameterReferenceOperation param => TraceResultSources(param.Parameter),
                    _ => unknownIsRecursive && op.ConstantValue is not { HasValue: true, Value: null }
                };
            }

            bool TraceResultSources(ISymbol symbol)
            {
                var index = DelegateSources.GetValue(compilation, BuildDelegateSources);
                if (!index.TryGetValue(NormalizeSourceSymbol(symbol), out var sources))
                    return unknownIsRecursive;
                foreach (var source in sources)
                {
                    if (source is ExpressionSyntax expr)
                    {
                        while (expr is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax
                            { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
                            expr = expr is ParenthesizedExpressionSyntax p
                                ? p.Expression
                                : ((PostfixUnaryExpressionSyntax)expr).Operand;
                        var model = compilation.GetSemanticModel(expr.SyntaxTree);
                        if (model.GetOperation(expr) is { } srcOp)
                        {
                            if (TraceResult(srcOp))
                                return true;
                        }
                        else if (expr is not InvocationExpressionSyntax &&
                            model.GetSymbolInfo(expr).Symbol is IMethodSymbol method)
                        {
                            if (CanInvokeResult(method, unknownIsRecursive))
                                return true;
                        }
                        else if (unknownIsRecursive)
                            return true;
                    }
                    else if (unknownIsRecursive)
                        return true;
                }
                return false;
            }
        }

        private bool CanInvokeResult(IMethodSymbol factory, bool unknownIsRecursive)
        {
            bool found = false;
            foreach (var method in GetRecursiveDispatchTargets(compilation, factory.OriginalDefinition))
            {
                if (method.IsAbstract)
                    continue;
                found = true;
                if (CanInvokeSources(method, unknownIsRecursive))
                    return true;
            }
            return !found && unknownIsRecursive;
        }

        private bool CanInvokeElement(SyntaxNode receiver, bool unknownIsRecursive)
        {
            var model = compilation.GetSemanticModel(receiver.SyntaxTree);
            if (receiver is not ExpressionSyntax expression ||
                model.GetSymbolInfo(expression).Symbol is not ILocalSymbol local ||
                local.ContainingSymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } scope ||
                !TryGetLocalCallbacks(model, scope, expression, out var callbacks))
                return unknownIsRecursive;

            return callbacks.Any(callback => CanInvokeExpression(callback, unknownIsRecursive));
        }

        private void BindOperatorParameter(IParameterSymbol parameter, SyntaxNode argumentSyntax)
        {
            var param = parameter.OriginalDefinition;
            if (param.Type.TypeKind is not (TypeKind.Delegate or TypeKind.TypeParameter))
                return;
            if (!_delegateParamArgs.TryGetValue(param, out var set))
                _delegateParamArgs[param] = set = new HashSet<SyntaxNode>();
            if (set.Add(argumentSyntax))
                _delegateArgsChanged = true;
        }

        private void BindDelegateInvocationArguments(IOperation delegateOp, System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments)
        {
            if (arguments.IsDefaultOrEmpty)
                return;
            var seen = new HashSet<(SyntaxTree, int, int)>();
            VisitTarget(delegateOp);

            void BindParameters(IMethodSymbol method)
            {
                foreach (var arg in arguments)
                {
                    int ordinal = arg.Parameter?.Ordinal ?? -1;
                    if (ordinal < 0 || ordinal >= method.Parameters.Length)
                        continue;
                    var param = method.Parameters[ordinal].OriginalDefinition;
                    if (param.Type.TypeKind is not (TypeKind.Delegate or TypeKind.TypeParameter))
                        continue;
                    if (!_delegateParamArgs.TryGetValue(param, out var set))
                        _delegateParamArgs[param] = set = new HashSet<SyntaxNode>();
                    if (set.Add(arg.Value.Syntax))
                        _delegateArgsChanged = true;
                }
            }

            void VisitTarget(IOperation op)
            {
                while (op is IDelegateCreationOperation or IConversionOperation or IParenthesizedOperation)
                    op = op switch
                    {
                        IDelegateCreationOperation creation => creation.Target,
                        IConversionOperation conversion => conversion.Operand,
                        IParenthesizedOperation paren => paren.Operand,
                        _ => op
                    };

                if (!seen.Add((op.Syntax.SyntaxTree, op.Syntax.SpanStart, op.Syntax.Span.Length)))
                    return;

                switch (op)
                {
                    case IAnonymousFunctionOperation lambda:
                        BindParameters(lambda.Symbol);
                        break;
                    case IMethodReferenceOperation methodRef:
                        foreach (var dispatchTarget in GetRecursiveDispatchTargets(compilation, methodRef.Method.OriginalDefinition))
                            BindParameters(dispatchTarget);
                        break;
                    case IConditionalAccessInstanceOperation:
                        if (ResolveConditionalAccessReceiver(op) is { } recv)
                            VisitTarget(recv);
                        break;
                    case IConditionalAccessOperation condAccess:
                        VisitTarget(condAccess.WhenNotNull);
                        break;
                    case IConditionalOperation cond:
                        VisitTarget(cond.WhenTrue);
                        if (cond.WhenFalse is { } wf)
                            VisitTarget(wf);
                        break;
                    case ICoalesceOperation coal:
                        VisitTarget(coal.Value);
                        VisitTarget(coal.WhenNull);
                        break;
                    case ILocalReferenceOperation local:
                        VisitSources(local.Local);
                        break;
                    case IFieldReferenceOperation field:
                        VisitSources(field.Field);
                        break;
                    case IParameterReferenceOperation param:
                        VisitSources(param.Parameter);
                        break;
                    case IPropertyReferenceOperation { Property.GetMethod: { } getter }:
                        foreach (var method in GetRecursiveDispatchTargets(compilation, getter.OriginalDefinition))
                            if (!method.IsAbstract)
                                VisitSources(method);
                        break;
                    case IInvocationOperation invocation:
                        foreach (var method in GetRecursiveDispatchTargets(compilation, invocation.TargetMethod.OriginalDefinition))
                            if (!method.IsAbstract)
                                VisitSources(method);
                        break;
                }
            }

            void VisitSources(ISymbol symbol)
            {
                if (symbol is IParameterSymbol paramSym &&
                    _delegateParamArgs.TryGetValue(paramSym.OriginalDefinition, out var boundArgs))
                {
                    foreach (var boundSyntax in boundArgs)
                        VisitExpression(boundSyntax);
                }

                var index = DelegateSources.GetValue(compilation, BuildDelegateSources);
                if (!index.TryGetValue(NormalizeSourceSymbol(symbol), out var sources))
                    return;
                foreach (var source in sources)
                    if (source is not null)
                        VisitExpression(source);
            }

            void VisitExpression(SyntaxNode syntax)
            {
                if (syntax is not ExpressionSyntax expr)
                    return;
                while (expr is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax
                    { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
                    expr = expr is ParenthesizedExpressionSyntax p
                        ? p.Expression
                        : ((PostfixUnaryExpressionSyntax)expr).Operand;
                var model = compilation.GetSemanticModel(expr.SyntaxTree);
                if (model.GetOperation(expr) is { } srcOp)
                    VisitTarget(srcOp);
                else if (expr is not InvocationExpressionSyntax &&
                    model.GetSymbolInfo(expr).Symbol is IMethodSymbol method)
                {
                    foreach (var dispatchTarget in GetRecursiveDispatchTargets(compilation, method.OriginalDefinition))
                        BindParameters(dispatchTarget);
                }
            }
        }

        private bool CanInvokeSources(ISymbol symbol, bool unknownIsRecursive)
        {
            if (symbol is ILocalSymbol local && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                is ForEachStatementSyntax loop)
                return CanInvokeElement(loop.Expression, unknownIsRecursive);

            bool hasBoundDelegateArgs = symbol is IParameterSymbol boundParam &&
                _delegateParamArgs.TryGetValue(boundParam.OriginalDefinition, out var boundArgs) &&
                boundArgs.Count > 0;
            if (hasBoundDelegateArgs)
            {
                foreach (var boundSyntax in _delegateParamArgs[((IParameterSymbol)symbol).OriginalDefinition])
                    if (boundSyntax is ExpressionSyntax expr ? CanInvokeExpression(expr, unknownIsRecursive) : unknownIsRecursive)
                        return true;
            }

            var index = DelegateSources.GetValue(compilation, BuildDelegateSources);
            if (!index.TryGetValue(NormalizeSourceSymbol(symbol), out var sources))
                return !hasBoundDelegateArgs && unknownIsRecursive;

            // Prefer reached calls for helpers. For the capturing method itself we
            // start inside the body, so its possible incoming calls are still needed.
            bool hasReachedCall = hasBoundDelegateArgs || symbol is IParameterSymbol && sources.Any(source =>
                source?.Parent is ArgumentSyntax { Parent: BaseArgumentListSyntax { Parent: { } call } } &&
                _reachedCalls.Contains(call));
            foreach (var source in sources)
            {
                if (hasReachedCall && source?.Parent is ArgumentSyntax { Parent: BaseArgumentListSyntax { Parent: { } call } } &&
                    !_reachedCalls.Contains(call))
                {
                    _deferredCalls.Add(call);
                    continue;
                }
                if (source is ArgumentSyntax argument &&
                    compilation.GetSemanticModel(argument.SyntaxTree).GetOperation(argument) is IArgumentOperation { Parameter: { } parameter })
                {
                    // Follow the values written by the callee back to the ref/out argument.
                    if (_visitedDelegates.Add((argument.SyntaxTree, argument.SpanStart, argument.Span.Length, unknownIsRecursive)) &&
                        CanInvokeSources(parameter, unknownIsRecursive))
                        return true;
                }
                else if (source is ExpressionSyntax value ? CanInvokeExpression(value, unknownIsRecursive) : unknownIsRecursive)
                    return true;
            }
            return false;
        }

        private static ISymbol NormalizeSourceSymbol(ISymbol symbol)
            => (symbol is IMethodSymbol { AssociatedSymbol: { } associated } ? associated : symbol).OriginalDefinition;

        private static Dictionary<ISymbol, List<SyntaxNode?>> BuildDelegateSources(Compilation compilation)
        {
            var sources = new Dictionary<ISymbol, List<SyntaxNode?>>(SymbolEqualityComparer.Default);
            void Add(ISymbol? symbol, SyntaxNode? value)
            {
                ITypeSymbol? type = symbol switch
                {
                    ILocalSymbol local => local.Type,
                    IFieldSymbol field => field.Type,
                    IPropertySymbol property => property.Type,
                    IParameterSymbol parameter => parameter.Type,
                    IMethodSymbol method => method.ReturnType,
                    _ => null
                };
                if (type?.TypeKind is not (TypeKind.Delegate or TypeKind.TypeParameter))
                    return;
                ISymbol originalSymbol = symbol!;
                symbol = NormalizeSourceSymbol(originalSymbol);
                if (!sources.TryGetValue(symbol, out var values))
                    sources[symbol] = values = [];
                values.Add(value);
                if (originalSymbol is IPropertySymbol { SetMethod: { Parameters.Length: 1 } setter })
                    Add(setter.Parameters[0], value);
                if (originalSymbol is IParameterSymbol { ContainingSymbol: IPropertySymbol indexer } idxParam)
                {
                    if (indexer.GetMethod is { } getter && idxParam.Ordinal < getter.Parameters.Length)
                        Add(getter.Parameters[idxParam.Ordinal], value);
                    if (indexer.SetMethod is { } idxSetter && idxParam.Ordinal < idxSetter.Parameters.Length)
                        Add(idxSetter.Parameters[idxParam.Ordinal], value);
                }
            }

            void AddRecordPropertyIfPrimaryCtorParam(IParameterSymbol parameter, SyntaxNode? value)
            {
                if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: { IsRecord: true } recordType } &&
                    recordType.GetMembers(parameter.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } recordProp)
                    Add(recordProp, value);
            }

            void AddAssignment(SemanticModel model, SyntaxNode left, SyntaxNode? right)
            {
                while (right is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax
                    { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
                    right = right is ParenthesizedExpressionSyntax paren
                        ? paren.Expression
                        : ((PostfixUnaryExpressionSyntax)right).Operand;
                if (right is ConditionalExpressionSyntax conditional)
                {
                    AddAssignment(model, left, conditional.WhenTrue);
                    AddAssignment(model, left, conditional.WhenFalse);
                    return;
                }
                if (left is DeclarationExpressionSyntax declaration)
                    AddAssignment(model, declaration.Designation, right);
                else if (left is SingleVariableDesignationSyntax variable)
                    Add(model.GetDeclaredSymbol(variable), right);
                else if (left is ParenthesizedVariableDesignationSyntax or TupleExpressionSyntax)
                {
                    var targets = left is ParenthesizedVariableDesignationSyntax designation
                        ? designation.Variables.Cast<SyntaxNode>()
                        : ((TupleExpressionSyntax)left).Arguments.Select(argument => argument.Expression);
                    var values = right as TupleExpressionSyntax;
                    int i = 0;
                    foreach (var target in targets)
                    {
                        // An opaque tuple result is an unknown write to each delegate slot.
                        var value = values is not null && i < values.Arguments.Count ? values.Arguments[i].Expression : null;
                        AddAssignment(model, target, value);
                        i++;
                    }
                }
                else if (left is ExpressionSyntax expression)
                    Add(model.GetSymbolInfo(expression).Symbol, right);
            }

            static ExpressionSyntax? GetDirectPatternSource(SingleVariableDesignationSyntax designation)
            {
                SyntaxNode? current = designation.Parent;
                while (current is PatternSyntax pattern)
                {
                    switch (pattern)
                    {
                        case DeclarationPatternSyntax:
                        case VarPatternSyntax:
                        case ParenthesizedPatternSyntax:
                        case RecursivePatternSyntax { PositionalPatternClause: null, PropertyPatternClause: null or { Subpatterns.Count: 0 } }:
                        case BinaryPatternSyntax bin when bin.IsKind(SyntaxKind.AndPattern) || bin.IsKind(SyntaxKind.OrPattern):
                            current = pattern.Parent;
                            continue;
                        default:
                            return null;
                    }
                }
                return current switch
                {
                    IsPatternExpressionSyntax isPat => isPat.Expression,
                    SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax sw } => sw.GoverningExpression,
                    CasePatternSwitchLabelSyntax { Parent: SwitchSectionSyntax { Parent: SwitchStatementSyntax sw } } => sw.Expression,
                    _ => null
                };
            }

            foreach (var tree in compilation.SyntaxTrees)
            {
                var model = compilation.GetSemanticModel(tree);
                foreach (var node in tree.GetRoot().DescendantNodes())
                {
                    switch (node)
                    {
                        case VariableDeclaratorSyntax { Initializer.Value: { } value } variable:
                            Add(model.GetDeclaredSymbol(variable), value);
                            break;
                        case PropertyDeclarationSyntax { Initializer.Value: { } value } property:
                            Add(model.GetDeclaredSymbol(property), value);
                            break;
                        case ParameterSyntax { Default.Value: { } value } parameter:
                            if (model.GetDeclaredSymbol(parameter) is IParameterSymbol paramSymbol)
                            {
                                Add(paramSymbol, value);
                                AddRecordPropertyIfPrimaryCtorParam(paramSymbol, value);
                            }
                            break;
                        case AssignmentExpressionSyntax assignment:
                            AddAssignment(model, assignment.Left, assignment.Right);
                            break;
                        case AnonymousObjectMemberDeclaratorSyntax anonMember:
                            Add(model.GetDeclaredSymbol(anonMember), anonMember.Expression);
                            break;
                        case SingleVariableDesignationSyntax designation when GetDirectPatternSource(designation) is { } patternSource:
                            Add(model.GetDeclaredSymbol(designation), patternSource);
                            break;
                        case ArgumentSyntax argument when model.GetOperation(argument) is IArgumentOperation { Parameter: { } parameter }:
                            if (parameter.RefKind != RefKind.Out)
                            {
                                Add(parameter, argument.Expression);
                                AddRecordPropertyIfPrimaryCtorParam(parameter, argument.Expression);
                                if (parameter.ContainingSymbol is IMethodSymbol calleeMethod &&
                                    (calleeMethod.IsVirtual || calleeMethod.IsAbstract || calleeMethod.IsOverride ||
                                     calleeMethod.ContainingType.TypeKind == TypeKind.Interface))
                                {
                                    foreach (var dispatchTarget in GetRecursiveDispatchTargets(compilation, calleeMethod.OriginalDefinition))
                                    {
                                        if (!SymbolEqualityComparer.Default.Equals(dispatchTarget, calleeMethod.OriginalDefinition) &&
                                            parameter.Ordinal < dispatchTarget.Parameters.Length)
                                            Add(dispatchTarget.Parameters[parameter.Ordinal], argument.Expression);
                                    }
                                }
                            }
                            if (parameter.RefKind is RefKind.Ref or RefKind.Out)
                                AddAssignment(model, argument.Expression, argument);
                            break;
                        case ReturnStatementSyntax { Expression: { } value }:
                            Add(model.GetEnclosingSymbol(node.SpanStart), value);
                            break;
                        case LambdaExpressionSyntax { ExpressionBody: { } body } lambda:
                            Add(model.GetSymbolInfo(lambda).Symbol, body);
                            break;
                        case ArrowExpressionClauseSyntax arrow when arrow.Parent is MethodDeclarationSyntax or
                            LocalFunctionStatementSyntax or PropertyDeclarationSyntax or IndexerDeclarationSyntax or AccessorDeclarationSyntax:
                            Add(model.GetDeclaredSymbol(arrow.Parent), arrow.Expression);
                            break;
                    }
                }
            }
            return sources;
        }
    }

    private static IEnumerable<IMethodSymbol> GetRecursiveDispatchTargets(Compilation compilation, IMethodSymbol callee)
    {
        yield return callee;
        if (callee.ContainingType.TypeKind == TypeKind.Interface)
        {
            foreach (INamedTypeSymbol type in compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type).OfType<INamedTypeSymbol>())
            {
                if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
                    continue;
                foreach (INamedTypeSymbol implementedInterface in type.AllInterfaces)
                {
                    if (!SymbolEqualityComparer.Default.Equals(implementedInterface.OriginalDefinition, callee.ContainingType))
                        continue;
                    foreach (IMethodSymbol member in implementedInterface.GetMembers(callee.Name).OfType<IMethodSymbol>())
                    {
                        if (SymbolEqualityComparer.Default.Equals(member.OriginalDefinition, callee) &&
                            type.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation)
                            yield return implementation.OriginalDefinition;
                    }
                }
            }
            yield break;
        }
        if (!callee.IsVirtual && !callee.IsAbstract && !callee.IsOverride)
            yield break;

        foreach (IMethodSymbol candidate in compilation.GetSymbolsWithName(callee.Name, SymbolFilter.Member).OfType<IMethodSymbol>())
        {
            for (IMethodSymbol? overridden = candidate.OverriddenMethod; overridden is not null;
                overridden = overridden.OverriddenMethod)
            {
                if (!SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, callee))
                    continue;
                yield return candidate.OriginalDefinition;
                break;
            }
        }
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
