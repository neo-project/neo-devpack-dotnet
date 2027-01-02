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
        byte? Slot,
        ITypeSymbol? SpreadElementType = null,
        SpreadElementConversionPlan? ConversionPlan = null);

    private abstract record SpreadElementConversionPlan
    {
        public virtual bool HasSideEffects => false;
        public virtual bool ProducesFreshStruct => false;

        public sealed record Identity : SpreadElementConversionPlan
        {
            public static Identity Instance { get; } = new();
        }

        public sealed record UserDefined(
            IMethodSymbol Method,
            SpreadElementConversionPlan PreConversion,
            SpreadElementConversionPlan PostConversion) : SpreadElementConversionPlan
        {
            public override bool HasSideEffects => true;
            public override bool ProducesFreshStruct => PostConversion.ProducesFreshStruct;
        }

        public sealed record NullToEmptySpan(ITypeSymbol TargetSpanType) : SpreadElementConversionPlan;

        public sealed record Lifted(ITypeSymbol NullableSourceType, SpreadElementConversionPlan Inner) : SpreadElementConversionPlan
        {
            public override bool HasSideEffects => Inner.HasSideEffects;
            public override bool ProducesFreshStruct => Inner.ProducesFreshStruct;
        }

        public sealed record Tuple(
            INamedTypeSymbol SourceTupleType,
            SpreadElementConversionPlan[] ElementPlans) : SpreadElementConversionPlan
        {
            public override bool HasSideEffects => ElementPlans.Any(static p => p.HasSideEffects);
            public override bool ProducesFreshStruct => true;
        }
    }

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
        bool isSpanOfByte = typeSymbol.IsSpanOfByte();

        // Byte array and Span<byte> are lowered to Buffer in NeoVM; ReadOnlySpan<byte> is ByteString.
        if (IsArrayOfBytes(typeSymbol) || isReadOnlySpanOfByte || isSpanOfByte)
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
            ITypeSymbol targetElementType = typeSymbol switch
            {
                IArrayTypeSymbol { Rank: 1 } arrayTarget => arrayTarget.ElementType,
                INamedTypeSymbol namedTarget when namedTarget.IsFrameworkType("List", 1) || IsSpanType(namedTarget)
                    => namedTarget.TypeArguments[0],
                _ => throw CompilationException.UnsupportedSyntax(
                    expression,
                    $"Collection expression with spread elements is not supported for target type '{typeSymbol}'.")
            };

            ConvertGenericCollectionWithSpreads(model, expression, targetElementType);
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

        if (values.Any(p => !p.HasValue || p.Value is null))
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
            .Select(p =>
            {
                ExpressionSyntax elementExpression = ((ExpressionElementSyntax)p).Expression;
                SemanticModel elementModel = model.GetModelForNode(elementExpression);
                return elementModel.GetConversion(elementExpression).IsUserDefined
                    ? default
                    : elementModel.GetConstantValue(elementExpression);
            })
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
        ITypeSymbol byteType = model.Compilation.GetSpecialType(SpecialType.System_Byte);
        var items = new EvaluatedByteCollectionItem[expression.Elements.Count];
        bool[] hasLaterSideEffects = new bool[expression.Elements.Count];
        bool seenSideEffect = false;
        for (int i = expression.Elements.Count - 1; i >= 0; i--)
        {
            hasLaterSideEffects[i] = seenSideEffect;
            if (!seenSideEffect && ElementMayHaveSideEffects(model, expression.Elements[i], byteType))
                seenSideEffect = true;
        }

        int scalarCount = 0;

        for (int i = 0; i < expression.Elements.Count; i++)
        {
            CollectionElementSyntax element = expression.Elements[i];
            if (element is SpreadElementSyntax spreadElement)
            {
                ITypeSymbol spreadElementType = ValidateSpreadOperand(model, spreadElement, out bool requiresNullCheck, out bool supportsMemcpy);
                SpreadElementConversionPlan conversionPlan = PlanSpreadElementConversion(model, spreadElement, spreadElementType, byteType);
                if (conversionPlan is not SpreadElementConversionPlan.Identity)
                    supportsMemcpy = false;

                ConvertExpression(model, spreadElement.Expression);
                if (requiresNullCheck)
                    EmitSpreadNullCheck();

                bool hasLaterElements = i < expression.Elements.Count - 1;
                bool shouldSnapshot = hasLaterElements
                    && (hasLaterSideEffects[i] || conversionPlan.HasSideEffects)
                    && !spreadElement.Expression.IsKind(SyntaxKind.Utf8StringLiteralExpression);

                byte slot = AddAnonymousVariable();
                if (shouldSnapshot)
                {
                    if (supportsMemcpy)
                    {
                        EmitByteBufferSnapshot(slot);
                    }
                    else
                    {
                        EmitByteSpreadSnapshotWithLoop(model, slot, spreadElementType, conversionPlan);
                        supportsMemcpy = true;
                        conversionPlan = SpreadElementConversionPlan.Identity.Instance;
                    }
                }
                else
                {
                    AccessSlot(OpCode.STLOC, slot);
                }

                items[i] = new EvaluatedByteCollectionItem(true, supportsMemcpy, 0, slot, spreadElementType, conversionPlan);
            }
            else
            {
                ExpressionSyntax scalarExpression = ((ExpressionElementSyntax)element).Expression;
                scalarCount++;
                SemanticModel scalarModel = model.GetModelForNode(scalarExpression);
                Optional<object?> constant = scalarModel.GetConversion(scalarExpression).IsUserDefined
                    ? default
                    : scalarModel.GetConstantValue(scalarExpression);
                if (constant.HasValue && constant.Value is not null)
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
                EmitByteArraySpreadCopyLoop(
                    model,
                    resultSlot,
                    offsetSlot,
                    item.Slot!.Value,
                    loopLengthSlot.Value,
                    loopIndexSlot.Value,
                    item.SpreadElementType!,
                    item.ConversionPlan!);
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

    private void EmitByteBufferSnapshot(byte targetSlot)
    {
        EmitByteBufferCopy(targetSlot);
        AccessSlot(OpCode.STLOC, targetSlot);
    }

    private void EmitByteBufferCopy(byte sourceSlot)
    {
        AccessSlot(OpCode.STLOC, sourceSlot);
        AccessSlot(OpCode.LDLOC, sourceSlot);
        AddInstruction(OpCode.SIZE);
        AddInstruction(OpCode.NEWBUFFER);
        AddInstruction(OpCode.DUP);
        Push(0);
        AccessSlot(OpCode.LDLOC, sourceSlot);
        Push(0);
        AccessSlot(OpCode.LDLOC, sourceSlot);
        AddInstruction(OpCode.SIZE);
        AddInstruction(OpCode.MEMCPY);
    }

    private void EmitByteSpreadSnapshotWithLoop(
        SemanticModel model,
        byte targetSlot,
        ITypeSymbol spreadElementType,
        SpreadElementConversionPlan conversionPlan)
    {
        byte srcSlot = AddAnonymousVariable();
        byte lengthSlot = AddAnonymousVariable();
        byte indexSlot = AddAnonymousVariable();

        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, srcSlot);
        AddInstruction(OpCode.SIZE);
        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, lengthSlot);
        AddInstruction(OpCode.NEWBUFFER);
        AccessSlot(OpCode.STLOC, targetSlot);

        Push(0);
        AccessSlot(OpCode.STLOC, indexSlot);

        JumpTarget loopBody = new();
        JumpTarget loopCondition = new();
        Jump(OpCode.JMP_L, loopCondition);

        loopBody.Instruction = AccessSlot(OpCode.LDLOC, targetSlot);
        AccessSlot(OpCode.LDLOC, indexSlot);
        AccessSlot(OpCode.LDLOC, srcSlot);
        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.PICKITEM);
        EmitSpreadElementConversionPlan(model, spreadElementType, conversionPlan, copyResultStruct: false);
        AddInstruction(OpCode.SETITEM);

        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.INC);
        AccessSlot(OpCode.STLOC, indexSlot);

        loopCondition.Instruction = AccessSlot(OpCode.LDLOC, indexSlot);
        AccessSlot(OpCode.LDLOC, lengthSlot);
        Jump(OpCode.JMPLT_L, loopBody);

        RemoveAnonymousVariable(indexSlot);
        RemoveAnonymousVariable(lengthSlot);
        RemoveAnonymousVariable(srcSlot);
    }

    private void EmitByteArraySpreadCopyLoop(
        SemanticModel model,
        byte resultSlot,
        byte offsetSlot,
        byte spreadSlot,
        byte lengthSlot,
        byte indexSlot,
        ITypeSymbol spreadElementType,
        SpreadElementConversionPlan conversionPlan)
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
        EmitSpreadElementConversionPlan(model, spreadElementType, conversionPlan, copyResultStruct: false);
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
    private void ConvertGenericCollectionWithSpreads(
        SemanticModel model,
        CollectionExpressionSyntax expression,
        ITypeSymbol targetElementType)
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
                SpreadElementConversionPlan conversionPlan = PlanSpreadElementConversion(
                    model, spreadElement, spreadElementType, targetElementType);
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
                EmitSpreadElementConversionPlan(model, spreadElementType, conversionPlan, copyResultStruct: true);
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

    private bool TryGetSpreadOperandInfo(
        SemanticModel model,
        SpreadElementSyntax spreadElement,
        out ITypeSymbol spreadType,
        out ITypeSymbol? elementType,
        out bool requiresNullCheck,
        out bool supportsMemcpy)
    {
        spreadType = ResolveTypeParameters(model, model.GetTypeInfo(spreadElement.Expression).Type!);

        if (spreadType is IArrayTypeSymbol { Rank: 1 } arrayType)
        {
            requiresNullCheck = true;
            supportsMemcpy = arrayType.ElementType.SpecialType == SpecialType.System_Byte;
            elementType = arrayType.ElementType;
            return true;
        }

        if (spreadType is INamedTypeSymbol namedType)
        {
            if (namedType.IsFrameworkType("List", 1))
            {
                requiresNullCheck = true;
                supportsMemcpy = false;
                elementType = namedType.TypeArguments[0];
                return true;
            }

            if (namedType.IsReadOnlySpanOfByte() || namedType.IsSpanOfByte())
            {
                requiresNullCheck = false;
                supportsMemcpy = true;
                elementType = namedType.TypeArguments[0];
                return true;
            }

            if (IsSpanType(namedType))
            {
                requiresNullCheck = false;
                supportsMemcpy = false;
                elementType = namedType.TypeArguments[0];
                return true;
            }
        }

        elementType = null;
        requiresNullCheck = false;
        supportsMemcpy = false;
        return false;
    }

    private ITypeSymbol ValidateSpreadOperand(
        SemanticModel model,
        SpreadElementSyntax spreadElement,
        out bool requiresNullCheck,
        out bool supportsMemcpy)
    {
        if (TryGetSpreadOperandInfo(model, spreadElement, out ITypeSymbol spreadType, out ITypeSymbol? elementType, out requiresNullCheck, out supportsMemcpy))
            return elementType!;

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

    private bool ElementMayHaveSideEffects(SemanticModel model, CollectionElementSyntax element, ITypeSymbol targetElementType)
    {
        if (element is SpreadElementSyntax spreadElement)
        {
            if (ExpressionMayMutateState(model, spreadElement.Expression))
                return true;

            return TryGetSpreadOperandInfo(model, spreadElement, out _, out ITypeSymbol? spreadElementType, out _, out _)
                && PlanSpreadElementConversion(model, spreadElement, spreadElementType!, targetElementType).HasSideEffects;
        }

        return ExpressionMayMutateState(model, ((ExpressionElementSyntax)element).Expression);
    }

    private static bool ExpressionMayMutateState(SemanticModel model, ExpressionSyntax expression)
    {
        SemanticModel exprModel = model.GetModelForNode(expression);
        if (HasObservableEvaluationOrder(exprModel, expression))
            return true;

        foreach (CastExpressionSyntax cast in expression.DescendantNodesAndSelf(
            descendIntoChildren: static node => node is not LambdaExpressionSyntax and not AnonymousMethodExpressionSyntax)
            .OfType<CastExpressionSyntax>())
        {
            if (exprModel.GetSymbolInfo(cast).Symbol is IMethodSymbol method
                && !IsNoOpConversion(method)
                && IsDeclaredByCurrentCompilation(exprModel, method))
            {
                return true;
            }
        }

        return false;
    }

    private SpreadElementConversionPlan PlanSpreadElementConversion(
        SemanticModel model,
        SyntaxNode spreadElement,
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        bool allowUserDefined = true,
        Conversion? boundConversion = null)
    {
        sourceType = ResolveTypeParameters(model, sourceType);
        targetType = ResolveTypeParameters(model, targetType);

        if (SymbolEqualityComparer.Default.Equals(sourceType, targetType))
            return SpreadElementConversionPlan.Identity.Instance;

        SemanticModel spreadModel = model.GetModelForNode(spreadElement);
        Conversion conversion = boundConversion ?? spreadModel.Compilation.ClassifyConversion(sourceType, targetType);
        string elementKind = spreadElement is SpreadElementSyntax ? "Collection spread element" : "Tuple element";
        if (conversion.Exists && conversion.IsImplicit)
        {
            if (conversion.IsIdentity)
                return SpreadElementConversionPlan.Identity.Instance;

            if (targetType.IsSpanType())
            {
                if (sourceType.SpecialType == SpecialType.System_String)
                    throw CompilationException.UnsupportedSyntax(spreadElement, StringToReadOnlySpanCharNotSupportedMessage);

                if (sourceType is IArrayTypeSymbol)
                    return new SpreadElementConversionPlan.NullToEmptySpan(targetType);
            }

            if (allowUserDefined && conversion.IsUserDefined && conversion.MethodSymbol is IMethodSymbol method)
            {
                if (IsNoOpConversion(method) || IsBuiltInNoOpSpreadConversion(method))
                    return SpreadElementConversionPlan.Identity.Instance;

                if (!IsDeclaredByCurrentCompilation(spreadModel, method))
                {
                    throw CompilationException.UnsupportedSyntax(
                        spreadElement,
                        $"{elementKind} conversion '{method.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}' is not supported.");
                }

                ITypeSymbol parameterType = ResolveTypeParameters(model, method.Parameters[0].Type);
                ITypeSymbol returnType = ResolveTypeParameters(model, method.ReturnType);
                bool isLifted = IsNullableValueType(sourceType) && !IsNullableValueType(parameterType);
                ITypeSymbol preSourceType = isLifted ? GetNonNullableValueType(sourceType) : sourceType;
                ITypeSymbol postTargetType = isLifted && IsNullableValueType(targetType)
                    ? GetNonNullableValueType(targetType)
                    : targetType;

                SpreadElementConversionPlan prePlan = PlanSpreadElementConversion(
                    model, spreadElement, preSourceType, parameterType, allowUserDefined: false);
                SpreadElementConversionPlan postPlan = PlanSpreadElementConversion(
                    model, spreadElement, returnType, postTargetType, allowUserDefined: false);
                SpreadElementConversionPlan userDefinedPlan = new SpreadElementConversionPlan.UserDefined(method, prePlan, postPlan);
                return isLifted
                    ? new SpreadElementConversionPlan.Lifted(sourceType, userDefinedPlan)
                    : userDefinedPlan;
            }

            if (IsNullableValueType(targetType))
            {
                ITypeSymbol nonNullTarget = GetNonNullableValueType(targetType);
                if (IsNullableValueType(sourceType))
                {
                    SpreadElementConversionPlan inner = PlanSpreadElementConversion(
                        model, spreadElement, GetNonNullableValueType(sourceType), nonNullTarget, allowUserDefined);
                    return inner is SpreadElementConversionPlan.Identity
                        ? inner
                        : new SpreadElementConversionPlan.Lifted(sourceType, inner);
                }

                return PlanSpreadElementConversion(model, spreadElement, sourceType, nonNullTarget, allowUserDefined);
            }

            if (conversion.IsTupleConversion
                && sourceType is INamedTypeSymbol { IsTupleType: true } sourceTuple
                && targetType is INamedTypeSymbol { IsTupleType: true } targetTuple
                && sourceTuple.TupleElements.Length == targetTuple.TupleElements.Length)
            {
                var elementPlans = new SpreadElementConversionPlan[sourceTuple.TupleElements.Length];
                bool anyConversion = false;
                for (int i = 0; i < elementPlans.Length; i++)
                {
                    elementPlans[i] = PlanSpreadElementConversion(
                        model,
                        spreadElement,
                        sourceTuple.TupleElements[i].Type,
                        targetTuple.TupleElements[i].Type);
                    if (elementPlans[i] is not SpreadElementConversionPlan.Identity)
                        anyConversion = true;
                }

                return anyConversion
                    ? new SpreadElementConversionPlan.Tuple(sourceTuple, elementPlans)
                    : SpreadElementConversionPlan.Identity.Instance;
            }

            if (conversion.IsNumeric || conversion.IsReference || conversion.IsBoxing || conversion.IsEnumeration)
                return SpreadElementConversionPlan.Identity.Instance;
        }

        throw CompilationException.UnsupportedSyntax(
            spreadElement,
            $"{elementKind} conversion from '{sourceType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}' to '{targetType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}' is not supported.");
    }

    private static bool IsBuiltInNoOpSpreadConversion(IMethodSymbol method)
    {
        return method.Parameters.Length == 1
            && method.ContainingType.ToDisplayString() == "System.Numerics.BigInteger"
            && method.ReturnType.ToDisplayString() == "System.Numerics.BigInteger"
            && method.Parameters[0].Type.SpecialType is
                SpecialType.System_Byte or SpecialType.System_SByte or
                SpecialType.System_Int16 or SpecialType.System_UInt16 or
                SpecialType.System_Int32 or SpecialType.System_UInt32 or
                SpecialType.System_Int64 or SpecialType.System_UInt64;
    }

    private void EmitSpreadElementConversionPlan(
        SemanticModel model,
        ITypeSymbol sourceType,
        SpreadElementConversionPlan plan,
        bool copyResultStruct)
    {
        switch (plan)
        {
            case SpreadElementConversionPlan.Identity:
                if (copyResultStruct)
                    EmitStructCopyForType(sourceType);
                break;

            case SpreadElementConversionPlan.NullToEmptySpan spanPlan:
                EmitNullToEmptySpan(spanPlan.TargetSpanType);
                break;

            case SpreadElementConversionPlan.Lifted liftedPlan:
                ITypeSymbol nonNullSource = GetNonNullableValueType(liftedPlan.NullableSourceType);
                EmitLiftedUnaryOperation(
                    liftedPlan.NullableSourceType,
                    () => EmitSpreadElementConversionPlan(model, nonNullSource, liftedPlan.Inner, copyResultStruct));
                break;

            case SpreadElementConversionPlan.UserDefined userDefinedPlan:
                ITypeSymbol parameterType = ResolveTypeParameters(model, userDefinedPlan.Method.Parameters[0].Type);
                EmitSpreadElementConversionPlan(model, sourceType, userDefinedPlan.PreConversion, copyResultStruct: false);
                ITypeSymbol paramValueType = GetNonNullableValueType(parameterType);
                if (paramValueType.IsStructArray() && !userDefinedPlan.PreConversion.ProducesFreshStruct)
                    EmitLiftedUnaryOperation(parameterType, () => CopyStructValue(paramValueType));
                EmitCall(_context.ConvertMethod(model, userDefinedPlan.Method));
                ITypeSymbol returnType = ResolveTypeParameters(model, userDefinedPlan.Method.ReturnType);
                EmitSpreadElementConversionPlan(model, returnType, userDefinedPlan.PostConversion, copyResultStruct);
                break;

            case SpreadElementConversionPlan.Tuple tuplePlan:
                byte srcSlot = AddAnonymousVariable();
                AccessSlot(OpCode.STLOC, srcSlot);
                Push(tuplePlan.ElementPlans.Length);
                AddInstruction(OpCode.NEWSTRUCT);
                for (int i = 0; i < tuplePlan.ElementPlans.Length; i++)
                {
                    AddInstruction(OpCode.DUP);
                    Push(i);
                    AccessSlot(OpCode.LDLOC, srcSlot);
                    Push(i);
                    AddInstruction(OpCode.PICKITEM);
                    EmitSpreadElementConversionPlan(
                        model,
                        tuplePlan.SourceTupleType.TupleElements[i].Type,
                        tuplePlan.ElementPlans[i],
                        copyResultStruct: true);
                    AddInstruction(OpCode.SETITEM);
                }
                RemoveAnonymousVariable(srcSlot);
                break;
        }
    }

    private void EmitStructCopyForType(ITypeSymbol type)
    {
        ITypeSymbol underlying = GetNonNullableValueType(type);
        if (underlying.IsStructArray())
            EmitLiftedUnaryOperation(type, () => CopyStructValue(underlying));
    }
}
