// Copyright (C) 2015-2026 The Neo Project.
//
// CompilationContext.SafeMethodAnalysis.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Neo.Compiler.ABI;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Neo.Compiler
{
    public partial class CompilationContext
    {
        // Interop services that mutate persistent contract storage. A method that can reach any
        // of these is not read-only and therefore cannot honestly carry the [Safe] ABI flag.
        private static readonly uint[] StorageWriteSyscalls =
        {
            ApplicationEngine.System_Storage_Put.Hash,
            ApplicationEngine.System_Storage_Delete.Hash,
            ApplicationEngine.System_Storage_Local_Put.Hash,
            ApplicationEngine.System_Storage_Local_Delete.Hash,
        };

        /// <summary>
        /// Verifies that every exported method marked <c>[Safe]</c> is free of contract-state
        /// mutation. The manifest's <c>safe</c> flag tells wallets, explorers and dApps that a
        /// method is read-only and can be invoked without a signature prompt, so a Safe method
        /// that writes storage advertises a false on-chain guarantee — the direct analog of a
        /// Solidity <c>view</c> function performing an <c>SSTORE</c>, which solc rejects at
        /// compile time.
        /// </summary>
        /// <remarks>
        /// A violation is reported when a Safe method, or any method transitively reachable from it
        /// through direct calls, virtual dispatch, or dynamic delegate (CALLA) invocations, emits a
        /// storage-write syscall or an external call that is not provably read-only.
        /// <c>Runtime.Notify</c> is intentionally not treated as a mutation: emitting an event does
        /// not change contract state.
        /// </remarks>
        private List<INamedTypeSymbol>? _knownNamedTypes;
        private HashSet<INamedTypeSymbol>? _knownNamedTypeSet;
        private HashSet<IAssemblySymbol>? _scannedKnownTypeAssemblies;

        private IEnumerable<CompilationException> GetSafeMethodViolations()
        {
            _knownNamedTypes = null;
            _knownNamedTypeSet = null;
            _scannedKnownTypeAssemblies = null;
            Dictionary<Instruction, MethodConvert> entryByFirstIns = new();
            foreach (MethodConvert converted in _methodsConverted)
            {
                if (converted.Instructions.Count > 0)
                    entryByFirstIns.TryAdd(converted.Instructions[0], converted);
            }

            AbiMethod? initializeAbi = null;
            foreach (AbiMethod exported in _methodsExported)
            {
                if (exported.Name == "_initialize")
                {
                    initializeAbi = exported;
                    break;
                }
            }
            MethodConvert? initializeEntry = initializeAbi is not null &&
                _methodsConverted.TryGetValue(initializeAbi.Symbol, out MethodConvert? initConvert)
                ? initConvert
                : null;

            Dictionary<int, ITypeSymbol> vtableTypesBySlot = new(_vtables.Count);
            foreach (var (vtableType, slot) in _vtables)
                vtableTypesBySlot[slot] = vtableType;
            HashSet<int> mutableCarrierStaticSlots = CollectMutableCarrierStaticSlots(initializeEntry);

            foreach (AbiMethod method in _methodsExported)
            {
                if (!method.Safe) continue;
                if (!_methodsConverted.TryGetValue(method.Symbol, out MethodConvert? entry)) continue;
                _methodsForward.TryGetValue(method.Symbol, out MethodConvert? forwardEntry);

                List<MethodConvert> roots = new(3) { entry! };
                if (forwardEntry is not null)
                    roots.Add(forwardEntry);
                if (initializeEntry is not null)
                    roots.Add(initializeEntry);

                (List<MethodConvert> visitOrder, HashSet<MethodConvert> invokedViaCallA) =
                    CollectReachableMethods(roots, entryByFirstIns, vtableTypesBySlot, mutableCarrierStaticSlots);

                MethodConvert? writer = null;
                foreach (MethodConvert candidate in visitOrder)
                {
                    if (WritesStorageDirectly(candidate))
                    {
                        writer = candidate;
                        break;
                    }
                }

                if (writer is not null)
                {
                    string detail = ReferenceEquals(writer, entry)
                        ? "writes to contract storage"
                        : ReferenceEquals(writer, forwardEntry)
                            ? "reaches a contract-storage write through instance initialization"
                            : $"reaches a contract-storage write through '{writer.Symbol.Name}'";
                    yield return new CompilationException(method.Symbol, DiagnosticId.SafeMethodStateMutation,
                        $"Method '{method.Symbol.Name}' is marked [Safe] but {detail}. " +
                        "A Safe method must not modify contract state; remove the [Safe] attribute or the state mutation.");
                }

                MethodConvert? caller = null;
                foreach (MethodConvert candidate in visitOrder)
                {
                    if (MakesWriteCapableExternalCall(candidate, invokedViaCallA))
                    {
                        caller = candidate;
                        break;
                    }
                }

                if (caller is not null)
                {
                    string detail = ReferenceEquals(caller, entry)
                        ? "calls another contract without provably read-only call flags"
                        : ReferenceEquals(caller, forwardEntry)
                            ? "reaches an external contract call without provably read-only flags through instance initialization"
                            : $"reaches an external contract call without provably read-only flags through '{caller.Symbol.Name}'";
                    yield return new CompilationException(method.Symbol, DiagnosticId.SafeMethodWriteCapableCall,
                        $"Method '{method.Symbol.Name}' is marked [Safe] but {detail}. " +
                        "The [Safe] flag tells wallets the method is read-only and can be invoked without a " +
                        "signature prompt, but an external call that may permit CallFlags.WriteStates can mutate state. " +
                        "Use read-only call flags (e.g. CallFlags.ReadOnly / CallFlags.None) or remove the [Safe] attribute.");
                }
            }
        }

        /// <summary>
        /// Tracks abstract delegate pointer targets, concrete vtable types, and optional small
        /// integer constants for stack/pack indexing during per-<c>CALLA</c> interprocedural
        /// <c>[Safe]</c> analysis.
        /// </summary>
        private readonly struct DelegateValue
        {
            private static readonly ImmutableHashSet<ITypeSymbol> EmptyVtableTypes =
                ImmutableHashSet.Create<ITypeSymbol>(SymbolEqualityComparer.Default);

            public static readonly DelegateValue Empty = new(false, false, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet<int>.Empty, EmptyVtableTypes, null);
            public static readonly DelegateValue Any = new(true, true, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet<int>.Empty, EmptyVtableTypes, null);

            public bool IsAny { get; }
            public bool UnknownVtable { get; }
            public ImmutableHashSet<MethodConvert> Targets { get; }
            public ImmutableHashSet<int> ContainerIds { get; }
            public ImmutableHashSet<ITypeSymbol> VtableTypes { get; }
            public int? IntConst { get; }

            private DelegateValue(
                bool isAny,
                bool unknownVtable,
                ImmutableHashSet<MethodConvert> targets,
                ImmutableHashSet<int> containerIds,
                ImmutableHashSet<ITypeSymbol> vtableTypes,
                int? intConst)
            {
                IsAny = isAny;
                UnknownVtable = isAny || unknownVtable;
                Targets = targets;
                ContainerIds = containerIds;
                VtableTypes = vtableTypes;
                IntConst = intConst;
            }

            public static DelegateValue Singleton(MethodConvert target)
                => new(false, false, ImmutableHashSet.Create(target), ImmutableHashSet<int>.Empty, EmptyVtableTypes, null);

            public static DelegateValue FromContainer(int containerId)
                => new(false, false, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet.Create(containerId), EmptyVtableTypes, null);

            public static DelegateValue FromVtableType(ITypeSymbol vtableType)
                => new(false, false, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet<int>.Empty, EmptyVtableTypes.Add(vtableType), null);

            public static DelegateValue FromInt(int value)
                => new(false, false, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet<int>.Empty, EmptyVtableTypes, value);

            public DelegateValue WithoutInt()
                => IntConst.HasValue ? new(IsAny, UnknownVtable, Targets, ContainerIds, VtableTypes, null) : this;

            public DelegateValue WithUnknownVtable()
                => UnknownVtable ? this : new(IsAny, true, Targets, ContainerIds, EmptyVtableTypes, IntConst);

            public DelegateValue WithVtablePayload(ImmutableHashSet<ITypeSymbol> vtableTypes, bool unknownVtable)
            {
                bool mergedUnknown = IsAny || UnknownVtable || unknownVtable;
                ImmutableHashSet<ITypeSymbol> mergedVtables = mergedUnknown ? EmptyVtableTypes : vtableTypes;
                return new(IsAny, mergedUnknown, Targets, ContainerIds, mergedVtables, IntConst);
            }

            public bool HasPayload => IsAny || UnknownVtable || !Targets.IsEmpty || !ContainerIds.IsEmpty || !VtableTypes.IsEmpty;

            public DelegateValue UnionPayload(DelegateValue other)
            {
                bool any = IsAny || other.IsAny;
                bool unknownVtable = any || UnknownVtable || other.UnknownVtable;
                ImmutableHashSet<MethodConvert> targets = any ? ImmutableHashSet<MethodConvert>.Empty : Targets.Union(other.Targets);
                ImmutableHashSet<int> containers = ContainerIds.Union(other.ContainerIds);
                ImmutableHashSet<ITypeSymbol> vtables = unknownVtable ? EmptyVtableTypes : VtableTypes.Union(other.VtableTypes);
                return !any && !unknownVtable && targets.IsEmpty && containers.IsEmpty && vtables.IsEmpty
                    ? Empty
                    : new(any, unknownVtable, targets, containers, vtables, null);
            }

            public DelegateValue Join(DelegateValue other)
            {
                bool any = IsAny || other.IsAny;
                bool unknownVtable = any || UnknownVtable || other.UnknownVtable;
                ImmutableHashSet<MethodConvert> targets = any ? ImmutableHashSet<MethodConvert>.Empty : Targets.Union(other.Targets);
                ImmutableHashSet<int> containers = ContainerIds.Union(other.ContainerIds);
                ImmutableHashSet<ITypeSymbol> vtables = unknownVtable ? EmptyVtableTypes : VtableTypes.Union(other.VtableTypes);
                int? intConst = IntConst.HasValue && other.IntConst.HasValue && IntConst.Value == other.IntConst.Value
                    ? IntConst
                    : null;
                return new(any, unknownVtable, targets, containers, vtables, intConst);
            }

            public bool ValueEquals(DelegateValue other)
                => IsAny == other.IsAny
                   && UnknownVtable == other.UnknownVtable
                   && IntConst == other.IntConst
                   && ContainerIds.SetEquals(other.ContainerIds)
                   && (IsAny || Targets.SetEquals(other.Targets))
                   && (UnknownVtable || VtableTypes.SetEquals(other.VtableTypes));
        }

        private const int MaxTryNestingDepth = 16;

        private readonly record struct ActiveTryFrame(
            int CatchIdx,
            int FinallyIdx,
            bool IsFinally,
            int EndIdx,
            int EntryStackDepth);

        private readonly struct FlowKey : IEquatable<FlowKey>
        {
            public int Idx { get; }
            public ImmutableArray<ActiveTryFrame> Frames { get; }
            private readonly int _hash;

            public FlowKey(int idx, ImmutableArray<ActiveTryFrame> frames)
            {
                Idx = idx;
                Frames = frames;
                HashCode hc = new();
                hc.Add(idx);
                foreach (ActiveTryFrame f in frames)
                    hc.Add(HashCode.Combine(f.CatchIdx, f.FinallyIdx, f.IsFinally, f.EndIdx));
                _hash = hc.ToHashCode();
            }

            public bool Equals(FlowKey other)
            {
                if (Idx != other.Idx || _hash != other._hash || Frames.Length != other.Frames.Length)
                    return false;
                for (int i = 0; i < Frames.Length; i++)
                {
                    ActiveTryFrame a = Frames[i];
                    ActiveTryFrame b = other.Frames[i];
                    if (a.CatchIdx != b.CatchIdx ||
                        a.FinallyIdx != b.FinallyIdx ||
                        a.IsFinally != b.IsFinally ||
                        a.EndIdx != b.EndIdx)
                    {
                        return false;
                    }
                }
                return true;
            }

            public override bool Equals(object? obj) => obj is FlowKey other && Equals(other);
            public override int GetHashCode() => _hash;
        }

        private sealed record DelegateFlowState(
            ImmutableArray<DelegateValue> Stack,
            ImmutableDictionary<int, DelegateValue> Locals,
            ImmutableDictionary<int, DelegateValue> Args,
            ImmutableArray<ActiveTryFrame> TryFrames)
        {
            public bool StateEquals(DelegateFlowState other)
            {
                if (Stack.Length != other.Stack.Length || !TryFrames.SequenceEqual(other.TryFrames))
                    return false;
                for (int i = 0; i < Stack.Length; i++)
                    if (!Stack[i].ValueEquals(other.Stack[i]))
                        return false;
                return DictEquals(Locals, other.Locals) && DictEquals(Args, other.Args);
            }

            public DelegateFlowState Join(DelegateFlowState other)
            {
                ImmutableArray<DelegateValue> stack;
                if (Stack.Length == other.Stack.Length)
                {
                    ImmutableArray<DelegateValue>.Builder? sb = null;
                    for (int i = 0; i < Stack.Length; i++)
                    {
                        DelegateValue joined = Stack[i].Join(other.Stack[i]);
                        if (!joined.ValueEquals(Stack[i]))
                        {
                            sb ??= Stack.ToBuilder();
                            sb[i] = joined;
                        }
                    }
                    stack = sb is null ? Stack : sb.ToImmutable();
                }
                else
                {
                    DelegateValue merged = DelegateValue.Empty;
                    foreach (DelegateValue v in Stack) merged = merged.UnionPayload(v);
                    foreach (DelegateValue v in other.Stack) merged = merged.UnionPayload(v);
                    int paddedLen = Math.Min(16, Math.Max(Stack.Length, other.Stack.Length));
                    stack = paddedLen <= 0
                        ? ImmutableArray<DelegateValue>.Empty
                        : [.. Enumerable.Repeat(merged, paddedLen)];
                }

                ImmutableArray<ActiveTryFrame> frames = TryFrames;
                if (!TryFrames.SequenceEqual(other.TryFrames))
                {
                    ImmutableArray<ActiveTryFrame>.Builder fb = TryFrames.ToBuilder();
                    for (int i = 0; i < fb.Count; i++)
                    {
                        int minDepth = Math.Min(fb[i].EntryStackDepth, other.TryFrames[i].EntryStackDepth);
                        if (minDepth != fb[i].EntryStackDepth)
                            fb[i] = fb[i] with { EntryStackDepth = minDepth };
                    }
                    frames = fb.ToImmutable();
                }

                return new(
                    stack,
                    JoinDict(Locals, other.Locals),
                    JoinDict(Args, other.Args),
                    frames);
            }

            private static bool DictEquals(ImmutableDictionary<int, DelegateValue> a, ImmutableDictionary<int, DelegateValue> b)
            {
                if (a.Count != b.Count) return false;
                foreach (var (k, v) in a)
                    if (!b.TryGetValue(k, out var bv) || !v.ValueEquals(bv))
                        return false;
                return true;
            }

            private static ImmutableDictionary<int, DelegateValue> JoinDict(
                ImmutableDictionary<int, DelegateValue> a,
                ImmutableDictionary<int, DelegateValue> b)
            {
                if (ReferenceEquals(a, b)) return a;
                ImmutableDictionary<int, DelegateValue>.Builder builder = a.ToBuilder();
                foreach (var (k, bv) in b)
                {
                    if (builder.TryGetValue(k, out var av))
                    {
                        DelegateValue joined = av.Join(bv);
                        if (!joined.ValueEquals(av))
                            builder[k] = joined;
                    }
                    else
                    {
                        builder[k] = bv;
                    }
                }
                return builder.ToImmutable();
            }
        }

        private bool CanCarryExternalDelegate(
            ITypeSymbol? type,
            HashSet<ITypeSymbol>? visited = null,
            HashSet<ITypeSymbol>? activeTypes = null,
            HashSet<INamedTypeSymbol>? activeDefinitions = null)
        {
            if (type is null) return true;
            if (type.TypeKind == TypeKind.Enum) return false;
            if (type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char
                or SpecialType.System_SByte or SpecialType.System_Byte
                or SpecialType.System_Int16 or SpecialType.System_UInt16
                or SpecialType.System_Int32 or SpecialType.System_UInt32
                or SpecialType.System_Int64 or SpecialType.System_UInt64
                or SpecialType.System_Decimal or SpecialType.System_Single or SpecialType.System_Double
                or SpecialType.System_String or SpecialType.System_IntPtr or SpecialType.System_UIntPtr)
                return false;
            if (type.TypeKind is TypeKind.Delegate or TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Dynamic or TypeKind.Error)
                return true;
            if (type.SpecialType is SpecialType.System_Object or SpecialType.System_Array
                or SpecialType.System_ValueType or SpecialType.System_Delegate
                or SpecialType.System_MulticastDelegate)
                return true;
            if (type is IArrayTypeSymbol arr)
                return CanCarryExternalDelegate(arr.ElementType, visited, activeTypes, activeDefinitions);
            if (type is INamedTypeSymbol rawNamed)
            {
                INamedTypeSymbol named = (INamedTypeSymbol)rawNamed.WithNullableAnnotation(NullableAnnotation.None);
                string fullName = named.OriginalDefinition.ToDisplayString();
                if (fullName is "System.Numerics.BigInteger"
                    or "System.Guid" or "System.DateTime" or "System.TimeSpan")
                    return false;

                visited ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                activeTypes ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                activeDefinitions ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                if (visited.Contains(named) || !activeTypes.Add(named))
                    return false;

                try
                {
                    if (HasDelegateTypeArgument(named, visited, activeTypes, activeDefinitions))
                        return true;

                    if (!named.IsSealed && named.TypeKind == TypeKind.Class)
                    {
                        List<INamedTypeSymbol> knownTypes = GetKnownNamedTypes(named.ContainingAssembly);
                        for (int i = 0; i < knownTypes.Count; i++)
                        {
                            if (TryResolveDerivedType(knownTypes[i], named, out INamedTypeSymbol derived) &&
                                CanCarryExternalDelegate(derived, visited, activeTypes, activeDefinitions))
                            {
                                return true;
                            }
                        }
                    }

                    if (!activeDefinitions.Add(named.OriginalDefinition))
                        return false;
                    try
                    {
                        for (INamedTypeSymbol? cur = named; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
                        {
                            if (!SymbolEqualityComparer.Default.Equals(cur, named) &&
                                HasDelegateTypeArgument(cur, visited, activeTypes, activeDefinitions))
                                return true;
                            if (!named.IsRecord && !named.IsValueType)
                            {
                                foreach (ISymbol member in cur.GetMembers())
                                    if (member is IMethodSymbol { IsStatic: false } method && method.IsVirtualMethod())
                                        return true;
                            }
                            foreach (ISymbol member in cur.GetMembers())
                                if (member is IFieldSymbol { IsStatic: false } field &&
                                    CanCarryExternalDelegate(field.Type, visited, activeTypes, activeDefinitions))
                                    return true;
                        }
                        foreach (INamedTypeSymbol iface in named.AllInterfaces)
                        {
                            if (HasDelegateTypeArgument(iface, visited, activeTypes, activeDefinitions))
                                return true;
                        }
                    }
                    finally
                    {
                        activeDefinitions.Remove(named.OriginalDefinition);
                    }

                    visited.Add(named);
                }
                finally
                {
                    activeTypes.Remove(named);
                }
            }
            return false;
        }

        private bool HasDelegateTypeArgument(
            INamedTypeSymbol type,
            HashSet<ITypeSymbol> visited,
            HashSet<ITypeSymbol> activeTypes,
            HashSet<INamedTypeSymbol> activeDefinitions)
        {
            for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
            {
                foreach (ITypeSymbol typeArg in cur.TypeArguments)
                    if (CanCarryExternalDelegate(typeArg, visited, activeTypes, activeDefinitions))
                        return true;
            }
            return false;
        }

        private List<INamedTypeSymbol> GetKnownNamedTypes(IAssemblySymbol? extraAssembly = null)
        {
            if (_knownNamedTypes is null)
            {
                _knownNamedTypes = new List<INamedTypeSymbol>();
                _knownNamedTypeSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                _scannedKnownTypeAssemblies = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);

                if (_engine.Compilation?.Assembly is { } currentAssembly)
                    AddAssemblyNamedTypes(currentAssembly, skipExcludedCheck: true);

                if (_engine.Compilation?.SourceModule.ReferencedAssemblySymbols is { } referencedAssemblies)
                {
                    foreach (IAssemblySymbol referenced in referencedAssemblies)
                        AddAssemblyNamedTypes(referenced, skipExcludedCheck: false);
                }

                foreach (ITypeSymbol vtableType in _vtables.Keys)
                {
                    if (vtableType is INamedTypeSymbol named)
                        AddKnownNamedType(named);
                }

                foreach (MethodConvert converted in _methodsConverted)
                {
                    for (INamedTypeSymbol? ct = converted.Symbol.ContainingType; ct is not null; ct = ct.ContainingType)
                        AddKnownNamedType(ct);
                    foreach (var variable in converted.Variables)
                    {
                        if (variable.Symbol.Type is INamedTypeSymbol localNamed)
                            AddKnownNamedType(localNamed);
                    }
                }
            }

            if (extraAssembly is not null)
                AddAssemblyNamedTypes(extraAssembly, skipExcludedCheck: false);

            return _knownNamedTypes;
        }

        private void AddAssemblyNamedTypes(IAssemblySymbol assembly, bool skipExcludedCheck)
        {
            if (!_scannedKnownTypeAssemblies!.Add(assembly))
                return;
            if (!skipExcludedCheck && IsExcludedKnownTypeAssembly(assembly))
                return;
            AddNamespaceNamedTypes(assembly.GlobalNamespace);
        }

        private void AddNamespaceNamedTypes(INamespaceSymbol ns)
        {
            foreach (INamedTypeSymbol type in ns.GetTypeMembers())
                AddKnownNamedType(type);
            foreach (INamespaceSymbol child in ns.GetNamespaceMembers())
                AddNamespaceNamedTypes(child);
        }

        private void AddKnownNamedType(INamedTypeSymbol type)
        {
            if (!_knownNamedTypeSet!.Add(type))
                return;
            if (type.TypeKind == TypeKind.Class)
                _knownNamedTypes!.Add(type);
            if (type.IsGenericType)
                AddKnownNamedType(type.OriginalDefinition);
            foreach (INamedTypeSymbol nested in type.GetTypeMembers())
                AddKnownNamedType(nested);
        }

        private static bool IsExcludedKnownTypeAssembly(IAssemblySymbol assembly)
        {
            string name = assembly.Name;
            return name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)
                || name.Equals("netstandard", StringComparison.OrdinalIgnoreCase)
                || name.Equals(CompilationEngine.FrameworkAssemblyName, StringComparison.OrdinalIgnoreCase)
                || name.Equals("System", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryResolveDerivedType(
            INamedTypeSymbol candidate,
            INamedTypeSymbol baseType,
            out INamedTypeSymbol derived)
        {
            derived = candidate;
            if (SymbolEqualityComparer.Default.Equals(candidate, baseType))
                return false;

            bool isOpenGeneric = candidate.IsGenericType &&
                SymbolEqualityComparer.Default.Equals(candidate, candidate.OriginalDefinition);

            for (INamedTypeSymbol? cur = candidate.BaseType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(cur, baseType))
                    return true;

                if (!isOpenGeneric ||
                    !SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, baseType.OriginalDefinition))
                    continue;

                Dictionary<ITypeParameterSymbol, ITypeSymbol> bindings = new(SymbolEqualityComparer.Default);
                if (!TryBindTypeArguments(cur, baseType, bindings))
                    continue;

                derived = ConstructWithBindings(candidate, bindings);
                return true;
            }

            return false;
        }

        private static INamedTypeSymbol ConstructWithBindings(
            INamedTypeSymbol openType,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> bindings)
        {
            INamedTypeSymbol target = openType;
            if (openType.ContainingType is { IsGenericType: true } containing)
            {
                INamedTypeSymbol constructedContaining = ConstructWithBindings(containing, bindings);
                target = constructedContaining.GetTypeMembers(openType.Name, openType.Arity)[0];
            }

            if (target.Arity == 0)
                return target;

            ITypeSymbol[] args = new ITypeSymbol[target.Arity];
            for (int i = 0; i < args.Length; i++)
            {
                args[i] = bindings.TryGetValue(openType.TypeParameters[i], out ITypeSymbol? bound)
                    ? bound
                    : target.TypeParameters[i];
            }
            return target.Construct(args);
        }

        private static bool TryBindTypeArguments(
            ITypeSymbol pattern,
            ITypeSymbol concrete,
            Dictionary<ITypeParameterSymbol, ITypeSymbol> bindings)
        {
            if (pattern is ITypeParameterSymbol tp)
            {
                if (bindings.TryGetValue(tp, out ITypeSymbol? existing))
                    return SymbolEqualityComparer.Default.Equals(existing, concrete);
                bindings[tp] = concrete;
                return true;
            }
            if (pattern is IArrayTypeSymbol pArr)
            {
                return concrete is IArrayTypeSymbol cArr &&
                    pArr.Rank == cArr.Rank &&
                    TryBindTypeArguments(pArr.ElementType, cArr.ElementType, bindings);
            }
            if (pattern is INamedTypeSymbol pNamed)
            {
                if (concrete is not INamedTypeSymbol cNamed ||
                    !SymbolEqualityComparer.Default.Equals(pNamed.OriginalDefinition, cNamed.OriginalDefinition) ||
                    pNamed.TypeArguments.Length != cNamed.TypeArguments.Length)
                {
                    return false;
                }
                for (int i = 0; i < pNamed.TypeArguments.Length; i++)
                {
                    if (!TryBindTypeArguments(pNamed.TypeArguments[i], cNamed.TypeArguments[i], bindings))
                        return false;
                }
                if (pNamed.ContainingType is not null)
                {
                    return cNamed.ContainingType is not null &&
                        TryBindTypeArguments(pNamed.ContainingType, cNamed.ContainingType, bindings);
                }
                return true;
            }
            return SymbolEqualityComparer.Default.Equals(pattern, concrete);
        }

        private static bool MergeDelegateValue<TKey>(
            Dictionary<TKey, DelegateValue> map,
            TKey key,
            DelegateValue incoming)
            where TKey : notnull
        {
            incoming = incoming.WithoutInt();
            if (!incoming.HasPayload)
                return false;
            if (map.TryGetValue(key, out var existing))
            {
                DelegateValue merged = existing.UnionPayload(incoming);
                if (merged.ValueEquals(existing))
                    return false;
                map[key] = merged;
                return true;
            }
            map[key] = incoming;
            return true;
        }

        private sealed class ContainerStore
        {
            private readonly Dictionary<(MethodConvert Method, int InsIndex), int> _siteIds = new();
            private readonly Dictionary<(int Cid, int Index), DelegateValue> _slotElements = new();
            private readonly Dictionary<int, DelegateValue> _dynamicElements = new();
            private readonly Dictionary<int, DelegateValue> _allElements = new();
            private readonly HashSet<int> _invalidatedSlots = new();
            private readonly Dictionary<int, int> _fixedArities = new();
            private readonly Dictionary<int, HashSet<ITypeSymbol>> _vtableTypes = new();
            private readonly HashSet<int> _unknownVtable = new();
            private readonly HashSet<int> _hasNonVtableTail = new();

            public int GetId(MethodConvert method, int insIndex)
            {
                if (!_siteIds.TryGetValue((method, insIndex), out int cid))
                {
                    cid = _siteIds.Count;
                    _siteIds[(method, insIndex)] = cid;
                }
                return cid;
            }

            public bool MergeSlot(int cid, int index, DelegateValue incoming)
            {
                bool changed = MergeDelegateValue(_allElements, cid, incoming);
                if (!_invalidatedSlots.Contains(cid))
                    changed |= MergeDelegateValue(_slotElements, (cid, index), incoming);
                return changed;
            }

            public bool MergeDynamic(int cid, DelegateValue incoming)
            {
                bool changed = MergeDelegateValue(_allElements, cid, incoming);
                changed |= MergeDelegateValue(_dynamicElements, cid, incoming);
                return changed;
            }

            public bool MarkVtableUnknown(int cid)
                => _unknownVtable.Add(cid);

            public bool MergeVtableFromValue(int cid, DelegateValue value)
            {
                if (value.IsAny || value.UnknownVtable)
                    return _unknownVtable.Add(cid);
                if (value.VtableTypes.IsEmpty)
                {
                    _hasNonVtableTail.Add(cid);
                    return _vtableTypes.ContainsKey(cid) && _unknownVtable.Add(cid);
                }
                if (_hasNonVtableTail.Contains(cid))
                    return _unknownVtable.Add(cid);
                if (!_vtableTypes.TryGetValue(cid, out var set))
                {
                    set = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                    _vtableTypes[cid] = set;
                }
                bool changed = false;
                foreach (ITypeSymbol type in value.VtableTypes)
                    changed |= set.Add(type);
                return changed;
            }

            public bool MergeVtableAtSlot(int cid, int index, DelegateValue incoming)
            {
                if (!_fixedArities.TryGetValue(cid, out int arity) || arity <= 0 || index >= arity - 1)
                    return MergeVtableFromValue(cid, incoming);
                return false;
            }

            public bool TryGetVtableTypes(ImmutableHashSet<int> containerIds, out List<ITypeSymbol> types)
            {
                types = new List<ITypeSymbol>();
                foreach (int cid in containerIds)
                {
                    if (_unknownVtable.Contains(cid) ||
                        !_vtableTypes.TryGetValue(cid, out var cidTypes) ||
                        cidTypes.Count == 0)
                    {
                        return false;
                    }
                    foreach (ITypeSymbol t in cidTypes)
                        types.Add(t);
                }
                return types.Count > 0;
            }

            public bool InvalidateSlots(int cid)
                => _invalidatedSlots.Add(cid);

            public bool InvalidateReachable(DelegateValue root)
            {
                if (root.ContainerIds.IsEmpty)
                    return false;
                bool changed = false;
                Queue<int> queue = new();
                HashSet<int> seen = new();
                foreach (int cid in root.ContainerIds)
                {
                    seen.Add(cid);
                    queue.Enqueue(cid);
                }
                while (queue.Count > 0)
                {
                    int cid = queue.Dequeue();
                    changed |= RecordArity(cid, null);
                    changed |= InvalidateSlots(cid);
                    changed |= MarkVtableUnknown(cid);
                    if (_allElements.TryGetValue(cid, out var elem))
                    {
                        foreach (int nested in elem.ContainerIds)
                        {
                            if (seen.Add(nested))
                                queue.Enqueue(nested);
                        }
                    }
                }
                return changed;
            }

            public DelegateValue ReadAll(DelegateValue container)
            {
                DelegateValue acc = container.IsAny ? DelegateValue.Any : DelegateValue.Empty;
                foreach (int cid in container.ContainerIds)
                {
                    if (_allElements.TryGetValue(cid, out var elem))
                        acc = acc.UnionPayload(elem);
                    if (_unknownVtable.Contains(cid) && _vtableTypes.ContainsKey(cid))
                        acc = acc.WithUnknownVtable();
                }
                return acc;
            }

            public DelegateValue ReadAt(DelegateValue container, int index)
            {
                DelegateValue acc = container.IsAny ? DelegateValue.Any : DelegateValue.Empty;
                foreach (int cid in container.ContainerIds)
                {
                    if (_invalidatedSlots.Contains(cid))
                    {
                        if (_allElements.TryGetValue(cid, out var allElem))
                            acc = acc.UnionPayload(allElem);
                    }
                    else
                    {
                        if (_dynamicElements.TryGetValue(cid, out var dynElem))
                            acc = acc.UnionPayload(dynElem);
                        if (_slotElements.TryGetValue((cid, index), out var slotElem))
                            acc = acc.UnionPayload(slotElem);
                    }
                    if (_unknownVtable.Contains(cid) && _vtableTypes.ContainsKey(cid))
                        acc = acc.WithUnknownVtable();
                }
                return acc;
            }

            public bool RecordArity(int cid, int? exactArity)
            {
                int target = exactArity is int arity && arity >= 0 ? arity : -1;
                if (!_fixedArities.TryGetValue(cid, out int prev))
                {
                    _fixedArities[cid] = target;
                    return target >= 0;
                }
                if (prev == target || prev == -1)
                    return false;
                _fixedArities[cid] = -1;
                _unknownVtable.Add(cid);
                return true;
            }

            public int? TryGetArity(DelegateValue container)
            {
                if (container.IsAny || container.ContainerIds.IsEmpty)
                    return null;
                int? commonArity = null;
                foreach (int cid in container.ContainerIds)
                {
                    if (!_fixedArities.TryGetValue(cid, out int arity) || arity < 0)
                        return null;
                    if (commonArity.HasValue && commonArity.Value != arity)
                        return null;
                    commonArity = arity;
                }
                return commonArity;
            }
        }

        private HashSet<int> CollectMutableCarrierStaticSlots(MethodConvert? initializeEntry)
        {
            HashSet<int> candidateSlots = new();
            HashSet<int> writtenSlots = new();
            foreach (var (field, slot) in _staticFields)
            {
                if (!field.IsReadOnly && CanCarryExternalDelegate(field.Type))
                {
                    candidateSlots.Add(slot);
                    if (_boxedStaticFields.Contains(field))
                        writtenSlots.Add(slot);
                }
            }

            if (candidateSlots.Count == 0)
                return writtenSlots;

            void Scan(IEnumerable<MethodConvert> methods)
            {
                foreach (MethodConvert m in methods)
                {
                    if (ReferenceEquals(m, initializeEntry))
                        continue;
                    foreach (Instruction ins in m.Instructions)
                    {
                        if (TryDecodeSlotAccess(ins, out int kind, out bool isStore, out int slotIndex) &&
                            kind == 2 && isStore && candidateSlots.Contains(slotIndex))
                        {
                            writtenSlots.Add(slotIndex);
                        }
                    }
                }
            }

            Scan(_methodsConverted);
            Scan(_contextualLambdas);
            Scan(_methodsByRefAliases);
            Scan(_methodsForward);
            return writtenSlots;
        }

        private (List<MethodConvert> VisitOrder, HashSet<MethodConvert> InvokedViaCallA) CollectReachableMethods(
            IReadOnlyList<MethodConvert> roots,
            IReadOnlyDictionary<Instruction, MethodConvert> entryByFirstIns,
            IReadOnlyDictionary<int, ITypeSymbol> vtableTypesBySlot,
            IReadOnlySet<int> mutableCarrierStaticSlots)
        {
            List<MethodConvert> visitOrder = new();
            HashSet<MethodConvert> reachable = new();
            HashSet<MethodConvert> invokedViaCallA = new();
            Dictionary<int, DelegateValue> staticSlots = new();
            foreach (int slot in mutableCarrierStaticSlots)
                staticSlots[slot] = DelegateValue.Any;
            ContainerStore containers = new();
            Dictionary<MethodConvert, Dictionary<int, DelegateValue>> argSummaries = new();
            Dictionary<MethodConvert, DelegateValue> returnSummaries = new();

            bool AddReachable(MethodConvert method)
            {
                if (!reachable.Add(method))
                    return false;
                visitOrder.Add(method);
                return true;
            }

            bool MergeArg(MethodConvert callee, int paramIndex, DelegateValue incoming)
            {
                incoming = incoming.WithoutInt();
                if (!incoming.HasPayload)
                    return false;
                if (!argSummaries.TryGetValue(callee, out var map))
                {
                    map = new Dictionary<int, DelegateValue>();
                    argSummaries[callee] = map;
                }
                return MergeDelegateValue(map, paramIndex, incoming);
            }

            foreach (MethodConvert root in roots)
            {
                AddReachable(root);
                if (root.Symbol.Name == "_initialize")
                    continue;
                int offset = NeedInstanceConstructor(root.Symbol) && root.Symbol.Parameters.Length < GetParameterSlotCount(root) ? 1 : 0;
                for (int p = 0; p < root.Symbol.Parameters.Length; p++)
                {
                    if (CanCarryExternalDelegate(root.Symbol.Parameters[p].Type))
                        MergeArg(root, p + offset, DelegateValue.Any);
                }
            }

            // Compute fixed point across reachable methods, static/container slots, call arguments, and returns.
            bool changed;
            do
            {
                changed = false;
                for (int mi = 0; mi < visitOrder.Count; mi++)
                {
                    MethodConvert method = visitOrder[mi];
                    if (method.Instructions.Count == 0)
                        continue;

                    changed |= AnalyzeMethodDelegateFlow(
                        method,
                        entryByFirstIns,
                        vtableTypesBySlot,
                        staticSlots,
                        containers,
                        argSummaries.TryGetValue(method, out var seedArgs) ? seedArgs : null,
                        returnSummaries,
                        AddReachable,
                        target => invokedViaCallA.Add(target),
                        (slot, val) => MergeDelegateValue(staticSlots, slot, val),
                        MergeArg,
                        val => MergeDelegateValue(returnSummaries, method, val));
                }
            }
            while (changed);

            return (visitOrder, invokedViaCallA);
        }

        private static int GetParameterSlotCount(MethodConvert method)
        {
            foreach (Instruction ins in method.Instructions)
            {
                if (ins.OpCode == OpCode.INITSLOT && ins.Operand is { Length: >= 2 })
                    return ins.Operand[1];
            }
            return method.Symbol.Parameters.Length;
        }

        private bool AnalyzeMethodDelegateFlow(
            MethodConvert method,
            IReadOnlyDictionary<Instruction, MethodConvert> entryByFirstIns,
            IReadOnlyDictionary<int, ITypeSymbol> vtableTypesBySlot,
            IReadOnlyDictionary<int, DelegateValue> staticSlots,
            ContainerStore containers,
            IReadOnlyDictionary<int, DelegateValue>? seedArgs,
            IReadOnlyDictionary<MethodConvert, DelegateValue> returnSummaries,
            Func<MethodConvert, bool> addReachable,
            Action<MethodConvert> recordCallATarget,
            Func<int, DelegateValue, bool> mergeStaticSlot,
            Func<MethodConvert, int, DelegateValue, bool> mergeArg,
            Func<DelegateValue, bool> mergeReturn)
        {
            bool globalChanged = false;
            IReadOnlyList<Instruction> instructions = method.Instructions;
            Dictionary<Instruction, int> indexByIns = new(instructions.Count);
            for (int i = 0; i < instructions.Count; i++)
                indexByIns[instructions[i]] = i;

            ImmutableDictionary<int, DelegateValue> initialArgs = seedArgs is null
                ? ImmutableDictionary<int, DelegateValue>.Empty
                : seedArgs.ToImmutableDictionary();
            DelegateFlowState initialState = new(
                ImmutableArray<DelegateValue>.Empty,
                ImmutableDictionary<int, DelegateValue>.Empty,
                initialArgs,
                ImmutableArray<ActiveTryFrame>.Empty);

            Dictionary<FlowKey, DelegateFlowState> stateBefore = new();
            Queue<FlowKey> worklist = new();
            HashSet<FlowKey> queued = new();

            void Enqueue(int idx, DelegateFlowState state)
            {
                if ((uint)idx >= (uint)instructions.Count)
                    return;
                FlowKey key = new(idx, state.TryFrames);
                if (stateBefore.TryGetValue(key, out var existing))
                {
                    DelegateFlowState joined = existing.Join(state);
                    if (joined.StateEquals(existing))
                        return;
                    stateBefore[key] = joined;
                }
                else
                {
                    stateBefore[key] = state;
                }
                if (queued.Add(key))
                    worklist.Enqueue(key);
            }

            void PropagateToHandlers(
                ImmutableArray<ActiveTryFrame> frames,
                ImmutableDictionary<int, DelegateValue> curLocals,
                ImmutableDictionary<int, DelegateValue> curArgs,
                IReadOnlyList<DelegateValue> curStack)
            {
                for (int f = frames.Length - 1; f >= 0; f--)
                {
                    ActiveTryFrame frame = frames[f];
                    if (frame.IsFinally)
                        continue;
                    var outer = frames.RemoveRange(f, frames.Length - f);
                    int keepDepth = Math.Clamp(frame.EntryStackDepth, 0, curStack.Count);
                    ImmutableArray<DelegateValue> prefix = keepDepth == 0
                        ? ImmutableArray<DelegateValue>.Empty
                        : [.. curStack.Take(keepDepth)];
                    if (frame.CatchIdx >= 0)
                    {
                        var catchFrames = outer.Add(new ActiveTryFrame(-1, frame.FinallyIdx, IsFinally: false, EndIdx: -1, keepDepth));
                        Enqueue(frame.CatchIdx, new(prefix.Add(DelegateValue.Empty), curLocals, curArgs, catchFrames));
                        return;
                    }
                    if (frame.FinallyIdx >= 0)
                    {
                        var finFrames = outer.Add(new ActiveTryFrame(-1, frame.FinallyIdx, IsFinally: true, EndIdx: -1, keepDepth));
                        Enqueue(frame.FinallyIdx, new(prefix, curLocals, curArgs, finFrames));
                        return;
                    }
                }
            }

            static DelegateValue Pop(List<DelegateValue> stack)
            {
                if (stack.Count == 0)
                    return DelegateValue.Empty;
                DelegateValue top = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                return top;
            }

            static DelegateValue UnionAndClear(List<DelegateValue> stack)
            {
                DelegateValue acc = DelegateValue.Empty;
                foreach (DelegateValue v in stack)
                    acc = acc.UnionPayload(v);
                stack.Clear();
                return acc;
            }

            void ApplyTargetCall(
                IEnumerable<MethodConvert> targets,
                IReadOnlyList<DelegateValue> poppedArgs,
                bool returnsValue,
                List<DelegateValue> stack,
                bool cdeclOrder)
            {
                DelegateValue ret = DelegateValue.Empty;
                foreach (MethodConvert target in targets)
                {
                    if (addReachable(target))
                        globalChanged = true;

                    bool targetCdecl = cdeclOrder && target.CallingConvention == CallingConvention.Cdecl;
                    for (int p = 0; p < poppedArgs.Count; p++)
                    {
                        int slotIdx = targetCdecl ? p : (poppedArgs.Count - 1 - p);
                        if (mergeArg(target, slotIdx, poppedArgs[p]))
                            globalChanged = true;
                    }

                    if (returnsValue && returnSummaries.TryGetValue(target, out var calleeRet))
                        ret = ret.UnionPayload(calleeRet);
                }

                if (returnsValue)
                    stack.Add(ret);
            }

            Enqueue(0, initialState);

            while (worklist.Count > 0)
            {
                FlowKey key = worklist.Dequeue();
                queued.Remove(key);
                int idx = key.Idx;

                DelegateFlowState entry = stateBefore[key];
                Instruction ins = instructions[idx];
                OpCode op = ins.OpCode;

                List<DelegateValue> stack = [.. entry.Stack];
                ImmutableDictionary<int, DelegateValue> locals = entry.Locals;
                ImmutableDictionary<int, DelegateValue> args = entry.Args;
                ImmutableArray<ActiveTryFrame> tryFrames = entry.TryFrames;
                bool fallThrough = true;

                DelegateFlowState Snapshot(ImmutableArray<DelegateValue> s)
                    => new(s, locals, args, tryFrames);

                if (!tryFrames.IsEmpty && CanInstructionFault(op))
                    PropagateToHandlers(tryFrames, locals, args, stack);

                if (TryDecodeSmallIntPush(ins, out int pushedInt))
                {
                    stack.Add(DelegateValue.FromInt(pushedInt));
                }
                else if (op == OpCode.PUSHA)
                {
                    stack.Add(method.PushaTargets.TryGetValue(ins, out var target)
                        ? DelegateValue.Singleton(target)
                        : DelegateValue.Empty);
                }
                else if (TryDecodeSlotAccess(ins, out var slotKind, out bool isStore, out int slotIndex))
                {
                    if (isStore)
                    {
                        DelegateValue val = Pop(stack).WithoutInt();
                        switch (slotKind)
                        {
                            case 0:
                                locals = locals.SetItem(slotIndex, val);
                                break;
                            case 1:
                                args = args.SetItem(slotIndex, val);
                                break;
                            case 2:
                                if (!vtableTypesBySlot.ContainsKey(slotIndex) && mergeStaticSlot(slotIndex, val))
                                    globalChanged = true;
                                break;
                        }
                    }
                    else
                    {
                        stack.Add(slotKind switch
                        {
                            0 => locals.TryGetValue(slotIndex, out var lv) ? lv : DelegateValue.Empty,
                            1 => args.TryGetValue(slotIndex, out var av) ? av : DelegateValue.Empty,
                            2 => vtableTypesBySlot.TryGetValue(slotIndex, out var vtableType)
                                ? DelegateValue.FromVtableType(vtableType)
                                : staticSlots.TryGetValue(slotIndex, out var sv) ? sv : DelegateValue.Empty,
                            _ => DelegateValue.Empty,
                        });
                    }
                }
                else if (op == OpCode.INITSLOT)
                {
                    stack.Clear();
                    locals = ImmutableDictionary<int, DelegateValue>.Empty;
                    args = initialArgs;
                }
                else if (op is OpCode.INITSSLOT or OpCode.CLEAR)
                {
                    stack.Clear();
                }
                else if (op == OpCode.DEPTH)
                {
                    stack.Add(DelegateValue.FromInt(stack.Count));
                }
                else if (TryApplyStackShuffle(op, stack))
                {
                }
                else if (op is OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP)
                {
                    int cid = containers.GetId(method, idx);
                    DelegateValue countVal = Pop(stack);
                    bool isMap = op == OpCode.PACKMAP;
                    if (countVal.IntConst is int count && count >= 0 && (isMap ? 2L * count : count) <= stack.Count)
                    {
                        globalChanged |= containers.RecordArity(cid, isMap ? null : count);
                        int itemCount = isMap ? 2 * count : count;
                        DelegateValue lastItem = DelegateValue.Empty;
                        for (int k = 0; k < itemCount; k++)
                        {
                            DelegateValue item = Pop(stack);
                            lastItem = item;
                            globalChanged |= isMap
                                ? containers.MergeDynamic(cid, item)
                                : containers.MergeSlot(cid, k, item);
                        }
                        if (!isMap && count > 0)
                            globalChanged |= containers.MergeVtableFromValue(cid, lastItem);
                    }
                    else
                    {
                        globalChanged |= containers.RecordArity(cid, null);
                        globalChanged |= containers.MarkVtableUnknown(cid);
                        globalChanged |= containers.MergeDynamic(cid, UnionAndClear(stack));
                    }
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op is OpCode.NEWARRAY or OpCode.NEWSTRUCT or OpCode.NEWARRAY_T)
                {
                    int cid = containers.GetId(method, idx);
                    globalChanged |= containers.RecordArity(cid, Pop(stack).IntConst);
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op is OpCode.NEWARRAY0 or OpCode.NEWSTRUCT0 or OpCode.NEWMAP)
                {
                    int cid = containers.GetId(method, idx);
                    globalChanged |= containers.RecordArity(cid, op == OpCode.NEWMAP ? null : 0);
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op == OpCode.SETITEM)
                {
                    DelegateValue val = Pop(stack);
                    DelegateValue itemKey = Pop(stack);
                    DelegateValue col = Pop(stack);
                    int? constIndex = itemKey.IntConst is int k && k >= 0 ? k : null;
                    DelegateValue elem = constIndex.HasValue ? val : val.UnionPayload(itemKey);
                    foreach (int cid in col.ContainerIds)
                    {
                        if (constIndex.HasValue)
                        {
                            globalChanged |= containers.MergeSlot(cid, constIndex.Value, elem);
                            globalChanged |= containers.MergeVtableAtSlot(cid, constIndex.Value, elem);
                        }
                        else
                        {
                            globalChanged |= containers.MergeDynamic(cid, elem);
                            globalChanged |= containers.MarkVtableUnknown(cid);
                        }
                    }
                }
                else if (op == OpCode.APPEND)
                {
                    DelegateValue val = Pop(stack);
                    DelegateValue col = Pop(stack);
                    foreach (int cid in col.ContainerIds)
                    {
                        globalChanged |= containers.RecordArity(cid, null);
                        globalChanged |= containers.MergeDynamic(cid, val);
                        globalChanged |= containers.MarkVtableUnknown(cid);
                    }
                }
                else if (op is OpCode.REVERSEITEMS or OpCode.REMOVE or OpCode.CLEARITEMS)
                {
                    if (op == OpCode.REMOVE)
                        Pop(stack);
                    DelegateValue col = Pop(stack);
                    foreach (int cid in col.ContainerIds)
                    {
                        if (op != OpCode.REVERSEITEMS)
                            globalChanged |= containers.RecordArity(cid, null);
                        if (op != OpCode.CLEARITEMS)
                            globalChanged |= containers.InvalidateSlots(cid);
                        globalChanged |= containers.MarkVtableUnknown(cid);
                    }
                }
                else if (op == OpCode.PICKITEM)
                {
                    DelegateValue itemKey = Pop(stack);
                    DelegateValue col = Pop(stack);
                    DelegateValue picked = itemKey.IntConst is int k && k >= 0
                        ? containers.ReadAt(col, k)
                        : containers.ReadAll(col);
                    if (!col.VtableTypes.IsEmpty || col.UnknownVtable)
                        picked = picked.WithVtablePayload(col.VtableTypes, col.UnknownVtable);
                    stack.Add(picked);
                }
                else if (op == OpCode.POPITEM)
                {
                    DelegateValue col = Pop(stack);
                    foreach (int cid in col.ContainerIds)
                    {
                        globalChanged |= containers.RecordArity(cid, null);
                        globalChanged |= containers.MarkVtableUnknown(cid);
                    }
                    stack.Add(containers.ReadAll(col));
                }
                else if (op is OpCode.VALUES or OpCode.KEYS)
                {
                    int cid = containers.GetId(method, idx);
                    containers.RecordArity(cid, null);
                    DelegateValue src = Pop(stack);
                    if (op == OpCode.VALUES)
                        globalChanged |= containers.MergeDynamic(cid, containers.ReadAll(src));
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op == OpCode.SIZE)
                {
                    DelegateValue col = Pop(stack);
                    stack.Add(containers.TryGetArity(col) is int arity
                        ? DelegateValue.FromInt(arity)
                        : DelegateValue.Empty);
                }
                else if (op == OpCode.DEC)
                {
                    DelegateValue val = Pop(stack);
                    stack.Add(val.IntConst is int n && n > int.MinValue
                        ? DelegateValue.FromInt(n - 1)
                        : DelegateValue.Empty);
                }
                else if (op == OpCode.CONVERT)
                {
                    stack.Add(Pop(stack).WithoutInt());
                }
                else if (op == OpCode.UNPACK)
                {
                    DelegateValue col = Pop(stack);
                    if (containers.TryGetArity(col) is int arity && arity <= 64)
                    {
                        for (int k = arity - 1; k >= 0; k--)
                            stack.Add(containers.ReadAt(col, k));
                        stack.Add(DelegateValue.FromInt(arity));
                    }
                    else
                    {
                        DelegateValue elem = containers.ReadAll(col);
                        for (int k = 0; k < 8; k++)
                            stack.Add(elem);
                        stack.Add(DelegateValue.Empty);
                    }
                }
                else if (op is OpCode.CALL or OpCode.CALL_L)
                {
                    if (method.DirectCallTargets.TryGetValue(ins, out var callee))
                    {
                        int paramCount = GetParameterSlotCount(callee);
                        DelegateValue[] popped = new DelegateValue[paramCount];
                        for (int p = 0; p < paramCount; p++)
                            popped[p] = Pop(stack);
                        bool hasRet = !callee.Symbol.ReturnsVoid || callee.Symbol.MethodKind == MethodKind.Constructor && callee.Symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty;
                        ApplyTargetCall([callee], popped, hasRet, stack, cdeclOrder: true);
                    }
                }
                else if (op == OpCode.CALLA)
                {
                    if (method.VirtualCallInstructions.TryGetValue(ins, out var vcall))
                    {
                        bool hasThisArg = NeedInstanceConstructor(vcall.TargetSymbol);
                        int paramCount = vcall.TargetSymbol.Parameters.Length + (hasThisArg ? 1 : 0);
                        DelegateValue fnPtr = Pop(stack);
                        DelegateValue[] popped = new DelegateValue[paramCount];
                        for (int p = 0; p < paramCount; p++)
                            popped[p] = Pop(stack);

                        bool externalReceiver;
                        IReadOnlyCollection<ITypeSymbol>? concreteTypes = null;
                        bool hasReceiver = true;

                        if (hasThisArg)
                        {
                            DelegateValue receiverVal = popped[0];
                            if (receiverVal.IsAny)
                            {
                                externalReceiver = true;
                            }
                            else if (receiverVal.ContainerIds.IsEmpty)
                            {
                                hasReceiver = false;
                                externalReceiver = false;
                            }
                            else if (containers.TryGetVtableTypes(receiverVal.ContainerIds, out List<ITypeSymbol> resolvedTypes))
                            {
                                externalReceiver = false;
                                concreteTypes = resolvedTypes;
                            }
                            else
                            {
                                externalReceiver = true;
                            }
                        }
                        else if (fnPtr.IsAny || fnPtr.UnknownVtable)
                        {
                            externalReceiver = true;
                        }
                        else if (!fnPtr.VtableTypes.IsEmpty)
                        {
                            externalReceiver = false;
                            concreteTypes = fnPtr.VtableTypes;
                        }
                        else
                        {
                            hasReceiver = false;
                            externalReceiver = false;
                        }

                        bool returnsValue = !vcall.TargetSymbol.ReturnsVoid;
                        if (hasReceiver)
                        {
                            var vTargets = ResolveVirtualCallTargets(
                                vcall.ReceiverType,
                                vcall.SlotIndex,
                                vcall.TargetSymbol,
                                concreteTypes,
                                externalReceiver);
                            ApplyTargetCall(vTargets, popped, returnsValue, stack, cdeclOrder: true);
                        }
                        else if (returnsValue)
                        {
                            stack.Add(DelegateValue.Empty);
                        }
                    }
                    else
                    {
                        DelegateValue targetVal = Pop(stack);
                        bool hasSig = method.DelegateCallSignatures.TryGetValue(ins, out var sig);
                        int argCount = hasSig ? sig.ArgumentCount : 0;
                        bool returnsValue = hasSig && sig.ReturnsValue;
                        DelegateValue[] popped = new DelegateValue[argCount];
                        for (int p = 0; p < argCount; p++)
                            popped[p] = Pop(stack);

                        if (targetVal.IsAny)
                        {
                            var allTargets = EnumerateAllDelegateTargets().ToArray();
                            foreach (MethodConvert t in allTargets)
                                recordCallATarget(t);
                            ApplyTargetCall(allTargets, popped, returnsValue, stack, cdeclOrder: true);
                            if (returnsValue)
                            {
                                Pop(stack);
                                stack.Add(DelegateValue.Any);
                            }
                        }
                        else if (!targetVal.Targets.IsEmpty)
                        {
                            foreach (MethodConvert t in targetVal.Targets)
                                recordCallATarget(t);
                            ApplyTargetCall(targetVal.Targets, popped, returnsValue, stack, cdeclOrder: true);
                        }
                        else if (returnsValue)
                        {
                            stack.Add(DelegateValue.Empty);
                        }
                    }
                }
                else if (op == OpCode.SYSCALL && ins.Operand is { Length: >= 4 })
                {
                    uint hash = BitConverter.ToUInt32(ins.Operand, 0);
                    if (ApplicationEngine.Services.TryGetValue(hash, out var desc))
                    {
                        bool canMutateContainers = hash == ApplicationEngine.System_Contract_Call.Hash
                            || hash == ApplicationEngine.System_Runtime_LoadScript.Hash;
                        for (int p = 0; p < desc.Parameters.Count; p++)
                        {
                            DelegateValue arg = Pop(stack);
                            if (canMutateContainers)
                                globalChanged |= containers.InvalidateReachable(arg);
                        }
                        bool returnsValue = desc.Handler.ReturnType != typeof(void)
                            || hash == ApplicationEngine.System_Contract_Call.Hash
                            || hash == ApplicationEngine.System_Runtime_LoadScript.Hash
                            || hash == ApplicationEngine.System_Iterator_Value.Hash
                            || hash == ApplicationEngine.System_Runtime_CurrentSigners.Hash;
                        if (returnsValue)
                        {
                            int cid = containers.GetId(method, idx);
                            containers.RecordArity(cid, null);
                            globalChanged |= containers.MarkVtableUnknown(cid);
                            DelegateValue selfContainer = DelegateValue.FromContainer(cid);
                            bool canCarryPointer = hash == ApplicationEngine.System_Contract_Call.Hash
                                || hash == ApplicationEngine.System_Runtime_LoadScript.Hash
                                || hash == ApplicationEngine.System_Runtime_GetNotifications.Hash;
                            DelegateValue result = canCarryPointer
                                ? DelegateValue.Any.UnionPayload(selfContainer)
                                : selfContainer;
                            globalChanged |= containers.MergeDynamic(cid, result.WithUnknownVtable());
                            stack.Add(result);
                        }
                    }
                }
                else if (op == OpCode.CALLT && ins.Operand is { Length: >= 2 })
                {
                    ushort tokenIndex = BitConverter.ToUInt16(ins.Operand, 0);
                    if (tokenIndex < _methodTokens.Count)
                    {
                        var token = _methodTokens[tokenIndex];
                        for (int p = 0; p < token.ParametersCount; p++)
                            globalChanged |= containers.InvalidateReachable(Pop(stack));
                        if (token.HasReturnValue)
                        {
                            int cid = containers.GetId(method, idx);
                            containers.RecordArity(cid, null);
                            globalChanged |= containers.MarkVtableUnknown(cid);
                            DelegateValue result = DelegateValue.Any.UnionPayload(DelegateValue.FromContainer(cid));
                            globalChanged |= containers.MergeDynamic(cid, result);
                            stack.Add(result);
                        }
                    }
                }
                else if (op is OpCode.JMP or OpCode.JMP_L)
                {
                    if (ins.Target?.Instruction is { } targetIns)
                    {
                        if (indexByIns.TryGetValue(targetIns, out int targetIdx))
                        {
                            Enqueue(targetIdx, Snapshot([.. stack]));
                        }
                        else if (entryByFirstIns.TryGetValue(targetIns, out MethodConvert? tailTarget))
                        {
                            if (addReachable(tailTarget))
                                globalChanged = true;
                            if (stack.Count > 0 && mergeArg(tailTarget, 0, stack[^1]))
                                globalChanged = true;
                        }
                    }
                    fallThrough = false;
                }
                else if (op is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L)
                {
                    Pop(stack);
                    if (ins.Target?.Instruction is { } targetIns && indexByIns.TryGetValue(targetIns, out int targetIdx))
                        Enqueue(targetIdx, Snapshot([.. stack]));
                }
                else if (op is >= OpCode.JMPEQ and <= OpCode.JMPLE_L)
                {
                    Pop(stack);
                    Pop(stack);
                    if (ins.Target?.Instruction is { } targetIns && indexByIns.TryGetValue(targetIns, out int targetIdx))
                        Enqueue(targetIdx, Snapshot([.. stack]));
                }
                else if (op is OpCode.TRY or OpCode.TRY_L)
                {
                    int catchIdx = ins.Target?.Instruction is { } catchIns && indexByIns.TryGetValue(catchIns, out int cIdx) ? cIdx : -1;
                    int finallyIdx = ins.Target2?.Instruction is { } finallyIns && indexByIns.TryGetValue(finallyIns, out int fIdx) ? fIdx : -1;
                    if (tryFrames.Length >= MaxTryNestingDepth)
                    {
                        PropagateToHandlers(tryFrames, locals, args, stack);
                        fallThrough = false;
                    }
                    else if (catchIdx >= 0 || finallyIdx >= 0)
                    {
                        tryFrames = tryFrames.Add(new ActiveTryFrame(catchIdx, finallyIdx, IsFinally: false, EndIdx: -1, stack.Count));
                    }
                }
                else if (op is OpCode.ENDTRY or OpCode.ENDTRY_L)
                {
                    int endIdx = ins.Target?.Instruction is { } endIns && indexByIns.TryGetValue(endIns, out int eIdx) ? eIdx : -1;
                    if (!tryFrames.IsEmpty)
                    {
                        ActiveTryFrame ended = tryFrames[^1];
                        if (ended.IsFinally)
                        {
                            PropagateToHandlers(tryFrames, locals, args, stack);
                        }
                        else
                        {
                            var outer = tryFrames.RemoveAt(tryFrames.Length - 1);
                            if (ended.FinallyIdx >= 0)
                            {
                                var finFrames = outer.Add(new ActiveTryFrame(-1, ended.FinallyIdx, IsFinally: true, endIdx, ended.EntryStackDepth));
                                Enqueue(ended.FinallyIdx, new([.. stack], locals, args, finFrames));
                            }
                            else if (endIdx >= 0)
                            {
                                Enqueue(endIdx, new([.. stack], locals, args, outer));
                            }
                        }
                    }
                    else if (endIdx >= 0)
                    {
                        Enqueue(endIdx, Snapshot([.. stack]));
                    }
                    fallThrough = false;
                }
                else if (op == OpCode.ENDFINALLY)
                {
                    if (!tryFrames.IsEmpty && tryFrames[^1].IsFinally)
                    {
                        ActiveTryFrame ended = tryFrames[^1];
                        var outer = tryFrames.RemoveAt(tryFrames.Length - 1);
                        if (ended.EndIdx >= 0)
                            Enqueue(ended.EndIdx, new([.. stack], locals, args, outer));
                        else
                            PropagateToHandlers(outer, locals, args, stack);
                    }
                    fallThrough = false;
                }
                else if (op is OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG)
                {
                    fallThrough = false;
                }
                else if (op == OpCode.RET)
                {
                    if (stack.Count > 0 && mergeReturn(stack[^1]))
                        globalChanged = true;
                    fallThrough = false;
                }
                else
                {
                    ApplyValueOpStackEffect(op, stack);
                }

                if (fallThrough && idx + 1 < instructions.Count)
                    Enqueue(idx + 1, Snapshot([.. stack]));
            }

            return globalChanged;
        }

        private static bool CanInstructionFault(OpCode op) => op switch
        {
            OpCode.NOP or OpCode.PUSHA or OpCode.PUSHNULL or OpCode.PUSHT or OpCode.PUSHF or OpCode.PUSHM1
                or (>= OpCode.PUSH0 and <= OpCode.PUSH16)
                or (>= OpCode.PUSHINT8 and <= OpCode.PUSHINT256)
                or OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4
                or OpCode.INITSLOT or OpCode.INITSSLOT
                or (>= OpCode.LDSFLD0 and <= OpCode.STARG)
                or OpCode.JMP or OpCode.JMP_L or OpCode.TRY or OpCode.TRY_L
                or OpCode.ENDTRY or OpCode.ENDTRY_L or OpCode.ENDFINALLY
                or OpCode.RET or OpCode.ABORT or OpCode.ABORTMSG => false,
            _ => true,
        };

        private static bool TryApplyStackShuffle(OpCode op, List<DelegateValue> stack)
        {
            static DelegateValue Pop(List<DelegateValue> s)
            {
                if (s.Count == 0) return DelegateValue.Empty;
                DelegateValue top = s[^1];
                s.RemoveAt(s.Count - 1);
                return top;
            }

            static void BlurStack(List<DelegateValue> s, int delta)
            {
                DelegateValue acc = DelegateValue.Empty;
                foreach (DelegateValue v in s) acc = acc.UnionPayload(v);
                int newCount = Math.Max(0, s.Count + delta);
                s.Clear();
                for (int i = 0; i < newCount; i++) s.Add(acc);
            }

            switch (op)
            {
                case OpCode.DUP:
                    { DelegateValue a = Pop(stack); stack.Add(a); stack.Add(a); return true; }
                case OpCode.DROP:
                    Pop(stack); return true;
                case OpCode.NIP:
                    { DelegateValue b = Pop(stack); Pop(stack); stack.Add(b); return true; }
                case OpCode.OVER:
                    { DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(a); stack.Add(b); stack.Add(a); return true; }
                case OpCode.SWAP:
                    { DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(b); stack.Add(a); return true; }
                case OpCode.TUCK:
                    { DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(b); stack.Add(a); stack.Add(b); return true; }
                case OpCode.ROT:
                    { DelegateValue c = Pop(stack); DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(b); stack.Add(c); stack.Add(a); return true; }
                case OpCode.REVERSE3 when stack.Count >= 3:
                    stack.Reverse(stack.Count - 3, 3); return true;
                case OpCode.REVERSE4 when stack.Count >= 4:
                    stack.Reverse(stack.Count - 4, 4); return true;
                case OpCode.PICK:
                    if (Pop(stack).IntConst is int pickIdx && (uint)pickIdx < (uint)stack.Count)
                        stack.Add(stack[stack.Count - 1 - pickIdx]);
                    else
                        BlurStack(stack, 1);
                    return true;
                case OpCode.ROLL:
                    if (Pop(stack).IntConst is int rollIdx && (uint)rollIdx < (uint)stack.Count)
                    {
                        int pos = stack.Count - 1 - rollIdx;
                        DelegateValue picked = stack[pos];
                        stack.RemoveAt(pos);
                        stack.Add(picked);
                    }
                    else
                    {
                        BlurStack(stack, 0);
                    }
                    return true;
                case OpCode.XDROP:
                    if (Pop(stack).IntConst is int dropIdx && (uint)dropIdx < (uint)stack.Count)
                        stack.RemoveAt(stack.Count - 1 - dropIdx);
                    else
                        BlurStack(stack, -1);
                    return true;
                case OpCode.REVERSEN:
                    if (Pop(stack).IntConst is int revCount && revCount >= 0 && revCount <= stack.Count)
                        stack.Reverse(stack.Count - revCount, revCount);
                    else
                        BlurStack(stack, 0);
                    return true;
                default:
                    return false;
            }
        }

        private static void ApplyValueOpStackEffect(OpCode op, List<DelegateValue> stack)
        {
            (int pops, int pushes) = op switch
            {
                OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4 or OpCode.PUSHNULL or OpCode.PUSHT or OpCode.PUSHF
                    or OpCode.PUSHINT64 or OpCode.PUSHINT128 or OpCode.PUSHINT256 => (0, 1),
                OpCode.ASSERT => (1, 0),
                OpCode.ASSERTMSG => (2, 0),
                OpCode.MEMCPY => (5, 0),
                OpCode.ISNULL or OpCode.ISTYPE or OpCode.NOT or OpCode.NZ or OpCode.INC
                    or OpCode.NEGATE or OpCode.ABS or OpCode.SIGN or OpCode.INVERT or OpCode.SQRT
                    or OpCode.NEWBUFFER => (1, 1),
                OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD or OpCode.POW
                    or OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.SHL or OpCode.SHR
                    or OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL
                    or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE or OpCode.CAT or OpCode.BOOLAND or OpCode.BOOLOR
                    or OpCode.MIN or OpCode.MAX or OpCode.HASKEY or OpCode.LEFT or OpCode.RIGHT => (2, 1),
                OpCode.SUBSTR or OpCode.WITHIN or OpCode.MODMUL or OpCode.MODPOW => (3, 1),
                _ => (0, 0),
            };
            for (int i = 0; i < pops && stack.Count > 0; i++)
                stack.RemoveAt(stack.Count - 1);
            for (int i = 0; i < pushes; i++)
                stack.Add(DelegateValue.Empty);
        }

        private static bool TryDecodeSmallIntPush(Instruction ins, out int value)
        {
            OpCode op = ins.OpCode;
            if (op == OpCode.PUSHM1) { value = -1; return true; }
            if (op is >= OpCode.PUSH0 and <= OpCode.PUSH16) { value = (int)(op - OpCode.PUSH0); return true; }
            if (op == OpCode.PUSHINT8 && ins.Operand is { Length: 1 }) { value = (sbyte)ins.Operand[0]; return true; }
            if (op == OpCode.PUSHINT16 && ins.Operand is { Length: 2 }) { value = BitConverter.ToInt16(ins.Operand, 0); return true; }
            if (op == OpCode.PUSHINT32 && ins.Operand is { Length: 4 }) { value = BitConverter.ToInt32(ins.Operand, 0); return true; }
            value = 0;
            return false;
        }

        private static bool TryDecodeSlotAccess(Instruction ins, out int kind, out bool isStore, out int slotIndex)
        {
            OpCode op = ins.OpCode;
            if (op is >= OpCode.LDLOC0 and <= OpCode.LDLOC6) { kind = 0; isStore = false; slotIndex = op - OpCode.LDLOC0; return true; }
            if (op is >= OpCode.STLOC0 and <= OpCode.STLOC6) { kind = 0; isStore = true; slotIndex = op - OpCode.STLOC0; return true; }
            if (op is >= OpCode.LDARG0 and <= OpCode.LDARG6) { kind = 1; isStore = false; slotIndex = op - OpCode.LDARG0; return true; }
            if (op is >= OpCode.STARG0 and <= OpCode.STARG6) { kind = 1; isStore = true; slotIndex = op - OpCode.STARG0; return true; }
            if (op is >= OpCode.LDSFLD0 and <= OpCode.LDSFLD6) { kind = 2; isStore = false; slotIndex = op - OpCode.LDSFLD0; return true; }
            if (op is >= OpCode.STSFLD0 and <= OpCode.STSFLD6) { kind = 2; isStore = true; slotIndex = op - OpCode.STSFLD0; return true; }
            if (ins.Operand is { Length: >= 1 })
            {
                if (op == OpCode.LDLOC) { kind = 0; isStore = false; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.STLOC) { kind = 0; isStore = true; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.LDARG) { kind = 1; isStore = false; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.STARG) { kind = 1; isStore = true; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.LDSFLD) { kind = 2; isStore = false; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.STSFLD) { kind = 2; isStore = true; slotIndex = ins.Operand[0]; return true; }
            }
            kind = -1;
            isStore = false;
            slotIndex = -1;
            return false;
        }

        private IEnumerable<MethodConvert> ResolveVirtualCallTargets(
            INamedTypeSymbol receiverType,
            int slotIndex,
            IMethodSymbol targetSymbol,
            IReadOnlyCollection<ITypeSymbol>? concreteReceiverTypes,
            bool externalReceiver)
        {
            HashSet<MethodConvert> targets = new();
            HashSet<INamedTypeSymbol> candidateTypes = new(SymbolEqualityComparer.Default);

            if (!externalReceiver)
            {
                if (concreteReceiverTypes is not null)
                {
                    foreach (ITypeSymbol concreteType in concreteReceiverTypes)
                    {
                        if (concreteType is INamedTypeSymbol namedType)
                            candidateTypes.Add(namedType);
                    }
                }
            }
            else
            {
                if (!receiverType.IsAbstract)
                    candidateTypes.Add(receiverType);

                foreach (ITypeSymbol vtableType in _vtables.Keys)
                {
                    if (vtableType is INamedTypeSymbol namedType &&
                        (SymbolEqualityComparer.Default.Equals(namedType, receiverType) ||
                         Helper.InheritsFrom(namedType, receiverType)))
                    {
                        candidateTypes.Add(namedType);
                    }
                }

                foreach (MethodConvert converted in _methodsConverted)
                {
                    if (converted.Symbol.ContainingType is INamedTypeSymbol containingType &&
                        !containingType.IsAbstract &&
                        (SymbolEqualityComparer.Default.Equals(containingType, receiverType) ||
                         Helper.InheritsFrom(containingType, receiverType)))
                    {
                        candidateTypes.Add(containingType);
                    }
                }
            }

            foreach (INamedTypeSymbol namedType in candidateTypes)
            {
                IMethodSymbol[] virtualMethods = namedType.GetAllMembers()
                    .Where(p => !p.IsStatic)
                    .OfType<IMethodSymbol>()
                    .Where(p => p.IsVirtualMethod())
                    .ToArray();
                if ((uint)slotIndex >= (uint)virtualMethods.Length)
                    continue;

                IMethodSymbol resolvedSymbol = virtualMethods[slotIndex];
                if (!resolvedSymbol.IsAbstract && _methodsConverted.TryGetValue(resolvedSymbol, out MethodConvert? resolvedConvert))
                    AddWithByRefAliases(resolvedConvert, targets);
            }

            if (externalReceiver)
            {
                foreach (MethodConvert converted in _methodsConverted)
                {
                    if (converted.Symbol.ContainingType is INamedTypeSymbol containingType &&
                        (SymbolEqualityComparer.Default.Equals(containingType, receiverType) ||
                         Helper.InheritsFrom(containingType, receiverType)) &&
                        OverridesOrEquals(converted.Symbol, targetSymbol))
                    {
                        AddWithByRefAliases(converted, targets);
                    }
                }
            }

            return targets;
        }

        private void AddWithByRefAliases(MethodConvert convert, HashSet<MethodConvert> targets)
        {
            if (!targets.Add(convert))
                return;

            foreach (var ((method, _), alias) in _byRefAliasMethods)
            {
                if (ReferenceEquals(method, convert))
                    targets.Add(alias);
            }
        }

        private static bool OverridesOrEquals(IMethodSymbol candidate, IMethodSymbol target)
        {
            for (IMethodSymbol? current = candidate; current is not null; current = current.OverriddenMethod)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target.OriginalDefinition))
                    return true;
            }
            return false;
        }

        private IEnumerable<MethodConvert> EnumerateAllDelegateTargets()
        {
            foreach (MethodConvert method in _methodsConverted)
                foreach (MethodConvert target in method.DelegateTargets)
                    yield return target;

            foreach (MethodConvert lambda in _contextualLambdas)
                foreach (MethodConvert target in lambda.DelegateTargets)
                    yield return target;

            foreach (MethodConvert alias in _methodsByRefAliases)
                foreach (MethodConvert target in alias.DelegateTargets)
                    yield return target;
        }

        /// <summary>
        /// Returns <see langword="true"/> when the method's own emitted instructions contain a
        /// storage-write syscall (which also covers writes pulled in by inline expansion).
        /// </summary>
        private static bool WritesStorageDirectly(MethodConvert method)
        {
            foreach (Instruction instruction in method.Instructions)
            {
                if (instruction.OpCode != OpCode.SYSCALL || instruction.Operand is not { Length: 4 })
                    continue;
                uint token = BitConverter.ToUInt32(instruction.Operand, 0);
                if (Array.IndexOf(StorageWriteSyscalls, token) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Returns <see langword="true"/> when the method emits a tokenized call that permits state
        /// writes, or a <c>System.Contract.Call</c> whose flags are not provably read-only.
        /// </summary>
        /// <remarks>
        /// At the call the eval stack (top→down) is <c>scriptHash, method, callFlags, args</c>.
        /// The call is accepted only when the script-hash and method operands are single value
        /// pushes and the preceding flags operand is a constant without the WriteStates bit. A
        /// dynamic or otherwise unresolved flag may carry WriteStates and is therefore rejected.
        /// </remarks>
        private bool MakesWriteCapableExternalCall(MethodConvert method, IReadOnlySet<MethodConvert> invokedViaCallA)
        {
            IReadOnlyList<Instruction> instructions = method.Instructions;
            HashSet<Instruction>? branchTargets = null;
            for (int i = 0; i < instructions.Count; i++)
            {
                Instruction instruction = instructions[i];

                if (instruction.OpCode == OpCode.CALLT)
                {
                    if (instruction.Operand is not { Length: 2 })
                        return true;

                    ushort tokenIndex = BitConverter.ToUInt16(instruction.Operand, 0);
                    if (tokenIndex >= _methodTokens.Count ||
                        (_methodTokens[tokenIndex].CallFlags & CallFlags.WriteStates) != 0)
                        return true;

                    continue;
                }

                if (!IsSystemContractCall(instruction))
                    continue;

                // The standalone extern Contract.Call stub has only the syscall. Its arguments are
                // checked at the inline syscall or CALL/CALL_L emitted in each caller, unless the
                // extern stub itself was invoked dynamically as a delegate via CALLA.
                if (i == 0 && method.Symbol.IsExtern && !invokedViaCallA.Contains(method))
                    continue;
                if (i < 3)
                    return true;

                branchTargets ??= CollectBranchTargets(instructions);
                if (branchTargets.Contains(instruction) ||
                    branchTargets.Contains(instructions[i - 1]) ||
                    branchTargets.Contains(instructions[i - 2]))
                    return true;

                if (!IsSingleValuePush(instructions[i - 1].OpCode) || // scriptHash
                    !IsSingleValuePush(instructions[i - 2].OpCode) || // method
                    !TryGetPushedInteger(instructions[i - 3], out BigInteger flags)) // callFlags
                    return true;

                if ((flags & (int)CallFlags.WriteStates) != 0)
                    return true;
            }
            return false;
        }

        private static HashSet<Instruction> CollectBranchTargets(IReadOnlyList<Instruction> instructions)
        {
            HashSet<Instruction> targets = new();
            foreach (Instruction instruction in instructions)
            {
                if (instruction.Target?.Instruction is Instruction target)
                    targets.Add(target);
                if (instruction.Target2?.Instruction is Instruction target2)
                    targets.Add(target2);
            }
            return targets;
        }

        private static bool IsSystemContractCall(Instruction instruction)
        {
            if (instruction.OpCode == OpCode.SYSCALL && instruction.Operand is { Length: 4 })
                return BitConverter.ToUInt32(instruction.Operand, 0) == ApplicationEngine.System_Contract_Call.Hash;

            Instruction? target = instruction.Target?.Instruction;
            return instruction.OpCode is OpCode.CALL or OpCode.CALL_L &&
                target?.OpCode == OpCode.SYSCALL &&
                target.Operand is { Length: 4 } &&
                BitConverter.ToUInt32(target.Operand, 0) == ApplicationEngine.System_Contract_Call.Hash;
        }

        /// <summary>
        /// True for opcodes that push exactly one item onto the stack and pop nothing, so that the
        /// instruction can be skipped over when locating an argument by stack position.
        /// </summary>
        private static bool IsSingleValuePush(OpCode opCode)
        {
            if (opCode >= OpCode.PUSH0 && opCode <= OpCode.PUSH16)
                return true;
            switch (opCode)
            {
                case OpCode.PUSHINT8:
                case OpCode.PUSHINT16:
                case OpCode.PUSHINT32:
                case OpCode.PUSHINT64:
                case OpCode.PUSHINT128:
                case OpCode.PUSHINT256:
                case OpCode.PUSHM1:
                case OpCode.PUSHT:
                case OpCode.PUSHF:
                case OpCode.PUSHA:
                case OpCode.PUSHNULL:
                case OpCode.PUSHDATA1:
                case OpCode.PUSHDATA2:
                case OpCode.PUSHDATA4:
                case OpCode.LDARG0:
                case OpCode.LDARG1:
                case OpCode.LDARG2:
                case OpCode.LDARG3:
                case OpCode.LDARG4:
                case OpCode.LDARG5:
                case OpCode.LDARG6:
                case OpCode.LDARG:
                case OpCode.LDLOC0:
                case OpCode.LDLOC1:
                case OpCode.LDLOC2:
                case OpCode.LDLOC3:
                case OpCode.LDLOC4:
                case OpCode.LDLOC5:
                case OpCode.LDLOC6:
                case OpCode.LDLOC:
                case OpCode.LDSFLD0:
                case OpCode.LDSFLD1:
                case OpCode.LDSFLD2:
                case OpCode.LDSFLD3:
                case OpCode.LDSFLD4:
                case OpCode.LDSFLD5:
                case OpCode.LDSFLD6:
                case OpCode.LDSFLD:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Decodes a compile-time integer constant from a push instruction, covering the opcodes the
        /// compiler emits for a <see cref="CallFlags"/> literal. Returns <see langword="false"/> for
        /// any non-constant or non-integer push so the caller can bail out without a false positive.
        /// </summary>
        private static bool TryGetPushedInteger(Instruction instruction, out BigInteger value)
        {
            OpCode opCode = instruction.OpCode;
            if (opCode >= OpCode.PUSH0 && opCode <= OpCode.PUSH16)
            {
                value = opCode - OpCode.PUSH0;
                return true;
            }
            if (opCode == OpCode.PUSHM1)
            {
                value = BigInteger.MinusOne;
                return true;
            }
            switch (opCode)
            {
                case OpCode.PUSHINT8:
                case OpCode.PUSHINT16:
                case OpCode.PUSHINT32:
                case OpCode.PUSHINT64:
                case OpCode.PUSHINT128:
                case OpCode.PUSHINT256:
                    if (instruction.Operand is { Length: > 0 } operand)
                    {
                        value = new BigInteger(operand);
                        return true;
                    }
                    break;
            }
            value = BigInteger.Zero;
            return false;
        }
    }
}
