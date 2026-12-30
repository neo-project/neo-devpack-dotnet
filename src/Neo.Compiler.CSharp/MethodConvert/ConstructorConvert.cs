// Copyright (C) 2015-2026 The Neo Project.
//
// ConstructorConvert.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Neo.IO;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private void ProcessConstructorInitializer(SemanticModel model)
    {
        INamedTypeSymbol type = Symbol.ContainingType;
        if (type.IsValueType) return;
        INamedTypeSymbol baseType = type.BaseType!;
        if (baseType.SpecialType == SpecialType.System_Object) return;
        if (SyntaxNode is RecordDeclarationSyntax recordSyntax)
        {
            var baseCtorSyntax = recordSyntax.BaseList?.Types
                .OfType<PrimaryConstructorBaseTypeSyntax>()
                .FirstOrDefault();
            if (baseCtorSyntax is not null)
            {
                var arguments = baseCtorSyntax.ArgumentList?.Arguments.ToArray() ?? Array.Empty<ArgumentSyntax>();
                IMethodSymbol? baseCtor = baseType.InstanceConstructors.FirstOrDefault(p => p.Parameters.Length == arguments.Length);
                if (baseCtor is not null)
                {
                    // Records invoke their base constructors through a primary-constructor clause (e.g. : base(arg)).
                    // Emit the same call sequence we use for explicit constructor initializers so the positional
                    // record layout is populated correctly.
                    using (InsertSequencePoint(baseCtorSyntax))
                        CallMethodWithInstanceExpression(model, baseCtor, null, arguments);
                    return;
                }
            }
        }

        ConstructorInitializerSyntax? initializer = ((ConstructorDeclarationSyntax?)SyntaxNode)?.Initializer;
        if (initializer is null)
        {
            if (baseType.ContainingNamespace.ToString() == "Neo.SmartContract.Framework" && baseType.Name == "SmartContract")
                return;
            IMethodSymbol baseConstructor = baseType.InstanceConstructors.First(p => p.Parameters.Length == 0);
            if (baseType.DeclaringSyntaxReferences.IsEmpty && baseConstructor.GetAttributes().All(p => p.AttributeClass!.ContainingAssembly.Name != "Neo.SmartContract.Framework"))
                return;
            CallMethodWithInstanceExpression(model, baseConstructor, null);
        }
        else
        {
            IMethodSymbol baseConstructor = (IMethodSymbol)model.GetSymbolInfo(initializer).Symbol!;
            using (InsertSequencePoint(initializer))
                CallMethodWithInstanceExpression(model, baseConstructor, null, initializer.ArgumentList.Arguments.ToArray());
        }
    }

    private sealed class VirtualOverridePairComparer : IEqualityComparer<(IMethodSymbol Method, INamedTypeSymbol Type)>
    {
        public static readonly VirtualOverridePairComparer Instance = new();

        public bool Equals((IMethodSymbol Method, INamedTypeSymbol Type) x, (IMethodSymbol Method, INamedTypeSymbol Type) y) =>
            SymbolEqualityComparer.Default.Equals(x.Method, y.Method) &&
            SymbolEqualityComparer.Default.Equals(x.Type, y.Type);

        public int GetHashCode((IMethodSymbol Method, INamedTypeSymbol Type) obj) =>
            HashCode.Combine(
                SymbolEqualityComparer.Default.GetHashCode(obj.Method),
                SymbolEqualityComparer.Default.GetHashCode(obj.Type));
    }

    private sealed class MethodParameterKeyComparer : IEqualityComparer<(IMethodSymbol Method, int Ordinal)>
    {
        public static readonly MethodParameterKeyComparer Instance = new();

        public bool Equals((IMethodSymbol Method, int Ordinal) x, (IMethodSymbol Method, int Ordinal) y) =>
            x.Ordinal == y.Ordinal &&
            SymbolEqualityComparer.Default.Equals(x.Method, y.Method);

        public int GetHashCode((IMethodSymbol Method, int Ordinal) obj) =>
            HashCode.Combine(
                SymbolEqualityComparer.Default.GetHashCode(obj.Method),
                obj.Ordinal);
    }

    private sealed class DelegateValueSet
    {
        public HashSet<int> DeferredIds { get; } = new();
        public HashSet<(IMethodSymbol Method, int Ordinal)> Parameters { get; } = new(MethodParameterKeyComparer.Instance);
        public HashSet<ISymbol> Fields { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<ISymbol> CapturedSymbols { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<INamedTypeSymbol> UnknownTypes { get; } = new(SymbolEqualityComparer.Default);

        public bool IsEmpty =>
            DeferredIds.Count == 0 &&
            Parameters.Count == 0 &&
            Fields.Count == 0 &&
            CapturedSymbols.Count == 0 &&
            UnknownTypes.Count == 0;

        public DelegateValueSet Clone()
        {
            DelegateValueSet copy = new();
            copy.DeferredIds.UnionWith(DeferredIds);
            copy.Parameters.UnionWith(Parameters);
            copy.Fields.UnionWith(Fields);
            copy.CapturedSymbols.UnionWith(CapturedSymbols);
            copy.UnknownTypes.UnionWith(UnknownTypes);
            return copy;
        }

        public bool UnionWith(DelegateValueSet? other)
        {
            if (other is null || other.IsEmpty)
                return false;

            bool changed = false;
            foreach (int id in other.DeferredIds)
                changed |= DeferredIds.Add(id);
            foreach (var param in other.Parameters)
                changed |= Parameters.Add(param);
            foreach (ISymbol field in other.Fields)
                changed |= Fields.Add(field);
            foreach (ISymbol captured in other.CapturedSymbols)
                changed |= CapturedSymbols.Add(captured);
            foreach (INamedTypeSymbol type in other.UnknownTypes)
                changed |= UnknownTypes.Add(type);
            return changed;
        }
    }

    private sealed class DelegateArrayState
    {
        public DelegateValueSet?[] Elements { get; }
        public DelegateValueSet Fallback { get; } = new();
        public bool IsEscaped { get; set; }

        public DelegateArrayState(int length)
        {
            Elements = new DelegateValueSet?[length];
        }

        private DelegateArrayState(DelegateValueSet?[] elements, DelegateValueSet fallback, bool isEscaped)
        {
            Elements = elements;
            Fallback = fallback;
            IsEscaped = isEscaped;
        }

        public DelegateArrayState Clone()
        {
            var copy = new DelegateValueSet?[Elements.Length];
            for (int i = 0; i < Elements.Length; i++)
                copy[i] = Elements[i]?.Clone();
            return new DelegateArrayState(copy, Fallback.Clone(), IsEscaped);
        }

        public bool MergeFrom(DelegateArrayState other)
        {
            bool changed = false;
            if (other.IsEscaped && !IsEscaped)
            {
                IsEscaped = true;
                changed = true;
            }
            if (Elements.Length == other.Elements.Length)
            {
                for (int i = 0; i < Elements.Length; i++)
                {
                    if (other.Elements[i] is null)
                        continue;
                    if (Elements[i] is null)
                    {
                        Elements[i] = other.Elements[i]!.Clone();
                        if (!Elements[i]!.IsEmpty)
                            changed = true;
                    }
                    else
                    {
                        changed |= Elements[i]!.UnionWith(other.Elements[i]);
                    }
                }
            }
            else
            {
                foreach (var elem in other.Elements)
                    changed |= Fallback.UnionWith(elem);
            }
            changed |= Fallback.UnionWith(other.Fallback);
            return changed;
        }

        public DelegateValueSet UnionAll()
        {
            var result = Fallback.Clone();
            foreach (var elem in Elements)
                result.UnionWith(elem);
            return result;
        }
    }

    private enum NullState : byte
    {
        Unknown = 0,
        DefinitelyNonNull = 1,
        DefinitelyNull = 2
    }

    private sealed class DeferredDelegate(
        INamedTypeSymbol delegateType,
        SyntaxNode? anonymousFunction,
        IAssemblySymbol? assembly,
        IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
        IMethodSymbol? methodGroup,
        INamedTypeSymbol? receiverType,
        bool allowVirtual,
        HashSet<ISymbol>? capturedReads = null,
        HashSet<ISymbol>? capturedWrites = null)
    {
        public INamedTypeSymbol DelegateType { get; } = delegateType;
        public SyntaxNode? AnonymousFunction { get; } = anonymousFunction;
        public IAssemblySymbol? Assembly { get; } = assembly;
        public IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? TypeMap { get; } = typeMap;
        public IMethodSymbol? MethodGroup { get; } = methodGroup;
        public INamedTypeSymbol? ReceiverType { get; } = receiverType;
        public bool AllowVirtual { get; } = allowVirtual;
        public HashSet<ISymbol>? CapturedReads { get; } = capturedReads;
        public HashSet<ISymbol>? CapturedWrites { get; } = capturedWrites;
    }

    private sealed class DelegateScanState
    {
        public HashSet<int> InvokedDeferredIds { get; } = new();
        public HashSet<(IMethodSymbol Method, int Ordinal)> InvokedParameters { get; } = new(MethodParameterKeyComparer.Instance);
        public HashSet<ISymbol> InvokedFields { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<ISymbol> InvokedCapturedSymbols { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<INamedTypeSymbol> InvokedTypes { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<int> ScannedDelegates { get; } = new();
    }

    private const int MaxFixpointPasses = 64;
    private const int MaxSpecializationsPerMethod = 64;
    private const int MaxSpecializationDepth = 6;

    private sealed class DelegateEnv
    {
        public Dictionary<ISymbol, DelegateValueSet> Values { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<ISymbol, DelegateArrayState> Arrays { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<ISymbol, NullState> NullStates { get; } = new(SymbolEqualityComparer.Default);
        public bool IsReachable { get; set; } = true;

        public static DelegateEnv CreateUnreachable() => new() { IsReachable = false };

        public DelegateEnv Clone()
        {
            DelegateEnv copy = new() { IsReachable = IsReachable };
            foreach (var (key, value) in Values)
                copy.Values[key] = value.Clone();
            foreach (var (key, arr) in Arrays)
                copy.Arrays[key] = arr.Clone();
            foreach (var (key, ns) in NullStates)
                copy.NullStates[key] = ns;
            return copy;
        }

        public void SetUnreachable()
        {
            IsReachable = false;
            Values.Clear();
            Arrays.Clear();
            NullStates.Clear();
        }

        public void ReplaceWith(DelegateEnv source)
        {
            IsReachable = source.IsReachable;
            Values.Clear();
            Arrays.Clear();
            NullStates.Clear();
            if (!source.IsReachable)
                return;
            foreach (var (key, value) in source.Values)
                Values[key] = value.Clone();
            foreach (var (key, arr) in source.Arrays)
                Arrays[key] = arr.Clone();
            foreach (var (key, ns) in source.NullStates)
                NullStates[key] = ns;
        }

        public bool MergeFrom(DelegateEnv source)
        {
            if (!source.IsReachable)
                return false;

            bool wasReachable = IsReachable;
            bool changed = !wasReachable;
            IsReachable = true;
            foreach (var (key, value) in source.Values)
            {
                if (!Values.TryGetValue(key, out DelegateValueSet? existing))
                {
                    Values[key] = value.Clone();
                    if (!value.IsEmpty)
                        changed = true;
                }
                else
                {
                    changed |= existing.UnionWith(value);
                }
            }
            foreach (var (key, arr) in source.Arrays)
            {
                if (!Arrays.TryGetValue(key, out DelegateArrayState? existing))
                {
                    Arrays[key] = arr.Clone();
                    changed = true;
                }
                else
                {
                    changed |= existing.MergeFrom(arr);
                }
            }
            if (!wasReachable)
            {
                foreach (var (key, ns) in source.NullStates)
                    NullStates[key] = ns;
            }
            else
            {
                foreach (ISymbol key in NullStates.Keys.ToArray())
                {
                    NullState current = NullStates[key];
                    NullState incoming = source.NullStates.TryGetValue(key, out NullState srcState)
                        ? srcState
                        : NullState.Unknown;
                    NullState merged = current == incoming ? current : NullState.Unknown;
                    if (merged != current)
                    {
                        NullStates[key] = merged;
                        changed = true;
                    }
                }
            }
            return changed;
        }
    }

    private sealed class JumpExitTarget(SyntaxNode statement)
    {
        public SyntaxNode Statement { get; } = statement;
        public DelegateEnv Env { get; } = DelegateEnv.CreateUnreachable();
    }

    private sealed class SwitchJumpTarget(SwitchStatementSyntax switchStatement)
    {
        public SwitchStatementSyntax SwitchStatement { get; } = switchStatement;
        public Dictionary<SwitchSectionSyntax, DelegateEnv> SectionEnvs { get; } = new();
    }

    private sealed class FinallyJumpInterceptor(TryStatementSyntax tryStatement)
    {
        public TryStatementSyntax TryStatement { get; } = tryStatement;
        public Dictionary<ILabelSymbol, DelegateEnv> PendingLabels { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<JumpExitTarget, DelegateEnv> PendingJumps { get; } = new();
    }

    private void ProcessStaticFields(SemanticModel model)
    {
        HashSet<INamedTypeSymbol> initializedClasses = new(SymbolEqualityComparer.Default);
        HashSet<INamedTypeSymbol> initializingClasses = new(SymbolEqualityComparer.Default);
        HashSet<IFieldSymbol> fieldsReadDuringInitialization = new(SymbolEqualityComparer.Default);
        HashSet<IFieldSymbol> defaultInitializedFields = new(SymbolEqualityComparer.Default);
        List<Instruction> defaultInitializers = new();
        HashSet<ISymbol> reachableVisited = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> vtableVisited = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> readFieldVisited = new(SymbolEqualityComparer.Default);
        HashSet<INamedTypeSymbol> reachableReceiverTypes = new(SymbolEqualityComparer.Default);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> readFieldVirtualMethods = new(VirtualOverridePairComparer.Instance);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> readFieldScannedOverrides = new(VirtualOverridePairComparer.Instance);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> vtableVirtualMethods = new(VirtualOverridePairComparer.Instance);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> vtableScannedOverrides = new(VirtualOverridePairComparer.Instance);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> reachableVirtualMethods = new(VirtualOverridePairComparer.Instance);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> reachableScannedOverrides = new(VirtualOverridePairComparer.Instance);
        List<DeferredDelegate> deferredDelegates = new();
        HashSet<int> escapedDeferredIds = new();
        HashSet<(IMethodSymbol Method, int Ordinal)> escapedParameters = new(MethodParameterKeyComparer.Instance);
        Dictionary<(IMethodSymbol Method, int Ordinal), DelegateValueSet> parameterIncomingValues = new(MethodParameterKeyComparer.Instance);
        Dictionary<ISymbol, DelegateValueSet> fieldIncomingValues = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> escapedFields = new(SymbolEqualityComparer.Default);
        Dictionary<ISymbol, DelegateValueSet> capturedSymbolValues = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> escapedCapturedSymbols = new(SymbolEqualityComparer.Default);
        Dictionary<IMethodSymbol, HashSet<ISymbol>> methodReadFields = new(SymbolEqualityComparer.Default);
        Dictionary<IMethodSymbol, Dictionary<ISymbol, (DelegateValueSet Value, bool IsStrong)>> methodWrittenFields = new(SymbolEqualityComparer.Default);
        Dictionary<IMethodSymbol, DelegateValueSet> delegateReturns = new(SymbolEqualityComparer.Default);
        Dictionary<(IMethodSymbol Method, string ConstKey), (DelegateValueSet? ReturnValue, HashSet<(IMethodSymbol Method, int Ordinal)> InvokedParams)> specializedMethodCache = new();
        Dictionary<IMethodSymbol, int> specializationCounts = new(SymbolEqualityComparer.Default);
        HashSet<IMethodSymbol> activeSpecializedMethods = new(SymbolEqualityComparer.Default);
        int activeSpecializationDepth = 0;
        HashSet<IMethodSymbol> exportedMethodSymbols = new(_context.ExportedMethods.Select(e => e.Symbol), SymbolEqualityComparer.Default);
        Dictionary<ISymbol, ImmutableDictionary<ISymbol, int>> expansionChains = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> exceededExpansionSymbols = new(SymbolEqualityComparer.Default);
        DelegateScanState readFieldDelegates = new();
        DelegateScanState vtableDelegates = new();
        DelegateScanState reachableDelegates = new();
        Dictionary<ITypeSymbol, int> initializedVTables = new(SymbolEqualityComparer.Default);
        int initialStart = _instructions.Count;
        int staticFieldInitializationStart = initialStart;
        bool initializedAny;

        // Converting initializers and vtable methods can discover more static slots.
        // Keep vtable initialization ahead of every static field initializer.
        do
        {
            initializedAny = false;

            int vTableInitializationStart = _instructions.Count;
            foreach (var (fieldIndex, type) in _context.VTables.ToArray())
            {
                int aliasCount = _context.ByRefAliasSignatures.Count;
                if (initializedVTables.TryGetValue(type, out int initializedAliasCount) && initializedAliasCount == aliasCount)
                    continue;
                initializedVTables[type] = aliasCount;
                initializedAny = true;
                IMethodSymbol[] virtualMethods = type.GetAllMembers().OfType<IMethodSymbol>().Where(p => p.IsVirtualMethod()).ToArray();
                for (int i = virtualMethods.Length - 1; i >= 0; i--)
                {
                    IMethodSymbol method = virtualMethods[i];
                    if (!HasByRefAliasVariants(method))
                    {
                        if (method.IsAbstract)
                            Push((object?)null);
                        else
                            InvokeMethod(model, method, isVTableEntry: true);
                        continue;
                    }

                    for (int aliasIndex = aliasCount - 1; aliasIndex >= 0; aliasIndex--)
                    {
                        if (method.IsAbstract)
                        {
                            Push((object?)null);
                        }
                        else
                        {
                            MethodConvert convert = _context.ConvertMethod(model, method);
                            MethodConvert alias = _context.AddByRefAliasMethod(convert, _context.ByRefAliasSignatures[aliasIndex]);
                            InvokeMethod(alias, isVTableEntry: true);
                        }
                    }
                    if (method.IsAbstract)
                        Push((object?)null);
                    else
                        InvokeMethod(model, method, isVTableEntry: true);
                    Push(aliasCount + 1);
                    AddInstruction(OpCode.PACK);
                }
                Push(virtualMethods.Length);
                AddInstruction(OpCode.PACK);
                AccessSlot(OpCode.STSFLD, fieldIndex);
            }

            if (vTableInitializationStart < _instructions.Count)
            {
                var vTableInitialization = _instructions[vTableInitializationStart..];
                _instructions.RemoveRange(vTableInitializationStart, vTableInitialization.Count);
                _instructions.InsertRange(staticFieldInitializationStart, vTableInitialization);
                staticFieldInitializationStart += vTableInitialization.Count;
            }

            InitializeClass(_context.TargetContract);

            if (Symbol.MethodKind == MethodKind.StaticConstructor)
            {
                ScanMember(Symbol, reachableVisited, vtableVirtualMethods, vtableScannedOverrides, vtableDelegates, recordReadFields: false, registerVTables: true);
            }

            foreach (var exported in _context.ExportedMethods)
            {
                if (exported.Symbol.Name != "_initialize")
                {
                    if (!exported.Symbol.IsStatic)
                        RecordReachableReceiverType(_context.TargetContract);
                    ScanMember(exported.Symbol, reachableVisited, reachableVirtualMethods, reachableScannedOverrides, reachableDelegates, recordReadFields: false);
                }
            }

            if (_context.ExportedMethods.Any(e => _context.NeedInstanceConstructor(e.Symbol)))
            {
                RecordReachableReceiverType(_context.TargetContract);
                ScanMember(
                    _context.TargetContract.InstanceConstructors.FirstOrDefault(c => c.Parameters.IsEmpty),
                    reachableVisited,
                    reachableVirtualMethods,
                    reachableScannedOverrides,
                    reachableDelegates,
                    recordReadFields: false);
            }

            bool drainedAny;
            do
            {
                drainedAny = false;
                drainedAny |= DrainVirtualOverrides(readFieldVisited, readFieldVirtualMethods, readFieldScannedOverrides, readFieldDelegates, recordReadFields: true, registerVTables: true);
                drainedAny |= DrainDeferredDelegates(readFieldVisited, readFieldVirtualMethods, readFieldScannedOverrides, readFieldDelegates, recordReadFields: true, registerVTables: true);
                drainedAny |= DrainVirtualOverrides(reachableVisited, vtableVirtualMethods, vtableScannedOverrides, vtableDelegates, recordReadFields: false, registerVTables: true);
                drainedAny |= DrainDeferredDelegates(reachableVisited, vtableVirtualMethods, vtableScannedOverrides, vtableDelegates, recordReadFields: false, registerVTables: true);
                drainedAny |= DrainVirtualOverrides(reachableVisited, reachableVirtualMethods, reachableScannedOverrides, reachableDelegates, recordReadFields: false, registerVTables: false);
                drainedAny |= DrainDeferredDelegates(reachableVisited, reachableVirtualMethods, reachableScannedOverrides, reachableDelegates, recordReadFields: false, registerVTables: false);
            }
            while (drainedAny);
        }
        while (initializedAny);

        // Create 1-element boxes for boxed static fields before any default or explicit
        // field initializers run, so initializers and helpers can safely access box[0].
        int boxedDefaultsStart = _instructions.Count;
        foreach (IFieldSymbol field in _context.StaticFieldSymbols.Where(_context.IsBoxedStaticField).ToArray())
        {
            defaultInitializedFields.Add(field);
            PushDefault(field.Type);
            Push(1);
            AddInstruction(OpCode.PACK);
            AccessSlot(OpCode.STSFLD, _context.AddStaticField(field));
        }
        List<Instruction> boxedInitializers = _instructions[boxedDefaultsStart..];
        _instructions.RemoveRange(boxedDefaultsStart, boxedInitializers.Count);

        // INITSSLOT fills every slot with Null. Fields reached by an initializer
        // need their C# defaults before that initializer can read them.
        int defaultsStart = _instructions.Count;
        foreach (IFieldSymbol field in _context.StaticFieldSymbols.Where(fieldsReadDuringInitialization.Contains).ToArray())
        {
            if (defaultInitializedFields.Contains(field)) continue;
            if (!field.Type.IsStructArray() && field.Type.TypeKind != TypeKind.Enum
                && field.Type.GetStackItemType() != VM.Types.StackItemType.Integer
                && field.Type.GetStackItemType() != VM.Types.StackItemType.Boolean)
                continue;

            PushDefault(field.Type);
            AccessSlot(OpCode.STSFLD, _context.AddStaticField(field));
        }
        defaultInitializers.InsertRange(0, boxedInitializers);
        defaultInitializers.AddRange(_instructions[defaultsStart..]);
        _instructions.RemoveRange(defaultsStart, _instructions.Count - defaultsStart);
        // C# initializes all fields to their defaults before running explicit initializers.
        // A later field without an initializer must not overwrite an earlier assignment.
        _instructions.InsertRange(initialStart, defaultInitializers);
        if (initialStart > 0 && _instructions.Count > initialStart)
        {
            var staticInitialization = _instructions[initialStart..];
            _instructions.RemoveRange(initialStart, staticInitialization.Count);
            _instructions.InsertRange(0, staticInitialization);
        }

        ImmutableDictionary<ISymbol, int> GetExpansionChain(ISymbol? symbol)
            => symbol is not null && expansionChains.TryGetValue(symbol, out ImmutableDictionary<ISymbol, int>? chain)
                ? chain
                : CompilationContext.EmptyGenericExpansionChain;

        void RecordExpansionChain(ISymbol symbol, ImmutableDictionary<ISymbol, int> chain)
        {
            if (expansionChains.TryGetValue(symbol, out ImmutableDictionary<ISymbol, int>? existing))
            {
                if (CompilationContext.IsBetterGenericExpansionChain(chain, existing))
                    expansionChains[symbol] = chain;
            }
            else
            {
                expansionChains[symbol] = chain;
            }
        }

        void RecordSubstitutedSymbol(ISymbol substituted, ImmutableDictionary<ISymbol, int> parentChain, int parentTypeDepth)
        {
            int substitutedTypeDepth = substituted switch
            {
                IMethodSymbol methodSymbol => GetGenericDepth(methodSymbol),
                INamedTypeSymbol namedType => GetGenericTypeDepth(namedType),
                ITypeSymbol typeSymbol => GetGenericTypeDepth(typeSymbol),
                _ => 0
            };
            if (!CompilationContext.TryAdvanceGenericExpansionChain(
                    parentChain,
                    substituted,
                    substitutedTypeDepth,
                    parentTypeDepth,
                    out ImmutableDictionary<ISymbol, int> nextChain))
            {
                exceededExpansionSymbols.Add(substituted);
                if (substituted is IMethodSymbol { ContainingType: { } exceededContaining })
                    exceededExpansionSymbols.Add(exceededContaining);
                return;
            }
            RecordExpansionChain(substituted, nextChain);
            if (substituted is IMethodSymbol { ContainingType: { } containing })
                RecordExpansionChain(containing, nextChain);
        }

        void InitializeClass(INamedTypeSymbol @class)
        {
            // Types from metadata (string, Math, ...) and open generic definitions have no concrete static slots.
            if (@class.DeclaringSyntaxReferences.IsEmpty || ContainsTypeParameters(@class)) return;
            if (exceededExpansionSymbols.Contains(@class))
            {
                if (@class.GetMembers().OfType<IFieldSymbol>().Any(f => f.IsStatic && !f.IsConst))
                    throw new CompilationException(@class, DiagnosticId.SyntaxNotSupported,
                        $"Generic static initializer instantiation depth exceeded the supported limit ({MaxGenericTypeDepth}) for '{@class}'.");
                return;
            }
            ImmutableDictionary<ISymbol, int> classChain = GetExpansionChain(@class);
            if (initializedClasses.Contains(@class)) return;

            if (@class.BaseType is { } baseType)
            {
                if (CompilationContext.TryAdvanceGenericExpansionChain(
                        classChain,
                        baseType,
                        GetGenericTypeDepth(baseType),
                        GetGenericTypeDepth(@class),
                        out ImmutableDictionary<ISymbol, int> baseChain))
                {
                    RecordExpansionChain(baseType, baseChain);
                }
                else
                {
                    exceededExpansionSymbols.Add(baseType);
                }
                InitializeClass(baseType);
            }

            if (initializedClasses.Contains(@class) || !initializingClasses.Add(@class)) return;

            // Follow calls and property getters as well as direct field reads. A helper can
            // read a field in a class that has not been initialized yet.
            HashSet<ISymbol> classVisited = new(SymbolEqualityComparer.Default);
            HashSet<(IMethodSymbol, INamedTypeSymbol)> classVirtualMethods = new(VirtualOverridePairComparer.Instance);
            HashSet<(IMethodSymbol, INamedTypeSymbol)> classScannedOverrides = new(VirtualOverridePairComparer.Instance);
            DelegateScanState classDelegates = new();
            foreach (IFieldSymbol field in @class.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsConst || !field.IsStatic) continue;
                ScanFieldInitializer(field, classVisited, classVirtualMethods, classScannedOverrides, classDelegates);
            }
            bool classDrained;
            do
            {
                classDrained = false;
                classDrained |= DrainVirtualOverrides(classVisited, classVirtualMethods, classScannedOverrides, classDelegates, recordReadFields: true, registerVTables: true);
                classDrained |= DrainDeferredDelegates(classVisited, classVirtualMethods, classScannedOverrides, classDelegates, recordReadFields: true, registerVTables: true);
            }
            while (classDrained);

            initializingClasses.Remove(@class);
            if (initializedClasses.Add(@class))
            {
                initializedAny = true;
                foreach (IFieldSymbol field in @class.GetMembers().OfType<IFieldSymbol>())
                {
                    if (field.IsConst || !field.IsStatic) continue;
                    int start = _instructions.Count;
                    bool defaultOnly = false;
                    _context.RecordGenericExpansionChain(@class, classChain);
                    ProcessFieldInitializer(model, field, null, () =>
                    {
                        StoreStaticField(field);
                    }, () => defaultOnly = true);
                    if (defaultOnly)
                    {
                        defaultInitializedFields.Add(field);
                        if (!_context.IsBoxedStaticField(field))
                            defaultInitializers.AddRange(_instructions[start..]);
                        _instructions.RemoveRange(start, _instructions.Count - start);
                    }
                }
            }
        }

        void RecordReachableReceiverType(ITypeSymbol? type)
        {
            if (type is not INamedTypeSymbol named) return;
            if (named.IsAbstract || named.TypeKind == TypeKind.Interface ||
                named.DeclaringSyntaxReferences.IsEmpty || ContainsTypeParameters(named) ||
                exceededExpansionSymbols.Contains(named))
                return;

            reachableReceiverTypes.Add(named);
        }

        void RegisterCreatedTypeVTable(INamedTypeSymbol type)
        {
            if (type.IsRecord || type.DeclaringSyntaxReferences.IsEmpty || ContainsTypeParameters(type) ||
                !type.GetAllMembers().OfType<IMethodSymbol>().Any(p => !p.IsStatic && p.IsVirtualMethod()))
                return;

            int slotsBefore = _context.StaticFieldCount;
            _context.AddVTable(type);
            if (_context.StaticFieldCount != slotsBefore)
                initializedAny = true;
        }

        void ScanDependencies(
            SyntaxNode syntax,
            IAssemblySymbol assembly,
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields = true,
            bool registerVTables = true,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap = null,
            IMethodSymbol? currentMethod = null,
            INamedTypeSymbol? currentContainingType = null,
            ISymbol? initializerDelegateTarget = null,
            IReadOnlyDictionary<IParameterSymbol, object?>? constantParamValues = null,
            bool isSpecializedCall = false,
            ISymbol? currentAnonymousOwner = null)
        {
            if (assembly is not ISourceAssemblySymbol sourceAssembly) return;
            SemanticModel semanticModel = sourceAssembly.Compilation.GetSemanticModel(syntax.SyntaxTree);
            Compilation compilation = sourceAssembly.Compilation;

            ImmutableDictionary<ISymbol, int> currentExpansionChain = currentMethod is not null
                ? GetExpansionChain(currentMethod)
                : GetExpansionChain(currentContainingType);
            int currentTypeDepth = currentMethod is not null
                ? GetGenericDepth(currentMethod)
                : (currentContainingType is not null ? GetGenericTypeDepth(currentContainingType) : 0);

            ITypeSymbol? SubstituteType(ITypeSymbol? type, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                ITypeSymbol? substituted = SubstituteTypeCore(type, map, comp);
                if (substituted is INamedTypeSymbol named && type is not null && !SymbolEqualityComparer.Default.Equals(substituted, type))
                    RecordSubstitutedSymbol(named, currentExpansionChain, currentTypeDepth);
                return substituted;
            }

            IFieldSymbol SubstituteField(IFieldSymbol field, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                IFieldSymbol substituted = SubstituteFieldCore(field, map, comp);
                if (!SymbolEqualityComparer.Default.Equals(substituted.ContainingType, field.ContainingType))
                    RecordSubstitutedSymbol(substituted.ContainingType, currentExpansionChain, currentTypeDepth);
                return substituted;
            }

            IPropertySymbol SubstituteProperty(IPropertySymbol property, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                IPropertySymbol substituted = SubstitutePropertyCore(property, map, comp);
                if (!SymbolEqualityComparer.Default.Equals(substituted.ContainingType, property.ContainingType))
                    RecordSubstitutedSymbol(substituted.ContainingType, currentExpansionChain, currentTypeDepth);
                return substituted;
            }

            IMethodSymbol? SubstituteMethod(IMethodSymbol? method, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                IMethodSymbol? substituted = SubstituteMethodCore(method, map, comp);
                if (substituted is not null && method is not null && !SymbolEqualityComparer.Default.Equals(substituted, method.ReducedFrom ?? method))
                    RecordSubstitutedSymbol(substituted, currentExpansionChain, currentTypeDepth);
                return substituted;
            }

            bool hasLabeledJump = ContainsLabeledJump(syntax);
            HashSet<ISymbol> capturedDelegateSymbols = CollectCapturedDelegateSymbols(syntax, semanticModel);
            HashSet<ISymbol> createdClosureCapturedSymbols = new(SymbolEqualityComparer.Default);
            HashSet<ISymbol> currentMethodReadFields = new(SymbolEqualityComparer.Default);
            HashSet<ISymbol> currentMethodStaticWrites = new(SymbolEqualityComparer.Default);
            HashSet<ISymbol> trackedDelegateParameters = new(SymbolEqualityComparer.Default);
            HashSet<ISymbol> localDeclaredSymbols = CollectDeclaredSymbols(syntax, semanticModel);
            DelegateEnv rootEnv = new();
            DelegateValueSet? returnValues = null;
            Dictionary<ILabelSymbol, DelegateEnv> labelEnvs = new(SymbolEqualityComparer.Default);
            bool labelEnvsChanged = false;
            Stack<JumpExitTarget> breakTargetStack = new();
            Stack<JumpExitTarget> continueTargetStack = new();
            Stack<SwitchJumpTarget> switchGotoStack = new();
            Stack<FinallyJumpInterceptor> finallyJumpStack = new();
            JumpExitTarget? returnTarget = null;
            // Reuse the walk's fallthrough and continue paths when checking catch reachability.
            HashSet<SyntaxNode>? reachableLoopTails = null;
            Dictionary<ExpressionSyntax, bool>? coalesceRightMayRun = null;
            Dictionary<ISymbol, ISymbol>? refLocals = null;
            Dictionary<int, Dictionary<ISymbol, NullState>>? capturedNullWrites = null;
            Dictionary<int, ISymbol>? capturedCalls = null;
            Stack<DelegateEnv> tryThrowEnvStack = new();
            bool isAnonymousScope = syntax is AnonymousFunctionExpressionSyntax;

            if (currentMethod is not null &&
                currentMethod.MethodKind is MethodKind.Ordinary or MethodKind.Constructor or MethodKind.LocalFunction)
            {
                foreach (IParameterSymbol origParam in currentMethod.OriginalDefinition.Parameters)
                {
                    if (SubstituteType(origParam.Type, typeMap, compilation) is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } paramDelegateType)
                        continue;

                    trackedDelegateParameters.Add(origParam);
                    var paramKey = (currentMethod, origParam.Ordinal);
                    if (origParam.RefKind is RefKind.Ref or RefKind.Out)
                    {
                        escapedParameters.Add(paramKey);
                        rootEnv.Values[origParam] = CreateUnknownValue(paramDelegateType);
                    }
                    else
                    {
                        rootEnv.Values[origParam] = CreateParameterValue(paramKey);
                    }
                }
            }

            if (initializerDelegateTarget is not null && syntax is ExpressionSyntax initExpr)
            {
                DelegateValueSet? initVal = WalkNode(initExpr, rootEnv, valueConsumed: true);
                RecordFieldIncomingValue(initializerDelegateTarget, initVal);
                return;
            }

            if (!hasLabeledJump)
            {
                WalkNode(syntax, rootEnv, valueConsumed: false);
            }
            else
            {
                foreach (LabeledStatementSyntax labeled in syntax.DescendantNodesAndSelf(descendIntoChildren: child =>
                    ReferenceEquals(child, syntax) ||
                    child is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
                    .OfType<LabeledStatementSyntax>())
                {
                    if (semanticModel.GetDeclaredSymbol(labeled) is ILabelSymbol labelSym &&
                        !labelEnvs.ContainsKey(labelSym))
                    {
                        labelEnvs[labelSym] = DelegateEnv.CreateUnreachable();
                    }
                }

                DelegateEnv lastPassEnv = rootEnv;
                bool converged = false;
                for (int pass = 0; pass < MaxFixpointPasses; pass++)
                {
                    labelEnvsChanged = false;
                    lastPassEnv = rootEnv.Clone();
                    WalkNode(syntax, lastPassEnv, valueConsumed: false);
                    if (!labelEnvsChanged)
                    {
                        converged = true;
                        break;
                    }
                }

                if (!converged)
                {
                    WidenReferencedSymbols(syntax, labelEnvs.Values, lastPassEnv);
                    WalkNode(syntax, rootEnv.Clone(), valueConsumed: false);
                }
            }

            // Publish only after the complete body has been scanned. Recursive calls
            // without a completed result keep the conservative type fallback.
            if (!isSpecializedCall && currentMethod is not null)
            {
                if (returnValues is not null)
                    delegateReturns[currentMethod] = returnValues;
                methodReadFields[currentMethod] = currentMethodReadFields;
                if (currentMethodStaticWrites.Count > 0)
                {
                    if (!methodWrittenFields.TryGetValue(currentMethod, out var writes))
                    {
                        writes = new(SymbolEqualityComparer.Default);
                        methodWrittenFields[currentMethod] = writes;
                    }
                    bool flushGlobally = currentMethod.MethodKind == MethodKind.StaticConstructor ||
                        exportedMethodSymbols.Contains(currentMethod);
                    foreach (ISymbol writtenField in currentMethodStaticWrites)
                    {
                        if (rootEnv.IsReachable && rootEnv.Values.TryGetValue(writtenField, out DelegateValueSet? finalVal))
                        {
                            writes[writtenField] = (finalVal.Clone(), true);
                            if (flushGlobally)
                                RecordFieldIncomingValue(writtenField, finalVal);
                        }
                        else if (flushGlobally)
                        {
                            // Already flushed on return/throw paths or recorded when written.
                        }
                    }
                }
            }
            else if (isSpecializedCall && currentMethod is not null)
            {
                if (returnValues is not null)
                    delegateReturns.TryAdd(currentMethod, delegateReturns.GetValueOrDefault(currentMethod) ?? returnValues);
                if (currentMethodReadFields.Count > 0)
                {
                    if (!methodReadFields.TryGetValue(currentMethod, out var existingReads))
                        methodReadFields[currentMethod] = currentMethodReadFields;
                    else
                        existingReads.UnionWith(currentMethodReadFields);
                }
            }

            void WalkReturnExpression(ExpressionSyntax expression, DelegateEnv env)
            {
                DelegateValueSet? value = WalkNode(expression, env, valueConsumed: currentMethod is not null && IsDelegateType(currentMethod.ReturnType));
                if (currentMethod?.ReturnType is INamedTypeSymbol { TypeKind: TypeKind.Delegate } returnType)
                {
                    returnValues ??= new DelegateValueSet();
                    if (value is not null)
                        returnValues.UnionWith(value);
                    else if (!UnwrapDelegateReceiver(expression).IsKind(SyntaxKind.NullLiteralExpression))
                        returnValues.UnknownTypes.Add(returnType);
                }
                else if (value is not null)
                {
                    EscapeDelegateValueLocal(value, env);
                }

                if (!isSpecializedCall && currentMethod is not null &&
                    (currentMethod.MethodKind == MethodKind.StaticConstructor || exportedMethodSymbols.Contains(currentMethod)))
                {
                    foreach (ISymbol writtenField in currentMethodStaticWrites)
                    {
                        if (env.Values.TryGetValue(writtenField, out DelegateValueSet? val))
                            RecordFieldIncomingValue(writtenField, val);
                    }
                }
            }

            void FlushCapturedSymbol(ISymbol capturedSym, DelegateEnv env)
            {
                if (env.Values.TryGetValue(capturedSym, out DelegateValueSet? val))
                    RecordCapturedIncomingValue(capturedSym, val);
            }

            void EscapeDelegateValueLocal(DelegateValueSet? value, DelegateEnv env)
            {
                if (value is null || value.IsEmpty)
                    return;

                foreach (int id in value.DeferredIds)
                {
                    escapedDeferredIds.Add(id);
                    if (id >= 0 && id < deferredDelegates.Count)
                    {
                        DeferredDelegate dd = deferredDelegates[id];
                        if (dd.CapturedReads is not null)
                        {
                            foreach (ISymbol cs in dd.CapturedReads)
                            {
                                escapedCapturedSymbols.Add(cs);
                                FlushCapturedSymbol(cs, env);
                            }
                        }
                        if (dd.CapturedWrites is not null)
                        {
                            foreach (ISymbol cs in dd.CapturedWrites)
                            {
                                escapedCapturedSymbols.Add(cs);
                                FlushCapturedSymbol(cs, env);
                            }
                        }
                    }
                }
                foreach (var paramKey in value.Parameters)
                    escapedParameters.Add(paramKey);
                foreach (ISymbol fieldSym in value.Fields)
                    escapedFields.Add(fieldSym);
                foreach (ISymbol capSym in value.CapturedSymbols)
                {
                    escapedCapturedSymbols.Add(capSym);
                    FlushCapturedSymbol(capSym, env);
                }
            }

            void FlushCapturedSymbolsForInvoke(DelegateValueSet? receiverVal, DelegateEnv env, bool definite = false)
            {
                ApplyCapturedNullWrites(receiverVal, env, definite);
                if (receiverVal is null || receiverVal.UnknownTypes.Count > 0 || receiverVal.Parameters.Count > 0 ||
                    receiverVal.Fields.Count > 0 || receiverVal.CapturedSymbols.Count > 0)
                {
                    foreach (ISymbol cs in createdClosureCapturedSymbols)
                        FlushCapturedSymbol(cs, env);
                    return;
                }

                foreach (int id in receiverVal.DeferredIds)
                {
                    if (id < 0 || id >= deferredDelegates.Count)
                        continue;
                    DeferredDelegate dd = deferredDelegates[id];
                    if (dd.CapturedReads is not null)
                    {
                        foreach (ISymbol cs in dd.CapturedReads)
                            FlushCapturedSymbol(cs, env);
                    }
                    if (dd.CapturedWrites is not null)
                    {
                        foreach (ISymbol cs in dd.CapturedWrites)
                        {
                            if (env.Values.TryGetValue(cs, out var cur))
                                cur.CapturedSymbols.Add(cs);
                            else
                                env.Values[cs] = CreateCapturedValue(cs);
                        }
                    }
                }
            }

            static DelegateValueSet CreateDeferredValue(int id)
            {
                DelegateValueSet value = new();
                value.DeferredIds.Add(id);
                return value;
            }

            static DelegateValueSet CreateParameterValue((IMethodSymbol Method, int Ordinal) paramKey)
            {
                DelegateValueSet value = new();
                value.Parameters.Add(paramKey);
                return value;
            }

            static DelegateValueSet CreateFieldValue(ISymbol fieldSym)
            {
                DelegateValueSet value = new();
                value.Fields.Add(fieldSym);
                return value;
            }

            static DelegateValueSet CreateCapturedValue(ISymbol capturedSym)
            {
                DelegateValueSet value = new();
                value.CapturedSymbols.Add(capturedSym);
                return value;
            }

            static DelegateValueSet CreateUnknownValue(INamedTypeSymbol delegateType)
            {
                DelegateValueSet value = new();
                value.UnknownTypes.Add(delegateType);
                return value;
            }

            ISymbol? TryGetTrackedStaticDelegateStorage(ISymbol? symbol)
            {
                if (symbol is IFieldSymbol { IsStatic: true, IsConst: false } field)
                {
                    field = SubstituteField(field, typeMap, compilation);
                    return IsDelegateType(SubstituteType(field.Type, typeMap, compilation)) ? field : null;
                }
                if (symbol is IPropertySymbol { IsStatic: true } prop)
                {
                    prop = SubstituteProperty(prop, typeMap, compilation);
                    return IsAutoProperty(prop) && IsDelegateType(SubstituteType(prop.Type, typeMap, compilation)) ? prop : null;
                }
                return null;
            }

            static bool IsStaticDelegateStorage(ISymbol symbol)
                => symbol is IFieldSymbol { IsStatic: true, IsConst: false } || symbol is IPropertySymbol { IsStatic: true };

            bool IsTrackedDelegateSymbol(ISymbol? symbol)
            {
                if (symbol is ILocalSymbol local && IsDelegateType(SubstituteType(local.Type, typeMap, compilation)))
                    return true;
                if (symbol is IParameterSymbol param && (trackedDelegateParameters.Contains(param) ||
                    (isAnonymousScope && IsDelegateType(SubstituteType(param.Type, typeMap, compilation)))))
                    return true;
                return TryGetTrackedStaticDelegateStorage(symbol) is not null;
            }

            DelegateValueSet CreateUnknownValueForSymbol(ISymbol symbol)
            {
                ITypeSymbol? rawType = symbol switch
                {
                    ILocalSymbol local => local.Type,
                    IParameterSymbol param => param.Type,
                    IFieldSymbol field => field.Type,
                    IPropertySymbol prop => prop.Type,
                    _ => null
                };
                return SubstituteType(rawType, typeMap, compilation) is INamedTypeSymbol { TypeKind: TypeKind.Delegate } named
                    ? CreateUnknownValue(named)
                    : new DelegateValueSet();
            }

            bool IsOuterCapturedDelegate(ISymbol symbol)
                => isAnonymousScope && symbol is ILocalSymbol or IParameterSymbol && !localDeclaredSymbols.Contains(symbol);

            void AssignTrackedSymbol(ISymbol symbol, DelegateValueSet? value, bool isStrong, DelegateEnv env)
            {
                bool isStaticStorage = IsStaticDelegateStorage(symbol);
                if (isStaticStorage)
                {
                    InitializeClass(symbol.ContainingType);
                    currentMethodStaticWrites.Add(symbol);
                }

                if (IsOuterCapturedDelegate(symbol))
                {
                    RecordCapturedIncomingValue(symbol, value);
                    return;
                }

                if (escapedCapturedSymbols.Contains(symbol))
                    RecordCapturedIncomingValue(symbol, value);

                DelegateValueSet assigned = value?.Clone() ?? new DelegateValueSet();
                bool keepStrong = isStrong && !escapedCapturedSymbols.Contains(symbol);
                if (keepStrong)
                {
                    env.Values[symbol] = assigned;
                }
                else
                {
                    if (!env.Values.TryGetValue(symbol, out DelegateValueSet? existing))
                        env.Values[symbol] = assigned;
                    else
                        existing.UnionWith(assigned);
                }

                foreach (var throwEnv in tryThrowEnvStack)
                {
                    throwEnv.IsReachable = true;
                    if (!throwEnv.Values.TryGetValue(symbol, out DelegateValueSet? throwExisting))
                        throwEnv.Values[symbol] = assigned.Clone();
                    else
                        throwExisting.UnionWith(assigned);
                }
            }

            // Like BindRefLocal, bind to the original storage, not a copy of its current value.
            // ValidateRefReassignment permits rebinding only in straight-line code.
            ISymbol ResolveLocal(ISymbol symbol) => refLocals?.GetValueOrDefault(symbol) ?? symbol;

            void BindLocalAlias(ISymbol alias, RefExpressionSyntax reference)
            {
                if (UnwrapDelegateReceiver(reference.Expression) is IdentifierNameSyntax id &&
                    semanticModel.GetSymbolInfo(id).Symbol is { } target && target is ILocalSymbol or IParameterSymbol)
                    (refLocals ??= new(SymbolEqualityComparer.Default))[alias] = ResolveLocal(target);
                else
                    refLocals?.Remove(alias);
            }

            void SetNullState(ISymbol symbol, NullState state, DelegateEnv env)
            {
                env.NullStates[symbol] = state;
                foreach (DelegateEnv throwEnv in tryThrowEnvStack)
                    if (throwEnv.NullStates.TryGetValue(symbol, out var prior) && state != prior)
                        throwEnv.NullStates[symbol] = NullState.Unknown;
            }

            void ApplyCapturedNullWrites(DelegateValueSet? targets, DelegateEnv env, bool definite)
            {
                if (capturedNullWrites is null)
                    return;
                // A relay captures the variable. Resolve it at invocation, after any reassignment.
                // Bound the number of hops to handle cycles.
                for (int remaining = capturedCalls?.Count ?? 0; ; remaining--)
                {
                    var knownIds = targets is { UnknownTypes.Count: 0, Parameters.Count: 0, Fields.Count: 0, CapturedSymbols.Count: 0 }
                        ? targets.DeferredIds : null;
                    foreach (var (id, writes) in capturedNullWrites)
                    {
                        if (knownIds is not null && !knownIds.Contains(id))
                            continue;
                        foreach (var (symbol, state) in writes)
                        {
                            if (env.NullStates.GetValueOrDefault(symbol) != state)
                                SetNullState(symbol, definite && knownIds?.Count == 1 ? state : NullState.Unknown, env);
                        }
                    }
                    if (remaining == 0 || knownIds?.Count != 1 || !capturedCalls!.TryGetValue(knownIds.Single(), out var receiver))
                        break;
                    targets = env.Values.GetValueOrDefault(receiver);
                }
            }

            NullState GetExpressionNullState(ExpressionSyntax expr, DelegateEnv env)
            {
                if (semanticModel.GetConversion(expr).IsUserDefined)
                    return NullState.Unknown;
                expr = UnwrapDelegateReceiver(expr);
                if (expr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.NullLiteralExpression))
                    return NullState.DefinitelyNull;
                if (expr is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax
                    or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax
                    or CollectionExpressionSyntax or AnonymousFunctionExpressionSyntax
                    or InterpolatedStringExpressionSyntax or TypeOfExpressionSyntax or ThisExpressionSyntax)
                {
                    return NullState.DefinitelyNonNull;
                }

                if (semanticModel.GetConstantValue(expr) is { HasValue: true } constVal)
                    return constVal.Value is null ? NullState.DefinitelyNull : NullState.DefinitelyNonNull;

                if (expr is IdentifierNameSyntax && !IsQualifiedNameChild(expr) &&
                    semanticModel.GetSymbolInfo(expr).Symbol is ISymbol sym)
                {
                    sym = ResolveLocal(sym);
                    if (sym is IParameterSymbol param && constantParamValues is not null &&
                        constantParamValues.TryGetValue(param.OriginalDefinition, out object? paramConst))
                    {
                        return paramConst is null ? NullState.DefinitelyNull : NullState.DefinitelyNonNull;
                    }
                    if (!capturedDelegateSymbols.Contains(sym) &&
                        env.NullStates.TryGetValue(sym, out NullState trackedState))
                    {
                        return trackedState;
                    }
                }

                ITypeSymbol? exprType = SubstituteType(semanticModel.GetTypeInfo(expr).Type, typeMap, compilation);
                if (exprType is not null && exprType.IsValueType && exprType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                    return NullState.DefinitelyNonNull;

                return NullState.Unknown;
            }

            bool? EvalStaticBool(ExpressionSyntax expression)
                => TryGetStaticBoolWithParams(semanticModel, expression, constantParamValues);

            NullState GetCoalesceLeftState(ExpressionSyntax left, DelegateEnv env)
            {
                var state = GetExpressionNullState(left, env);
                if (tryThrowEnvStack.Count > 0)
                {
                    // A loop can visit the same expression with different incoming values.
                    coalesceRightMayRun ??= new();
                    coalesceRightMayRun[left] = state != NullState.DefinitelyNonNull || coalesceRightMayRun.GetValueOrDefault(left);
                }
                return state;
            }

            void MarkAssignmentTargetsUnknown(SyntaxNode targetNode, DelegateEnv env)
            {
                foreach (SyntaxNode descendant in targetNode.DescendantNodesAndSelf())
                {
                    ISymbol? sym = descendant switch
                    {
                        SingleVariableDesignationSyntax desig => semanticModel.GetDeclaredSymbol(desig),
                        IdentifierNameSyntax id when !IsQualifiedNameChild(id) => semanticModel.GetSymbolInfo(id).Symbol,
                        _ => null
                    };
                    if (sym is not null)
                    {
                        sym = ResolveLocal(sym);
                        SetNullState(sym, NullState.Unknown, env);
                        if (env.Arrays.TryGetValue(sym, out var arr))
                        {
                            EscapeArrayState(arr, env);
                            env.Arrays.Remove(sym);
                        }
                        if (IsTrackedDelegateSymbol(sym))
                        {
                            ISymbol storage = TryGetTrackedStaticDelegateStorage(sym) ?? sym;
                            AssignTrackedSymbol(storage, CreateUnknownValueForSymbol(storage), isStrong: false, env);
                        }
                    }
                }
            }

            void EscapeArrayState(DelegateArrayState arr, DelegateEnv env)
            {
                arr.IsEscaped = true;
                foreach (var elem in arr.Elements)
                    EscapeDelegateValueLocal(elem, env);
                EscapeDelegateValueLocal(arr.Fallback, env);
            }

            DelegateArrayState? WalkDelegateArrayCreation(ExpressionSyntax expr, DelegateEnv env, bool valueConsumed)
            {
                expr = UnwrapDelegateReceiver(expr);
                if (SubstituteType(semanticModel.GetTypeInfo(expr).Type, typeMap, compilation) is not IArrayTypeSymbol arrayType ||
                    !IsDelegateType(arrayType.ElementType))
                {
                    return null;
                }

                List<ExpressionSyntax> elementExprs = new();
                switch (expr)
                {
                    case ArrayCreationExpressionSyntax arrayCreate when arrayCreate.Initializer is not null:
                        elementExprs.AddRange(arrayCreate.Initializer.Expressions);
                        break;
                    case ImplicitArrayCreationExpressionSyntax implicitArray:
                        elementExprs.AddRange(implicitArray.Initializer.Expressions);
                        break;
                    case CollectionExpressionSyntax collectionExpr:
                        foreach (CollectionElementSyntax element in collectionExpr.Elements)
                        {
                            if (element is not ExpressionElementSyntax exprElement)
                                return null;
                            elementExprs.Add(exprElement.Expression);
                        }
                        break;
                    default:
                        return null;
                }

                DelegateArrayState state = new(elementExprs.Count);
                for (int i = 0; i < elementExprs.Count; i++)
                    state.Elements[i] = WalkNode(elementExprs[i], env, valueConsumed: true);

                if (!valueConsumed)
                    EscapeArrayState(state, env);
                return state;
            }

            bool TryGetConstantArrayIndex(BracketedArgumentListSyntax argList, out int index)
            {
                index = -1;
                if (argList.Arguments.Count != 1)
                    return false;
                if (GetConstantValueWithParams(semanticModel, argList.Arguments[0].Expression, constantParamValues)
                    is not { HasValue: true, Value: { } val })
                    return false;
                if (val is int i) { index = i; return true; }
                if (val is long l && l >= int.MinValue && l <= int.MaxValue) { index = (int)l; return true; }
                if (val is short s) { index = s; return true; }
                if (val is sbyte sb) { index = sb; return true; }
                if (val is byte b) { index = b; return true; }
                if (val is ushort us) { index = us; return true; }
                if (val is uint ui && ui <= int.MaxValue) { index = (int)ui; return true; }
                return false;
            }

            void FlushStaticFieldsForCall(IMethodSymbol callee, DelegateEnv env, bool calleeCompleted)
            {
                if (calleeCompleted && methodReadFields.TryGetValue(callee, out HashSet<ISymbol>? reads))
                {
                    foreach (ISymbol f in reads)
                    {
                        if (env.Values.TryGetValue(f, out DelegateValueSet? val))
                            RecordFieldIncomingValue(f, val);
                    }
                    if (methodWrittenFields.TryGetValue(callee, out var writes))
                    {
                        foreach (var (f, (writtenVal, isStrong)) in writes)
                        {
                            if (isStrong)
                                env.Values[f] = writtenVal.Clone();
                            else if (env.Values.TryGetValue(f, out var existing))
                                existing.UnionWith(writtenVal);
                            else
                                env.Values[f] = writtenVal.Clone();
                            currentMethodStaticWrites.Add(f);
                        }
                    }
                    currentMethodReadFields.UnionWith(reads);
                }
                else
                {
                    foreach (ISymbol k in env.Values.Keys.ToArray())
                    {
                        if (!IsStaticDelegateStorage(k))
                            continue;
                        RecordFieldIncomingValue(k, env.Values[k]);
                        env.Values.Remove(k);
                        currentMethodReadFields.Add(k);
                    }
                }
            }

            void FlushAllStaticFields(DelegateEnv env)
            {
                foreach (ISymbol k in env.Values.Keys.ToArray())
                {
                    if (!IsStaticDelegateStorage(k))
                        continue;
                    RecordFieldIncomingValue(k, env.Values[k]);
                    env.Values.Remove(k);
                    currentMethodReadFields.Add(k);
                }
            }

            void CheckExpressionConversions(ExpressionSyntax expr)
            {
                if (semanticModel.GetConversion(expr) is { IsUserDefined: true, MethodSymbol: { } conversionMethod })
                    ScanMethodAndOverrides(SubstituteMethod(conversionMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
            }

            DelegateValueSet? GetKnownDelegateReturn(IMethodSymbol? method, bool allowVirtual)
            {
                if (method is null || !IsDelegateType(method.ReturnType) ||
                    (allowVirtual && IsVirtualOrInterfaceDispatch(method)))
                    return null;

                return delegateReturns.GetValueOrDefault(method);
            }

            DelegateValueSet? GetExpressionDelegateFallback(ExpressionSyntax expr, bool valueConsumed)
            {
                if (SubstituteType(semanticModel.GetTypeInfo(expr).Type, typeMap, compilation) is INamedTypeSymbol { TypeKind: TypeKind.Delegate } exprDelegateType)
                {
                    DelegateValueSet val = CreateUnknownValue(exprDelegateType);
                    if (!valueConsumed)
                        EscapeDelegateValue(val);
                    return val;
                }
                return null;
            }

            DelegateValueSet? WalkNode(SyntaxNode node, DelegateEnv env, bool valueConsumed = false)
            {
                if (node is AttributeListSyntax)
                    return null;
                if (node is LocalFunctionStatementSyntax && !ReferenceEquals(node, syntax))
                    return null;
                if (!env.IsReachable && node is not LabeledStatementSyntax && !ContainsLabeledStatement(node))
                    return null;
                if (node is AnonymousFunctionExpressionSyntax anonymousFunction && !ReferenceEquals(node, syntax))
                {
                    int id = RecordDeferredLambda(anonymousFunction);
                    if (id >= 0 && id < deferredDelegates.Count)
                    {
                        DeferredDelegate dd = deferredDelegates[id];
                        if (dd.CapturedReads is not null)
                            createdClosureCapturedSymbols.UnionWith(dd.CapturedReads);
                        if (dd.CapturedWrites is not null)
                            createdClosureCapturedSymbols.UnionWith(dd.CapturedWrites);
                    }
                    DelegateValueSet? val = id >= 0 ? CreateDeferredValue(id) : null;
                    if (!valueConsumed)
                        EscapeDelegateValueLocal(val, env);
                    return val;
                }
                if (node is TypeOfExpressionSyntax or SizeOfExpressionSyntax or DefaultExpressionSyntax ||
                    semanticModel.GetOperation(node) is INameOfOperation)
                {
                    if (node is DefaultExpressionSyntax defaultExpr)
                    {
                        ITypeSymbol? defaultType = SubstituteType(semanticModel.GetTypeInfo(defaultExpr).Type, typeMap, compilation);
                        if (defaultType is INamedTypeSymbol { TypeKind: TypeKind.Struct } structType)
                            RecordReachableReceiverType(structType);
                        CheckExpressionConversions(defaultExpr);
                        return IsDelegateType(defaultType) ? new DelegateValueSet() : null;
                    }
                    if (node is ExpressionSyntax nonEvalExpr)
                        CheckExpressionConversions(nonEvalExpr);
                    return null;
                }

                switch (node)
                {
                    case ParenthesizedExpressionSyntax paren:
                        CheckExpressionConversions(paren);
                        return WalkNode(paren.Expression, env, valueConsumed);

                    case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                        CheckExpressionConversions(postfix);
                        return WalkNode(postfix.Operand, env, valueConsumed);

                    case ExpressionStatementSyntax exprStmt:
                        WalkNode(exprStmt.Expression, env, valueConsumed: true);
                        return null;

                    case VariableDeclaratorSyntax declarator:
                        if (semanticModel.GetDeclaredSymbol(declarator) is ILocalSymbol declaredLocal)
                        {
                            ITypeSymbol? localType = SubstituteType(declaredLocal.Type, typeMap, compilation);
                            if (localType is INamedTypeSymbol { TypeKind: TypeKind.Struct } localStruct)
                                RecordReachableReceiverType(localStruct);

                            if (declarator.Initializer is not null)
                            {
                                if (declarator.Initializer.Value is RefExpressionSyntax reference)
                                {
                                    BindLocalAlias(declaredLocal, reference);
                                    WalkNode(reference.Expression, env, valueConsumed: true);
                                    return null;
                                }
                                if (IsDelegateType(localType))
                                {
                                    DelegateValueSet? initVal = WalkNode(declarator.Initializer.Value, env, valueConsumed: true);
                                    AssignTrackedSymbol(declaredLocal, initVal, isStrong: true, env);
                                    env.NullStates[declaredLocal] = GetExpressionNullState(declarator.Initializer.Value, env);
                                    return null;
                                }
                                if (localType is IArrayTypeSymbol arrType && IsDelegateType(arrType.ElementType))
                                {
                                    DelegateArrayState? arrState = WalkDelegateArrayCreation(declarator.Initializer.Value, env, valueConsumed: true);
                                    if (arrState is not null)
                                    {
                                        env.Arrays[declaredLocal] = arrState;
                                        env.NullStates[declaredLocal] = NullState.DefinitelyNonNull;
                                        return null;
                                    }
                                }
                                WalkNode(declarator.Initializer.Value, env, valueConsumed: false);
                                env.NullStates[declaredLocal] = GetExpressionNullState(declarator.Initializer.Value, env);
                                return null;
                            }
                        }
                        else if (declarator.Initializer is not null)
                        {
                            WalkNode(declarator.Initializer.Value, env, valueConsumed: false);
                        }
                        return null;

                    case AssignmentExpressionSyntax assignment:
                        {
                            CheckExpressionConversions(assignment);
                            ExpressionSyntax targetLeft = UnwrapDelegateReceiver(assignment.Left);
                            bool isCoalesceAssign = assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression);

                            if (isCoalesceAssign)
                            {
                                NullState lhsNull = GetCoalesceLeftState(assignment.Left, env);
                                DelegateValueSet? lhsVal = WalkNode(assignment.Left, env, valueConsumed: true);
                                if (lhsNull == NullState.DefinitelyNonNull)
                                {
                                    if (!valueConsumed)
                                        EscapeDelegateValueLocal(lhsVal, env);
                                    return lhsVal;
                                }
                                if (lhsNull == NullState.DefinitelyNull)
                                {
                                    DelegateValueSet? rhsVal = WalkNode(assignment.Right, env, valueConsumed: true);
                                    if (targetLeft is IdentifierNameSyntax or MemberAccessExpressionSyntax &&
                                        !IsQualifiedNameChild(targetLeft) &&
                                        semanticModel.GetSymbolInfo(targetLeft).Symbol is ISymbol leftNullSym)
                                    {
                                        leftNullSym = ResolveLocal(leftNullSym);
                                        SetNullState(leftNullSym, GetExpressionNullState(assignment.Right, env), env);
                                        if (IsTrackedDelegateSymbol(leftNullSym))
                                            AssignTrackedSymbol(TryGetTrackedStaticDelegateStorage(leftNullSym) ?? leftNullSym, rhsVal, isStrong: true, env);
                                    }
                                    if (!valueConsumed)
                                        EscapeDelegateValueLocal(rhsVal, env);
                                    return rhsVal;
                                }

                                var rightEnv = env.Clone();
                                DelegateValueSet? condRhs = WalkNode(assignment.Right, rightEnv, valueConsumed: true);
                                if (targetLeft is IdentifierNameSyntax or MemberAccessExpressionSyntax &&
                                    !IsQualifiedNameChild(targetLeft) &&
                                    semanticModel.GetSymbolInfo(targetLeft).Symbol is ISymbol leftMaybeSym)
                                {
                                    leftMaybeSym = ResolveLocal(leftMaybeSym);
                                    SetNullState(leftMaybeSym, GetExpressionNullState(assignment.Right, rightEnv), rightEnv);
                                    if (IsTrackedDelegateSymbol(leftMaybeSym))
                                        AssignTrackedSymbol(TryGetTrackedStaticDelegateStorage(leftMaybeSym) ?? leftMaybeSym, condRhs, isStrong: false, rightEnv);
                                }
                                env.MergeFrom(rightEnv);
                                DelegateValueSet? combined = null;
                                if (lhsVal is not null || condRhs is not null)
                                {
                                    combined = new DelegateValueSet();
                                    combined.UnionWith(lhsVal);
                                    combined.UnionWith(condRhs);
                                    if (!valueConsumed)
                                        EscapeDelegateValueLocal(combined, env);
                                }
                                return combined;
                            }

                            if (targetLeft is ElementAccessExpressionSyntax elemAssign &&
                                elemAssign.Expression is IdentifierNameSyntax arrId && !IsQualifiedNameChild(arrId) &&
                                semanticModel.GetSymbolInfo(arrId).Symbol is ISymbol arrSym &&
                                env.Arrays.TryGetValue(arrSym, out DelegateArrayState? arrState))
                            {
                                WalkNode(elemAssign.ArgumentList, env, valueConsumed: false);
                                DelegateValueSet? rhs = WalkNode(assignment.Right, env, valueConsumed: true);
                                if (arrState.IsEscaped)
                                    EscapeDelegateValueLocal(rhs, env);
                                if (TryGetConstantArrayIndex(elemAssign.ArgumentList, out int index) &&
                                    index >= 0 && index < arrState.Elements.Length &&
                                    assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) && !arrState.IsEscaped)
                                {
                                    arrState.Elements[index] = rhs?.Clone();
                                }
                                else
                                {
                                    arrState.Fallback.UnionWith(rhs);
                                }
                                if (!valueConsumed)
                                    EscapeDelegateValueLocal(rhs, env);
                                return rhs;
                            }

                            if ((targetLeft is IdentifierNameSyntax or MemberAccessExpressionSyntax) && !IsQualifiedNameChild(targetLeft))
                            {
                                ISymbol? leftSym = semanticModel.GetSymbolInfo(targetLeft).Symbol;
                                if (leftSym is ILocalSymbol && assignment.Right is RefExpressionSyntax reference)
                                {
                                    BindLocalAlias(leftSym, reference);
                                    env.NullStates.Remove(leftSym);
                                    return WalkNode(reference.Expression, env, valueConsumed);
                                }
                                if (leftSym is not null)
                                    leftSym = ResolveLocal(leftSym);
                                if (leftSym is IDiscardSymbol && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                                {
                                    WalkNode(assignment.Right, env, valueConsumed: true);
                                    return null;
                                }
                                bool isStaticMember = targetLeft is MemberAccessExpressionSyntax &&
                                    leftSym is not null && IsStaticDelegateStorage(leftSym);
                                if (leftSym is not null && (targetLeft is IdentifierNameSyntax || isStaticMember) &&
                                    IsTrackedDelegateSymbol(leftSym))
                                {
                                    if (targetLeft is MemberAccessExpressionSyntax maLeft && !isStaticMember)
                                        WalkNode(maLeft.Expression, env, valueConsumed: false);
                                    ISymbol storage = TryGetTrackedStaticDelegateStorage(leftSym) ?? leftSym;
                                    DelegateValueSet? rhs = WalkNode(assignment.Right, env, valueConsumed: true);
                                    bool isSimple = assignment.IsKind(SyntaxKind.SimpleAssignmentExpression);
                                    AssignTrackedSymbol(storage, rhs, isStrong: isSimple, env);
                                    if (isSimple && targetLeft is IdentifierNameSyntax && !IsStaticDelegateStorage(storage))
                                        SetNullState(storage, GetExpressionNullState(assignment.Right, env), env);
                                    DelegateValueSet? result = isSimple
                                        ? rhs?.Clone()
                                        : env.Values.TryGetValue(storage, out var cur) ? cur.Clone() : rhs?.Clone();
                                    if (!valueConsumed)
                                        EscapeDelegateValueLocal(result, env);
                                    return result;
                                }
                                if (leftSym is ILocalSymbol arrLocal && targetLeft is IdentifierNameSyntax &&
                                    assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
                                    SubstituteType(arrLocal.Type, typeMap, compilation) is IArrayTypeSymbol assignArrType &&
                                    IsDelegateType(assignArrType.ElementType))
                                {
                                    DelegateArrayState? newArrState = WalkDelegateArrayCreation(assignment.Right, env, valueConsumed: true);
                                    if (newArrState is not null)
                                    {
                                        env.Arrays[arrLocal] = newArrState;
                                        env.NullStates[arrLocal] = NullState.DefinitelyNonNull;
                                        return null;
                                    }
                                    if (env.Arrays.TryGetValue(arrLocal, out var oldArr))
                                    {
                                        EscapeArrayState(oldArr, env);
                                        env.Arrays.Remove(arrLocal);
                                    }
                                }
                                if (leftSym is ILocalSymbol or IParameterSymbol && targetLeft is IdentifierNameSyntax &&
                                    assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                                {
                                    DelegateValueSet? simpleRhs = WalkNode(assignment.Right, env, valueConsumed: false);
                                    SetNullState(leftSym, GetExpressionNullState(assignment.Right, env), env);
                                    return simpleRhs;
                                }
                                if (leftSym is ILocalSymbol or IParameterSymbol && targetLeft is IdentifierNameSyntax &&
                                    semanticModel.GetOperation(assignment) is ICompoundAssignmentOperation { IsLifted: true } compound)
                                {
                                    var left = GetExpressionNullState(targetLeft, env);
                                    WalkNode(assignment.Right, env, valueConsumed: false);
                                    var right = GetExpressionNullState(assignment.Right, env);
                                    SetNullState(leftSym, compound.OperatorMethod is null &&
                                        left == NullState.DefinitelyNonNull && right == NullState.DefinitelyNonNull
                                        ? NullState.DefinitelyNonNull : NullState.Unknown, env);
                                    return null;
                                }
                            }

                            WalkNode(assignment.Left, env, valueConsumed: false);
                            var assignedValue = WalkNode(assignment.Right, env, valueConsumed: false);
                            if (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                            {
                                ScanDeconstructionInfo(semanticModel.GetDeconstructionInfo(assignment));
                                if (assignment.Left is TupleExpressionSyntax or DeclarationExpressionSyntax)
                                    MarkAssignmentTargetsUnknown(assignment.Left, env);
                                return assignedValue;
                            }
                            return null;
                        }

                    case ElementAccessExpressionSyntax elemAccess:
                        {
                            CheckExpressionConversions(elemAccess);
                            ExpressionSyntax targetExpr = UnwrapDelegateReceiver(elemAccess.Expression);
                            DelegateArrayState? arrState = null;
                            if (targetExpr is IdentifierNameSyntax idTarget && !IsQualifiedNameChild(idTarget) &&
                                semanticModel.GetSymbolInfo(idTarget).Symbol is ISymbol idSym &&
                                env.Arrays.TryGetValue(idSym, out var trackedArr))
                            {
                                arrState = trackedArr;
                            }
                            else if (targetExpr is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax)
                            {
                                arrState = WalkDelegateArrayCreation(targetExpr, env, valueConsumed: true);
                            }

                            if (arrState is not null)
                            {
                                WalkNode(elemAccess.ArgumentList, env, valueConsumed: false);
                                DelegateValueSet result;
                                if (TryGetConstantArrayIndex(elemAccess.ArgumentList, out int index) &&
                                    index >= 0 && index < arrState.Elements.Length)
                                {
                                    result = arrState.Fallback.Clone();
                                    result.UnionWith(arrState.Elements[index]);
                                }
                                else
                                {
                                    result = arrState.UnionAll();
                                }
                                if (!valueConsumed)
                                    EscapeDelegateValueLocal(result, env);
                                return result;
                            }

                            WalkNode(elemAccess.Expression, env, valueConsumed: false);
                            WalkNode(elemAccess.ArgumentList, env, valueConsumed: false);
                            return GetExpressionDelegateFallback(elemAccess, valueConsumed);
                        }

                    case ConditionalAccessExpressionSyntax condAccess:
                        {
                            CheckExpressionConversions(condAccess);
                            DelegateValueSet? receiverVal = WalkNode(condAccess.Expression, env, valueConsumed: true);
                            var receiverState = GetExpressionNullState(condAccess.Expression, env);
                            if (receiverState == NullState.DefinitelyNull)
                                return null;

                            if (condAccess.WhenNotNull is InvocationExpressionSyntax condInv &&
                                condInv.Expression is MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" } &&
                                semanticModel.GetSymbolInfo(condInv).Symbol is IMethodSymbol { Name: "Invoke", ContainingType.TypeKind: TypeKind.Delegate } condInvokeMethod)
                            {
                                var branchEnv = env.Clone();
                                foreach (ArgumentSyntax arg in condInv.ArgumentList.Arguments)
                                    if (!TryWalkRefOrOutArgument(arg, branchEnv))
                                        WalkNode(arg, branchEnv, valueConsumed: false);
                                env.MergeFrom(branchEnv);

                                if (semanticModel.GetSymbolInfo(UnwrapDelegateReceiver(condAccess.Expression)).Symbol is not IEventSymbol &&
                                    SubstituteType(condInvokeMethod.ContainingType, typeMap, compilation) is INamedTypeSymbol condDelegateType)
                                {
                                    FlushCapturedSymbolsForInvoke(receiverVal, env, receiverState == NullState.DefinitelyNonNull);
                                    RecordInvokedDelegateValue(delegateState, receiverVal, condDelegateType, recordReadFields, registerVTables);
                                }
                                return GetExpressionDelegateFallback(condAccess, valueConsumed);
                            }

                            EscapeDelegateValueLocal(receiverVal, env);
                            var whenNotNullEnv = env.Clone();
                            DelegateValueSet? condResult = WalkNode(condAccess.WhenNotNull, whenNotNullEnv, valueConsumed);
                            env.MergeFrom(whenNotNullEnv);
                            return condResult;
                        }

                    case InvocationExpressionSyntax invocation:
                        {
                            CheckExpressionConversions(invocation);
                            ISymbol? invSymbol = semanticModel.GetSymbolInfo(invocation).Symbol;
                            if (invSymbol is IMethodSymbol { Name: "Invoke", ContainingType.TypeKind: TypeKind.Delegate } invokeMethod)
                            {
                                ExpressionSyntax receiverExpr = invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke" } ma
                                    ? ma.Expression
                                    : invocation.Expression;
                                DelegateValueSet? receiverVal = WalkNode(receiverExpr, env, valueConsumed: true);
                                foreach (ArgumentSyntax arg in invocation.ArgumentList.Arguments)
                                    if (!TryWalkRefOrOutArgument(arg, env))
                                        WalkNode(arg, env, valueConsumed: false);
                                if (semanticModel.GetSymbolInfo(UnwrapDelegateReceiver(receiverExpr)).Symbol is not IEventSymbol &&
                                    SubstituteType(invokeMethod.ContainingType, typeMap, compilation) is INamedTypeSymbol delegateType)
                                {
                                    FlushCapturedSymbolsForInvoke(receiverVal, env, definite: true);
                                    RecordInvokedDelegateValue(delegateState, receiverVal, delegateType, recordReadFields, registerVTables);
                                }
                                return GetExpressionDelegateFallback(invocation, valueConsumed);
                            }

                            if (invSymbol is IMethodSymbol method)
                            {
                                DelegateValueSet? receiver = null;
                                if (invocation.Expression is MemberAccessExpressionSyntax ma)
                                    receiver = WalkNode(ma.Expression, env, valueConsumed: false);
                                else if (invocation.Expression is not SimpleNameSyntax and not MemberBindingExpressionSyntax)
                                    WalkNode(invocation.Expression, env, valueConsumed: false);

                                IMethodSymbol substitutedMethod = SubstituteMethod(method, typeMap, compilation)!;
                                var (receiverType, allowVirtual) = GetReceiverConstraint(invocation, substitutedMethod.ContainingType, substitutedMethod.IsStatic);

                                if (IsTrackableSourceMethod(substitutedMethod) &&
                                    (!allowVirtual || !IsVirtualOrInterfaceDispatch(substitutedMethod)) &&
                                    !exceededExpansionSymbols.Contains(substitutedMethod) &&
                                    !activeSpecializedMethods.Contains(substitutedMethod) &&
                                    activeSpecializationDepth < MaxSpecializationDepth &&
                                    TryBuildConstantArgBinding(substitutedMethod, invocation.ArgumentList, semanticModel, constantParamValues, out var constBinding, out string constKey) &&
                                    specializationCounts.GetValueOrDefault(substitutedMethod) < MaxSpecializationsPerMethod)
                                {
                                    var arguments = WalkCallArguments(invocation.ArgumentList, substitutedMethod, env, recordGlobalParamIncoming: false);
                                    InitializeClass(substitutedMethod.ContainingType);
                                    var cacheKey = (substitutedMethod, constKey);
                                    if (!specializedMethodCache.TryGetValue(cacheKey, out var cachedSpec))
                                    {
                                        specializationCounts[substitutedMethod] = specializationCounts.GetValueOrDefault(substitutedMethod) + 1;
                                        DelegateScanState freshSpecState = new();
                                        IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? specTypeMap = BuildTypeParameterMap(substitutedMethod.ContainingType, substitutedMethod);
                                        DelegateValueSet? specRet = null;
                                        activeSpecializedMethods.Add(substitutedMethod);
                                        activeSpecializationDepth++;
                                        try
                                        {
                                            foreach (SyntaxReference syntaxRef in substitutedMethod.DeclaringSyntaxReferences)
                                            {
                                                SyntaxNode decl = syntaxRef.GetSyntax();
                                                specRet = ScanSpecializedMethodReturn(
                                                    decl,
                                                    substitutedMethod,
                                                    visitedMembers,
                                                    virtualMethods,
                                                    scannedOverrides,
                                                    freshSpecState,
                                                    recordReadFields,
                                                    registerVTables,
                                                    specTypeMap,
                                                    constBinding);
                                            }
                                        }
                                        finally
                                        {
                                            activeSpecializationDepth--;
                                            activeSpecializedMethods.Remove(substitutedMethod);
                                        }
                                        cachedSpec = (specRet, freshSpecState.InvokedParameters);
                                        specializedMethodCache[cacheKey] = cachedSpec;
                                        foreach (int id in freshSpecState.InvokedDeferredIds)
                                            RecordInvokedDeferredId(delegateState, id, recordReadFields, registerVTables);
                                        foreach (ISymbol f in freshSpecState.InvokedFields)
                                            RecordInvokedDelegateField(delegateState, f, recordReadFields, registerVTables);
                                        foreach (ISymbol c in freshSpecState.InvokedCapturedSymbols)
                                            RecordInvokedCapturedSymbol(delegateState, c, recordReadFields, registerVTables);
                                        foreach (INamedTypeSymbol t in freshSpecState.InvokedTypes)
                                            RecordInvokedDelegateType(delegateState, t, recordReadFields, registerVTables);
                                    }

                                    // Bind any delegate parameters invoked inside the specialized callee to this call's arguments.
                                    foreach (var parameter in cachedSpec.InvokedParams)
                                    {
                                        if (!SymbolEqualityComparer.Default.Equals(parameter.Method, substitutedMethod))
                                        {
                                            RecordInvokedDelegateParameter(delegateState, parameter, recordReadFields, registerVTables);
                                            continue;
                                        }
                                        var argument = parameter.Ordinal == 0 && method.ReducedFrom is not null
                                            ? receiver
                                            : arguments?[parameter.Ordinal];
                                        if (argument is not null)
                                        {
                                            FlushCapturedSymbolsForInvoke(argument, env);
                                            RecordInvokedDelegateValue(delegateState, argument, substitutedMethod.ContainingType, recordReadFields, registerVTables);
                                        }
                                        else
                                        {
                                            RecordInvokedDelegateParameter(delegateState, parameter, recordReadFields, registerVTables);
                                        }
                                    }

                                    FlushAllStaticFields(env);
                                    if (cachedSpec.ReturnValue is null)
                                        return GetExpressionDelegateFallback(invocation, valueConsumed);

                                    var specResult = cachedSpec.ReturnValue.Clone();
                                    foreach (var parameter in cachedSpec.ReturnValue.Parameters.ToArray())
                                    {
                                        if (!SymbolEqualityComparer.Default.Equals(parameter.Method, substitutedMethod))
                                            continue;
                                        var argument = parameter.Ordinal == 0 && method.ReducedFrom is not null
                                            ? receiver
                                            : arguments?[parameter.Ordinal];
                                        if (argument is null)
                                            return GetExpressionDelegateFallback(invocation, valueConsumed);
                                        specResult.Parameters.Remove(parameter);
                                        specResult.UnionWith(argument);
                                    }
                                    if (!valueConsumed)
                                        EscapeDelegateValueLocal(specResult, env);
                                    return specResult;
                                }

                                var regularArgs = WalkCallArguments(invocation.ArgumentList, substitutedMethod, env);
                                ScanMethodAndOverrides(substitutedMethod, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, receiverType, allowVirtual);
                                // The deferred scan runs after the caller. Propagate an invoked callback
                                // through forwarding methods now, before the caller reads captured locals.
                                for (int i = 0; i < regularArgs?.Length; i++)
                                {
                                    if (regularArgs[i] is not { } argument || !delegateState.InvokedParameters.Contains((substitutedMethod, i)))
                                        continue;
                                    ApplyCapturedNullWrites(argument, env, definite: false);
                                    foreach (var forwarded in argument.Parameters)
                                        RecordInvokedDelegateParameter(delegateState, forwarded, recordReadFields, registerVTables);
                                }
                                FlushStaticFieldsForCall(substitutedMethod, env, calleeCompleted: methodReadFields.ContainsKey(substitutedMethod) && (!allowVirtual || !IsVirtualOrInterfaceDispatch(substitutedMethod)));
                                var targets = GetKnownDelegateReturn(substitutedMethod, allowVirtual);
                                if (targets is null)
                                    return GetExpressionDelegateFallback(invocation, valueConsumed);

                                // Bind forwarded parameters to this call, not all calls to the factory.
                                var result = targets.Clone();
                                foreach (var parameter in targets.Parameters.ToArray())
                                {
                                    if (!SymbolEqualityComparer.Default.Equals(parameter.Method, substitutedMethod))
                                        continue;

                                    var argument = parameter.Ordinal == 0 && method.ReducedFrom is not null
                                        ? receiver
                                        : regularArgs?[parameter.Ordinal];
                                    if (argument is null)
                                        return GetExpressionDelegateFallback(invocation, valueConsumed);

                                    result.Parameters.Remove(parameter);
                                    result.UnionWith(argument);
                                }
                                if (!valueConsumed)
                                    EscapeDelegateValueLocal(result, env);
                                return result;
                            }

                            foreach (SyntaxNode child in invocation.ChildNodes())
                                WalkNode(child, env, valueConsumed: false);
                            return GetExpressionDelegateFallback(invocation, valueConsumed);
                        }

                    case BaseObjectCreationExpressionSyntax objCreate:
                        {
                            CheckExpressionConversions(objCreate);
                            if (semanticModel.GetOperation(objCreate) is IDelegateCreationOperation &&
                                objCreate.ArgumentList is { Arguments.Count: 1 })
                            {
                                DelegateValueSet? val = WalkNode(objCreate.ArgumentList.Arguments[0].Expression, env, valueConsumed: true);
                                if (!valueConsumed)
                                    EscapeDelegateValue(val);
                                return val;
                            }

                            RecordReachableReceiverType(SubstituteType(semanticModel.GetTypeInfo(objCreate).Type, typeMap, compilation));
                            if (semanticModel.GetSymbolInfo(objCreate).Symbol is IMethodSymbol ctor)
                            {
                                IMethodSymbol substitutedCtor = SubstituteMethod(ctor, typeMap, compilation)!;
                                RecordReachableReceiverType(substitutedCtor.ContainingType);
                                if (recordReadFields || registerVTables)
                                    RegisterCreatedTypeVTable(substitutedCtor.ContainingType);
                                if (objCreate.ArgumentList is not null)
                                    WalkCallArguments(objCreate.ArgumentList, substitutedCtor, env);
                                ScanMethodAndOverrides(substitutedCtor, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, null, false);
                            }
                            else if (objCreate.ArgumentList is not null)
                            {
                                WalkNode(objCreate.ArgumentList, env, valueConsumed: false);
                            }

                            if (objCreate.Initializer is not null)
                                WalkNode(objCreate.Initializer, env, valueConsumed: false);
                            return null;
                        }

                    case ConstructorInitializerSyntax ctorInit:
                        if (semanticModel.GetSymbolInfo(ctorInit).Symbol is IMethodSymbol baseCtor)
                        {
                            IMethodSymbol substitutedCtor = SubstituteMethod(baseCtor, typeMap, compilation)!;
                            WalkCallArguments(ctorInit.ArgumentList, substitutedCtor, env);
                            ScanMethodAndOverrides(substitutedCtor, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, null, false);
                        }
                        else
                        {
                            WalkNode(ctorInit.ArgumentList, env, valueConsumed: false);
                        }
                        return null;

                    case PrimaryConstructorBaseTypeSyntax primaryBase:
                        if (semanticModel.GetSymbolInfo(primaryBase).Symbol is IMethodSymbol primaryCtor)
                        {
                            IMethodSymbol substitutedCtor = SubstituteMethod(primaryCtor, typeMap, compilation)!;
                            if (primaryBase.ArgumentList is not null)
                                WalkCallArguments(primaryBase.ArgumentList, substitutedCtor, env);
                            ScanMethodAndOverrides(substitutedCtor, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, null, false);
                        }
                        else if (primaryBase.ArgumentList is not null)
                        {
                            WalkNode(primaryBase.ArgumentList, env, valueConsumed: false);
                        }
                        return null;

                    case CastExpressionSyntax cast:
                        {
                            CheckExpressionConversions(cast);
                            if (semanticModel.GetTypeInfo(cast.Expression).Type is not null &&
                                semanticModel.GetTypeInfo(cast.Type).Type is { } targetType &&
                                semanticModel.ClassifyConversion(cast.Expression, targetType) is { IsUserDefined: true, MethodSymbol: { } castMethod })
                            {
                                ScanMethodAndOverrides(SubstituteMethod(castMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                            }

                            ITypeSymbol? castResultType = SubstituteType(semanticModel.GetTypeInfo(cast).Type, typeMap, compilation);
                            if (semanticModel.GetOperation(cast) is IDelegateCreationOperation || IsDelegateType(castResultType))
                            {
                                DelegateValueSet? val = WalkNode(cast.Expression, env, valueConsumed: true);
                                if (val is null && castResultType is INamedTypeSymbol { TypeKind: TypeKind.Delegate } castDelegate)
                                    val = CreateUnknownValue(castDelegate);
                                if (!valueConsumed)
                                    EscapeDelegateValue(val);
                                return val;
                            }

                            WalkNode(cast.Expression, env, valueConsumed: false);
                            return null;
                        }

                    case IfStatementSyntax ifStmt:
                        {
                            WalkNode(ifStmt.Condition, env, valueConsumed: false);
                            bool? ifConst = EvalStaticBool(ifStmt.Condition);
                            if (ifConst == true)
                            {
                                WalkNode(ifStmt.Statement, env, valueConsumed: false);
                            }
                            else if (ifConst == false)
                            {
                                if (ifStmt.Else is not null)
                                    WalkNode(ifStmt.Else.Statement, env, valueConsumed: false);
                            }
                            else
                            {
                                var thenEnv = env.Clone();
                                var elseEnv = env.Clone();
                                WalkNode(ifStmt.Statement, thenEnv, valueConsumed: false);
                                if (ifStmt.Else is not null)
                                    WalkNode(ifStmt.Else.Statement, elseEnv, valueConsumed: false);

                                var merged = DelegateEnv.CreateUnreachable();
                                merged.MergeFrom(thenEnv);
                                merged.MergeFrom(elseEnv);
                                env.ReplaceWith(merged);
                            }
                            return null;
                        }

                    case ConditionalExpressionSyntax condExpr:
                        {
                            CheckExpressionConversions(condExpr);
                            WalkNode(condExpr.Condition, env, valueConsumed: false);
                            bool? condConst = EvalStaticBool(condExpr.Condition);
                            if (condConst == true)
                                return WalkNode(condExpr.WhenTrue, env, valueConsumed);
                            if (condConst == false)
                                return WalkNode(condExpr.WhenFalse, env, valueConsumed);

                            var trueEnv = env.Clone();
                            var falseEnv = env.Clone();
                            DelegateValueSet? trueVal = WalkNode(condExpr.WhenTrue, trueEnv, valueConsumed: true);
                            DelegateValueSet? falseVal = WalkNode(condExpr.WhenFalse, falseEnv, valueConsumed: true);
                            var merged = DelegateEnv.CreateUnreachable();
                            merged.MergeFrom(trueEnv);
                            merged.MergeFrom(falseEnv);
                            env.ReplaceWith(merged);

                            DelegateValueSet? combined = null;
                            if (trueVal is not null || falseVal is not null)
                            {
                                combined = new DelegateValueSet();
                                combined.UnionWith(trueVal);
                                combined.UnionWith(falseVal);
                                if (!valueConsumed)
                                    EscapeDelegateValue(combined);
                            }
                            return combined;
                        }

                    case BinaryExpressionSyntax binary:
                        {
                            CheckExpressionConversions(binary);
                            if (semanticModel.GetSymbolInfo(binary).Symbol is IMethodSymbol opMethod)
                                ScanMethodAndOverrides(SubstituteMethod(opMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);

                            if (binary.IsKind(SyntaxKind.CoalesceExpression))
                            {
                                NullState leftNull = GetCoalesceLeftState(binary.Left, env);
                                DelegateValueSet? leftVal = WalkNode(binary.Left, env, valueConsumed: true);
                                if (leftNull == NullState.DefinitelyNull)
                                    return WalkNode(binary.Right, env, valueConsumed);
                                DelegateValueSet? result = leftVal?.Clone();
                                if (leftNull == NullState.Unknown)
                                {
                                    var rightEnv = env.Clone();
                                    DelegateValueSet? rightVal = WalkNode(binary.Right, rightEnv, valueConsumed: true);
                                    env.MergeFrom(rightEnv);
                                    if (rightVal is not null)
                                    {
                                        result ??= new DelegateValueSet();
                                        result.UnionWith(rightVal);
                                    }
                                }
                                if (!valueConsumed)
                                    EscapeDelegateValueLocal(result, env);
                                return result;
                            }

                            if (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression))
                            {
                                WalkNode(binary.Left, env, valueConsumed: true);
                                WalkNode(binary.Right, env, valueConsumed: true);
                                return null;
                            }

                            if ((binary.IsKind(SyntaxKind.AddExpression) || binary.IsKind(SyntaxKind.SubtractExpression)) &&
                                IsDelegateType(SubstituteType(semanticModel.GetTypeInfo(binary).Type, typeMap, compilation)))
                            {
                                DelegateValueSet? leftVal = WalkNode(binary.Left, env, valueConsumed: true);
                                DelegateValueSet? rightVal = WalkNode(binary.Right, env, valueConsumed: true);
                                DelegateValueSet combined = new();
                                combined.UnionWith(leftVal);
                                combined.UnionWith(rightVal);
                                if (!valueConsumed)
                                    EscapeDelegateValue(combined);
                                return combined;
                            }

                            WalkNode(binary.Left, env, valueConsumed: false);
                            switch (ShouldEvaluateRightOperand(semanticModel, binary, constantParamValues))
                            {
                                case true:
                                    WalkNode(binary.Right, env, valueConsumed: false);
                                    break;
                                case null:
                                    var rightEnv = env.Clone();
                                    WalkNode(binary.Right, rightEnv, valueConsumed: false);
                                    env.MergeFrom(rightEnv);
                                    break;
                            }
                            return null;
                        }

                    case IsPatternExpressionSyntax isPattern:
                        CheckExpressionConversions(isPattern);
                        if (isPattern.Pattern is ConstantPatternSyntax ||
                            (isPattern.Pattern is UnaryPatternSyntax unaryPat && unaryPat.IsKind(SyntaxKind.NotPattern) && unaryPat.Pattern is ConstantPatternSyntax))
                        {
                            WalkNode(isPattern.Expression, env, valueConsumed: true);
                            WalkNode(isPattern.Pattern, env, valueConsumed: false);
                        }
                        else
                        {
                            WalkNode(isPattern.Expression, env, valueConsumed: false);
                            WalkNode(isPattern.Pattern, env, valueConsumed: false);
                        }
                        return null;

                    case WhileStatementSyntax whileStmt:
                        {
                            bool? condConst = EvalStaticBool(whileStmt.Condition);
                            if (condConst == false)
                            {
                                WalkNode(whileStmt.Condition, env, valueConsumed: false);
                                return null;
                            }

                            WalkLoopFixpoint(
                                whileStmt,
                                env,
                                walkIteration: (headerEnv, contEnv, exitEnv) =>
                                {
                                    WalkNode(whileStmt.Condition, headerEnv, valueConsumed: false);
                                    if (condConst != true)
                                        exitEnv.MergeFrom(headerEnv);
                                    var bodyEnv = headerEnv.Clone();
                                    WalkNode(whileStmt.Statement, bodyEnv, valueConsumed: false);
                                    contEnv.MergeFrom(bodyEnv);
                                });
                            return null;
                        }

                    case DoStatementSyntax doStmt:
                        {
                            bool? condConst = EvalStaticBool(doStmt.Condition);
                            WalkLoopFixpoint(
                                doStmt,
                                env,
                                walkIteration: (bodyEnv, contEnv, exitEnv) =>
                                {
                                    WalkNode(doStmt.Statement, bodyEnv, valueConsumed: false);
                                    contEnv.MergeFrom(bodyEnv);
                                    if (contEnv.IsReachable)
                                    {
                                        if (tryThrowEnvStack.Count > 0)
                                            (reachableLoopTails ??= []).Add(doStmt);
                                        WalkNode(doStmt.Condition, contEnv, valueConsumed: false);
                                        if (condConst != true)
                                            exitEnv.MergeFrom(contEnv);
                                    }
                                },
                                canRepeat: condConst != false);
                            return null;
                        }

                    case ForStatementSyntax forStmt:
                        {
                            if (forStmt.Declaration is not null)
                                WalkNode(forStmt.Declaration, env, valueConsumed: false);
                            foreach (ExpressionSyntax initializer in forStmt.Initializers)
                                WalkNode(initializer, env, valueConsumed: false);

                            bool? condConst = forStmt.Condition is not null ? EvalStaticBool(forStmt.Condition) : true;
                            if (condConst == false)
                            {
                                WalkNode(forStmt.Condition!, env, valueConsumed: false);
                                return null;
                            }

                            WalkLoopFixpoint(
                                forStmt,
                                env,
                                walkIteration: (headerEnv, contEnv, exitEnv) =>
                                {
                                    if (forStmt.Condition is not null)
                                        WalkNode(forStmt.Condition, headerEnv, valueConsumed: false);
                                    if (condConst != true)
                                        exitEnv.MergeFrom(headerEnv);
                                    var bodyEnv = headerEnv.Clone();
                                    WalkNode(forStmt.Statement, bodyEnv, valueConsumed: false);
                                    contEnv.MergeFrom(bodyEnv);
                                    if (contEnv.IsReachable && forStmt.Incrementors.Count > 0)
                                    {
                                        if (tryThrowEnvStack.Count > 0)
                                            (reachableLoopTails ??= []).Add(forStmt);
                                        foreach (ExpressionSyntax incrementor in forStmt.Incrementors)
                                            WalkNode(incrementor, contEnv, valueConsumed: false);
                                    }
                                });
                            return null;
                        }

                    case CommonForEachStatementSyntax forEachSyntax:
                        {
                            if (env.IsReachable)
                                ProcessNode(forEachSyntax);
                            WalkNode(forEachSyntax.Expression, env, valueConsumed: false);
                            WalkLoopFixpoint(
                                forEachSyntax,
                                env,
                                walkIteration: (headerEnv, contEnv, exitEnv) =>
                                {
                                    exitEnv.MergeFrom(headerEnv);
                                    var bodyEnv = headerEnv.Clone();
                                    if (bodyEnv.IsReachable)
                                    {
                                        if (forEachSyntax is ForEachStatementSyntax fe &&
                                            semanticModel.GetDeclaredSymbol(fe) is ILocalSymbol iterLocal &&
                                            IsTrackedDelegateSymbol(iterLocal))
                                        {
                                            AssignTrackedSymbol(iterLocal, CreateUnknownValueForSymbol(iterLocal), isStrong: true, bodyEnv);
                                        }
                                        else if (forEachSyntax is ForEachVariableStatementSyntax fev)
                                        {
                                            WalkNode(fev.Variable, bodyEnv, valueConsumed: false);
                                            MarkAssignmentTargetsUnknown(fev.Variable, bodyEnv);
                                        }
                                    }
                                    WalkNode(forEachSyntax.Statement, bodyEnv, valueConsumed: false);
                                    contEnv.MergeFrom(bodyEnv);
                                });
                            return null;
                        }

                    case TryStatementSyntax tryStmt:
                        {
                            var throwEnv = env.Clone();
                            var tryEnv = env.Clone();
                            SwitchJumpTarget? localSwitchGoto = tryStmt.Finally is not null && switchGotoStack.Count > 0
                                ? new SwitchJumpTarget(switchGotoStack.Peek().SwitchStatement)
                                : null;
                            var localJumps = tryStmt.Finally is null ? null : new FinallyJumpInterceptor(tryStmt);

                            if (localSwitchGoto is not null)
                                switchGotoStack.Push(localSwitchGoto);
                            if (localJumps is not null)
                                finallyJumpStack.Push(localJumps);

                            var afterTryCatch = DelegateEnv.CreateUnreachable();
                            DelegateEnv? finallyThrowEnv = null;
                            try
                            {
                                tryThrowEnvStack.Push(throwEnv);
                                try
                                {
                                    WalkNode(tryStmt.Block, tryEnv, valueConsumed: false);
                                }
                                finally
                                {
                                    tryThrowEnvStack.Pop();
                                }

                                afterTryCatch.MergeFrom(tryEnv);

                                if (tryStmt.Finally is not null)
                                    finallyThrowEnv = throwEnv.Clone();

                                bool tryMayThrow = BlockMayThrow(tryStmt.Block, semanticModel, constantParamValues, reachableLoopTails, coalesceRightMayRun);
                                if (tryMayThrow)
                                {
                                    if (finallyThrowEnv is not null)
                                        tryThrowEnvStack.Push(finallyThrowEnv);
                                    try
                                    {
                                        foreach (CatchClauseSyntax catchClause in tryStmt.Catches)
                                        {
                                            var catchEnv = throwEnv.Clone();
                                            if (catchClause.Filter is not null)
                                            {
                                                WalkNode(catchClause.Filter, catchEnv, valueConsumed: false);
                                                if (EvalStaticBool(catchClause.Filter.FilterExpression) == false)
                                                    continue;
                                            }
                                            WalkNode(catchClause.Block, catchEnv, valueConsumed: false);
                                            afterTryCatch.MergeFrom(catchEnv);
                                        }
                                    }
                                    finally
                                    {
                                        if (finallyThrowEnv is not null)
                                            tryThrowEnvStack.Pop();
                                    }
                                }
                                else if (finallyThrowEnv is not null)
                                {
                                    finallyThrowEnv.SetUnreachable();
                                }
                            }
                            finally
                            {
                                if (localJumps is not null)
                                    finallyJumpStack.Pop();
                                if (localSwitchGoto is not null)
                                    switchGotoStack.Pop();
                            }

                            if (tryStmt.Finally is not null)
                            {
                                if (finallyThrowEnv!.IsReachable)
                                    WalkNode(tryStmt.Finally.Block, finallyThrowEnv, valueConsumed: false);

                                if (afterTryCatch.IsReachable)
                                {
                                    WalkNode(tryStmt.Finally.Block, afterTryCatch, valueConsumed: false);
                                    env.ReplaceWith(afterTryCatch);
                                }
                                else
                                {
                                    env.SetUnreachable();
                                }

                                if (localJumps is { PendingJumps.Count: > 0 })
                                {
                                    foreach (var (target, targetEnv) in localJumps.PendingJumps)
                                    {
                                        WalkNode(tryStmt.Finally.Block, targetEnv, valueConsumed: false);
                                        if (targetEnv.IsReachable)
                                            RecordJump(target, targetEnv);
                                    }
                                }

                                if (localSwitchGoto is { SectionEnvs.Count: > 0 })
                                {
                                    SwitchJumpTarget outerSwitchGoto = switchGotoStack.Peek();
                                    foreach (var (section, sectionEnv) in localSwitchGoto.SectionEnvs)
                                    {
                                        WalkNode(tryStmt.Finally.Block, sectionEnv, valueConsumed: false);
                                        if (sectionEnv.IsReachable)
                                            RecordSwitchGotoSection(outerSwitchGoto, section, sectionEnv);
                                    }
                                }

                                if (localJumps is { PendingLabels.Count: > 0 })
                                {
                                    foreach (var (targetLabel, targetEnv) in localJumps.PendingLabels)
                                    {
                                        WalkNode(tryStmt.Finally.Block, targetEnv, valueConsumed: false);
                                        if (targetEnv.IsReachable)
                                            RecordLabelGoto(targetLabel, targetEnv);
                                    }
                                }
                            }
                            else
                            {
                                env.ReplaceWith(afterTryCatch);
                            }
                            return null;
                        }

                    // An expression-bodied property's getter can be declared by the arrow itself.
                    case ArrowExpressionClauseSyntax arrow when IsDelegateType(currentMethod?.ReturnType) &&
                        (ReferenceEquals(arrow, syntax) || ReferenceEquals(arrow.Parent, syntax)):
                        WalkReturnExpression(arrow.Expression, env);
                        return null;

                    case ReturnStatementSyntax returnStmt:
                        if (returnStmt.Expression is not null)
                            WalkReturnExpression(returnStmt.Expression, env);
                        // A return leaves every enclosing try without reaching the next statement.
                        if (finallyJumpStack.Count > 0)
                            RecordJump(returnTarget ??= new JumpExitTarget(syntax), env);
                        env.SetUnreachable();
                        return null;

                    case ThrowStatementSyntax throwStmt:
                        if (throwStmt.Expression is not null)
                            WalkNode(throwStmt.Expression, env, valueConsumed: false);
                        env.SetUnreachable();
                        return null;

                    case BreakStatementSyntax:
                    case ContinueStatementSyntax:
                        {
                            var targets = node is BreakStatementSyntax ? breakTargetStack : continueTargetStack;
                            targets.TryPeek(out var target);
                            if (node.ChildNodes().OfType<IdentifierNameSyntax>().FirstOrDefault() is { } label)
                            {
                                var statement = GetLabeledJumpStatement(label);
                                target = targets.FirstOrDefault(t => t.Statement == statement);
                            }
                            if (target is not null)
                                RecordJump(target, env);
                            env.SetUnreachable();
                            return null;
                        }

                    case LabeledStatementSyntax labeled:
                        if (semanticModel.GetDeclaredSymbol(labeled) is ILabelSymbol labelSym &&
                            labelEnvs.TryGetValue(labelSym, out var incomingLabelEnv))
                        {
                            env.MergeFrom(incomingLabelEnv);
                        }
                        if (env.IsReachable)
                        {
                            foreach (var throwEnv in tryThrowEnvStack)
                                throwEnv.MergeFrom(env);
                        }
                        WalkNode(labeled.Statement, env, valueConsumed: false);
                        return null;

                    case GotoStatementSyntax gotoStmt:
                        if (gotoStmt.IsKind(SyntaxKind.GotoStatement))
                        {
                            if (gotoStmt.Expression is not null &&
                                semanticModel.GetSymbolInfo(gotoStmt.Expression).Symbol is ILabelSymbol targetLabel)
                            {
                                RecordLabelGoto(targetLabel, env);
                            }
                            env.SetUnreachable();
                            return null;
                        }

                        if (gotoStmt.Expression is not null)
                            WalkNode(gotoStmt.Expression, env, valueConsumed: false);

                        if (switchGotoStack.Count > 0)
                        {
                            SwitchJumpTarget switchTarget = switchGotoStack.Peek();
                            SwitchSectionSyntax? targetSection = ResolveSwitchGotoTarget(switchTarget.SwitchStatement, gotoStmt);
                            if (targetSection is not null)
                            {
                                RecordSwitchGotoSection(switchTarget, targetSection, env);
                            }
                            else
                            {
                                foreach (SwitchSectionSyntax section in switchTarget.SwitchStatement.Sections)
                                    RecordSwitchGotoSection(switchTarget, section, env);
                            }
                        }
                        env.SetUnreachable();
                        return null;

                    case SwitchStatementSyntax switchStmt:
                        WalkSwitchStatement(switchStmt, env);
                        return null;

                    case SwitchExpressionSyntax switchExpr:
                        {
                            CheckExpressionConversions(switchExpr);
                            WalkNode(switchExpr.GoverningExpression, env, valueConsumed: false);
                            var switchVal = GetConstantValueWithParams(semanticModel, switchExpr.GoverningExpression, constantParamValues);
                            var exitEnv = DelegateEnv.CreateUnreachable();
                            DelegateValueSet? combined = null;
                            foreach (SwitchExpressionArmSyntax arm in switchExpr.Arms)
                            {
                                bool? patternMatch = switchVal.HasValue
                                    ? TryEvaluateConstantPattern(semanticModel, arm.Pattern, switchVal.Value)
                                    : null;
                                if (patternMatch == false)
                                    continue;

                                var armEnv = env.Clone();
                                if (patternMatch is null)
                                    WalkNode(arm.Pattern, armEnv, valueConsumed: false);

                                if (arm.WhenClause is not null)
                                {
                                    WalkNode(arm.WhenClause.Condition, armEnv, valueConsumed: false);
                                    bool? guardConst = EvalStaticBool(arm.WhenClause.Condition);
                                    if (guardConst == false)
                                        continue;
                                    DelegateValueSet? armVal = WalkNode(arm.Expression, armEnv, valueConsumed: true);
                                    if (armVal is not null)
                                    {
                                        combined ??= new DelegateValueSet();
                                        combined.UnionWith(armVal);
                                    }
                                    exitEnv.MergeFrom(armEnv);
                                    if (patternMatch == true && guardConst == true)
                                        break;
                                }
                                else
                                {
                                    DelegateValueSet? armVal = WalkNode(arm.Expression, armEnv, valueConsumed: true);
                                    if (armVal is not null)
                                    {
                                        combined ??= new DelegateValueSet();
                                        combined.UnionWith(armVal);
                                    }
                                    exitEnv.MergeFrom(armEnv);
                                    if (patternMatch == true)
                                        break;
                                }
                            }
                            if (exitEnv.IsReachable)
                                env.ReplaceWith(exitEnv);
                            if (!valueConsumed)
                                EscapeDelegateValue(combined);
                            return combined;
                        }

                    case BlockSyntax block:
                        foreach (StatementSyntax statement in block.Statements)
                        {
                            if ((!env.IsReachable || IsUnreachableStatement(semanticModel, statement)) && !ContainsLabeledStatement(statement))
                                continue;
                            WalkNode(statement, env, valueConsumed: false);
                        }
                        return null;

                    case SwitchSectionSyntax section:
                        foreach (SwitchLabelSyntax label in section.Labels)
                            WalkNode(label, env, valueConsumed: false);
                        WalkSwitchSectionStatements(section, env);
                        return null;

                    default:
                        {
                            DelegateValueSet? getterTargets = null;
                            if (env.IsReachable)
                            {
                                ISymbol? nodeSymbol = semanticModel.GetSymbolInfo(node).Symbol;
                                if (nodeSymbol is ILocalSymbol)
                                    nodeSymbol = ResolveLocal(nodeSymbol);
                                if (nodeSymbol is IMethodSymbol mgMethod && !IsQualifiedNameChild(node) &&
                                    TryRecordDeferredMethodGroup(node, mgMethod, out int mgId))
                                {
                                    if (node is MemberAccessExpressionSyntax mgMember)
                                        WalkNode(mgMember.Expression, env, valueConsumed: false);
                                    if (node is ExpressionSyntax mgExpr)
                                        CheckExpressionConversions(mgExpr);
                                    DelegateValueSet? val = mgId >= 0 ? CreateDeferredValue(mgId) : null;
                                    if (!valueConsumed)
                                        EscapeDelegateValue(val);
                                    return val;
                                }

                                if ((node is IdentifierNameSyntax or MemberAccessExpressionSyntax) && !IsQualifiedNameChild(node) &&
                                    nodeSymbol is not null && IsTrackedDelegateSymbol(nodeSymbol))
                                {
                                    bool isStaticMember = node is MemberAccessExpressionSyntax && IsStaticDelegateStorage(nodeSymbol);
                                    if (node is IdentifierNameSyntax || isStaticMember)
                                    {
                                        CheckExpressionConversions((ExpressionSyntax)node);
                                        ISymbol storage = TryGetTrackedStaticDelegateStorage(nodeSymbol) ?? nodeSymbol;
                                        if (IsStaticDelegateStorage(storage))
                                        {
                                            if (recordReadFields && !ContainsTypeParameters(storage.ContainingType))
                                            {
                                                if (storage is IFieldSymbol sf)
                                                    fieldsReadDuringInitialization.Add(sf);
                                                else if (storage is IPropertySymbol sp)
                                                {
                                                    foreach (IFieldSymbol backing in sp.ContainingType.GetMembers().OfType<IFieldSymbol>())
                                                        if (SymbolEqualityComparer.Default.Equals(backing.AssociatedSymbol, sp))
                                                            fieldsReadDuringInitialization.Add(backing);
                                                }
                                            }
                                            InitializeClass(storage.ContainingType);
                                        }

                                        DelegateValueSet val;
                                        if (env.Values.TryGetValue(storage, out var cur))
                                        {
                                            val = cur.Clone();
                                        }
                                        else if (IsStaticDelegateStorage(storage))
                                        {
                                            currentMethodReadFields.Add(storage);
                                            val = CreateFieldValue(storage);
                                        }
                                        else if (IsOuterCapturedDelegate(storage))
                                        {
                                            val = CreateCapturedValue(storage);
                                        }
                                        else
                                        {
                                            val = CreateUnknownValueForSymbol(storage);
                                        }
                                        if (!valueConsumed)
                                            EscapeDelegateValueLocal(val, env);
                                        return val;
                                    }
                                }

                                if (node is IdentifierNameSyntax && !IsQualifiedNameChild(node) &&
                                    nodeSymbol is not null && env.Arrays.TryGetValue(nodeSymbol, out var usedArr))
                                {
                                    EscapeArrayState(usedArr, env);
                                    env.Arrays.Remove(nodeSymbol);
                                }

                                if (node is LiteralExpressionSyntax literal &&
                                    (literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression)))
                                {
                                    ProcessNode(node);
                                    ITypeSymbol? litType = SubstituteType(semanticModel.GetTypeInfo(literal).Type, typeMap, compilation);
                                    return IsDelegateType(litType) ? new DelegateValueSet() : null;
                                }

                                getterTargets = ProcessNode(node);
                            }

                            foreach (SyntaxNode child in node.ChildNodes())
                                WalkNode(child, env, valueConsumed: false);

                            if (!env.IsReachable || node is not ExpressionSyntax fallbackExpr)
                                return null;
                            if (getterTargets is null)
                                return GetExpressionDelegateFallback(fallbackExpr, valueConsumed);
                            if (!valueConsumed)
                                EscapeDelegateValue(getterTargets);
                            return getterTargets.Clone();
                        }
                }
            }

            void RecordJump(JumpExitTarget target, DelegateEnv sourceEnv)
            {
                // Keep the destination across finally, including jumps that skip an enclosing loop.
                if (finallyJumpStack.TryPeek(out var interceptor) &&
                    !interceptor.TryStatement.Span.Contains(target.Statement.Span))
                {
                    if (!interceptor.PendingJumps.TryGetValue(target, out var pending))
                        interceptor.PendingJumps[target] = pending = DelegateEnv.CreateUnreachable();
                    pending.MergeFrom(sourceEnv);
                    return;
                }
                target.Env.MergeFrom(sourceEnv);
            }

            void RecordLabelGoto(ILabelSymbol targetLabel, DelegateEnv sourceEnv)
            {
                if (finallyJumpStack.TryPeek(out var interceptor) && !IsLabelInsideNode(targetLabel, interceptor.TryStatement))
                {
                    if (!interceptor.PendingLabels.TryGetValue(targetLabel, out var pendingEnv))
                        interceptor.PendingLabels[targetLabel] = pendingEnv = DelegateEnv.CreateUnreachable();
                    pendingEnv.MergeFrom(sourceEnv);
                    return;
                }

                if (!labelEnvs.TryGetValue(targetLabel, out var labelEnv))
                {
                    labelEnv = DelegateEnv.CreateUnreachable();
                    labelEnvs[targetLabel] = labelEnv;
                }
                labelEnvsChanged |= labelEnv.MergeFrom(sourceEnv);
            }

            static void RecordSwitchGotoSection(
                SwitchJumpTarget switchTarget,
                SwitchSectionSyntax section,
                DelegateEnv sourceEnv)
            {
                if (!switchTarget.SectionEnvs.TryGetValue(section, out var targetEnv))
                {
                    targetEnv = DelegateEnv.CreateUnreachable();
                    switchTarget.SectionEnvs[section] = targetEnv;
                }
                targetEnv.MergeFrom(sourceEnv);
            }

            SwitchSectionSyntax? ResolveSwitchGotoTarget(SwitchStatementSyntax switchStmt, GotoStatementSyntax gotoStmt)
            {
                if (gotoStmt.IsKind(SyntaxKind.GotoDefaultStatement))
                    return switchStmt.Sections.FirstOrDefault(s => s.Labels.Any(l => l is DefaultSwitchLabelSyntax));

                if (gotoStmt.Expression is not null &&
                    semanticModel.GetConstantValue(gotoStmt.Expression) is { HasValue: true, Value: var gotoVal })
                {
                    foreach (SwitchSectionSyntax section in switchStmt.Sections)
                    {
                        foreach (CaseSwitchLabelSyntax caseLabel in section.Labels.OfType<CaseSwitchLabelSyntax>())
                        {
                            if (semanticModel.GetConstantValue(caseLabel.Value) is { HasValue: true, Value: var labelVal } &&
                                ConstantValuesEqual(gotoVal, labelVal))
                            {
                                return section;
                            }
                        }
                    }
                }

                return null;
            }

            void WidenReferencedSymbols(
                SyntaxNode scopeNode,
                IEnumerable<DelegateEnv> targetEnvs,
                DelegateEnv? extraSourceEnv = null)
            {
                HashSet<ISymbol> referenced = new(SymbolEqualityComparer.Default);
                foreach (SyntaxNode descendant in scopeNode.DescendantNodesAndSelf(descendIntoChildren: child =>
                    ReferenceEquals(child, scopeNode) ||
                    child is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax))
                {
                    ISymbol? sym = descendant switch
                    {
                        IdentifierNameSyntax id when !IsQualifiedNameChild(id) => semanticModel.GetSymbolInfo(id).Symbol,
                        VariableDeclaratorSyntax decl => semanticModel.GetDeclaredSymbol(decl),
                        SingleVariableDesignationSyntax desig => semanticModel.GetDeclaredSymbol(desig),
                        _ => null
                    };
                    if (sym is not null && IsTrackedDelegateSymbol(sym))
                        referenced.Add(sym);
                }

                DelegateValueSet widened = new();
                foreach (DelegateEnv targetEnv in targetEnvs)
                {
                    if (!targetEnv.IsReachable)
                        continue;
                    foreach (ISymbol sym in referenced)
                    {
                        if (targetEnv.Values.TryGetValue(sym, out DelegateValueSet? val))
                            widened.UnionWith(val);
                    }
                }
                if (extraSourceEnv is { IsReachable: true })
                {
                    foreach (ISymbol sym in referenced)
                    {
                        if (extraSourceEnv.Values.TryGetValue(sym, out DelegateValueSet? val))
                            widened.UnionWith(val);
                    }
                }

                if (widened.IsEmpty)
                    return;

                foreach (DelegateEnv targetEnv in targetEnvs)
                {
                    if (!targetEnv.IsReachable)
                        continue;
                    foreach (ISymbol sym in referenced)
                    {
                        if (!targetEnv.Values.TryGetValue(sym, out DelegateValueSet? existing))
                            targetEnv.Values[sym] = widened.Clone();
                        else
                            existing.UnionWith(widened);
                    }
                }
            }

            void WalkLoopFixpoint(
                SyntaxNode loopNode,
                DelegateEnv env,
                Action<DelegateEnv, DelegateEnv, DelegateEnv> walkIteration,
                bool canRepeat = true)
            {
                var headerEnv = env.Clone();
                var exitEnv = DelegateEnv.CreateUnreachable();

                void RunPass(out DelegateEnv contEnv)
                {
                    var contTarget = new JumpExitTarget(loopNode);
                    var breakTarget = new JumpExitTarget(loopNode);
                    var iterEnv = headerEnv.Clone();
                    breakTargetStack.Push(breakTarget);
                    continueTargetStack.Push(contTarget);
                    try
                    {
                        walkIteration(iterEnv, contTarget.Env, exitEnv);
                    }
                    finally
                    {
                        continueTargetStack.Pop();
                        breakTargetStack.Pop();
                    }

                    exitEnv.MergeFrom(breakTarget.Env);
                    contEnv = contTarget.Env;
                }

                bool converged = false;
                for (int pass = 0; pass < MaxFixpointPasses; pass++)
                {
                    RunPass(out var contEnv);
                    if (!canRepeat || !headerEnv.MergeFrom(contEnv))
                    {
                        converged = true;
                        break;
                    }
                }

                if (!converged)
                {
                    WidenReferencedSymbols(loopNode, [headerEnv]);
                    RunPass(out _);
                }

                env.ReplaceWith(exitEnv);
            }

            bool TryWalkRefOrOutArgument(ArgumentSyntax arg, DelegateEnv env)
            {
                bool isOut = arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword);
                bool isRef = arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword);
                if (!isOut && !isRef)
                    return false;

                if (isOut &&
                    arg.Expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax desig } &&
                    semanticModel.GetDeclaredSymbol(desig) is ILocalSymbol outLocal)
                {
                    env.NullStates[outLocal] = NullState.Unknown;
                    if (IsTrackedDelegateSymbol(outLocal))
                        AssignTrackedSymbol(outLocal, CreateUnknownValueForSymbol(outLocal), isStrong: true, env);
                    return true;
                }

                ExpressionSyntax target = UnwrapDelegateReceiver(arg.Expression);
                bool isIdentifier = target is IdentifierNameSyntax && !IsQualifiedNameChild(target);
                ISymbol? targetSym = !IsQualifiedNameChild(target) && target is IdentifierNameSyntax or MemberAccessExpressionSyntax
                    ? semanticModel.GetSymbolInfo(target).Symbol
                    : null;
                bool isStaticFieldMember = target is MemberAccessExpressionSyntax &&
                    targetSym is IFieldSymbol { IsStatic: true, IsConst: false };

                if ((isIdentifier || isStaticFieldMember) && targetSym is not null)
                {
                    if (targetSym is IFieldSymbol { IsStatic: true, IsConst: false } rawStaticField)
                    {
                        IFieldSymbol substitutedField = SubstituteField(rawStaticField, typeMap, compilation);
                        if (isRef && recordReadFields && !ContainsTypeParameters(substitutedField.ContainingType))
                            fieldsReadDuringInitialization.Add(substitutedField);
                        InitializeClass(substitutedField.ContainingType);
                    }

                    targetSym = ResolveLocal(targetSym);
                    SetNullState(targetSym, NullState.Unknown, env);
                    if (isRef && env.Arrays.TryGetValue(targetSym, out var refArr))
                        EscapeArrayState(refArr, env);
                    env.Arrays.Remove(targetSym);

                    if (IsTrackedDelegateSymbol(targetSym))
                    {
                        ISymbol storage = TryGetTrackedStaticDelegateStorage(targetSym) ?? targetSym;
                        env.NullStates[storage] = NullState.Unknown;
                        if (isRef)
                        {
                            if (env.Values.TryGetValue(storage, out var cur))
                                EscapeDelegateValueLocal(cur, env);
                            else if (IsStaticDelegateStorage(storage))
                                EscapeDelegateValueLocal(CreateFieldValue(storage), env);
                        }
                        AssignTrackedSymbol(storage, CreateUnknownValueForSymbol(storage), isStrong: isOut, env);
                    }
                    return true;
                }

                WalkNode(arg.Expression, env, valueConsumed: false);
                return true;
            }

            DelegateValueSet?[]? WalkCallArguments(ArgumentListSyntax argumentList, IMethodSymbol substitutedCallee, DelegateEnv env, bool recordGlobalParamIncoming = true)
            {
                DelegateValueSet?[]? arguments = null;
                bool trackable = IsTrackableSourceMethod(substitutedCallee);
                foreach (ArgumentSyntax arg in argumentList.Arguments)
                {
                    if (TryWalkRefOrOutArgument(arg, env))
                        continue;

                    if (trackable && TryGetTrackableDelegateParameterOrdinal(arg, substitutedCallee, out int paramOrdinal))
                    {
                        DelegateValueSet? argVal = WalkNode(arg.Expression, env, valueConsumed: true);
                        if (recordGlobalParamIncoming)
                            RecordParameterIncomingValue((substitutedCallee, paramOrdinal), argVal);
                        if (IsDelegateType(substitutedCallee.ReturnType) || !recordGlobalParamIncoming ||
                            capturedNullWrites is not null || argVal?.Parameters.Count > 0)
                        {
                            arguments ??= new DelegateValueSet?[substitutedCallee.Parameters.Length];
                            arguments[paramOrdinal] = argVal;
                        }
                        continue;
                    }

                    WalkNode(arg.Expression, env, valueConsumed: false);
                }
                return arguments;
            }

            bool TryGetTrackableDelegateParameterOrdinal(ArgumentSyntax arg, IMethodSymbol substitutedCallee, out int ordinal)
            {
                ordinal = -1;
                if (semanticModel.GetOperation(arg) is not IArgumentOperation { Parameter: { } rawParam } argOp ||
                    argOp.ArgumentKind == ArgumentKind.ParamArray)
                    return false;

                int index = rawParam.OriginalDefinition.Ordinal;
                if (index < 0 || index >= substitutedCallee.Parameters.Length)
                    return false;

                IParameterSymbol calleeParam = substitutedCallee.Parameters[index];
                if (calleeParam.RefKind is RefKind.Ref or RefKind.Out || calleeParam.IsParams)
                    return false;

                if (!IsDelegateType(calleeParam.Type))
                    return false;

                ordinal = index;
                return true;
            }

            void WalkSwitchSectionStatements(SwitchSectionSyntax section, DelegateEnv env)
            {
                foreach (StatementSyntax statement in section.Statements)
                {
                    if ((!env.IsReachable || IsUnreachableStatement(semanticModel, statement)) && !ContainsLabeledStatement(statement))
                        continue;
                    WalkNode(statement, env, valueConsumed: false);
                }
            }

            void WalkSwitchStatement(SwitchStatementSyntax switchStmt, DelegateEnv env)
            {
                WalkNode(switchStmt.Expression, env, valueConsumed: false);
                bool hasInternalJump = ContainsSwitchCaseJump(switchStmt) || ContainsLabeledStatement(switchStmt);
                if (hasInternalJump)
                {
                    var entryEnv = env.Clone();
                    var sectionIncomingEnvs = new Dictionary<SwitchSectionSyntax, DelegateEnv>(switchStmt.Sections.Count);
                    bool hasDefault = false;
                    foreach (SwitchSectionSyntax section in switchStmt.Sections)
                    {
                        sectionIncomingEnvs[section] = entryEnv.Clone();
                        if (section.Labels.Any(l => l is DefaultSwitchLabelSyntax))
                            hasDefault = true;
                    }

                    var switchExitEnv = DelegateEnv.CreateUnreachable();
                    if (!hasDefault)
                        switchExitEnv.MergeFrom(entryEnv);

                    bool RunSwitchPass()
                    {
                        var jumpTarget = new SwitchJumpTarget(switchStmt);
                        var breakTarget = new JumpExitTarget(switchStmt);
                        breakTargetStack.Push(breakTarget);
                        switchGotoStack.Push(jumpTarget);
                        try
                        {
                            foreach (SwitchSectionSyntax section in switchStmt.Sections)
                            {
                                var sectionEnv = sectionIncomingEnvs[section].Clone();
                                WalkNode(section, sectionEnv, valueConsumed: false);
                            }
                        }
                        finally
                        {
                            switchGotoStack.Pop();
                            breakTargetStack.Pop();
                        }

                        switchExitEnv.MergeFrom(breakTarget.Env);

                        bool changed = false;
                        foreach (var (targetSection, targetEnv) in jumpTarget.SectionEnvs)
                        {
                            if (sectionIncomingEnvs.TryGetValue(targetSection, out var incomingEnv))
                                changed |= incomingEnv.MergeFrom(targetEnv);
                        }
                        return changed;
                    }

                    bool converged = false;
                    for (int pass = 0; pass < MaxFixpointPasses; pass++)
                    {
                        if (!RunSwitchPass())
                        {
                            converged = true;
                            break;
                        }
                    }

                    if (!converged)
                    {
                        WidenReferencedSymbols(switchStmt, sectionIncomingEnvs.Values);
                        RunSwitchPass();
                    }

                    env.ReplaceWith(switchExitEnv);
                    return;
                }

                var governing = GetConstantValueWithParams(semanticModel, switchStmt.Expression, constantParamValues);
                SwitchSectionSyntax? defaultSection = null;
                bool defaultWalked = false;
                bool definitelyMatched = false;
                var exitTarget = new JumpExitTarget(switchStmt);
                breakTargetStack.Push(exitTarget);
                try
                {
                    foreach (SwitchSectionSyntax section in switchStmt.Sections)
                    {
                        bool sectionMayMatch = false;
                        bool sectionHasDefault = false;
                        foreach (SwitchLabelSyntax label in section.Labels)
                        {
                            if (label is DefaultSwitchLabelSyntax)
                            {
                                defaultSection = section;
                                sectionHasDefault = true;
                                continue;
                            }

                            if (label is CaseSwitchLabelSyntax caseLabel)
                            {
                                bool? labelMatch = governing.HasValue &&
                                    semanticModel.GetConstantValue(caseLabel.Value) is { HasValue: true, Value: var labelVal }
                                    ? ConstantValuesEqual(governing.Value, labelVal)
                                    : null;
                                if (labelMatch == false)
                                    continue;
                                sectionMayMatch = true;
                                if (labelMatch == true)
                                {
                                    definitelyMatched = true;
                                    break;
                                }
                            }
                            else if (label is CasePatternSwitchLabelSyntax patternLabel)
                            {
                                bool? patternMatch = governing.HasValue
                                    ? TryEvaluateConstantPattern(semanticModel, patternLabel.Pattern, governing.Value)
                                    : null;
                                if (patternMatch == false)
                                    continue;
                                if (patternMatch is null)
                                    WalkNode(patternLabel.Pattern, env, valueConsumed: false);
                                if (patternLabel.WhenClause is not null)
                                {
                                    WalkNode(patternLabel.WhenClause.Condition, env, valueConsumed: false);
                                    bool? guardConst = EvalStaticBool(patternLabel.WhenClause.Condition);
                                    if (guardConst == false)
                                        continue;
                                    sectionMayMatch = true;
                                    if (patternMatch == true && guardConst == true)
                                    {
                                        definitelyMatched = true;
                                        break;
                                    }
                                }
                                else
                                {
                                    sectionMayMatch = true;
                                    if (patternMatch == true)
                                    {
                                        definitelyMatched = true;
                                        break;
                                    }
                                }
                            }
                        }

                        if (sectionMayMatch)
                        {
                            var sectionEnv = env.Clone();
                            WalkSwitchSectionStatements(section, sectionEnv);
                            if (sectionHasDefault)
                                defaultWalked = true;
                            if (definitelyMatched)
                                break;
                        }
                    }

                    if (!definitelyMatched && defaultSection is not null && !defaultWalked)
                    {
                        var defaultEnv = env.Clone();
                        WalkSwitchSectionStatements(defaultSection, defaultEnv);
                    }
                    else if (!definitelyMatched && defaultSection is null)
                    {
                        exitTarget.Env.MergeFrom(env);
                    }
                }
                finally
                {
                    breakTargetStack.Pop();
                }

                env.ReplaceWith(exitTarget.Env);
            }

            DelegateValueSet? ProcessNode(SyntaxNode node)
            {
                if (node is AnonymousFunctionExpressionSyntax)
                    return null;

                DelegateValueSet? getterTargets = null;
                switch (semanticModel.GetSymbolInfo(node).Symbol)
                {
                    case IFieldSymbol { IsStatic: true, IsConst: false } field:
                        field = SubstituteField(field, typeMap, compilation);
                        if (recordReadFields && !ContainsTypeParameters(field.ContainingType))
                            fieldsReadDuringInitialization.Add(field);
                        InitializeClass(field.ContainingType);
                        break;
                    case IPropertySymbol property:
                        {
                            // Skip the child SimpleNameSyntax of a qualified access so the enclosing
                            // MemberAccessExpressionSyntax or MemberBindingExpressionSyntax determines
                            // read vs write context and receiver type once.
                            if (IsQualifiedNameChild(node))
                                break;

                            property = SubstituteProperty(property, typeMap, compilation);
                            var (readsGetter, writesSetter) = ClassifyPropertyAccess(node);
                            var (receiverType, allowVirtual) = GetReceiverConstraint(node, property.ContainingType, property.IsStatic);
                            ScanPropertyAccess(property, readsGetter, writesSetter, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, receiverType, allowVirtual);
                            if (readsGetter && !writesSetter)
                                getterTargets = GetKnownDelegateReturn(property.GetMethod, allowVirtual);
                            break;
                        }
                    case IMethodSymbol method:
                        {
                            if (IsQualifiedNameChild(node))
                                break;

                            if (method is { Name: "Invoke", ContainingType.TypeKind: TypeKind.Delegate })
                                break;

                            IMethodSymbol substitutedMethod = SubstituteMethod(method, typeMap, compilation)!;
                            MarkMethodParametersUnknown(substitutedMethod);
                            var (receiverType, allowVirtual) = GetReceiverConstraint(node, substitutedMethod.ContainingType, substitutedMethod.IsStatic);
                            ScanMethodAndOverrides(substitutedMethod, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, receiverType, allowVirtual);
                            break;
                        }
                }

                switch (node)
                {
                    case ExpressionSyntax expr:
                        {
                            if (expr.IsKind(SyntaxKind.DefaultLiteralExpression))
                            {
                                if (SubstituteType(semanticModel.GetTypeInfo(expr).Type, typeMap, compilation) is INamedTypeSymbol { TypeKind: TypeKind.Struct } structType)
                                    RecordReachableReceiverType(structType);
                            }
                            else if (expr is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax)
                            {
                                if (SubstituteType(semanticModel.GetTypeInfo(expr).Type, typeMap, compilation) is IArrayTypeSymbol { ElementType: INamedTypeSymbol { TypeKind: TypeKind.Struct } elemStruct })
                                    RecordReachableReceiverType(elemStruct);
                            }

                            CheckExpressionConversions(expr);

                            if (expr is InitializerExpressionSyntax initializer &&
                                initializer.IsKind(SyntaxKind.CollectionInitializerExpression))
                            {
                                foreach (ExpressionSyntax element in initializer.Expressions)
                                {
                                    if (semanticModel.GetCollectionInitializerSymbolInfo(element).Symbol is IMethodSymbol addMethod)
                                    {
                                        IMethodSymbol? substitutedAdd = SubstituteMethod(addMethod, typeMap, compilation);
                                        MarkMethodParametersUnknown(substitutedAdd);
                                        ScanMethodAndOverrides(substitutedAdd, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                                    }
                                }
                            }
                            break;
                        }
                    case CommonForEachStatementSyntax forEachSyntax:
                        {
                            ForEachStatementInfo forEachInfo = semanticModel.GetForEachStatementInfo(forEachSyntax);
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.GetEnumeratorMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.MoveNextMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                            if (forEachInfo.CurrentProperty is { } currentProperty)
                                ScanPropertyAccess(SubstituteProperty(currentProperty, typeMap, compilation), readsGetter: true, writesSetter: false, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.DisposeMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                            ScanDisposeMethod(SubstituteType(forEachInfo.GetEnumeratorMethod?.ReturnType, typeMap, compilation));
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.ElementConversion.MethodSymbol, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                            if (forEachSyntax is ForEachVariableStatementSyntax forEachVariable)
                                ScanDeconstructionInfo(semanticModel.GetDeconstructionInfo(forEachVariable));
                            break;
                        }
                    case UsingStatementSyntax usingStmt:
                        if (usingStmt.Declaration is { } usingDecl)
                            ScanUsingDeclaration(usingDecl);
                        else if (usingStmt.Expression is { } usingExpr)
                            ScanDisposeMethod(SubstituteType(semanticModel.GetTypeInfo(usingExpr).Type, typeMap, compilation));
                        break;
                    case LocalDeclarationStatementSyntax localDecl when !localDecl.UsingKeyword.IsKind(SyntaxKind.None):
                        ScanUsingDeclaration(localDecl.Declaration);
                        break;
                }
                return getterTargets;
            }

            int RecordDeferredLambda(AnonymousFunctionExpressionSyntax anonymousFunction)
            {
                if (GetDelegateTypeForCreation(anonymousFunction) is not { } delegateType)
                    return -1;
                var (reads, writes) = CollectCapturedAccesses(anonymousFunction, semanticModel);
                int id = AddDeferredDelegate(new DeferredDelegate(delegateType, anonymousFunction, assembly, typeMap, null, null, false, reads, writes));
                if (semanticModel.AnalyzeDataFlow((SyntaxNode)anonymousFunction) is { Succeeded: true } flow)
                {
                    // A simple assignment has a known result. For more complex callbacks invalidate
                    // captured state only on invocation, not when a lambda is created.
                    var expression = anonymousFunction.Body is BlockSyntax { Statements: [ExpressionStatementSyntax statement] }
                        ? statement.Expression : anonymousFunction.Body as ExpressionSyntax;
                    var receiver = expression switch
                    {
                        InvocationExpressionSyntax invocation when semanticModel.GetOperation(invocation) is IInvocationOperation
                        { TargetMethod.MethodKind: MethodKind.DelegateInvoke, Instance.Syntax: IdentifierNameSyntax target } => target,
                        ConditionalAccessExpressionSyntax
                        {
                            Expression: IdentifierNameSyntax target, WhenNotNull:
                            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" } }
                        } => target,
                        _ => null
                    };
                    if (receiver is not null && semanticModel.GetSymbolInfo(receiver).Symbol is { } captured && reads.Contains(captured))
                        (capturedCalls ??= new())[id] = captured;
                    foreach (var symbol in flow.CapturedInside.Intersect(flow.WrittenInside, SymbolEqualityComparer.Default))
                    {
                        if (symbol is not (ILocalSymbol or IParameterSymbol) || IsTrackedDelegateSymbol(symbol))
                            continue;
                        capturedNullWrites ??= new();
                        if (!capturedNullWrites.TryGetValue(id, out var effects))
                            capturedNullWrites[id] = effects = new(SymbolEqualityComparer.Default);
                        effects[symbol] = expression is AssignmentExpressionSyntax assignment && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
                            SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(assignment.Left).Symbol, symbol)
                            ? GetExpressionNullState(assignment.Right, new DelegateEnv()) : NullState.Unknown;
                    }
                }
                return id;
            }

            bool TryRecordDeferredMethodGroup(SyntaxNode node, IMethodSymbol method, out int id)
            {
                id = -1;
                IOperation? op = semanticModel.GetOperation(node);
                if (op is IDelegateCreationOperation { Target: IMethodReferenceOperation targetOp })
                {
                    if (!ReferenceEquals(targetOp.Syntax, node))
                        return false;
                }
                else if (op is not IMethodReferenceOperation)
                {
                    return false;
                }

                if (GetDelegateTypeForCreation(node) is not { } delegateType)
                    return false;

                IMethodSymbol substitutedMethod = SubstituteMethod(method, typeMap, compilation)!;
                var (receiverType, allowVirtual) = GetReceiverConstraint(node, substitutedMethod.ContainingType, substitutedMethod.IsStatic);
                id = AddDeferredDelegate(new DeferredDelegate(delegateType, null, null, null, substitutedMethod, receiverType, allowVirtual));
                return true;
            }

            INamedTypeSymbol? GetDelegateTypeForCreation(SyntaxNode expr)
            {
                IOperation? op = semanticModel.GetOperation(expr);
                ITypeSymbol? rawType = op is IDelegateCreationOperation dc
                    ? dc.Type
                    : op?.Parent is IDelegateCreationOperation parentDc
                        ? parentDc.Type
                        : semanticModel.GetTypeInfo(expr) is { ConvertedType: INamedTypeSymbol { TypeKind: TypeKind.Delegate } converted }
                            ? converted
                            : semanticModel.GetTypeInfo(expr).Type;
                return SubstituteType(rawType, typeMap, compilation) is INamedTypeSymbol { TypeKind: TypeKind.Delegate } named
                    ? named
                    : null;
            }

            (INamedTypeSymbol? ReceiverType, bool AllowVirtual) GetReceiverConstraint(SyntaxNode node, INamedTypeSymbol memberContainingType, bool isStatic)
            {
                if (isStatic)
                    return (null, false);

                ExpressionSyntax? receiverExpr = node switch
                {
                    MemberAccessExpressionSyntax ma => ma.Expression,
                    InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax ma } => ma.Expression,
                    MemberBindingExpressionSyntax mb => GetConditionalAccessReceiver(mb),
                    InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax mb } => GetConditionalAccessReceiver(mb),
                    _ => null
                };

                while (receiverExpr is ParenthesizedExpressionSyntax paren)
                    receiverExpr = paren.Expression;

                if (receiverExpr is BaseExpressionSyntax or BaseObjectCreationExpressionSyntax)
                    return (null, false);

                if (receiverExpr is not null)
                {
                    ITypeSymbol? receiverType = SubstituteType(semanticModel.GetTypeInfo(receiverExpr).Type, typeMap, compilation);
                    if (receiverType is INamedTypeSymbol namedReceiver && !ContainsTypeParameters(namedReceiver) &&
                        IsCompatibleReceiverType(namedReceiver, memberContainingType))
                        return (namedReceiver, true);
                }

                return (memberContainingType, true);
            }

            static ExpressionSyntax? GetConditionalAccessReceiver(MemberBindingExpressionSyntax memberBinding)
            {
                SyntaxNode? current = memberBinding.Parent;
                if (current is InvocationExpressionSyntax inv && ReferenceEquals(inv.Expression, memberBinding))
                    current = inv.Parent;
                return current is ConditionalAccessExpressionSyntax condAccess ? condAccess.Expression : null;
            }

            static bool IsQualifiedNameChild(SyntaxNode node) =>
                node is SimpleNameSyntax &&
                ((node.Parent is MemberAccessExpressionSyntax ma && ReferenceEquals(ma.Name, node)) ||
                 (node.Parent is MemberBindingExpressionSyntax mb && ReferenceEquals(mb.Name, node)));

            void ScanDeconstructionInfo(DeconstructionInfo info)
            {
                ScanMethodAndOverrides(SubstituteMethod(info.Method, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                foreach (DeconstructionInfo nested in info.Nested)
                    ScanDeconstructionInfo(nested);
            }

            void ScanUsingDeclaration(VariableDeclarationSyntax declaration)
            {
                foreach (VariableDeclaratorSyntax declarator in declaration.Variables)
                {
                    ScanDisposeMethod(SubstituteType((semanticModel.GetDeclaredSymbol(declarator) as ILocalSymbol)?.Type, typeMap, compilation));
                    if (declarator.Initializer is { } initializer)
                        ScanDisposeMethod(SubstituteType(semanticModel.GetTypeInfo(initializer.Value).Type, typeMap, compilation));
                }
            }

            void ScanDisposeMethod(ITypeSymbol? type)
            {
                if (type is not INamedTypeSymbol namedType) return;
                INamedTypeSymbol iDisposable = semanticModel.Compilation.GetSpecialType(SpecialType.System_IDisposable);
                IMethodSymbol? ifaceDispose = iDisposable.GetMembers(nameof(IDisposable.Dispose)).OfType<IMethodSymbol>().FirstOrDefault();
                if (SymbolEqualityComparer.Default.Equals(namedType, iDisposable))
                {
                    ScanMethodAndOverrides(ifaceDispose, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                    return;
                }
                IMethodSymbol? dispose = ifaceDispose is not null && namedType.FindImplementationForInterfaceMember(ifaceDispose) is IMethodSymbol impl
                    ? impl
                    : namedType.GetAllMembers().OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Name == nameof(IDisposable.Dispose) && m.Parameters.IsEmpty);
                ScanMethodAndOverrides(dispose, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
            }
        }

        int AddDeferredDelegate(DeferredDelegate entry)
        {
            for (int i = 0; i < deferredDelegates.Count; i++)
            {
                DeferredDelegate existing = deferredDelegates[i];
                if (existing.AnonymousFunction is not null && entry.AnonymousFunction is not null)
                {
                    if (ReferenceEquals(existing.AnonymousFunction, entry.AnonymousFunction) &&
                        TypeMapsEqual(existing.TypeMap, entry.TypeMap))
                        return i;
                }
                else if (existing.AnonymousFunction is null && entry.AnonymousFunction is null &&
                    SymbolEqualityComparer.Default.Equals(existing.MethodGroup, entry.MethodGroup) &&
                    SymbolEqualityComparer.Default.Equals(existing.DelegateType, entry.DelegateType) &&
                    SymbolEqualityComparer.Default.Equals(existing.ReceiverType, entry.ReceiverType) &&
                    existing.AllowVirtual == entry.AllowVirtual)
                {
                    return i;
                }
            }

            deferredDelegates.Add(entry);
            return deferredDelegates.Count - 1;
        }

        void EscapeDelegateValue(DelegateValueSet? value)
        {
            if (value is null || value.IsEmpty)
                return;

            foreach (int id in value.DeferredIds)
            {
                escapedDeferredIds.Add(id);
                if (id >= 0 && id < deferredDelegates.Count)
                {
                    DeferredDelegate dd = deferredDelegates[id];
                    if (dd.CapturedReads is not null)
                        escapedCapturedSymbols.UnionWith(dd.CapturedReads);
                    if (dd.CapturedWrites is not null)
                        escapedCapturedSymbols.UnionWith(dd.CapturedWrites);
                }
            }
            foreach (var paramKey in value.Parameters)
                escapedParameters.Add(paramKey);
            foreach (ISymbol fieldSym in value.Fields)
                escapedFields.Add(fieldSym);
            foreach (ISymbol capSym in value.CapturedSymbols)
                escapedCapturedSymbols.Add(capSym);
        }

        void RecordFieldIncomingValue(ISymbol field, DelegateValueSet? value)
        {
            if (value is null || value.IsEmpty)
                return;

            if (!fieldIncomingValues.TryGetValue(field, out DelegateValueSet? incoming))
            {
                incoming = new DelegateValueSet();
                fieldIncomingValues[field] = incoming;
            }
            incoming.UnionWith(value);
        }

        void RecordCapturedIncomingValue(ISymbol captured, DelegateValueSet? value)
        {
            if (value is null || value.IsEmpty)
                return;

            if (!capturedSymbolValues.TryGetValue(captured, out DelegateValueSet? incoming))
            {
                incoming = new DelegateValueSet();
                capturedSymbolValues[captured] = incoming;
            }
            incoming.UnionWith(value);
        }

        bool RecordInvokedDelegateField(DelegateScanState delegateState, ISymbol fieldSym, bool recordReadFields, bool registerVTables)
        {
            bool added = delegateState.InvokedFields.Add(fieldSym);
            DelegateScanState shared = recordReadFields ? readFieldDelegates : registerVTables ? vtableDelegates : reachableDelegates;
            shared.InvokedFields.Add(fieldSym);
            return added;
        }

        bool RecordInvokedCapturedSymbol(DelegateScanState delegateState, ISymbol capSym, bool recordReadFields, bool registerVTables)
        {
            bool added = delegateState.InvokedCapturedSymbols.Add(capSym);
            DelegateScanState shared = recordReadFields ? readFieldDelegates : registerVTables ? vtableDelegates : reachableDelegates;
            shared.InvokedCapturedSymbols.Add(capSym);
            return added;
        }

        DelegateValueSet? ScanSpecializedMethodReturn(
            SyntaxNode decl,
            IMethodSymbol method,
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState specState,
            bool recordReadFields,
            bool registerVTables,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            IReadOnlyDictionary<IParameterSymbol, object?> constBinding)
        {
            DelegateValueSet? saved = delegateReturns.GetValueOrDefault(method);
            delegateReturns.Remove(method);
            ScanDependencies(
                decl,
                method.ContainingAssembly,
                new HashSet<ISymbol>(visitedMembers, SymbolEqualityComparer.Default),
                virtualMethods,
                scannedOverrides,
                specState,
                recordReadFields,
                registerVTables,
                typeMap,
                currentMethod: method,
                constantParamValues: constBinding,
                isSpecializedCall: true);
            DelegateValueSet? specRet = delegateReturns.GetValueOrDefault(method);
            if (saved is not null)
                delegateReturns[method] = saved;
            else
                delegateReturns.Remove(method);
            return specRet;
        }

        void RecordParameterIncomingValue((IMethodSymbol Method, int Ordinal) key, DelegateValueSet? value)
        {
            if (value is null || value.IsEmpty)
                return;

            if (!parameterIncomingValues.TryGetValue(key, out DelegateValueSet? incoming))
            {
                incoming = new DelegateValueSet();
                parameterIncomingValues[key] = incoming;
            }
            incoming.UnionWith(value);
        }

        void PropagateOverrideDelegateParameters(IMethodSymbol baseMethod, IMethodSymbol overrideMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(baseMethod, overrideMethod))
                return;

            int count = Math.Min(baseMethod.Parameters.Length, overrideMethod.Parameters.Length);
            for (int i = 0; i < count; i++)
            {
                if (!IsDelegateType(overrideMethod.Parameters[i].Type))
                    continue;

                var overrideKey = (overrideMethod, i);
                if (!parameterIncomingValues.TryGetValue(overrideKey, out DelegateValueSet? incoming))
                {
                    incoming = new DelegateValueSet();
                    parameterIncomingValues[overrideKey] = incoming;
                }
                incoming.Parameters.Add((baseMethod, i));
            }
        }

        void MarkMethodParametersUnknown(IMethodSymbol? method)
        {
            if (method is null)
                return;

            method = method.ReducedFrom ?? method;
            foreach (IParameterSymbol param in method.Parameters)
            {
                if (param.Type is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } paramDelegateType)
                    continue;

                var key = (method, param.Ordinal);
                if (!parameterIncomingValues.TryGetValue(key, out DelegateValueSet? incoming))
                {
                    incoming = new DelegateValueSet();
                    parameterIncomingValues[key] = incoming;
                }
                incoming.UnknownTypes.Add(paramDelegateType);
            }
        }

        bool RecordInvokedDeferredId(DelegateScanState delegateState, int id, bool recordReadFields, bool registerVTables)
        {
            bool added = delegateState.InvokedDeferredIds.Add(id);
            DelegateScanState shared = recordReadFields ? readFieldDelegates : registerVTables ? vtableDelegates : reachableDelegates;
            shared.InvokedDeferredIds.Add(id);
            return added;
        }

        bool RecordInvokedDelegateParameter(DelegateScanState delegateState, (IMethodSymbol Method, int Ordinal) paramKey, bool recordReadFields, bool registerVTables)
        {
            bool added = delegateState.InvokedParameters.Add(paramKey);
            DelegateScanState shared = recordReadFields ? readFieldDelegates : registerVTables ? vtableDelegates : reachableDelegates;
            shared.InvokedParameters.Add(paramKey);
            return added;
        }

        bool RecordInvokedDelegateType(DelegateScanState delegateState, INamedTypeSymbol delegateType, bool recordReadFields, bool registerVTables)
        {
            bool added = delegateState.InvokedTypes.Add(delegateType);
            DelegateScanState shared = recordReadFields ? readFieldDelegates : registerVTables ? vtableDelegates : reachableDelegates;
            shared.InvokedTypes.Add(delegateType);
            return added;
        }

        void RecordInvokedDelegateValue(DelegateScanState delegateState, DelegateValueSet? value, INamedTypeSymbol fallbackType, bool recordReadFields, bool registerVTables)
        {
            if (value is null)
            {
                RecordInvokedDelegateType(delegateState, fallbackType, recordReadFields, registerVTables);
                return;
            }

            foreach (int id in value.DeferredIds)
                RecordInvokedDeferredId(delegateState, id, recordReadFields, registerVTables);
            foreach (var paramKey in value.Parameters)
                RecordInvokedDelegateParameter(delegateState, paramKey, recordReadFields, registerVTables);
            foreach (ISymbol fieldSym in value.Fields)
                RecordInvokedDelegateField(delegateState, fieldSym, recordReadFields, registerVTables);
            foreach (ISymbol capSym in value.CapturedSymbols)
                RecordInvokedCapturedSymbol(delegateState, capSym, recordReadFields, registerVTables);
            foreach (INamedTypeSymbol unknownType in value.UnknownTypes)
                RecordInvokedDelegateType(delegateState, unknownType, recordReadFields, registerVTables);
        }

        bool IsDeferredDelegateInvoked(int index, DeferredDelegate deferred, DelegateScanState delegateState)
        {
            if (delegateState.InvokedDeferredIds.Contains(index))
                return true;

            if (!escapedDeferredIds.Contains(index))
                return false;

            foreach (INamedTypeSymbol invokedType in delegateState.InvokedTypes)
            {
                if (SymbolEqualityComparer.Default.Equals(deferred.DelegateType, invokedType) ||
                    model.Compilation.ClassifyConversion(deferred.DelegateType, invokedType).IsImplicit)
                    return true;
            }

            return false;
        }

        bool DrainDeferredDelegates(
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields,
            bool registerVTables)
        {
            bool drained = false;
            bool scannedPass;
            do
            {
                scannedPass = false;

                bool escapedChanged;
                do
                {
                    escapedChanged = false;
                    foreach (var paramKey in escapedParameters.ToArray())
                    {
                        if (!parameterIncomingValues.TryGetValue(paramKey, out DelegateValueSet? incoming))
                            continue;
                        foreach (int id in incoming.DeferredIds)
                            escapedChanged |= escapedDeferredIds.Add(id);
                        foreach (var srcParam in incoming.Parameters)
                            escapedChanged |= escapedParameters.Add(srcParam);
                        foreach (ISymbol srcField in incoming.Fields)
                            escapedChanged |= escapedFields.Add(srcField);
                        foreach (ISymbol srcCap in incoming.CapturedSymbols)
                            escapedChanged |= escapedCapturedSymbols.Add(srcCap);
                    }
                    foreach (ISymbol fieldSym in escapedFields.ToArray())
                    {
                        if (!fieldIncomingValues.TryGetValue(fieldSym, out DelegateValueSet? incoming))
                            continue;
                        foreach (int id in incoming.DeferredIds)
                            escapedChanged |= escapedDeferredIds.Add(id);
                        foreach (var srcParam in incoming.Parameters)
                            escapedChanged |= escapedParameters.Add(srcParam);
                        foreach (ISymbol srcField in incoming.Fields)
                            escapedChanged |= escapedFields.Add(srcField);
                        foreach (ISymbol srcCap in incoming.CapturedSymbols)
                            escapedChanged |= escapedCapturedSymbols.Add(srcCap);
                    }
                    foreach (ISymbol capSym in escapedCapturedSymbols.ToArray())
                    {
                        if (!capturedSymbolValues.TryGetValue(capSym, out DelegateValueSet? incoming))
                            continue;
                        foreach (int id in incoming.DeferredIds)
                            escapedChanged |= escapedDeferredIds.Add(id);
                        foreach (var srcParam in incoming.Parameters)
                            escapedChanged |= escapedParameters.Add(srcParam);
                        foreach (ISymbol srcField in incoming.Fields)
                            escapedChanged |= escapedFields.Add(srcField);
                        foreach (ISymbol srcCap in incoming.CapturedSymbols)
                            escapedChanged |= escapedCapturedSymbols.Add(srcCap);
                    }
                }
                while (escapedChanged);

                bool invokedChanged;
                do
                {
                    invokedChanged = false;
                    foreach (var paramKey in delegateState.InvokedParameters.ToArray())
                    {
                        if (!parameterIncomingValues.TryGetValue(paramKey, out DelegateValueSet? incoming))
                            continue;
                        foreach (int id in incoming.DeferredIds)
                            invokedChanged |= RecordInvokedDeferredId(delegateState, id, recordReadFields, registerVTables);
                        foreach (var srcParam in incoming.Parameters)
                            invokedChanged |= RecordInvokedDelegateParameter(delegateState, srcParam, recordReadFields, registerVTables);
                        foreach (ISymbol srcField in incoming.Fields)
                            invokedChanged |= RecordInvokedDelegateField(delegateState, srcField, recordReadFields, registerVTables);
                        foreach (ISymbol srcCap in incoming.CapturedSymbols)
                            invokedChanged |= RecordInvokedCapturedSymbol(delegateState, srcCap, recordReadFields, registerVTables);
                        foreach (INamedTypeSymbol unknownType in incoming.UnknownTypes)
                            invokedChanged |= RecordInvokedDelegateType(delegateState, unknownType, recordReadFields, registerVTables);
                    }
                    foreach (ISymbol fieldSym in delegateState.InvokedFields.ToArray())
                    {
                        if (!fieldIncomingValues.TryGetValue(fieldSym, out DelegateValueSet? incoming))
                            continue;
                        foreach (int id in incoming.DeferredIds)
                            invokedChanged |= RecordInvokedDeferredId(delegateState, id, recordReadFields, registerVTables);
                        foreach (var srcParam in incoming.Parameters)
                            invokedChanged |= RecordInvokedDelegateParameter(delegateState, srcParam, recordReadFields, registerVTables);
                        foreach (ISymbol srcField in incoming.Fields)
                            invokedChanged |= RecordInvokedDelegateField(delegateState, srcField, recordReadFields, registerVTables);
                        foreach (ISymbol srcCap in incoming.CapturedSymbols)
                            invokedChanged |= RecordInvokedCapturedSymbol(delegateState, srcCap, recordReadFields, registerVTables);
                        foreach (INamedTypeSymbol unknownType in incoming.UnknownTypes)
                            invokedChanged |= RecordInvokedDelegateType(delegateState, unknownType, recordReadFields, registerVTables);
                    }
                    foreach (ISymbol capSym in delegateState.InvokedCapturedSymbols.ToArray())
                    {
                        if (!capturedSymbolValues.TryGetValue(capSym, out DelegateValueSet? incoming))
                            continue;
                        foreach (int id in incoming.DeferredIds)
                            invokedChanged |= RecordInvokedDeferredId(delegateState, id, recordReadFields, registerVTables);
                        foreach (var srcParam in incoming.Parameters)
                            invokedChanged |= RecordInvokedDelegateParameter(delegateState, srcParam, recordReadFields, registerVTables);
                        foreach (ISymbol srcField in incoming.Fields)
                            invokedChanged |= RecordInvokedDelegateField(delegateState, srcField, recordReadFields, registerVTables);
                        foreach (ISymbol srcCap in incoming.CapturedSymbols)
                            invokedChanged |= RecordInvokedCapturedSymbol(delegateState, srcCap, recordReadFields, registerVTables);
                        foreach (INamedTypeSymbol unknownType in incoming.UnknownTypes)
                            invokedChanged |= RecordInvokedDelegateType(delegateState, unknownType, recordReadFields, registerVTables);
                    }
                }
                while (invokedChanged);

                if (deferredDelegates.Count == 0 ||
                    (delegateState.InvokedDeferredIds.Count == 0 && delegateState.InvokedTypes.Count == 0))
                    break;

                for (int i = 0; i < deferredDelegates.Count; i++)
                {
                    if (delegateState.ScannedDelegates.Contains(i))
                        continue;
                    DeferredDelegate deferred = deferredDelegates[i];
                    if (!IsDeferredDelegateInvoked(i, deferred, delegateState))
                        continue;
                    delegateState.ScannedDelegates.Add(i);
                    scannedPass = true;
                    drained = true;
                    if (deferred.AnonymousFunction is not null)
                    {
                        ScanDependencies(deferred.AnonymousFunction, deferred.Assembly!, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, deferred.TypeMap);
                    }
                    else
                    {
                        MarkMethodParametersUnknown(deferred.MethodGroup);
                        ScanMethodAndOverrides(deferred.MethodGroup, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, deferred.ReceiverType, deferred.AllowVirtual);
                    }
                }
            }
            while (scannedPass);
            return drained;
        }

        void ScanPropertyAccess(
            IPropertySymbol property,
            bool readsGetter,
            bool writesSetter,
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields,
            bool registerVTables,
            INamedTypeSymbol? receiverType = null,
            bool allowVirtual = true)
        {
            if (property.IsStatic && readsGetter && recordReadFields && !ContainsTypeParameters(property.ContainingType))
            {
                foreach (IFieldSymbol backingField in property.ContainingType.GetMembers().OfType<IFieldSymbol>())
                    if (SymbolEqualityComparer.Default.Equals(backingField.AssociatedSymbol, property))
                        fieldsReadDuringInitialization.Add(backingField);
            }
            InitializeClass(property.ContainingType);
            if (readsGetter)
                ScanMethodAndOverrides(property.GetMethod, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, receiverType, allowVirtual);
            if (writesSetter)
                ScanMethodAndOverrides(property.SetMethod, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, receiverType, allowVirtual);
        }

        void ScanFieldInitializer(
            IFieldSymbol field,
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields = true,
            bool registerVTables = true)
        {
            bool wantVTables = recordReadFields || registerVTables;
            bool firstVisit = visitedMembers.Add(field);
            bool firstVTable = wantVTables && vtableVisited.Add(field);
            if (!firstVisit && !firstVTable) return;
            SyntaxNode? declaration = (field.AssociatedSymbol ?? field).DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            EqualsValueClauseSyntax? initializer = declaration switch
            {
                VariableDeclaratorSyntax variable => variable.Initializer,
                PropertyDeclarationSyntax property => property.Initializer,
                _ => null
            };
            if (initializer is not null)
            {
                ISymbol? delegateStorage = field.IsStatic && !field.IsConst && IsDelegateType(field.Type)
                    ? (field.AssociatedSymbol is IPropertySymbol autoProp && IsAutoProperty(autoProp) ? autoProp : field)
                    : null;
                ScanDependencies(initializer.Value, field.ContainingAssembly, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, BuildTypeParameterMap(field.ContainingType), currentContainingType: field.ContainingType, initializerDelegateTarget: delegateStorage);
            }
        }

        void ScanMethodAndOverrides(
            IMethodSymbol? method,
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields,
            bool registerVTables = false,
            INamedTypeSymbol? receiverType = null,
            bool allowVirtual = true)
        {
            if (method is null) return;
            method = method.ReducedFrom ?? method;
            if (exceededExpansionSymbols.Contains(method)) return;
            InitializeClass(method.ContainingType);
            ScanMember(method, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
            if (!allowVirtual || !IsVirtualOrInterfaceDispatch(method))
                return;

            INamedTypeSymbol constraintType = receiverType ?? method.ContainingType;
            var callSite = (method, constraintType);
            bool isNewVirtual = virtualMethods.Add(callSite);
            if (recordReadFields)
                readFieldVirtualMethods.Add(callSite);
            else if (registerVTables)
                vtableVirtualMethods.Add(callSite);
            else
                reachableVirtualMethods.Add(callSite);

            if (!isNewVirtual)
                return;

            foreach (INamedTypeSymbol namedType in reachableReceiverTypes.ToArray())
            {
                if (!IsCompatibleReceiverType(namedType, constraintType))
                    continue;
                if (!scannedOverrides.Add((method, namedType)))
                    continue;
                ScanOverridesForType(method, namedType, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
            }
        }

        bool DrainVirtualOverrides(
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields,
            bool registerVTables)
        {
            bool drained = false;
            bool scannedPass;
            do
            {
                scannedPass = false;
                if (virtualMethods.Count == 0 || reachableReceiverTypes.Count == 0)
                    break;
                var methodsSnapshot = virtualMethods.ToArray();
                var receiversSnapshot = reachableReceiverTypes.ToArray();
                foreach (var (virtualMethod, constraintType) in methodsSnapshot)
                {
                    foreach (INamedTypeSymbol namedType in receiversSnapshot)
                    {
                        if (!IsCompatibleReceiverType(namedType, constraintType))
                            continue;
                        if (!scannedOverrides.Add((virtualMethod, namedType)))
                            continue;
                        scannedPass = true;
                        drained = true;
                        ScanOverridesForType(virtualMethod, namedType, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                    }
                }
            }
            while (scannedPass);
            return drained;
        }

        void ScanOverridesForType(
            IMethodSymbol method,
            INamedTypeSymbol namedType,
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields,
            bool registerVTables)
        {
            if (method.ContainingType.TypeKind == TypeKind.Interface)
            {
                if (namedType.FindImplementationForInterfaceMember(method) is IMethodSymbol impl)
                {
                    PropagateOverrideDelegateParameters(method, impl);
                    InitializeClass(impl.ContainingType);
                    ScanMember(impl, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                }
                return;
            }

            if (!IsOrInheritsFrom(namedType, method.ContainingType))
                return;

            foreach (IMethodSymbol candidate in namedType.GetAllMembers().OfType<IMethodSymbol>())
            {
                if (OverridesOrEqualsMethod(candidate, method))
                {
                    IMethodSymbol target = candidate;
                    if (method.IsGenericMethod && target.IsGenericMethod &&
                        target.TypeParameters.Length == method.TypeArguments.Length &&
                        !method.TypeArguments.Any(ContainsTypeParameters))
                    {
                        target = target.ConstructedFrom.Construct(method.TypeArguments.ToArray());
                        RecordSubstitutedSymbol(target, GetExpansionChain(method), GetGenericDepth(method));
                    }
                    PropagateOverrideDelegateParameters(method, target);
                    InitializeClass(target.ContainingType);
                    ScanMember(target, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                }
            }
        }

        void ScanMember(
            IMethodSymbol? method,
            HashSet<ISymbol> visitedMembers,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            DelegateScanState delegateState,
            bool recordReadFields = true,
            bool registerVTables = false)
        {
            if (method is null) return;
            method = method.ReducedFrom ?? method;
            if (method is null) return;
            method = method.ReducedFrom ?? method;
            if (exceededExpansionSymbols.Contains(method)) return;
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap = BuildTypeParameterMap(method.ContainingType, method);
            bool wantVTables = recordReadFields || registerVTables;
            bool firstVisit = visitedMembers.Add(method);
            bool firstVTable = wantVTables && vtableVisited.Add(method);
            if (!firstVisit && !firstVTable) return;

            foreach (AttributeData attribute in method.GetAttributesWithInherited())
            {
                if (attribute.AttributeClass?.IsSubclassOf("ModifierAttribute") != true)
                    continue;
                InitializeClass(attribute.AttributeClass);
                RecordReachableReceiverType(attribute.AttributeClass);
                // ConvertModifier creates an instance without an object creation expression.
                if (wantVTables)
                    RegisterCreatedTypeVTable(attribute.AttributeClass);
                ScanMember(attribute.AttributeConstructor, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                foreach (IMethodSymbol modMethod in attribute.AttributeClass.GetAllMembers().OfType<IMethodSymbol>())
                {
                    if (modMethod.Parameters.Length == 0 && modMethod.Name is "Enter" or "Exit")
                        ScanMethodAndOverrides(modMethod, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                }
            }

            bool isConstructor = method.MethodKind == MethodKind.Constructor;
            bool hasExplicitInitializer = false;
            foreach (SyntaxReference reference in method.DeclaringSyntaxReferences)
            {
                SyntaxNode declaration = reference.GetSyntax();
                if (isConstructor && declaration is TypeDeclarationSyntax typeDeclaration)
                {
                    // A primary constructor's syntax is the type declaration, not all its members.
                    if (typeDeclaration.BaseList is { } baseList)
                    {
                        hasExplicitInitializer = baseList.Types.Any(p => p is PrimaryConstructorBaseTypeSyntax);
                        ScanDependencies(baseList, method.ContainingAssembly, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, typeMap, currentMethod: method);
                    }
                }
                else
                {
                    hasExplicitInitializer |= declaration is ConstructorDeclarationSyntax { Initializer: not null };
                    ScanDependencies(declaration, method.ContainingAssembly, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, typeMap, currentMethod: method);
                }
            }

            if (!isConstructor || method.ContainingType.DeclaringSyntaxReferences.IsEmpty || ContainsTypeParameters(method.ContainingType))
                return;

            // Object creation emits instance field and auto-property initializers outside the
            // constructor body. They can also read a static field before it is initialized.
            foreach (IFieldSymbol field in method.ContainingType.GetAllMembers().OfType<IFieldSymbol>())
            {
                if (!field.IsStatic)
                {
                    if (field.Type is INamedTypeSymbol { TypeKind: TypeKind.Struct } structField)
                        RecordReachableReceiverType(structField);
                    ScanFieldInitializer(field, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
                }
            }

            if (!hasExplicitInitializer && !method.ContainingType.IsValueType)
                ScanMember(method.ContainingType.BaseType?.InstanceConstructors.FirstOrDefault(p => p.Parameters.IsEmpty), visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables);
        }

        static bool IsVirtualOrInterfaceDispatch(IMethodSymbol method) =>
            method.IsVirtualMethod() || method.ContainingType.TypeKind == TypeKind.Interface;

        static bool IsCompatibleReceiverType(INamedTypeSymbol concreteType, INamedTypeSymbol constraintType)
        {
            if (constraintType.TypeKind == TypeKind.Interface)
            {
                bool openInterface = ContainsTypeParameters(constraintType);
                foreach (INamedTypeSymbol iface in concreteType.AllInterfaces)
                {
                    if (SymbolEqualityComparer.Default.Equals(iface, constraintType) ||
                        (openInterface && SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, constraintType.OriginalDefinition)))
                        return true;
                }
                return false;
            }

            return IsOrInheritsFrom(concreteType, constraintType);
        }

        static bool IsOrInheritsFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
        {
            bool openBase = ContainsTypeParameters(baseType);
            for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, baseType) ||
                    (openBase && SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType.OriginalDefinition)))
                    return true;
            }
            return false;
        }

        static bool ContainsLabeledStatement(SyntaxNode node) =>
            node.DescendantNodesAndSelf(descendIntoChildren: child =>
                ReferenceEquals(child, node) ||
                child is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
            .OfType<LabeledStatementSyntax>()
            .Any();

        static bool IsUnreachableStatement(SemanticModel semanticModel, StatementSyntax statement)
        {
            if (statement is LocalFunctionStatementSyntax)
                return true;
            try
            {
                ControlFlowAnalysis? flow = semanticModel.AnalyzeControlFlow(statement);
                return flow is { Succeeded: true, StartPointIsReachable: false };
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        // A known null can determine a branch, while an unknown input must keep all possible paths.
        static Optional<object?> GetConstantValueWithParams(
            SemanticModel semanticModel,
            ExpressionSyntax expression,
            IReadOnlyDictionary<IParameterSymbol, object?>? constantParamValues)
        {
            while (expression is ParenthesizedExpressionSyntax paren)
                expression = paren.Expression;

            if (semanticModel.GetConstantValue(expression) is { HasValue: true } constant)
                return constant;

            if (constantParamValues is not null &&
                expression is IdentifierNameSyntax id &&
                semanticModel.GetSymbolInfo(id).Symbol is IParameterSymbol param &&
                constantParamValues.TryGetValue(param.OriginalDefinition, out object? paramVal))
            {
                return new(paramVal);
            }

            if (expression is PrefixUnaryExpressionSyntax prefix &&
                prefix.IsKind(SyntaxKind.LogicalNotExpression) &&
                semanticModel.GetSymbolInfo(prefix).Symbol is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } &&
                TryGetStaticBoolWithParams(semanticModel, prefix.Operand, constantParamValues) is bool operand)
            {
                return new(!operand);
            }

            return default;
        }

        static bool? TryGetStaticBoolWithParams(
            SemanticModel semanticModel,
            ExpressionSyntax expression,
            IReadOnlyDictionary<IParameterSymbol, object?>? constantParamValues)
        {
            while (expression is ParenthesizedExpressionSyntax paren)
                expression = paren.Expression;

            if (semanticModel.GetConstantValue(expression) is { HasValue: true, Value: bool constant })
                return constant;

            if (constantParamValues is not null &&
                expression is IdentifierNameSyntax id &&
                semanticModel.GetSymbolInfo(id).Symbol is IParameterSymbol param &&
                constantParamValues.TryGetValue(param.OriginalDefinition, out object? paramVal) &&
                paramVal is bool paramBool)
            {
                return paramBool;
            }

            if (expression is PrefixUnaryExpressionSyntax prefix &&
                prefix.IsKind(SyntaxKind.LogicalNotExpression) &&
                semanticModel.GetSymbolInfo(prefix).Symbol is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
            {
                return TryGetStaticBoolWithParams(semanticModel, prefix.Operand, constantParamValues) is bool operand ? !operand : null;
            }

            if (expression is IsPatternExpressionSyntax isPattern &&
                GetConstantValueWithParams(semanticModel, isPattern.Expression, constantParamValues) is { HasValue: true } input)
                return TryEvaluateConstantPattern(semanticModel, isPattern.Pattern, input.Value);

            if (expression is BinaryExpressionSyntax binary &&
                semanticModel.GetSymbolInfo(binary).Symbol is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
            {
                if (binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression))
                {
                    bool? left = TryGetStaticBoolWithParams(semanticModel, binary.Left, constantParamValues);
                    if (binary.IsKind(SyntaxKind.LogicalAndExpression))
                        return left == false ? false : (left == true ? TryGetStaticBoolWithParams(semanticModel, binary.Right, constantParamValues) : (TryGetStaticBoolWithParams(semanticModel, binary.Right, constantParamValues) == false ? false : null));
                    return left == true ? true : (left == false ? TryGetStaticBoolWithParams(semanticModel, binary.Right, constantParamValues) : (TryGetStaticBoolWithParams(semanticModel, binary.Right, constantParamValues) == true ? true : null));
                }
                if (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression))
                {
                    var left = GetConstantValueWithParams(semanticModel, binary.Left, constantParamValues);
                    var right = GetConstantValueWithParams(semanticModel, binary.Right, constantParamValues);
                    if (left.HasValue && right.HasValue)
                    {
                        bool eq = ConstantValuesEqual(left.Value, right.Value);
                        return binary.IsKind(SyntaxKind.EqualsExpression) ? eq : !eq;
                    }
                }
            }

            return null;
        }

        static bool IsAutoProperty(IPropertySymbol property)
        {
            if (property.DeclaringSyntaxReferences.IsEmpty)
                return false;
            if (property.DeclaringSyntaxReferences[0].GetSyntax() is not PropertyDeclarationSyntax propDecl ||
                propDecl.AccessorList is null || propDecl.AccessorList.Accessors.Count == 0)
            {
                return false;
            }
            if (propDecl.AccessorList.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null))
                return false;
            return property.ContainingType.GetMembers().OfType<IFieldSymbol>()
                .Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));
        }

        static HashSet<ISymbol> CollectDeclaredSymbols(SyntaxNode root, SemanticModel semanticModel)
        {
            HashSet<ISymbol> declared = new(SymbolEqualityComparer.Default);
            if (root is AnonymousFunctionExpressionSyntax anon)
            {
                if (semanticModel.GetSymbolInfo(anon).Symbol is IMethodSymbol anonMethod)
                    foreach (var p in anonMethod.Parameters)
                        declared.Add(p);
            }
            foreach (SyntaxNode node in root.DescendantNodes(descendIntoChildren: child =>
                ReferenceEquals(child, root) || child is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax))
            {
                ISymbol? sym = node switch
                {
                    VariableDeclaratorSyntax vd => semanticModel.GetDeclaredSymbol(vd),
                    SingleVariableDesignationSyntax svd => semanticModel.GetDeclaredSymbol(svd),
                    ForEachStatementSyntax fe => semanticModel.GetDeclaredSymbol(fe),
                    CatchDeclarationSyntax cd => semanticModel.GetDeclaredSymbol(cd),
                    _ => null
                };
                if (sym is not null)
                    declared.Add(sym);
            }
            return declared;
        }

        static (HashSet<ISymbol> Reads, HashSet<ISymbol> Writes) CollectCapturedAccesses(
            AnonymousFunctionExpressionSyntax anonymousFunction,
            SemanticModel semanticModel)
        {
            HashSet<ISymbol> declared = CollectDeclaredSymbols(anonymousFunction, semanticModel);
            HashSet<ISymbol> reads = new(SymbolEqualityComparer.Default);
            HashSet<ISymbol> writes = new(SymbolEqualityComparer.Default);
            foreach (IdentifierNameSyntax id in anonymousFunction.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                ISymbol? sym = semanticModel.GetSymbolInfo(id).Symbol;
                if (sym is not (ILocalSymbol or IParameterSymbol) || declared.Contains(sym))
                    continue;
                ITypeSymbol symType = sym is ILocalSymbol l ? l.Type : ((IParameterSymbol)sym).Type;
                if (!IsDelegateType(symType))
                    continue;
                if (id.Parent is AssignmentExpressionSyntax assign && ReferenceEquals(assign.Left, id))
                    writes.Add(sym);
                else
                    reads.Add(sym);
            }
            return (reads, writes);
        }

        static HashSet<IParameterSymbol> CollectMutatedParameters(SyntaxNode body, SemanticModel semanticModel)
        {
            HashSet<IParameterSymbol> mutated = new(SymbolEqualityComparer.Default);

            void RecordWrite(ExpressionSyntax target)
            {
                switch (UnwrapDelegateReceiver(target))
                {
                    case IdentifierNameSyntax id when semanticModel.GetSymbolInfo(id).Symbol is IParameterSymbol parameter:
                        mutated.Add(parameter.OriginalDefinition);
                        break;
                    case TupleExpressionSyntax tuple:
                        foreach (var element in tuple.Arguments)
                            RecordWrite(element.Expression);
                        break;
                }
            }

            foreach (SyntaxNode node in body.DescendantNodes())
            {
                switch (node)
                {
                    case AssignmentExpressionSyntax assignment:
                        RecordWrite(assignment.Left);
                        break;
                    case PrefixUnaryExpressionSyntax pre when pre.IsKind(SyntaxKind.PreIncrementExpression) || pre.IsKind(SyntaxKind.PreDecrementExpression):
                        RecordWrite(pre.Operand);
                        break;
                    case PostfixUnaryExpressionSyntax post when post.IsKind(SyntaxKind.PostIncrementExpression) || post.IsKind(SyntaxKind.PostDecrementExpression):
                        RecordWrite(post.Operand);
                        break;
                    case ArgumentSyntax arg when arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword):
                        RecordWrite(arg.Expression);
                        break;
                    case RefExpressionSyntax reference:
                        // A write through a ref alias can change the parameter after entry.
                        RecordWrite(reference.Expression);
                        break;
                }
            }
            return mutated;
        }

        static bool TryBuildConstantArgBinding(
            IMethodSymbol callee,
            ArgumentListSyntax argList,
            SemanticModel callerSemanticModel,
            IReadOnlyDictionary<IParameterSymbol, object?>? callerConstParams,
            out Dictionary<IParameterSymbol, object?> binding,
            out string constKey)
        {
            binding = new Dictionary<IParameterSymbol, object?>(SymbolEqualityComparer.Default);
            constKey = string.Empty;
            if (callee.DeclaringSyntaxReferences.IsEmpty)
                return false;

            Compilation calleeCompilation = callee.ContainingAssembly is ISourceAssemblySymbol sourceAssembly
                ? sourceAssembly.Compilation
                : callerSemanticModel.Compilation;
            HashSet<IParameterSymbol> mutated = new(SymbolEqualityComparer.Default);
            foreach (SyntaxReference syntaxRef in callee.DeclaringSyntaxReferences)
            {
                SyntaxNode calleeSyntax = syntaxRef.GetSyntax();
                if (!calleeCompilation.SyntaxTrees.Contains(calleeSyntax.SyntaxTree))
                    return false;
                SemanticModel calleeModel = calleeCompilation.GetSemanticModel(calleeSyntax.SyntaxTree);
                foreach (IParameterSymbol param in CollectMutatedParameters(calleeSyntax, calleeModel))
                    mutated.Add(param);
            }

            var origParams = callee.OriginalDefinition.Parameters;
            List<string> keyParts = new();
            foreach (ArgumentSyntax arg in argList.Arguments)
            {
                if (arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
                    continue;
                if (callerSemanticModel.GetOperation(arg) is not IArgumentOperation { Parameter: { } rawParam } argOp ||
                    argOp.ArgumentKind == ArgumentKind.ParamArray)
                {
                    continue;
                }
                int ordinal = rawParam.OriginalDefinition.Ordinal;
                if (ordinal < 0 || ordinal >= origParams.Length)
                    continue;
                IParameterSymbol origParam = origParams[ordinal];
                if (IsDelegateType(origParam.Type) || mutated.Contains(origParam))
                    continue;

                // A conversion operator can change the argument before the callee sees it.
                if (callerSemanticModel.GetConversion(arg.Expression).IsUserDefined ||
                    GetConstantValueWithParams(callerSemanticModel, arg.Expression, callerConstParams) is not { HasValue: true, Value: var constVal })
                    continue;
                if (constVal is bool or int or long or short or sbyte or byte or ushort or uint or string)
                {
                    binding[origParam] = constVal;
                    // A string argument may itself contain a separator and the next parameter's prefix.
                    keyParts.Add(constVal is string s
                        ? $"{ordinal}=String:{s.Length}:{s}"
                        : FormattableString.Invariant($"{ordinal}={constVal.GetType().Name}:{constVal}"));
                }
                else if (constVal is null)
                {
                    binding[origParam] = null;
                    keyParts.Add($"{ordinal}=null");
                }
            }

            if (binding.Count == 0)
                return false;
            keyParts.Sort(StringComparer.Ordinal);
            constKey = string.Join("|", keyParts);
            return true;
        }

        static bool BlockMayThrow(SyntaxNode node, SemanticModel semanticModel,
            IReadOnlyDictionary<IParameterSymbol, object?>? constantParamValues, IReadOnlySet<SyntaxNode>? reachableLoopTails,
            IReadOnlyDictionary<ExpressionSyntax, bool>? coalesceRightMayRun)
        {
            bool MayThrow(SyntaxNode child) => BlockMayThrow(child, semanticModel, constantParamValues, reachableLoopTails, coalesceRightMayRun);

            bool MayEvaluateFallback(ExpressionSyntax left) =>
                coalesceRightMayRun is null || !coalesceRightMayRun.TryGetValue(left, out bool mayRun) || mayRun;

            bool? EvalStaticBool(ExpressionSyntax condition) => TryGetStaticBoolWithParams(semanticModel, condition, constantParamValues);

            bool ConditionalMayThrow(ExpressionSyntax condition, SyntaxNode whenTrue, SyntaxNode? whenFalse)
            {
                if (MayThrow(condition))
                    return true;
                bool? value = EvalStaticBool(condition);
                return (value != false && MayThrow(whenTrue)) ||
                       (value != true && whenFalse is not null && MayThrow(whenFalse));
            }

            if (node is ExpressionSyntax expr)
            {
                // ConvertExpression can call an implicit operator even for a constant or a local.
                if (semanticModel.GetConversion(expr) is { IsUserDefined: true, MethodSymbol: { } conversion } &&
                    IsDeclaredByCurrentCompilation(semanticModel, conversion))
                    return true;
                if (semanticModel.GetConstantValue(expr).HasValue)
                    return false;
            }

            switch (node)
            {
                case BlockSyntax block:
                    return block.Statements.Any(s =>
                        (!IsUnreachableStatement(semanticModel, s) || ContainsLabeledStatement(s)) && MayThrow(s));
                case CheckedStatementSyntax checkedStmt:
                    return MayThrow(checkedStmt.Block);
                case CheckedExpressionSyntax checkedExpr:
                    return MayThrow(checkedExpr.Expression);
                case EmptyStatementSyntax:
                case BreakStatementSyntax:
                case ContinueStatementSyntax:
                case GotoStatementSyntax:
                    return false;
                case LabeledStatementSyntax labeled:
                    return MayThrow(labeled.Statement);
                case ReturnStatementSyntax ret:
                    return ret.Expression is not null && MayThrow(ret.Expression);
                case ExpressionStatementSyntax exprStmt:
                    return MayThrow(exprStmt.Expression);
                case LocalDeclarationStatementSyntax localDecl:
                    return MayThrow(localDecl.Declaration);
                case VariableDeclarationSyntax declaration:
                    return declaration.Variables.Any(v => v.Initializer is not null && MayThrow(v.Initializer.Value));
                case WhileStatementSyntax whileStmt:
                    return ConditionalMayThrow(whileStmt.Condition, whileStmt.Statement, null);
                case ForStatementSyntax forStmt:
                    if ((forStmt.Declaration is not null && MayThrow(forStmt.Declaration)) ||
                        forStmt.Initializers.Any(MayThrow))
                        return true;
                    if (forStmt.Condition is { } condition)
                    {
                        if (MayThrow(condition))
                            return true;
                        if (EvalStaticBool(condition) == false)
                            return false;
                    }
                    return MayThrow(forStmt.Statement) ||
                           (reachableLoopTails?.Contains(forStmt) == true && forStmt.Incrementors.Any(MayThrow));
                case DoStatementSyntax doStmt:
                    return MayThrow(doStmt.Statement) ||
                           (reachableLoopTails?.Contains(doStmt) == true && MayThrow(doStmt.Condition));
                case IfStatementSyntax ifStmt:
                    return ConditionalMayThrow(ifStmt.Condition, ifStmt.Statement, ifStmt.Else?.Statement);
                case SwitchStatementSyntax switchStmt:
                    {
                        if (MayThrow(switchStmt.Expression))
                            return true;
                        if (ContainsSwitchCaseJump(switchStmt) || ContainsLabeledStatement(switchStmt))
                            return true;

                        var governing = GetConstantValueWithParams(semanticModel, switchStmt.Expression, constantParamValues);
                        SwitchSectionSyntax? defaultSection = null;
                        bool defaultChecked = false;
                        bool definitelyMatched = false;

                        foreach (SwitchSectionSyntax section in switchStmt.Sections)
                        {
                            bool sectionMayMatch = false;
                            bool sectionHasDefault = false;
                            foreach (SwitchLabelSyntax label in section.Labels)
                            {
                                if (label is DefaultSwitchLabelSyntax)
                                {
                                    defaultSection = section;
                                    sectionHasDefault = true;
                                    continue;
                                }

                                if (label is CaseSwitchLabelSyntax caseLabel)
                                {
                                    if (MayThrow(caseLabel.Value))
                                        return true;
                                    bool? labelMatch = governing.HasValue &&
                                        semanticModel.GetConstantValue(caseLabel.Value) is { HasValue: true, Value: var labelVal }
                                        ? ConstantValuesEqual(governing.Value, labelVal)
                                        : null;
                                    if (labelMatch == false)
                                        continue;
                                    sectionMayMatch = true;
                                    if (labelMatch == true)
                                    {
                                        definitelyMatched = true;
                                        break;
                                    }
                                }
                                else if (label is CasePatternSwitchLabelSyntax patternLabel)
                                {
                                    bool? patternMatch = governing.HasValue
                                        ? TryEvaluateConstantPattern(semanticModel, patternLabel.Pattern, governing.Value)
                                        : null;
                                    if (patternMatch == false)
                                        continue;
                                    if (patternMatch is null)
                                        return true;
                                    if (patternLabel.WhenClause is not null)
                                    {
                                        if (MayThrow(patternLabel.WhenClause.Condition))
                                            return true;
                                        bool? guardConst = EvalStaticBool(patternLabel.WhenClause.Condition);
                                        if (guardConst == false)
                                            continue;
                                        sectionMayMatch = true;
                                        if (guardConst == true)
                                        {
                                            definitelyMatched = true;
                                            break;
                                        }
                                    }
                                    else
                                    {
                                        sectionMayMatch = true;
                                        definitelyMatched = true;
                                        break;
                                    }
                                }
                                else
                                {
                                    return true;
                                }
                            }

                            if (sectionMayMatch)
                            {
                                if (section.Statements.Any(s =>
                                    (!IsUnreachableStatement(semanticModel, s) || ContainsLabeledStatement(s)) && MayThrow(s)))
                                    return true;
                                if (sectionHasDefault)
                                    defaultChecked = true;
                                if (definitelyMatched)
                                    return false;
                            }
                        }

                        if (defaultSection is not null && !defaultChecked)
                        {
                            return defaultSection.Statements.Any(s =>
                                (!IsUnreachableStatement(semanticModel, s) || ContainsLabeledStatement(s)) && MayThrow(s));
                        }
                        return false;
                    }
                case SwitchExpressionSyntax switchExpr:
                    {
                        if (MayThrow(switchExpr.GoverningExpression))
                            return true;

                        var governing = GetConstantValueWithParams(semanticModel, switchExpr.GoverningExpression, constantParamValues);
                        foreach (SwitchExpressionArmSyntax arm in switchExpr.Arms)
                        {
                            bool? patternMatch = governing.HasValue
                                ? TryEvaluateConstantPattern(semanticModel, arm.Pattern, governing.Value)
                                : null;
                            if (patternMatch == false)
                                continue;
                            if (patternMatch is null)
                                return true;

                            if (arm.WhenClause is not null)
                            {
                                if (MayThrow(arm.WhenClause.Condition))
                                    return true;
                                bool? guardConst = EvalStaticBool(arm.WhenClause.Condition);
                                if (guardConst == false)
                                    continue;
                                if (MayThrow(arm.Expression))
                                    return true;
                                if (guardConst == true)
                                    return false;
                            }
                            else
                            {
                                return MayThrow(arm.Expression);
                            }
                        }
                        return true;
                    }
                case ConditionalExpressionSyntax conditional:
                    return ConditionalMayThrow(conditional.Condition, conditional.WhenTrue, conditional.WhenFalse);
                case IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax or UnaryPatternSyntax { Pattern: ConstantPatternSyntax } } pattern:
                    return MayThrow(pattern.Expression);
                case LiteralExpressionSyntax:
                case DefaultExpressionSyntax:
                case TypeOfExpressionSyntax:
                case SizeOfExpressionSyntax:
                    return false;
                case ParenthesizedExpressionSyntax paren:
                    return MayThrow(paren.Expression);
                case IdentifierNameSyntax id:
                    return semanticModel.GetSymbolInfo(id).Symbol is not (ILocalSymbol or IParameterSymbol);
                case AssignmentExpressionSyntax assign:
                    if (!assign.IsKind(SyntaxKind.SimpleAssignmentExpression) && !assign.IsKind(SyntaxKind.CoalesceAssignmentExpression))
                        return true;
                    return assign.Left is not IdentifierNameSyntax leftId ||
                           semanticModel.GetSymbolInfo(leftId).Symbol is not (ILocalSymbol or IParameterSymbol) ||
                           ((assign.IsKind(SyntaxKind.SimpleAssignmentExpression) || MayEvaluateFallback(assign.Left)) && MayThrow(assign.Right));
                case PrefixUnaryExpressionSyntax prefix:
                    if (semanticModel.GetSymbolInfo(prefix).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
                        return true;
                    return !prefix.IsKind(SyntaxKind.LogicalNotExpression) || MayThrow(prefix.Operand);
                case BinaryExpressionSyntax binary:
                    if (semanticModel.GetSymbolInfo(binary).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
                        return true;
                    if (binary.IsKind(SyntaxKind.CoalesceExpression))
                        return MayThrow(binary.Left) ||
                               semanticModel.GetOperation(binary) is ICoalesceOperation { ValueConversion.IsUserDefined: true } ||
                               (MayEvaluateFallback(binary.Left) && MayThrow(binary.Right));
                    if (binary.IsKind(SyntaxKind.LogicalAndExpression) ||
                        binary.IsKind(SyntaxKind.LogicalOrExpression) ||
                        binary.IsKind(SyntaxKind.BitwiseAndExpression) ||
                        binary.IsKind(SyntaxKind.BitwiseOrExpression) ||
                        binary.IsKind(SyntaxKind.ExclusiveOrExpression) ||
                        binary.IsKind(SyntaxKind.EqualsExpression) ||
                        binary.IsKind(SyntaxKind.NotEqualsExpression) ||
                        binary.IsKind(SyntaxKind.LessThanExpression) ||
                        binary.IsKind(SyntaxKind.LessThanOrEqualExpression) ||
                        binary.IsKind(SyntaxKind.GreaterThanExpression) ||
                        binary.IsKind(SyntaxKind.GreaterThanOrEqualExpression))
                    {
                        return MayThrow(binary.Left) ||
                               (ShouldEvaluateRightOperand(semanticModel, binary, constantParamValues) != false && MayThrow(binary.Right));
                    }
                    return true;
                default:
                    return true;
            }
        }

        static bool? ShouldEvaluateRightOperand(SemanticModel semanticModel, BinaryExpressionSyntax binary,
            IReadOnlyDictionary<IParameterSymbol, object?>? constantParamValues)
        {
            if (!binary.IsKind(SyntaxKind.LogicalAndExpression) && !binary.IsKind(SyntaxKind.LogicalOrExpression))
                return true;

            if (semanticModel.GetSymbolInfo(binary).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
                return null;

            bool? leftConst = TryGetStaticBoolWithParams(semanticModel, binary.Left, constantParamValues);
            return binary.IsKind(SyntaxKind.LogicalAndExpression) ? leftConst : !leftConst;
        }

        static bool IsDelegateType(ITypeSymbol? type) =>
            type is INamedTypeSymbol { TypeKind: TypeKind.Delegate };

        static bool IsTrackableSourceMethod(IMethodSymbol method) =>
            !method.IsExtern &&
            !method.DeclaringSyntaxReferences.IsEmpty &&
            method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor or MethodKind.LocalFunction;

        static ExpressionSyntax UnwrapDelegateReceiver(ExpressionSyntax expr)
        {
            while (true)
            {
                if (expr is ParenthesizedExpressionSyntax paren)
                    expr = paren.Expression;
                else if (expr is PostfixUnaryExpressionSyntax postfix &&
                    postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
                    expr = postfix.Operand;
                else
                    return expr;
            }
        }

        static bool ContainsLabeledJump(SyntaxNode root) =>
            root.DescendantNodes(descendIntoChildren: child =>
                ReferenceEquals(child, root) ||
                child is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
            .Any(n => n is LabeledStatementSyntax ||
                (n is GotoStatementSyntax g && g.IsKind(SyntaxKind.GotoStatement)));

        static bool ContainsSwitchCaseJump(SwitchStatementSyntax switchStmt) =>
            switchStmt.DescendantNodes(descendIntoChildren: child =>
                ReferenceEquals(child, switchStmt) ||
                child is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax and not SwitchStatementSyntax)
            .Any(n => n is GotoStatementSyntax g &&
                (g.IsKind(SyntaxKind.GotoCaseStatement) || g.IsKind(SyntaxKind.GotoDefaultStatement)));

        static bool IsLabelInsideNode(ILabelSymbol label, SyntaxNode container) =>
            label.DeclaringSyntaxReferences.Any(syntaxRef =>
                syntaxRef.GetSyntax() is { } decl &&
                decl.SyntaxTree == container.SyntaxTree &&
                container.Span.Contains(decl.Span));

        static HashSet<ISymbol> CollectCapturedDelegateSymbols(SyntaxNode root, SemanticModel semanticModel)
        {
            HashSet<ISymbol> captured = new(SymbolEqualityComparer.Default);
            foreach (SyntaxNode nested in root.DescendantNodes(descendIntoChildren: child =>
                ReferenceEquals(child, root) ||
                child is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax))
            {
                if (nested is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
                    continue;
                if (ReferenceEquals(nested, root))
                    continue;

                foreach (IdentifierNameSyntax id in nested.DescendantNodes().OfType<IdentifierNameSyntax>())
                {
                    ISymbol? sym = semanticModel.GetSymbolInfo(id).Symbol;
                    if (sym is ILocalSymbol local && IsDelegateType(local.Type))
                        captured.Add(local);
                    else if (sym is IParameterSymbol param && IsDelegateType(param.Type))
                        captured.Add(param);
                }
            }
            return captured;
        }

        static bool TypeMapsEqual(
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? left,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? right)
        {
            if (ReferenceEquals(left, right))
                return true;
            if (left is null || right is null || left.Count != right.Count)
                return false;
            foreach (var (key, value) in left)
            {
                if (!right.TryGetValue(key, out ITypeSymbol? other) ||
                    !SymbolEqualityComparer.Default.Equals(value, other))
                    return false;
            }
            return true;
        }

        static bool? TryEvaluateConstantPattern(SemanticModel semanticModel, PatternSyntax pattern, object? value)
        {
            switch (pattern)
            {
                case DiscardPatternSyntax:
                    return true;

                case ParenthesizedPatternSyntax paren:
                    return TryEvaluateConstantPattern(semanticModel, paren.Pattern, value);

                case ConstantPatternSyntax constantPattern:
                    return semanticModel.GetConstantValue(constantPattern.Expression) is { HasValue: true, Value: var patternVal }
                        ? ConstantValuesEqual(value, patternVal)
                        : null;

                case UnaryPatternSyntax unary when unary.IsKind(SyntaxKind.NotPattern):
                    return TryEvaluateConstantPattern(semanticModel, unary.Pattern, value) is bool inner ? !inner : null;

                case BinaryPatternSyntax binary when binary.IsKind(SyntaxKind.OrPattern):
                    {
                        bool? left = TryEvaluateConstantPattern(semanticModel, binary.Left, value);
                        if (left == true)
                            return true;
                        bool? right = TryEvaluateConstantPattern(semanticModel, binary.Right, value);
                        return right == true ? true : left == false && right == false ? false : null;
                    }

                case BinaryPatternSyntax binary when binary.IsKind(SyntaxKind.AndPattern):
                    {
                        bool? left = TryEvaluateConstantPattern(semanticModel, binary.Left, value);
                        if (left == false)
                            return false;
                        bool? right = TryEvaluateConstantPattern(semanticModel, binary.Right, value);
                        return right == false ? false : left == true && right == true ? true : null;
                    }

                case RelationalPatternSyntax relational:
                    if (value is not null &&
                        semanticModel.GetConstantValue(relational.Expression) is { HasValue: true, Value: { } bound } &&
                        TryConvertToNumericConstant(value, out decimal leftNum) &&
                        TryConvertToNumericConstant(bound, out decimal rightNum))
                    {
                        int cmp = leftNum.CompareTo(rightNum);
                        return relational.OperatorToken.Kind() switch
                        {
                            SyntaxKind.LessThanToken => cmp < 0,
                            SyntaxKind.LessThanEqualsToken => cmp <= 0,
                            SyntaxKind.GreaterThanToken => cmp > 0,
                            SyntaxKind.GreaterThanEqualsToken => cmp >= 0,
                            _ => null
                        };
                    }
                    return null;

                default:
                    return null;
            }
        }

        static bool TryConvertToNumericConstant(object value, out decimal numeric)
        {
            if (value is char c)
            {
                numeric = c;
                return true;
            }
            if (Type.GetTypeCode(value.GetType()) is >= TypeCode.SByte and <= TypeCode.UInt64)
            {
                numeric = System.Convert.ToDecimal(value);
                return true;
            }
            numeric = 0;
            return false;
        }

        static bool ConstantValuesEqual(object? left, object? right)
        {
            if (left is null || right is null)
                return left is null && right is null;
            if (Equals(left, right))
                return true;
            return TryConvertToNumericConstant(left, out decimal leftNum) &&
                TryConvertToNumericConstant(right, out decimal rightNum) &&
                leftNum == rightNum;
        }

        static Dictionary<ITypeParameterSymbol, ITypeSymbol>? BuildTypeParameterMap(
            INamedTypeSymbol? containingType,
            IMethodSymbol? method = null)
        {
            Dictionary<ITypeParameterSymbol, ITypeSymbol>? map = null;

            void AddMapping(ITypeParameterSymbol param, ITypeSymbol arg)
            {
                if (SymbolEqualityComparer.Default.Equals(param, arg))
                    return;
                map ??= new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
                map[param] = arg;
                if (!SymbolEqualityComparer.Default.Equals(param.OriginalDefinition, param))
                    map[param.OriginalDefinition] = arg;
            }

            for (INamedTypeSymbol? current = containingType; current is not null; current = current.ContainingType)
            {
                if (!current.IsGenericType) continue;
                for (int i = 0; i < current.TypeParameters.Length && i < current.TypeArguments.Length; i++)
                {
                    AddMapping(current.OriginalDefinition.TypeParameters[i], current.TypeArguments[i]);
                    AddMapping(current.TypeParameters[i], current.TypeArguments[i]);
                }
            }

            if (method is { IsGenericMethod: true })
            {
                IMethodSymbol original = method.OriginalDefinition;
                for (int i = 0; i < method.TypeParameters.Length && i < method.TypeArguments.Length; i++)
                {
                    AddMapping(original.TypeParameters[i], method.TypeArguments[i]);
                    AddMapping(method.TypeParameters[i], method.TypeArguments[i]);
                }
            }

            return map;
        }

        static ITypeSymbol? SubstituteTypeCore(
            ITypeSymbol? type,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (type is null || typeMap is null || typeMap.Count == 0)
                return type;

            return type switch
            {
                ITypeParameterSymbol typeParameter =>
                    typeMap.TryGetValue(typeParameter, out ITypeSymbol? replacement) ||
                    typeMap.TryGetValue(typeParameter.OriginalDefinition, out replacement)
                        ? replacement
                        : typeParameter,
                IArrayTypeSymbol arrayType =>
                    SubstituteTypeCore(arrayType.ElementType, typeMap, compilation) is { } substitutedElement &&
                    !SymbolEqualityComparer.Default.Equals(substitutedElement, arrayType.ElementType)
                        ? compilation.CreateArrayTypeSymbol(substitutedElement, arrayType.Rank)
                        : arrayType,
                INamedTypeSymbol namedType => SubstituteNamedTypeCore(namedType, typeMap, compilation),
                _ => type
            };
        }

        static INamedTypeSymbol SubstituteNamedTypeCore(
            INamedTypeSymbol namedType,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (typeMap is null || typeMap.Count == 0 || namedType.IsUnboundGenericType)
                return namedType;

            INamedTypeSymbol? template = null;
            if (namedType.ContainingType is { } containingType)
            {
                INamedTypeSymbol substitutedContaining = SubstituteNamedTypeCore(containingType, typeMap, compilation);
                if (!SymbolEqualityComparer.Default.Equals(substitutedContaining, containingType))
                {
                    template = substitutedContaining.GetTypeMembers(namedType.Name, namedType.Arity)
                        .FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, namedType.OriginalDefinition));
                }
            }

            if (namedType.IsGenericType && namedType.TypeArguments.Length > 0)
            {
                bool changed = template is not null;
                ITypeSymbol[] substitutedArgs = new ITypeSymbol[namedType.TypeArguments.Length];
                for (int i = 0; i < namedType.TypeArguments.Length; i++)
                {
                    ITypeSymbol arg = namedType.TypeArguments[i];
                    ITypeSymbol substituted = SubstituteTypeCore(arg, typeMap, compilation)!;
                    substitutedArgs[i] = substituted;
                    if (!SymbolEqualityComparer.Default.Equals(substituted, arg))
                        changed = true;
                }
                if (changed)
                    return (template ?? namedType.OriginalDefinition).Construct(substitutedArgs);
            }

            return template ?? namedType;
        }

        static IFieldSymbol SubstituteFieldCore(
            IFieldSymbol field,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (typeMap is null || typeMap.Count == 0)
                return field;

            INamedTypeSymbol containingType = SubstituteNamedTypeCore(field.ContainingType, typeMap, compilation);
            if (SymbolEqualityComparer.Default.Equals(containingType, field.ContainingType))
                return field;

            return containingType.GetMembers(field.Name)
                .OfType<IFieldSymbol>()
                .FirstOrDefault(f => SymbolEqualityComparer.Default.Equals(f.OriginalDefinition, field.OriginalDefinition))
                ?? field;
        }

        static IPropertySymbol SubstitutePropertyCore(
            IPropertySymbol property,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (typeMap is null || typeMap.Count == 0)
                return property;

            INamedTypeSymbol containingType = SubstituteNamedTypeCore(property.ContainingType, typeMap, compilation);
            if (SymbolEqualityComparer.Default.Equals(containingType, property.ContainingType))
                return property;

            return containingType.GetMembers(property.Name)
                .OfType<IPropertySymbol>()
                .FirstOrDefault(p => SymbolEqualityComparer.Default.Equals(p.OriginalDefinition, property.OriginalDefinition))
                ?? property;
        }

        static IMethodSymbol? SubstituteMethodCore(
            IMethodSymbol? method,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (method is null)
                return null;
            method = method.ReducedFrom ?? method;
            if (typeMap is null || typeMap.Count == 0)
                return method;

            IMethodSymbol target = method;
            bool containingChanged = false;
            if (method.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction))
            {
                INamedTypeSymbol containingType = SubstituteNamedTypeCore(method.ContainingType, typeMap, compilation);
                if (!SymbolEqualityComparer.Default.Equals(containingType, method.ContainingType))
                {
                    IMethodSymbol? rebound = (method.MethodKind == MethodKind.Constructor
                            ? containingType.Constructors
                            : containingType.GetMembers(method.Name).OfType<IMethodSymbol>())
                        .FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, method.OriginalDefinition));
                    if (rebound is not null)
                    {
                        target = rebound;
                        containingChanged = true;
                    }
                }
            }

            if (method.IsGenericMethod && method.TypeArguments.Length > 0 && target.IsGenericMethod &&
                target.TypeParameters.Length == method.TypeArguments.Length)
            {
                bool argsChanged = containingChanged;
                ITypeSymbol[] substitutedArgs = new ITypeSymbol[method.TypeArguments.Length];
                for (int i = 0; i < method.TypeArguments.Length; i++)
                {
                    ITypeSymbol arg = method.TypeArguments[i];
                    ITypeSymbol substituted = SubstituteTypeCore(arg, typeMap, compilation)!;
                    substitutedArgs[i] = substituted;
                    if (!SymbolEqualityComparer.Default.Equals(substituted, arg))
                        argsChanged = true;
                }
                if (argsChanged)
                    return target.ConstructedFrom.Construct(substitutedArgs);
            }

            return target;
        }

        static (bool ReadsGetter, bool WritesSetter) ClassifyPropertyAccess(SyntaxNode node)
        {
            SyntaxNode unwrapped = node;
            while (unwrapped.Parent is ParenthesizedExpressionSyntax
                or ArgumentSyntax { Parent: TupleExpressionSyntax }
                or TupleExpressionSyntax)
            {
                unwrapped = unwrapped.Parent;
            }

            if (unwrapped.Parent is AssignmentExpressionSyntax assignment && ReferenceEquals(assignment.Left, unwrapped))
            {
                if (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                {
                    return assignment.Right is InitializerExpressionSyntax
                        ? (true, false)
                        : (false, true);
                }

                return (true, true);
            }

            if (unwrapped.Parent is PrefixUnaryExpressionSyntax prefix &&
                (prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression)))
            {
                return (true, true);
            }

            if (unwrapped.Parent is PostfixUnaryExpressionSyntax postfix &&
                (postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression)))
            {
                return (true, true);
            }

            return (true, false);
        }

        static bool OverridesOrEqualsMethod(IMethodSymbol candidate, IMethodSymbol target)
        {
            for (IMethodSymbol? current = candidate; current is not null; current = current.OverriddenMethod)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target.OriginalDefinition))
                    return true;
            }
            return false;
        }
    }
}
