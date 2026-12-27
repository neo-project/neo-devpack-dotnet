// Copyright (C) 2015-2026 The Neo Project.
//
// LambdaExpression.Forwarding.Origins.cs file belongs to the neo project and is free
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
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private enum OriginKind : byte
    {
        External,
        Self,
        Alloc
    }

    private readonly struct Origin : IEquatable<Origin>
    {
        public static Origin External => new(OriginKind.External, null);
        public static Origin Self => new(OriginKind.Self, null);
        public static Origin Alloc(IOperation site) => new(OriginKind.Alloc, site);

        public OriginKind Kind { get; }
        public IOperation? Site { get; }

        private Origin(OriginKind kind, IOperation? site)
        {
            Kind = kind;
            Site = site;
        }

        public bool Equals(Origin other) =>
            Kind == other.Kind && ReferenceEquals(Site, other.Site);

        public override int GetHashCode() =>
            HashCode.Combine((int)Kind, Site is null ? 0 : RuntimeHelpers.GetHashCode(Site));
    }

    private sealed partial class CallbackFlowRunner
    {
        private static bool HasAllocOrigin(HashSet<Origin>? origins) =>
            origins is not null && origins.Any(o => o.Site is not null);

        private static bool HasAllocIn(IEnumerable<Origin> origins, HashSet<IOperation> set)
        {
            foreach (var origin in origins)
                if (origin.Site is { } site && set.Contains(site))
                    return true;
            return false;
        }

        private static void AddAllocOrigins(HashSet<Origin>? source, HashSet<Origin> sink)
        {
            if (source is null) return;
            foreach (var origin in source)
                if (origin.Site is not null)
                    sink.Add(origin);
        }

        private static HashSet<Origin>? BuildSameAssemblyCallOrigins(ITypeSymbol? returnType, EvalResult instVal, EvalResult[] argVals)
        {
            if (!CanHoldMutableOrigins(returnType))
                return null;
            var origins = new HashSet<Origin> { Origin.External };
            AddAllocOrigins(instVal.Origins, origins);
            foreach (var av in argVals)
                AddAllocOrigins(av.Origins, origins);
            return origins;
        }

        private static HashSet<Origin> ReadMemberOrigins(HashSet<Origin>? containerOrigins, TaintState state)
        {
            var origins = containerOrigins is not null ? new HashSet<Origin>(containerOrigins) : new HashSet<Origin>();
            if (HasAllocIn(origins, state.ExternalContentAllocs))
                origins.Add(Origin.External);
            return origins;
        }

        private bool PropagateStoreOrigins(TargetInfo target, HashSet<Origin> valOrigins, TaintState state)
        {
            if (valOrigins.Count == 0)
                return false;

            switch (target.Operation)
            {
                case IFieldReferenceOperation field:
                    if (field.Field.IsStatic || field.Instance is null)
                        return MarkOriginsEscaped(valOrigins, state);
                    if (field.Instance.Type is { IsValueType: true })
                        return PropagateOriginsToValueReceiver(field.Instance, valOrigins, state);
                    if (_method.MethodKind == MethodKind.Constructor &&
                        Unwrap(field.Instance) is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } &&
                        valOrigins.Contains(Origin.External))
                    {
                        state.ExternalCtorFields.Add(field.Field.OriginalDefinition);
                    }
                    return ConnectOrigins(target.Receiver.GetOriginsOrEmpty(), valOrigins, state);
                case IPropertyReferenceOperation prop:
                    if (prop.Property.IsStatic || prop.Instance is null)
                        return MarkOriginsEscaped(valOrigins, state);
                    if (prop.Property.SetMethod is { } setter &&
                        SymbolEqualityComparer.Default.Equals(setter.ContainingAssembly, _compilation.Assembly) &&
                        AnalyzeSetterValueFlow(_compilation, setter, _path) == CallbackFlow.Escaped)
                    {
                        return MarkOriginsEscaped(valOrigins, state);
                    }
                    if (prop.Instance.Type is { IsValueType: true })
                        return PropagateOriginsToValueReceiver(prop.Instance, valOrigins, state);
                    return ConnectOrigins(target.Receiver.GetOriginsOrEmpty(), valOrigins, state);
                case IArrayElementReferenceOperation:
                    return ConnectOrigins(target.Receiver.GetOriginsOrEmpty(), valOrigins, state);
                case ILocalReferenceOperation local:
                    {
                        bool escaped = false;
                        if (state.ExternalRefAliases.Contains(local.Local) ||
                            Storage(local.Local, state).Any(t =>
                                !IsContainedInMethod(t, _method) &&
                                !(t is IParameterSymbol tp && IsCapturedPrimaryConstructorParameter(tp)) ||
                                t is IParameterSymbol { RefKind: RefKind.Ref or RefKind.Out } p &&
                                SymbolEqualityComparer.Default.Equals(p.ContainingSymbol, _method)))
                            escaped |= MarkOriginsEscaped(valOrigins, state);
                        if (state.CtorFieldRefAliases.Contains(local.Local) ||
                            Storage(local.Local, state).Any(t => t is IParameterSymbol tp && IsCapturedPrimaryConstructorParameter(tp)))
                            MarkOriginsCtor(valOrigins, state);
                        if (state.RefTargetOrigins.TryGetValue(local.Local, out var refOrigins))
                            escaped |= ConnectOrigins(refOrigins, valOrigins, state);
                        return escaped;
                    }
                case IParameterReferenceOperation p when IsCapturedPrimaryConstructorParameter(p.Parameter):
                    MarkOriginsCtor(valOrigins, state);
                    return false;
                case IParameterReferenceOperation p when !IsContainedInMethod(p.Parameter, _method) ||
                    p.Parameter.RefKind is RefKind.Ref or RefKind.Out &&
                    SymbolEqualityComparer.Default.Equals(p.Parameter.ContainingSymbol, _method):
                    return MarkOriginsEscaped(valOrigins, state);
                default:
                    return false;
            }
        }

        private bool PropagateOriginsToValueReceiver(
            IOperation receiver,
            HashSet<Origin> valOrigins,
            TaintState state,
            HashSet<CaptureId>? seenCaptures = null)
        {
            while (receiver is IConversionOperation { Conversion.IsUserDefined: false } conv)
                receiver = conv.Operand;

            if (receiver is IFlowCaptureReferenceOperation capRef)
            {
                RecordCaptureOrigins(capRef.Id, valOrigins, state);
                if (_captures.TryGetValue(capRef.Id, out var capOps) &&
                    (seenCaptures ??= new HashSet<CaptureId>()).Add(capRef.Id))
                {
                    try
                    {
                        foreach (var capOp in capOps)
                        {
                            IOperation? unwrapped = capOp;
                            while (unwrapped is IConversionOperation { Conversion.IsUserDefined: false } c)
                                unwrapped = c.Operand;
                            if (unwrapped is not (null or IObjectCreationOperation or IWithOperation or IDefaultValueOperation) &&
                                PropagateOriginsToValueReceiver(unwrapped, valOrigins, state, seenCaptures))
                                return true;
                        }
                    }
                    finally
                    {
                        seenCaptures.Remove(capRef.Id);
                    }
                }
                return false;
            }

            if (receiver.Type?.IsValueType != true)
                return ConnectOrigins(Eval(receiver, state.Clone(), keep: true).GetOriginsOrEmpty(), valOrigins, state);
            if (receiver is IFieldReferenceOperation { Field.IsStatic: false, Instance: { } innerInst })
                return PropagateOriginsToValueReceiver(innerInst, valOrigins, state, seenCaptures);
            if (receiver is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } &&
                _implicitReceiver?.Origins is { Count: > 0 } impOrigins)
                return ConnectOrigins(impOrigins, valOrigins, state);

            EvalResult recvVal = receiver is IArrayElementReferenceOperation arrElem
                ? Eval(arrElem.ArrayReference, state.Clone(), keep: true)
                : EvalResult.Clean;
            bool escaped = PropagateStoreOrigins(new TargetInfo(receiver, recvVal), valOrigins, state);
            if (receiver is ILocalReferenceOperation local)
                foreach (var sym in Storage(local.Local, state))
                    SetSymbolOrigins(sym, valOrigins, keep: true, state);
            else if (receiver is IParameterReferenceOperation param)
                SetSymbolOrigins(param.Parameter, valOrigins, keep: true, state);
            return escaped;
        }

        private bool ConnectOrigins(HashSet<Origin> recvOrigins, HashSet<Origin> valOrigins, TaintState state)
        {
            foreach (var r in recvOrigins)
                if (r.Site is { } rSite)
                    LinkOriginsToAlloc(valOrigins, rSite, state);

            var expandedRecv = ExpandOrigins(recvOrigins, state);
            if (expandedRecv.Contains(Origin.External) || HasAllocIn(expandedRecv, state.EscapedAllocs))
                return MarkOriginsEscaped(valOrigins, state);

            if (expandedRecv.Contains(Origin.Self) || HasAllocIn(expandedRecv, state.CtorAllocs))
                MarkOriginsCtor(valOrigins, state);

            return false;
        }

        private static void LinkOriginsToAlloc(HashSet<Origin> origins, IOperation targetAlloc, TaintState state)
        {
            bool hasExternal = origins.Contains(Origin.External);
            bool anyLink = false;
            foreach (var origin in origins)
            {
                if (origin.Site is { } site && !ReferenceEquals(site, targetAlloc))
                {
                    AddAllocLink(site, targetAlloc, state);
                    AddAllocLink(targetAlloc, site, state);
                    anyLink = true;
                }
            }
            if (!anyLink && !hasExternal) return;

            var component = ExpandOrigins(new[] { Origin.Alloc(targetAlloc) }, state);
            bool compTainted = HasAllocIn(component, state.TaintedAllocs);
            bool compClosure = HasAllocIn(component, state.ClosureAllocs);
            bool compEscaped = HasAllocIn(component, state.EscapedAllocs);
            bool compCtor = HasAllocIn(component, state.CtorAllocs);
            bool compExtContent = hasExternal || HasAllocIn(component, state.ExternalContentAllocs);
            if (!compTainted && !compClosure && !compEscaped && !compCtor && !compExtContent) return;

            foreach (var o in component)
            {
                IOperation site = o.Site!;
                if (compTainted) state.TaintedAllocs.Add(site);
                if (compClosure) state.ClosureAllocs.Add(site);
                if (compEscaped) state.EscapedAllocs.Add(site);
                if (compCtor) state.CtorAllocs.Add(site);
                if (compExtContent) state.ExternalContentAllocs.Add(site);
            }
        }

        private static void AddAllocLink(IOperation from, IOperation to, TaintState state)
        {
            if (!state.LinkedAllocs.TryGetValue(from, out var set))
            {
                set = new HashSet<IOperation>(ReferenceEqualityComparer.Instance);
                state.LinkedAllocs[from] = set;
            }
            set.Add(to);
        }

        private static HashSet<Origin> ExpandOrigins(IEnumerable<Origin> origins, TaintState state)
        {
            var result = new HashSet<Origin>();
            var work = new Queue<IOperation>();
            foreach (var origin in origins)
                if (result.Add(origin) && origin.Site is { } site)
                    work.Enqueue(site);

            while (work.Count > 0)
            {
                if (!state.LinkedAllocs.TryGetValue(work.Dequeue(), out var neighbors))
                    continue;
                foreach (var next in neighbors)
                    if (result.Add(Origin.Alloc(next)))
                        work.Enqueue(next);
            }
            return result;
        }

        private static bool MarkOriginsEscaped(HashSet<Origin> origins, TaintState state)
        {
            foreach (var origin in ExpandOrigins(origins, state))
            {
                if (origin.Site is { } site)
                {
                    state.EscapedAllocs.Add(site);
                    if (state.TaintedAllocs.Contains(site))
                        return true;
                }
            }
            return false;
        }

        private void MarkOriginsCtor(HashSet<Origin> origins, TaintState state)
        {
            foreach (var origin in ExpandOrigins(origins, state))
            {
                if (origin.Site is { } site)
                {
                    state.CtorAllocs.Add(site);
                    if (state.TaintedAllocs.Contains(site))
                    {
                        if (_selfReturns) _returned = true;
                        state.ThisTainted = true;
                        if (state.ClosureAllocs.Contains(site))
                            state.ThisClosureTainted = true;
                    }
                }
            }
        }

        private bool TaintOrigins(HashSet<Origin> origins, bool closureTainted, TaintState state)
        {
            var expanded = ExpandOrigins(origins, state);
            if (expanded.Contains(Origin.External) || HasAllocIn(expanded, state.EscapedAllocs))
                return true;

            if (expanded.Contains(Origin.Self) || HasAllocIn(expanded, state.CtorAllocs))
            {
                if (_selfReturns) _returned = true;
                state.ThisTainted = true;
                if (closureTainted) state.ThisClosureTainted = true;
            }

            foreach (var origin in expanded)
            {
                if (origin.Site is { } site)
                {
                    state.TaintedAllocs.Add(site);
                    if (closureTainted) state.ClosureAllocs.Add(site);
                }
            }

            return false;
        }

        private bool TaintReceiver(
            IOperation receiver,
            HashSet<Origin> receiverOrigins,
            bool closureTainted,
            TaintState state,
            HashSet<CaptureId>? seenCaptures = null)
        {
            IOperation current = receiver;
            while (current is IConversionOperation { Conversion.IsUserDefined: false } conv)
                current = conv.Operand;

            if (current is IFlowCaptureReferenceOperation capRef)
            {
                if (current.Type?.IsValueType == true)
                {
                    state.Captures.Add(capRef.Id);
                    if (closureTainted) state.ClosureCaptures.Add(capRef.Id);
                    if (_captures.TryGetValue(capRef.Id, out var capOps) &&
                        (seenCaptures ??= new HashSet<CaptureId>()).Add(capRef.Id))
                    {
                        try
                        {
                            foreach (var capOp in capOps)
                            {
                                IOperation? unwrapped = capOp;
                                while (unwrapped is IConversionOperation { Conversion.IsUserDefined: false } c)
                                    unwrapped = c.Operand;
                                if (unwrapped is null or IObjectCreationOperation or IWithOperation or IDefaultValueOperation)
                                    continue;
                                if (TaintReceiver(unwrapped, Eval(unwrapped, state.Clone(), keep: true).GetOriginsOrEmpty(), closureTainted, state, seenCaptures))
                                    return true;
                            }
                        }
                        finally
                        {
                            seenCaptures.Remove(capRef.Id);
                        }
                    }
                    return false;
                }
                return TaintOrigins(receiverOrigins, closureTainted, state);
            }

            if (current.Type?.IsValueType == true)
            {
                if (current is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver })
                    return TaintOrigins(receiverOrigins, closureTainted, state);
                if (current is IFieldReferenceOperation { Field.IsStatic: false, Instance: { } innerFieldInst })
                {
                    var innerOrigins = innerFieldInst.Type?.IsValueType == true
                        ? new HashSet<Origin>()
                        : Eval(innerFieldInst, state.Clone(), keep: true).GetOriginsOrEmpty();
                    return TaintReceiver(innerFieldInst, innerOrigins, closureTainted, state, seenCaptures);
                }
                if (current is IArrayElementReferenceOperation arrElem)
                    return TaintOrigins(Eval(arrElem.ArrayReference, state.Clone(), keep: true).GetOriginsOrEmpty(), closureTainted, state);
                if (current is IInvocationOperation { TargetMethod.ReturnsByRef: true })
                    return true;
                if (RecordTargetEscape(new TargetInfo(current, EvalResult.Clean), closureTainted, state))
                    return true;
                UpdateTarget(current, tainted: true, closureTainted, origins: null, keep: true, state);
                return false;
            }

            return TaintOrigins(receiverOrigins, closureTainted, state);
        }

        private static void RecordCaptureOrigins(CaptureId id, HashSet<Origin> origins, TaintState state)
        {
            if (!state.CaptureOrigins.TryGetValue(id, out var set))
                state.CaptureOrigins[id] = set = new HashSet<Origin>();
            set.UnionWith(origins);
        }

        private void RecordCaptureTargets(CaptureId id, IOperation? value, TaintState state)
        {
            if (ReferencedSymbol(Unwrap(value)) is { } sym)
            {
                if (!state.Targets.TryGetValue(id, out var set))
                    state.Targets[id] = set = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                set.Add(sym);
            }
        }

        private static void UpdateTarget(IOperation? target, bool tainted, bool closureTainted, HashSet<Origin>? origins, bool keep, TaintState state)
        {
            switch (target)
            {
                case ILocalReferenceOperation local:
                    {
                        var storage = Storage(local.Local, state).ToList();
                        bool multi = storage.Count > 1;
                        foreach (var symbol in storage)
                        {
                            SetSymbol(symbol, tainted, closureTainted, keep || multi, state);
                            if (origins is not null)
                                SetSymbolOrigins(symbol, origins, keep || multi, state);
                        }
                        break;
                    }
                case IParameterReferenceOperation p:
                    SetSymbol(p.Parameter, tainted, closureTainted, keep, state);
                    if (origins is not null)
                        SetSymbolOrigins(p.Parameter, origins, keep, state);
                    break;
            }
        }

        private void BindRef(ILocalSymbol alias, IOperation value, bool keep, TaintState state)
        {
            if (!keep)
            {
                state.RefTargets.Remove(alias);
                state.RefTargetOrigins.Remove(alias);
                state.ExternalRefAliases.Remove(alias);
                state.CtorFieldRefAliases.Remove(alias);
            }

            var resolvedSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            CollectRefTargets(value, state, alias, resolvedSymbols);
            if (resolvedSymbols.Count > 0)
            {
                if (!state.RefTargets.TryGetValue(alias, out var existing))
                    state.RefTargets[alias] = resolvedSymbols;
                else
                    existing.UnionWith(resolvedSymbols);
            }
        }

        private static void AddRefTargetOrigins(ILocalSymbol alias, IEnumerable<Origin> origins, TaintState state)
        {
            if (!state.RefTargetOrigins.TryGetValue(alias, out var existing))
                state.RefTargetOrigins[alias] = existing = new HashSet<Origin>();
            existing.UnionWith(origins);
        }

        private void CollectRefTargets(IOperation? op, TaintState state, ILocalSymbol alias, HashSet<ISymbol> resolvedSymbols, HashSet<CaptureId>? seenCaptures = null)
        {
            if (op is IFlowCaptureReferenceOperation capRef &&
                _captures.TryGetValue(capRef.Id, out var captured) &&
                (seenCaptures ??= new HashSet<CaptureId>()).Add(capRef.Id))
            {
                try
                {
                    foreach (var cap in captured)
                        CollectRefTargets(cap, state, alias, resolvedSymbols, seenCaptures);
                }
                finally
                {
                    seenCaptures.Remove(capRef.Id);
                }
                return;
            }
            op = Unwrap(op);
            switch (op)
            {
                case ILocalReferenceOperation localRef:
                    if (state.ExternalRefAliases.Contains(localRef.Local) || !IsContainedInMethod(localRef.Local, _method))
                        state.ExternalRefAliases.Add(alias);
                    if (state.CtorFieldRefAliases.Contains(localRef.Local))
                        state.CtorFieldRefAliases.Add(alias);
                    if (state.RefTargetOrigins.TryGetValue(localRef.Local, out var refOrigins))
                        AddRefTargetOrigins(alias, refOrigins, state);
                    if (state.RefTargets.TryGetValue(localRef.Local, out var localTargets))
                        resolvedSymbols.UnionWith(localTargets);
                    else if (!state.RefTargetOrigins.ContainsKey(localRef.Local) &&
                        !state.ExternalRefAliases.Contains(localRef.Local) &&
                        !state.CtorFieldRefAliases.Contains(localRef.Local))
                        resolvedSymbols.Add(localRef.Local);
                    break;
                case IParameterReferenceOperation paramRef:
                    resolvedSymbols.Add(paramRef.Parameter);
                    break;
                case IArrayElementReferenceOperation arrElem:
                    BindContainerRefTarget(arrElem.ArrayReference, state, alias, resolvedSymbols, seenCaptures);
                    break;
                case IFieldReferenceOperation { Field.IsStatic: false, Instance: { } fieldInst }:
                    BindContainerRefTarget(fieldInst, state, alias, resolvedSymbols, seenCaptures);
                    break;
                case IFieldReferenceOperation or IPropertyReferenceOperation:
                    state.ExternalRefAliases.Add(alias);
                    break;
            }
        }

        private void BindContainerRefTarget(
            IOperation container,
            TaintState state,
            ILocalSymbol alias,
            HashSet<ISymbol> resolvedSymbols,
            HashSet<CaptureId>? seenCaptures = null)
        {
            while (container is IConversionOperation { Conversion.IsUserDefined: false } conv)
                container = conv.Operand;
            if (container.Type?.IsValueType == true)
            {
                CollectRefTargets(container, state, alias, resolvedSymbols, seenCaptures);
                return;
            }

            var origins = ExpandOrigins(Eval(container, state.Clone(), keep: true).GetOriginsOrEmpty(), state);
            if (origins.Contains(Origin.External) || HasAllocIn(origins, state.EscapedAllocs))
            {
                state.ExternalRefAliases.Add(alias);
                return;
            }
            if (origins.Contains(Origin.Self) || HasAllocIn(origins, state.CtorAllocs))
                state.CtorFieldRefAliases.Add(alias);
            var allocOrigins = origins.Where(o => o.Site is not null).ToList();
            if (allocOrigins.Count > 0)
                AddRefTargetOrigins(alias, allocOrigins, state);
            else if (!origins.Contains(Origin.Self))
                state.ExternalRefAliases.Add(alias);
        }

        private static IEnumerable<ISymbol> Storage(ISymbol symbol, TaintState state) =>
            state.RefTargets.TryGetValue(symbol, out var targets) ? targets : new[] { symbol };

        private static ISymbol? ReferencedSymbol(IOperation? operation) => operation switch
        {
            ILocalReferenceOperation local => local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            _ => null
        };

        private static void SetSymbol(ISymbol symbol, bool tainted, bool closureTainted, bool keep, TaintState state)
        {
            ITypeSymbol? symbolType = (symbol as ILocalSymbol)?.Type ?? (symbol as IParameterSymbol)?.Type;
            bool canHold = CanHoldCallback(symbolType);
            if (tainted && canHold) state.Symbols.Add(symbol);
            else if (!keep) state.Symbols.Remove(symbol);

            if (closureTainted && canHold) state.ClosureSymbols.Add(symbol);
            else if (!keep) state.ClosureSymbols.Remove(symbol);
        }

        private static void SetSymbolOrigins(ISymbol symbol, HashSet<Origin> origins, bool keep, TaintState state)
        {
            ITypeSymbol? symbolType = (symbol as ILocalSymbol)?.Type ?? (symbol as IParameterSymbol)?.Type;
            if (!CanHoldMutableOrigins(symbolType))
                return;

            if (!keep || !state.VarOrigins.TryGetValue(symbol, out var existing))
                state.VarOrigins[symbol] = new HashSet<Origin>(origins);
            else
                existing.UnionWith(origins);
        }

        private static bool IsSymbolTainted(ISymbol symbol, TaintState state) =>
            state.Symbols.Contains(symbol) ||
            state.VarOrigins.TryGetValue(symbol, out var origins) &&
            HasAllocIn(origins, state.TaintedAllocs);

        private static bool IsSymbolClosureTainted(ISymbol symbol, TaintState state) =>
            state.ClosureSymbols.Contains(symbol) ||
            state.VarOrigins.TryGetValue(symbol, out var origins) &&
            HasAllocIn(origins, state.ClosureAllocs);
    }

    private sealed class TaintState
    {
        public bool ThisTainted { get; set; }
        public bool ThisClosureTainted { get; set; }
        public HashSet<ISymbol> Symbols { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<ISymbol> ClosureSymbols { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<CaptureId> Captures { get; } = new();
        public HashSet<CaptureId> ClosureCaptures { get; } = new();
        public Dictionary<CaptureId, HashSet<ISymbol>> Targets { get; } = new();
        public Dictionary<ISymbol, HashSet<ISymbol>> RefTargets { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<ISymbol, HashSet<Origin>> RefTargetOrigins { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<ISymbol> ExternalRefAliases { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<ISymbol> CtorFieldRefAliases { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<IFieldSymbol> ExternalCtorFields { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<ISymbol, HashSet<Origin>> VarOrigins { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<CaptureId, HashSet<Origin>> CaptureOrigins { get; } = new();
        public HashSet<IOperation> TaintedAllocs { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<IOperation> ClosureAllocs { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<IOperation> EscapedAllocs { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<IOperation> CtorAllocs { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<IOperation> ExternalContentAllocs { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<IOperation, HashSet<IOperation>> LinkedAllocs { get; } = new(ReferenceEqualityComparer.Instance);

        public TaintState Clone(bool includeCaptures = true)
        {
            var clone = new TaintState
            {
                ThisTainted = ThisTainted,
                ThisClosureTainted = ThisClosureTainted
            };
            clone.Symbols.UnionWith(Symbols);
            clone.ClosureSymbols.UnionWith(ClosureSymbols);
            if (includeCaptures)
            {
                clone.Captures.UnionWith(Captures);
                clone.ClosureCaptures.UnionWith(ClosureCaptures);
                CopySetMap(Targets, clone.Targets, SymbolEqualityComparer.Default);
                CopySetMap(CaptureOrigins, clone.CaptureOrigins, null);
            }
            CopySetMap(RefTargets, clone.RefTargets, SymbolEqualityComparer.Default);
            CopySetMap(RefTargetOrigins, clone.RefTargetOrigins, null);
            clone.ExternalRefAliases.UnionWith(ExternalRefAliases);
            clone.CtorFieldRefAliases.UnionWith(CtorFieldRefAliases);
            clone.ExternalCtorFields.UnionWith(ExternalCtorFields);
            CopySetMap(VarOrigins, clone.VarOrigins, null);
            clone.TaintedAllocs.UnionWith(TaintedAllocs);
            clone.ClosureAllocs.UnionWith(ClosureAllocs);
            clone.EscapedAllocs.UnionWith(EscapedAllocs);
            clone.CtorAllocs.UnionWith(CtorAllocs);
            clone.ExternalContentAllocs.UnionWith(ExternalContentAllocs);
            CopySetMap(LinkedAllocs, clone.LinkedAllocs, ReferenceEqualityComparer.Instance);
            return clone;
        }

        public bool MergeFrom(TaintState other, bool includeCaptures = true)
        {
            var changed = false;
            if (other.ThisTainted && !ThisTainted) { ThisTainted = true; changed = true; }
            if (other.ThisClosureTainted && !ThisClosureTainted) { ThisClosureTainted = true; changed = true; }
            foreach (var symbol in other.Symbols) changed |= Symbols.Add(symbol);
            foreach (var symbol in other.ClosureSymbols) changed |= ClosureSymbols.Add(symbol);
            if (includeCaptures)
            {
                foreach (var capture in other.Captures) changed |= Captures.Add(capture);
                foreach (var capture in other.ClosureCaptures) changed |= ClosureCaptures.Add(capture);
                changed |= MergeSetMap(other.Targets, Targets, SymbolEqualityComparer.Default);
                changed |= MergeSetMap(other.CaptureOrigins, CaptureOrigins, null);
            }
            changed |= MergeSetMap(other.RefTargets, RefTargets, SymbolEqualityComparer.Default);
            changed |= MergeSetMap(other.RefTargetOrigins, RefTargetOrigins, null);
            foreach (var ext in other.ExternalRefAliases) changed |= ExternalRefAliases.Add(ext);
            foreach (var ctorRef in other.CtorFieldRefAliases) changed |= CtorFieldRefAliases.Add(ctorRef);
            foreach (var extField in other.ExternalCtorFields) changed |= ExternalCtorFields.Add(extField);
            changed |= MergeSetMap(other.VarOrigins, VarOrigins, null);
            foreach (var alloc in other.TaintedAllocs) changed |= TaintedAllocs.Add(alloc);
            foreach (var alloc in other.ClosureAllocs) changed |= ClosureAllocs.Add(alloc);
            foreach (var alloc in other.EscapedAllocs) changed |= EscapedAllocs.Add(alloc);
            foreach (var alloc in other.CtorAllocs) changed |= CtorAllocs.Add(alloc);
            foreach (var alloc in other.ExternalContentAllocs) changed |= ExternalContentAllocs.Add(alloc);
            changed |= MergeSetMap(other.LinkedAllocs, LinkedAllocs, ReferenceEqualityComparer.Instance);
            return changed;
        }

        private static void CopySetMap<TKey, TVal>(
            Dictionary<TKey, HashSet<TVal>> source,
            Dictionary<TKey, HashSet<TVal>> dest,
            IEqualityComparer<TVal>? comparer) where TKey : notnull
        {
            foreach (var kvp in source)
                dest[kvp.Key] = new HashSet<TVal>(kvp.Value, comparer);
        }

        private static bool MergeSetMap<TKey, TVal>(
            Dictionary<TKey, HashSet<TVal>> source,
            Dictionary<TKey, HashSet<TVal>> dest,
            IEqualityComparer<TVal>? comparer) where TKey : notnull
        {
            bool changed = false;
            foreach (var kvp in source)
            {
                if (!dest.TryGetValue(kvp.Key, out var set))
                {
                    dest[kvp.Key] = new HashSet<TVal>(kvp.Value, comparer);
                    changed = true;
                }
                else
                {
                    foreach (var item in kvp.Value)
                        changed |= set.Add(item);
                }
            }
            return changed;
        }
    }
}
