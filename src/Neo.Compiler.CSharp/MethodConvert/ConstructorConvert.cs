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
        public HashSet<INamedTypeSymbol> UnknownTypes { get; } = new(SymbolEqualityComparer.Default);

        public bool IsEmpty => DeferredIds.Count == 0 && Parameters.Count == 0 && UnknownTypes.Count == 0;

        public DelegateValueSet Clone()
        {
            DelegateValueSet copy = new();
            copy.DeferredIds.UnionWith(DeferredIds);
            copy.Parameters.UnionWith(Parameters);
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
            foreach (INamedTypeSymbol type in other.UnknownTypes)
                changed |= UnknownTypes.Add(type);
            return changed;
        }
    }

    private sealed class DeferredDelegate(
        INamedTypeSymbol delegateType,
        SyntaxNode? anonymousFunction,
        IAssemblySymbol? assembly,
        IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
        IMethodSymbol? methodGroup,
        INamedTypeSymbol? receiverType,
        bool allowVirtual)
    {
        public INamedTypeSymbol DelegateType { get; } = delegateType;
        public SyntaxNode? AnonymousFunction { get; } = anonymousFunction;
        public IAssemblySymbol? Assembly { get; } = assembly;
        public IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? TypeMap { get; } = typeMap;
        public IMethodSymbol? MethodGroup { get; } = methodGroup;
        public INamedTypeSymbol? ReceiverType { get; } = receiverType;
        public bool AllowVirtual { get; } = allowVirtual;
    }

    private sealed class DelegateScanState
    {
        public HashSet<int> InvokedDeferredIds { get; } = new();
        public HashSet<(IMethodSymbol Method, int Ordinal)> InvokedParameters { get; } = new(MethodParameterKeyComparer.Instance);
        public HashSet<INamedTypeSymbol> InvokedTypes { get; } = new(SymbolEqualityComparer.Default);
        public HashSet<int> ScannedDelegates { get; } = new();
    }

    private const int MaxFixpointPasses = 64;

    private sealed class DelegateEnv
    {
        public Dictionary<ISymbol, DelegateValueSet> Values { get; } = new(SymbolEqualityComparer.Default);
        public bool IsReachable { get; set; } = true;

        public static DelegateEnv CreateUnreachable() => new() { IsReachable = false };

        public DelegateEnv Clone()
        {
            DelegateEnv copy = new() { IsReachable = IsReachable };
            foreach (var (key, value) in Values)
                copy.Values[key] = value.Clone();
            return copy;
        }

        public void SetUnreachable()
        {
            IsReachable = false;
            Values.Clear();
        }

        public void ReplaceWith(DelegateEnv source)
        {
            IsReachable = source.IsReachable;
            Values.Clear();
            if (!source.IsReachable)
                return;
            foreach (var (key, value) in source.Values)
                Values[key] = value.Clone();
        }

        public bool MergeFrom(DelegateEnv source)
        {
            if (!source.IsReachable)
                return false;

            bool changed = !IsReachable;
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
            return changed;
        }
    }

    private sealed class JumpExitTarget
    {
        public DelegateEnv Env { get; } = DelegateEnv.CreateUnreachable();
    }

    private sealed class SwitchJumpTarget(SwitchStatementSyntax switchStatement)
    {
        public SwitchStatementSyntax SwitchStatement { get; } = switchStatement;
        public Dictionary<SwitchSectionSyntax, DelegateEnv> SectionEnvs { get; } = new();
    }

    private sealed class LabelGotoInterceptor(TryStatementSyntax tryStatement)
    {
        public TryStatementSyntax TryStatement { get; } = tryStatement;
        public Dictionary<ILabelSymbol, DelegateEnv> PendingLabels { get; } = new(SymbolEqualityComparer.Default);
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
        Dictionary<IMethodSymbol, DelegateValueSet> delegateReturns = new(SymbolEqualityComparer.Default);
        Dictionary<ISymbol, int> expansionDepths = new(SymbolEqualityComparer.Default);
        DelegateScanState readFieldDelegates = new();
        DelegateScanState vtableDelegates = new();
        DelegateScanState reachableDelegates = new();
        Dictionary<ITypeSymbol, int> initializedVTables = new(SymbolEqualityComparer.Default);
        int staticFieldInitializationStart = _instructions.Count;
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
        defaultInitializers.AddRange(_instructions[defaultsStart..]);
        _instructions.RemoveRange(defaultsStart, _instructions.Count - defaultsStart);
        // C# initializes all fields to their defaults before running explicit initializers.
        // A later field without an initializer must not overwrite an earlier assignment.
        _instructions.InsertRange(0, defaultInitializers);

        int GetExpansionDepth(ISymbol? symbol)
            => symbol is not null && expansionDepths.TryGetValue(symbol, out int depth) ? depth : 0;

        void RecordExpansionDepth(ISymbol symbol, int depth)
        {
            if (expansionDepths.TryGetValue(symbol, out int existing))
            {
                if (depth < existing)
                    expansionDepths[symbol] = depth;
            }
            else
            {
                expansionDepths[symbol] = depth;
            }
        }

        void RecordSubstitutedSymbol(ISymbol substituted, int parentExpansionDepth, int parentTypeDepth)
        {
            int substitutedTypeDepth = substituted switch
            {
                IMethodSymbol methodSymbol => GetGenericDepth(methodSymbol),
                INamedTypeSymbol namedType => GetGenericTypeDepth(namedType),
                ITypeSymbol typeSymbol => GetGenericTypeDepth(typeSymbol),
                _ => 0
            };
            int nextDepth = parentExpansionDepth + (substitutedTypeDepth > parentTypeDepth ? 1 : 0);
            RecordExpansionDepth(substituted, nextDepth);
            if (substituted is IMethodSymbol { ContainingType: { } containing })
                RecordExpansionDepth(containing, nextDepth);
        }

        void InitializeClass(INamedTypeSymbol @class)
        {
            // Types from metadata (string, Math, ...) and open generic definitions have no concrete static slots.
            if (@class.DeclaringSyntaxReferences.IsEmpty || ContainsTypeParameters(@class)) return;
            int classExpansionDepth = GetExpansionDepth(@class);
            if (classExpansionDepth > MaxGenericTypeDepth)
            {
                if (@class.GetMembers().OfType<IFieldSymbol>().Any(f => f.IsStatic && !f.IsConst))
                    throw new CompilationException(@class, DiagnosticId.SyntaxNotSupported,
                        $"Generic static initializer instantiation depth exceeded the supported limit ({MaxGenericTypeDepth}) for '{@class}'.");
                return;
            }
            if (initializedClasses.Contains(@class)) return;

            if (@class.BaseType is { } baseType)
            {
                RecordExpansionDepth(baseType, classExpansionDepth + (GetGenericTypeDepth(baseType) > GetGenericTypeDepth(@class) ? 1 : 0));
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
                    _context.RecordGenericExpansionDepth(@class, classExpansionDepth);
                    ProcessFieldInitializer(model, field, null, () =>
                    {
                        byte index = _context.AddStaticField(field);
                        AccessSlot(OpCode.STSFLD, index);
                    }, () => defaultOnly = true);
                    if (defaultOnly)
                    {
                        defaultInitializedFields.Add(field);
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
                GetExpansionDepth(named) > MaxGenericTypeDepth)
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
            INamedTypeSymbol? currentContainingType = null)
        {
            if (assembly is not ISourceAssemblySymbol sourceAssembly) return;
            SemanticModel semanticModel = sourceAssembly.Compilation.GetSemanticModel(syntax.SyntaxTree);
            Compilation compilation = sourceAssembly.Compilation;

            int currentExpansionDepth = currentMethod is not null
                ? GetExpansionDepth(currentMethod)
                : GetExpansionDepth(currentContainingType);
            int currentTypeDepth = currentMethod is not null
                ? GetGenericDepth(currentMethod)
                : (currentContainingType is not null ? GetGenericTypeDepth(currentContainingType) : 0);

            ITypeSymbol? SubstituteType(ITypeSymbol? type, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                ITypeSymbol? substituted = SubstituteTypeCore(type, map, comp);
                if (substituted is INamedTypeSymbol named && type is not null && !SymbolEqualityComparer.Default.Equals(substituted, type))
                    RecordSubstitutedSymbol(named, currentExpansionDepth, currentTypeDepth);
                return substituted;
            }

            IFieldSymbol SubstituteField(IFieldSymbol field, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                IFieldSymbol substituted = SubstituteFieldCore(field, map, comp);
                if (!SymbolEqualityComparer.Default.Equals(substituted.ContainingType, field.ContainingType))
                    RecordSubstitutedSymbol(substituted.ContainingType, currentExpansionDepth, currentTypeDepth);
                return substituted;
            }

            IPropertySymbol SubstituteProperty(IPropertySymbol property, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                IPropertySymbol substituted = SubstitutePropertyCore(property, map, comp);
                if (!SymbolEqualityComparer.Default.Equals(substituted.ContainingType, property.ContainingType))
                    RecordSubstitutedSymbol(substituted.ContainingType, currentExpansionDepth, currentTypeDepth);
                return substituted;
            }

            IMethodSymbol? SubstituteMethod(IMethodSymbol? method, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? map, Compilation comp)
            {
                IMethodSymbol? substituted = SubstituteMethodCore(method, map, comp);
                if (substituted is not null && method is not null && !SymbolEqualityComparer.Default.Equals(substituted, method.ReducedFrom ?? method))
                    RecordSubstitutedSymbol(substituted, currentExpansionDepth, currentTypeDepth);
                return substituted;
            }

            bool hasLabeledJump = ContainsLabeledJump(syntax);
            HashSet<ISymbol> capturedDelegateSymbols = CollectCapturedDelegateSymbols(syntax, semanticModel);
            HashSet<ISymbol> trackedDelegateParameters = new(SymbolEqualityComparer.Default);
            DelegateEnv rootEnv = new();
            DelegateValueSet? returnValues = null;
            Dictionary<ILabelSymbol, DelegateEnv> labelEnvs = new(SymbolEqualityComparer.Default);
            bool labelEnvsChanged = false;
            Stack<JumpExitTarget> breakTargetStack = new();
            Stack<JumpExitTarget> continueTargetStack = new();
            Stack<SwitchJumpTarget> switchGotoStack = new();
            Stack<LabelGotoInterceptor> labelGotoStack = new();
            Stack<DelegateEnv> tryThrowEnvStack = new();

            if (currentMethod is not null &&
                currentMethod.MethodKind is MethodKind.Ordinary or MethodKind.Constructor or MethodKind.LocalFunction)
            {
                foreach (IParameterSymbol origParam in currentMethod.OriginalDefinition.Parameters)
                {
                    if (SubstituteType(origParam.Type, typeMap, compilation) is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } paramDelegateType)
                        continue;

                    trackedDelegateParameters.Add(origParam);
                    var paramKey = (currentMethod, origParam.Ordinal);
                    if (origParam.RefKind is RefKind.Ref or RefKind.Out || capturedDelegateSymbols.Contains(origParam))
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
            if (currentMethod is not null && returnValues is not null)
                delegateReturns[currentMethod] = returnValues;

            void WalkReturnExpression(ExpressionSyntax expression, DelegateEnv env)
            {
                DelegateValueSet? value = WalkNode(expression, env, valueConsumed: false);
                if (currentMethod?.ReturnType is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } returnType)
                    return;

                returnValues ??= new DelegateValueSet();
                if (value is not null)
                    returnValues.UnionWith(value);
                else if (!UnwrapDelegateReceiver(expression).IsKind(SyntaxKind.NullLiteralExpression))
                    returnValues.UnknownTypes.Add(returnType);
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

            static DelegateValueSet CreateUnknownValue(INamedTypeSymbol delegateType)
            {
                DelegateValueSet value = new();
                value.UnknownTypes.Add(delegateType);
                return value;
            }

            bool IsTrackedDelegateSymbol(ISymbol? symbol)
            {
                if (symbol is ILocalSymbol local && IsDelegateType(SubstituteType(local.Type, typeMap, compilation)))
                    return !capturedDelegateSymbols.Contains(local) || true;
                return symbol is IParameterSymbol param && trackedDelegateParameters.Contains(param);
            }

            DelegateValueSet CreateUnknownValueForSymbol(ISymbol symbol)
            {
                ITypeSymbol? rawType = symbol switch
                {
                    ILocalSymbol local => local.Type,
                    IParameterSymbol param => param.Type,
                    _ => null
                };
                return SubstituteType(rawType, typeMap, compilation) is INamedTypeSymbol { TypeKind: TypeKind.Delegate } named
                    ? CreateUnknownValue(named)
                    : new DelegateValueSet();
            }

            void AssignTrackedSymbol(ISymbol symbol, DelegateValueSet? value, bool isStrong, DelegateEnv env)
            {
                bool captured = capturedDelegateSymbols.Contains(symbol);
                if (captured)
                    EscapeDelegateValue(value);

                DelegateValueSet assigned = value?.Clone() ?? new DelegateValueSet();
                if (isStrong && !captured)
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
                    if (sym is not null && IsTrackedDelegateSymbol(sym))
                        AssignTrackedSymbol(sym, CreateUnknownValueForSymbol(sym), isStrong: false, env);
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
                    DelegateValueSet? val = id >= 0 ? CreateDeferredValue(id) : null;
                    if (!valueConsumed)
                        EscapeDelegateValue(val);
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
                                if (IsDelegateType(localType))
                                {
                                    DelegateValueSet? initVal = WalkNode(declarator.Initializer.Value, env, valueConsumed: true);
                                    AssignTrackedSymbol(declaredLocal, initVal, isStrong: true, env);
                                    return null;
                                }
                                WalkNode(declarator.Initializer.Value, env, valueConsumed: false);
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
                            if (targetLeft is IdentifierNameSyntax && !IsQualifiedNameChild(targetLeft))
                            {
                                ISymbol? leftSym = semanticModel.GetSymbolInfo(targetLeft).Symbol;
                                if (leftSym is IDiscardSymbol && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                                {
                                    WalkNode(assignment.Right, env, valueConsumed: true);
                                    return null;
                                }
                                if (leftSym is not null && IsTrackedDelegateSymbol(leftSym))
                                {
                                    DelegateValueSet? rhs = WalkNode(assignment.Right, env, valueConsumed: true);
                                    bool isSimple = assignment.IsKind(SyntaxKind.SimpleAssignmentExpression);
                                    AssignTrackedSymbol(leftSym, rhs, isStrong: isSimple, env);
                                    DelegateValueSet? result = isSimple
                                        ? rhs?.Clone()
                                        : env.Values.TryGetValue(leftSym, out var cur) ? cur.Clone() : rhs?.Clone();
                                    if (!valueConsumed)
                                        EscapeDelegateValue(result);
                                    return result;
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

                    case ConditionalAccessExpressionSyntax condAccess:
                        {
                            CheckExpressionConversions(condAccess);
                            DelegateValueSet? receiverVal = WalkNode(condAccess.Expression, env, valueConsumed: true);
                            if (semanticModel.GetConstantValue(condAccess.Expression) is { HasValue: true, Value: null })
                                return null;

                            if (condAccess.WhenNotNull is InvocationExpressionSyntax condInv &&
                                condInv.Expression is MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" } &&
                                semanticModel.GetSymbolInfo(condInv).Symbol is IMethodSymbol { Name: "Invoke", ContainingType.TypeKind: TypeKind.Delegate } condInvokeMethod)
                            {
                                var branchEnv = env.Clone();
                                foreach (ArgumentSyntax arg in condInv.ArgumentList.Arguments)
                                    WalkNode(arg, branchEnv, valueConsumed: false);
                                env.MergeFrom(branchEnv);

                                if (semanticModel.GetSymbolInfo(UnwrapDelegateReceiver(condAccess.Expression)).Symbol is not IEventSymbol &&
                                    SubstituteType(condInvokeMethod.ContainingType, typeMap, compilation) is INamedTypeSymbol condDelegateType)
                                {
                                    RecordInvokedDelegateValue(delegateState, receiverVal, condDelegateType, recordReadFields, registerVTables);
                                }
                                return GetExpressionDelegateFallback(condAccess, valueConsumed);
                            }

                            EscapeDelegateValue(receiverVal);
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
                                    WalkNode(arg, env, valueConsumed: false);
                                if (semanticModel.GetSymbolInfo(UnwrapDelegateReceiver(receiverExpr)).Symbol is not IEventSymbol &&
                                    SubstituteType(invokeMethod.ContainingType, typeMap, compilation) is INamedTypeSymbol delegateType)
                                {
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
                                var arguments = WalkCallArguments(invocation.ArgumentList, substitutedMethod, env);
                                var (receiverType, allowVirtual) = GetReceiverConstraint(invocation, substitutedMethod.ContainingType, substitutedMethod.IsStatic);
                                ScanMethodAndOverrides(substitutedMethod, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, receiverType, allowVirtual);
                                var targets = GetKnownDelegateReturn(substitutedMethod, allowVirtual);
                                if (targets is null)
                                    return GetExpressionDelegateFallback(invocation, valueConsumed);

                                // Bind forwarded parameters to this call, not all calls to the factory.
                                var result = targets.Clone();
                                foreach (var parameter in targets.Parameters)
                                {
                                    if (!SymbolEqualityComparer.Default.Equals(parameter.Method, substitutedMethod))
                                        continue;

                                    var argument = parameter.Ordinal == 0 && method.ReducedFrom is not null
                                        ? receiver
                                        : arguments?[parameter.Ordinal];
                                    if (argument is null)
                                        return GetExpressionDelegateFallback(invocation, valueConsumed);

                                    result.Parameters.Remove(parameter);
                                    result.UnionWith(argument);
                                }
                                if (!valueConsumed)
                                    EscapeDelegateValue(result);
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
                            bool? ifConst = TryGetStaticBool(semanticModel, ifStmt.Condition);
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
                            bool? condConst = TryGetStaticBool(semanticModel, condExpr.Condition);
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
                                DelegateValueSet? leftVal = WalkNode(binary.Left, env, valueConsumed: true);
                                DelegateValueSet? result = leftVal?.Clone();
                                if (!IsShortCircuitedRightOperand(semanticModel, binary))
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
                                    EscapeDelegateValue(result);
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
                            if (!IsShortCircuitedRightOperand(semanticModel, binary))
                            {
                                if (binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression))
                                {
                                    var rightEnv = env.Clone();
                                    WalkNode(binary.Right, rightEnv, valueConsumed: false);
                                    env.MergeFrom(rightEnv);
                                }
                                else
                                {
                                    WalkNode(binary.Right, env, valueConsumed: false);
                                }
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
                            bool? condConst = TryGetStaticBool(semanticModel, whileStmt.Condition);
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
                            bool? condConst = TryGetStaticBool(semanticModel, doStmt.Condition);
                            WalkLoopFixpoint(
                                doStmt,
                                env,
                                walkIteration: (bodyEnv, contEnv, exitEnv) =>
                                {
                                    WalkNode(doStmt.Statement, bodyEnv, valueConsumed: false);
                                    contEnv.MergeFrom(bodyEnv);
                                    if (contEnv.IsReachable)
                                    {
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

                            bool? condConst = forStmt.Condition is not null ? TryGetStaticBool(semanticModel, forStmt.Condition) : true;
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
                                    if (contEnv.IsReachable)
                                    {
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
                            JumpExitTarget? localBreak = tryStmt.Finally is not null && breakTargetStack.Count > 0
                                ? new JumpExitTarget()
                                : null;
                            JumpExitTarget? localContinue = tryStmt.Finally is not null && continueTargetStack.Count > 0
                                ? new JumpExitTarget()
                                : null;
                            SwitchJumpTarget? localSwitchGoto = tryStmt.Finally is not null && switchGotoStack.Count > 0
                                ? new SwitchJumpTarget(switchGotoStack.Peek().SwitchStatement)
                                : null;
                            LabelGotoInterceptor? localLabelGoto = tryStmt.Finally is not null && hasLabeledJump
                                ? new LabelGotoInterceptor(tryStmt)
                                : null;

                            if (localBreak is not null)
                                breakTargetStack.Push(localBreak);
                            if (localContinue is not null)
                                continueTargetStack.Push(localContinue);
                            if (localSwitchGoto is not null)
                                switchGotoStack.Push(localSwitchGoto);
                            if (localLabelGoto is not null)
                                labelGotoStack.Push(localLabelGoto);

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

                                if (finallyThrowEnv is not null)
                                    tryThrowEnvStack.Push(finallyThrowEnv);
                                try
                                {
                                    foreach (CatchClauseSyntax catchClause in tryStmt.Catches)
                                    {
                                        var catchEnv = throwEnv.Clone();
                                        if (catchClause.Filter is not null)
                                            WalkNode(catchClause.Filter, catchEnv, valueConsumed: false);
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
                            finally
                            {
                                if (localLabelGoto is not null)
                                    labelGotoStack.Pop();
                                if (localSwitchGoto is not null)
                                    switchGotoStack.Pop();
                                if (localContinue is not null)
                                    continueTargetStack.Pop();
                                if (localBreak is not null)
                                    breakTargetStack.Pop();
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

                                if (localBreak is { Env.IsReachable: true })
                                {
                                    WalkNode(tryStmt.Finally.Block, localBreak.Env, valueConsumed: false);
                                    if (localBreak.Env.IsReachable)
                                        breakTargetStack.Peek().Env.MergeFrom(localBreak.Env);
                                }

                                if (localContinue is { Env.IsReachable: true })
                                {
                                    WalkNode(tryStmt.Finally.Block, localContinue.Env, valueConsumed: false);
                                    if (localContinue.Env.IsReachable)
                                        continueTargetStack.Peek().Env.MergeFrom(localContinue.Env);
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

                                if (localLabelGoto is { PendingLabels.Count: > 0 })
                                {
                                    foreach (var (targetLabel, targetEnv) in localLabelGoto.PendingLabels)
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
                        env.SetUnreachable();
                        return null;

                    case ThrowStatementSyntax throwStmt:
                        if (throwStmt.Expression is not null)
                            WalkNode(throwStmt.Expression, env, valueConsumed: false);
                        env.SetUnreachable();
                        return null;

                    case BreakStatementSyntax:
                        if (breakTargetStack.Count > 0)
                            breakTargetStack.Peek().Env.MergeFrom(env);
                        env.SetUnreachable();
                        return null;

                    case ContinueStatementSyntax:
                        if (continueTargetStack.Count > 0)
                            continueTargetStack.Peek().Env.MergeFrom(env);
                        env.SetUnreachable();
                        return null;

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
                            Optional<object?> switchVal = semanticModel.GetConstantValue(switchExpr.GoverningExpression);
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
                                    bool? guardConst = TryGetStaticBool(semanticModel, arm.WhenClause.Condition);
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

                                if (node is IdentifierNameSyntax && !IsQualifiedNameChild(node) &&
                                    nodeSymbol is not null && IsTrackedDelegateSymbol(nodeSymbol))
                                {
                                    CheckExpressionConversions((ExpressionSyntax)node);
                                    DelegateValueSet val = env.Values.TryGetValue(nodeSymbol, out var cur)
                                        ? cur.Clone()
                                        : CreateUnknownValueForSymbol(nodeSymbol);
                                    if (!valueConsumed)
                                        EscapeDelegateValue(val);
                                    return val;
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

            void RecordLabelGoto(ILabelSymbol targetLabel, DelegateEnv sourceEnv)
            {
                if (labelGotoStack.Count > 0)
                {
                    LabelGotoInterceptor interceptor = labelGotoStack.Peek();
                    if (!IsLabelInsideNode(targetLabel, interceptor.TryStatement))
                    {
                        if (!interceptor.PendingLabels.TryGetValue(targetLabel, out var pendingEnv))
                        {
                            pendingEnv = DelegateEnv.CreateUnreachable();
                            interceptor.PendingLabels[targetLabel] = pendingEnv;
                        }
                        pendingEnv.MergeFrom(sourceEnv);
                        return;
                    }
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
                    var contTarget = new JumpExitTarget();
                    var breakTarget = new JumpExitTarget();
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

            DelegateValueSet?[]? WalkCallArguments(ArgumentListSyntax argumentList, IMethodSymbol substitutedCallee, DelegateEnv env)
            {
                DelegateValueSet?[]? arguments = null;
                bool trackable = IsTrackableSourceMethod(substitutedCallee);
                foreach (ArgumentSyntax arg in argumentList.Arguments)
                {
                    if (arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
                    {
                        if (arg.Expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax desig } &&
                            semanticModel.GetDeclaredSymbol(desig) is ILocalSymbol outLocal &&
                            IsTrackedDelegateSymbol(outLocal))
                        {
                            AssignTrackedSymbol(outLocal, CreateUnknownValueForSymbol(outLocal), isStrong: true, env);
                            continue;
                        }
                        ExpressionSyntax outTarget = UnwrapDelegateReceiver(arg.Expression);
                        if (outTarget is IdentifierNameSyntax && !IsQualifiedNameChild(outTarget) &&
                            semanticModel.GetSymbolInfo(outTarget).Symbol is ISymbol outSym &&
                            IsTrackedDelegateSymbol(outSym))
                        {
                            AssignTrackedSymbol(outSym, CreateUnknownValueForSymbol(outSym), isStrong: true, env);
                            continue;
                        }
                        WalkNode(arg.Expression, env, valueConsumed: false);
                        continue;
                    }

                    if (arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword))
                    {
                        ExpressionSyntax refTarget = UnwrapDelegateReceiver(arg.Expression);
                        if (refTarget is IdentifierNameSyntax && !IsQualifiedNameChild(refTarget) &&
                            semanticModel.GetSymbolInfo(refTarget).Symbol is ISymbol refSym &&
                            IsTrackedDelegateSymbol(refSym))
                        {
                            if (env.Values.TryGetValue(refSym, out var cur))
                                EscapeDelegateValue(cur);
                            AssignTrackedSymbol(refSym, CreateUnknownValueForSymbol(refSym), isStrong: false, env);
                            continue;
                        }
                        WalkNode(arg.Expression, env, valueConsumed: false);
                        continue;
                    }

                    if (trackable && TryGetTrackableDelegateParameterOrdinal(arg, substitutedCallee, out int paramOrdinal))
                    {
                        DelegateValueSet? argVal = WalkNode(arg.Expression, env, valueConsumed: true);
                        RecordParameterIncomingValue((substitutedCallee, paramOrdinal), argVal);
                        if (IsDelegateType(substitutedCallee.ReturnType))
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
                        var breakTarget = new JumpExitTarget();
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

                Optional<object?> governing = semanticModel.GetConstantValue(switchStmt.Expression);
                SwitchSectionSyntax? defaultSection = null;
                bool defaultWalked = false;
                bool definitelyMatched = false;
                var exitTarget = new JumpExitTarget();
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
                                    bool? guardConst = TryGetStaticBool(semanticModel, patternLabel.WhenClause.Condition);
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
                return AddDeferredDelegate(new DeferredDelegate(delegateType, anonymousFunction, assembly, typeMap, null, null, false));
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
                escapedDeferredIds.Add(id);
            foreach (var paramKey in value.Parameters)
                escapedParameters.Add(paramKey);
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
                ScanDependencies(initializer.Value, field.ContainingAssembly, visitedMembers, virtualMethods, scannedOverrides, delegateState, recordReadFields, registerVTables, BuildTypeParameterMap(field.ContainingType), currentContainingType: field.ContainingType);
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
            if (GetExpansionDepth(method) > MaxGenericTypeDepth) return;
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
                        RecordSubstitutedSymbol(target, GetExpansionDepth(method), GetGenericDepth(method));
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
            if (GetExpansionDepth(method) > MaxGenericTypeDepth) return;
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

        static bool? TryGetStaticBool(SemanticModel semanticModel, ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax paren)
                expression = paren.Expression;

            if (semanticModel.GetConstantValue(expression) is { HasValue: true, Value: bool constant })
                return constant;

            if (expression is PrefixUnaryExpressionSyntax prefix &&
                prefix.IsKind(SyntaxKind.LogicalNotExpression) &&
                semanticModel.GetSymbolInfo(prefix).Symbol is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
            {
                return TryGetStaticBool(semanticModel, prefix.Operand) is bool operand ? !operand : null;
            }

            if (expression is BinaryExpressionSyntax binary &&
                (binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression)) &&
                semanticModel.GetSymbolInfo(binary).Symbol is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
            {
                bool? left = TryGetStaticBool(semanticModel, binary.Left);
                if (binary.IsKind(SyntaxKind.LogicalAndExpression))
                    return left == false || TryGetStaticBool(semanticModel, binary.Right) == false ? false : null;
                return left == true || TryGetStaticBool(semanticModel, binary.Right) == true ? true : null;
            }

            return null;
        }

        static bool IsShortCircuitedRightOperand(SemanticModel semanticModel, BinaryExpressionSyntax binary)
        {
            if (binary.IsKind(SyntaxKind.CoalesceExpression))
                return semanticModel.GetConstantValue(binary.Left) is { HasValue: true, Value: not null };

            if (!binary.IsKind(SyntaxKind.LogicalAndExpression) && !binary.IsKind(SyntaxKind.LogicalOrExpression))
                return false;

            if (semanticModel.GetSymbolInfo(binary).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
                return false;

            bool? leftConst = TryGetStaticBool(semanticModel, binary.Left);
            return binary.IsKind(SyntaxKind.LogicalAndExpression)
                ? leftConst == false
                : leftConst == true;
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
