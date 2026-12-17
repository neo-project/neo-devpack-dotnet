// Copyright (C) 2015-2026 The Neo Project.
//
// ArrayCreationExpression.cs file belongs to the neo project and is free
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
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Converts the code for constructing arrays and initializing arrays into OpCodes.
    /// This method includes analyzing the array length, array type, array dimension and initial data.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about the array creation.</param>
    /// <param name="expression">The syntax representation of the array creation statement being converted.</param>
    /// <remarks>
    /// One-dimensional arrays emit NEWBUFFER/NEWARRAY_T fast paths. Multi-dimensional arrays are lowered into nested Neo VM arrays,
    /// constructing each rank with loops so rectangular indexing semantics are preserved.
    /// </remarks>
    /// <example>
    /// Example of a array creation syntax:
    /// <c>var array = new byte[4];</c>
    /// The compilation result of the example code is: OpCode.PUSH4, OpCode.NEWBUFFER
    /// <c>var array = new int[4] { 5, 6, 7, 8};</c>
    /// The compilation result of the example code is: OpCode.PUSH8, OpCode.PUSH7, OpCode.PUSH6, OpCode.PUSH5, OpCode.PUSH4, OpCode.PACK
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/arrays">Arrays</seealso>
    private void ConvertArrayCreationExpression(SemanticModel model, ArrayCreationExpressionSyntax expression)
    {
        ArrayRankSpecifierSyntax specifier = expression.Type.RankSpecifiers[0];
        // In a constructed generic method, T[] must use the element default of the type argument (0 for int, not null).
        IArrayTypeSymbol type = (IArrayTypeSymbol)ResolveTypeParameters(model, model.GetTypeInfo(expression.Type).Type!);
        if (type.Rank > 1)
        {
            ConvertMultiDimensionalArrayCreation(model, expression, type, specifier);
            return;
        }
        if (specifier.Rank != 1)
            throw new CompilationException(specifier, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {specifier}");
        if (expression.Initializer is null)
        {
            if (type.ElementType.SpecialType == SpecialType.System_Byte)
                ValidateConstantByteBufferSize(model, specifier.Sizes[0]);
            ConvertExpression(model, specifier.Sizes[0]);
            if (type.ElementType.IsStructArray())
                EmitCreateStructArray(type.ElementType);
            else if (type.ElementType.SpecialType == SpecialType.System_Byte)
                AddInstruction(OpCode.NEWBUFFER);
            else if (type.ElementType.SpecialType == SpecialType.System_String)
                AddInstruction(OpCode.NEWARRAY);
            else
                AddInstruction(new Instruction { OpCode = OpCode.NEWARRAY_T, Operand = new[] { (byte)type.ElementType.GetStackItemType() } });
        }
        else
        {
            ConvertInitializerExpression(model, type, expression.Initializer);
        }
    }

    private void EmitCreateStructArray(ITypeSymbol elementType, byte? lengthSlot = null, byte? templateSlot = null)
    {
        using var tempScope = PreserveAnonymousVariables();
        if (lengthSlot is null)
        {
            lengthSlot = AddAnonymousVariable();
            StLoc(lengthSlot.Value);
        }

        byte valueSlot = templateSlot ?? AddAnonymousVariable();
        JumpTarget conditionTarget = new();
        JumpTarget bodyTarget = new();

        LdLoc(lengthSlot.Value);
        NewArray(null);
        Push(0);

        if (templateSlot is null)
        {
            // The loop body never runs for an empty array, so do not construct a default value for it.
            LdLoc(lengthSlot.Value);
            Push(0);
            Jump(OpCode.JMPLE_L, conditionTarget);
            PushDefault(elementType);  // SETITEM copies the value, so the default template can be reused for every slot.
            StLoc(valueSlot);
        }
        JumpAlways(conditionTarget);

        bodyTarget.Instruction = Over(); // [array, index, array]
        Over();             // [array, index, array, index]
        LdLoc(valueSlot);   // [array, index, array, index, value]
        SetItem();          // [array, index]
        Inc();              // [array, index+1]

        conditionTarget.Instruction = Dup();  // [array, index, index]
        LdLoc(lengthSlot.Value);              // [array, index, index, length]
        JumpIfLess(bodyTarget);               // [array, index]
        Drop();
    }

    private static void ValidateConstantByteBufferSize(SemanticModel model, ExpressionSyntax sizeSyntax)
    {
        Optional<object?> constant = model.GetConstantValue(sizeSyntax);
        if (!constant.HasValue || constant.Value is null)
            return;

        long size = System.Convert.ToInt64(constant.Value);
        long maxItemSize = ExecutionEngineLimits.Default.MaxItemSize;
        if (size < 0 || size > maxItemSize)
            throw new CompilationException(sizeSyntax, DiagnosticId.InvalidArgument, $"Byte array length {size} exceeds VM max item size {maxItemSize}.");
    }

    private void ConvertMultiDimensionalArrayCreation(SemanticModel model, ArrayCreationExpressionSyntax expression, IArrayTypeSymbol type, ArrayRankSpecifierSyntax specifier)
    {
        if (expression.Initializer is not null)
        {
            ConvertMultiDimensionalInitializer(model, type, expression.Initializer, specifier);
            return;
        }

        if (specifier.Sizes.Any(size => size.IsMissing))
            throw new CompilationException(specifier, DiagnosticId.MultidimensionalArray, "Explicit sizes are required when no initializer is provided for a multi-dimensional array.");

        var lengthSlots = new byte[specifier.Sizes.Count];
        var lengths = new BigInteger?[specifier.Sizes.Count];
        for (int i = 0; i < specifier.Sizes.Count; i++)
        {
            if (TryGetIntegerConstant(model, specifier.Sizes[i], out var value)) lengths[i] = value;

            ConvertExpression(model, specifier.Sizes[i]);
            lengthSlots[i] = AddAnonymousVariable();
            AccessSlot(OpCode.STLOC, lengthSlots[i]);
        }

        byte? structTemplateSlot = null;
        if (type.ElementType.IsStructArray())
        {
            structTemplateSlot = AddAnonymousVariable();
            JumpTarget templateReadyTarget = new();

            // A zero-sized dimension produces no elements, so the template must not be constructed at all.
            if (lengths.Any(x => x is null || x == 0))
            {
                foreach (byte lengthSlot in lengthSlots)
                {
                    AccessSlot(OpCode.LDLOC, lengthSlot);
                    Jump(OpCode.JMPIFNOT_L, templateReadyTarget);
                }
            }
            PushDefault(type.ElementType);
            AccessSlot(OpCode.STLOC, structTemplateSlot.Value);
            templateReadyTarget.Instruction = AddInstruction(OpCode.NOP);
        }

        EmitCreateMultiDimensionalArray(type.ElementType, lengthSlots, 0, structTemplateSlot);

        if (structTemplateSlot.HasValue)
            RemoveAnonymousVariable(structTemplateSlot.Value);

        for (int i = lengthSlots.Length - 1; i >= 0; i--)
            RemoveAnonymousVariable(lengthSlots[i]);
    }

    private void ConvertMultiDimensionalInitializer(SemanticModel model, IArrayTypeSymbol type, InitializerExpressionSyntax initializer, ArrayRankSpecifierSyntax? specifier = null)
    {
        int rank = type.Rank;
        int[] lengths = new int[rank];
        bool[] dimensionInitialized = new bool[rank];

        ValidateMultiDimensionalInitializer(initializer, rank, 0, lengths, dimensionInitialized);

        for (int i = 0; i < rank; i++)
        {
            if (!dimensionInitialized[i])
                lengths[i] = 0;
        }

        if (specifier is not null)
            EnsureDeclaredLengthsMatchInitializer(model, specifier, lengths);

        EmitMultiDimensionalInitializer(model, type.ElementType, initializer, 0, rank);
    }

    private void ValidateMultiDimensionalInitializer(InitializerExpressionSyntax initializer, int rank, int dimension, int[] lengths, bool[] dimensionInitialized)
    {
        if (dimension >= rank)
            throw new CompilationException(initializer, DiagnosticId.MultidimensionalArray, "Initializer nesting level exceeds the declared array rank.");

        int count = initializer.Expressions.Count;
        if (!dimensionInitialized[dimension])
        {
            lengths[dimension] = count;
            dimensionInitialized[dimension] = true;
        }
        else if (lengths[dimension] != count)
        {
            throw new CompilationException(initializer, DiagnosticId.MultidimensionalArray, $"Inconsistent initializer length detected for dimension {dimension}. Expected {lengths[dimension]}, but found {count}.");
        }

        if (dimension == rank - 1)
        {
            foreach (ExpressionSyntax expression in initializer.Expressions)
            {
                if (expression is InitializerExpressionSyntax nested)
                    throw new CompilationException(nested, DiagnosticId.MultidimensionalArray, "Too many nested initializers provided for the array rank.");
            }
            return;
        }

        foreach (ExpressionSyntax expression in initializer.Expressions)
        {
            if (expression is not InitializerExpressionSyntax nested)
                throw new CompilationException(expression, DiagnosticId.MultidimensionalArray, $"A nested initializer is required for dimension {dimension + 1}.");
            ValidateMultiDimensionalInitializer(nested, rank, dimension + 1, lengths, dimensionInitialized);
        }
    }

    private void EnsureDeclaredLengthsMatchInitializer(SemanticModel model, ArrayRankSpecifierSyntax specifier, int[] initializerLengths)
    {
        if (specifier.Sizes.Count != initializerLengths.Length)
            throw new CompilationException(specifier, DiagnosticId.MultidimensionalArray, "Rank specifier does not match the inferred initializer dimensions.");

        for (int i = 0; i < specifier.Sizes.Count; i++)
        {
            ExpressionSyntax sizeSyntax = specifier.Sizes[i];
            if (sizeSyntax.IsMissing || sizeSyntax is OmittedArraySizeExpressionSyntax)
                continue;

            Optional<object?> constant = model.GetConstantValue(sizeSyntax);
            if (!constant.HasValue)
                throw new CompilationException(sizeSyntax, DiagnosticId.MultidimensionalArray, "Array size expressions must be constant when an initializer is provided for a multi-dimensional array.");

            int declaredLength = System.Convert.ToInt32(constant.Value);
            if (declaredLength != initializerLengths[i])
                throw new CompilationException(sizeSyntax, DiagnosticId.MultidimensionalArray, $"Declared length {declaredLength} does not match initializer length {initializerLengths[i]} for dimension {i}.");
        }
    }

    private void EmitMultiDimensionalInitializer(SemanticModel model, ITypeSymbol elementType, InitializerExpressionSyntax initializer, int dimension, int totalRank)
    {
        if (dimension == totalRank - 1)
        {
            EmitOneDimensionalInitializer(model, elementType, initializer.Expressions);
            return;
        }

        EmitPackedItemsLeftToRight(
            initializer.Expressions.ToArray(),
            expression =>
            {
                if (expression is not InitializerExpressionSyntax nested)
                    throw new CompilationException(expression, DiagnosticId.MultidimensionalArray, "Internal error: initializer shape mismatch detected.");
                EmitMultiDimensionalInitializer(model, elementType, nested, dimension + 1, totalRank);
            },
            OpCode.PACK,
            expression => CanDeferExpressionEmission(model, expression));
    }

    private void EmitCreateMultiDimensionalArray(ITypeSymbol elementType, byte[] lengthSlots, int dimension, byte? structTemplateSlot)
    {
        var lengthSlot = lengthSlots[dimension];
        if (dimension == lengthSlots.Length - 1)
        {

            if (elementType.IsStructArray())
            {
                EmitCreateStructArray(elementType, lengthSlot, structTemplateSlot);
                return;
            }

            AccessSlot(OpCode.LDLOC, lengthSlot);
            if (elementType.SpecialType == SpecialType.System_Byte)
                AddInstruction(OpCode.NEWBUFFER);
            else if (elementType.SpecialType == SpecialType.System_String)
                AddInstruction(OpCode.NEWARRAY);
            else
                AddInstruction(new Instruction
                {
                    OpCode = OpCode.NEWARRAY_T,
                    Operand = new[] { (byte)elementType.GetStackItemType() }
                });
            return;
        }

        JumpTarget conditionTarget = new();
        JumpTarget bodyTarget = new();

        LdLoc(lengthSlot);
        NewArray(null);
        Push(0);
        JumpAlwaysLong(conditionTarget);

        bodyTarget.Instruction = Nop();
        Over();
        Over();
        EmitCreateMultiDimensionalArray(elementType, lengthSlots, dimension + 1, structTemplateSlot);
        SetItem();
        Inc();

        conditionTarget.Instruction = Dup();
        LdLoc(lengthSlot);
        Jump(OpCode.JMPLT_L, bodyTarget);
        Drop();
    }
}
