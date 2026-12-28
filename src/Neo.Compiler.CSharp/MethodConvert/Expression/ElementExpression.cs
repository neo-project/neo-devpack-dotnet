// Copyright (C) 2015-2026 The Neo Project.
//
// ElementExpression.cs file belongs to the neo project and is free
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
using Neo.VM;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// This method converts an array element or indexer access ([]) expression to OpCodes.
    /// An array element or indexer access ([]) expression accesses a single element in an array or a collection.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about element access expression.</param>
    /// <param name="expression">The syntax representation of the element access expression statement being converted.</param>
    /// <remarks>
    /// If the accessed element is a property, the method calls the property's getter.
    /// Arrays of any rank are supported: the compiler drills through each index and emits the necessary PICKITEM calls.
    /// </remarks>
    /// <example>
    /// The following example demonstrates how to access array elements:
    /// <code>
    /// var array = new byte[8];
    /// var sum = 0;
    /// for (var i = 0; i< 8; i++)
    /// {
    ///     sum += array[i];
    /// }
    /// Runtime.Log(sum.ToString());
    /// </code>
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/member-access-operators#indexer-operator-">Indexer operator []</seealso>
    private void ConvertElementAccessExpression(SemanticModel model, ElementAccessExpressionSyntax expression)
    {
        if (model.GetSymbolInfo(expression).Symbol is IPropertySymbol property)
        {
            if (property.GetMethod is not null &&
                property.ContainingType.SpecialType != SpecialType.System_String &&
                !property.ContainingType.IsReadOnlySpanOfByte() &&
                !HasDeclarativeLowering(property.GetMethod) &&
                expression.ArgumentList.Arguments.Count == 1 &&
                model.GetOperation(expression) is IImplicitIndexerReferenceOperation)
            {
                ConvertExpression(model, expression.Expression);
                ConvertExpression(model, expression.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.SWAP);
                CallMethodWithConvention(model, property.GetMethod, CallingConvention.Cdecl, receiverType: model.GetTypeInfo(expression.Expression).Type);
                return;
            }
            CallMethodWithInstanceExpression(model, property.GetMethod!, expression.Expression, expression.ArgumentList.Arguments.ToArray());
        }
        else
        {
            ITypeSymbol receiverType = ResolveTypeParameters(model, model.GetTypeInfo(expression.Expression).Type!);
            if (receiverType is IArrayTypeSymbol { Rank: > 1 } arrayType)
            {
                EnsureMultiDimensionalArguments(expression.ArgumentList.Arguments, arrayType.Rank, expression.ArgumentList);
                ConvertExpression(model, expression.Expression);
                EmitArrayDimensionNavigation(model, expression.ArgumentList.Arguments, arrayType.Rank);
            }
            else
            {
                if (expression.ArgumentList.Arguments.Count != 1)
                    throw new CompilationException(expression.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {expression.ArgumentList.Arguments}");
                if (UnwrapParentheses(expression.ArgumentList.Arguments[0].Expression) is RangeExpressionSyntax constantRange &&
                    TryEmitConstantStringRange(model, expression.Expression, constantRange))
                    return;
                ConvertExpression(model, expression.Expression);
                ConvertIndexOrRange(model, receiverType, expression.ArgumentList.Arguments[0].Expression);
            }
        }
    }

    /// <summary>
    /// Further conversion of the ?[] statement in the <see cref="ConvertConditionalAccessExpression"/> method
    /// </summary>
    /// <param name="model">The semantic model providing context and information about element binding expression.</param>
    /// <param name="expression">The syntax representation of the element binding expression statement being converted.</param>
    /// <example>
    /// <code>
    /// var a = Ledger.GetBlock(10000);
    /// var b = Ledger.GetBlock(10001);
    /// var array = new[] { a, b };
    /// var firstItem = array?[0];
    /// Runtime.Log(firstItem?.Timestamp.ToString());
    /// </code>
    /// </example>
    private void ConvertElementBindingExpression(SemanticModel model, ElementBindingExpressionSyntax expression)
    {
        if (model.GetSymbolInfo(expression).Symbol is IPropertySymbol property)
        {
            CallInstanceMethod(
                model,
                property.GetMethod!,
                instanceOnStack: true,
                expression.ArgumentList.Arguments.ToArray(),
                receiverType: TryGetConditionalAccessReceiverType(model, expression));
            return;
        }

        ITypeSymbol? conditionalReceiverType = TryGetConditionalAccessReceiverType(model, expression);
        ITypeSymbol receiverType = ResolveTypeParameters(model, conditionalReceiverType ?? model.GetTypeInfo(expression).Type!);
        if (receiverType is IArrayTypeSymbol { Rank: > 1 } arrayType)
        {
            EnsureMultiDimensionalArguments(expression.ArgumentList.Arguments, arrayType.Rank, expression.ArgumentList);
            EmitArrayDimensionNavigation(model, expression.ArgumentList.Arguments, arrayType.Rank);
        }
        else
        {
            if (expression.ArgumentList.Arguments.Count != 1)
                throw new CompilationException(expression.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {expression.ArgumentList.Arguments}");
            ConvertIndexOrRange(model, receiverType, expression.ArgumentList.Arguments[0].Expression);
        }
    }

    /// <summary>
    /// This method converts an index or range expression to OpCodes.
    /// An index or range expression specifies the index or range of elements to access in an array or a collection.
    /// </summary>
    /// <param name="model">The semantic model providing contextual information for the expression.</param>
    /// <param name="type">The type symbol of the array or collection being accessed.</param>
    /// <param name="indexOrRange">The expression representing the index or range.</param>
    /// <exception cref="CompilationException">Only one-dimensional array and string types support range access,
    /// otherwise, an exception is thrown.
    /// </exception>
    /// <example>
    /// The following code is an example of an index or range selector in a collective:
    /// <code>
    /// byte[] oneThroughTen = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
    /// var a = oneThroughTen[..];
    /// var b = oneThroughTen[..3];
    /// var c = oneThroughTen[2..];
    /// var d = oneThroughTen[3..5];
    /// var e = oneThroughTen[^2..];
    /// var f = oneThroughTen[..^3];
    /// var g = oneThroughTen[3..^4];
    /// var h = oneThroughTen[^4..^2];
    /// var i = oneThroughTen[0];
    /// </code>
    /// result:
    /// a: 1, 2, 3, 4, 5, 6, 7, 8, 9, 10
    /// b: 1, 2, 3
    /// c: 3, 4, 5, 6, 7, 8, 9, 10
    /// d: 4, 5
    /// e: 9, 10
    /// f: 1, 2, 3, 4, 5, 6, 7
    /// g: 4, 5, 6
    /// h: 7, 8
    /// i: 1
    /// </example>
    /// <remarks>
    /// If the expression is a range, it calculates the start and end indices and extracts the relevant sub-array or sub-collection.
    /// If the expression is an index, it generates OpCodes to fetch the element at the specified index.
    /// </remarks>
    private void ConvertIndexOrRange(SemanticModel model, ITypeSymbol type, ExpressionSyntax indexOrRange)
    {
        if (UnwrapParentheses(indexOrRange) is RangeExpressionSyntax range)
        {
            bool isByteArray = type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte };
            bool isString = type.SpecialType == SpecialType.System_String;
            if (!isByteArray && !isString)
            {
                if (type is IArrayTypeSymbol { Rank: 1 } arrayType)
                {
                    ConvertArrayRange(model, arrayType, range);
                    return;
                }

                throw new CompilationException(
                    indexOrRange,
                    DiagnosticId.ArrayRange,
                    $"Range access is not supported for '{type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}'. Use ranges only with one-dimensional array or string receivers.");
            }

            ExpressionSyntax? left = range.LeftOperand;
            ExpressionSyntax? right = range.RightOperand;
            PrefixUnaryExpressionSyntax? leftFromEnd = GetFromEndRangePrefix(left);
            PrefixUnaryExpressionSyntax? rightFromEnd = GetFromEndRangePrefix(right);
            bool leftAbsolute = IsAbsoluteRangeEndpoint(model, left);
            bool rightAbsolute = IsAbsoluteRangeEndpoint(model, right);
            bool resultIsString = false;
            if (left is null)
            {
                if (right is null) // v[..]
                {
                    if (type.SpecialType == SpecialType.System_String)
                    {
                        // A string is immutable, so a full-range slice can reuse the receiver.
                        JumpTarget nonNullTarget = new();
                        Dup();
                        IsNull();
                        JumpIfFalse(nonNullTarget);
                        Throw();
                        nonNullTarget.Instruction = Nop();
                        resultIsString = true;
                    }
                    else
                    {
                        Dup();
                        Size();
                        Left(null);
                    }
                }
                else if (rightAbsolute) // v[..x]
                {
                    ConvertRangeEndpointValue(model, right);
                    ValidateRangeSliceEndUpper();
                    Left(null);
                }
                else if (rightFromEnd is not null) // v[..^x]
                {
                    ConvertFromEndRangeDistance(model, rightFromEnd);
                    Over();
                    Size();
                    Swap();
                    Sub();
                    ValidateRangeSliceValueNonNegative();
                    Left(null);
                }
                else  // v[..expr]
                {
                    ConvertRangeEndpointValue(model, range.RightOperand!);
                    ResolveRangeEndpointOffset(receiverDepth: 1);
                    ValidateRangeSliceEnd();
                    Left(null);
                }
            }
            else if (right is null)
            {
                if (leftFromEnd is not null) // v[^x..]
                {
                    ConvertFromEndRangeDistance(model, leftFromEnd);
                    ValidateRangeSliceEndUpper();
                    Right(null);
                }
                else if (leftAbsolute) // v[x..]
                {
                    ConvertRangeEndpointValue(model, left);
                    EmitRightSliceFromAbsoluteStart();
                }
                else // v[expr..]
                {
                    EmitGeneralRange(model, left, null);
                }
            }
            else if (leftAbsolute && rightAbsolute) // v[x..y]
            {
                ConvertRangeEndpointValue(model, left);
                ConvertRangeEndpointValue(model, right);
                ValidateAbsoluteRangeSliceBounds(model, left, right);
                Over();
                Sub();
                SubStr();
            }
            else
            {
                EmitGeneralRange(model, left, right);
            }

            if (isString && !resultIsString)
                ChangeType(VM.Types.StackItemType.ByteString);
        }
        else
        {
            ConvertExpression(model, indexOrRange);
            AddInstruction(OpCode.PICKITEM);
        }
    }

    private void ConvertArrayRange(SemanticModel model, IArrayTypeSymbol arrayType, RangeExpressionSyntax range)
    {
        using var tempScope = PreserveAnonymousVariables();
        byte srcSlot = AddAnonymousVariable();
        byte countSlot = AddAnonymousVariable();

        // Entry stack: [src]
        StLoc(srcSlot);

        ExpressionSyntax? left = range.LeftOperand;
        ExpressionSyntax? right = range.RightOperand;
        byte startSlot = left is not null ? AddAnonymousVariable() : default;

        // Evaluate start then end before checking the receiver for null, matching C# evaluation order.
        if (left is not null)
        {
            ConvertRangeEndpointValue(model, left);
            StLoc(startSlot);
        }

        if (right is not null)
        {
            ConvertRangeEndpointValue(model, right);
            StLoc(countSlot);
        }

        JumpTarget nonNullTarget = new();
        LdLoc(srcSlot);
        IsNull();
        JumpIfFalse(nonNullTarget);
        ThrowNullRangeReceiver();
        nonNullTarget.Instruction = Nop();

        if (left is null && right is null)
        {
            LdLoc(srcSlot);
            Size();
            StLoc(countSlot);
        }
        else if (left is null)
        {
            byte srcLenSlot = AddAnonymousVariable();
            LdLoc(srcSlot);
            Size();
            StLoc(srcLenSlot);

            bool rightAbsolute = IsAbsoluteRangeEndpoint(model, right);
            if (!rightAbsolute)
                EmitResolveEncodedEndpointSlot(countSlot, srcLenSlot);

            JumpTarget inBoundsTarget = new();
            if (!rightAbsolute)
            {
                JumpTarget throwTarget = new();
                LdLoc(countSlot);
                Push(0);
                JumpIfLess(throwTarget);
                LdLoc(countSlot);
                LdLoc(srcLenSlot);
                JumpIfLessOrEqual(inBoundsTarget);
                throwTarget.Instruction = Nop();
                ThrowInvalidRangeSlice();
            }
            else
            {
                LdLoc(countSlot);
                LdLoc(srcLenSlot);
                JumpIfLessOrEqual(inBoundsTarget);
                ThrowInvalidRangeSlice();
            }
            inBoundsTarget.Instruction = Nop();
        }
        else if (right is null)
        {
            byte srcLenSlot = AddAnonymousVariable();
            LdLoc(srcSlot);
            Size();
            StLoc(srcLenSlot);

            bool leftAbsolute = IsAbsoluteRangeEndpoint(model, left);
            if (!leftAbsolute)
                EmitResolveEncodedEndpointSlot(startSlot, srcLenSlot);

            JumpTarget inBoundsTarget = new();
            if (!leftAbsolute)
            {
                JumpTarget throwTarget = new();
                LdLoc(startSlot);
                Push(0);
                JumpIfLess(throwTarget);
                LdLoc(startSlot);
                LdLoc(srcLenSlot);
                JumpIfLessOrEqual(inBoundsTarget);
                throwTarget.Instruction = Nop();
                ThrowInvalidRangeSlice();
            }
            else
            {
                LdLoc(startSlot);
                LdLoc(srcLenSlot);
                JumpIfLessOrEqual(inBoundsTarget);
                ThrowInvalidRangeSlice();
            }
            inBoundsTarget.Instruction = Nop();

            LdLoc(srcLenSlot);
            LdLoc(startSlot);
            Sub();
            StLoc(countSlot);
        }
        else
        {
            byte srcLenSlot = AddAnonymousVariable();
            LdLoc(srcSlot);
            Size();
            StLoc(srcLenSlot);

            bool leftAbsolute = IsAbsoluteRangeEndpoint(model, left);
            bool rightAbsolute = IsAbsoluteRangeEndpoint(model, right);
            if (!leftAbsolute)
                EmitResolveEncodedEndpointSlot(startSlot, srcLenSlot);
            if (!rightAbsolute)
                EmitResolveEncodedEndpointSlot(countSlot, srcLenSlot);

            JumpTarget throwTarget = new();
            JumpTarget inBoundsTarget = new();
            if (!leftAbsolute)
            {
                LdLoc(startSlot);
                Push(0);
                JumpIfLess(throwTarget);
            }
            LdLoc(startSlot);
            LdLoc(countSlot);
            JumpIfGreater(throwTarget);
            LdLoc(countSlot);
            LdLoc(srcLenSlot);
            JumpIfLessOrEqual(inBoundsTarget);
            throwTarget.Instruction = Nop();
            ThrowInvalidRangeSlice();
            inBoundsTarget.Instruction = Nop();

            LdLoc(countSlot);
            LdLoc(startSlot);
            Sub();
            StLoc(countSlot);
        }

        ITypeSymbol elementType = arrayType.ElementType;
        ITypeSymbol underlyingElementType = GetNonNullableValueType(elementType);
        bool copyStructElement = underlyingElementType.IsStructArray();

        JumpTarget conditionTarget = new();
        JumpTarget bodyTarget = new();

        LdLoc(countSlot);
        NewArray(null);
        Push(0);
        JumpAlways(conditionTarget);

        bodyTarget.Instruction = Over(); // [dst, i, dst]
        Over();                          // [dst, i, dst, i]
        LdLoc(srcSlot);                  // [dst, i, dst, i, src]
        Over();                          // [dst, i, dst, i, src, i]
        if (left is not null)
        {
            LdLoc(startSlot);            // [dst, i, dst, i, src, i, start]
            Add();                       // [dst, i, dst, i, src, i + start]
        }
        PickItem();                      // [dst, i, dst, i, element]
        if (copyStructElement)
            EmitLiftedUnaryOperation(elementType, () => CopyStructValue(underlyingElementType));
        SetItem();                       // [dst, i]
        Inc();                           // [dst, i + 1]
        conditionTarget.Instruction = Dup(); // [dst, i, i]
        LdLoc(countSlot);                // [dst, i, i, count]
        JumpIfLess(bodyTarget);          // [dst, i]
        Drop();                          // [dst]
    }

    private void EmitResolveEncodedEndpointSlot(byte endpointSlot, byte srcLenSlot)
    {
        JumpTarget doneTarget = new();
        LdLoc(endpointSlot);
        Push(0);
        JumpIfGreaterOrEqual(doneTarget);
        LdLoc(srcLenSlot);
        LdLoc(endpointSlot);
        Add();
        Inc();
        StLoc(endpointSlot);
        doneTarget.Instruction = Nop();
    }

    private void ThrowNullRangeReceiver()
    {
        RestoreMethodStackDepth();
        Push("Null reference");
        Throw();
    }

    private void EmitGeneralRange(SemanticModel model, ExpressionSyntax left, ExpressionSyntax? right)
    {
        ConvertRangeEndpointValue(model, left);
        if (right is null)
        {
            Over();
            Size();
        }
        else
        {
            ConvertRangeEndpointValue(model, right);
        }

        // Decode from-end values only after both endpoint expressions have run.
        if (right is not null) ResolveRangeEndpointOffset(receiverDepth: 2);
        Swap();
        ResolveRangeEndpointOffset(receiverDepth: 2);
        Swap();
        ValidateRangeSliceBounds();
        Over();
        Sub();
        SubStr();
    }

    private bool TryEmitConstantStringRange(SemanticModel model, ExpressionSyntax receiverExpression, RangeExpressionSyntax range)
    {
        if (model.GetTypeInfo(receiverExpression).Type?.SpecialType != SpecialType.System_String ||
            model.GetConstantValue(receiverExpression) is not { HasValue: true, Value: string receiver })
        {
            return false;
        }
        byte[] bytes;
        try
        {
            bytes = Utility.StrictUTF8.GetBytes(receiver);
        }
        catch (EncoderFallbackException)
        {
            return false;
        }

        if (!TryResolveConstantRangeOffset(model, range.LeftOperand, bytes.Length, omittedValue: 0, out int start) ||
            !TryResolveConstantRangeOffset(model, range.RightOperand, bytes.Length, omittedValue: bytes.Length, out int end) ||
            start < 0 || start > end || end > bytes.Length)
        {
            return false;
        }

        try
        {
            Push(Utility.StrictUTF8.GetString(bytes, start, end - start));
            return true;
        }
        catch (DecoderFallbackException)
        {
            // A byte-aligned slice can split a UTF-8 sequence. Keep runtime semantics in that case.
            return false;
        }
    }

    private bool TryResolveConstantRangeOffset(SemanticModel model, ExpressionSyntax? endpoint, int length, int omittedValue, out int offset)
    {
        if (endpoint is null)
        {
            offset = omittedValue;
            return true;
        }

        PrefixUnaryExpressionSyntax? fromEnd = GetFromEndRangePrefix(endpoint);
        ExpressionSyntax value = fromEnd is null ? UnwrapParentheses(endpoint) : fromEnd.Operand;

        if (IsSystemIndexType(model.GetTypeInfo(value).Type) || !TryGetIntegerConstant(model, value, out BigInteger constant))
        {
            offset = default;
            return false;
        }

        BigInteger resolved = fromEnd is null ? constant : length - constant;
        if (resolved < int.MinValue || resolved > int.MaxValue)
        {
            offset = default;
            return false;
        }
        offset = (int)resolved;
        return true;
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;
        return expression;
    }

    private static PrefixUnaryExpressionSyntax? GetFromEndRangePrefix(ExpressionSyntax? endpoint)
    {
        if (endpoint is null) return null;
        ExpressionSyntax value = UnwrapParentheses(endpoint);
        return value is PrefixUnaryExpressionSyntax prefix &&
            prefix.OperatorToken.IsKind(SyntaxKind.CaretToken) ? prefix : null;
    }

    private static bool IsAbsoluteRangeEndpoint(SemanticModel model, ExpressionSyntax? endpoint)
        => endpoint is not null && !IsSystemIndexType(model.GetTypeInfo(UnwrapParentheses(endpoint)).Type);

    private void ConvertFromEndRangeDistance(SemanticModel model, PrefixUnaryExpressionSyntax prefix)
    {
        ConvertExpression(model, prefix.Operand);
        if (!IsKnownNonNegativeRangeEndpointValue(model, prefix.Operand))
            ValidateRangeEndpointValue();
    }

    private void ConvertRangeEndpointValue(SemanticModel model, ExpressionSyntax endpoint)
    {
        ExpressionSyntax value = UnwrapParentheses(endpoint);
        if (value is ThrowExpressionSyntax)
        {
            ConvertExpression(model, value);
            return;
        }

        TypeInfo typeInfo = model.GetTypeInfo(value);
        if (IsSystemIndexType(typeInfo.ConvertedType) &&
            !IsSystemIndexType(typeInfo.Type) &&
            !IsSupportedRangeIndexConversion(model.GetConversion(value)))
            ThrowUnsupportedRangeIndexExpression(value);

        switch (value)
        {
            case PrefixUnaryExpressionSyntax prefix when prefix.OperatorToken.IsKind(SyntaxKind.CaretToken):
                if (TryGetIntegerConstant(model, prefix.Operand, out BigInteger distance) && distance >= 0)
                {
                    Push(-distance - 1);
                    return;
                }

                ConvertExpression(model, prefix.Operand);
                ValidateRangeEndpointValue();
                // Encode ^n as -(n + 1), reserving nonnegative values for from-start indices.
                AddInstruction(OpCode.INC);
                AddInstruction(OpCode.NEGATE);
                return;
            case CastExpressionSyntax cast when
                IsSystemIndexType(model.GetTypeInfo(cast.Type).Type) &&
                IsSystemIndexType(model.GetTypeInfo(cast.Expression).Type):
                ConvertRangeEndpointValue(model, cast.Expression);
                return;
            case PostfixUnaryExpressionSyntax postfix when
                postfix.OperatorToken.IsKind(SyntaxKind.ExclamationToken):
                ConvertRangeEndpointValue(model, postfix.Operand);
                return;
            case ConditionalExpressionSyntax conditional:
                ConvertRangeConditionalEndpoint(model, conditional);
                return;
            case CheckedExpressionSyntax checkedExpression:
                _checkedStack.Push(checkedExpression.Keyword.IsKind(SyntaxKind.CheckedKeyword));
                try
                {
                    ConvertRangeEndpointValue(model, checkedExpression.Expression);
                }
                finally
                {
                    _checkedStack.Pop();
                }
                return;
            case SwitchExpressionSyntax switchExpression:
                ConvertRangeSwitchEndpoint(model, switchExpression);
                return;
        }

        if (IsSystemIndexType(typeInfo.Type)) ThrowUnsupportedRangeIndexExpression(value);

        ConvertExpression(model, value);
        if (!IsKnownNonNegativeRangeEndpointValue(model, value)) ValidateRangeEndpointValue();
    }

    private static bool IsSystemIndexType(ITypeSymbol? type)
        => type is INamedTypeSymbol { Name: "Index" } && type.ContainingNamespace.ToDisplayString() == "System";

    private static bool IsSupportedRangeIndexConversion(Conversion conversion)
    {
        IMethodSymbol? method = conversion.MethodSymbol;
        return conversion.IsImplicit && conversion.IsUserDefined &&
            method is not null && method.Name == "op_Implicit" &&
            method.Parameters.Length == 1 &&
            method.Parameters[0].Type.SpecialType == SpecialType.System_Int32 &&
            IsSystemIndexType(method.ContainingType) &&
            IsSystemIndexType(method.ReturnType);
    }

    private static void ThrowUnsupportedRangeIndexExpression(ExpressionSyntax expression)
        => throw new CompilationException(expression, DiagnosticId.SyntaxNotSupported,
            "This System.Index expression cannot be lowered safely. Use an int endpoint or inline the ^ expression in the range.");

    private void ConvertRangeConditionalEndpoint(SemanticModel model, ConditionalExpressionSyntax expression)
    {
        JumpTarget falseTarget = new();
        JumpTarget endTarget = new();
        ConvertExpression(model, expression.Condition);
        Jump(OpCode.JMPIFNOT_L, falseTarget);
        ConvertRangeEndpointValue(model, expression.WhenTrue);
        Jump(OpCode.JMP_L, endTarget);
        falseTarget.Instruction = AddInstruction(OpCode.NOP);
        ConvertRangeEndpointValue(model, expression.WhenFalse);
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertRangeSwitchEndpoint(SemanticModel model, SwitchExpressionSyntax expression)
    {
        var arms = expression.Arms.Select(p => (p, new JumpTarget())).ToArray();
        JumpTarget breakTarget = new();
        byte anonymousIndex = AddAnonymousVariable();
        ConvertExpression(model, expression.GoverningExpression);
        AccessSlot(OpCode.STLOC, anonymousIndex);
        foreach (var (arm, nextTarget) in arms)
        {
            ConvertPattern(model, arm.Pattern, anonymousIndex);
            Jump(OpCode.JMPIFNOT_L, nextTarget);
            if (arm.WhenClause is not null)
            {
                ConvertExpression(model, arm.WhenClause.Condition);
                Jump(OpCode.JMPIFNOT_L, nextTarget);
            }
            ConvertRangeEndpointValue(model, arm.Expression);
            Jump(OpCode.JMP_L, breakTarget);
            nextTarget.Instruction = AddInstruction(OpCode.NOP);
        }
        Push("No switch arm matched.");
        AddInstruction(OpCode.THROW);
        breakTarget.Instruction = AddInstruction(OpCode.NOP);
        RemoveAnonymousVariable(anonymousIndex);
    }

    private void ValidateRangeEndpointValue()
    {
        JumpTarget nonNegativeTarget = new();
        AddInstruction(OpCode.DUP);
        Push(0);
        JumpIfGreaterOrEqual(nonNegativeTarget);
        Throw();
        nonNegativeTarget.Instruction = Nop();
    }

    private bool IsKnownNonNegativeRangeEndpointValue(SemanticModel model, ExpressionSyntax expression)
        => TryGetIntegerConstant(model, UnwrapParentheses(expression), out BigInteger constant) && constant >= 0;

    // [receiver, end]: 0 <= end <= receiver length.
    private void ValidateRangeSliceEndUpper()
    {
        JumpTarget inBoundsTarget = new();
        Dup();
        Pick(2);
        Size();
        JumpIfLessOrEqual(inBoundsTarget);
        ThrowInvalidRangeSlice();
        inBoundsTarget.Instruction = Nop();
    }

    // [receiver, offset]: offset is non-negative.
    private void ValidateRangeSliceValueNonNegative()
    {
        JumpTarget nonNegativeTarget = new();
        Dup();
        Push(0);
        JumpIfGreaterOrEqual(nonNegativeTarget);
        ThrowInvalidRangeSlice();
        nonNegativeTarget.Instruction = Nop();
    }

    // [receiver, start]: emit a RIGHT slice of length receiver.Length - start.
    private void EmitRightSliceFromAbsoluteStart()
    {
        Over();
        Size();

        JumpTarget inBoundsTarget = new();
        Over();
        Over();
        JumpIfLessOrEqual(inBoundsTarget);
        ThrowInvalidRangeSlice();

        inBoundsTarget.Instruction = Nop();
        Swap();
        Sub();
        Right(null);
    }

    // [receiver, start, end]: endpoints are already known to be non-negative.
    private void ValidateAbsoluteRangeSliceBounds(SemanticModel model, ExpressionSyntax left, ExpressionSyntax right)
    {
        bool knownOrdered =
            TryGetIntegerConstant(model, UnwrapParentheses(left), out BigInteger leftConstant) &&
            TryGetIntegerConstant(model, UnwrapParentheses(right), out BigInteger rightConstant) &&
            leftConstant <= rightConstant;
        JumpTarget throwTarget = new();
        if (!knownOrdered)
        {
            Over();
            Over();
            JumpIfGreater(throwTarget);
        }

        JumpTarget inBoundsTarget = new();
        Dup();
        Pick(3);
        Size();
        JumpIfLessOrEqual(inBoundsTarget);
        throwTarget.Instruction = Nop();
        ThrowInvalidRangeSlice();
        inBoundsTarget.Instruction = Nop();
    }

    // [receiver, end]: keep both operands for LEFT/RIGHT after the checks.
    private void ValidateRangeSliceEnd()
    {
        JumpTarget throwTarget = new();
        Dup();
        Push(0);
        JumpIfLess(throwTarget);

        JumpTarget inBoundsTarget = new();
        Dup();
        Pick(2);
        Size();
        JumpIfLessOrEqual(inBoundsTarget);
        throwTarget.Instruction = Nop();
        ThrowInvalidRangeSlice();
        inBoundsTarget.Instruction = Nop();
    }

    // [receiver, start, end]: 0 <= start <= end <= receiver length.
    private void ValidateRangeSliceBounds()
    {
        JumpTarget throwTarget = new();
        Over();
        Push(0);
        JumpIfLess(throwTarget);

        Over();
        Over();
        JumpIfGreater(throwTarget);

        JumpTarget inBoundsTarget = new();
        Dup();
        Pick(3);
        Size();
        JumpIfLessOrEqual(inBoundsTarget);
        throwTarget.Instruction = Nop();
        ThrowInvalidRangeSlice();
        inBoundsTarget.Instruction = Nop();
    }

    private void ThrowInvalidRangeSlice()
    {
        RestoreMethodStackDepth();
        Push("Out of bounds");
        Throw();
    }

    private void ResolveRangeEndpointOffset(int receiverDepth)
    {
        JumpTarget absoluteTarget = new();
        Dup();             // [receiver, value, value]
        Push(0);           // [receiver, value, value, 0]
        JumpIfGreaterOrEqual(absoluteTarget);
        _ = receiverDepth == 1 ? Over() : Pick(receiverDepth);
        Size();           // [receiver, value, size]
        Add();            // [receiver, value + size]
        Inc();            // [receiver, offset]
        absoluteTarget.Instruction = Nop();    // [receiver, offset]
    }

    private void EnsureMultiDimensionalArguments(SeparatedSyntaxList<ArgumentSyntax> arguments, int expectedRank, SyntaxNode errorNode)
    {
        if (arguments.Count != expectedRank)
            throw new CompilationException(errorNode, DiagnosticId.MultidimensionalArray, $"Expected {expectedRank} indices for multi-dimensional array access, but found {arguments.Count}.");

        foreach (ArgumentSyntax argument in arguments)
        {
            if (argument.Expression is RangeExpressionSyntax)
                throw new CompilationException(argument.Expression, DiagnosticId.MultidimensionalArray, "Range expressions are not supported for multi-dimensional arrays.");
        }
    }

    private void EmitArrayDimensionNavigation(SemanticModel model, SeparatedSyntaxList<ArgumentSyntax> arguments, int dimensionsToTraverse)
    {
        for (int i = 0; i < dimensionsToTraverse; i++)
        {
            ConvertExpression(model, arguments[i].Expression);
            AddInstruction(OpCode.PICKITEM);
        }
    }
}
