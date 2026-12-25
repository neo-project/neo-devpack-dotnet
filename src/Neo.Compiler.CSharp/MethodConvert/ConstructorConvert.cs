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

    private void ProcessStaticFields(SemanticModel model)
    {
        const int MaxGenericTypeDepth = 8;
        HashSet<INamedTypeSymbol> initializedClasses = new(SymbolEqualityComparer.Default);
        HashSet<INamedTypeSymbol> initializingClasses = new(SymbolEqualityComparer.Default);
        HashSet<IFieldSymbol> fieldsReadDuringInitialization = new(SymbolEqualityComparer.Default);
        HashSet<IFieldSymbol> defaultInitializedFields = new(SymbolEqualityComparer.Default);
        List<Instruction> defaultInitializers = new();
        HashSet<ISymbol> reachableVisited = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> vtableVisited = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> readFieldVisited = new(SymbolEqualityComparer.Default);
        HashSet<IMethodSymbol> readFieldVirtualMethods = new(SymbolEqualityComparer.Default);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> readFieldScannedOverrides = new(VirtualOverridePairComparer.Instance);
        HashSet<IMethodSymbol> vtableVirtualMethods = new(SymbolEqualityComparer.Default);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> vtableScannedOverrides = new(VirtualOverridePairComparer.Instance);
        HashSet<IMethodSymbol> reachableVirtualMethods = new(SymbolEqualityComparer.Default);
        HashSet<(IMethodSymbol, INamedTypeSymbol)> reachableScannedOverrides = new(VirtualOverridePairComparer.Instance);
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
                            InvokeMethod(model, method);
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
                            InvokeMethod(alias);
                        }
                    }
                    if (method.IsAbstract)
                        Push((object?)null);
                    else
                        InvokeMethod(model, method);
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
                ScanMember(Symbol, reachableVisited, vtableVirtualMethods, vtableScannedOverrides, recordReadFields: false, registerVTables: true);
            }

            foreach (var exported in _context.ExportedMethods)
            {
                if (exported.Symbol.Name != "_initialize")
                    ScanMember(exported.Symbol, reachableVisited, reachableVirtualMethods, reachableScannedOverrides, recordReadFields: false);
            }

            if (_context.ExportedMethods.Any(e => _context.NeedInstanceConstructor(e.Symbol)))
            {
                ScanMember(
                    _context.TargetContract.InstanceConstructors.FirstOrDefault(c => c.Parameters.IsEmpty),
                    reachableVisited,
                    reachableVirtualMethods,
                    reachableScannedOverrides,
                    recordReadFields: false);
            }

            bool drainedAny;
            do
            {
                drainedAny = false;
                drainedAny |= DrainVirtualOverrides(readFieldVisited, readFieldVirtualMethods, readFieldScannedOverrides, recordReadFields: true, registerVTables: true);
                drainedAny |= DrainVirtualOverrides(reachableVisited, vtableVirtualMethods, vtableScannedOverrides, recordReadFields: false, registerVTables: true);
                drainedAny |= DrainVirtualOverrides(reachableVisited, reachableVirtualMethods, reachableScannedOverrides, recordReadFields: false, registerVTables: false);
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

        void InitializeClass(INamedTypeSymbol @class)
        {
            // Types from metadata (string, Math, ...) and open generic definitions have no concrete static slots.
            if (@class.DeclaringSyntaxReferences.IsEmpty || ContainsTypeParameters(@class) || GetGenericTypeDepth(@class) > MaxGenericTypeDepth) return;
            if (initializedClasses.Contains(@class)) return;

            if (@class.BaseType is { } baseType)
                InitializeClass(baseType);

            if (initializedClasses.Contains(@class) || !initializingClasses.Add(@class)) return;

            // Follow calls and property getters as well as direct field reads. A helper can
            // read a field in a class that has not been initialized yet.
            HashSet<ISymbol> classVisited = new(SymbolEqualityComparer.Default);
            HashSet<IMethodSymbol> classVirtualMethods = new(SymbolEqualityComparer.Default);
            HashSet<(IMethodSymbol, INamedTypeSymbol)> classScannedOverrides = new(VirtualOverridePairComparer.Instance);
            foreach (IFieldSymbol field in @class.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsConst || !field.IsStatic) continue;
                ScanFieldInitializer(field, classVisited, classVirtualMethods, classScannedOverrides);
            }
            DrainVirtualOverrides(classVisited, classVirtualMethods, classScannedOverrides, recordReadFields: true, registerVTables: true);

            initializingClasses.Remove(@class);
            if (initializedClasses.Add(@class))
            {
                initializedAny = true;
                foreach (IFieldSymbol field in @class.GetMembers().OfType<IFieldSymbol>())
                {
                    if (field.IsConst || !field.IsStatic) continue;
                    int start = _instructions.Count;
                    bool defaultOnly = false;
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
            HashSet<IMethodSymbol> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            bool recordReadFields = true,
            bool registerVTables = true,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap = null)
        {
            if (assembly is not ISourceAssemblySymbol sourceAssembly) return;
            SemanticModel semanticModel = sourceAssembly.Compilation.GetSemanticModel(syntax.SyntaxTree);
            Compilation compilation = sourceAssembly.Compilation;

            bool ShouldDescend(SyntaxNode n) =>
                n is not AttributeListSyntax &&
                (n is not LocalFunctionStatementSyntax || ReferenceEquals(n, syntax)) &&
                semanticModel.GetOperation(n) is not INameOfOperation;

            foreach (SyntaxNode node in syntax.DescendantNodesAndSelf(ShouldDescend))
            {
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
                            // read vs write context once.
                            if (node is SimpleNameSyntax &&
                                ((node.Parent is MemberAccessExpressionSyntax ma && ReferenceEquals(ma.Name, node)) ||
                                 (node.Parent is MemberBindingExpressionSyntax mb && ReferenceEquals(mb.Name, node))))
                                break;

                            property = SubstituteProperty(property, typeMap, compilation);
                            var (readsGetter, writesSetter) = ClassifyPropertyAccess(node);
                            ScanPropertyAccess(property, readsGetter, writesSetter, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                            break;
                        }
                    case IMethodSymbol method:
                        IMethodSymbol substitutedMethod = SubstituteMethod(method, typeMap, compilation)!;
                        // A base constructor runs on the same instance and needs no separate table.
                        if ((recordReadFields || registerVTables) && node is BaseObjectCreationExpressionSyntax)
                            RegisterCreatedTypeVTable(substitutedMethod.ContainingType);
                        ScanMethodAndOverrides(substitutedMethod, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                        break;
                }

                switch (node)
                {
                    case ExpressionSyntax expr:
                        {
                            if (semanticModel.GetConversion(expr).MethodSymbol is { } conversionMethod)
                                ScanMethodAndOverrides(SubstituteMethod(conversionMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);

                            if (expr is CastExpressionSyntax cast &&
                                semanticModel.GetTypeInfo(cast.Expression).Type is not null &&
                                semanticModel.GetTypeInfo(cast.Type).Type is { } targetType &&
                                semanticModel.ClassifyConversion(cast.Expression, targetType).MethodSymbol is { } castMethod)
                            {
                                ScanMethodAndOverrides(SubstituteMethod(castMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                            }
                            else if (expr is InitializerExpressionSyntax initializer &&
                                initializer.IsKind(SyntaxKind.CollectionInitializerExpression))
                            {
                                foreach (ExpressionSyntax element in initializer.Expressions)
                                {
                                    if (semanticModel.GetCollectionInitializerSymbolInfo(element).Symbol is IMethodSymbol addMethod)
                                        ScanMethodAndOverrides(SubstituteMethod(addMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                                }
                            }
                            else if (expr is AssignmentExpressionSyntax assignment &&
                                assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                            {
                                ScanDeconstructionInfo(semanticModel.GetDeconstructionInfo(assignment));
                            }
                            break;
                        }
                    case CommonForEachStatementSyntax forEachSyntax:
                        {
                            ForEachStatementInfo forEachInfo = semanticModel.GetForEachStatementInfo(forEachSyntax);
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.GetEnumeratorMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.MoveNextMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                            if (forEachInfo.CurrentProperty is { } currentProperty)
                                ScanPropertyAccess(SubstituteProperty(currentProperty, typeMap, compilation), readsGetter: true, writesSetter: false, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.DisposeMethod, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                            ScanDisposeMethod(SubstituteType(forEachInfo.GetEnumeratorMethod?.ReturnType, typeMap, compilation));
                            ScanMethodAndOverrides(SubstituteMethod(forEachInfo.ElementConversion.MethodSymbol, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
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
            }

            void ScanDeconstructionInfo(DeconstructionInfo info)
            {
                ScanMethodAndOverrides(SubstituteMethod(info.Method, typeMap, compilation), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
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
                    ScanMethodAndOverrides(ifaceDispose, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                    return;
                }
                IMethodSymbol? dispose = ifaceDispose is not null && namedType.FindImplementationForInterfaceMember(ifaceDispose) is IMethodSymbol impl
                    ? impl
                    : namedType.GetAllMembers().OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Name == nameof(IDisposable.Dispose) && m.Parameters.IsEmpty);
                ScanMethodAndOverrides(dispose, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
            }
        }

        void ScanPropertyAccess(
            IPropertySymbol property,
            bool readsGetter,
            bool writesSetter,
            HashSet<ISymbol> visitedMembers,
            HashSet<IMethodSymbol> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            bool recordReadFields,
            bool registerVTables)
        {
            if (property.IsStatic && readsGetter && recordReadFields && !ContainsTypeParameters(property.ContainingType))
            {
                foreach (IFieldSymbol backingField in property.ContainingType.GetMembers().OfType<IFieldSymbol>())
                    if (SymbolEqualityComparer.Default.Equals(backingField.AssociatedSymbol, property))
                        fieldsReadDuringInitialization.Add(backingField);
            }
            InitializeClass(property.ContainingType);
            if (readsGetter)
                ScanMethodAndOverrides(property.GetMethod, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
            if (writesSetter)
                ScanMethodAndOverrides(property.SetMethod, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
        }

        void ScanFieldInitializer(
            IFieldSymbol field,
            HashSet<ISymbol> visitedMembers,
            HashSet<IMethodSymbol> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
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
                ScanDependencies(initializer.Value, field.ContainingAssembly, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables, BuildTypeParameterMap(field.ContainingType));
        }

        void ScanMethodAndOverrides(
            IMethodSymbol? method,
            HashSet<ISymbol> visitedMembers,
            HashSet<IMethodSymbol> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            bool recordReadFields,
            bool registerVTables = false)
        {
            if (method is null) return;
            method = method.ReducedFrom ?? method;
            if (GetGenericDepth(method) > MaxGenericTypeDepth) return;
            InitializeClass(method.ContainingType);
            ScanMember(method, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
            if (!IsVirtualOrInterfaceDispatch(method))
                return;

            bool isNewVirtual = virtualMethods.Add(method);
            if (recordReadFields)
                readFieldVirtualMethods.Add(method);
            else if (registerVTables)
                vtableVirtualMethods.Add(method);
            else
                reachableVirtualMethods.Add(method);

            if (!isNewVirtual)
                return;

            foreach (var (_, vtableType) in _context.VTables.ToArray())
            {
                if (vtableType is not INamedTypeSymbol namedType)
                    continue;
                if (!scannedOverrides.Add((method, namedType)))
                    continue;
                ScanOverridesForType(method, namedType, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
            }
        }

        bool DrainVirtualOverrides(
            HashSet<ISymbol> visitedMembers,
            HashSet<IMethodSymbol> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            bool recordReadFields,
            bool registerVTables)
        {
            bool drained = false;
            bool scannedPass;
            do
            {
                scannedPass = false;
                if (virtualMethods.Count == 0)
                    break;
                IMethodSymbol[] methodsSnapshot = virtualMethods.ToArray();
                var vtablesSnapshot = _context.VTables.ToArray();
                foreach (IMethodSymbol virtualMethod in methodsSnapshot)
                {
                    foreach (var (_, vtableType) in vtablesSnapshot)
                    {
                        if (vtableType is not INamedTypeSymbol namedType)
                            continue;
                        if (!scannedOverrides.Add((virtualMethod, namedType)))
                            continue;
                        scannedPass = true;
                        drained = true;
                        ScanOverridesForType(virtualMethod, namedType, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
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
            HashSet<IMethodSymbol> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            bool recordReadFields,
            bool registerVTables)
        {
            if (method.ContainingType.TypeKind == TypeKind.Interface)
            {
                if (namedType.FindImplementationForInterfaceMember(method) is IMethodSymbol impl)
                {
                    InitializeClass(impl.ContainingType);
                    ScanMember(impl, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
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
                    }
                    InitializeClass(target.ContainingType);
                    ScanMember(target, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                }
            }
        }

        void ScanMember(
            IMethodSymbol? method,
            HashSet<ISymbol> visitedMembers,
            HashSet<IMethodSymbol> virtualMethods,
            HashSet<(IMethodSymbol, INamedTypeSymbol)> scannedOverrides,
            bool recordReadFields = true,
            bool registerVTables = false)
        {
            if (method is null) return;
            method = method.ReducedFrom ?? method;
            if (GetGenericDepth(method) > MaxGenericTypeDepth) return;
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
                // ConvertModifier creates an instance without an object creation expression.
                if (wantVTables)
                    RegisterCreatedTypeVTable(attribute.AttributeClass);
                ScanMember(attribute.AttributeConstructor, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
                foreach (IMethodSymbol modMethod in attribute.AttributeClass.GetAllMembers().OfType<IMethodSymbol>())
                {
                    if (modMethod.Parameters.Length == 0 && modMethod.Name is "Enter" or "Exit")
                        ScanMethodAndOverrides(modMethod, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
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
                        ScanDependencies(baseList, method.ContainingAssembly, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables, typeMap);
                    }
                }
                else
                {
                    hasExplicitInitializer |= declaration is ConstructorDeclarationSyntax { Initializer: not null };
                    ScanDependencies(declaration, method.ContainingAssembly, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables, typeMap);
                }
            }

            if (!isConstructor || method.ContainingType.DeclaringSyntaxReferences.IsEmpty || ContainsTypeParameters(method.ContainingType))
                return;

            // Object creation emits instance field and auto-property initializers outside the
            // constructor body. They can also read a static field before it is initialized.
            foreach (IFieldSymbol field in method.ContainingType.GetAllMembers().OfType<IFieldSymbol>())
                if (!field.IsStatic)
                    ScanFieldInitializer(field, visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);

            if (!hasExplicitInitializer && !method.ContainingType.IsValueType)
                ScanMember(method.ContainingType.BaseType?.InstanceConstructors.FirstOrDefault(p => p.Parameters.IsEmpty), visitedMembers, virtualMethods, scannedOverrides, recordReadFields, registerVTables);
        }

        static bool IsVirtualOrInterfaceDispatch(IMethodSymbol method) =>
            method.IsVirtualMethod() || method.ContainingType.TypeKind == TypeKind.Interface;

        static bool IsOrInheritsFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
        {
            for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, baseType) ||
                    SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType.OriginalDefinition))
                    return true;
            }
            return false;
        }

        static bool ContainsTypeParameters(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => ContainsTypeParameters(array.ElementType),
            INamedTypeSymbol { IsGenericType: true } named =>
                (named.ContainingType is { } containing && ContainsTypeParameters(containing)) ||
                named.TypeArguments.Any(ContainsTypeParameters),
            _ => false
        };

        static int GetGenericTypeDepth(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => 1 + GetGenericTypeDepth(array.ElementType),
            INamedTypeSymbol named =>
                Math.Max(
                    named.ContainingType is { } containing ? GetGenericTypeDepth(containing) : 0,
                    named.IsGenericType && named.TypeArguments.Length > 0
                        ? 1 + named.TypeArguments.Max(GetGenericTypeDepth)
                        : 0),
            _ => 0
        };

        static int GetGenericDepth(IMethodSymbol method)
        {
            int depth = GetGenericTypeDepth(method.ContainingType);
            if (method.IsGenericMethod && method.TypeArguments.Length > 0)
                depth = Math.Max(depth, 1 + method.TypeArguments.Max(GetGenericTypeDepth));
            return depth;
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

        static ITypeSymbol? SubstituteType(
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
                    SubstituteType(arrayType.ElementType, typeMap, compilation) is { } substitutedElement &&
                    !SymbolEqualityComparer.Default.Equals(substitutedElement, arrayType.ElementType)
                        ? compilation.CreateArrayTypeSymbol(substitutedElement, arrayType.Rank)
                        : arrayType,
                INamedTypeSymbol namedType => SubstituteNamedType(namedType, typeMap, compilation),
                _ => type
            };
        }

        static INamedTypeSymbol SubstituteNamedType(
            INamedTypeSymbol namedType,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (typeMap is null || typeMap.Count == 0 || namedType.IsUnboundGenericType)
                return namedType;

            INamedTypeSymbol? template = null;
            if (namedType.ContainingType is { } containingType)
            {
                INamedTypeSymbol substitutedContaining = SubstituteNamedType(containingType, typeMap, compilation);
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
                    ITypeSymbol substituted = SubstituteType(arg, typeMap, compilation)!;
                    substitutedArgs[i] = substituted;
                    if (!SymbolEqualityComparer.Default.Equals(substituted, arg))
                        changed = true;
                }
                if (changed)
                    return (template ?? namedType.OriginalDefinition).Construct(substitutedArgs);
            }

            return template ?? namedType;
        }

        static IFieldSymbol SubstituteField(
            IFieldSymbol field,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (typeMap is null || typeMap.Count == 0)
                return field;

            INamedTypeSymbol containingType = SubstituteNamedType(field.ContainingType, typeMap, compilation);
            if (SymbolEqualityComparer.Default.Equals(containingType, field.ContainingType))
                return field;

            return containingType.GetMembers(field.Name)
                .OfType<IFieldSymbol>()
                .FirstOrDefault(f => SymbolEqualityComparer.Default.Equals(f.OriginalDefinition, field.OriginalDefinition))
                ?? field;
        }

        static IPropertySymbol SubstituteProperty(
            IPropertySymbol property,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeMap,
            Compilation compilation)
        {
            if (typeMap is null || typeMap.Count == 0)
                return property;

            INamedTypeSymbol containingType = SubstituteNamedType(property.ContainingType, typeMap, compilation);
            if (SymbolEqualityComparer.Default.Equals(containingType, property.ContainingType))
                return property;

            return containingType.GetMembers(property.Name)
                .OfType<IPropertySymbol>()
                .FirstOrDefault(p => SymbolEqualityComparer.Default.Equals(p.OriginalDefinition, property.OriginalDefinition))
                ?? property;
        }

        static IMethodSymbol? SubstituteMethod(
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
                INamedTypeSymbol containingType = SubstituteNamedType(method.ContainingType, typeMap, compilation);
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
                    ITypeSymbol substituted = SubstituteType(arg, typeMap, compilation)!;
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
