// Copyright (C) 2015-2026 The Neo Project.
//
// CollectionExpression.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;
using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private readonly record struct EvaluatedByteCollectionItem(
        bool IsSpread,
        bool SupportsMemcpy,
        byte ConstantValue,
        byte? Slot);

    /// <summary>
    /// Converts a collection expression to the appropriate NeoVM instructions.
    /// Determines if the collection is a byte array or a generic collection and calls the appropriate conversion method.
    /// </summary>
    /// <param name="model">The semantic model of the code being analyzed.</param>
    /// <param name="expression">The collection expression syntax to convert.</param>
    private void ConvertCollectionExpression(SemanticModel model, CollectionExpressionSyntax expression)
    {
        var typeSymbol = ResolveTypeParameters(
            model,
            (model.GetTypeInfo(expression).ConvertedType ?? model.GetOperation(expression)?.Type)!);
        bool hasSpread = expression.Elements.Any(static p => p is SpreadElementSyntax);
        bool isReadOnlySpanOfByte = typeSymbol.IsReadOnlySpanOfByte();

        // Byte array is considered Buffer type in NeoVM
        if (IsArrayOfBytes(typeSymbol) || isReadOnlySpanOfByte)
        {
            if (hasSpread)
                ConvertByteArrayWithSpreads(model, expression);
            else
                ConvertByteArrayExpression(model, expression);

            if (isReadOnlySpanOfByte)
                ChangeType(VM.Types.StackItemType.ByteString);
            return;
        }

        if (hasSpread)
        {
            if (typeSymbol is not IArrayTypeSymbol { Rank: 1 } &&
                !(typeSymbol is INamedTypeSymbol namedTarget &&
                  (namedTarget.IsFrameworkType("List", 1) || IsSpanType(namedTarget))))
            {
                throw CompilationException.UnsupportedSyntax(
                    expression,
                    $"Collection expression with spread elements is not supported for target type '{typeSymbol}'.");
            }

            ConvertGenericCollectionWithSpreads(model, expression);
            return;
        }

        ConvertGenericCollectionExpression(model, expression);
    }

    /// <summary>
    /// Determines if the given type symbol represents an array of bytes.
    /// </summary>
    /// <param name="typeSymbol">The type symbol to check.</param>
    /// <returns>True if the type is an array of bytes, false otherwise.</returns>
    private static bool IsArrayOfBytes(ITypeSymbol? typeSymbol)
    {
        return typeSymbol is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte };
    }

    /// <summary>
    /// Converts a byte array expression to NeoVM instructions.
    /// Determines if the array contains constant values or not and calls the appropriate conversion method.
    /// </summary>
    /// <param name="model">The semantic model of the code being analyzed.</param>
    /// <param name="expression">The collection expression syntax representing a byte array.</param>
    private void ConvertByteArrayExpression(SemanticModel model, CollectionExpressionSyntax expression)
    {
        var values = GetConstantValues(model, expression);

        if (values.Any(p => !p.HasValue))
        {
            ConvertNonConstantByteArray(model, expression, values.Length);
        }
        else
        {
            ConvertConstantByteArray(values);
        }
    }

    /// <summary>
    /// Extracts constant values from a collection expression, if possible.
    /// </summary>
    /// <param name="model">The semantic model of the code being analyzed.</param>
    /// <param name="expression">The collection expression syntax to extract values from.</param>
    /// <returns>An array of optional objects representing the constant values, or default if not constant.</returns>
    private static Optional<object?>[] GetConstantValues(SemanticModel model, CollectionExpressionSyntax expression)
    {
        return expression.Elements
            .Select(p => model.GetConstantValue(((ExpressionElementSyntax)p).Expression))
            .ToArray();
    }

    /// <summary>
    /// Converts a non-constant byte array to NeoVM instructions.
    /// Creates a new buffer and sets each element individually.
    /// </summary>
    /// <param name="model">The semantic model of the code being analyzed.</param>
    /// <param name="expression">The collection expression syntax representing a non-constant byte array.</param>
    /// <param name="length">The length of the array.</param>
    private void ConvertNonConstantByteArray(SemanticModel model, CollectionExpressionSyntax expression, int length)
    {
        Push(length);
        AddInstruction(OpCode.NEWBUFFER);
        for (var i = 0; i < expression.Elements.Count; i++)
        {
            AddInstruction(OpCode.DUP);
            Push(i);
            ConvertExpression(model, ((ExpressionElementSyntax)expression.Elements[i]).Expression);
            AddInstruction(OpCode.SETITEM);
        }
    }

    /// <summary>
    /// Converts a constant byte array to NeoVM instructions.
    /// Creates a buffer directly from the constant values.
    /// </summary>
    /// <param name="values">An array of optional objects representing the constant byte values.</param>
    private void ConvertConstantByteArray(Optional<object?>[] values)
    {
        var data = values.Select(p => (byte)System.Convert.ChangeType(p.Value, typeof(byte))!).ToArray();
        Push(data);
        ChangeType(VM.Types.StackItemType.Buffer);
    }

    /// <summary>
    /// Converts a byte array collection expression containing spread elements into a single
    /// <see cref="OpCode.NEWBUFFER"/> allocation populated via <see cref="OpCode.MEMCPY"/> and <see cref="OpCode.SETITEM"/>.
    /// </summary>
    private void ConvertByteArrayWithSpreads(SemanticModel model, CollectionExpressionSyntax expression)
    {
        var items = new EvaluatedByteCollectionItem[expression.Elements.Count];
        int scalarCount = 0;

        for (int i = 0; i < expression.Elements.Count; i++)
        {
            CollectionElementSyntax element = expression.Elements[i];
            if (element is SpreadElementSyntax spreadElement)
            {
                ValidateSpreadOperand(model, spreadElement, out bool requiresNullCheck, out bool supportsMemcpy);
                ConvertExpression(model, spreadElement.Expression);
                if (requiresNullCheck)
                    EmitSpreadNullCheck();

                byte slot = AddAnonymousVariable();
                AccessSlot(OpCode.STLOC, slot);
                items[i] = new EvaluatedByteCollectionItem(true, supportsMemcpy, 0, slot);
            }
            else
            {
                ExpressionSyntax scalarExpression = ((ExpressionElementSyntax)element).Expression;
                scalarCount++;
                Optional<object?> constant = model.GetConstantValue(scalarExpression);
                if (constant.HasValue)
                {
                    byte constantByte = (byte)System.Convert.ChangeType(constant.Value, typeof(byte))!;
                    items[i] = new EvaluatedByteCollectionItem(false, false, constantByte, null);
                }
                else
                {
                    ConvertExpression(model, scalarExpression);
                    byte slot = AddAnonymousVariable();
                    AccessSlot(OpCode.STLOC, slot);
                    items[i] = new EvaluatedByteCollectionItem(false, false, 0, slot);
                }
            }
        }

        bool hasLengthOnStack = false;
        if (scalarCount > 0)
        {
            Push(scalarCount);
            hasLengthOnStack = true;
        }

        foreach (EvaluatedByteCollectionItem item in items)
        {
            if (!item.IsSpread)
                continue;

            AccessSlot(OpCode.LDLOC, item.Slot!.Value);
            AddInstruction(OpCode.SIZE);
            if (hasLengthOnStack)
                AddInstruction(OpCode.ADD);
            else
                hasLengthOnStack = true;
        }

        AddInstruction(OpCode.NEWBUFFER);
        byte resultSlot = AddAnonymousVariable();
        AccessSlot(OpCode.STLOC, resultSlot);

        byte offsetSlot = AddAnonymousVariable();
        Push(0);
        AccessSlot(OpCode.STLOC, offsetSlot);

        byte? loopLengthSlot = null;
        byte? loopIndexSlot = null;

        for (int i = 0; i < items.Length; i++)
        {
            EvaluatedByteCollectionItem item = items[i];
            bool advanceOffset = i < items.Length - 1;

            if (!item.IsSpread)
            {
                AccessSlot(OpCode.LDLOC, resultSlot);
                AccessSlot(OpCode.LDLOC, offsetSlot);
                if (item.Slot.HasValue)
                    AccessSlot(OpCode.LDLOC, item.Slot.Value);
                else
                    Push(item.ConstantValue);
                AddInstruction(OpCode.SETITEM);

                if (advanceOffset)
                {
                    AccessSlot(OpCode.LDLOC, offsetSlot);
                    AddInstruction(OpCode.INC);
                    AccessSlot(OpCode.STLOC, offsetSlot);
                }
            }
            else if (item.SupportsMemcpy)
            {
                byte spreadSlot = item.Slot!.Value;
                AccessSlot(OpCode.LDLOC, resultSlot);
                AccessSlot(OpCode.LDLOC, offsetSlot);
                AccessSlot(OpCode.LDLOC, spreadSlot);
                Push(0);
                AccessSlot(OpCode.LDLOC, spreadSlot);
                AddInstruction(OpCode.SIZE);
                if (advanceOffset)
                {
                    AddInstruction(OpCode.DUP);
                    AccessSlot(OpCode.LDLOC, offsetSlot);
                    AddInstruction(OpCode.ADD);
                    AccessSlot(OpCode.STLOC, offsetSlot);
                }
                AddInstruction(OpCode.MEMCPY);
            }
            else
            {
                loopLengthSlot ??= AddAnonymousVariable();
                loopIndexSlot ??= AddAnonymousVariable();
                EmitByteArraySpreadCopyLoop(resultSlot, offsetSlot, item.Slot!.Value, loopLengthSlot.Value, loopIndexSlot.Value);
            }
        }

        AccessSlot(OpCode.LDLOC, resultSlot);

        if (loopIndexSlot.HasValue)
            RemoveAnonymousVariable(loopIndexSlot.Value);
        if (loopLengthSlot.HasValue)
            RemoveAnonymousVariable(loopLengthSlot.Value);
        RemoveAnonymousVariable(offsetSlot);
        RemoveAnonymousVariable(resultSlot);
        foreach (EvaluatedByteCollectionItem item in items)
        {
            if (item.Slot.HasValue)
                RemoveAnonymousVariable(item.Slot.Value);
        }
    }

    private void EmitByteArraySpreadCopyLoop(
        byte resultSlot,
        byte offsetSlot,
        byte spreadSlot,
        byte lengthSlot,
        byte indexSlot)
    {
        AccessSlot(OpCode.LDLOC, spreadSlot);
        AddInstruction(OpCode.SIZE);
        AccessSlot(OpCode.STLOC, lengthSlot);
        Push(0);
        AccessSlot(OpCode.STLOC, indexSlot);

        JumpTarget loopBody = new();
        JumpTarget loopCondition = new();
        Jump(OpCode.JMP_L, loopCondition);

        loopBody.Instruction = AccessSlot(OpCode.LDLOC, resultSlot);
        AccessSlot(OpCode.LDLOC, offsetSlot);
        AccessSlot(OpCode.LDLOC, spreadSlot);
        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.SETITEM);

        AccessSlot(OpCode.LDLOC, offsetSlot);
        AddInstruction(OpCode.INC);
        AccessSlot(OpCode.STLOC, offsetSlot);

        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.INC);
        AccessSlot(OpCode.STLOC, indexSlot);

        loopCondition.Instruction = AccessSlot(OpCode.LDLOC, indexSlot);
        AccessSlot(OpCode.LDLOC, lengthSlot);
        Jump(OpCode.JMPLT_L, loopBody);
    }

    /// <summary>
    /// Converts a generic collection expression to NeoVM instructions.
    /// Creates an array by pushing elements onto the stack and then packing them.
    /// </summary>
    /// <param name="model">The semantic model of the code being analyzed.</param>
    /// <param name="expression">The collection expression syntax to convert.</param>
    private void ConvertGenericCollectionExpression(SemanticModel model, CollectionExpressionSyntax expression)
    {
        EmitPackedItemsLeftToRight(
            expression.Elements.ToArray(),
            element =>
            {
                ExpressionSyntax expressionElement = ((ExpressionElementSyntax)element).Expression;
                ConvertExpression(model, expressionElement);
                CopyStructValueBeforeStore(model, null, expressionElement);
            },
            OpCode.PACK,
            element => CanDeferExpressionEmission(model, ((ExpressionElementSyntax)element).Expression));
    }

    /// <summary>
    /// Converts an array-backed collection expression containing spread elements into
    /// <see cref="OpCode.NEWARRAY0"/> populated in strict left-to-right order via <see cref="OpCode.APPEND"/>.
    /// </summary>
    private void ConvertGenericCollectionWithSpreads(SemanticModel model, CollectionExpressionSyntax expression)
    {
        AddInstruction(OpCode.NEWARRAY0);
        byte resultSlot = AddAnonymousVariable();
        AccessSlot(OpCode.STLOC, resultSlot);

        byte spreadSlot = AddAnonymousVariable();
        byte lengthSlot = AddAnonymousVariable();
        byte indexSlot = AddAnonymousVariable();

        foreach (CollectionElementSyntax element in expression.Elements)
        {
            if (element is SpreadElementSyntax spreadElement)
            {
                ITypeSymbol spreadElementType = ValidateSpreadOperand(model, spreadElement, out bool requiresNullCheck, out _);
                ConvertExpression(model, spreadElement.Expression);
                if (requiresNullCheck)
                    EmitSpreadNullCheck();

                AddInstruction(OpCode.DUP);
                AccessSlot(OpCode.STLOC, spreadSlot);
                AddInstruction(OpCode.SIZE);
                AccessSlot(OpCode.STLOC, lengthSlot);
                Push(0);
                AccessSlot(OpCode.STLOC, indexSlot);

                JumpTarget loopBody = new();
                JumpTarget loopCondition = new();
                Jump(OpCode.JMP_L, loopCondition);

                loopBody.Instruction = AccessSlot(OpCode.LDLOC, resultSlot);
                AccessSlot(OpCode.LDLOC, spreadSlot);
                AccessSlot(OpCode.LDLOC, indexSlot);
                AddInstruction(OpCode.PICKITEM);
                EmitStructCopyForType(spreadElementType);
                AddInstruction(OpCode.APPEND);

                AccessSlot(OpCode.LDLOC, indexSlot);
                AddInstruction(OpCode.INC);
                AccessSlot(OpCode.STLOC, indexSlot);

                loopCondition.Instruction = AccessSlot(OpCode.LDLOC, indexSlot);
                AccessSlot(OpCode.LDLOC, lengthSlot);
                Jump(OpCode.JMPLT_L, loopBody);
            }
            else
            {
                ExpressionSyntax scalarExpression = ((ExpressionElementSyntax)element).Expression;
                AccessSlot(OpCode.LDLOC, resultSlot);
                ConvertExpression(model, scalarExpression);
                CopyStructValueBeforeStore(model, null, scalarExpression);
                AddInstruction(OpCode.APPEND);
            }
        }

        AccessSlot(OpCode.LDLOC, resultSlot);
        RemoveAnonymousVariable(indexSlot);
        RemoveAnonymousVariable(lengthSlot);
        RemoveAnonymousVariable(spreadSlot);
        RemoveAnonymousVariable(resultSlot);
    }

    private ITypeSymbol ValidateSpreadOperand(
        SemanticModel model,
        SpreadElementSyntax spreadElement,
        out bool requiresNullCheck,
        out bool supportsMemcpy)
    {
        ITypeSymbol spreadType = ResolveTypeParameters(model, model.GetTypeInfo(spreadElement.Expression).Type!);

        if (spreadType is IArrayTypeSymbol { Rank: 1 } arrayType)
        {
            requiresNullCheck = true;
            supportsMemcpy = arrayType.ElementType.SpecialType == SpecialType.System_Byte;
            return arrayType.ElementType;
        }

        if (spreadType is INamedTypeSymbol namedType)
        {
            if (namedType.IsFrameworkType("List", 1))
            {
                requiresNullCheck = true;
                supportsMemcpy = false;
                return namedType.TypeArguments[0];
            }

            if (namedType.IsReadOnlySpanOfByte())
            {
                requiresNullCheck = false;
                supportsMemcpy = true;
                return namedType.TypeArguments[0];
            }

            if (IsSpanType(namedType))
            {
                requiresNullCheck = false;
                supportsMemcpy = false;
                return namedType.TypeArguments[0];
            }
        }

        throw CompilationException.UnsupportedSyntax(
            spreadElement,
            $"Collection spread operand of type '{spreadType}' is not supported. Only single-dimensional arrays, Neo.SmartContract.Framework.List<T>, and spans are supported.");
    }

    private void EmitSpreadNullCheck()
    {
        JumpTarget notNullTarget = new();
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIFNOT_L, notNullTarget);
        RestoreMethodStackDepth();
        Push("Null reference");
        AddInstruction(OpCode.THROW);
        notNullTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void EmitStructCopyForType(ITypeSymbol type)
    {
        ITypeSymbol underlying = GetNonNullableValueType(type);
        if (underlying.IsStructArray())
            EmitLiftedUnaryOperation(type, () => CopyStructValue(underlying));
    }
}
