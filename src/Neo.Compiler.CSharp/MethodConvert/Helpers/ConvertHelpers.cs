// Copyright (C) 2015-2026 The Neo Project.
//
// ConvertHelpers.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using scfx::Neo.SmartContract.Framework.Attributes;
using OpCode = Neo.VM.OpCode;

namespace Neo.Compiler;

extern alias scfx;

internal partial class MethodConvert
{
    private sealed class StackDepthScope(int insertionIndex, int nestingLevel)
    {
        public int InsertionIndex { get; } = insertionIndex;
        public int NestingLevel { get; } = nestingLevel;
        public byte? SlotIndex { get; set; }
    }

    private static byte RequireByteSizedSlotCount(ISymbol symbol, int count, string description)
    {
        if ((uint)count > byte.MaxValue)
            throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, $"Methods with more than {byte.MaxValue} {description} are not supported.");
        return (byte)count;
    }

    private bool TryProcessInlineMethods(SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (_context.Options.NoInline)
            return false;

        IMethodSymbol inlineSymbol = ResolveMethodTypeArguments(model, symbol.ReducedFrom ?? symbol);
        // Inlining skips the standalone method conversion that emits modifier Enter/Exit hooks.
        if (inlineSymbol.GetAttributesWithInherited().Any(attribute => attribute.AttributeClass?.IsSubclassOf(nameof(ModifierAttribute)) == true))
            return false;

        SyntaxNode? syntaxNode = null;
        if (!inlineSymbol.DeclaringSyntaxReferences.IsEmpty)
            syntaxNode = inlineSymbol.DeclaringSyntaxReferences[0].GetSyntax();

        if (syntaxNode is not BaseMethodDeclarationSyntax syntax) return false;
        if (!inlineSymbol.IsAggressiveInlineMethod())
            return false;

        if (NeedInstanceConstructor(inlineSymbol) || inlineSymbol.Parameters.Any(parameter => IsByRef(parameter.RefKind)))
            return false;

        // Captures need the callee's registration and parameter initialization before
        // any branch runs. Reusing the caller's slots across expansions loses writes.
        if (syntax.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>().Any(lambda =>
            lambda.SyntaxTree != model.SyntaxTree || !model.AnalyzeDataFlow((SyntaxNode)lambda).CapturedInside.IsEmpty))
            return false;

        IReadOnlyList<SyntaxNode>? inlineArguments = GetInlineArguments(symbol, inlineSymbol, instanceExpression, arguments);
        if (inlineArguments is null && inlineSymbol.Parameters.Length > 0)
            return false;

        Dictionary<IParameterSymbol, byte>? parameterSlots = null;
        List<byte> anonymousSlots = [];
        if (inlineArguments is not null && inlineSymbol.Parameters.Length > 0)
        {
            PrepareArgumentsForMethod(model, inlineSymbol, inlineArguments);
            parameterSlots = new Dictionary<IParameterSymbol, byte>(SymbolEqualityComparer.Default);

            foreach (IParameterSymbol parameter in inlineSymbol.Parameters)
            {
                byte slot = AddAnonymousVariable();
                AccessSlot(OpCode.STLOC, slot);
                anonymousSlots.Add(slot);
                parameterSlots[parameter] = slot;

                IParameterSymbol original = parameter.OriginalDefinition;
                if (!SymbolEqualityComparer.Default.Equals(parameter, original))
                    parameterSlots[original] = slot;
            }
        }

        StackDepthScope stackDepthScope = new(_instructions.Count, _inlineStackDepthScopes.Count);
        _inlineStackDepthScopes.Push(stackDepthScope);
        JumpTarget inlineReturnTarget = new();
        if (parameterSlots is not null)
            _inlineParameterScopes.Push(parameterSlots);
        _inlineMethodSymbols.Push(inlineSymbol);
        _inlineReturnTargets.Push(inlineReturnTarget);
        _inlineStatementDepths.Push(_generalStatementStack.Count);
        // Arguments use the caller's checked context. The callee starts with the compilation default.
        _checkedStack.Push(_context.Options.Checked);

        try
        {
            using (InsertSequencePoint(syntax))
            {
                if (syntax.Body != null)
                {
                    ConvertStatement(model, syntax.Body);
                }
                else if (syntax.ExpressionBody != null)
                {
                    // Scope pattern variables to this expansion, as a block body does,
                    // so the method can be inlined more than once in the same caller.
                    _blockSymbols.Push(new List<ILocalSymbol>());
                    ConvertExpression(model, syntax.ExpressionBody.Expression);
                    CopyStructReturn(model, syntax.ExpressionBody.Expression);
                    foreach (ILocalSymbol local in _blockSymbols.Pop())
                        RemoveLocalVariable(local);
                }
            }

            // If the method has no return value,
            // but the expression body has a return value, example: a+=1;
            // drop the return value
            // Problem:
            //   [MethodImpl(MethodImplOptions.AggressiveInlining)]
            //   public void Test() => a+=1; // this will push an int value to the stack
            //   [MethodImpl(MethodImplOptions.AggressiveInlining)]
            //   public void Test() { a+=1; } // this will not push value to the stack
            if (syntax is MethodDeclarationSyntax methodSyntax
                && methodSyntax.ReturnType.ToString() == "void"
                && IsExpressionReturningValue(model, methodSyntax))
                AddInstruction(OpCode.DROP);
        }
        finally
        {
            _checkedStack.Pop();
            _inlineStackDepthScopes.Pop();
            _inlineReturnTargets.Pop();
            _inlineStatementDepths.Pop();
            _inlineMethodSymbols.Pop();
            if (parameterSlots is not null)
                _inlineParameterScopes.Pop();

            foreach (byte slot in anonymousSlots)
                RemoveAnonymousVariable(slot);
        }

        inlineReturnTarget.Instruction = AddInstruction(OpCode.NOP);

        return true;
    }

    private static IReadOnlyList<SyntaxNode>? GetInlineArguments(
        IMethodSymbol symbol,
        IMethodSymbol inlineSymbol,
        ExpressionSyntax? instanceExpression,
        IReadOnlyList<SyntaxNode>? arguments)
    {
        if (symbol.ReducedFrom is null)
            return arguments;

        if (instanceExpression is null || arguments is null)
            return null;

        List<SyntaxNode> inlineArguments = new(inlineSymbol.Parameters.Length) { instanceExpression };
        inlineArguments.AddRange(arguments);
        return inlineArguments;
    }

    // Helper methods
    private void InsertStaticFieldInitialization()
    {
        if (_context.StaticFieldCount == 0)
            return;

        if (_instructions.Count > 0 && _instructions[0].OpCode == OpCode.INITSSLOT)
            return;

        _instructions.Insert(0, new Instruction
        {
            OpCode = OpCode.INITSSLOT,
            Operand = [(byte)_context.StaticFieldCount]
        });
    }

    private void InitializeFieldsBasedOnMethodKind(SemanticModel model)
    {
        switch (Symbol.MethodKind)
        {
            case MethodKind.Constructor:
                ProcessConstructorInitializer(model);
                break;
            case MethodKind.StaticConstructor:
                ProcessStaticFields(model);
                break;
        }
    }

    private void ValidateMethodName()
    {
        if (Symbol.MethodKind != MethodKind.LocalFunction && Symbol.Name.StartsWith("_") && !Symbol.IsInternalCoreMethod())
            throw new CompilationException(Symbol, DiagnosticId.InvalidMethodName, $"The method name {Symbol.Name} is not valid.");
    }

    private void InsertInitializationInstructions()
    {
        if (Symbol.MethodKind == MethodKind.StaticConstructor && _context.StaticFieldCount > 0)
        {
            InsertStaticFieldInitialization();
        }

        if (_initSlot || _localsCount > 0)
            InsertLocalSlotInitialization();
    }

    private void InsertLocalSlotInitialization()
    {
        if (_instructions.Count > 0 && _instructions[0].OpCode == OpCode.INITSLOT)
            return;

        int insertionIndex = _instructions.Count > 0 && _instructions[0].OpCode == OpCode.INITSSLOT ? 1 : 0;
        if (_instructions.Count > insertionIndex && _instructions[insertionIndex].OpCode == OpCode.INITSLOT)
            return;

        int parameterSlotCount = Symbol.Parameters.Length + (NeedInstanceConstructor(Symbol) ? 1 : 0);
        byte pc = RequireByteSizedSlotCount(Symbol, parameterSlotCount, "parameters");
        byte lc = RequireByteSizedSlotCount(Symbol, _localsCount, "local slots");
        if (pc > 0 || lc > 0)
        {
            _instructions.Insert(insertionIndex, new Instruction
            {
                OpCode = OpCode.INITSLOT,
                Operand = [lc, pc]
            });
        }
    }

    private void EnsureMethodStackDepth()
    {
        _methodStackDepthIndex ??= AddPermanentAnonymousVariable();
    }

    private void InsertMethodStackDepthInitialization()
    {
        if (!_methodStackDepthIndex.HasValue)
            return;

        int insertionIndex = _instructions.FindIndex(p => p.OpCode != OpCode.INITSSLOT && p.OpCode != OpCode.INITSLOT);
        if (insertionIndex < 0)
            insertionIndex = _instructions.Count;

        byte index = _methodStackDepthIndex.Value;
        var store = StoreLocalInstruction(index);
        _instructions.InsertRange(insertionIndex, [new Instruction { OpCode = OpCode.DEPTH }, store]);
    }

    private void RestoreMethodStackDepth(byte? entryDepthIndex = null)
    {
        // NeoVM THROW preserves existing evaluation-stack items. Dropping only the two division operands
        // would leave receiver, index, and outer-expression temporaries behind, so restore the nearest
        // try-entry, inline, or method boundary before pushing the exception value.
        byte stackDepthIndex;
        if (entryDepthIndex.HasValue)
        {
            stackDepthIndex = entryDepthIndex.Value;
        }
        else if (_inlineStackDepthScopes.TryPeek(out StackDepthScope? scope))
        {
            if (!scope.SlotIndex.HasValue)
            {
                if (!_inlineStackDepthSlots.TryGetValue(scope.NestingLevel, out byte slotIndex))
                {
                    slotIndex = AddPermanentAnonymousVariable();
                    _inlineStackDepthSlots.Add(scope.NestingLevel, slotIndex);
                }
                scope.SlotIndex = slotIndex;
                _instructions.InsertRange(scope.InsertionIndex,
                    [new Instruction { OpCode = OpCode.DEPTH }, StoreLocalInstruction(scope.SlotIndex.Value)]);
            }
            stackDepthIndex = scope.SlotIndex.Value;
        }
        else
        {
            EnsureMethodStackDepth();
            stackDepthIndex = _methodStackDepthIndex!.Value;
        }

        var checkTarget = new JumpTarget();
        var endTarget = new JumpTarget();
        checkTarget.Instruction = Depth();
        LdLoc(stackDepthIndex);
        JumpIfLessOrEqual(endTarget);
        Drop();
        Jump(checkTarget);
        endTarget.Instruction = Nop();
    }

    private static Instruction StoreLocalInstruction(byte index) => index >= 7
        ? new Instruction { OpCode = OpCode.STLOC, Operand = [index] }
        : new Instruction { OpCode = OpCode.STLOC0 + index };

    private readonly record struct ModifierCleanup(byte FieldIndex, MethodConvert ExitMethod, JumpTarget FinallyTarget);

    private void ProcessModifiersExit(ModifierCleanup[] modifiers)
    {
        for (int i = modifiers.Length - 1; i >= 0; i--)
        {
            var (fieldIndex, exitMethod, finallyTarget) = modifiers[i];
            JumpTarget endTarget = new();
            Instruction endTry = Jump(OpCode.ENDTRY_L, endTarget);
            _returnTarget.Instruction ??= endTry;
            finallyTarget.Instruction = AccessSlot(OpCode.LDSFLD, fieldIndex);
            EmitCall(exitMethod);
            AddInstruction(OpCode.ENDFINALLY);
            endTarget.Instruction = AddInstruction(OpCode.NOP);
        }
    }

    private void FinalizeMethod()
    {
        if (_returnTarget.Instruction is null)
        {
            if (_instructions.Count > 0 && _instructions[^1].OpCode == OpCode.NOP && _instructions[^1].Location?.Source is not null)
            {
                _instructions[^1].OpCode = OpCode.RET;
                _returnTarget.Instruction = _instructions[^1];
            }
            else
            {
                _returnTarget.Instruction = AddInstruction(OpCode.RET);
            }
        }
        else
        {
            // it comes from modifier clean up
            AddInstruction(OpCode.RET);
        }
    }

    private IEnumerable<ModifierCleanup> ConvertModifier(SemanticModel model)
    {
        foreach (var attribute in Symbol.GetAttributesWithInherited())
        {
            if (attribute.AttributeClass?.IsSubclassOf(nameof(ModifierAttribute)) != true)
                continue;

            JumpTarget notNullTarget = new();
            byte fieldIndex = _context.AddAnonymousStaticField();
            AccessSlot(OpCode.LDSFLD, fieldIndex);
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIFNOT_L, notNullTarget);

            MethodConvert constructor = _context.ConvertMethod(model, attribute.AttributeConstructor!);
            CreateObject(model, attribute.AttributeClass);
            foreach (var arg in attribute.ConstructorArguments.Reverse())
                Push(arg.Value);
            Push(attribute.ConstructorArguments.Length);
            AddInstruction(OpCode.PICK);
            EmitCall(constructor);
            AccessSlot(OpCode.STSFLD, fieldIndex);

            notNullTarget.Instruction = AccessSlot(OpCode.LDSFLD, fieldIndex);
            var enterSymbol = attribute.AttributeClass.GetAllMembers()
                .OfType<IMethodSymbol>()
                .First(p => p.Name == nameof(ModifierAttribute.Enter) && p.Parameters.Length == 0);
            MethodConvert enterMethod = _context.ConvertMethod(model, enterSymbol);
            EmitCall(enterMethod);

            var exitSymbol = attribute.AttributeClass.GetAllMembers()
                .OfType<IMethodSymbol>()
                .First(p => p is { Name: nameof(ModifierAttribute.Exit), Parameters.Length: 0 });
            MethodConvert exitMethod = _context.ConvertMethod(model, exitSymbol);
            if (!exitMethod.IsEmpty)
            {
                JumpTarget finallyTarget = new();
                AddInstruction(new Instruction { OpCode = OpCode.TRY_L, Target = new JumpTarget(), Target2 = finallyTarget });
                yield return new ModifierCleanup(fieldIndex, exitMethod, finallyTarget);
            }
        }
    }

    private void CreateObject(SemanticModel model, ITypeSymbol type)
    {
        type = ResolveTypeParameters(model, type);
        if (!_typesBeingCreated.Add(type))
            throw new CompilationException(type, DiagnosticId.SyntaxNotSupported,
                $"Recursive instance field initializers for '{type}' are not supported.");
        try
        {
            var members = type.GetAllMembers().Where(p => !p.IsStatic).ToArray();
            var fields = GetStructFields(type);

            int needVirtualMethodTable = 0;
            var virtualMethods = members.OfType<IMethodSymbol>().Where(p => p.IsVirtualMethod()).ToArray();
            if (!type.IsRecord && virtualMethods.Length > 0)
            {
                needVirtualMethodTable += 1;
                byte vTableIndex = _context.AddVTable(type);
                AccessSlot(OpCode.LDSFLD, vTableIndex);
            }

            if (fields.Length == 0 && needVirtualMethodTable == 0)
            {
                AddInstruction(type.IsValueType || type.IsRecord ? OpCode.NEWSTRUCT0 : OpCode.NEWARRAY0);
                return;
            }

            foreach (var field in fields.Reverse())  // PACK and PACKSTRUCT works in a reversed way
            {
                if (field.DeclaringSyntaxReferences.IsEmpty && field.AssociatedSymbol is not IPropertySymbol)
                {
                    // Metadata fields have no initializer syntax but still occupy a slot.
                    PushDefault(field.Type);
                    continue;
                }
                ProcessFieldInitializer(model, field, null, null);
            }
            Push(fields.Length + needVirtualMethodTable);
            AddInstruction(type.IsValueType || type.IsRecord ? OpCode.PACKSTRUCT : OpCode.PACK);
        }
        finally
        {
            _typesBeingCreated.Remove(type);
        }
    }

    /// <summary>
    /// Returns the fields of a struct in storage order.
    /// </summary>
    /// <remarks>
    /// A tuple type reports more members than the value it stores, so its elements are read from
    /// <see cref="INamedTypeSymbol.TupleElements"/> instead of from the declaration.
    /// </remarks>
    private static IFieldSymbol[] GetStructFields(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
            return tuple.TupleElements.ToArray();
        return type.GetAllMembers().Where(p => !p.IsStatic).OfType<IFieldSymbol>().ToArray();
    }

    /// <summary>
    /// Pushes the default value of a struct: every field zero-initialized, nested structs included.
    /// </summary>
    /// <remarks>
    /// Field initializers do not run for a default value, so the fields are built here instead of
    /// going through <see cref="CreateObject"/>.
    /// </remarks>
    private Instruction CreateDefaultStruct(ITypeSymbol type)
    {
        IFieldSymbol[] fields = GetStructFields(type);
        if (fields.Length == 0)
            return AddInstruction(OpCode.NEWSTRUCT0);

        foreach (var field in fields.Reverse())  // PACKSTRUCT consumes the fields in reverse order
            PushDefault(field.Type);
        Push(fields.Length);
        return AddInstruction(OpCode.PACKSTRUCT);
    }

    /// <summary>
    /// Replaces the struct value on top of the evaluation stack with a copy of it.
    /// </summary>
    /// <remarks>
    /// A struct is stored as an array of its fields, and arrays are reference types on the VM, so
    /// storing one array into two variables would let a write through either variable be observed
    /// through the other. Rebuilding the array from copies of its fields restores the value semantics
    /// of C#. Nested structs are rebuilt the same way, because two structs that share a nested value
    /// are still aliased.
    /// </remarks>
    private void CopyStructValue(ITypeSymbol type)
    {
        IFieldSymbol[] fields = GetStructFields(type);
        if (fields.Length == 0)
            return;  // An empty struct holds no state, so a shared instance cannot be observed.

        int copiedFields = 0;
        for (int i = fields.Length - 1; i >= 0; i--)  // PACKSTRUCT consumes the fields in reverse order
        {
            Pick(copiedFields);  // the source struct stays below the field values pushed so far
            Push(i);
            AddInstruction(OpCode.PICKITEM);
            if (fields[i].Type.IsStructArray())
                CopyStructValue(fields[i].Type);
            copiedFields++;
        }
        Push(fields.Length);
        AddInstruction(OpCode.PACKSTRUCT);
        Nip();  // drop the source, which the copy has replaced
    }

    private void CopyStructReturn(SemanticModel model, ExpressionSyntax expression)
    {
        model = model.GetModelForNode(expression);
        var type = GetStoredStructType(model, null, expression);
        if (type is not null)
            CopyConvertedStructValue(model, expression, type);
    }

    /// <summary>
    /// Returns true when the struct has a field that is itself a struct.
    /// </summary>
    private static bool HasNestedStructField(ITypeSymbol type)
    {
        return GetStructFields(type).Any(p => p.Type.IsStructArray());
    }

    /// <summary>
    /// Copies a struct value before it is stored, so the target does not share it with the source.
    /// </summary>
    /// <param name="model">The semantic model used to read the type of the stored expression.</param>
    /// <param name="targetType">The type of the target being stored into, if it is known.</param>
    /// <param name="value">The stored expression, used to find the value type and to skip values that are already fresh.</param>
    /// <remarks>
    /// A struct stored into a struct-typed target shares its array, which is the case this method
    /// mostly handles. A struct converted to <see cref="object"/> is boxed by C#, and a value
    /// unboxed back into a struct is also a copy, so a conversion in either direction is copied as
    /// well: `object boxed = p;` must not follow a later write to `p`.
    /// </remarks>
    private void CopyStructValueBeforeStore(SemanticModel model, ITypeSymbol? targetType, ExpressionSyntax? value)
    {
        if (value is not null)
            model = model.GetModelForNode(value);
        ITypeSymbol? structType = GetStoredStructType(model, targetType, value);
        if (structType is null)
            return;
        // An object creation, a default value, and a with-expression all produce a new array,
        // so copying them again would only add instructions.
        if (value is not null && !model.GetConversion(value).IsUserDefined &&
            (value is BaseObjectCreationExpressionSyntax or WithExpressionSyntax or DefaultExpressionSyntax ||
             value.IsKind(SyntaxKind.DefaultLiteralExpression)))
            return;
        CopyConvertedStructValue(model, value, structType);
    }

    private void CopyConvertedStructValue(SemanticModel model, ExpressionSyntax? value, ITypeSymbol type)
    {
        // A lifted operator leaves null on the stack when its nullable input is null. A nullable
        // struct conversion (implicit or explicit) can leave null as well, so guard the copy
        // whenever the resulting value is nullable, not only for user-defined operators.
        ITypeSymbol? resultType = null;
        if (value is not null)
        {
            var typeInfo = model.GetTypeInfo(value);
            var conversion = model.GetConversion(value);
            if (conversion.IsUserDefined || IsNullableValueType(typeInfo.ConvertedType))
                resultType = typeInfo.ConvertedType;
            else if (conversion.IsBoxing && IsNullableValueType(typeInfo.Type))
                resultType = typeInfo.Type;
        }
        EmitLiftedUnaryOperation(resultType, () => CopyStructValue(type));
    }

    private static ITypeSymbol? GetStoredStructType(SemanticModel model, ITypeSymbol? targetType, ExpressionSyntax? value)
    {
        if (value is not null)
        {
            var conversion = model.GetConversion(value);
            // ConvertExpression has already called the operator. Boxing, in contrast, retains
            // the source struct layout. Do not copy the operator result using its input layout.
            if (conversion.IsUserDefined && conversion.MethodSymbol is { } method &&
                value.Parent is not (ParenthesizedExpressionSyntax or CastExpressionSyntax))
            {
                var operatorReturn = GetNonNullableValueType(method.ReturnType);
                return operatorReturn.IsStructArray() ? operatorReturn : null;
            }

            // A nullable struct (Point?) stores the underlying struct layout, so unwrap it before
            // deciding whether a copy is needed; an explicit (Point?)p cast reports Point? here.
            var sourceType = model.GetTypeInfo(value).Type;
            if (sourceType is not null)
            {
                var underlying = GetNonNullableValueType(sourceType);
                if (underlying.IsStructArray())
                    return underlying;
            }
        }
        if (targetType is not null)
        {
            var underlyingTarget = GetNonNullableValueType(targetType);
            if (underlyingTarget.IsStructArray())
                return underlyingTarget;
        }
        return null;
    }
}
