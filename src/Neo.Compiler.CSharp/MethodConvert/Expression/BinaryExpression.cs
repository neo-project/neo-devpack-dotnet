// Copyright (C) 2015-2026 The Neo Project.
//
// BinaryExpression.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Neo.VM;
using Neo.VM.Types;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// The conditional logical OR operator ||, also known as the "short-circuiting" logical OR operator, computes the logical OR of its operands.
    /// The result of x || y is true if either x or y evaluates to true.
    /// Otherwise, the result is false. If x evaluates to true, y isn't evaluated.
    ///
    /// The conditional logical AND operator &&, also known as the "short-circuiting" logical AND operator, computes the logical AND of its operands.
    /// The result of x && y is true if both x and y evaluate to true.
    /// Otherwise, the result is false. If x evaluates to false, y isn't evaluated.
    ///
    /// The is operator checks if the run-time type of an expression result is compatible with a given type.
    /// The is operator also tests an expression result against a pattern.
    ///
    /// The as operator explicitly converts the result of an expression to a given reference or nullable value type.
    /// If the conversion isn't possible, the as operator returns null. Unlike a cast expression, the as operator never throws an exception.
    ///
    /// The null-coalescing operator ?? returns the value of its left-hand operand if it isn't null;
    /// otherwise, it evaluates the right-hand operand and returns its result.
    /// The ?? operator doesn't evaluate its right-hand operand if the left-hand operand evaluates to non-null.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about binary expression.</param>
    /// <param name="expression">The syntax representation of the binary expression statement being converted.</param>
    /// <exception cref="CompilationException">If an unsupported operator is encountered</exception>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/boolean-logical-operators">Boolean logical operators - AND, OR</seealso>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/type-testing-and-cast">Type-testing operators and cast expressions - is, as</seealso>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/null-coalescing-operator">?? operators - the null-coalescing operators</seealso>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/bitwise-and-shift-operators">Bitwise and shift operators</seealso>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/arithmetic-operators">Arithmetic operators</seealso>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/boolean-logical-operators">Boolean logical operators - AND, OR, NOT, XOR</seealso>
    private void ConvertBinaryExpression(SemanticModel model, BinaryExpressionSyntax expression)
    {
        var operatorToken = expression.OperatorToken.ValueText;
        if (model.GetSymbolInfo(expression).Symbol is IMethodSymbol
            { MethodKind: MethodKind.UserDefinedOperator, IsImplicitlyDeclared: false } userOperator &&
            IsDeclaredByCurrentCompilation(model, userOperator))
        {
            ConvertUserDefinedBinaryOperator(model, expression, userOperator);
            return;
        }

        switch (operatorToken)
        {
            case "||":
                ConvertLogicalOrExpression(model, expression.Left, expression.Right);
                return;
            case "&&":
                ConvertLogicalAndExpression(model, expression.Left, expression.Right);
                return;
            case "is":
                ConvertIsExpression(model, expression.Left, expression.Right);
                return;
            case "as":
                ConvertAsExpression(model, expression.Left, expression.Right);
                return;
            case "??":
                ConvertCoalesceExpression(model, expression.Left, expression.Right);
                return;
        }

        IMethodSymbol? symbol = (IMethodSymbol?)model.GetSymbolInfo(expression).Symbol;
        if (symbol is { MethodKind: MethodKind.BuiltinOperator } && symbol.ReturnType.IsReadOnlySpanOfByte())
        {
            ConvertUtf8StringConcatenation(model, expression);
            return;
        }

        if (symbol is not null && TryProcessSystemOperators(model, symbol, expression.Left, expression.Right))
            return;

        if (IsLiftedNullPropagatingBinaryOperator(model, expression))
        {
            if (operatorToken is "&" or "|" && HasNullableBooleanOperand(model, expression))
                ConvertLiftedNullableBooleanExpression(model, expression);
            else
                ConvertLiftedBinaryExpression(model, expression);
            return;
        }

        if (IsLiftedShiftOperator(model, expression))
        {
            ConvertLiftedShiftExpression(model, expression);
            return;
        }
        if (IsBoolBinaryOperator(model, expression) && (operatorToken == "==" || operatorToken == "!="))
        {
            var leftIsConst = TryGetBoolConstant(model, expression.Left, out bool left);
            var rightIsConst = TryGetBoolConstant(model, expression.Right, out bool right);
            if (leftIsConst || rightIsConst)
            {
                ConvertExpression(model, leftIsConst ? expression.Right : expression.Left);
                if (((leftIsConst && !left) || (rightIsConst && !right)) && operatorToken == "==") Not();
                if (((leftIsConst && left) || (rightIsConst && right)) && operatorToken == "!=") Not();
                return;
            }
        }

        ConvertExpression(model, expression.Left);
        ConvertExpression(model, expression.Right);

        ITypeSymbol type = model.GetTypeInfo(expression).Type!;
        EmitBinaryOperator(model, expression, type);
    }

    private void ConvertUtf8StringConcatenation(SemanticModel model, BinaryExpressionSyntax expression)
    {
        // C# only permits this operator between UTF-8 literals, so it can be folded at compile time.
        var literals = model.GetOperation(expression)!.DescendantsAndSelf().OfType<IUtf8StringOperation>();
        Push(Utility.StrictUTF8.GetBytes(string.Concat(literals.Select(p => p.Value))));
    }

    private void ConvertUserDefinedBinaryOperator(SemanticModel model, BinaryExpressionSyntax expression, IMethodSymbol symbol)
    {
        string token = expression.OperatorToken.ValueText;
        ConvertExpression(model, expression.Left);
        if (token is "&&" or "||")
        {
            string truthOperatorName = token == "&&" ? "op_False" : "op_True";
            var truthOperator = symbol.ContainingType.GetMembers(truthOperatorName).OfType<IMethodSymbol>()
                .Single(method => SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, symbol.Parameters[0].Type));
            var endTarget = new JumpTarget();
            Dup();
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, truthOperator)));
            JumpIfTrue(endTarget);
            ConvertExpression(model, expression.Right);
            Swap();
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol)));
            endTarget.Instruction = Nop();
            return;
        }

        ConvertExpression(model, expression.Right);
        if (model.GetOperation(expression) is not IBinaryOperation { IsLifted: true })
        {
            Swap();
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol)));
            return;
        }

        if (token is "==" or "!=" or "<" or ">" or "<=" or ">=")
        {
            // Comparison operators can share one null result target. Equality compares
            // nullness when either operand is null, while relational operators return false.
            JumpTarget nullTarget = new(), comparisonEnd = new();
            Over();
            IsNull();
            JumpIfTrue(nullTarget);
            Dup();
            IsNull();
            JumpIfTrue(nullTarget);
            Swap();
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol)));
            Jump(OpCode.JMP_L, comparisonEnd);
            if (token is "==" or "!=")
            {
                nullTarget.Instruction = AddInstruction(token == "==" ? OpCode.EQUAL : OpCode.NOTEQUAL);
            }
            else // Lifted relational operators return false when either operand is null.
            {
                nullTarget.Instruction = Drop();
                Drop();
                Push(false);
            }
            comparisonEnd.Instruction = Nop();
        }
        else
        {
            // The remaining lifted user-defined binary operators are '+', '-', '*', '/', '%', '&', '|', '^', '<<', '>>', '>>>'.
            // Their lifted forms propagate null, so the null paths skip the operator call and leave a null operand as the result.
            JumpTarget leftNullTarget = new(), rightNullTarget = new(), end = new();
            Over();
            IsNull();
            JumpIfTrue(leftNullTarget); // [left, right]
            Dup();
            IsNull();
            JumpIfTrue(rightNullTarget);
            Swap();
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol)));
            Jump(OpCode.JMP_L, end);

            leftNullTarget.Instruction = Swap(); // [null, right]
            rightNullTarget.Instruction = Nip(); // [left or right, null]
            end.Instruction = Nop();
        }
    }

    private void EmitBinaryOperator(SemanticModel model, BinaryExpressionSyntax expression, ITypeSymbol type)
    {
        type = GetNonNullableValueType(type);
        bool isBoolean = type.GetStackItemType() == StackItemType.Boolean;
        bool intOperator = IsIntegerBinaryOperator(model, expression);
        var (opcode, checkResult) = expression.OperatorToken.ValueText switch
        {
            "+" => (OpCode.ADD, true),
            "-" => (OpCode.SUB, true),
            "*" => (OpCode.MUL, true),
            "/" => (OpCode.DIV, false),
            "%" => (OpCode.MOD, false),
            "<<" => (OpCode.SHL, true),
            ">>" => (OpCode.SHR, false),
            ">>>" => (OpCode.SHR, false),
            "|" => (isBoolean ? OpCode.BOOLOR : OpCode.OR, false),
            "&" => (isBoolean ? OpCode.BOOLAND : OpCode.AND, false),
            "^" => (OpCode.XOR, false),
            "==" => (intOperator ? OpCode.NUMEQUAL : OpCode.EQUAL, false),
            "!=" => (intOperator ? OpCode.NUMNOTEQUAL : OpCode.NOTEQUAL, false),
            "<" => (OpCode.LT, false),
            "<=" => (OpCode.LE, false),
            ">" => (OpCode.GT, false),
            ">=" => (OpCode.GE, false),
            _ => throw CompilationException.UnsupportedSyntax(expression.OperatorToken,
                $"Unsupported binary operator '{expression.OperatorToken.ValueText}'. Supported operators: +, -, *, /, %, <<, >>, >>>, |, &, ^, ==, !=, <, <=, >, >=, &&, ||")
        };

        bool normalizeUnsignedShift = false;
        if (expression.OperatorToken.ValueText is "/" or "%")
        {
            CheckDivisionByZero(model, expression.Right);
            CheckSignedDivisionOverflow(model, type, expression.Left, expression.Right);
        }
        else if (expression.OperatorToken.ValueText == "<<")
        {
            ITypeSymbol? leftType = model.GetTypeInfo(expression.Left).Type;
            if (!MaskFixedWidthShiftCount(model, leftType, expression.Right))
                CheckLeftShiftOverflow(model, leftType, expression.Right, true);
        }
        else if (expression.OperatorToken.ValueText == ">>")
        {
            MaskFixedWidthShiftCount(model, model.GetTypeInfo(expression.Left).Type, expression.Right);
        }
        else if (expression.OperatorToken.ValueText == ">>>")
        {
            normalizeUnsignedShift = PrepareUnsignedRightShiftOperands(
                model, model.GetTypeInfo(expression.Left).Type, expression.Left, expression.Right, expression.OperatorToken);
        }
        AddInstruction(opcode);

        // XOR of two booleans produces an integer (0 or 1). NZ is cheaper then CONVERT
        if (expression.OperatorToken.ValueText == "^" && type.GetStackItemType() == StackItemType.Boolean)
        {
            Nz();
        }

        if (normalizeUnsignedShift)
        {
            NormalizeShiftResult(type);
        }
        else if (checkResult)
        {
            if (expression.OperatorToken.ValueText == "<<")
                NormalizeShiftResult(type);
            else
                EnsureIntegerInRange(type);
        }
    }

    private static bool IsIntegerBinaryOperator(SemanticModel model, BinaryExpressionSyntax expression)
    {
        return !HasNullableOperand(model, expression) &&
            model.GetTypeInfo(expression.Left).Type?.GetStackItemType() == StackItemType.Integer &&
            model.GetTypeInfo(expression.Right).Type?.GetStackItemType() == StackItemType.Integer;
    }

    private static bool IsBoolBinaryOperator(SemanticModel model, BinaryExpressionSyntax expression)
    {
        return !HasNullableOperand(model, expression) &&
            model.GetTypeInfo(expression.Left).Type?.GetStackItemType() == StackItemType.Boolean &&
            model.GetTypeInfo(expression.Right).Type?.GetStackItemType() == StackItemType.Boolean;
    }

    private static bool HasNullableOperand(SemanticModel model, BinaryExpressionSyntax expression) =>
        IsNullableValueType(model.GetTypeInfo(expression.Left).Type) ||
        IsNullableValueType(model.GetTypeInfo(expression.Right).Type);

    private static bool IsNullableValueType(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };

    private static ITypeSymbol GetNonNullableValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType
            ? nullableType.TypeArguments[0]
            : type;

    private static bool IsLiftedNullPropagatingBinaryOperator(SemanticModel model, BinaryExpressionSyntax expression)
    {
        if (expression.OperatorToken.ValueText is not ("+" or "-" or "*" or "/" or "%" or "&" or "|" or "^"))
            return false;

        if (model.GetOperation(expression) is not IBinaryOperation { IsLifted: true } operation)
            return false;

        if (operation.OperatorMethod is null)
            return true;

        INamedTypeSymbol? bigIntegerType = model.Compilation.GetTypeByMetadataName("System.Numerics.BigInteger");
        return SymbolEqualityComparer.Default.Equals(operation.OperatorMethod.ContainingType, bigIntegerType);
    }

    private static bool HasNullableBooleanOperand(SemanticModel model, BinaryExpressionSyntax expression) =>
        IsNullableBoolean(model.GetTypeInfo(expression.Left).Type) ||
        IsNullableBoolean(model.GetTypeInfo(expression.Right).Type);

    private static bool IsNullableBoolean(ITypeSymbol? type) =>
        type is INamedTypeSymbol
        {
            OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
            TypeArguments: [{ SpecialType: SpecialType.System_Boolean }]
        };

    /// <summary>
    /// Emits a lifted arithmetic or bitwise operation while evaluating both operands exactly once.
    /// </summary>
    private void ConvertLiftedBinaryExpression(SemanticModel model, BinaryExpressionSyntax expression)
    {
        ConvertExpression(model, expression.Left);
        ConvertExpression(model, expression.Right);

        JumpTarget leftNullTarget = new(), rightNullTarget = new(), endTarget = new();

        Over();    // left is null?
        IsNull();
        JumpIfTrue(leftNullTarget);
        Dup();    // right is null?
        IsNull();
        JumpIfTrue(rightNullTarget);

        EmitBinaryOperator(model, expression, model.GetTypeInfo(expression).Type!);
        Jump(OpCode.JMP_L, endTarget);

        rightNullTarget.Instruction = Swap();
        leftNullTarget.Instruction = Drop();
        endTarget.Instruction = Nop();
    }

    private void ConvertLiftedNullableBooleanExpression(SemanticModel model, BinaryExpressionSyntax expression)
    {
        ConvertExpression(model, expression.Left);
        ConvertExpression(model, expression.Right);
        EmitLiftedNullableBooleanOperator(expression.OperatorToken.ValueText == "&");
    }

    private void EmitLiftedNullableBooleanOperator(bool isAnd)
    {
        var decisiveTarget = new JumpTarget();
        var leftNullTarget = new JumpTarget();
        var rightNullTarget = new JumpTarget();
        var endTarget = new JumpTarget();

        // The left operand decides the result unless it is null:
        //   true  & y == y      (identity)      false & y == false (absorbing)
        //   false | y == y      (identity)      true  | y == true  (absorbing)
        Over();                          // [left, right, left]
        IsNull();
        JumpIfTrue(leftNullTarget);
        Swap();                          // [right, left]
        if (isAnd)
            JumpIfFalse(decisiveTarget);
        else
            JumpIfTrue(decisiveTarget);

        Jump(OpCode.JMP_L, endTarget);  // [right]

        // The left operand is null, so the result is null unless the right operand is decisive.
        if (isAnd)
        {
            // `null` and `false` both coerce to false, so they must be told apart here.
            leftNullTarget.Instruction = Dup(); // [null, right, right]
            IsNull();
            JumpIfTrue(rightNullTarget);        // [null, right]
            JumpIfFalse(decisiveTarget);        // null & false == false
        }
        else
        {
            // For `|` both `false` and `null` keep the left operand, so the coercion is enough.
            leftNullTarget.Instruction = Jump(OpCode.JMPIF, decisiveTarget); // null | true == true
        }
        Jump(OpCode.JMP_L, endTarget);   // [null]

        decisiveTarget.Instruction = isAnd ? PushF() : PushT();  // [left or right, false or true]
        Swap();                                                  // [false or true, left or right]
        rightNullTarget.Instruction = Drop();  // [null]
        endTarget.Instruction = Nop();
    }

    private static bool IsLiftedShiftOperator(SemanticModel model, BinaryExpressionSyntax expression)
    {
        if (!expression.IsKind(SyntaxKind.LeftShiftExpression) &&
            !expression.IsKind(SyntaxKind.RightShiftExpression) &&
            !expression.IsKind(SyntaxKind.UnsignedRightShiftExpression))
            return false;

        return model.GetOperation(expression) is IBinaryOperation { IsLifted: true };
    }

    private static bool CanEvaluateToNullInLiftedShift(SemanticModel model, ExpressionSyntax operand, TypeInfo typeInfo)
    {
        if (typeInfo.Type is null || IsNullableValueType(typeInfo.Type))
            return true;

        if (!IsNullableValueType(typeInfo.ConvertedType))
            return false;

        ExpressionSyntax unwrapped = UnwrapParentheses(operand);
        if (model.GetConversion(operand).IsUserDefined || model.GetConversion(unwrapped).IsUserDefined)
            return true;

        return model.GetOperation(operand) is IConversionOperation { Conversion.IsUserDefined: true }
            || model.GetOperation(unwrapped) is IConversionOperation { Conversion.IsUserDefined: true };
    }

    /// <summary>
    /// Emits a lifted shift while preserving C# null propagation and operand evaluation order.
    /// </summary>
    private void ConvertLiftedShiftExpression(SemanticModel model, BinaryExpressionSyntax expression)
    {
        TypeInfo leftInfo = model.GetTypeInfo(expression.Left);
        TypeInfo rightInfo = model.GetTypeInfo(expression.Right);
        ITypeSymbol? leftType = leftInfo.ConvertedType ?? leftInfo.Type;
        ITypeSymbol resultType = GetNonNullableValueType(model.GetTypeInfo(expression).Type!);
        bool leftNullable = CanEvaluateToNullInLiftedShift(model, expression.Left, leftInfo);
        bool rightNullable = CanEvaluateToNullInLiftedShift(model, expression.Right, rightInfo);

        JumpTarget? leftNullTarget = leftNullable ? new JumpTarget() : null;
        JumpTarget? rightNullTarget = rightNullable ? new JumpTarget() : null;
        var endTarget = new JumpTarget();

        ConvertExpression(model, expression.Left);
        ConvertExpression(model, expression.Right);

        if (leftNullTarget is not null)
        {
            Over();    // left is null?
            IsNull();
            JumpIfTrue(leftNullTarget);
        }
        if (rightNullTarget is not null)
        {
            Dup();    // right is null?
            IsNull();
            JumpIfTrue(rightNullTarget);
        }

        if (expression.IsKind(SyntaxKind.LeftShiftExpression))
        {
            if (!MaskFixedWidthShiftCount(model, leftType, expression.Right))
                CheckLeftShiftOverflow(model, leftType, expression.Right, true);
            AddInstruction(OpCode.SHL);
            NormalizeShiftResult(resultType);
        }
        else if (expression.IsKind(SyntaxKind.UnsignedRightShiftExpression))
        {
            bool normalizeSigned = PrepareUnsignedRightShiftOperands(model, leftType, expression.Left, expression.Right, expression.OperatorToken);
            AddInstruction(OpCode.SHR);
            if (normalizeSigned)
                NormalizeShiftResult(resultType);
        }
        else
        {
            MaskFixedWidthShiftCount(model, leftType, expression.Right);
            AddInstruction(OpCode.SHR);
        }
        Jump(OpCode.JMP_L, endTarget);

        // The result is null when either operand is null, so keep whichever operand is null
        // on top of the stack. The right-null path falls through into the left-null drop.
        if (rightNullTarget is not null)
            rightNullTarget.Instruction = leftNullable ? Swap() : Nip();
        if (leftNullTarget is not null)
            leftNullTarget.Instruction = Drop();
        endTarget.Instruction = Nop();
    }

    /// <summary>
    /// Applies the C# shift-count mask for fixed-width integral operands.
    /// </summary>
    /// <remarks>
    /// C# masks the shift count to five bits for operands up to 32 bits and to
    /// six bits for 64-bit operands. Nullable wrappers use their underlying
    /// integral type to select the mask. BigInteger shift counts are not masked.
    /// </remarks>
    private bool MaskFixedWidthShiftCount(SemanticModel model, ITypeSymbol? leftType, ExpressionSyntax rightExpr)
    {
        if (leftType is null) return false;

        leftType = GetNonNullableValueType(leftType);

        int? mask = leftType.SpecialType switch
        {
            SpecialType.System_SByte or
            SpecialType.System_Byte or
            SpecialType.System_Int16 or
            SpecialType.System_UInt16 or
            SpecialType.System_Char or
            SpecialType.System_Int32 or
            SpecialType.System_UInt32 => 31,
            SpecialType.System_Int64 or
            SpecialType.System_UInt64 => 63,
            _ => null
        };

        if (!mask.HasValue) return false;

        if (TryGetIntegerConstant(model, rightExpr, out var shiftAmount))
        {
            if (shiftAmount >= 0 && shiftAmount <= mask.Value) return true;
        }

        Push(mask.Value);
        AddInstruction(OpCode.AND);
        return true;
    }

    private static bool IsSupportedFixedWidthUnsignedShiftType(ITypeSymbol? type)
    {
        if (type is null) return false;
        type = GetNonNullableValueType(type);

        return type.SpecialType is
            SpecialType.System_Byte or
            SpecialType.System_UInt16 or
            SpecialType.System_Char or
            SpecialType.System_UInt32 or
            SpecialType.System_UInt64 or
            SpecialType.System_SByte or
            SpecialType.System_Int16 or
            SpecialType.System_Int32 or
            SpecialType.System_Int64;
    }

    /// <summary>
    /// Masks signed fixed-width operands to their unsigned two's-complement width and masks the shift count for <c>&gt;&gt;&gt;</c> / <c>&gt;&gt;&gt;=</c>.
    /// Returns <see langword="true"/> when the shifted result may exceed the signed result range (for example when the masked shift count can be zero).
    /// </summary>
    private bool PrepareUnsignedRightShiftOperands(
        SemanticModel model,
        ITypeSymbol? leftType,
        ExpressionSyntax? leftExpr,
        ExpressionSyntax rightExpr,
        SyntaxToken operatorToken)
    {
        if (!IsSupportedFixedWidthUnsignedShiftType(leftType) && leftExpr is not null)
            leftType = model.GetTypeInfo(leftExpr).ConvertedType ?? leftType;

        if (leftType is null)
            throw CompilationException.UnsupportedSyntax(operatorToken, $"Unsigned right shift operator '{operatorToken.ValueText}' requires a fixed-width integral operand.");

        leftType = GetNonNullableValueType(leftType);

        (System.Numerics.BigInteger? unsignedMask, int shiftMask) = leftType.SpecialType switch
        {
            SpecialType.System_Byte or
            SpecialType.System_UInt16 or
            SpecialType.System_Char or
            SpecialType.System_UInt32 => ((System.Numerics.BigInteger?)null, 31),
            SpecialType.System_UInt64 => ((System.Numerics.BigInteger?)null, 63),
            SpecialType.System_SByte or
            SpecialType.System_Int16 or
            SpecialType.System_Int32 => ((System.Numerics.BigInteger?)uint.MaxValue, 31),
            SpecialType.System_Int64 => ((System.Numerics.BigInteger?)ulong.MaxValue, 63),
            _ => throw CompilationException.UnsupportedSyntax(operatorToken,
                $"Unsigned right shift operator '{operatorToken.ValueText}' is only supported for fixed-width integral types, not '{leftType}'.")
        };

        bool maskedSignedOperand = false;
        if (unsignedMask.HasValue &&
            (leftExpr is null || !TryGetIntegerConstant(model, leftExpr, out var leftConstant) || leftConstant < 0))
        {
            Swap();
            Push(unsignedMask.Value);
            AddInstruction(OpCode.AND);
            Swap();
            maskedSignedOperand = true;
        }

        MaskFixedWidthShiftCount(model, leftType, rightExpr);
        if (!maskedSignedOperand)
            return false;

        if (TryGetIntegerConstant(model, rightExpr, out var shiftConstant) && ((int)(shiftConstant & shiftMask)) != 0)
            return false;

        return true;
    }

    private void NormalizeShiftResult(ITypeSymbol type)
    {
        _checkedStack.Push(false);
        try
        {
            EnsureIntegerInRange(type);
        }
        finally
        {
            _checkedStack.Pop();
        }
    }

    /// <summary>
    /// Emits an explicit zero-divisor check in front of a division or remainder.
    /// </summary>
    /// <param name="model">The semantic model of the compilation.</param>
    /// <param name="rightExpr">The divisor expression.</param>
    /// <remarks>
    /// The VM raises a non-catchable engine fault when DIV or MOD receives a zero divisor,
    /// so a C# <c>catch (Exception)</c> that must observe <see cref="System.DivideByZeroException"/>
    /// never runs. Throwing explicitly routes the failure through the catchable THROW
    /// path instead, mirroring the signed-overflow check. A constant non-zero divisor
    /// cannot fault, so the check is skipped for it.
    /// </remarks>
    private void CheckDivisionByZero(SemanticModel model, ExpressionSyntax? rightExpr)
    {
        if (rightExpr is not null && TryGetIntegerConstant(model, rightExpr, out var value) && value != 0)
            return;

        var endTarget = new JumpTarget();
        Dup();
        Push(0);
        JumpIfNotEqual(endTarget);

        RestoreMethodStackDepth();
        Push("Divide by zero");
        Throw();
        endTarget.Instruction = Nop();
    }

    /// <summary>
    /// Checks for signed division and remainder overflow.
    /// Both operations overflow when the minimum value of a signed integer type is divided by -1.
    /// For example: int.MinValue / -1 would be 2147483648, which exceeds int.MaxValue.
    /// </summary>
    /// <param name="model">The semantic model of the compilation.</param>
    /// <param name="type">The result type of the division or remainder expression.</param>
    /// <param name="leftExpr">The left expression (dividend) of the operation.</param>
    /// <param name="rightExpr">The right expression (divisor) of the operation.</param>
    /// <remarks>
    /// Overflow check is needed for:
    /// - Int32 (int): int.MinValue / -1 overflows
    /// - Int64 (long): long.MinValue / -1 overflows
    ///
    /// Overflow check is NOT needed for:
    /// - Smaller types (sbyte, byte, short, ushort, char): promoted to int in division
    /// - Unsigned types (uint, ulong): no negative values, no overflow possible
    /// - BigInteger: arbitrary precision, no overflow possible
    /// - Constant divisor != -1: overflow only occurs when dividing by -1
    /// - Constant dividend != minValue: overflow only occurs when dividend is the minimum value
    /// </remarks>
    private void CheckSignedDivisionOverflow(SemanticModel model, ITypeSymbol? type, ExpressionSyntax? leftExpr, ExpressionSyntax rightExpr)
    {
        if (type is null) return;
        while (type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            // Supporting nullable integer like `byte?`
            type = ((INamedTypeSymbol)type).TypeArguments.First();
        }

        if (leftExpr is not null)
        {
            var dividendType = model.GetTypeInfo(leftExpr).Type?.SpecialType;
            if (dividendType is SpecialType.System_SByte or SpecialType.System_Byte or
                SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Char)
            {
                return;
            }
        }

        if (TryGetIntegerConstant(model, rightExpr, out var rightValue))
        {
            if (rightValue != -1) return; // Just return if right value is not -1.
        }

        // Determine the minimum value based on the type
        // NOTE: short / short -> int, ushort / ushort -> int, char / char -> int,
        // sbyte / sbyte -> int, byte / byte -> int, so overflow check is not needed for small types.
        // Unsigned types (uint, ulong, nuint) cannot overflow in division.
        // BigInteger has arbitrary precision, so no overflow is possible.
        var minValue = type.Name switch
        {
            "Int32" => (System.Numerics.BigInteger)int.MinValue,
            "Int64" => (System.Numerics.BigInteger)long.MinValue,
            _ => (System.Numerics.BigInteger?)null
        };

        // Skip if type doesn't need overflow check
        if (minValue is null) return;

        // If the dividend is a constant other than minValue, overflow is impossible: skip the check.
        if (leftExpr is not null && TryGetIntegerConstant(model, leftExpr, out var dividend) && dividend != minValue.Value)
            return;

        var endTarget = new JumpTarget();
        Dup();
        Push(-1);
        JumpIfNotEqual(endTarget);

        Over();
        Push(minValue.Value);
        JumpIfNotEqual(endTarget);

        RestoreMethodStackDepth();
        Push("Overflow");
        Throw();
        endTarget.Instruction = Nop();
    }

    /// <summary>
    /// Checks for left shift overflow in checked context.
    /// Validates that the shift amount is non-negative and within the bit width of the left operand type.
    /// </summary>
    /// <param name="model">The semantic model of the compilation.</param>
    /// <param name="rightExpr">The right expression of the shift operation.</param>
    /// <param name="leftType">The left type of the shift operation.</param>
    /// <param name="promotedIfSmall">Whether to promote the left type to int if it is a small integer type(less than 32-bits).</param>
    private void CheckLeftShiftOverflow(SemanticModel model, ITypeSymbol? leftType, ExpressionSyntax rightExpr, bool promotedIfSmall)
    {
        // Only check overflow in checked context
        if (!_checkedStack.Peek()) return;

        if (leftType is null) return;

        while (leftType.NullableAnnotation == NullableAnnotation.Annotated)
        {
            leftType = ((INamedTypeSymbol)leftType).TypeArguments.First();
        }

        // Determine the bit width based on the type
        // Note: In NEO, BigInteger is Int256 (256-bit integer)
        var maxShift = leftType.Name switch
        {
            // Integer types that less than 32-bits, it will be promoted to int except compound-assignment operator.
            "SByte" or "Byte" => promotedIfSmall ? 32 : 8,
            "Int16" or "UInt16" or "Char" => promotedIfSmall ? 32 : 16,
            "Int32" or "UInt32" => 32,
            "Int64" or "UInt64" => 64,
            "BigInteger" => 256, // In NEO, BigInteger is Int256
            _ => 32 // Default to 32 for unknown types
        };

        if (TryGetIntegerConstant(model, rightExpr, out var shiftAmount))
        {
            // If shift amount is in range [0, maxShift), no need to check overflow
            if (shiftAmount >= 0 && shiftAmount < maxShift) return;
        }

        var endTarget = new JumpTarget();
        var checkUpperTarget = new JumpTarget();

        // Check if shift amount is negative (top of stack is shift amount)
        Dup();
        Push(0);
        JumpIfGreaterOrEqual(checkUpperTarget);
        Drop(2); // Drop the value and shift-amount
        Push("NegativeShift");
        Throw();

        // Check if shift amount exceeds type bit width
        checkUpperTarget.Instruction = Dup();
        Push(maxShift);
        JumpIfLess(endTarget);
        Drop(2); // Drop the value and shift-amount
        Push("TooLargeShift");
        Throw();

        endTarget.Instruction = Nop();
    }

    private void ConvertLogicalOrExpression(SemanticModel model, ExpressionSyntax left, ExpressionSyntax right)
    {
        JumpTarget rightTarget = new();
        JumpTarget endTarget = new();
        ConvertExpression(model, left);
        Jump(OpCode.JMPIFNOT_L, rightTarget);
        Push(true);
        Jump(OpCode.JMP_L, endTarget);
        rightTarget.Instruction = AddInstruction(OpCode.NOP);
        ConvertExpression(model, right);
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertLogicalAndExpression(SemanticModel model, ExpressionSyntax left, ExpressionSyntax right)
    {
        JumpTarget rightTarget = new();
        JumpTarget endTarget = new();
        ConvertExpression(model, left);
        Jump(OpCode.JMPIF_L, rightTarget);
        Push(false);
        Jump(OpCode.JMP_L, endTarget);
        rightTarget.Instruction = AddInstruction(OpCode.NOP);
        ConvertExpression(model, right);
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertIsExpression(SemanticModel model, ExpressionSyntax left, ExpressionSyntax right)
    {
        ITypeSymbol type = model.GetTypeInfo(right).Type!;
        ConvertExpression(model, left);
        IsType(type.GetPatternType());
    }

    private void ConvertAsExpression(SemanticModel model, ExpressionSyntax left, ExpressionSyntax right)
    {
        JumpTarget endTarget = new();
        ITypeSymbol type = model.GetTypeInfo(right).Type!;
        ConvertExpression(model, left);
        AddInstruction(OpCode.DUP);
        IsType(type.GetPatternType());
        Jump(OpCode.JMPIF_L, endTarget);
        AddInstruction(OpCode.DROP);
        Push((object?)null);
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertCoalesceExpression(SemanticModel model, ExpressionSyntax left, ExpressionSyntax right)
    {
        JumpTarget endTarget = new();
        ConvertExpression(model, left);
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIFNOT_L, endTarget);
        AddInstruction(OpCode.DROP);
        ConvertExpression(model, right);
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }
}
