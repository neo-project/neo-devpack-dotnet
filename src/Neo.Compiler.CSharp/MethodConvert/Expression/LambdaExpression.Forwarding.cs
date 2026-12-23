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
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private enum CallbackFlow
    {
        None,
        Returned,
        Escaped
    }

    private readonly struct FlowVisitKey : IEquatable<FlowVisitKey>
    {
        public ISymbol Symbol { get; }
        public bool IsClosure { get; }

        public FlowVisitKey(ISymbol symbol, bool isClosure)
        {
            Symbol = symbol;
            IsClosure = isClosure;
        }

        public bool Equals(FlowVisitKey other) =>
            IsClosure == other.IsClosure && SymbolEqualityComparer.Default.Equals(Symbol, other.Symbol);

        public override int GetHashCode() =>
            HashCode.Combine(SymbolEqualityComparer.Default.GetHashCode(Symbol), IsClosure);
    }

    // A helper that returns its callback passes the lifetime decision to the caller;
    // a helper that stores it outside its local frame escapes it immediately.
    private static SyntaxNode FollowForwardedCapture(SemanticModel model, LambdaExpressionSyntax expression) =>
        FollowForwardedCapture(model, expression, out _);

    private static SyntaxNode FollowForwardedCapture(SemanticModel model, LambdaExpressionSyntax expression, out bool consumed)
    {
        consumed = false;
        SyntaxNode value = expression;
        while (true)
        {
            while (true)
            {
                if (value.Parent is ParenthesizedExpressionSyntax ||
                    value.Parent is PostfixUnaryExpressionSyntax postfix &&
                    postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
                {
                    value = value.Parent;
                    continue;
                }
                if (value.Parent is CastExpressionSyntax cast)
                {
                    if (model.GetOperation(cast) is IConversionOperation { Conversion: { IsUserDefined: true, MethodSymbol: var castMethod } } &&
                        IsConsumedByUserDefinedConversion(model.Compilation, expression, castMethod, new HashSet<FlowVisitKey>()))
                    {
                        consumed = true;
                        return cast;
                    }
                    value = cast;
                    continue;
                }
                break;
            }

            var path = new HashSet<FlowVisitKey>();
            if (value is ExpressionSyntax expr &&
                model.GetConversion(expr) is { IsUserDefined: true, MethodSymbol: var implMethod } &&
                IsConsumedByUserDefinedConversion(model.Compilation, expression, implMethod, path))
            {
                consumed = true;
                return value;
            }

            if (GetArgumentOperation(model, value) is { Parameter: { } parameter } argumentOperation)
            {
                CallbackFlow flow = argumentOperation.Parent switch
                {
                    IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke } delInvoke =>
                        AnalyzeIndirectDelegateCall(model.Compilation, delInvoke.Instance, parameter.Ordinal, path),
                    IPropertyReferenceOperation propRef =>
                        AnalyzeIndexerArgumentFlow(model.Compilation, propRef, parameter.Ordinal, path),
                    _ => AnalyzeCallbackFlow(model.Compilation, parameter, path)
                };

                if (flow == CallbackFlow.None)
                    return value;
                if (flow == CallbackFlow.Escaped)
                    throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                        "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");

                value = UnwrapConditionalAccess(argumentOperation.Parent!.Syntax);
                continue;
            }

            if (GetReceiverInvocationOperation(model, value) is { } receiverCall &&
                SymbolEqualityComparer.Default.Equals(receiverCall.TargetMethod.ContainingAssembly, model.Compilation.Assembly))
            {
                CallbackFlow flow = AnalyzeReceiverCallbackFlow(model.Compilation, receiverCall.TargetMethod, path);
                if (flow == CallbackFlow.None)
                    return value;
                if (flow == CallbackFlow.Escaped)
                    throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                        "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");

                value = UnwrapConditionalAccess(receiverCall.Syntax);
                continue;
            }

            return value;
        }

        static SyntaxNode UnwrapConditionalAccess(SyntaxNode node) =>
            node.Parent is ConditionalAccessExpressionSyntax cond && cond.WhenNotNull == node ? cond : node;
    }

    private static bool IsConsumedByUserDefinedConversion(
        Compilation compilation,
        LambdaExpressionSyntax expression,
        IMethodSymbol? method,
        HashSet<FlowVisitKey> path)
    {
        if (method is not { Parameters.Length: > 0 } opMethod)
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");
        if (!SymbolEqualityComparer.Default.Equals(opMethod.ContainingAssembly, compilation.Assembly))
            return false;
        CallbackFlow convFlow = AnalyzeCallbackFlow(compilation, opMethod.Parameters[0], path);
        if (convFlow == CallbackFlow.Escaped)
            throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");
        return convFlow == CallbackFlow.None;
    }

    private static CallbackFlow AnalyzeIndexerArgumentFlow(
        Compilation compilation,
        IPropertyReferenceOperation propRef,
        int parameterOrdinal,
        HashSet<FlowVisitKey> path)
    {
        if (!SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingAssembly, compilation.Assembly))
            return CallbackFlow.None;

        IOperation site = propRef;
        while (site.Parent is IConversionOperation { IsImplicit: true } conv)
            site = conv;
        bool isSimpleWrite = site.Parent is ISimpleAssignmentOperation simple && ReferenceEquals(simple.Target, site);
        bool isWrite = isSimpleWrite ||
            site.Parent is ICompoundAssignmentOperation compound && ReferenceEquals(compound.Target, site) ||
            site.Parent is ICoalesceAssignmentOperation coalesce && ReferenceEquals(coalesce.Target, site) ||
            site.Parent is IIncrementOrDecrementOperation inc && ReferenceEquals(inc.Target, site);
        bool isRead = !isSimpleWrite;

        var result = CallbackFlow.None;
        if (isRead && propRef.Property.GetMethod is { } getter && (uint)parameterOrdinal < (uint)getter.Parameters.Length)
        {
            var flow = AnalyzeCallbackFlow(compilation, getter.Parameters[parameterOrdinal], path);
            if (flow == CallbackFlow.Escaped)
                return CallbackFlow.Escaped;
            if (flow == CallbackFlow.Returned)
                result = CallbackFlow.Returned;
        }
        if (isWrite && propRef.Property.SetMethod is { } setter && (uint)parameterOrdinal < (uint)setter.Parameters.Length &&
            AnalyzeCallbackFlow(compilation, setter.Parameters[parameterOrdinal], path) != CallbackFlow.None)
        {
            return CallbackFlow.Escaped;
        }
        return result;
    }

    private static IArgumentOperation? GetArgumentOperation(SemanticModel model, SyntaxNode value)
    {
        if (value.Parent is ArgumentSyntax argument && model.GetOperation(argument) is IArgumentOperation direct)
            return direct;
        for (IOperation? op = model.GetOperation(value); op is not null; op = op.Parent)
        {
            if (op is IArgumentOperation argOp &&
                (value.Parent is ArgumentSyntax arg && argOp.Syntax.Span.Contains(arg.Span) ||
                 argOp.Syntax == value))
                return argOp;
            if (!op.IsImplicit && op.Syntax != value && op.Syntax != value.Parent)
                break;
        }
        return null;
    }

    private static IInvocationOperation? GetReceiverInvocationOperation(SemanticModel model, SyntaxNode value)
    {
        IOperation? op = model.GetOperation(value);
        while (op?.Parent is IConversionOperation { IsImplicit: true } conv)
            op = conv;
        return op?.Parent is IInvocationOperation inv && ReferenceEquals(inv.Instance, op)
            ? inv
            : null;
    }

    private static CallbackFlow AnalyzeIndirectDelegateCall(
        Compilation compilation,
        IOperation? delegateInstance,
        int parameterOrdinal,
        HashSet<FlowVisitKey> path,
        bool isClosure = false,
        Dictionary<CaptureId, List<IOperation>>? captures = null)
    {
        if (!TryResolveDelegateOperations(compilation, delegateInstance, new HashSet<ISymbol>(SymbolEqualityComparer.Default), out var targets, captures))
            return CallbackFlow.Escaped;

        var result = CallbackFlow.None;
        foreach (IOperation target in targets)
        {
            CallbackFlow flow;
            if (target is IMethodReferenceOperation methodRef && (uint)parameterOrdinal < (uint)methodRef.Method.Parameters.Length)
                flow = AnalyzeCallbackFlow(compilation, methodRef.Method.Parameters[parameterOrdinal], path, isClosure);
            else if (TryGetAnonymousTarget(target) is var (anonSyntax, anonSymbol) && (uint)parameterOrdinal < (uint)anonSymbol.Parameters.Length)
                flow = AnalyzeAnonymousCallbackFlow(compilation, anonSyntax, anonSymbol, anonSymbol.Parameters[parameterOrdinal], path, isClosure);
            else
                return CallbackFlow.Escaped;

            if (flow == CallbackFlow.Escaped)
                return CallbackFlow.Escaped;
            if (flow == CallbackFlow.Returned)
                result = CallbackFlow.Returned;
        }

        return result;
    }

    private static (SyntaxNode Syntax, IMethodSymbol Symbol)? TryGetAnonymousTarget(IOperation? operation) => operation switch
    {
        IAnonymousFunctionOperation anon => (anon.Syntax, anon.Symbol),
        IFlowAnonymousFunctionOperation flowAnon => (flowAnon.Syntax, flowAnon.Symbol),
        _ => null,
    };

    private static bool TryResolveDelegateOperations(
        Compilation compilation,
        IOperation? operation,
        HashSet<ISymbol> visitedLocals,
        out List<IOperation> targets,
        Dictionary<CaptureId, List<IOperation>>? captures = null)
    {
        targets = new List<IOperation>();
        var visitedCaptures = new HashSet<CaptureId>();
        return CollectTargets(operation, targets);

        bool CollectTargets(IOperation? current, List<IOperation> sink)
        {
            while (true)
            {
                if (current is IConversionOperation { Conversion.IsUserDefined: false } conv)
                    current = conv.Operand;
                else if (current is IDelegateCreationOperation del)
                    current = del.Target;
                else
                    break;
            }

            switch (current)
            {
                case ILiteralOperation { ConstantValue: { HasValue: true, Value: null } } or IDefaultValueOperation:
                    return true;
                case IAnonymousFunctionOperation or IFlowAnonymousFunctionOperation or IMethodReferenceOperation:
                    sink.Add(current);
                    return true;
                case IConditionalOperation cond:
                    return CollectTargets(cond.WhenTrue, sink) && CollectTargets(cond.WhenFalse, sink);
                case ICoalesceOperation coalesce:
                    return CollectTargets(coalesce.Value, sink) && CollectTargets(coalesce.WhenNull, sink);
                case IConditionalAccessInstanceOperation condInst:
                    return TryGetConditionalAccessReceiver(condInst) is { } receiver && CollectTargets(receiver, sink);
                case IFlowCaptureReferenceOperation capRef:
                    if (captures is null || !captures.TryGetValue(capRef.Id, out var capOps) || capOps.Count == 0)
                        return false;
                    if (!visitedCaptures.Add(capRef.Id))
                        return true;
                    return capOps.All(op => CollectTargets(op, sink));
                case ILocalReferenceOperation { Local: { IsRef: false } local }:
                    return CollectLocalTargets(local, sink);
                default:
                    return false;
            }
        }

        static IOperation? TryGetConditionalAccessReceiver(IConditionalAccessInstanceOperation condInst)
        {
            for (IOperation? child = condInst, parent = condInst.Parent; parent is not null; child = parent, parent = parent.Parent)
            {
                if (parent is IConditionalAccessOperation condAccess && ReferenceEquals(condAccess.WhenNotNull, child))
                    return condAccess.Operation;
            }
            return null;
        }

        bool CollectLocalTargets(ILocalSymbol local, List<IOperation> sink)
        {
            if (!visitedLocals.Add(local))
                return true;
            if (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } declSyntax ||
                declSyntax is not (VariableDeclaratorSyntax or SingleVariableDesignationSyntax))
                return false;

            SemanticModel declModel = compilation.GetSemanticModel(declSyntax.SyntaxTree);
            IOperation? startOp = declModel.GetOperation(declSyntax);
            for (SyntaxNode? cur = declSyntax.Parent; startOp is null && cur is not null; cur = cur.Parent)
                startOp = declModel.GetOperation(cur);
            if (startOp is null)
                return false;

            IOperation rootOp = startOp;
            while (rootOp.Parent is not null)
                rootOp = rootOp.Parent;

            bool foundAssignment = false;
            foreach (IOperation desc in rootOp.DescendantsAndSelf())
            {
                if (desc is IVariableDeclaratorOperation decl &&
                    SymbolEqualityComparer.Default.Equals(decl.Symbol, local) &&
                    decl.Initializer?.Value is { } initVal)
                {
                    foundAssignment = true;
                    if (!CollectTargets(initVal, sink))
                        return false;
                }
                else if (desc is IPatternOperation patOp &&
                    SymbolEqualityComparer.Default.Equals(
                        patOp switch
                        {
                            IDeclarationPatternOperation d => d.DeclaredSymbol,
                            IRecursivePatternOperation r => r.DeclaredSymbol,
                            _ => null
                        },
                        local))
                {
                    if (!TryCollectPatternInput(patOp, sink))
                        return false;
                    foundAssignment = true;
                }
                else if (desc is ILocalReferenceOperation refOp &&
                    SymbolEqualityComparer.Default.Equals(refOp.Local, local))
                {
                    IOperation site = refOp.Parent is IDeclarationExpressionOperation declExpr ? declExpr : refOp;
                    while (site.Parent is IConversionOperation { IsImplicit: true } conv)
                        site = conv;
                    if (site.Parent is ISimpleAssignmentOperation assign && ReferenceEquals(assign.Target, site))
                    {
                        if (assign.IsRef || !CollectTargets(assign.Value, sink))
                            return false;
                        foundAssignment = true;
                    }
                    else if (site.Parent is ICoalesceAssignmentOperation coalesceAssign && ReferenceEquals(coalesceAssign.Target, site))
                    {
                        foundAssignment = true;
                        if (!CollectTargets(coalesceAssign.Value, sink))
                            return false;
                    }
                    else if (TryGetEnclosingDeconstruction(site, out var deconstruct, out var tuplePath))
                    {
                        foundAssignment = true;
                        if (!CollectDeconstructedValue(deconstruct.Value, tuplePath, 0, sink))
                            return false;
                    }
                    else if (IsDirectLocalMutationOrAlias(site))
                    {
                        return false;
                    }
                }
            }
            return foundAssignment;
        }

        bool TryCollectPatternInput(IPatternOperation pattern, List<IOperation> sink)
        {
            IOperation? cur = pattern;
            while (cur.Parent is IBinaryPatternOperation or INegatedPatternOperation)
                cur = cur.Parent;
            return cur.Parent switch
            {
                IIsPatternOperation isPat => CollectTargets(isPat.Value, sink),
                ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation swExpr } => CollectTargets(swExpr.Value, sink),
                IPatternCaseClauseOperation { Parent: ISwitchCaseOperation { Parent: ISwitchOperation swStmt } } => CollectTargets(swStmt.Value, sink),
                _ => false
            };
        }

        static bool IsDirectLocalMutationOrAlias(IOperation site) =>
            site is IDeclarationExpressionOperation ||
            site.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol.IsRef: true } } ||
            site.Parent is ISimpleAssignmentOperation { IsRef: true } refAssign && ReferenceEquals(refAssign.Value, site) ||
            site.Parent is ICompoundAssignmentOperation compound && ReferenceEquals(compound.Target, site) ||
            site.Parent is IArgumentOperation { Parameter.RefKind: not (RefKind.None or RefKind.In) } arg && ReferenceEquals(arg.Value, site) ||
            site.Parent is IConditionalOperation { IsRef: true };

        bool CollectDeconstructedValue(IOperation? rhs, List<int> tuplePath, int depth, List<IOperation> sink)
        {
            while (rhs is IConversionOperation { Conversion.IsUserDefined: false } conv)
                rhs = conv.Operand;
            if (depth == tuplePath.Count)
                return CollectTargets(rhs, sink);
            if (rhs is ITupleOperation tuple && tuplePath[depth] < tuple.Elements.Length)
                return CollectDeconstructedValue(tuple.Elements[tuplePath[depth]], tuplePath, depth + 1, sink);
            if (rhs is IConditionalOperation cond)
                return CollectDeconstructedValue(cond.WhenTrue, tuplePath, depth, sink) &&
                    CollectDeconstructedValue(cond.WhenFalse, tuplePath, depth, sink);
            return false;
        }

        static bool TryGetEnclosingDeconstruction(
            IOperation site,
            out IDeconstructionAssignmentOperation deconstruct,
            out List<int> tuplePath)
        {
            tuplePath = new List<int>();
            IOperation cur = site;
            while (cur.Parent is ITupleOperation tuple)
            {
                tuplePath.Add(tuple.Elements.IndexOf(cur));
                cur = tuple;
            }
            tuplePath.Reverse();
            if (tuplePath.Count > 0 && cur.Parent is IDeconstructionAssignmentOperation d && ReferenceEquals(d.Target, cur))
            {
                deconstruct = d;
                return true;
            }
            deconstruct = null!;
            return false;
        }
    }

    private static CallbackFlow AnalyzeAnonymousCallbackFlow(
        Compilation compilation,
        SyntaxNode syntax,
        IMethodSymbol symbol,
        IParameterSymbol parameter,
        HashSet<FlowVisitKey> path,
        bool isClosure = false)
    {
        var key = new FlowVisitKey(parameter.OriginalDefinition, isClosure);
        if (!path.Add(key))
            return CallbackFlow.None;
        try
        {
            SemanticModel model = compilation.GetSemanticModel(syntax.SyntaxTree);
            ControlFlowGraph? graph = TryCreateControlFlowGraph(model, syntax, symbol);
            return graph is null
                ? CallbackFlow.Escaped
                : RunCallbackFlowGraph(compilation, symbol, parameter.OriginalDefinition, taintThis: false, isClosure, graph, path);
        }
        finally
        {
            path.Remove(key);
        }
    }

    private static ControlFlowGraph? TryCreateControlFlowGraph(SemanticModel model, SyntaxNode syntax, IMethodSymbol symbol)
    {
        if (syntax is ArrowExpressionClauseSyntax arrowClause &&
            symbol.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction))
            return ControlFlowGraph.Create(arrowClause, model);

        if (model.GetOperation(syntax) is not { } operation)
            return null;

        IOperation root = operation;
        while (root.Parent is not null)
            root = root.Parent;

        ControlFlowGraph? rootGraph = root switch
        {
            IMethodBodyOperation body => ControlFlowGraph.Create(body),
            IConstructorBodyOperation ctorBody => ControlFlowGraph.Create(ctorBody),
            IFieldInitializerOperation fieldInit => ControlFlowGraph.Create(fieldInit),
            IPropertyInitializerOperation propInit => ControlFlowGraph.Create(propInit),
            _ => null,
        };
        return rootGraph is null ||
               ReferenceEquals(root, operation) ||
               symbol.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction)
            ? rootGraph
            : FindNestedControlFlowGraph(rootGraph, symbol);
    }

    private static ControlFlowGraph? FindNestedControlFlowGraph(ControlFlowGraph graph, IMethodSymbol target)
    {
        foreach (IMethodSymbol localFn in graph.LocalFunctions)
        {
            ControlFlowGraph localGraph = graph.GetLocalFunctionControlFlowGraph(localFn);
            if (SymbolEqualityComparer.Default.Equals(localFn, target) ||
                SymbolEqualityComparer.Default.Equals(localFn.OriginalDefinition, target.OriginalDefinition))
                return localGraph;
            if (FindNestedControlFlowGraph(localGraph, target) is { } nestedInLocal)
                return nestedInLocal;
        }

        foreach (BasicBlock block in graph.Blocks)
        {
            foreach (IOperation op in block.Operations)
                if (FindAnonymousInOperation(graph, op, target) is { } found)
                    return found;
            if (block.BranchValue is not null && FindAnonymousInOperation(graph, block.BranchValue, target) is { } branchFound)
                return branchFound;
        }

        return null;

        static ControlFlowGraph? FindAnonymousInOperation(ControlFlowGraph enclosing, IOperation rootOp, IMethodSymbol target)
        {
            foreach (IOperation desc in rootOp.DescendantsAndSelf())
            {
                if (desc is IFlowAnonymousFunctionOperation flowAnon)
                {
                    ControlFlowGraph anonGraph = enclosing.GetAnonymousFunctionControlFlowGraph(flowAnon);
                    if (SymbolEqualityComparer.Default.Equals(flowAnon.Symbol, target))
                        return anonGraph;
                    if (FindNestedControlFlowGraph(anonGraph, target) is { } nested)
                        return nested;
                }
            }
            return null;
        }
    }

    private static CallbackFlow AnalyzeCallbackFlow(
        Compilation compilation,
        IParameterSymbol parameter,
        HashSet<FlowVisitKey> path,
        bool isClosure = false)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol method ||
            !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
            return CallbackFlow.None;

        var result = CallbackFlow.None;
        foreach (var candidate in GetDispatchTargets(compilation, method))
        {
            if ((uint)parameter.Ordinal >= (uint)candidate.Parameters.Length)
                continue;
            var flow = AnalyzeMethodCallbackFlow(compilation, candidate, candidate.Parameters[parameter.Ordinal], path, isClosure);
            if (flow == CallbackFlow.Escaped)
                return CallbackFlow.Escaped;
            if (flow == CallbackFlow.Returned)
                result = CallbackFlow.Returned;
        }

        return result;
    }

    private static CallbackFlow AnalyzeReceiverCallbackFlow(
        Compilation compilation,
        IMethodSymbol method,
        HashSet<FlowVisitKey> path,
        bool isClosure = false)
    {
        if (method.IsStatic || !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
            return CallbackFlow.None;

        var result = CallbackFlow.None;
        foreach (var candidate in GetDispatchTargets(compilation, method))
        {
            if (candidate.IsAbstract)
                continue;
            var flow = AnalyzeMethodReceiverFlow(compilation, candidate, path, isClosure);
            if (flow == CallbackFlow.Escaped)
                return CallbackFlow.Escaped;
            if (flow == CallbackFlow.Returned)
                result = CallbackFlow.Returned;
        }

        return result;
    }

    private static bool IsAutoPropertyAccessor(IMethodSymbol accessor) =>
        accessor.IsImplicitlyDeclared ||
        !accessor.IsAbstract && !accessor.IsExtern && accessor.DeclaringSyntaxReferences.Length > 0 &&
        accessor.DeclaringSyntaxReferences.All(r => r.GetSyntax() is AccessorDeclarationSyntax { Body: null, ExpressionBody: null });

    private static CallbackFlow AnalyzeSetterValueFlow(
        Compilation compilation,
        IMethodSymbol setter,
        HashSet<FlowVisitKey> path,
        bool isClosure = false)
    {
        if (!SymbolEqualityComparer.Default.Equals(setter.ContainingAssembly, compilation.Assembly))
            return CallbackFlow.Returned;

        var result = CallbackFlow.None;
        foreach (var candidate in GetDispatchTargets(compilation, setter))
        {
            if (candidate.IsAbstract)
                continue;
            CallbackFlow flow = IsAutoPropertyAccessor(candidate)
                ? CallbackFlow.Returned
                : candidate.Parameters.Length > 0
                    ? AnalyzeMethodCallbackFlow(compilation, candidate, candidate.Parameters[^1], path, isClosure)
                    : CallbackFlow.Escaped;

            if (flow == CallbackFlow.Escaped)
                return CallbackFlow.Escaped;
            if (flow == CallbackFlow.Returned)
                result = CallbackFlow.Returned;
        }

        return result;
    }

    private static List<IMethodSymbol> GetDispatchTargets(Compilation compilation, IMethodSymbol method)
    {
        var original = method.OriginalDefinition;
        var targets = new List<IMethodSymbol> { original };
        bool isInterface = original.ContainingType?.TypeKind == TypeKind.Interface;
        if (!isInterface && !(original.IsVirtual || original.IsAbstract || original.IsOverride))
            return targets;

        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default) { original };
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var decl in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(decl) is not INamedTypeSymbol type)
                    continue;

                if (isInterface)
                {
                    foreach (var iface in type.AllInterfaces)
                    {
                        if (!SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, original.ContainingType!.OriginalDefinition))
                            continue;
                        var ifaceMember = SymbolEqualityComparer.Default.Equals(iface, original.ContainingType)
                            ? original
                            : iface.GetMembers(original.Name).OfType<IMethodSymbol>()
                                .FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, original));
                        if (ifaceMember is not null &&
                            type.FindImplementationForInterfaceMember(ifaceMember) is IMethodSymbol impl &&
                            seen.Add(impl.OriginalDefinition))
                            targets.Add(impl.OriginalDefinition);
                    }
                    continue;
                }

                foreach (var candidate in type.GetMembers(original.Name).OfType<IMethodSymbol>())
                {
                    for (var overridden = candidate.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
                    {
                        if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, original))
                        {
                            if (seen.Add(candidate.OriginalDefinition))
                                targets.Add(candidate.OriginalDefinition);
                            break;
                        }
                    }
                }
            }
        }
        return targets;
    }

    private static CallbackFlow AnalyzeMethodCallbackFlow(
        Compilation compilation,
        IMethodSymbol method,
        IParameterSymbol parameter,
        HashSet<FlowVisitKey> path,
        bool isClosure = false)
    {
        parameter = parameter.OriginalDefinition;
        var key = new FlowVisitKey(parameter, isClosure);
        if (!path.Add(key))
            return CallbackFlow.None;
        try
        {
            var result = CallbackFlow.None;
            bool handledSyntax = false;
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                SyntaxNode syntax = reference.GetSyntax();
                if (syntax is TypeDeclarationSyntax && method.MethodKind == MethodKind.Constructor)
                    continue;
                var model = compilation.GetSemanticModel(syntax.SyntaxTree);
                if (TryCreateControlFlowGraph(model, syntax, method) is { } graph)
                {
                    handledSyntax = true;
                    var flow = RunCallbackFlowGraph(compilation, method, parameter, taintThis: false, isClosure, graph, path);
                    if (flow == CallbackFlow.Escaped)
                        return CallbackFlow.Escaped;
                    if (flow == CallbackFlow.Returned)
                        result = CallbackFlow.Returned;
                }
            }
            if (!handledSyntax && method.MethodKind == MethodKind.Constructor &&
                method.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is TypeDeclarationSyntax))
            {
                return AnalyzePrimaryConstructorFlow(compilation, method, parameter, isClosure, path);
            }
            return result;
        }
        finally
        {
            path.Remove(key);
        }
    }

    private static CallbackFlow AnalyzePrimaryConstructorFlow(
        Compilation compilation,
        IMethodSymbol ctor,
        IParameterSymbol parameter,
        bool isClosure,
        HashSet<FlowVisitKey> path)
    {
        var result = CallbackFlow.None;
        INamedTypeSymbol type = ctor.ContainingType;

        if (type.IsRecord &&
            type.GetMembers(parameter.Name).OfType<IPropertySymbol>().Any(prop =>
                !prop.IsStatic && CanHoldCallback(prop.Type) &&
                (prop.IsImplicitlyDeclared || prop.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ParameterSyntax))))
        {
            result = CallbackFlow.Returned;
        }

        foreach (var typeRef in type.DeclaringSyntaxReferences)
        {
            if (typeRef.GetSyntax() is not TypeDeclarationSyntax typeDecl)
                continue;
            SemanticModel model = compilation.GetSemanticModel(typeDecl.SyntaxTree);

            if (typeDecl.BaseList is not null)
            {
                foreach (var primaryBase in typeDecl.BaseList.Types.OfType<PrimaryConstructorBaseTypeSyntax>())
                {
                    var baseFlow = AnalyzePrimaryBaseInitializer(compilation, model, ctor, parameter, isClosure, primaryBase, path);
                    if (baseFlow == CallbackFlow.Escaped)
                        return CallbackFlow.Escaped;
                    if (baseFlow == CallbackFlow.Returned)
                        result = CallbackFlow.Returned;
                }
            }

            foreach (var member in typeDecl.Members)
            {
                if (member is BaseTypeDeclarationSyntax)
                    continue;
                if (member is FieldDeclarationSyntax fieldDecl)
                {
                    bool isStatic = fieldDecl.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword));
                    foreach (var variable in fieldDecl.Declaration.Variables)
                    {
                        if (variable.Initializer is null)
                            continue;
                        ITypeSymbol? fieldType = (model.GetDeclaredSymbol(variable) as IFieldSymbol)?.Type;
                        var initFlow = AnalyzeMemberInitializer(compilation, model, ctor, parameter, isClosure, variable.Initializer, fieldType, isStatic, path);
                        if (initFlow == CallbackFlow.Escaped)
                            return CallbackFlow.Escaped;
                        if (initFlow == CallbackFlow.Returned)
                            result = CallbackFlow.Returned;
                    }
                }
                else if (member is PropertyDeclarationSyntax propDecl)
                {
                    IPropertySymbol? propSym = model.GetDeclaredSymbol(propDecl);
                    if (propDecl.Initializer is { } init)
                    {
                        var initFlow = AnalyzeMemberInitializer(compilation, model, ctor, parameter, isClosure, init, propSym?.Type, propSym?.IsStatic == true, path);
                        if (initFlow == CallbackFlow.Escaped)
                            return CallbackFlow.Escaped;
                        if (initFlow == CallbackFlow.Returned)
                            result = CallbackFlow.Returned;
                    }
                    if (CanHoldCallback(parameter.Type) && ReferencesParameterInMemberBody(model, propDecl, propDecl.Initializer, parameter))
                        result = CallbackFlow.Returned;
                }
                else if (CanHoldCallback(parameter.Type) && ReferencesParameterInMemberBody(model, member, ignoredInitializer: null, parameter))
                {
                    result = CallbackFlow.Returned;
                }
            }
        }

        return result;
    }

    private static CallbackFlow AnalyzePrimaryBaseInitializer(
        Compilation compilation,
        SemanticModel model,
        IMethodSymbol ctor,
        IParameterSymbol parameter,
        bool isClosure,
        PrimaryConstructorBaseTypeSyntax primaryBase,
        HashSet<FlowVisitKey> path)
    {
        var runner = new CallbackFlowRunner(compilation, ctor, taintThis: false, graph: null, path);
        var state = runner.CreateEntryState(parameter, isClosure);
        IMethodSymbol? baseCtor = model.GetSymbolInfo(primaryBase).Symbol as IMethodSymbol;
        var args = primaryBase.ArgumentList.Arguments;
        var argVals = new (IParameterSymbol? Param, bool Tainted, bool Closure)[args.Count];
        for (int i = 0; i < args.Count; i++)
        {
            var val = runner.EvalExpression(model.GetOperation(args[i].Expression), state);
            if (runner.Escaped)
                return CallbackFlow.Escaped;
            IParameterSymbol? baseParam = args[i].NameColon is { Name.Identifier.ValueText: { } argName }
                ? baseCtor?.Parameters.FirstOrDefault(p => p.Name == argName)
                : baseCtor is not null && i < baseCtor.Parameters.Length
                    ? baseCtor.Parameters[i]
                    : baseCtor is { Parameters: [.., { IsParams: true } last] } ? last : null;
            argVals[i] = (baseParam, val.IsTainted(state), val.IsClosureTainted(state));
        }

        var result = runner.Returned ? CallbackFlow.Returned : CallbackFlow.None;
        foreach (var (baseParam, tainted, closure) in argVals)
        {
            if (baseParam is null || !tainted)
                continue;
            var flow = AnalyzeCallbackFlow(compilation, baseParam, path, closure);
            if (flow == CallbackFlow.Escaped)
                return CallbackFlow.Escaped;
            if (flow == CallbackFlow.Returned)
                result = CallbackFlow.Returned;
        }
        return result;
    }

    private static CallbackFlow AnalyzeMemberInitializer(
        Compilation compilation,
        SemanticModel model,
        IMethodSymbol ctor,
        IParameterSymbol parameter,
        bool isClosure,
        EqualsValueClauseSyntax initializer,
        ITypeSymbol? memberType,
        bool isStatic,
        HashSet<FlowVisitKey> path)
    {
        if (TryCreateControlFlowGraph(model, initializer, ctor) is not { } graph)
            return CallbackFlow.None;
        var flow = RunCallbackFlowGraph(compilation, ctor, parameter, taintThis: false, isClosure, graph, path);
        if (flow == CallbackFlow.Escaped)
            return CallbackFlow.Escaped;
        if (flow == CallbackFlow.Returned)
            return isStatic ? CallbackFlow.Escaped : CanHoldCallback(memberType) ? CallbackFlow.Returned : CallbackFlow.None;
        return CallbackFlow.None;
    }

    private static bool ReferencesParameterInMemberBody(
        SemanticModel model,
        SyntaxNode member,
        SyntaxNode? ignoredInitializer,
        IParameterSymbol parameter) =>
        member.DescendantNodes(n => n != ignoredInitializer && n is not BaseTypeDeclarationSyntax)
            .OfType<IdentifierNameSyntax>()
            .Any(id => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol?.OriginalDefinition, parameter));

    private static CallbackFlow AnalyzeMethodReceiverFlow(
        Compilation compilation,
        IMethodSymbol method,
        HashSet<FlowVisitKey> path,
        bool isClosure = false)
    {
        method = method.OriginalDefinition;
        var key = new FlowVisitKey(method, isClosure);
        if (!path.Add(key))
            return CallbackFlow.None;
        try
        {
            var result = CallbackFlow.None;
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                SyntaxNode syntax = reference.GetSyntax();
                var model = compilation.GetSemanticModel(syntax.SyntaxTree);
                if (TryCreateControlFlowGraph(model, syntax, method) is { } graph)
                {
                    var flow = RunCallbackFlowGraph(compilation, method, parameter: null, taintThis: true, isClosure, graph, path);
                    if (flow == CallbackFlow.Escaped)
                        return CallbackFlow.Escaped;
                    if (flow == CallbackFlow.Returned)
                        result = CallbackFlow.Returned;
                }
            }
            return result;
        }
        finally
        {
            path.Remove(key);
        }
    }

    private static bool IsContainedInMethod(ISymbol symbol, IMethodSymbol enclosingMethod)
    {
        for (ISymbol? current = symbol.ContainingSymbol; current is not null; current = current.ContainingSymbol)
        {
            if (SymbolEqualityComparer.Default.Equals(current, enclosingMethod) ||
                SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, enclosingMethod.OriginalDefinition))
                return true;
        }
        return false;
    }

    private static bool IsCollectionMutator(Compilation compilation, IMethodSymbol method) =>
        !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly) &&
        !method.IsStatic &&
        method.Name is "Add" or "Insert" or "SetValue";

    private static bool CanHoldCallback(ITypeSymbol? type, HashSet<ITypeSymbol>? visited = null)
    {
        if (type is null || type.TypeKind == TypeKind.Enum ||
            type.SpecialType is >= SpecialType.System_Void and <= SpecialType.System_UIntPtr)
            return false;
        if (type.TypeKind is TypeKind.Delegate or TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Dynamic ||
            type.SpecialType is SpecialType.System_Object or SpecialType.System_Delegate or SpecialType.System_MulticastDelegate or SpecialType.System_Array)
            return true;
        if (type is IArrayTypeSymbol arr)
            return CanHoldCallback(arr.ElementType, visited);
        if (type is not INamedTypeSymbol named || IsKnownValueLeaf(named))
            return false;
        visited ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!visited.Add(named))
            return false;
        if (named.IsAnonymousType)
            return named.GetMembers().OfType<IPropertySymbol>().Any(p => !p.IsStatic && CanHoldCallback(p.Type, visited));
        if (named.TypeArguments.Any(arg => CanHoldCallback(arg, visited)))
            return true;
        if (named.TypeKind == TypeKind.Class && !named.IsSealed && !named.IsStatic)
            return true;
        for (INamedTypeSymbol? cur = named; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
            if (cur.GetMembers().OfType<IFieldSymbol>().Any(f => !f.IsStatic && CanHoldCallback(f.Type, visited)))
                return true;
        return false;
    }

    private static bool CanHoldMutableOrigins(ITypeSymbol? type) =>
        type is not null && type.TypeKind != TypeKind.Delegate && CanHoldCallback(type);

    private static bool IsKnownValueLeaf(INamedTypeSymbol type)
    {
        if (type is { Name: "BigInteger", ContainingNamespace.Name: "Numerics" })
            return true;
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
            if (cur.Name == "ByteString" && cur.ContainingNamespace?.ToDisplayString() == "Neo.SmartContract.Framework")
                return true;
        return false;
    }
}
