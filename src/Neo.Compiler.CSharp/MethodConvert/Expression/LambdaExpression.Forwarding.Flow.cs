// Copyright (C) 2015-2026 The Neo Project.
//
// LambdaExpression.Forwarding.Flow.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private static CallbackFlow RunCallbackFlowGraph(
        Compilation compilation,
        IMethodSymbol method,
        IParameterSymbol? parameter,
        bool taintThis,
        bool isClosure,
        ControlFlowGraph graph,
        HashSet<FlowVisitKey> path) =>
        new CallbackFlowRunner(compilation, method, taintThis, graph, path).Run(parameter, isClosure);

    private sealed partial class CallbackFlowRunner
    {
        public readonly struct EvalResult
        {
            public static EvalResult Clean => default;

            public bool Tainted { get; }
            public bool ClosureTainted { get; }
            public HashSet<Origin>? Origins { get; }
            public EvalResult[]? Elements { get; }

            public EvalResult(bool tainted, bool closureTainted, HashSet<Origin>? origins, EvalResult[]? elements = null)
            {
                Tainted = tainted;
                ClosureTainted = closureTainted;
                Origins = origins;
                Elements = elements;
            }

            public bool IsTainted(TaintState state) =>
                Tainted ||
                (Origins is not null && HasAllocIn(Origins, state.TaintedAllocs));

            public bool IsClosureTainted(TaintState state) =>
                ClosureTainted ||
                (Origins is not null && HasAllocIn(Origins, state.ClosureAllocs));

            public HashSet<Origin> GetOriginsOrEmpty() => Origins ?? new HashSet<Origin>();
        }

        private readonly struct TargetInfo
        {
            public IOperation? Operation { get; }
            public EvalResult Receiver { get; }
            public IReadOnlyList<IArgumentOperation>? OrderedArguments { get; }
            public EvalResult[]? Arguments { get; }
            public TargetInfo[]? TupleElements { get; }
            public TargetInfo[]? Alternatives { get; }

            public TargetInfo(
                IOperation? operation,
                EvalResult receiver,
                IReadOnlyList<IArgumentOperation>? orderedArguments = null,
                EvalResult[]? arguments = null,
                TargetInfo[]? tupleElements = null,
                TargetInfo[]? alternatives = null)
            {
                Operation = operation;
                Receiver = receiver;
                OrderedArguments = orderedArguments;
                Arguments = arguments;
                TupleElements = tupleElements;
                Alternatives = alternatives;
            }
        }

        private readonly Compilation _compilation;
        private readonly IMethodSymbol _method;
        private readonly ControlFlowGraph? _graph;
        private readonly HashSet<FlowVisitKey> _path;
        private readonly HashSet<SyntaxNode> _activeClosureChecks;
        private Dictionary<CaptureId, List<IOperation>> _captures = new();
        private readonly HashSet<SyntaxNode> _activeSubGraphs = new();
        private readonly Dictionary<SyntaxNode, (ControlFlowGraph? Graph, Dictionary<CaptureId, List<IOperation>> Captures)> _subGraphs = new();
        private readonly bool _taintThis;
        private readonly bool _selfTracked;
        private readonly bool _selfReturns;
        private EvalResult? _implicitReceiver;
        private bool _returned;
        private bool _escaped;

        public bool Returned => _returned;
        public bool Escaped => _escaped;

        public CallbackFlowRunner(
            Compilation compilation,
            IMethodSymbol method,
            bool taintThis,
            ControlFlowGraph? graph,
            HashSet<FlowVisitKey> path,
            HashSet<SyntaxNode>? activeClosureChecks = null)
        {
            _compilation = compilation;
            _method = method;
            _taintThis = taintThis;
            _graph = graph;
            _path = path;
            _activeClosureChecks = activeClosureChecks ?? new HashSet<SyntaxNode>();
            _selfTracked = taintThis || method.MethodKind is MethodKind.Constructor or MethodKind.PropertySet;
            _selfReturns = !taintThis && method.MethodKind is MethodKind.Constructor or MethodKind.PropertySet;
        }

        public TaintState CreateEntryState(IParameterSymbol? parameter, bool isClosure)
        {
            var state = new TaintState();
            foreach (var param in _method.Parameters)
                if (CanHoldMutableOrigins(param.Type))
                    state.VarOrigins[param] = new HashSet<Origin> { Origin.External };
            if (parameter is not null)
            {
                state.Symbols.Add(parameter);
                if (isClosure)
                    state.ClosureSymbols.Add(parameter);
            }
            if (_taintThis)
            {
                state.ThisTainted = true;
                state.ThisClosureTainted = isClosure;
            }
            return state;
        }

        public EvalResult EvalExpression(IOperation? operation, TaintState state) =>
            Eval(operation, state);

        public CallbackFlow Run(IParameterSymbol? parameter, bool isClosure) =>
            RunWithInitialState(CreateEntryState(parameter, isClosure), collectCaptures: true);

        private CallbackFlow RunWithInitialState(TaintState entryState, bool collectCaptures = false)
        {
            ControlFlowGraph graph = _graph!;
            var states = new Dictionary<BasicBlock, TaintState>();
            var pending = new Queue<BasicBlock>();
            var queued = new HashSet<BasicBlock>();

            foreach (var block in graph.Blocks)
            {
                if (collectCaptures)
                {
                    foreach (var operation in block.Operations)
                        CollectCaptures(operation, _captures);
                    CollectCaptures(block.BranchValue, _captures);
                }
                states[block] = new TaintState();
            }

            var entry = graph.Blocks[0];
            states[entry] = entryState;

            pending.Enqueue(entry);
            queued.Add(entry);
            while (pending.Count > 0)
            {
                var block = pending.Dequeue();
                queued.Remove(block);
                var state = states[block].Clone();
                var thrown = new TaintState();
                var handlers = GetHandlers(graph, block);
                foreach (var operation in block.Operations)
                {
                    if (handlers.Count > 0) thrown.MergeFrom(state);
                    Eval(operation, state);
                    if (_escaped) return CallbackFlow.Escaped;
                }
                if (block.BranchValue is not null)
                {
                    var branchRes = Eval(block.BranchValue, state);
                    if (_escaped) return CallbackFlow.Escaped;
                    if ((block.FallThroughSuccessor?.Semantics == ControlFlowBranchSemantics.Return ||
                         block.FallThroughSuccessor?.Destination?.Kind == BasicBlockKind.Exit &&
                         graph.OriginalOperation is ISymbolInitializerOperation) &&
                        branchRes.IsTainted(state))
                        _returned = true;
                }
                if (handlers.Count > 0) thrown.MergeFrom(state);
                Propagate(graph, block.FallThroughSuccessor, state, states, pending, queued);
                Propagate(graph, block.ConditionalSuccessor, state, states, pending, queued);
                foreach (var handler in handlers)
                    Merge(handler, thrown, states, pending, queued);
            }

            return _returned ? CallbackFlow.Returned : CallbackFlow.None;
        }

        private static void Merge(
            BasicBlock target,
            TaintState incoming,
            Dictionary<BasicBlock, TaintState> states,
            Queue<BasicBlock> pending,
            HashSet<BasicBlock> queued)
        {
            if (states[target].MergeFrom(incoming) && queued.Add(target))
                pending.Enqueue(target);
        }

        private static void CollectCaptures(IOperation? operation, Dictionary<CaptureId, List<IOperation>> captures)
        {
            if (operation is null) return;
            if (operation is IFlowCaptureOperation capture)
            {
                if (!captures.TryGetValue(capture.Id, out var list))
                    captures[capture.Id] = list = new List<IOperation>();
                list.Add(capture.Value);
            }
            foreach (var child in operation.ChildOperations) CollectCaptures(child, captures);
        }

        private void Propagate(
            ControlFlowGraph graph,
            ControlFlowBranch? branch,
            TaintState state,
            Dictionary<BasicBlock, TaintState> states,
            Queue<BasicBlock> pending,
            HashSet<BasicBlock> queued)
        {
            if (branch?.Destination is not { } destination ||
                branch.Semantics is not (ControlFlowBranchSemantics.Regular or ControlFlowBranchSemantics.None))
                return;
            var outgoing = state.Clone();
            foreach (var region in branch.FinallyRegions)
                FinishFinally(graph, region, outgoing);
            Merge(destination, outgoing, states, pending, queued);
        }

        private void FinishFinally(ControlFlowGraph graph, ControlFlowRegion region, TaintState state)
        {
            for (var ordinal = region.FirstBlockOrdinal; ordinal <= region.LastBlockOrdinal; ordinal++)
            {
                var block = graph.Blocks[ordinal];
                if (!block.IsReachable) continue;
                foreach (var operation in block.Operations)
                    Eval(operation, state, keep: true);
            }
        }

        private static List<BasicBlock> GetHandlers(ControlFlowGraph graph, BasicBlock block)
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

        private EvalResult Eval(IOperation? operation, TaintState state, bool keep = false)
        {
            switch (operation)
            {
                case null or ILocalFunctionOperation:
                case ILiteralOperation { ConstantValue: { HasValue: true, Value: null } } or IDefaultValueOperation:
                    return EvalResult.Clean;
                case IAnonymousFunctionOperation or IFlowAnonymousFunctionOperation:
                    {
                        if (TryGetAnonymousTarget(operation) is not var (anonSyntax, anonSym) ||
                            !CapturesTaintedSymbol(anonSyntax, state))
                            return EvalResult.Clean;
                        bool closure = AnalyzeCapturedClosure(anonSyntax, anonSym, state);
                        return new EvalResult(tainted: true, closureTainted: closure, origins: null);
                    }
                case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } when _implicitReceiver is { } imp:
                    return imp;
                case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }:
                    return new EvalResult(
                        state.ThisTainted,
                        state.ThisClosureTainted,
                        new HashSet<Origin> { _selfTracked ? Origin.Self : Origin.External });
                case IParameterReferenceOperation p:
                    return EvalParameterReference(p, state);
                case ILocalReferenceOperation local:
                    return EvalLocalReference(local, state);
                case IFlowCaptureReferenceOperation captureRef:
                    return EvalCaptureReference(captureRef, state);
                case IFlowCaptureOperation capture:
                    {
                        var val = Eval(capture.Value, state, keep);
                        if (!keep)
                        {
                            state.Captures.Remove(capture.Id);
                            state.ClosureCaptures.Remove(capture.Id);
                            state.CaptureOrigins.Remove(capture.Id);
                        }
                        if (val.IsTainted(state)) state.Captures.Add(capture.Id);
                        if (val.IsClosureTainted(state)) state.ClosureCaptures.Add(capture.Id);
                        if (val.Origins is { Count: > 0 }) RecordCaptureOrigins(capture.Id, val.Origins, state);
                        RecordCaptureTargets(capture.Id, capture.Value, state);
                        return EvalResult.Clean;
                    }
                case ISimpleAssignmentOperation assignment:
                    {
                        var target = EvalTarget(assignment.Target, state, keep);
                        if (assignment.Value is IObjectOrCollectionInitializerOperation nestedInit)
                        {
                            bool nestedTainted = false, nestedClosure = false;
                            HashSet<Origin>? nestedOrigins = null;
                            EvalInitializer(nestedInit, nestedInit, isValueType: target.Operation?.Type is { IsValueType: true },
                                state, keep, ref nestedTainted, ref nestedClosure, ref nestedOrigins);
                            if (nestedTainted || nestedOrigins is { Count: > 0 })
                                ApplyStoreResult(target, new EvalResult(nestedTainted, nestedClosure, nestedOrigins), keep: true, state);
                            return EvalResult.Clean;
                        }
                        var rhs = Eval(assignment.Value, state, keep);
                        if (assignment.IsRef && assignment.Target is ILocalReferenceOperation alias)
                        {
                            BindRef(alias.Local, assignment.Value, keep, state);
                            return rhs;
                        }
                        ApplyStoreResult(target, rhs, keep || assignment.IsRef, state);
                        return rhs;
                    }
                case ICompoundAssignmentOperation compound:
                    {
                        var target = EvalTarget(compound.Target, state, keep);
                        var lhsVal = ReadTargetValue(target, state);
                        var rhsVal = Eval(compound.Value, state, keep);
                        var combined = EvalOperatorResult(compound.OperatorMethod, compound.Type, lhsVal, rhsVal, hasRight: true, state);
                        if (compound.OperatorMethod is null or { IsStatic: true })
                            ApplyStoreResult(target, combined, keep, state);
                        return combined;
                    }
                case IIncrementOrDecrementOperation inc:
                    {
                        var target = EvalTarget(inc.Target, state, keep);
                        var lhsVal = ReadTargetValue(target, state);
                        var combined = EvalOperatorResult(inc.OperatorMethod, inc.Type, lhsVal, EvalResult.Clean, hasRight: false, state);
                        if (inc.OperatorMethod is null or { IsStatic: true })
                            ApplyStoreResult(target, combined, keep, state);
                        return inc.IsPostfix ? lhsVal : combined;
                    }
                case IUnaryOperation unary:
                    {
                        var operand = Eval(unary.Operand, state, keep);
                        return EvalOperatorResult(unary.OperatorMethod, unary.Type, operand, EvalResult.Clean, hasRight: false, state);
                    }
                case IDeconstructionAssignmentOperation deconstruction:
                    {
                        var target = EvalTarget(deconstruction.Target, state, keep);
                        var rhs = Eval(deconstruction.Value, state, keep);
                        ApplyDeconstruction(target, rhs, keep, state);
                        return rhs;
                    }
                case IConversionOperation conversion:
                    return EvalConversion(conversion, state, keep);
                case IDelegateCreationOperation del:
                    return Eval(del.Target, state, keep);
                case IMethodReferenceOperation methodRef:
                    return EvalMethodReference(methodRef, state, keep);
                case ITupleOperation tuple:
                    {
                        var elems = new EvalResult[tuple.Elements.Length];
                        bool tainted = false, closure = false;
                        HashSet<Origin>? origins = null;
                        bool trackOrigins = CanHoldMutableOrigins(tuple.Type);
                        for (int i = 0; i < tuple.Elements.Length; i++)
                        {
                            var ev = Eval(tuple.Elements[i], state, keep);
                            elems[i] = ev;
                            if (ev.IsTainted(state)) tainted = true;
                            if (ev.IsClosureTainted(state)) closure = true;
                            if (trackOrigins && ev.Origins is { Count: > 0 })
                                (origins ??= new HashSet<Origin>()).UnionWith(ev.Origins);
                        }
                        return new EvalResult(tainted, closure, origins, elements: elems);
                    }
                case IArrayCreationOperation array:
                    return EvalArrayCreation(array, state, keep);
                case ICollectionExpressionOperation col:
                    return EvalCollectionExpression(col, state, keep);
                case IObjectCreationOperation creation:
                    return EvalObjectCreation(creation, state, keep);
                case IWithOperation withOp:
                    return EvalWith(withOp, state, keep);
                case IAnonymousObjectCreationOperation anonCreation:
                    return EvalAnonymousObjectCreation(anonCreation, state, keep);
                case IArrayElementReferenceOperation elemRead:
                    {
                        var arr = Eval(elemRead.ArrayReference, state, keep);
                        foreach (var idx in elemRead.Indices)
                            Eval(idx, state, keep);
                        bool canHold = CanHoldCallback(elemRead.Type);
                        return new EvalResult(
                            canHold && arr.IsTainted(state),
                            canHold && arr.IsClosureTainted(state),
                            CanHoldMutableOrigins(elemRead.Type) ? ReadMemberOrigins(arr.Origins, state) : null);
                    }
                case IFieldReferenceOperation fieldRead:
                    return EvalFieldRead(fieldRead, state, keep);
                case IPropertyReferenceOperation propRead:
                    return EvalPropertyRead(propRead, state, keep);
                case IInvocationOperation call:
                    return EvalInvocation(call, state, keep);
                case IBinaryOperation binary:
                    {
                        var left = Eval(binary.LeftOperand, state, keep);
                        var right = Eval(binary.RightOperand, state, keep);
                        return EvalOperatorResult(binary.OperatorMethod, binary.Type, left, right, hasRight: true, state);
                    }
                case IIsPatternOperation isPattern:
                    {
                        var val = Eval(isPattern.Value, state, keep);
                        BindPattern(isPattern.Pattern, val, state);
                        return EvalResult.Clean;
                    }
                case ISwitchExpressionOperation switchExpr:
                    return EvalSwitchExpression(switchExpr, state, keep);
                case ICoalesceAssignmentOperation coalesceAssign:
                    {
                        var target = EvalTarget(coalesceAssign.Target, state, keep);
                        var lhs = ReadTargetValue(target, state);
                        var rhs = Eval(coalesceAssign.Value, state, keep: true);
                        ApplyStoreResult(target, rhs, keep: true, state);
                        return MergeEvalResults(lhs, rhs, coalesceAssign.Type, state);
                    }
                case ICoalesceOperation coalesce:
                    {
                        var left = Eval(coalesce.Value, state, keep);
                        var right = Eval(coalesce.WhenNull, state, keep: true);
                        return MergeEvalResults(left, right, coalesce.Type, state);
                    }
                case IConditionalOperation cond:
                    {
                        Eval(cond.Condition, state, keep);
                        var whenTrue = Eval(cond.WhenTrue, state, keep: true);
                        var whenFalse = Eval(cond.WhenFalse, state, keep: true);
                        return MergeEvalResults(whenTrue, whenFalse, cond.Type, state);
                    }
                default:
                    foreach (var child in operation.ChildOperations)
                        Eval(child, state, keep);
                    return new EvalResult(
                        tainted: false,
                        closureTainted: false,
                        CanHoldMutableOrigins(operation.Type) ? new HashSet<Origin> { Origin.External } : null);
            }
        }

        private bool IsCapturedPrimaryConstructorParameter(IParameterSymbol parameter) =>
            !SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, _method) &&
            !IsContainedInMethod(parameter, _method) &&
            parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ctor &&
            SymbolEqualityComparer.Default.Equals(ctor.ContainingType, _method.ContainingType);

        private EvalResult EvalParameterReference(IParameterReferenceOperation p, TaintState state)
        {
            if (IsCapturedPrimaryConstructorParameter(p.Parameter))
            {
                bool canHold = CanHoldCallback(p.Parameter.Type);
                return new EvalResult(
                    canHold && state.ThisTainted,
                    canHold && state.ThisClosureTainted,
                    CanHoldMutableOrigins(p.Type) ? new HashSet<Origin> { _selfTracked ? Origin.Self : Origin.External } : null);
            }

            HashSet<Origin>? origins = !CanHoldMutableOrigins(p.Type)
                ? null
                : state.VarOrigins.TryGetValue(p.Parameter, out var po)
                    ? new HashSet<Origin>(po)
                    : new HashSet<Origin> { Origin.External };
            return new EvalResult(IsSymbolTainted(p.Parameter, state), IsSymbolClosureTainted(p.Parameter, state), origins);
        }

        private EvalResult EvalLocalReference(ILocalReferenceOperation local, TaintState state)
        {
            bool tainted = false, closure = false;
            bool trackOrigins = CanHoldMutableOrigins(local.Type);
            HashSet<Origin>? origins = trackOrigins ? new HashSet<Origin>() : null;

            if (state.RefTargetOrigins.TryGetValue(local.Local, out var refOrigins))
            {
                if (HasAllocIn(refOrigins, state.TaintedAllocs))
                    tainted = true;
                if (HasAllocIn(refOrigins, state.ClosureAllocs))
                    closure = true;
                if (origins is not null)
                    origins.UnionWith(ReadMemberOrigins(refOrigins, state));
            }
            if (origins is not null)
            {
                if (state.ExternalRefAliases.Contains(local.Local))
                    origins.Add(Origin.External);
                if (state.CtorFieldRefAliases.Contains(local.Local))
                    origins.Add(_selfTracked ? Origin.Self : Origin.External);
            }

            foreach (var sym in Storage(local.Local, state))
            {
                if (IsSymbolTainted(sym, state)) tainted = true;
                if (IsSymbolClosureTainted(sym, state)) closure = true;
                if (origins is not null)
                {
                    if (state.ExternalRefAliases.Contains(sym))
                        origins.Add(Origin.External);
                    if (state.CtorFieldRefAliases.Contains(sym))
                        origins.Add(_selfTracked ? Origin.Self : Origin.External);
                    if (state.VarOrigins.TryGetValue(sym, out var symOrigins))
                        origins.UnionWith(symOrigins);
                    else if (!IsContainedInMethod(sym, _method))
                        origins.Add(Origin.External);
                }
            }
            return new EvalResult(tainted, closure, origins);
        }

        private static EvalResult EvalCaptureReference(IFlowCaptureReferenceOperation reference, TaintState state)
        {
            bool tainted = state.Captures.Contains(reference.Id) ||
                state.CaptureOrigins.TryGetValue(reference.Id, out var co) &&
                HasAllocIn(co, state.TaintedAllocs) ||
                state.Targets.TryGetValue(reference.Id, out var cs) &&
                cs.Any(c => Storage(c, state).Any(s => IsSymbolTainted(s, state)));

            bool closure = state.ClosureCaptures.Contains(reference.Id) ||
                state.CaptureOrigins.TryGetValue(reference.Id, out var cco) &&
                HasAllocIn(cco, state.ClosureAllocs) ||
                state.Targets.TryGetValue(reference.Id, out var ccs) &&
                ccs.Any(c => Storage(c, state).Any(s => IsSymbolClosureTainted(s, state)));

            HashSet<Origin>? origins = null;
            if (CanHoldMutableOrigins(reference.Type))
            {
                origins = new HashSet<Origin>();
                if (state.CaptureOrigins.TryGetValue(reference.Id, out var capOrigins))
                    origins.UnionWith(capOrigins);
                if (state.Targets.TryGetValue(reference.Id, out var capTargets))
                    foreach (var sym in capTargets)
                        foreach (var storageSym in Storage(sym, state))
                            if (state.VarOrigins.TryGetValue(storageSym, out var symOrigins))
                                origins.UnionWith(symOrigins);
            }
            return new EvalResult(tainted, closure, origins);
        }

        private EvalResult EvalConversion(IConversionOperation conversion, TaintState state, bool keep)
        {
            var operand = Eval(conversion.Operand, state, keep);
            HashSet<Origin>? origins = CanHoldMutableOrigins(conversion.Type) ? operand.Origins : null;
            if (!conversion.Conversion.IsUserDefined)
                return new EvalResult(operand.IsTainted(state), operand.IsClosureTainted(state), origins, operand.Elements);
            return EvalOperatorResult(conversion.Conversion.MethodSymbol, conversion.Type, operand, EvalResult.Clean, hasRight: false, state, origins);
        }

        private EvalResult EvalOperatorResult(
            IMethodSymbol? opMethod,
            ITypeSymbol? resultType,
            EvalResult left,
            EvalResult right,
            bool hasRight,
            TaintState state,
            HashSet<Origin>? overrideOrigins = null)
        {
            bool leftTaint = left.IsTainted(state), leftClosure = left.IsClosureTainted(state);
            bool rightTaint = hasRight && right.IsTainted(state), rightClosure = hasRight && right.IsClosureTainted(state);
            HashSet<Origin>? origins = overrideOrigins ?? (CanHoldMutableOrigins(resultType) ? new HashSet<Origin> { Origin.External } : null);

            if (opMethod is not null && SymbolEqualityComparer.Default.Equals(opMethod.ContainingAssembly, _compilation.Assembly))
            {
                bool tainted = false, closure = false;
                if (!opMethod.IsStatic)
                {
                    if (leftTaint)
                    {
                        var rf = AnalyzeReceiverCallbackFlow(_compilation, opMethod, _path, leftClosure);
                        if (rf == CallbackFlow.Escaped) _escaped = true;
                        else if (rf == CallbackFlow.Returned) { tainted = true; if (leftClosure) closure = true; }
                    }
                    if (hasRight)
                        CheckOpParam(opMethod, 0, right, rightTaint, rightClosure, ref tainted, ref closure);
                }
                else
                {
                    CheckOpParam(opMethod, 0, left, leftTaint, leftClosure, ref tainted, ref closure);
                    if (hasRight)
                        CheckOpParam(opMethod, 1, right, rightTaint, rightClosure, ref tainted, ref closure);
                }
                if (origins is not null)
                {
                    AddAllocOrigins(left.Origins, origins);
                    if (hasRight) AddAllocOrigins(right.Origins, origins);
                }
                return new EvalResult(tainted, closure, origins);
            }

            bool canHold = CanHoldCallback(resultType);
            return new EvalResult(
                canHold && (leftTaint || rightTaint),
                canHold && (leftClosure || rightClosure),
                origins);

            void CheckOpParam(IMethodSymbol method, int ordinal, EvalResult opVal, bool opTainted, bool opClosure, ref bool retTaint, ref bool retClosure)
            {
                if (ordinal >= method.Parameters.Length) return;
                if (HasAllocOrigin(opVal.Origins) &&
                    AnalyzeCallbackFlow(_compilation, method.Parameters[ordinal], _path) == CallbackFlow.Escaped &&
                    MarkOriginsEscaped(opVal.Origins!, state))
                    _escaped = true;
                if (!opTainted) return;
                var pf = AnalyzeCallbackFlow(_compilation, method.Parameters[ordinal], _path, opClosure);
                if (pf == CallbackFlow.Escaped) _escaped = true;
                else if (pf == CallbackFlow.Returned) { retTaint = true; if (opClosure) retClosure = true; }
            }
        }

        private EvalResult EvalMethodReference(IMethodReferenceOperation methodRef, TaintState state, bool keep)
        {
            if (methodRef.Instance is null)
                return EvalResult.Clean;
            var inst = Eval(methodRef.Instance, state, keep);
            bool instTainted = inst.IsTainted(state);
            bool closure = instTainted &&
                (!SymbolEqualityComparer.Default.Equals(methodRef.Method.ContainingAssembly, _compilation.Assembly) ||
                 AnalyzeReceiverCallbackFlow(_compilation, methodRef.Method, _path, inst.IsClosureTainted(state)) != CallbackFlow.None);
            return new EvalResult(instTainted, closure, origins: null);
        }

        private EvalResult EvalArrayCreation(IArrayCreationOperation array, TaintState state, bool keep)
        {
            foreach (var dim in array.DimensionSizes)
                Eval(dim, state, keep);
            bool tainted = false, closure = false;
            if (array.Initializer is not null)
            {
                foreach (var elem in array.Initializer.ElementValues)
                {
                    var ev = Eval(elem, state, keep);
                    if (ev.IsTainted(state)) tainted = true;
                    if (ev.IsClosureTainted(state)) closure = true;
                    if (ev.Origins is not null) LinkOriginsToAlloc(ev.Origins, array, state);
                }
            }
            if (tainted || state.TaintedAllocs.Contains(array)) { tainted = true; state.TaintedAllocs.Add(array); }
            if (closure || state.ClosureAllocs.Contains(array)) { closure = true; state.ClosureAllocs.Add(array); }
            return new EvalResult(tainted, closure, new HashSet<Origin> { Origin.Alloc(array) });
        }

        private EvalResult EvalCollectionExpression(ICollectionExpressionOperation col, TaintState state, bool keep)
        {
            bool tainted = false, closure = false;
            foreach (var elem in col.Elements)
            {
                var ev = elem is ISpreadOperation spread ? Eval(spread.Operand, state, keep) : Eval(elem, state, keep);
                if (ev.IsTainted(state)) tainted = true;
                if (ev.IsClosureTainted(state)) closure = true;
                if (ev.Origins is not null) LinkOriginsToAlloc(ev.Origins, col, state);
            }
            if (tainted || state.TaintedAllocs.Contains(col)) { tainted = true; state.TaintedAllocs.Add(col); }
            if (closure || state.ClosureAllocs.Contains(col)) { closure = true; state.ClosureAllocs.Add(col); }
            return new EvalResult(tainted, closure, new HashSet<Origin> { Origin.Alloc(col) });
        }

        private EvalResult EvalObjectCreation(IObjectCreationOperation creation, TaintState state, bool keep)
        {
            EvaluateArguments(creation.Arguments, state, keep, out var ordered, out var argVals, out var argTargets);
            bool isValueType = creation.Type is { IsValueType: true };
            HashSet<Origin>? valueOrigins = null;
            if (isValueType)
            {
                if (CanHoldMutableOrigins(creation.Type))
                {
                    foreach (var av in argVals)
                        if (av.Origins is { Count: > 0 })
                            (valueOrigins ??= new HashSet<Origin>()).UnionWith(av.Origins);
                }
            }
            else
            {
                foreach (var av in argVals)
                    if (av.Origins is not null) LinkOriginsToAlloc(av.Origins, creation, state);
            }

            AnalyzeCallArguments(ordered, argVals, isCtorChain: false, state, out bool tainted, out bool closure,
                out var argForwardsTaint, out var argForwardsClosure);
            ApplyRefOutArguments(ordered, argVals, argTargets, recvForwardsTaint: false, recvForwardsClosure: false,
                keep, state, argForwardsTaint, argForwardsClosure);

            return FinishAllocation(creation, isValueType, creation.Initializer, state, keep, tainted, closure, valueOrigins);
        }

        private EvalResult FinishAllocation(
            IOperation allocSite,
            bool isValueType,
            IObjectOrCollectionInitializerOperation? initializer,
            TaintState state,
            bool keep,
            bool tainted,
            bool closure,
            HashSet<Origin>? valueOrigins)
        {
            if (isValueType)
            {
                if (initializer is not null)
                    EvalInitializer(initializer, allocSite, isValueType: true, state, keep, ref tainted, ref closure, ref valueOrigins);
                return new EvalResult(tainted, closure, valueOrigins);
            }

            tainted |= state.TaintedAllocs.Contains(allocSite);
            closure |= state.ClosureAllocs.Contains(allocSite);
            if (tainted) state.TaintedAllocs.Add(allocSite);
            if (closure) state.ClosureAllocs.Add(allocSite);
            if (initializer is not null)
            {
                HashSet<Origin>? ignored = null;
                EvalInitializer(initializer, allocSite, isValueType: false, state, keep, ref tainted, ref closure, ref ignored);
            }
            if (tainted) state.TaintedAllocs.Add(allocSite);
            if (closure) state.ClosureAllocs.Add(allocSite);
            return new EvalResult(
                tainted || state.TaintedAllocs.Contains(allocSite),
                closure || state.ClosureAllocs.Contains(allocSite),
                new HashSet<Origin> { Origin.Alloc(allocSite) });
        }

        private void CheckRecordCopyConstructor(ITypeSymbol? type, EvalResult operand, bool tainted, bool closure, TaintState state)
        {
            if (type is not INamedTypeSymbol named ||
                !SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, _compilation.Assembly))
                return;
            foreach (var ctor in named.InstanceConstructors)
            {
                if (!ctor.IsImplicitlyDeclared && ctor.Parameters.Length == 1 &&
                    SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type.OriginalDefinition, named.OriginalDefinition))
                {
                    if (HasAllocOrigin(operand.Origins) &&
                        AnalyzeCallbackFlow(_compilation, ctor.Parameters[0], _path) == CallbackFlow.Escaped &&
                        MarkOriginsEscaped(operand.Origins!, state))
                        _escaped = true;
                    if (tainted && AnalyzeCallbackFlow(_compilation, ctor.Parameters[0], _path, closure) == CallbackFlow.Escaped)
                        _escaped = true;
                }
            }
        }

        private EvalResult EvalWith(IWithOperation withOp, TaintState state, bool keep)
        {
            var operand = Eval(withOp.Operand, state, keep);
            bool tainted = operand.IsTainted(state);
            bool closure = operand.IsClosureTainted(state);
            CheckRecordCopyConstructor(withOp.Type, operand, tainted, closure, state);

            bool isValueType = withOp.Type is { IsValueType: true };
            HashSet<Origin>? valueOrigins = isValueType && CanHoldMutableOrigins(withOp.Type) && operand.Origins is { Count: > 0 }
                ? new HashSet<Origin>(operand.Origins)
                : null;
            if (!isValueType && operand.Origins is not null)
                LinkOriginsToAlloc(operand.Origins, withOp, state);
            return FinishAllocation(withOp, isValueType, withOp.Initializer, state, keep, tainted, closure, valueOrigins);
        }

        private EvalResult EvalAnonymousObjectCreation(IAnonymousObjectCreationOperation anon, TaintState state, bool keep)
        {
            bool tainted = false, closure = false;
            foreach (var init in anon.Initializers)
            {
                var valOp = init is ISimpleAssignmentOperation assign ? assign.Value : init;
                var ev = Eval(valOp, state, keep);
                if (ev.IsTainted(state)) tainted = true;
                if (ev.IsClosureTainted(state)) closure = true;
                if (ev.Origins is not null) LinkOriginsToAlloc(ev.Origins, anon, state);
            }
            if (tainted || state.TaintedAllocs.Contains(anon)) { tainted = true; state.TaintedAllocs.Add(anon); }
            if (closure || state.ClosureAllocs.Contains(anon)) { closure = true; state.ClosureAllocs.Add(anon); }
            return new EvalResult(tainted, closure, new HashSet<Origin> { Origin.Alloc(anon) });
        }

        private void EvalInitializer(
            IObjectOrCollectionInitializerOperation initializer,
            IOperation allocSite,
            bool isValueType,
            TaintState state,
            bool keep,
            ref bool tainted,
            ref bool closure,
            ref HashSet<Origin>? valueOrigins)
        {
            var prevReceiver = _implicitReceiver;
            _implicitReceiver = new EvalResult(tainted, closure, new HashSet<Origin> { Origin.Alloc(allocSite) });
            try
            {
                foreach (var init in initializer.Initializers)
                    Eval(init, state, keep);
            }
            finally
            {
                _implicitReceiver = prevReceiver;
            }
            if (state.TaintedAllocs.Contains(allocSite)) tainted = true;
            if (state.ClosureAllocs.Contains(allocSite)) closure = true;
            if (isValueType && CanHoldMutableOrigins(allocSite.Type))
            {
                var expanded = ExpandOrigins(new[] { Origin.Alloc(allocSite) }, state);
                foreach (var o in expanded)
                    if (!ReferenceEquals(o.Site, allocSite))
                        (valueOrigins ??= new HashSet<Origin>()).Add(o);
                if (state.ExternalContentAllocs.Contains(allocSite))
                    (valueOrigins ??= new HashSet<Origin>()).Add(Origin.External);
            }
        }

        private EvalResult EvalFieldRead(IFieldReferenceOperation field, TaintState state, bool keep)
        {
            if (field.Field.IsStatic || field.Instance is null)
                return new EvalResult(false, false, CanHoldMutableOrigins(field.Type) ? new HashSet<Origin> { Origin.External } : null);

            var inst = Eval(field.Instance, state, keep);
            if (inst.Elements is { } elems && field.Field.ContainingType is { IsTupleType: true, TupleElements: var tupleElems })
            {
                var underlying = field.Field.CorrespondingTupleField ?? field.Field;
                for (int i = 0; i < tupleElems.Length && i < elems.Length; i++)
                    if (SymbolEqualityComparer.Default.Equals(tupleElems[i].CorrespondingTupleField ?? tupleElems[i], underlying))
                        return elems[i];
            }

            HashSet<Origin>? origins = null;
            if (CanHoldMutableOrigins(field.Type))
            {
                origins = ReadMemberOrigins(inst.Origins, state);
                if (field.Instance.Type is { IsValueType: true } && origins.Count == 0)
                    origins.Add(Origin.External);
                if (_method.MethodKind == MethodKind.Constructor &&
                    state.ExternalCtorFields.Contains(field.Field.OriginalDefinition))
                    origins.Add(Origin.External);
            }
            bool canHold = CanHoldCallback(field.Type);
            return new EvalResult(canHold && inst.IsTainted(state), canHold && inst.IsClosureTainted(state), origins);
        }

        private EvalResult EvalPropertyRead(IPropertyReferenceOperation propRead, TaintState state, bool keep)
        {
            EvalResult inst = propRead.Instance is not null ? Eval(propRead.Instance, state, keep) : EvalResult.Clean;
            EvaluateArguments(propRead.Arguments, state, keep, out var ordered, out var argVals, out _);

            if (propRead.Property.GetMethod is { } getter &&
                !IsAutoPropertyAccessor(getter) &&
                SymbolEqualityComparer.Default.Equals(getter.ContainingAssembly, _compilation.Assembly))
            {
                CallbackFlow rf = CallbackFlow.None;
                if (propRead.Instance is not null && inst.IsTainted(state))
                {
                    rf = AnalyzeReceiverCallbackFlow(_compilation, getter, _path, inst.IsClosureTainted(state));
                    if (rf == CallbackFlow.Escaped) _escaped = true;
                }
                AnalyzeCallArguments(ordered, argVals, isCtorChain: false, state, out bool argRetTaint, out bool argRetClosure,
                    out _, out _, accessor: getter);
                HashSet<Origin>? customOrigins = null;
                if (CanHoldMutableOrigins(propRead.Type))
                {
                    customOrigins = new HashSet<Origin> { Origin.External };
                    AddAllocOrigins(inst.Origins, customOrigins);
                }
                return new EvalResult(
                    rf == CallbackFlow.Returned || argRetTaint,
                    (inst.IsClosureTainted(state) && rf == CallbackFlow.Returned) || argRetClosure,
                    customOrigins);
            }

            bool canHold = CanHoldCallback(propRead.Type);
            bool tainted = canHold && (inst.IsTainted(state) || argVals.Any(v => v.IsTainted(state)));
            bool closure = canHold && (inst.IsClosureTainted(state) || argVals.Any(v => v.IsClosureTainted(state)));
            HashSet<Origin>? origins = null;
            if (CanHoldMutableOrigins(propRead.Type))
            {
                if (propRead.Property.IsStatic || propRead.Instance is null)
                {
                    origins = new HashSet<Origin> { Origin.External };
                }
                else
                {
                    origins = ReadMemberOrigins(inst.Origins, state);
                    if (propRead.Instance.Type is { IsValueType: true } && origins.Count == 0)
                        origins.Add(Origin.External);
                }
            }
            return new EvalResult(tainted, closure, origins);
        }

        private bool IsArrayOrListReceiver(IOperation? instance)
        {
            while (instance is IConversionOperation { Conversion.IsUserDefined: false } conv)
                instance = conv.Operand;
            if (instance?.Type is IArrayTypeSymbol)
                return true;
            if (instance?.Type is INamedTypeSymbol named)
            {
                var listType = _compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.List`1");
                return listType is not null && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, listType);
            }
            return false;
        }

        private EvalResult EvalInvocation(IInvocationOperation call, TaintState state, bool keep)
        {
            EvalResult instVal = call.Instance is not null ? Eval(call.Instance, state, keep) : EvalResult.Clean;
            EvaluateArguments(call.Arguments, state, keep, out var ordered, out var argVals, out var argTargets);

            if (call.TargetMethod.MethodKind == MethodKind.DelegateInvoke)
                return FinishDelegateInvocation(call, instVal, ordered, argVals, argTargets, state, keep);

            if (!SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingAssembly, _compilation.Assembly))
            {
                if (call.Instance is not null && IsCollectionMutator(_compilation, call.TargetMethod))
                {
                    var recvOrigins = instVal.GetOriginsOrEmpty();
                    foreach (var av in argVals)
                    {
                        if (av.Origins is { Count: > 0 } && ConnectOrigins(recvOrigins, av.Origins, state))
                            _escaped = true;
                        if (av.IsTainted(state) && TaintOrigins(recvOrigins, av.IsClosureTainted(state), state))
                            _escaped = true;
                    }
                }
                ApplyRefOutArguments(ordered, argVals, argTargets, instVal.IsTainted(state), instVal.IsClosureTainted(state), keep, state);

                bool canHold = CanHoldCallback(call.Type);
                HashSet<Origin>? extOrigins = null;
                if (CanHoldMutableOrigins(call.Type))
                {
                    if (call.TargetMethod is { Name: "Clone", Parameters.Length: 0 } && call.Instance is not null)
                    {
                        if (instVal.Origins is not null)
                            LinkOriginsToAlloc(instVal.Origins, call, state);
                        if (instVal.IsTainted(state)) state.TaintedAllocs.Add(call);
                        if (instVal.IsClosureTainted(state)) state.ClosureAllocs.Add(call);
                        extOrigins = new HashSet<Origin> { Origin.Alloc(call) };
                    }
                    else if (call.TargetMethod is { Name: "GetEnumerator", Parameters.Length: 0 } &&
                        IsArrayOrListReceiver(call.Instance))
                    {
                        extOrigins = instVal.Origins is { Count: > 0 }
                            ? new HashSet<Origin>(instVal.Origins)
                            : new HashSet<Origin> { Origin.External };
                    }
                    else
                    {
                        extOrigins = new HashSet<Origin> { Origin.External };
                    }
                }
                return new EvalResult(
                    canHold && (instVal.IsTainted(state) || argVals.Any(v => v.IsTainted(state))),
                    canHold && (instVal.IsClosureTainted(state) || argVals.Any(v => v.IsClosureTainted(state))),
                    extOrigins);
            }

            if (call.Instance is not null &&
                call.TargetMethod is { Name: "<Clone>$", IsImplicitlyDeclared: true, Parameters.Length: 0 })
            {
                bool cloneTainted = instVal.IsTainted(state);
                bool cloneClosure = instVal.IsClosureTainted(state);
                CheckRecordCopyConstructor(call.Type, instVal, cloneTainted, cloneClosure, state);
                if (instVal.Origins is not null)
                    LinkOriginsToAlloc(instVal.Origins, call, state);
                if (cloneTainted || state.TaintedAllocs.Contains(call)) { cloneTainted = true; state.TaintedAllocs.Add(call); }
                if (cloneClosure || state.ClosureAllocs.Contains(call)) { cloneClosure = true; state.ClosureAllocs.Add(call); }
                return new EvalResult(cloneTainted, cloneClosure, new HashSet<Origin> { Origin.Alloc(call) });
            }

            CallbackFlow recvFlow = CallbackFlow.None;
            if (call.Instance is not null && instVal.IsTainted(state))
            {
                recvFlow = AnalyzeReceiverCallbackFlow(_compilation, call.TargetMethod, _path, instVal.IsClosureTainted(state));
                if (recvFlow == CallbackFlow.Escaped) _escaped = true;
            }

            bool isCtorChain = _method.MethodKind == MethodKind.Constructor && call.TargetMethod.MethodKind == MethodKind.Constructor;
            AnalyzeCallArguments(ordered, argVals, isCtorChain, state, out bool argRetTaint, out bool argRetClosure,
                out var argForwardsTaint, out var argForwardsClosure);

            bool recvForwards = recvFlow != CallbackFlow.None;
            ApplyRefOutArguments(ordered, argVals, argTargets, recvForwards, recvForwards && instVal.IsClosureTainted(state),
                keep, state, argForwardsTaint, argForwardsClosure);

            return new EvalResult(
                recvFlow == CallbackFlow.Returned || argRetTaint,
                (call.Instance is not null && instVal.IsClosureTainted(state) && recvFlow == CallbackFlow.Returned) || argRetClosure,
                BuildSameAssemblyCallOrigins(call.Type, instVal, argVals));
        }

        private static IParameterSymbol? ResolveAccessorParameter(IParameterSymbol? param, IMethodSymbol? accessor)
        {
            if (param is null) return null;
            if (accessor is not null && (uint)param.Ordinal < (uint)accessor.Parameters.Length)
                return accessor.Parameters[param.Ordinal];
            return param;
        }

        private void AnalyzeCallArguments(
            IReadOnlyList<IArgumentOperation> ordered,
            EvalResult[] argVals,
            bool isCtorChain,
            TaintState state,
            out bool argRetTaint,
            out bool argRetClosure,
            out bool[] argForwardsTaint,
            out bool[] argForwardsClosure,
            IMethodSymbol? accessor = null)
        {
            argRetTaint = false;
            argRetClosure = false;
            argForwardsTaint = new bool[ordered.Count];
            argForwardsClosure = new bool[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ResolveAccessorParameter(ordered[i].Parameter, accessor) is not { } p) continue;
                var av = argVals[i];
                if (HasAllocOrigin(av.Origins) &&
                    AnalyzeCallbackFlow(_compilation, p, _path) == CallbackFlow.Escaped &&
                    MarkOriginsEscaped(av.Origins!, state))
                    _escaped = true;
                if (av.IsTainted(state))
                {
                    bool avClosure = av.IsClosureTainted(state);
                    var pf = AnalyzeCallbackFlow(_compilation, p, _path, avClosure);
                    if (pf != CallbackFlow.None)
                    {
                        argForwardsTaint[i] = true;
                        if (avClosure) argForwardsClosure[i] = true;
                    }
                    if (pf == CallbackFlow.Escaped) _escaped = true;
                    else if (pf == CallbackFlow.Returned)
                    {
                        argRetTaint = true;
                        if (avClosure) argRetClosure = true;
                        if (isCtorChain)
                        {
                            _returned = true;
                            state.ThisTainted = true;
                            if (avClosure) state.ThisClosureTainted = true;
                        }
                    }
                }
            }
        }

        private EvalResult FinishDelegateInvocation(
            IInvocationOperation delCall,
            EvalResult instVal,
            IReadOnlyList<IArgumentOperation> ordered,
            EvalResult[] argVals,
            TargetInfo[] argTargets,
            TaintState state,
            bool keep)
        {
            bool argRetTaint = false, argRetClosure = false;
            var argForwardsTaint = new bool[ordered.Count];
            var argForwardsClosure = new bool[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].Parameter is not { } p) continue;
                var av = argVals[i];
                if (HasAllocOrigin(av.Origins) &&
                    AnalyzeIndirectDelegateCall(_compilation, delCall.Instance, p.Ordinal, _path, captures: _captures) == CallbackFlow.Escaped &&
                    MarkOriginsEscaped(av.Origins!, state))
                    _escaped = true;
                if (av.IsTainted(state))
                {
                    bool avClosure = av.IsClosureTainted(state);
                    var df = AnalyzeIndirectDelegateCall(_compilation, delCall.Instance, p.Ordinal, _path, avClosure, _captures);
                    if (df != CallbackFlow.None)
                    {
                        argForwardsTaint[i] = true;
                        if (avClosure) argForwardsClosure[i] = true;
                    }
                    if (df == CallbackFlow.Escaped) _escaped = true;
                    else if (df == CallbackFlow.Returned)
                    {
                        argRetTaint = true;
                        if (avClosure) argRetClosure = true;
                    }
                }
            }

            bool instClosure = instVal.IsClosureTainted(state);
            ApplyRefOutArguments(ordered, argVals, argTargets, instClosure, instClosure, keep, state,
                argForwardsTaint, argForwardsClosure);

            if (TryResolveDelegateOperations(_compilation, delCall.Instance, new HashSet<ISymbol>(SymbolEqualityComparer.Default), out var dOps, _captures))
            {
                foreach (IOperation dOp in dOps)
                {
                    if (!_activeSubGraphs.Add(dOp.Syntax))
                        continue;
                    try
                    {
                        if (TryGetAnonymousTarget(dOp) is var (anonSyntax, anonSym) && IsContainedInMethod(anonSym, _method))
                            FlowSubGraph(anonSyntax, anonSym, ordered, argVals, state);
                        else if (dOp is IMethodReferenceOperation { Instance: { } boundInst } methodRef &&
                            SymbolEqualityComparer.Default.Equals(methodRef.Method.ContainingAssembly, _compilation.Assembly))
                        {
                            var boundRecv = Eval(boundInst, state.Clone(), keep: true);
                            if (boundRecv.IsTainted(state) &&
                                AnalyzeReceiverCallbackFlow(_compilation, methodRef.Method, _path, boundRecv.IsClosureTainted(state)) == CallbackFlow.Escaped)
                                _escaped = true;
                        }
                    }
                    finally
                    {
                        _activeSubGraphs.Remove(dOp.Syntax);
                    }
                }
            }
            else if (instClosure)
            {
                _escaped = true;
            }

            bool canHold = CanHoldCallback(delCall.Type);
            return new EvalResult(
                (canHold && instClosure) || argRetTaint,
                (canHold && instClosure) || argRetClosure,
                CanHoldMutableOrigins(delCall.Type) ? BuildSameAssemblyCallOrigins(delCall.Type, instClosure ? instVal : EvalResult.Clean, argVals) : null);
        }

        private bool AnalyzeCapturedClosure(SyntaxNode anonSyntax, IMethodSymbol anonSym, TaintState state)
        {
            if (!_activeClosureChecks.Add(anonSyntax))
                return false;
            try
            {
                var entry = GetOrCreateSubGraph(anonSyntax, anonSym);
                if (entry.Graph is not { } subGraph)
                    return true;

                var subState = state.Clone(includeCaptures: false);
                foreach (var param in anonSym.Parameters)
                {
                    subState.Symbols.Remove(param);
                    subState.ClosureSymbols.Remove(param);
                    if (CanHoldMutableOrigins(param.Type))
                        subState.VarOrigins[param] = new HashSet<Origin> { Origin.External };
                    else
                        subState.VarOrigins.Remove(param);
                }
                MarkAllKnownAllocsEscaped(subState);

                var subRunner = new CallbackFlowRunner(
                    _compilation,
                    anonSym,
                    taintThis: false,
                    graph: subGraph,
                    _path,
                    _activeClosureChecks);
                subRunner._captures = entry.Captures;
                return subRunner.RunWithInitialState(subState) != CallbackFlow.None;
            }
            finally
            {
                _activeClosureChecks.Remove(anonSyntax);
            }
        }

        private static void MarkAllKnownAllocsEscaped(TaintState state)
        {
            foreach (var set in state.VarOrigins.Values)
                foreach (var o in set)
                    if (o.Site is { } site)
                        state.EscapedAllocs.Add(site);
            foreach (var set in state.RefTargetOrigins.Values)
                foreach (var o in set)
                    if (o.Site is { } site)
                        state.EscapedAllocs.Add(site);
            state.EscapedAllocs.UnionWith(state.TaintedAllocs);
            state.EscapedAllocs.UnionWith(state.CtorAllocs);
            state.EscapedAllocs.UnionWith(state.ExternalContentAllocs);
            foreach (var site in state.LinkedAllocs.Keys)
                state.EscapedAllocs.Add(site);
        }

        private (ControlFlowGraph? Graph, Dictionary<CaptureId, List<IOperation>> Captures) GetOrCreateSubGraph(
            SyntaxNode syntax,
            IMethodSymbol symbol)
        {
            if (!_subGraphs.TryGetValue(syntax, out var entry))
            {
                var created = TryCreateControlFlowGraph(_compilation.GetSemanticModel(syntax.SyntaxTree), syntax, symbol);
                var subCaptures = new Dictionary<CaptureId, List<IOperation>>();
                if (created is not null)
                {
                    foreach (var block in created.Blocks)
                    {
                        foreach (var op in block.Operations) CollectCaptures(op, subCaptures);
                        CollectCaptures(block.BranchValue, subCaptures);
                    }
                }
                entry = (created, subCaptures);
                _subGraphs[syntax] = entry;
            }
            return entry;
        }

        private void FlowSubGraph(
            SyntaxNode syntax,
            IMethodSymbol symbol,
            IReadOnlyList<IArgumentOperation> ordered,
            EvalResult[] argVals,
            TaintState state)
        {
            var entry = GetOrCreateSubGraph(syntax, symbol);
            if (entry.Graph is not { } subGraph)
                return;

            var prevCaptures = _captures;
            _captures = entry.Captures;
            try
            {
                var subState = state.Clone(includeCaptures: false);
                for (int i = 0; i < ordered.Count; i++)
                {
                    if (ordered[i].Parameter is { } invokeParam &&
                        (uint)invokeParam.Ordinal < (uint)symbol.Parameters.Length)
                    {
                        IParameterSymbol subParam = symbol.Parameters[invokeParam.Ordinal];
                        EvalResult av = argVals[i];
                        SetSymbol(subParam, av.IsTainted(state), av.IsClosureTainted(state), keep: false, subState);
                        if (av.Origins is { Count: > 0 })
                            SetSymbolOrigins(subParam, av.Origins, keep: false, subState);
                        else if (CanHoldMutableOrigins(subParam.Type))
                            subState.VarOrigins[subParam] = new HashSet<Origin> { Origin.External };
                    }
                }
                while (true)
                {
                    var next = subState.Clone();
                    foreach (var block in subGraph.Blocks)
                    {
                        if (!block.IsReachable) continue;
                        foreach (var op in block.Operations)
                        {
                            Eval(op, next, keep: true);
                            if (_escaped) break;
                        }
                        if (!_escaped && block.BranchValue is not null) Eval(block.BranchValue, next, keep: true);
                        if (_escaped) break;
                    }
                    if (_escaped || !subState.MergeFrom(next))
                        break;
                }
                state.MergeFrom(subState, includeCaptures: false);
            }
            finally
            {
                _captures = prevCaptures;
            }
        }

        private EvalResult EvalSwitchExpression(ISwitchExpressionOperation switchExpr, TaintState state, bool keep)
        {
            var scrutinee = Eval(switchExpr.Value, state, keep);
            EvalResult merged = EvalResult.Clean;
            foreach (var arm in switchExpr.Arms)
            {
                var armState = state.Clone();
                BindPattern(arm.Pattern, scrutinee, armState);
                if (arm.Guard is not null)
                    Eval(arm.Guard, armState, keep: true);
                var armVal = Eval(arm.Value, armState, keep: true);
                state.MergeFrom(armState);
                merged = MergeEvalResults(merged, armVal, switchExpr.Type, state);
            }
            return merged;
        }

        private void BindPattern(IPatternOperation pattern, EvalResult value, TaintState state)
        {
            switch (pattern)
            {
                case IDeclarationPatternOperation decl:
                    BindPatternSymbol(decl.DeclaredSymbol, value, state);
                    break;
                case IRecursivePatternOperation rec:
                    BindPatternSymbol(rec.DeclaredSymbol, value, state);
                    bool customDeconstruct = false;
                    if (rec.DeconstructSymbol is IMethodSymbol deconstruct &&
                        SymbolEqualityComparer.Default.Equals(deconstruct.ContainingAssembly, _compilation.Assembly))
                    {
                        customDeconstruct = !deconstruct.IsImplicitlyDeclared;
                        IMethodSymbol deconstructMethod = deconstruct.ReducedFrom ?? deconstruct;
                        if (deconstructMethod.IsStatic && deconstructMethod.Parameters.Length > 0)
                        {
                            var firstParam = deconstructMethod.Parameters[0];
                            if (HasAllocOrigin(value.Origins) &&
                                AnalyzeCallbackFlow(_compilation, firstParam, _path) == CallbackFlow.Escaped &&
                                MarkOriginsEscaped(value.Origins!, state))
                                _escaped = true;
                            if (value.IsTainted(state) &&
                                AnalyzeCallbackFlow(_compilation, firstParam, _path, value.IsClosureTainted(state)) == CallbackFlow.Escaped)
                                _escaped = true;
                        }
                        else if (!deconstructMethod.IsStatic && value.IsTainted(state) &&
                            AnalyzeReceiverCallbackFlow(_compilation, deconstructMethod, _path, value.IsClosureTainted(state)) == CallbackFlow.Escaped)
                        {
                            _escaped = true;
                        }
                    }
                    for (int i = 0; i < rec.DeconstructionSubpatterns.Length; i++)
                    {
                        var sub = rec.DeconstructionSubpatterns[i];
                        var subVal = value.Elements is { } elems && elems.Length == rec.DeconstructionSubpatterns.Length
                            ? elems[i]
                            : ProjectPatternValue(value, sub.InputType, state, includeExternal: customDeconstruct);
                        BindPattern(sub, subVal, state);
                    }
                    foreach (var propSub in rec.PropertySubpatterns)
                    {
                        var subVal = EvalPropertySubpatternMember(propSub.Member, value, state);
                        BindPattern(propSub.Pattern, subVal, state);
                    }
                    break;
                case IListPatternOperation listPat:
                    BindPatternSymbol(listPat.DeclaredSymbol, value, state);
                    foreach (var elemPat in listPat.Patterns)
                        BindPattern(elemPat, ProjectPatternValue(value, elemPat.InputType, state), state);
                    break;
                case ISlicePatternOperation slicePat:
                    if (slicePat.Pattern is not null)
                        BindPattern(slicePat.Pattern, value, state);
                    break;
                case IBinaryPatternOperation binPat:
                    BindPattern(binPat.LeftPattern, value, state);
                    BindPattern(binPat.RightPattern, value, state);
                    break;
                case INegatedPatternOperation negPat:
                    BindPattern(negPat.Pattern, value, state);
                    break;
                case IConstantPatternOperation constPat:
                    Eval(constPat.Value, state, keep: true);
                    break;
                case IRelationalPatternOperation relPat:
                    Eval(relPat.Value, state, keep: true);
                    break;
            }
        }

        private static void BindPatternSymbol(ISymbol? symbol, EvalResult value, TaintState state)
        {
            if (symbol is not ILocalSymbol local)
                return;
            SetSymbol(local, value.IsTainted(state), value.IsClosureTainted(state), keep: true, state);
            if (value.Origins is { Count: > 0 })
                SetSymbolOrigins(local, value.Origins, keep: true, state);
        }

        private EvalResult EvalPropertySubpatternMember(IOperation? member, EvalResult receiver, TaintState state)
        {
            if (member is null)
                return receiver;

            IOperation? inst = member switch
            {
                IPropertyReferenceOperation p => p.Instance,
                IFieldReferenceOperation f => f.Instance,
                _ => null
            };
            if (inst is IPropertyReferenceOperation or IFieldReferenceOperation)
                receiver = EvalPropertySubpatternMember(inst, receiver, state);

            if (member is IPropertyReferenceOperation prop &&
                prop.Property.GetMethod is { } getter &&
                !IsAutoPropertyAccessor(getter) &&
                SymbolEqualityComparer.Default.Equals(getter.ContainingAssembly, _compilation.Assembly))
            {
                CallbackFlow rf = CallbackFlow.None;
                if (receiver.IsTainted(state))
                {
                    rf = AnalyzeReceiverCallbackFlow(_compilation, getter, _path, receiver.IsClosureTainted(state));
                    if (rf == CallbackFlow.Escaped) _escaped = true;
                }
                HashSet<Origin>? customOrigins = null;
                if (CanHoldMutableOrigins(prop.Type))
                {
                    customOrigins = new HashSet<Origin> { Origin.External };
                    AddAllocOrigins(receiver.Origins, customOrigins);
                }
                return new EvalResult(
                    rf == CallbackFlow.Returned,
                    receiver.IsClosureTainted(state) && rf == CallbackFlow.Returned,
                    customOrigins);
            }

            ITypeSymbol? recvType = inst?.Type ?? (member as IMemberReferenceOperation)?.Member.ContainingType;
            return ProjectPatternValue(receiver, member.Type, state, isValueReceiver: recvType?.IsValueType == true);
        }

        private static EvalResult ProjectPatternValue(
            EvalResult value,
            ITypeSymbol? targetType,
            TaintState state,
            bool includeExternal = false,
            bool isValueReceiver = false)
        {
            bool canHold = CanHoldCallback(targetType);
            HashSet<Origin>? origins = null;
            if (CanHoldMutableOrigins(targetType))
            {
                origins = ReadMemberOrigins(value.Origins, state);
                if (includeExternal || (isValueReceiver && origins.Count == 0))
                    origins.Add(Origin.External);
            }
            return new EvalResult(
                canHold && value.IsTainted(state),
                canHold && value.IsClosureTainted(state),
                origins);
        }

        private static EvalResult MergeEvalResults(EvalResult a, EvalResult b, ITypeSymbol? type, TaintState state)
        {
            HashSet<Origin>? origins = null;
            if (CanHoldMutableOrigins(type) && (a.Origins is { Count: > 0 } || b.Origins is { Count: > 0 }))
            {
                origins = new HashSet<Origin>();
                if (a.Origins is not null) origins.UnionWith(a.Origins);
                if (b.Origins is not null) origins.UnionWith(b.Origins);
            }
            return new EvalResult(
                a.IsTainted(state) || b.IsTainted(state),
                a.IsClosureTainted(state) || b.IsClosureTainted(state),
                origins);
        }

        private void EvaluateArguments(
            ImmutableArray<IArgumentOperation> arguments,
            TaintState state,
            bool keep,
            out IReadOnlyList<IArgumentOperation> ordered,
            out EvalResult[] vals,
            out TargetInfo[] targets)
        {
            ordered = arguments.Length <= 1
                ? arguments
                : arguments.OrderBy(a => a.IsImplicit ? int.MaxValue : a.Syntax.SpanStart).ToArray();
            vals = new EvalResult[ordered.Count];
            targets = new TargetInfo[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                var arg = ordered[i];
                RefKind refKind = arg.Parameter?.RefKind ?? RefKind.None;
                if (refKind == RefKind.Out)
                {
                    targets[i] = EvalTarget(arg.Value, state, keep);
                    vals[i] = EvalResult.Clean;
                }
                else if (refKind == RefKind.Ref)
                {
                    targets[i] = EvalTarget(arg.Value, state, keep);
                    vals[i] = ReadTargetValue(targets[i], state);
                }
                else
                {
                    vals[i] = Eval(arg.Value, state, keep);
                }
            }
        }

        private void ApplyRefOutArguments(
            IReadOnlyList<IArgumentOperation> ordered,
            EvalResult[] vals,
            TargetInfo[] targets,
            bool recvForwardsTaint,
            bool recvForwardsClosure,
            bool keep,
            TaintState state,
            bool[]? argForwardsTaint = null,
            bool[]? argForwardsClosure = null)
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                RefKind refKind = ordered[i].Parameter?.RefKind ?? RefKind.None;
                if (refKind is not (RefKind.Ref or RefKind.Out))
                    continue;
                bool otherTaint = recvForwardsTaint, otherClosure = recvForwardsClosure;
                for (int j = 0; j < ordered.Count; j++)
                {
                    if (j == i) continue;
                    if (argForwardsTaint is not null ? argForwardsTaint[j] : vals[j].IsTainted(state))
                        otherTaint = true;
                    if (argForwardsClosure is not null ? argForwardsClosure[j] : vals[j].IsClosureTainted(state))
                        otherClosure = true;
                }
                bool outTainted = otherTaint || (refKind == RefKind.Ref && vals[i].IsTainted(state));
                bool outClosure = otherClosure || (refKind == RefKind.Ref && vals[i].IsClosureTainted(state));
                var outRes = new EvalResult(outTainted, outClosure,
                    CanHoldMutableOrigins(targets[i].Operation?.Type) ? new HashSet<Origin> { Origin.External } : null);
                ApplyStoreResult(targets[i], outRes, keep || refKind == RefKind.Ref, state);
            }
        }

        private TargetInfo EvalTarget(IOperation? target, TaintState state, bool keep, HashSet<CaptureId>? seenCaptures = null)
        {
            switch (target)
            {
                case IFieldReferenceOperation field:
                    return new TargetInfo(field, field.Instance is not null ? Eval(field.Instance, state, keep) : EvalResult.Clean);
                case IPropertyReferenceOperation prop:
                    {
                        var recv = prop.Instance is not null ? Eval(prop.Instance, state, keep) : EvalResult.Clean;
                        EvaluateArguments(prop.Arguments, state, keep, out var ordered, out var argVals, out _);
                        return new TargetInfo(prop, recv, ordered, argVals);
                    }
                case IArrayElementReferenceOperation elem:
                    {
                        var arr = Eval(elem.ArrayReference, state, keep);
                        foreach (var idx in elem.Indices)
                            Eval(idx, state, keep);
                        return new TargetInfo(elem, arr);
                    }
                case ITupleOperation tuple:
                    {
                        var elems = new TargetInfo[tuple.Elements.Length];
                        for (int i = 0; i < tuple.Elements.Length; i++)
                            elems[i] = EvalTarget(tuple.Elements[i], state, keep, seenCaptures);
                        return new TargetInfo(tuple, EvalResult.Clean, tupleElements: elems);
                    }
                case IConversionOperation conv:
                    return EvalTarget(conv.Operand, state, keep, seenCaptures);
                case IDeclarationExpressionOperation decl:
                    return EvalTarget(decl.Expression, state, keep, seenCaptures);
                case IFlowCaptureReferenceOperation capRef:
                    return EvalCapturedTarget(capRef, state, seenCaptures);
                default:
                    return new TargetInfo(target, EvalResult.Clean);
            }
        }

        private TargetInfo EvalCapturedTarget(IFlowCaptureReferenceOperation capRef, TaintState state, HashSet<CaptureId>? seenCaptures)
        {
            if (!_captures.TryGetValue(capRef.Id, out var captured) || captured.Count == 0)
                return new TargetInfo(capRef, EvalResult.Clean);

            seenCaptures ??= new HashSet<CaptureId>();
            if (!seenCaptures.Add(capRef.Id))
                return new TargetInfo(capRef, EvalResult.Clean);

            try
            {
                if (captured.Count == 1)
                    return EvalTarget(captured[0], state, keep: true, seenCaptures);

                var alts = new TargetInfo[captured.Count];
                for (int i = 0; i < captured.Count; i++)
                    alts[i] = EvalTarget(captured[i], state, keep: true, seenCaptures);
                return new TargetInfo(capRef, EvalResult.Clean, alternatives: alts);
            }
            finally
            {
                seenCaptures.Remove(capRef.Id);
            }
        }

        private EvalResult ReadTargetValue(TargetInfo target, TaintState state)
        {
            if (target.Alternatives is { } alts)
            {
                EvalResult merged = EvalResult.Clean;
                foreach (var alt in alts)
                    merged = MergeEvalResults(merged, ReadTargetValue(alt, state), target.Operation?.Type, state);
                return merged;
            }
            if (target.Operation is ILocalReferenceOperation or IParameterReferenceOperation or IFlowCaptureReferenceOperation)
                return Eval(target.Operation, state, keep: true);
            if (target.Operation is IPropertyReferenceOperation propTarget &&
                propTarget.Property.GetMethod is { } getter &&
                !IsAutoPropertyAccessor(getter) &&
                SymbolEqualityComparer.Default.Equals(getter.ContainingAssembly, _compilation.Assembly))
            {
                CallbackFlow rf = CallbackFlow.None;
                if (propTarget.Instance is not null && target.Receiver.IsTainted(state))
                {
                    rf = AnalyzeReceiverCallbackFlow(_compilation, getter, _path, target.Receiver.IsClosureTainted(state));
                    if (rf == CallbackFlow.Escaped) _escaped = true;
                }
                bool argRetTaint = false, argRetClosure = false;
                if (target.OrderedArguments is { } orderedArgs && target.Arguments is { } argVals)
                    AnalyzeCallArguments(orderedArgs, argVals, isCtorChain: false, state, out argRetTaint, out argRetClosure,
                        out _, out _, accessor: getter);
                HashSet<Origin>? customOrigins = null;
                if (CanHoldMutableOrigins(propTarget.Type))
                {
                    customOrigins = new HashSet<Origin> { Origin.External };
                    AddAllocOrigins(target.Receiver.Origins, customOrigins);
                }
                return new EvalResult(
                    rf == CallbackFlow.Returned || argRetTaint,
                    (target.Receiver.IsClosureTainted(state) && rf == CallbackFlow.Returned) || argRetClosure,
                    customOrigins);
            }
            bool canHold = CanHoldCallback(target.Operation?.Type);
            return new EvalResult(
                canHold && target.Receiver.IsTainted(state),
                canHold && target.Receiver.IsClosureTainted(state),
                CanHoldMutableOrigins(target.Operation?.Type) ? ReadMemberOrigins(target.Receiver.Origins, state) : null);
        }

        private void ApplyStoreResult(TargetInfo target, EvalResult rhs, bool keep, TaintState state)
        {
            if (target.Alternatives is { } alts)
            {
                foreach (var alt in alts)
                    ApplyStoreResult(alt, rhs, keep: true, state);
                return;
            }
            bool rhsTainted = rhs.IsTainted(state);
            bool rhsClosure = rhs.IsClosureTainted(state);
            var rhsOrigins = rhs.GetOriginsOrEmpty();

            if (target.Operation is IPropertyReferenceOperation propTarget)
            {
                if (target.OrderedArguments is { } orderedArgs && target.Arguments is { } idxVals)
                {
                    IMethodSymbol? setter = propTarget.Property.SetMethod;
                    bool sameAssembly = setter is not null &&
                        SymbolEqualityComparer.Default.Equals(setter.ContainingAssembly, _compilation.Assembly);
                    for (int i = 0; i < orderedArgs.Count && i < idxVals.Length; i++)
                    {
                        var av = idxVals[i];
                        if (sameAssembly)
                        {
                            if (ResolveAccessorParameter(orderedArgs[i].Parameter, setter) is not { } idxParam)
                                continue;
                            if (HasAllocOrigin(av.Origins) &&
                                AnalyzeCallbackFlow(_compilation, idxParam, _path) == CallbackFlow.Escaped &&
                                MarkOriginsEscaped(av.Origins!, state))
                                _escaped = true;
                            if (av.IsTainted(state))
                            {
                                bool avClosure = av.IsClosureTainted(state);
                                var flow = AnalyzeCallbackFlow(_compilation, idxParam, _path, avClosure);
                                if (flow == CallbackFlow.Escaped ||
                                    flow == CallbackFlow.Returned &&
                                    (propTarget.Instance is null ||
                                     TaintReceiver(propTarget.Instance, target.Receiver.GetOriginsOrEmpty(), avClosure, state)))
                                    _escaped = true;
                            }
                        }
                        else if (propTarget.Instance is not null)
                        {
                            if (av.Origins is { Count: > 0 } &&
                                ConnectOrigins(target.Receiver.GetOriginsOrEmpty(), av.Origins, state))
                                _escaped = true;
                            if (av.IsTainted(state) &&
                                TaintReceiver(propTarget.Instance, target.Receiver.GetOriginsOrEmpty(), av.IsClosureTainted(state), state))
                                _escaped = true;
                        }
                    }
                }
                if (propTarget.Instance is not null &&
                    propTarget.Property.SetMethod is { } customSetter &&
                    !IsAutoPropertyAccessor(customSetter) &&
                    SymbolEqualityComparer.Default.Equals(customSetter.ContainingAssembly, _compilation.Assembly) &&
                    target.Receiver.IsTainted(state) &&
                    AnalyzeReceiverCallbackFlow(_compilation, customSetter, _path, target.Receiver.IsClosureTainted(state)) == CallbackFlow.Escaped)
                    _escaped = true;
            }

            if (PropagateStoreOrigins(target, rhsOrigins, state)) _escaped = true;
            if (rhsTainted && RecordTargetEscape(target, rhsClosure, state)) _escaped = true;
            UpdateTarget(target.Operation, rhsTainted, rhsClosure, rhsOrigins, keep, state);
        }

        private void ApplyDeconstruction(TargetInfo target, EvalResult rhs, bool keep, TaintState state)
        {
            if (target.TupleElements is { } targets)
            {
                for (int i = 0; i < targets.Length; i++)
                    ApplyDeconstruction(targets[i], rhs.Elements is { } vals && vals.Length == targets.Length ? vals[i] : rhs, keep, state);
                return;
            }
            ApplyStoreResult(target, rhs, keep, state);
        }

        private bool RecordTargetEscape(TargetInfo target, bool closureTainted, TaintState state)
        {
            switch (target.Operation)
            {
                case IFieldReferenceOperation field:
                    return field.Field.IsStatic || field.Instance is null ||
                        TaintReceiver(field.Instance, target.Receiver.GetOriginsOrEmpty(), closureTainted, state);
                case IPropertyReferenceOperation prop:
                    if (prop.Property.IsStatic || prop.Instance is null)
                        return true;
                    CallbackFlow setterFlow = prop.Property.SetMethod is { } setter
                        ? AnalyzeSetterValueFlow(_compilation, setter, _path, closureTainted)
                        : CallbackFlow.Escaped;
                    return setterFlow == CallbackFlow.Escaped ||
                        setterFlow == CallbackFlow.Returned &&
                        TaintReceiver(prop.Instance, target.Receiver.GetOriginsOrEmpty(), closureTainted, state);
                case IArrayElementReferenceOperation:
                    return TaintOrigins(target.Receiver.GetOriginsOrEmpty(), closureTainted, state);
                case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }:
                case IParameterReferenceOperation pPrimary when IsCapturedPrimaryConstructorParameter(pPrimary.Parameter):
                    if (!_selfTracked) return true;
                    if (_selfReturns) _returned = true;
                    state.ThisTainted = true;
                    if (closureTainted) state.ThisClosureTainted = true;
                    return false;
                case IParameterReferenceOperation p:
                    return !IsContainedInMethod(p.Parameter, _method) ||
                        p.Parameter.RefKind is RefKind.Ref or RefKind.Out &&
                        SymbolEqualityComparer.Default.Equals(p.Parameter.ContainingSymbol, _method);
                case ILocalReferenceOperation local:
                    {
                        if (state.ExternalRefAliases.Contains(local.Local))
                            return true;
                        if (state.CtorFieldRefAliases.Contains(local.Local) ||
                            Storage(local.Local, state).Any(t => t is IParameterSymbol tp && IsCapturedPrimaryConstructorParameter(tp)))
                        {
                            if (_selfReturns) _returned = true;
                            state.ThisTainted = true;
                            if (closureTainted) state.ThisClosureTainted = true;
                        }
                        if (state.RefTargetOrigins.TryGetValue(local.Local, out var refOrigins) &&
                            TaintOrigins(refOrigins, closureTainted, state))
                            return true;
                        if (Storage(local.Local, state).Any(t =>
                            !IsContainedInMethod(t, _method) &&
                            !(t is IParameterSymbol tp && IsCapturedPrimaryConstructorParameter(tp)) ||
                            t is IParameterSymbol { RefKind: RefKind.Ref or RefKind.Out } p &&
                            SymbolEqualityComparer.Default.Equals(p.ContainingSymbol, _method)))
                            return true;
                        return false;
                    }
                default:
                    return false;
            }
        }

        private IOperation? Unwrap(IOperation? value)
        {
            HashSet<CaptureId>? seen = null;
            while (value is IFlowCaptureReferenceOperation reference &&
                   _captures.TryGetValue(reference.Id, out var captured) &&
                   captured.Count == 1 &&
                   (seen ??= new HashSet<CaptureId>()).Add(reference.Id))
                value = captured[0];
            return value;
        }

        private bool CapturesTaintedSymbol(SyntaxNode anonSyntax, TaintState state)
        {
            if (_compilation.GetSemanticModel(anonSyntax.SyntaxTree).GetOperation(anonSyntax) is not IAnonymousFunctionOperation anon)
                return false;
            foreach (IOperation desc in anon.Body.DescendantsAndSelf())
            {
                if (desc is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } && state.ThisTainted)
                    return true;
                if (desc is IParameterReferenceOperation p &&
                    (IsSymbolTainted(p.Parameter, state) || IsCapturedPrimaryConstructorParameter(p.Parameter) && state.ThisTainted))
                    return true;
                if (desc is ILocalReferenceOperation l && Storage(l.Local, state).Any(s => IsSymbolTainted(s, state)))
                    return true;
            }
            return false;
        }
    }
}
