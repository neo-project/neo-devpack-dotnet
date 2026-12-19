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
    private enum CallbackFlow
    {
        None,
        Returned,
        Escaped
    }

    // A helper that returns its callback passes the lifetime decision to the caller;
    // a helper that stores it outside its local frame escapes it immediately.
    private static SyntaxNode FollowForwardedCapture(SemanticModel model, LambdaExpressionSyntax expression)
    {
        SyntaxNode value = expression;
        while (true)
        {
            while (value.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
                value = value.Parent;

            var argumentOperation = GetArgumentOperation(model, value);
            if (argumentOperation?.Parameter is not { } parameter)
                return value;

            var flow = AnalyzeCallbackFlow(model.Compilation, parameter, new HashSet<IParameterSymbol>(SymbolEqualityComparer.Default));
            if (flow == CallbackFlow.None)
                return value;
            if (flow == CallbackFlow.Escaped)
                throw new CompilationException(expression, DiagnosticId.CrossActivationCapture,
                    "A captured lambda cannot escape its creating method. Pass captured values as explicit parameters.");

            value = argumentOperation.Parent!.Syntax;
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

    private static CallbackFlow AnalyzeCallbackFlow(Compilation compilation, IParameterSymbol parameter, HashSet<IParameterSymbol> path)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol method ||
            !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly))
            return CallbackFlow.None;

        var result = CallbackFlow.None;
        foreach (var candidate in GetDispatchTargets(compilation, method))
        {
            var flow = AnalyzeMethodCallbackFlow(compilation, candidate, candidate.Parameters[parameter.Ordinal], path);
            if (flow == CallbackFlow.Escaped)
                return CallbackFlow.Escaped;
            if (flow == CallbackFlow.Returned)
                result = CallbackFlow.Returned;
        }

        return result;
    }

    private static IEnumerable<IMethodSymbol> GetDispatchTargets(Compilation compilation, IMethodSymbol method)
    {
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var original = method.OriginalDefinition;
        seen.Add(original);
        yield return original;

        if (!(original.IsVirtual || original.IsAbstract || original.IsOverride))
            yield break;

        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var decl in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(decl) is not INamedTypeSymbol type) continue;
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

    private static CallbackFlow AnalyzeMethodCallbackFlow(Compilation compilation, IMethodSymbol method, IParameterSymbol parameter, HashSet<IParameterSymbol> path)
    {
        parameter = parameter.OriginalDefinition;
        if (!path.Add(parameter))
            return CallbackFlow.None;
        try
        {
            var result = CallbackFlow.None;
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                SyntaxNode syntax = reference.GetSyntax();
                var model = compilation.GetSemanticModel(syntax.SyntaxTree);
                ControlFlowGraph? graph = model.GetOperation(syntax) switch
                {
                    IMethodBodyOperation body => ControlFlowGraph.Create(body),
                    IConstructorBodyOperation ctorBody => ControlFlowGraph.Create(ctorBody),
                    _ => null
                };
                if (graph is not null)
                {
                    var flow = ForwardsCallback(graph);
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
            path.Remove(parameter);
        }

        // Follow "may hold the callback" over the control flow graph. The
        // parameter starts tainted, an assignment replaces the taint of its
        // target, branches and loops merge the taint of every path that can
        // reach them, and a return or external write propagates the flow.
        CallbackFlow ForwardsCallback(ControlFlowGraph graph)
        {
            var states = new Dictionary<BasicBlock, TaintState>();
            var pending = new Queue<BasicBlock>();
            var queued = new HashSet<BasicBlock>();
            var captures = new Dictionary<CaptureId, IOperation>();
            var returned = false;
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
                    if (Flow(operation, state)) return CallbackFlow.Escaped;
                }
                if (block.BranchValue is not null)
                {
                    if (Flow(block.BranchValue, state)) return CallbackFlow.Escaped;
                    if (block.FallThroughSuccessor?.Semantics == ControlFlowBranchSemantics.Return &&
                        Tainted(block.BranchValue, state))
                        returned = true;
                }
                if (handlers.Count > 0) thrown.MergeFrom(state);
                Propagate(block.FallThroughSuccessor, state);
                Propagate(block.ConditionalSuccessor, state);
                foreach (var handler in handlers)
                    Merge(handler, thrown);
            }
            return returned ? CallbackFlow.Returned : CallbackFlow.None;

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
                        var rhsTainted = Tainted(assignment.Value, state);
                        if (RecordTargetEscape(assignment.Target, rhsTainted, state)) return true;
                        UpdateTarget(assignment.Target, rhsTainted, keep || assignment.IsRef, state);
                        return false;
                    case IDeconstructionAssignmentOperation deconstruction:
                        if (Flow(deconstruction.Value, state, keep)) return true;
                        return UpdateDeconstruction(deconstruction.Target, deconstruction.Value, keep, state);
                    case IFlowCaptureOperation capture:
                        if (Flow(capture.Value, state, keep)) return true;
                        if (Tainted(capture.Value, state)) state.Captures.Add(capture.Id);
                        if (ReferencedSymbol(capture.Value) is { } captured) state.Targets[capture.Id] = captured;
                        return false;
                    case IArgumentOperation { Parameter: { } argParam } argument:
                        if (Flow(argument.Value, state, keep)) return true;
                        if (Tainted(argument.Value, state) &&
                            AnalyzeCallbackFlow(compilation, argParam, path) == CallbackFlow.Escaped)
                            return true;
                        if (argParam.RefKind is RefKind.Ref or RefKind.Out)
                        {
                            // A ref keeps what it holds, an out is overwritten, and the callee can
                            // only store the callback when it can reach one.
                            UpdateTarget(argument.Value, StoresCallback(argument, state) ||
                                (argParam.RefKind == RefKind.Ref && Tainted(argument.Value, state)), keep, state);
                        }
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
                if (RecordTargetEscape(target, tainted, state)) return true;
                UpdateTarget(target, tainted, keep, state);
                return false;
            }

            // Inside a constructor, storing into this.Field/this.Property attaches the callback
            // to the constructed instance (Returned); any other non-local store escapes immediately.
            bool RecordTargetEscape(IOperation? target, bool tainted, TaintState state)
            {
                if (!tainted) return false;
                switch (target)
                {
                    case IFieldReferenceOperation { Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } }
                        when method.MethodKind == MethodKind.Constructor:
                    case IPropertyReferenceOperation { Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } }
                        when method.MethodKind == MethodKind.Constructor:
                        returned = true;
                        return false;
                    case IFieldReferenceOperation or IPropertyReferenceOperation or IArrayElementReferenceOperation:
                        return true;
                    case IParameterReferenceOperation p when p.Parameter.RefKind is RefKind.Ref or RefKind.Out &&
                        SymbolEqualityComparer.Default.Equals(p.Parameter.ContainingSymbol, method):
                    case ILocalReferenceOperation local when Storage(local.Local, state).Any(t =>
                        t is IParameterSymbol { RefKind: RefKind.Ref or RefKind.Out } p &&
                        SymbolEqualityComparer.Default.Equals(p.ContainingSymbol, method)):
                        return true;
                    default:
                        return false;
                }
            }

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
                IObjectCreationOperation creation => creation.Arguments.Any(a => a.Parameter is not null && Tainted(a.Value, state) &&
                        AnalyzeCallbackFlow(compilation, a.Parameter, path) != CallbackFlow.None) ||
                    (creation.Initializer?.Initializers.Any(init => init is ISimpleAssignmentOperation a && Tainted(a.Value, state)) == true),
                IArrayElementReferenceOperation element => CanHoldCallback(element.Type) && Tainted(element.ArrayReference, state),
                IFieldReferenceOperation field => CanHoldCallback(field.Type) && field.Instance is not null && Tainted(field.Instance, state),
                IPropertyReferenceOperation property => CanHoldCallback(property.Type) && property.Instance is not null && Tainted(property.Instance, state),
                IInvocationOperation call => call.Arguments.Any(a => a.Parameter is not null && Tainted(a.Value, state) &&
                    AnalyzeCallbackFlow(compilation, a.Parameter, path) != CallbackFlow.None),
                _ => false
            };

            static bool CanHoldCallback(ITypeSymbol? type) => type is not null &&
                type.SpecialType is SpecialType.None or SpecialType.System_Object or SpecialType.System_Delegate or
                    SpecialType.System_MulticastDelegate or SpecialType.System_Array &&
                type.TypeKind != TypeKind.Enum;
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
