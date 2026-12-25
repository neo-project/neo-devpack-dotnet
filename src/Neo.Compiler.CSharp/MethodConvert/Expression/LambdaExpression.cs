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
        if (!model.AnalyzeDataFlow((SyntaxNode)expression).CapturedInside.Any(symbol =>
            symbol is ILocalSymbol or IParameterSymbol &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingSymbol.OriginalDefinition, Symbol.OriginalDefinition)))
            return;

        if (new RecursiveCallAnalysis(model.Compilation, Symbol).IsRecursive())
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A lambda capturing local variables is not supported in a recursive method. Pass the values explicitly instead.");

        // A delegate is currently just a code pointer. It cannot carry the values
        // from the activation that created it when it leaves that activation.
        SyntaxNode value = expression;
        while (value.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
            value = value.Parent;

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

        if (value.Parent is InvocationExpressionSyntax invocationExpression && invocationExpression.Expression == value)
            return;

        // Tuple elements and factory arguments store the delegate rather than
        // consume it like a callback.
        if (value.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax } ||
            value.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax factoryCall } &&
            model.GetSymbolInfo(factoryCall).Symbol is IMethodSymbol factory && IsValueTupleFactory(model, factory))
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A captured lambda cannot be stored in a tuple. Pass captured values as explicit parameters.");

        // List.Add stores the delegate in its receiver. Only permit a list
        // created and consumed within the capturing method.
        if (value.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } &&
            call.Expression is MemberAccessExpressionSyntax member &&
            model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Add" } add &&
            SymbolEqualityComparer.Default.Equals(add.ContainingType.OriginalDefinition,
                model.Compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.List`1")) &&
            (SyntaxNode is null || !TryGetLocalCallbacks(model, SyntaxNode, member.Expression, out _)))
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A collection containing a captured lambda cannot leave its creating method. Pass captured values explicitly.");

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
        if (value.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax })
            return;

        throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
            "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");
    }

    private static bool IsValueTupleFactory(SemanticModel model, IMethodSymbol method) =>
        method is { Name: "Create", IsStatic: true } &&
        SymbolEqualityComparer.Default.Equals(method.ContainingType,
            model.Compilation.GetTypeByMetadataName("System.ValueTuple"));

    private static bool TryGetLocalCallbacks(SemanticModel model, SyntaxNode scope, ExpressionSyntax receiver,
        out List<ExpressionSyntax> callbacks)
    {
        callbacks = [];
        if (model.GetSymbolInfo(receiver).Symbol is not ILocalSymbol collection ||
            collection.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax
            { Initializer.Value: { } initializer } declaration || !scope.Contains(declaration))
            return false;

        var listType = model.Compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.List`1");
        if (collection.Type is IArrayTypeSymbol)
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
        else if (!SymbolEqualityComparer.Default.Equals(collection.Type.OriginalDefinition, listType) ||
            initializer is not BaseObjectCreationExpressionSyntax { Initializer: null })
            return false;

        // Reject aliases, reassignment, forwarding and extraction of a delegate
        // that is not invoked locally. Preserve local index and foreach calls.
        foreach (var use in scope.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(use).Symbol, collection))
                continue;

            if (use.Parent is MemberAccessExpressionSyntax member && member.Expression == use)
            {
                var memberSymbol = model.GetSymbolInfo(member).Symbol;
                if (collection.Type is IArrayTypeSymbol && member.Name.Identifier.ValueText == "Length")
                    continue;
                if (memberSymbol is null || !SymbolEqualityComparer.Default.Equals(memberSymbol.ContainingType.OriginalDefinition, listType))
                    return false;
                if (memberSymbol is IPropertySymbol { Name: "Count" })
                    continue;
                if (memberSymbol is IMethodSymbol { Name: "Add" or "Clear" or "RemoveAt" } &&
                    member.Parent is InvocationExpressionSyntax invocation && invocation.Expression == member)
                {
                    if (memberSymbol.Name == "Add")
                        callbacks.Add(invocation.ArgumentList.Arguments[0].Expression);
                    continue;
                }
            }
            if (use.Parent is ElementAccessExpressionSyntax element && element.Expression == use)
            {
                if (IsInvokedDirectly(element))
                    continue;
                if (collection.Type is IArrayTypeSymbol && element.Parent is AssignmentExpressionSyntax assignment &&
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
        // All captured lambdas in the same immutable compilation share the source index.
        private static readonly ConditionalWeakTable<Compilation, Dictionary<ISymbol, List<SyntaxNode?>>> DelegateSources = new();

        public bool IsRecursive()
        {
            // A later call to an already visited helper can supply a new delegate.
            // Keep reached calls across passes and retry only if a skipped argument became reachable.
            do
            {
                _visitedMethods.Clear();
                _visitedDelegates.Clear();
                _deferredCalls.Clear();
                if (CanCallMethod(target))
                    return true;
            }
            while (_deferredCalls.Overlaps(_reachedCalls));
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
                case IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke, Instance: { } instance }:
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
                default:
                    if (CanReachTarget(operation switch
                    {
                        IInvocationOperation invocation => invocation.TargetMethod,
                        IObjectCreationOperation creation => creation.Constructor,
                        IBinaryOperation binary => binary.OperatorMethod,
                        IUnaryOperation unary => unary.OperatorMethod,
                        IIncrementOrDecrementOperation increment => increment.OperatorMethod,
                        ICompoundAssignmentOperation compound => compound.OperatorMethod,
                        IConversionOperation conversion => conversion.OperatorMethod,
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
                IConditionalOperation conditional => CanInvokeDelegate(conditional.WhenTrue, unknownIsRecursive) ||
                    conditional.WhenFalse is { } whenFalse && CanInvokeDelegate(whenFalse, unknownIsRecursive),
                ICoalesceOperation coalesce => CanInvokeDelegate(coalesce.Value, unknownIsRecursive) ||
                    CanInvokeDelegate(coalesce.WhenNull, unknownIsRecursive),
                ILocalReferenceOperation local => CanInvokeSources(local.Local, unknownIsRecursive),
                IFieldReferenceOperation field => CanInvokeSources(field.Field, unknownIsRecursive),
                IParameterReferenceOperation parameter => CanInvokeSources(parameter.Parameter, unknownIsRecursive),
                IArrayElementReferenceOperation array => CanInvokeElement(array.ArrayReference.Syntax, unknownIsRecursive),
                IPropertyReferenceOperation { Property.IsIndexer: true, Instance: { } receiver } property
                    when SymbolEqualityComparer.Default.Equals(property.Property.ContainingType.OriginalDefinition,
                        compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.List`1")) =>
                    CanInvokeElement(receiver.Syntax, unknownIsRecursive),
                IPropertyReferenceOperation { Property.GetMethod: { } getter } =>
                    CanReachTarget(getter) || CanInvokeResult(getter, unknownIsRecursive),
                IInvocationOperation invocation => CanInvokeResult(invocation.TargetMethod, unknownIsRecursive),
                // An unresolved delegate invocation can re-enter the capturing method.
                _ => unknownIsRecursive && operation.ConstantValue is not { HasValue: true, Value: null }
            };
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

        private bool CanInvokeSources(ISymbol symbol, bool unknownIsRecursive)
        {
            if (symbol is ILocalSymbol local && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                is ForEachStatementSyntax loop)
                return CanInvokeElement(loop.Expression, unknownIsRecursive);

            var index = DelegateSources.GetValue(compilation, BuildDelegateSources);
            if (!index.TryGetValue(NormalizeSourceSymbol(symbol), out var sources))
                return unknownIsRecursive;

            // Prefer reached calls for helpers. For the capturing method itself we
            // start inside the body, so its possible incoming calls are still needed.
            bool hasReachedCall = symbol is IParameterSymbol && sources.Any(source =>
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
                symbol = NormalizeSourceSymbol(symbol!);
                if (!sources.TryGetValue(symbol, out var values))
                    sources[symbol] = values = [];
                values.Add(value);
            }

            void AddAssignment(SemanticModel model, SyntaxNode left, SyntaxNode? right)
            {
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
                            Add(model.GetDeclaredSymbol(parameter), value);
                            break;
                        case AssignmentExpressionSyntax assignment:
                            AddAssignment(model, assignment.Left, assignment.Right);
                            break;
                        case ArgumentSyntax argument when model.GetOperation(argument) is IArgumentOperation { Parameter: { } parameter }:
                            if (parameter.RefKind != RefKind.Out)
                                Add(parameter, argument.Expression);
                            if (parameter.RefKind is RefKind.Ref or RefKind.Out)
                                AddAssignment(model, argument.Expression, argument);
                            break;
                        case ReturnStatementSyntax { Expression: { } value }:
                            Add(model.GetEnclosingSymbol(node.SpanStart), value);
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
