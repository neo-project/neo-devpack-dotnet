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

    private void ProcessStaticFields(SemanticModel model)
    {
        HashSet<INamedTypeSymbol> initializedClasses = new(SymbolEqualityComparer.Default);
        HashSet<INamedTypeSymbol> initializingClasses = new(SymbolEqualityComparer.Default);
        HashSet<IFieldSymbol> fieldsReadDuringInitialization = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> reachableVisited = new(SymbolEqualityComparer.Default);
        HashSet<ISymbol> vtableVisited = new(SymbolEqualityComparer.Default);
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

            foreach (INamedTypeSymbol @class in _context.StaticFieldSymbols
                .Select(p => p.ContainingType)
                .Append(_context.TargetContract)
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                .ToArray())
            {
                InitializeClass(@class);
            }

            if (Symbol.MethodKind == MethodKind.StaticConstructor)
            {
                ScanMember(Symbol, reachableVisited, recordReadFields: false, registerVTables: true);
            }

            foreach (var exported in _context.ExportedMethods)
            {
                if (exported.Symbol.Name != "_initialize")
                    ScanMember(exported.Symbol, reachableVisited, recordReadFields: false);
            }

            if (_context.ExportedMethods.Any(e => _context.NeedInstanceConstructor(e.Symbol)))
            {
                ScanMember(
                    _context.TargetContract.InstanceConstructors.FirstOrDefault(c => c.Parameters.IsEmpty),
                    reachableVisited,
                    recordReadFields: false);
            }
        }
        while (initializedAny);

        // INITSSLOT fills every slot with Null. Fields reached by an initializer
        // need their C# defaults before that initializer can read them.
        int defaultsStart = _instructions.Count;
        foreach (IFieldSymbol field in _context.StaticFieldSymbols.Where(fieldsReadDuringInitialization.Contains).ToArray())
        {
            if (!field.Type.IsStructArray() && field.Type.TypeKind != TypeKind.Enum
                && field.Type.GetStackItemType() != VM.Types.StackItemType.Integer
                && field.Type.GetStackItemType() != VM.Types.StackItemType.Boolean)
                continue;

            PushDefault(field.Type);
            AccessSlot(OpCode.STSFLD, _context.AddStaticField(field));
        }
        if (defaultsStart < _instructions.Count)
        {
            var defaults = _instructions[defaultsStart..];
            _instructions.RemoveRange(defaultsStart, defaults.Count);
            _instructions.InsertRange(0, defaults);
        }

        void InitializeClass(INamedTypeSymbol @class)
        {
            // Types from metadata (string, Math, ...) have no static slots in a contract.
            if (@class.DeclaringSyntaxReferences.IsEmpty) return;
            if (initializedClasses.Contains(@class)) return;

            if (@class.BaseType is { } baseType)
                InitializeClass(baseType);

            if (initializedClasses.Contains(@class) || !initializingClasses.Add(@class)) return;

            // Follow calls and property getters as well as direct field reads. A helper can
            // read a field in a class that has not been initialized yet.
            foreach (IFieldSymbol field in @class.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsConst || !field.IsStatic) continue;
                ScanFieldInitializer(field, new HashSet<ISymbol>(SymbolEqualityComparer.Default));
            }

            initializingClasses.Remove(@class);
            if (initializedClasses.Add(@class))
            {
                initializedAny = true;
                foreach (IFieldSymbol field in @class.GetMembers().OfType<IFieldSymbol>())
                {
                    if (field.IsConst || !field.IsStatic) continue;
                    ProcessFieldInitializer(model, field, null, () =>
                    {
                        byte index = _context.AddStaticField(field);
                        AccessSlot(OpCode.STSFLD, index);
                    });
                }
            }
        }

        void ScanDependencies(SyntaxNode syntax, IAssemblySymbol assembly, HashSet<ISymbol> visitedMembers, bool recordReadFields = true, bool registerVTables = true)
        {
            if (assembly is not ISourceAssemblySymbol sourceAssembly) return;
            SemanticModel semanticModel = sourceAssembly.Compilation.GetSemanticModel(syntax.SyntaxTree);
            foreach (SyntaxNode node in syntax.DescendantNodesAndSelf())
            {
                switch (semanticModel.GetSymbolInfo(node).Symbol)
                {
                    case IFieldSymbol { IsStatic: true, IsConst: false } field:
                        if (recordReadFields)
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

                            var (readsGetter, writesSetter) = ClassifyPropertyAccess(node);
                            if (property.IsStatic && readsGetter && recordReadFields)
                            {
                                foreach (IFieldSymbol backingField in property.ContainingType.GetMembers().OfType<IFieldSymbol>())
                                    if (SymbolEqualityComparer.Default.Equals(backingField.AssociatedSymbol, property))
                                        fieldsReadDuringInitialization.Add(backingField);
                            }
                            InitializeClass(property.ContainingType);
                            if (readsGetter)
                                ScanMethodAndOverrides(property.GetMethod, visitedMembers, recordReadFields, registerVTables);
                            if (writesSetter)
                                ScanMethodAndOverrides(property.SetMethod, visitedMembers, recordReadFields, registerVTables);
                            break;
                        }
                    case IMethodSymbol method:
                        ScanMethodAndOverrides(method, visitedMembers, recordReadFields, registerVTables);
                        break;
                }
            }
        }

        void ScanFieldInitializer(IFieldSymbol field, HashSet<ISymbol> visitedMembers, bool recordReadFields = true, bool registerVTables = true)
        {
            if (!visitedMembers.Add(field)) return;
            SyntaxNode? declaration = (field.AssociatedSymbol ?? field).DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            EqualsValueClauseSyntax? initializer = declaration switch
            {
                VariableDeclaratorSyntax variable => variable.Initializer,
                PropertyDeclarationSyntax property => property.Initializer,
                _ => null
            };
            if (initializer is not null)
                ScanDependencies(initializer.Value, field.ContainingAssembly, visitedMembers, recordReadFields, registerVTables);
        }

        void ScanMethodAndOverrides(IMethodSymbol? method, HashSet<ISymbol> visitedMembers, bool recordReadFields, bool registerVTables = false)
        {
            if (method is null) return;
            InitializeClass(method.ContainingType);
            ScanMember(method, visitedMembers, recordReadFields, registerVTables);
            if (method.IsVirtualMethod())
            {
                foreach (var (_, vtableType) in _context.VTables.ToArray())
                {
                    if (vtableType is not INamedTypeSymbol namedType)
                        continue;
                    if (!SymbolEqualityComparer.Default.Equals(namedType, method.ContainingType)
                        && !Helper.InheritsFrom(namedType, method.ContainingType))
                        continue;
                    foreach (IMethodSymbol candidate in namedType.GetMembers().OfType<IMethodSymbol>())
                    {
                        if (OverridesOrEqualsMethod(candidate, method))
                        {
                            InitializeClass(candidate.ContainingType);
                            ScanMember(candidate, visitedMembers, recordReadFields, registerVTables);
                        }
                    }
                }
            }
        }

        void ScanMember(IMethodSymbol? method, HashSet<ISymbol> visitedMembers, bool recordReadFields = true, bool registerVTables = false)
        {
            if (method is null) return;
            bool wantVTables = recordReadFields || registerVTables;
            bool firstVisit = visitedMembers.Add(method);
            bool firstVTable = wantVTables && vtableVisited.Add(method);
            if (!firstVisit && !firstVTable) return;

            foreach (AttributeData attribute in method.GetAttributesWithInherited())
            {
                if (attribute.AttributeClass?.IsSubclassOf("ModifierAttribute") != true)
                    continue;
                InitializeClass(attribute.AttributeClass);
                ScanMember(attribute.AttributeConstructor, visitedMembers, recordReadFields, registerVTables);
                foreach (IMethodSymbol modMethod in attribute.AttributeClass.GetAllMembers().OfType<IMethodSymbol>())
                {
                    if (modMethod.Parameters.Length == 0 && modMethod.Name is "Enter" or "Exit")
                        ScanMethodAndOverrides(modMethod, visitedMembers, recordReadFields, registerVTables);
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
                        ScanDependencies(baseList, method.ContainingAssembly, visitedMembers, recordReadFields, registerVTables);
                    }
                }
                else
                {
                    hasExplicitInitializer |= declaration is ConstructorDeclarationSyntax { Initializer: not null };
                    ScanDependencies(declaration, method.ContainingAssembly, visitedMembers, recordReadFields, registerVTables);
                }
            }

            if (!isConstructor || method.ContainingType.DeclaringSyntaxReferences.IsEmpty) return;

            if ((recordReadFields || registerVTables) &&
                !method.ContainingType.IsRecord &&
                method.ContainingType.GetAllMembers().Where(p => !p.IsStatic).OfType<IMethodSymbol>().Any(p => p.IsVirtualMethod()))
            {
                int vtableCountBefore = _context.VTables.Count();
                _context.AddVTable(method.ContainingType);
                if (_context.VTables.Count() != vtableCountBefore)
                    initializedAny = true;
            }

            // Object creation emits instance field and auto-property initializers outside the
            // constructor body. They can also read a static field before it is initialized.
            foreach (IFieldSymbol field in method.ContainingType.GetAllMembers().OfType<IFieldSymbol>())
                if (!field.IsStatic)
                    ScanFieldInitializer(field, visitedMembers, recordReadFields, registerVTables);

            if (!hasExplicitInitializer && !method.ContainingType.IsValueType)
                ScanMember(method.ContainingType.BaseType?.InstanceConstructors.FirstOrDefault(p => p.Parameters.IsEmpty), visitedMembers, recordReadFields, registerVTables);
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
                return assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    ? (false, true)
                    : (true, true);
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
