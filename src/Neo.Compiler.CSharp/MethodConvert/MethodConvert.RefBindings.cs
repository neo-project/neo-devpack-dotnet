// Copyright (C) 2015-2027 The Neo Project.
//
// MethodConvert.RefBindings.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    // Ref locals and ref/out arguments can alias many different storage locations. We keep a lookup
    // table that maps the Roslyn symbol to the instructions required to load/store that location so
    // every use site just asks for the binding instead of re-emitting the discovery logic.
    private readonly Dictionary<ISymbol, RefBinding> _refLocalBindings = new(SymbolEqualityComparer.Default);

    private void SetRefBinding(ILocalSymbol symbol, RefBinding binding)
    {
        _refLocalBindings[symbol] = binding;
        if (!SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, symbol))
            _refLocalBindings[symbol.OriginalDefinition] = binding;
    }

    private void RemoveRefBinding(ILocalSymbol symbol)
    {
        if (_refLocalBindings.TryGetValue(symbol, out RefBinding binding))
        {
            ReleaseRefBinding(binding);
            _refLocalBindings.Remove(symbol);
        }

        if (!SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, symbol))
            _refLocalBindings.Remove(symbol.OriginalDefinition);
    }

    private bool TryGetRefBinding(ISymbol symbol, out RefBinding binding)
    {
        if (_refLocalBindings.TryGetValue(symbol, out binding))
            return true;
        if (!SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, symbol))
            return _refLocalBindings.TryGetValue(symbol.OriginalDefinition, out binding);
        return false;
    }

    private bool HasRefBinding(ISymbol symbol)
        => _refLocalBindings.ContainsKey(symbol) ||
           (!SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, symbol) &&
            _refLocalBindings.ContainsKey(symbol.OriginalDefinition));

    private readonly struct RefBinding
    {
        private RefBinding(RefBindingKind kind, ILocalSymbol? localSymbol = null, byte localSlot = 0,
            byte arraySlot = 0, byte indexSlot = 0, byte instanceSlot = 0, int fieldIndex = -1,
            IFieldSymbol? staticFieldSymbol = null, byte staticFieldIndex = 0,
            IParameterSymbol? parameter = null, int[]? fieldPath = null)
        {
            Kind = kind;
            LocalSymbol = localSymbol;
            LocalSlot = localSlot;
            ArraySlot = arraySlot;
            IndexSlot = indexSlot;
            InstanceSlot = instanceSlot;
            FieldIndex = fieldIndex;
            StaticFieldSymbol = staticFieldSymbol;
            StaticFieldIndex = staticFieldIndex;
            ParameterSymbol = parameter;
            FieldPath = fieldPath is { Length: > 0 } ? fieldPath : null;
        }

        public RefBindingKind Kind { get; }
        public ILocalSymbol? LocalSymbol { get; }
        public byte LocalSlot { get; }
        public byte ArraySlot { get; }
        public byte IndexSlot { get; }
        public byte InstanceSlot { get; }
        public int FieldIndex { get; }
        public IFieldSymbol? StaticFieldSymbol { get; }
        public byte StaticFieldIndex { get; }
        public IParameterSymbol? ParameterSymbol { get; }
        public int[]? FieldPath { get; }

        public static RefBinding Local(ILocalSymbol local, byte slot, int[]? fieldPath = null)
            => new RefBinding(RefBindingKind.LocalSlot, localSymbol: local, localSlot: slot, fieldPath: fieldPath);

        public static RefBinding FromParameter(IParameterSymbol parameter, int[]? fieldPath = null)
            => new RefBinding(RefBindingKind.Parameter, parameter: parameter, fieldPath: fieldPath);

        public static RefBinding StaticField(IFieldSymbol? field, byte fieldIndex, int[]? fieldPath = null)
            => new RefBinding(RefBindingKind.StaticField, staticFieldSymbol: field, staticFieldIndex: fieldIndex, fieldPath: fieldPath);

        public static RefBinding InstanceField(byte instanceSlot, int fieldIndex, int[]? fieldPath = null)
            => new RefBinding(RefBindingKind.InstanceField, instanceSlot: instanceSlot, fieldIndex: fieldIndex, fieldPath: fieldPath);

        public static RefBinding ArrayElement(byte arraySlot, byte indexSlot, int[]? fieldPath = null)
            => new RefBinding(RefBindingKind.ArrayElement, arraySlot: arraySlot, indexSlot: indexSlot, fieldPath: fieldPath);

        public RefBinding WithAppendedFieldPath(int[] extraOffsets)
        {
            if (extraOffsets.Length == 0)
                return this;

            int[] combined = CombineFieldPaths(FieldPath, extraOffsets);
            return new RefBinding(Kind, LocalSymbol, LocalSlot, ArraySlot, IndexSlot, InstanceSlot,
                FieldIndex, StaticFieldSymbol, StaticFieldIndex, ParameterSymbol, combined);
        }
    }

    private static int[] CombineFieldPaths(int[]? first, int[] second)
    {
        if (first is null || first.Length == 0)
            return second;
        if (second.Length == 0)
            return first;

        int[] combined = new int[first.Length + second.Length];
        Array.Copy(first, 0, combined, 0, first.Length);
        Array.Copy(second, 0, combined, first.Length, second.Length);
        return combined;
    }

    private enum RefBindingKind
    {
        LocalSlot,
        Parameter,
        StaticField,
        InstanceField,
        ArrayElement
    }

    private Instruction LoadLocalSlotRoot(ILocalSymbol local, byte fallbackSlot)
    {
        if (_byRefCapturedSymbols.Contains(local) && !_lambdaCapturedSymbols.Contains(local) &&
            _localVariables.TryGetValue(local, out byte frameSlot))
            return AccessSlot(OpCode.LDLOC, frameSlot);

        if (_context.TryGetCapturedStaticField(local, out byte staticFieldIndex))
            return AccessSlot(OpCode.LDSFLD, staticFieldIndex);

        return AccessSlot(OpCode.LDLOC, fallbackSlot);
    }

    private Instruction StoreLocalSlotRoot(ILocalSymbol local, byte fallbackSlot)
    {
        if (_byRefCapturedSymbols.Contains(local) && !_lambdaCapturedSymbols.Contains(local) &&
            _localVariables.TryGetValue(local, out byte frameSlot))
            return AccessSlot(OpCode.STLOC, frameSlot);

        if (_context.TryGetCapturedStaticField(local, out byte staticFieldIndex))
            return AccessSlot(OpCode.STSFLD, staticFieldIndex);

        return AccessSlot(OpCode.STLOC, fallbackSlot);
    }

    private Instruction LoadRefBindingRoot(RefBinding binding)
    {
        return binding.Kind switch
        {
            RefBindingKind.LocalSlot => LoadLocalSlotRoot(binding.LocalSymbol!, binding.LocalSlot),
            RefBindingKind.Parameter => LdArgSlot(binding.ParameterSymbol!),
            RefBindingKind.StaticField when binding.StaticFieldSymbol is { } field => LoadStaticField(field),
            RefBindingKind.StaticField => AccessSlot(OpCode.LDSFLD, binding.StaticFieldIndex),
            RefBindingKind.InstanceField => LoadInstanceFieldBinding(binding),
            RefBindingKind.ArrayElement => LoadArrayElementBinding(binding),
            _ => throw new CompilationException(Symbol, DiagnosticId.SyntaxNotSupported, $"Unsupported ref binding kind '{binding.Kind}'.")
        };
    }

    private Instruction LoadRefBinding(RefBinding binding)
    {
        Instruction instruction = LoadRefBindingRoot(binding);
        if (binding.FieldPath is { Length: > 0 } path)
        {
            foreach (int offset in path)
            {
                Push(offset);
                instruction = AddInstruction(OpCode.PICKITEM);
            }
        }
        return instruction;
    }

    private Instruction StoreRefBinding(RefBinding binding)
    {
        if (binding.FieldPath is { Length: > 0 } path)
        {
            LoadRefBindingRoot(binding);
            for (int i = 0; i < path.Length - 1; i++)
            {
                Push(path[i]);
                AddInstruction(OpCode.PICKITEM);
            }
            Push(path[^1]);
            AddInstruction(OpCode.ROT);
            return AddInstruction(OpCode.SETITEM);
        }

        return binding.Kind switch
        {
            RefBindingKind.LocalSlot => StoreLocalSlotRoot(binding.LocalSymbol!, binding.LocalSlot),
            RefBindingKind.Parameter => StArgSlot(binding.ParameterSymbol!),
            RefBindingKind.StaticField when binding.StaticFieldSymbol is { } field => StoreStaticField(field),
            RefBindingKind.StaticField => AccessSlot(OpCode.STSFLD, binding.StaticFieldIndex),
            RefBindingKind.InstanceField => StoreInstanceFieldBinding(binding),
            RefBindingKind.ArrayElement => StoreArrayElementBinding(binding),
            _ => throw new CompilationException(Symbol, DiagnosticId.SyntaxNotSupported, $"Unsupported ref binding kind '{binding.Kind}'.")
        };
    }

    private Instruction LoadInstanceFieldBinding(RefBinding binding)
    {
        AccessSlot(OpCode.LDLOC, binding.InstanceSlot);
        Push(binding.FieldIndex);
        return AddInstruction(OpCode.PICKITEM);
    }

    private Instruction StoreInstanceFieldBinding(RefBinding binding)
    {
        AccessSlot(OpCode.LDLOC, binding.InstanceSlot);
        Push(binding.FieldIndex);
        AddInstruction(OpCode.ROT);
        return AddInstruction(OpCode.SETITEM);
    }

    private Instruction LoadArrayElementBinding(RefBinding binding)
    {
        AccessSlot(OpCode.LDLOC, binding.ArraySlot);
        AccessSlot(OpCode.LDLOC, binding.IndexSlot);
        return AddInstruction(OpCode.PICKITEM);
    }

    private Instruction StoreArrayElementBinding(RefBinding binding)
    {
        AccessSlot(OpCode.LDLOC, binding.ArraySlot);
        AccessSlot(OpCode.LDLOC, binding.IndexSlot);
        AddInstruction(OpCode.ROT);
        return AddInstruction(OpCode.SETITEM);
    }

    private void ReleaseRefBinding(RefBinding binding)
    {
        switch (binding.Kind)
        {
            case RefBindingKind.ArrayElement:
                RemoveAnonymousVariable(binding.ArraySlot);
                RemoveAnonymousVariable(binding.IndexSlot);
                break;
            case RefBindingKind.InstanceField:
                RemoveAnonymousVariable(binding.InstanceSlot);
                break;
        }
    }

    private static bool IsRefBindingScope(SyntaxNode node) =>
        node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or
            LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax;

    private static void ValidateRefReassignment(AssignmentExpressionSyntax expression)
    {
        // Bindings describe storage at compile time. A branch or a back edge cannot
        // select a different binding at runtime, so reject it instead of miscompiling.
        const string message = "Ref reassignment is only supported in straight-line statements without branches, loops, exception handlers, or jumps.";
        SyntaxNode? scope = expression.Parent;
        while (scope is ParenthesizedExpressionSyntax or EqualsValueClauseSyntax or
            VariableDeclaratorSyntax or VariableDeclarationSyntax)
            scope = scope.Parent;
        if (scope is not (ExpressionStatementSyntax or LocalDeclarationStatementSyntax))
            throw CompilationException.UnsupportedSyntax(expression, message);
        scope = scope.Parent;
        while (scope is not null && !IsRefBindingScope(scope))
        {
            if (scope is not (BlockSyntax or CheckedStatementSyntax))
                throw CompilationException.UnsupportedSyntax(expression, message);
            scope = scope.Parent;
        }

        if (scope is null || scope.DescendantNodes(node => ReferenceEquals(node, scope) || !IsRefBindingScope(node))
            .Any(node => node is GotoStatementSyntax or LabeledStatementSyntax))
            throw CompilationException.UnsupportedSyntax(expression, message);
    }

    private void BindRefLocal(SemanticModel model, ILocalSymbol symbol, RefExpressionSyntax refExpression)
    {
        RefBinding binding = CreateRefBinding(model, refExpression.Expression);
        if (HasRefBinding(symbol))
            RemoveRefBinding(symbol);
        // Ref assignments (`ref alias = ref source`) simply attach a new binding to the local;
        // subsequent loads/stores will reuse whatever storage CreateRefBinding resolved here.
        SetRefBinding(symbol, binding);
    }

    private RefBinding CreateRefBinding(SemanticModel model, ExpressionSyntax expression)
    {
        UnwrapValueTypeFieldPath(model, expression, out ExpressionSyntax rootExpression, out int[] structFieldOffsets);

        RefBinding rootBinding = rootExpression switch
        {
            IdentifierNameSyntax identifier => CreateIdentifierRefBinding(model, identifier),
            MemberAccessExpressionSyntax memberAccess => CreateMemberAccessRefBinding(model, memberAccess),
            ElementAccessExpressionSyntax elementAccess => CreateElementAccessRefBinding(model, elementAccess),
            RefExpressionSyntax nestedRef => CreateRefBinding(model, nestedRef.Expression),
            ThisExpressionSyntax or BaseExpressionSyntax when structFieldOffsets.Length > 0 =>
                CreateThisFieldRefBinding(structFieldOffsets),
            _ => throw CompilationException.UnsupportedSyntax(expression,
                $"Unsupported ref expression node '{expression.GetType().Name}'. Only locals, parameters, fields, and array elements are supported.")
        };

        return rootExpression is ThisExpressionSyntax or BaseExpressionSyntax
            ? rootBinding
            : rootBinding.WithAppendedFieldPath(structFieldOffsets);
    }

    private RefBinding CreateThisFieldRefBinding(int[] structFieldOffsets)
    {
        byte instanceSlot = AddAnonymousVariable();
        AddInstruction(OpCode.LDARG0);
        AccessSlot(OpCode.STLOC, instanceSlot);
        int[]? rest = structFieldOffsets.Length > 1 ? structFieldOffsets[1..] : null;
        return RefBinding.InstanceField(instanceSlot, structFieldOffsets[0], rest);
    }

    private RefBinding CreateIdentifierRefBinding(SemanticModel model, IdentifierNameSyntax identifier)
    {
        ISymbol? symbol = model.GetSymbolInfo(identifier).Symbol;
        if (symbol is null)
            throw CompilationException.UnsupportedSyntax(identifier, $"Unable to resolve identifier '{identifier.Identifier.ValueText}' in ref expression.");

        return symbol switch
        {
            ILocalSymbol local => CreateLocalRefBinding(local),
            IParameterSymbol parameter => RefBinding.FromParameter(parameter),
            IFieldSymbol field => CreateFieldRefBinding(model, field, instanceExpression: null),
            _ => throw CompilationException.UnsupportedSyntax(identifier,
                $"Identifier '{identifier.Identifier.ValueText}' of type '{symbol.GetType().Name}' cannot be used in a ref expression.")
        };
    }

    private RefBinding CreateLocalRefBinding(ILocalSymbol local)
    {
        if (TryGetRefBinding(local, out RefBinding existing))
            return CloneRefBinding(existing);

        if (_localVariables.TryGetValue(local, out byte slot))
            return RefBinding.Local(local, slot);

        if (_context.TryGetCapturedStaticField(local, out _))
            return RefBinding.Local(local, 0);

        throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Local '{local.Name}' is not available in the current scope.");
    }

    private RefBinding CreateMemberAccessRefBinding(SemanticModel model, MemberAccessExpressionSyntax memberAccess)
    {
        ISymbol? symbol = model.GetSymbolInfo(memberAccess).Symbol;
        if (symbol is IFieldSymbol field)
            return CreateFieldRefBinding(model, field, memberAccess.Expression);

        throw CompilationException.UnsupportedSyntax(memberAccess,
            $"Member access '{memberAccess}' with symbol type '{symbol?.GetType().Name}' cannot be used in a ref expression. Only fields are allowed.");
    }

    private RefBinding CreateFieldRefBinding(SemanticModel model, IFieldSymbol field, ExpressionSyntax? instanceExpression)
    {
        if (field.IsStatic)
        {
            field = ResolveFieldSymbol(field, model.Compilation);
            byte index = _context.AddStaticField(field);
            return RefBinding.StaticField(field, index);
        }

        // Instance fields require the receiver to stay live for the lifetime of the ref binding.
        // We materialize the instance once, stash it in a temp slot, and record both the slot and
        // field offset so loads/stores can reproduce the same PICKITEM/SETITEM sequence later.
        byte instanceSlot = AddAnonymousVariable();
        if (instanceExpression is null)
        {
            AddInstruction(OpCode.LDARG0);
        }
        else
        {
            ConvertExpression(model, instanceExpression);
        }

        AccessSlot(OpCode.STLOC, instanceSlot);
        int fieldIndex = GetInstanceFieldIndex(field);
        return RefBinding.InstanceField(instanceSlot, fieldIndex);
    }

    private RefBinding CreateElementAccessRefBinding(SemanticModel model, ElementAccessExpressionSyntax elementAccess)
    {
        if (!IsAddressableArrayElement(model, elementAccess))
            throw CompilationException.UnsupportedSyntax(elementAccess, "Only array element access can be bound by ref.");

        EmitByRefArrayElementCapture(model, elementAccess, out byte arraySlot, out byte indexSlot, probeElement: false);
        return RefBinding.ArrayElement(arraySlot, indexSlot);
    }

    private RefBinding CloneRefBinding(RefBinding binding)
    {
        return binding.Kind switch
        {
            RefBindingKind.LocalSlot => RefBinding.Local(binding.LocalSymbol!, binding.LocalSlot, binding.FieldPath),
            RefBindingKind.Parameter => RefBinding.FromParameter(binding.ParameterSymbol!, binding.FieldPath),
            RefBindingKind.StaticField => RefBinding.StaticField(binding.StaticFieldSymbol, binding.StaticFieldIndex, binding.FieldPath),
            RefBindingKind.InstanceField => CloneInstanceFieldBinding(binding),
            RefBindingKind.ArrayElement => CloneArrayElementBinding(binding),
            _ => throw new CompilationException(Symbol, DiagnosticId.SyntaxNotSupported, $"Unsupported ref binding kind '{binding.Kind}' for cloning.")
        };
    }

    private RefBinding CloneInstanceFieldBinding(RefBinding binding)
    {
        byte instanceSlot = AddAnonymousVariable();
        AccessSlot(OpCode.LDLOC, binding.InstanceSlot);
        AccessSlot(OpCode.STLOC, instanceSlot);
        return RefBinding.InstanceField(instanceSlot, binding.FieldIndex, binding.FieldPath);
    }

    private RefBinding CloneArrayElementBinding(RefBinding binding)
    {
        byte arraySlot = AddAnonymousVariable();
        byte indexSlot = AddAnonymousVariable();
        AccessSlot(OpCode.LDLOC, binding.ArraySlot);
        AccessSlot(OpCode.STLOC, arraySlot);
        AccessSlot(OpCode.LDLOC, binding.IndexSlot);
        AccessSlot(OpCode.STLOC, indexSlot);
        return RefBinding.ArrayElement(arraySlot, indexSlot, binding.FieldPath);
    }
}
