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

        if (new RecursiveCallAnalysis(model.Compilation, Symbol).CanCallMethod(Symbol))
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

    private sealed class RecursiveCallAnalysis(Compilation compilation, IMethodSymbol target)
    {
        private readonly HashSet<IMethodSymbol> _visitedMethods = new(SymbolEqualityComparer.Default);
        private readonly HashSet<(SyntaxTree, int, int, bool)> _visitedDelegates = new();
        private Dictionary<ISymbol, List<ExpressionSyntax>>? _delegateSources;

        public bool CanCallMethod(IMethodSymbol current)
        {
            if (!_visitedMethods.Add(current.OriginalDefinition))
                return false;
            return current.DeclaringSyntaxReferences.Any(reference => CanCallMethodInSyntax(reference.GetSyntax()));
        }

        private bool CanCallMethodInSyntax(SyntaxNode syntax)
        {
            var model = compilation.GetSemanticModel(syntax.SyntaxTree);
            // Do not follow nested bodies unless their delegates may be invoked.
            foreach (SyntaxNode call in syntax.DescendantNodes(descendIntoChildren: node =>
                node == syntax || node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).Where(node => node is
                    InvocationExpressionSyntax or ObjectCreationExpressionSyntax or
                    ImplicitObjectCreationExpressionSyntax or ConstructorInitializerSyntax))
            {
                if (model.GetOperation(call) is IInvocationOperation
                    { TargetMethod.MethodKind: MethodKind.DelegateInvoke, Instance: { } instance } &&
                    CanInvokeDelegate(instance, unknownIsRecursive: true))
                    return true;

                // A callback passed to a method or constructor may be invoked there.
                BaseArgumentListSyntax? arguments = call switch
                {
                    InvocationExpressionSyntax invocation => invocation.ArgumentList,
                    ObjectCreationExpressionSyntax creation => creation.ArgumentList,
                    ImplicitObjectCreationExpressionSyntax creation => creation.ArgumentList,
                    ConstructorInitializerSyntax initializer => initializer.ArgumentList,
                    _ => null
                };
                if (arguments is not null)
                {
                    foreach (ArgumentSyntax argument in arguments.Arguments)
                        if (model.GetTypeInfo(argument.Expression).ConvertedType?.TypeKind == TypeKind.Delegate &&
                            CanInvokeExpression(argument.Expression, unknownIsRecursive: false))
                            return true;
                }

                if (model.GetSymbolInfo(call).Symbol is IMethodSymbol callee && CanReachTarget(callee))
                    return true;
            }
            return false;
        }

        private bool CanReachTarget(IMethodSymbol callee)
        {
            callee = (callee.ReducedFrom ?? callee).OriginalDefinition;
            return GetDispatchTargets(compilation, callee).Any(possibleCallee =>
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

            return operation switch
            {
                IAnonymousFunctionOperation lambda => CanCallMethodInSyntax(lambda.Syntax),
                IMethodReferenceOperation method => CanReachTarget(method.Method),
                IConditionalOperation conditional => CanInvokeDelegate(conditional.WhenTrue, unknownIsRecursive) ||
                    conditional.WhenFalse is { } whenFalse && CanInvokeDelegate(whenFalse, unknownIsRecursive),
                ICoalesceOperation coalesce => CanInvokeDelegate(coalesce.Value, unknownIsRecursive) ||
                    CanInvokeDelegate(coalesce.WhenNull, unknownIsRecursive),
                ILocalReferenceOperation local => CanInvokeSources(local.Local, unknownIsRecursive),
                IFieldReferenceOperation field => CanInvokeSources(field.Field, unknownIsRecursive),
                IParameterReferenceOperation parameter => CanInvokeSources(parameter.Parameter, unknownIsRecursive),
                IPropertyReferenceOperation property => property.Property.GetMethod is { } getter && CanReachTarget(getter) ||
                    CanInvokeSources(property.Property, unknownIsRecursive),
                IInvocationOperation invocation => GetDispatchTargets(compilation, invocation.TargetMethod.OriginalDefinition).Any(method =>
                    CanInvokeSources(method, unknownIsRecursive)),
                // An unresolved delegate invocation can re-enter the capturing method.
                _ => unknownIsRecursive && operation.ConstantValue is not { HasValue: true, Value: null }
            };
        }

        private bool CanInvokeSources(ISymbol symbol, bool unknownIsRecursive)
        {
            var sources = symbol is ILocalSymbol local ? GetLocalSources(local) : GetDelegateSources(symbol);
            bool found = false;
            foreach (var source in sources)
            {
                found = true;
                if (CanInvokeExpression(source, unknownIsRecursive))
                    return true;
            }
            return !found && unknownIsRecursive && (symbol is not ILocalSymbol iteration || !IsLocalCollectionIteration(iteration));
        }

        private bool IsLocalCollectionIteration(ILocalSymbol local)
        {
            // Preserve iteration over a locally created list. Its Add callbacks are already
            // checked at their call sites; do not treat the iteration variable as an unknown pointer.
            foreach (var reference in local.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax() is not ForEachStatementSyntax loop)
                    continue;
                var model = compilation.GetSemanticModel(loop.SyntaxTree);
                if (model.GetSymbolInfo(loop.Expression).Symbol is not ILocalSymbol collection ||
                    collection.Type.Name != "List" || collection.Type.ContainingNamespace.ToDisplayString() != "Neo.SmartContract.Framework" ||
                    !SymbolEqualityComparer.Default.Equals(collection.ContainingSymbol, local.ContainingSymbol))
                    continue;
                var values = GetLocalSources(collection).ToArray();
                if (values.Length != 1 || values[0] is not ObjectCreationExpressionSyntax
                    { ArgumentList.Arguments.Count: 0, Initializer: null })
                    continue;
                foreach (var declaration in collection.ContainingSymbol.DeclaringSyntaxReferences)
                {
                    var syntax = declaration.GetSyntax();
                    var methodModel = compilation.GetSemanticModel(syntax.SyntaxTree);
                    foreach (var use in syntax.DescendantNodes().OfType<IdentifierNameSyntax>())
                    {
                        if (!SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(use).Symbol, collection))
                            continue;
                        if (use.Parent is ForEachStatementSyntax each && each.Expression == use)
                            continue;
                        if (use.Parent is MemberAccessExpressionSyntax member && member.Expression == use &&
                            member.Name.Identifier.ValueText == "Add" && member.Parent is InvocationExpressionSyntax invocation &&
                            invocation.Expression == member)
                            continue;
                        return false;
                    }
                }
                return true;
            }
            return false;
        }

        private IEnumerable<ExpressionSyntax> GetLocalSources(ILocalSymbol local)
        {
            foreach (var reference in local.DeclaringSyntaxReferences)
                if (reference.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value })
                    yield return value;
            foreach (var reference in local.ContainingSymbol.DeclaringSyntaxReferences)
            {
                var syntax = reference.GetSyntax();
                var model = compilation.GetSemanticModel(syntax.SyntaxTree);
                foreach (var assignment in syntax.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                    if (SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(assignment.Left).Symbol, local))
                        yield return assignment.Right;
            }
        }

        private IEnumerable<ExpressionSyntax> GetDelegateSources(ISymbol symbol)
        {
            // Lazily index non-local definitions since they may occur in another syntax tree.
            _delegateSources ??= BuildDelegateSources();
            return _delegateSources.TryGetValue(NormalizeSourceSymbol(symbol), out var sources) ? sources : [];
        }

        private static ISymbol NormalizeSourceSymbol(ISymbol symbol)
            => (symbol is IMethodSymbol { AssociatedSymbol: { } associated } ? associated : symbol).OriginalDefinition;

        private Dictionary<ISymbol, List<ExpressionSyntax>> BuildDelegateSources()
        {
            var sources = new Dictionary<ISymbol, List<ExpressionSyntax>>(SymbolEqualityComparer.Default);
            void Add(ISymbol? symbol, ExpressionSyntax value)
            {
                ITypeSymbol? type = symbol switch
                {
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
                            Add(model.GetSymbolInfo(assignment.Left).Symbol, assignment.Right);
                            break;
                        case ArgumentSyntax argument when model.GetOperation(argument) is IArgumentOperation { Parameter: { } parameter }:
                            Add(parameter, argument.Expression);
                            break;
                        case ReturnStatementSyntax { Expression: { } value }:
                            Add(model.GetEnclosingSymbol(node.SpanStart), value);
                            break;
                        case ArrowExpressionClauseSyntax arrow when arrow.Parent is MethodDeclarationSyntax or
                            LocalFunctionStatementSyntax or PropertyDeclarationSyntax or AccessorDeclarationSyntax:
                            Add(model.GetDeclaredSymbol(arrow.Parent), arrow.Expression);
                            break;
                    }
                }
            }
            return sources;
        }
    }

    private static IEnumerable<IMethodSymbol> GetDispatchTargets(Compilation compilation, IMethodSymbol callee)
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
