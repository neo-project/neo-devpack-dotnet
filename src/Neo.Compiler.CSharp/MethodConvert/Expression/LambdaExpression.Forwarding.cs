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
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    // A helper that returns its callback or stores it outside a local slot passes
    // the lifetime decision to the caller. Validate the use of the call just like the lambda itself.
    private static SyntaxNode FollowForwardedCapture(SemanticModel model, LambdaExpressionSyntax expression)
    {
        SyntaxNode value = expression;
        while (true)
        {
            while (value.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
                value = value.Parent;

            var argumentOperation = GetArgumentOperation(model, value);
            if (argumentOperation?.Parameter is not { } parameter ||
                !ReturnsCallback(model.Compilation, parameter, new HashSet<IParameterSymbol>(SymbolEqualityComparer.Default)))
                return value;

            if (argumentOperation.Parent is IInvocationOperation or IObjectCreationOperation)
                value = argumentOperation.Parent.Syntax;
            else
                return value;
        }
    }

    private static IArgumentOperation? GetArgumentOperation(SemanticModel model, SyntaxNode value)
    {
        if (value.Parent is ArgumentSyntax argument &&
            model.GetOperation(argument) is IArgumentOperation direct)
            return direct;

        // Handle params arguments where the lambda is wrapped inside an implicit array creation.
        if (value.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax } &&
            model.GetOperation(value) is { } operation)
        {
            for (var current = operation.Parent; current is not null; current = current.Parent)
            {
                if (current is IArgumentOperation arg)
                    return arg;
                if (current is not (IDelegateCreationOperation or IConversionOperation or IArrayInitializerOperation or IArrayCreationOperation))
                    break;
            }
        }

        return null;
    }

    private static bool ReturnsCallback(Compilation compilation, IParameterSymbol parameter, HashSet<IParameterSymbol> path)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol method ||
            !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
            return false;

        foreach (var candidate in GetDispatchTargets(compilation, method))
        {
            if (parameter.Ordinal >= candidate.Parameters.Length)
                continue;
            var candidateParam = candidate.Parameters[parameter.Ordinal];
            if (MethodForwardsOrEscapesCallback(compilation, candidate, candidateParam, path))
                return true;
        }

        return false;
    }

    private static IEnumerable<IMethodSymbol> GetDispatchTargets(Compilation compilation, IMethodSymbol method)
    {
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var original = method.OriginalDefinition;
        if (seen.Add(original))
            yield return original;

        if (!(original.IsVirtual || original.IsAbstract || original.IsOverride ||
              original.ContainingType?.TypeKind == TypeKind.Interface))
            yield break;

        foreach (var type in EnumerateTypes(compilation.Assembly.GlobalNamespace))
        {
            if (original.ContainingType?.TypeKind == TypeKind.Interface)
            {
                if (type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, original.ContainingType)))
                {
                    foreach (var iface in type.AllInterfaces)
                    {
                        if (!SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, original.ContainingType))
                            continue;
                        var member = iface.GetMembers(original.Name)
                            .OfType<IMethodSymbol>()
                            .FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, original));
                        if (member is not null &&
                            type.FindImplementationForInterfaceMember(member) is IMethodSymbol impl &&
                            seen.Add(impl.OriginalDefinition))
                            yield return impl.OriginalDefinition;
                    }
                }
            }
            else
            {
                foreach (var candidate in type.GetMembers(original.Name).OfType<IMethodSymbol>())
                {
                    for (var overridden = candidate.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
                    {
                        if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, original))
                        {
                            if (seen.Add(candidate.OriginalDefinition))
                                yield return candidate.OriginalDefinition;
                            break;
                        }
                    }
                }
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateTypes(INamespaceSymbol ns)
    {
        foreach (var member in ns.GetMembers())
        {
            if (member is INamespaceSymbol childNamespace)
            {
                foreach (var nested in EnumerateTypes(childNamespace))
                    yield return nested;
            }
            else if (member is INamedTypeSymbol type)
            {
                yield return type;
                foreach (var nestedType in EnumerateNestedTypes(type))
                    yield return nestedType;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateNestedTypes(INamedTypeSymbol type)
    {
        foreach (var nested in type.GetTypeMembers())
        {
            yield return nested;
            foreach (var inner in EnumerateNestedTypes(nested))
                yield return inner;
        }
    }

    private static bool MethodForwardsOrEscapesCallback(Compilation compilation, IMethodSymbol method, IParameterSymbol parameter, HashSet<IParameterSymbol> path)
    {
        if (!SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
            return false;

        parameter = parameter.OriginalDefinition;
        if (!path.Add(parameter))
            return false;
        try
        {
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                SyntaxNode syntax = reference.GetSyntax();
                var model = compilation.GetSemanticModel(syntax.SyntaxTree);
                if (model.GetOperation(syntax) is IMethodBodyOperation body &&
                    ControlFlowGraph.Create(body) is { } graph && ForwardsCallback(graph))
                    return true;
                if (model.GetOperation(syntax) is IConstructorBodyOperation ctorBody &&
                    ControlFlowGraph.Create(ctorBody) is { } ctorGraph && ForwardsCallback(ctorGraph))
                    return true;
            }
            return false;
        }
        finally
        {
            path.Remove(parameter);
        }

        // Follow "may hold the callback" over the control flow graph. The
        // parameter starts tainted, an assignment replaces the taint of its
        // target, branches and loops merge the taint of every path that can
        // reach them, and a return of a tainted value forwards the callback.
        bool ForwardsCallback(ControlFlowGraph graph)
        {
            var states = new Dictionary<BasicBlock, TaintState>();
            var pending = new Queue<BasicBlock>();
            var queued = new HashSet<BasicBlock>();
            var captures = new Dictionary<CaptureId, IOperation>();
            foreach (var block in graph.Blocks)
                foreach (var operation in block.Operations)
                    Collect(operation);
            foreach (var block in graph.Blocks)
                states[block] = new TaintState();
            var entry = graph.Blocks[0];
            states[entry].Symbols.Add(parameter);
            pending.Enqueue(entry);
            queued.Add(entry);
            while (pending.Count > 0)
            {
                var block = pending.Dequeue();
                queued.Remove(block);
                var state = states[block].Clone();
                var thrown = new TaintState();
                var handlers = Handlers(block);
                foreach (var operation in block.Operations)
                {
                    if (handlers.Count > 0) thrown.MergeFrom(state);
                    if (Flow(operation, state)) return true;
                }
                if (block.BranchValue is not null)
                {
                    if (Flow(block.BranchValue, state)) return true;
                    if (block.FallThroughSuccessor?.Semantics == ControlFlowBranchSemantics.Return &&
                        Tainted(block.BranchValue, state))
                        return true;
                }
                if (handlers.Count > 0) thrown.MergeFrom(state);
                Propagate(block.FallThroughSuccessor, state);
                Propagate(block.ConditionalSuccessor, state);
                foreach (var handler in handlers)
                    Merge(handler, thrown);
            }
            return false;

            void Merge(BasicBlock target, TaintState incoming)
            {
                if (states[target].MergeFrom(incoming) && queued.Add(target))
                    pending.Enqueue(target);
            }

            // Remember what every capture stands for, the graph keeps them apart from their uses.
            void Collect(IOperation? operation)
            {
                if (operation is null) return;
                if (operation is IFlowCaptureOperation capture) captures[capture.Id] = capture.Value;
                foreach (var child in operation.ChildOperations) Collect(child);
            }

            void Propagate(ControlFlowBranch? branch, TaintState state)
            {
                if (branch?.Destination is not { } destination ||
                    branch.Semantics is not (ControlFlowBranchSemantics.Regular or ControlFlowBranchSemantics.None))
                    return;
                var outgoing = state.Clone();
                foreach (var region in branch.FinallyRegions)
                    Finish(region, outgoing);
                Merge(destination, outgoing);
            }

            // A finally block runs before the branch lands, but it may not run
            // to completion, so it can only add taint here.
            void Finish(ControlFlowRegion region, TaintState state)
            {
                for (var ordinal = region.FirstBlockOrdinal; ordinal <= region.LastBlockOrdinal; ordinal++)
                {
                    var block = graph.Blocks[ordinal];
                    if (!block.IsReachable) continue;
                    foreach (var operation in block.Operations)
                        Flow(operation, state, keep: true);
                }
            }

            // A block in a try region can jump to the handlers of the try from
            // any point, without an explicit branch in the graph.
            List<BasicBlock> Handlers(BasicBlock block)
            {
                var handlers = new List<BasicBlock>();
                for (var region = block.EnclosingRegion; region?.EnclosingRegion is { } parent; region = parent)
                {
                    if (region.Kind != ControlFlowRegionKind.Try ||
                        parent.Kind is not (ControlFlowRegionKind.TryAndCatch or ControlFlowRegionKind.TryAndFinally))
                        continue;
                    foreach (var sibling in parent.NestedRegions)
                        if (sibling != region && sibling.Kind is ControlFlowRegionKind.Catch or ControlFlowRegionKind.Filter or
                                ControlFlowRegionKind.FilterAndHandler or ControlFlowRegionKind.Finally)
                            handlers.Add(graph.Blocks[sibling.FirstBlockOrdinal]);
                }
                return handlers;
            }

            // Returns true when this operation returns a tainted value.
            bool Flow(IOperation? operation, TaintState state, bool keep = false)
            {
                switch (operation)
                {
                    case null:
                    case IAnonymousFunctionOperation or ILocalFunctionOperation or IFlowAnonymousFunctionOperation:
                        return false;
                    case ISimpleAssignmentOperation assignment:
                        if (Flow(assignment.Value, state, keep)) return true;
                        if (assignment.IsRef && assignment.Target is ILocalReferenceOperation alias)
                        {
                            // A ref assignment binds the alias to storage. Later writes through
                            // the alias update that storage, rather than the alias symbol.
                            BindRef(alias.Local, assignment.Value, keep, state);
                            return false;
                        }
                        if (Tainted(assignment.Value, state) && EscapesTarget(assignment.Target, state))
                            return true;
                        UpdateTarget(assignment.Target, Tainted(assignment.Value, state), keep || assignment.IsRef, state);
                        return false;
                    case IDeconstructionAssignmentOperation deconstruction:
                        if (Flow(deconstruction.Value, state, keep)) return true;
                        if (UpdateDeconstruction(deconstruction.Target, deconstruction.Value, keep, state))
                            return true;
                        return false;
                    case IFlowCaptureOperation capture:
                        if (Flow(capture.Value, state, keep)) return true;
                        if (Tainted(capture.Value, state)) state.Captures.Add(capture.Id);
                        if (ReferencedSymbol(capture.Value) is { } captured) state.Targets[capture.Id] = captured;
                        return false;
                    case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument:
                        if (Flow(argument.Value, state, keep)) return true;
                        // A ref keeps what it holds, an out is overwritten, and the callee can
                        // only store the callback when it can reach one.
                        UpdateTarget(argument.Value, StoresCallback(argument, state) ||
                            (argument.Parameter.RefKind == RefKind.Ref && Tainted(argument.Value, state)), keep, state);
                        return false;
                    default:
                        foreach (var child in operation.ChildOperations)
                            if (Flow(child, state, keep)) return true;
                        return false;
                }
            }

            void UpdateTarget(IOperation? target, bool tainted, bool keep, TaintState state)
            {
                switch (target)
                {
                    case ILocalReferenceOperation local:
                        foreach (var symbol in Storage(local.Local, state))
                            SetSymbol(symbol, tainted, keep, state);
                        break;
                    case IParameterReferenceOperation p:
                        SetSymbol(p.Parameter, tainted, keep, state);
                        break;
                    case IDeclarationExpressionOperation declaration:
                        UpdateTarget(declaration.Expression, tainted, keep, state);
                        break;
                    case ITupleOperation tuple:
                        foreach (var element in tuple.Elements) UpdateTarget(element, tainted, keep, state);
                        break;
                    case IFlowCaptureReferenceOperation reference:
                        if (state.Targets.TryGetValue(reference.Id, out var captured))
                            foreach (var symbol in Storage(captured, state))
                                SetSymbol(symbol, tainted, keep, state);
                        break;
                }
            }

            void BindRef(ILocalSymbol alias, IOperation value, bool keep, TaintState state)
            {
                if (ReferencedSymbol(Unwrap(value)) is not { } target) return;
                var targets = Storage(target, state).ToArray();
                if (!keep || !state.RefTargets.TryGetValue(alias, out var existing))
                    state.RefTargets[alias] = new HashSet<ISymbol>(targets, SymbolEqualityComparer.Default);
                else
                    existing.UnionWith(targets);
            }

            static IEnumerable<ISymbol> Storage(ISymbol symbol, TaintState state) =>
                state.RefTargets.TryGetValue(symbol, out var targets) ? targets : new[] { symbol };

            // Every target of a deconstruction takes the taint of the element assigned to it.
            bool UpdateDeconstruction(IOperation? target, IOperation? value, bool keep, TaintState state)
            {
                if (target is ITupleOperation targets && Unwrap(value) is ITupleOperation values &&
                    targets.Elements.Length == values.Elements.Length)
                {
                    for (var i = 0; i < targets.Elements.Length; i++)
                        if (UpdateDeconstruction(targets.Elements[i], values.Elements[i], keep, state))
                            return true;
                    return false;
                }

                var tainted = Tainted(value, state);
                if (tainted && EscapesTarget(target, state))
                    return true;
                UpdateTarget(target, tainted, keep, state);
                return false;
            }

            // Assigning a tainted callback to a field, property, array/indexer slot, or ref/out
            // parameter of this helper lets the callback escape the helper's local frame.
            bool EscapesTarget(IOperation? target, TaintState state) => target switch
            {
                IFieldReferenceOperation or IPropertyReferenceOperation or IArrayElementReferenceOperation => true,
                IParameterReferenceOperation p => p.Parameter.RefKind is RefKind.Ref or RefKind.Out &&
                    SymbolEqualityComparer.Default.Equals(p.Parameter.ContainingSymbol, method),
                ILocalReferenceOperation local => Storage(local.Local, state).Any(t =>
                    t is IParameterSymbol { RefKind: RefKind.Ref or RefKind.Out } p &&
                    SymbolEqualityComparer.Default.Equals(p.ContainingSymbol, method)),
                _ => false
            };

            // A capture reference stands for the value that was captured.
            IOperation? Unwrap(IOperation? value)
            {
                while (value is IFlowCaptureReferenceOperation reference && captures.TryGetValue(reference.Id, out var captured))
                    value = captured;
                return value;
            }

            // The callee can only put the callback into a reference when it receives one
            // as an argument or closes over a value that holds it.
            bool StoresCallback(IArgumentOperation argument, TaintState state)
            {
                if (argument.Parent is { } parent)
                    foreach (var sibling in parent.ChildOperations)
                        if (sibling is IArgumentOperation other && !ReferenceEquals(other, argument) &&
                            Tainted(other.Value, state))
                            return true;

                if (state.Symbols.Count == 0 || argument.Parameter?.ContainingSymbol is not IMethodSymbol callee)
                    return false;

                foreach (var reference in callee.DeclaringSyntaxReferences)
                {
                    var syntax = reference.GetSyntax();
                    var model = compilation.GetSemanticModel(syntax.SyntaxTree);
                    foreach (var identifier in syntax.DescendantNodes().OfType<IdentifierNameSyntax>())
                        if (model.GetSymbolInfo(identifier).Symbol is { } symbol && state.Symbols.Contains(symbol))
                            return true;
                }

                return false;
            }

            static ISymbol? ReferencedSymbol(IOperation? operation) => operation switch
            {
                ILocalReferenceOperation local => local.Local,
                IParameterReferenceOperation parameter => parameter.Parameter,
                _ => null
            };

            static void SetSymbol(ISymbol symbol, bool tainted, bool keep, TaintState state)
            {
                if (tainted) state.Symbols.Add(symbol);
                else if (!keep) state.Symbols.Remove(symbol);
            }

            bool Tainted(IOperation? value, TaintState state) => value switch
            {
                IParameterReferenceOperation p => state.Symbols.Contains(p.Parameter),
                ILocalReferenceOperation local => Storage(local.Local, state).Any(state.Symbols.Contains),
                IFlowCaptureReferenceOperation reference => state.Captures.Contains(reference.Id) ||
                    state.Targets.TryGetValue(reference.Id, out var captured) &&
                    Storage(captured, state).Any(state.Symbols.Contains),
                ISimpleAssignmentOperation assignment => Tainted(assignment.Value, state),
                IConversionOperation conversion when !conversion.Conversion.IsUserDefined => Tainted(conversion.Operand, state),
                ITupleOperation tuple => tuple.Elements.Any(element => Tainted(element, state)),
                IArrayCreationOperation array => array.Initializer?.ElementValues.Any(element => Tainted(element, state)) == true,
                ICollectionExpressionOperation collection => collection.Elements.Any(element => Tainted(element, state)),
                IObjectCreationOperation creation => creation.Arguments.Any(a => Tainted(a.Value, state)) ||
                    (creation.Initializer?.Initializers.Any(init => init is ISimpleAssignmentOperation a && Tainted(a.Value, state)) == true),
                IArrayElementReferenceOperation element => Tainted(element.ArrayReference, state),
                IFieldReferenceOperation field => field.Instance is not null && Tainted(field.Instance, state),
                IPropertyReferenceOperation property => property.Instance is not null && Tainted(property.Instance, state),
                IInvocationOperation call => call.Arguments.Any(a => a.Parameter is not null && Tainted(a.Value, state) &&
                    ReturnsCallback(compilation, a.Parameter, path)),
                _ => false
            };
        }
    }

    private sealed class TaintState
    {
        public HashSet<ISymbol> Symbols { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<CaptureId> Captures { get; } = new();
        public Dictionary<CaptureId, ISymbol> Targets { get; } = new();
        public Dictionary<ISymbol, HashSet<ISymbol>> RefTargets { get; } = new(SymbolEqualityComparer.Default);

        public TaintState Clone()
        {
            var clone = new TaintState();
            clone.Symbols.UnionWith(Symbols);
            clone.Captures.UnionWith(Captures);
            foreach (var target in Targets) clone.Targets[target.Key] = target.Value;
            foreach (var alias in RefTargets)
                clone.RefTargets[alias.Key] = new HashSet<ISymbol>(alias.Value, SymbolEqualityComparer.Default);
            return clone;
        }

        public bool MergeFrom(TaintState other)
        {
            var changed = false;
            foreach (var symbol in other.Symbols) changed |= Symbols.Add(symbol);
            foreach (var capture in other.Captures) changed |= Captures.Add(capture);
            foreach (var target in other.Targets)
            {
                if (Targets.TryAdd(target.Key, target.Value)) changed = true;
            }
            foreach (var alias in other.RefTargets)
            {
                if (!RefTargets.TryGetValue(alias.Key, out var targets))
                {
                    RefTargets[alias.Key] = new HashSet<ISymbol>(alias.Value, SymbolEqualityComparer.Default);
                    changed = true;
                }
                else
                {
                    foreach (var target in alias.Value) changed |= targets.Add(target);
                }
            }
            return changed;
        }
    }
}
