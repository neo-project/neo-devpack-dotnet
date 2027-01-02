// Copyright (C) 2015-2026 The Neo Project.
//
// AssignmentExpression.ComplexAssignment.cs file belongs to the neo project and is free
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
using System.Runtime.InteropServices;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Converts the code for complex assignment (or compound assignment) expression into OpCodes.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about complex assignment expression.</param>
    /// <param name="expression">The syntax representation of the complex assignment expression statement being converted.</param>
    /// <exception cref="CompilationException">Thrown when the syntax is not supported.</exception>
    /// <remarks>
    /// For a binary operator op, a compound assignment expression of the form "x op= y" is equivalent to "x = x op y" except that x is only evaluated once.
    /// </remarks>
    /// <example>
    /// The following example demonstrates the usage of compound assignment with arithmetic operators:
    /// The corresponding code branch is "ConvertComplexAssignmentExpression"
    /// <code>
    /// int a = 5;
    /// a += 9;
    /// Runtime.Log(a.ToString());
    /// a -= 4;
    /// Runtime.Log(a.ToString());
    /// a *= 2;
    /// Runtime.Log(a.ToString());
    /// a /= 4;
    /// Runtime.Log(a.ToString());
    /// a %= 3;
    /// Runtime.Log(a.ToString());
    /// </code>
    /// output: 14, 10, 20, 5, 2
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/assignment-operator#compound-assignment">Compound assignment</seealso>
    private void ConvertComplexAssignmentExpression(SemanticModel model, AssignmentExpressionSyntax expression)
    {
        ITypeSymbol type = model.GetTypeInfo(expression).Type!;
        if (IsUserDefinedCompoundAssignmentOperator(model, expression, out IMethodSymbol? operatorSymbol))
        {
            ConvertUserDefinedCompoundAssignmentExpression(model, expression, operatorSymbol!);
            return;
        }
        switch (expression.Left)
        {
            case ElementAccessExpressionSyntax left:
                ConvertElementAccessComplexAssignment(model, type, expression.OperatorToken, left, expression.Right);
                break;
            case IdentifierNameSyntax left:
                ConvertIdentifierNameComplexAssignment(model, type, expression.OperatorToken, left, expression.Right);
                break;
            case MemberAccessExpressionSyntax left:
                ConvertMemberAccessComplexAssignment(model, type, expression.OperatorToken, left, expression.Right);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression.Left, $"Complex assignment operators (+=, -=, etc.) can only be used with element access, identifiers, or member access expressions. Found: {expression.Left.GetType().Name}");
        }
    }

    /// <summary>
    /// Determines whether the compound assignment binds to a C# 14 user-defined compound
    /// assignment operator, which is declared as a non-static operator returning void,
    /// e.g. <c>public void operator +=(int amount)</c>. The classic static operators like
    /// <c>operator +</c> are not matched here; they keep flowing through
    /// <see cref="EmitComplexAssignmentOperator"/>.
    /// </summary>
    private static bool IsUserDefinedCompoundAssignmentOperator(SemanticModel model, AssignmentExpressionSyntax expression, out IMethodSymbol? operatorSymbol)
    {
        operatorSymbol = null;
        if (model.GetSymbolInfo(expression).Symbol is not IMethodSymbol { IsImplicitlyDeclared: false, IsStatic: false } symbol ||
            symbol.MethodKind != MethodKind.UserDefinedOperator ||
            !IsDeclaredByCurrentCompilation(model, symbol))
            return false;
        operatorSymbol = symbol;
        return true;
    }

    /// <summary>
    /// Converts a compound assignment bound to a C# 14 user-defined compound assignment
    /// operator, e.g. <c>counter += 2</c> where <c>Counter</c> declares
    /// <c>public void operator +=(int amount)</c>.
    /// </summary>
    /// <remarks>
    /// The operator is invoked once on the current value of the target, which is evaluated
    /// exactly once and mutated in place, so no result is written back to the target and
    /// nothing is left on the stack (the operator returns <c>void</c>).
    /// </remarks>
    private void ConvertUserDefinedCompoundAssignmentExpression(SemanticModel model, AssignmentExpressionSyntax expression, IMethodSymbol operatorSymbol)
    {
        ICompoundAssignmentOperation operation = (ICompoundAssignmentOperation)model.GetOperation(expression)!;
        // The receiver is passed as `this` and Roslyn leaves the in-conversion empty
        // (a CommonConversion with every flag cleared) for void compound operators, so
        // only a user-defined conversion would require lowering work we do not support.
        if (operation.InConversion.IsUserDefined)
            throw CompilationException.UnsupportedSyntax(expression, $"User-defined compound assignment is only supported when the target needs no user-defined conversion to the operator's declaring type. Found target conversion '{operation.InConversion}'.");

        CallMethodWithInstanceExpression(model, operatorSymbol, expression.Left, expression.Right);
    }

    private void ConvertElementAccessComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, ElementAccessExpressionSyntax left, ExpressionSyntax right)
    {
        if (model.GetSymbolInfo(left).Symbol is IPropertySymbol property)
        {
            if (left.ArgumentList.Arguments.Count != 1)
                throw new CompilationException(left.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {left.ArgumentList.Arguments}");
            if (!NeedInstanceConstructor(property.GetMethod!))
            {
                EmitIgnoredReceiverIfNeeded(model, property, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.DUP);
                CallMethodWithConvention(model, property.GetMethod!, CallingConvention.StdCall, left.Expression);
                EmitComplexAssignmentOperator(model, type, operatorToken, right);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE3);
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
            }
            else
            {
                ConvertExpression(model, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                CallMethodWithConvention(model, property.GetMethod!, CallingConvention.StdCall, left.Expression);
                EmitComplexAssignmentOperator(model, type, operatorToken, right);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
            }
        }
        else
        {
            IArrayTypeSymbol? arrayType = model.GetTypeInfo(left.Expression).Type as IArrayTypeSymbol;
            if (arrayType is not null && arrayType.Rank > 1)
            {
                EnsureMultiDimensionalArguments(left.ArgumentList.Arguments, arrayType.Rank, left.ArgumentList);
                ConvertExpression(model, left.Expression);
                EmitArrayDimensionNavigation(model, left.ArgumentList.Arguments, arrayType.Rank - 1);
                ConvertExpression(model, left.ArgumentList.Arguments[left.ArgumentList.Arguments.Count - 1].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.PICKITEM);
                EmitComplexAssignmentOperator(model, type, operatorToken, right);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
                AddInstruction(OpCode.SETITEM);
            }
            else
            {
                if (left.ArgumentList.Arguments.Count != 1)
                    throw new CompilationException(left.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {left.ArgumentList.Arguments}");
                ConvertExpression(model, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.PICKITEM);
                EmitComplexAssignmentOperator(model, type, operatorToken, right);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
                AddInstruction(OpCode.SETITEM);
            }
        }
    }

    private void ConvertIdentifierNameComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, IdentifierNameSyntax left, ExpressionSyntax right)
    {
        ISymbol symbol = model.GetSymbolInfo(left).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldIdentifierNameComplexAssignment(model, type, operatorToken, field, right);
                break;
            case ILocalSymbol local:
                ConvertLocalIdentifierNameComplexAssignment(model, type, operatorToken, local, right);
                break;
            case IParameterSymbol parameter:
                ConvertParameterIdentifierNameComplexAssignment(model, type, operatorToken, parameter, right);
                break;
            case IPropertySymbol property:
                ConvertPropertyIdentifierNameComplexAssignment(model, type, operatorToken, property, right);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(left, $"Complex assignment operators cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertMemberAccessComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, MemberAccessExpressionSyntax left, ExpressionSyntax right)
    {
        ISymbol symbol = model.GetSymbolInfo(left).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldMemberAccessComplexAssignment(model, type, operatorToken, left, right, field);
                break;
            case IPropertySymbol property:
                ConvertPropertyMemberAccessComplexAssignment(model, type, operatorToken, left, right, property);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(left, $"Complex assignment operators cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertFieldIdentifierNameComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, IFieldSymbol left, ExpressionSyntax right)
    {
        if (left.IsStatic)
        {
            LoadStaticField(left, model.Compilation);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            AddInstruction(OpCode.DUP);
            StoreStaticField(left, model.Compilation);
        }
        else
        {
            int index = GetInstanceFieldIndex(left);
            AddInstruction(OpCode.LDARG0);
            AddInstruction(OpCode.DUP);
            Push(index);
            AddInstruction(OpCode.PICKITEM);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            AddInstruction(OpCode.TUCK);
            Push(index);
            AddInstruction(OpCode.SWAP);
            AddInstruction(OpCode.SETITEM);
        }
    }

    private void ConvertLocalIdentifierNameComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, ILocalSymbol left, ExpressionSyntax right)
    {
        LdLocSlot(left);
        EmitComplexAssignmentOperator(model, type, operatorToken, right);
        AddInstruction(OpCode.DUP);
        StLocSlot(left);
    }

    private void ConvertParameterIdentifierNameComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, IParameterSymbol left, ExpressionSyntax right)
    {
        LdArgSlot(left);
        EmitComplexAssignmentOperator(model, type, operatorToken, right);
        AddInstruction(OpCode.DUP);
        StArgSlot(left);
    }

    private void ConvertPropertyIdentifierNameComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, IPropertySymbol left, ExpressionSyntax right)
    {
        bool isImplicitThis = !left.IsStatic;
        if (!NeedInstanceConstructor(left.GetMethod!))
        {
            CallMethodWithConvention(model, left.GetMethod!, isImplicitThis: isImplicitThis);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, left.SetMethod!, isImplicitThis: isImplicitThis);
        }
        else
        {
            AddInstruction(OpCode.LDARG0);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, left.GetMethod!, isImplicitThis: isImplicitThis);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            AddInstruction(OpCode.TUCK);
            CallMethodWithConvention(model, left.SetMethod!, CallingConvention.StdCall, isImplicitThis: isImplicitThis);
        }
    }

    private void ConvertFieldMemberAccessComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, MemberAccessExpressionSyntax left, ExpressionSyntax right, IFieldSymbol field)
    {
        if (field.IsStatic)
        {
            LoadStaticField(field, model.Compilation);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            AddInstruction(OpCode.DUP);
            StoreStaticField(field, model.Compilation);
        }
        else
        {
            int index = GetInstanceFieldIndex(field);
            using var scope = PreserveAnonymousVariables();
            var reload = CaptureValueReceiver(model, left, right);
            if (reload is null)
            {
                ConvertExpression(model, left.Expression);
                Dup();
            }
            else
                reload();
            Push(index);
            AddInstruction(OpCode.PICKITEM);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            if (reload is not null)
            {
                StoreFieldOnCurrentReceiver(reload, index, leaveResultOnStack: true);
                return;
            }
            AddInstruction(OpCode.TUCK);
            Push(index);
            AddInstruction(OpCode.SWAP);
            AddInstruction(OpCode.SETITEM);
        }
    }

    private void ConvertPropertyMemberAccessComplexAssignment(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, MemberAccessExpressionSyntax left, ExpressionSyntax right, IPropertySymbol property)
    {
        if (!NeedInstanceConstructor(property.GetMethod!))
        {
            EmitIgnoredReceiverIfNeeded(model, property, left.Expression);
            CallMethodWithConvention(model, property.GetMethod!, CallingConvention.Cdecl, left.Expression);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
        }
        else
        {
            ConvertExpression(model, left.Expression);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, property.GetMethod!, CallingConvention.Cdecl, left.Expression);
            EmitComplexAssignmentOperator(model, type, operatorToken, right);
            AddInstruction(OpCode.TUCK);
            CallMethodWithConvention(model, property.SetMethod!, CallingConvention.StdCall, left.Expression);
        }
    }

    private void EmitComplexAssignmentOperator(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, ExpressionSyntax right)
    {
        // A compound assignment bound to a user-defined operator lowers to a call to the
        // operator method, like the plain binary form. The current value of the target is
        // already on the stack, so the right operand is evaluated on top of it and the pair
        // is reversed for the Cdecl parameter order. C# 14 void instance compound operators
        // never reach this point; they are intercepted in ConvertComplexAssignmentExpression.
        if (right.Parent is AssignmentExpressionSyntax assignment &&
            model.GetSymbolInfo(assignment).Symbol is IMethodSymbol operatorSymbol &&
            operatorSymbol is { MethodKind: MethodKind.UserDefinedOperator, IsStatic: true, IsImplicitlyDeclared: false } &&
            IsDeclaredByCurrentCompilation(model, operatorSymbol))
        {
            ConvertExpression(model, right);
            ICompoundAssignmentOperation operation = (ICompoundAssignmentOperation)model.GetOperation(assignment)!;
            if (operation.IsLifted)
            {
                // ConvertedType is already nullable for lifted compounds. Use the source type,
                // then conservatively check user-defined conversions that may return null.
                ITypeSymbol? rightType = model.GetTypeInfo(right).Type;
                bool rightCanBeNull = rightType is null || !rightType.IsValueType || IsNullableValueType(rightType);
                if (!rightCanBeNull)
                {
                    Conversion conversion = model.GetConversion(right);
                    if (conversion.IsUserDefined)
                    {
                        ITypeSymbol? conversionType = conversion.MethodSymbol?.ReturnType;
                        rightCanBeNull = conversionType is null || !conversionType.IsValueType || IsNullableValueType(conversionType);
                    }
                }
                EmitLiftedUserDefinedCompoundAssignment(model, operation, operatorSymbol, rightCanBeNull);
            }
            else
            {
                Swap();
                EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, operatorSymbol)));
                EmitCompoundAssignmentOutConversion(model, operation, operatorSymbol.ReturnType);
            }
            return;
        }

        var itemType = type.GetStackItemType();
        if (itemType == VM.Types.StackItemType.ByteString)
        {
            CoalesceNullStringToEmpty(model, null);
            if (ConvertObjectToString(model, right))
            {
                CatIfTopNotNull(model, right);
            }
            else
            {
                Cat();
                ChangeType(VM.Types.StackItemType.ByteString);
            }
            return;
        }

        if (IsNullableValueType(type))
        {
            EmitLiftedComplexAssignmentOperator(model, type, operatorToken, right);
            return;
        }

        ConvertExpression(model, right);
        EmitComplexAssignmentOperatorCore(model, type, operatorToken, right);
    }

    private void EmitLiftedUserDefinedCompoundAssignment(SemanticModel model, ICompoundAssignmentOperation operation, IMethodSymbol operatorSymbol, bool rightCanBeNull)
    {
        JumpTarget leftNullTarget = new(), rightNullTarget = new(), endTarget = new();
        Over();
        IsNull();
        JumpIfTrue(leftNullTarget);
        if (!rightCanBeNull)
        {
            Swap();
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, operatorSymbol)));
            EmitCompoundAssignmentOutConversion(model, operation, operatorSymbol.ReturnType);
            Jump(OpCode.JMP_L, endTarget);

            leftNullTarget.Instruction = Drop();
        }
        else
        {
            Dup();
            IsNull();
            JumpIfTrue(rightNullTarget);

            Swap();
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, operatorSymbol)));
            EmitCompoundAssignmentOutConversion(model, operation, operatorSymbol.ReturnType);
            Jump(OpCode.JMP_L, endTarget);

            leftNullTarget.Instruction = Swap();
            rightNullTarget.Instruction = Nip();
        }
        endTarget.Instruction = Nop();
    }

    private void EmitCompoundAssignmentOutConversion(SemanticModel model, ICompoundAssignmentOperation operation, ITypeSymbol sourceType)
    {
        if (!operation.OutConversion.IsUserDefined ||
            operation.OutConversion.MethodSymbol is not IMethodSymbol conversion ||
            !IsDeclaredByCurrentCompilation(model, conversion))
            return;

        if (IsNullableValueType(sourceType) && !IsNullableValueType(conversion.Parameters[0].Type))
            EmitLiftedUnaryOperation(sourceType, () => EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, conversion))));
        else
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, conversion)));
    }

    private void EmitLiftedComplexAssignmentOperator(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, ExpressionSyntax right)
    {
        ConvertExpression(model, right);

        if (operatorToken.ValueText is "&=" or "|=" && IsNullableBoolean(type))
        {
            EmitLiftedNullableBooleanOperator(operatorToken.ValueText == "&=");
            return;
        }

        JumpTarget leftNullTarget = new(), rightNullTarget = new(), endTarget = new();

        Over();
        IsNull();
        JumpIfTrue(leftNullTarget);
        Dup();
        IsNull();
        JumpIfTrue(rightNullTarget);

        EmitComplexAssignmentOperatorCore(model, type, operatorToken, right);
        Jump(OpCode.JMP_L, endTarget);

        rightNullTarget.Instruction = Swap();
        leftNullTarget.Instruction = Drop();
        endTarget.Instruction = Nop();
    }

    private void EmitComplexAssignmentOperatorCore(SemanticModel model, ITypeSymbol type, SyntaxToken operatorToken, ExpressionSyntax right)
    {
        type = GetNonNullableValueType(type);
        var itemType = type.GetStackItemType();
        bool isBoolean = itemType == VM.Types.StackItemType.Boolean;
        var (opcode, checkResult) = operatorToken.ValueText switch
        {
            "+=" => (OpCode.ADD, true),
            "-=" => (OpCode.SUB, true),
            "*=" => (OpCode.MUL, true),
            "/=" => (OpCode.DIV, type.SpecialType is SpecialType.System_SByte or SpecialType.System_Int16),
            "%=" => (OpCode.MOD, false),
            "&=" => isBoolean ? (OpCode.BOOLAND, false) : (OpCode.AND, false),
            "^=" => (OpCode.XOR, false),
            "|=" => isBoolean ? (OpCode.BOOLOR, false) : (OpCode.OR, false),
            "<<=" => (OpCode.SHL, true),
            ">>=" => (OpCode.SHR, false),
            ">>>=" => (OpCode.SHR, false),
            _ => throw CompilationException.UnsupportedSyntax(operatorToken, $"Complex assignment operator '{operatorToken.ValueText}' is not supported. Supported operators are: +=, -=, *=, /=, %=, &=, |=, ^=, <<=, >>=, and >>>=.")
        };

        bool normalizeUnsignedShift = false;
        if (operatorToken.ValueText is "/=" or "%=")
        {
            CheckDivisionByZero(model, right);
            CheckSignedDivisionOverflow(model, type, null, right);
        }
        else if (operatorToken.ValueText == "<<=")
        {
            if (!MaskFixedWidthShiftCount(model, type, right))
                CheckLeftShiftOverflow(model, type, right, false);
        }
        else if (operatorToken.ValueText == ">>=")
        {
            MaskFixedWidthShiftCount(model, type, right);
        }
        else if (operatorToken.ValueText == ">>>=")
        {
            normalizeUnsignedShift = PrepareUnsignedRightShiftOperands(model, type, null, right, operatorToken);
        }

        AddInstruction(opcode);
        if (opcode == OpCode.XOR && isBoolean)
        {
            Nz();
        }

        if (operatorToken.ValueText == ">>>=")
        {
            if (type.SpecialType is SpecialType.System_SByte or SpecialType.System_Int16)
            {
                if (_checkedStack.Peek())
                {
                    NormalizeShiftResult(model.Compilation.GetSpecialType(SpecialType.System_Int32));
                    EnsureIntegerInRange(type);
                }
                else
                {
                    NormalizeShiftResult(type);
                }
            }
            else if (normalizeUnsignedShift)
            {
                NormalizeShiftResult(type);
            }
            return;
        }

        if (!checkResult) return;
        if (opcode != OpCode.SHL)
        {
            EnsureIntegerInRange(type);
            return;
        }

        // A shift on a narrow operand truncates to int before the checked
        // conversion back to the target. Unchecked shifts can truncate directly.
        if (_checkedStack.Peek() && type.SpecialType is SpecialType.System_SByte or SpecialType.System_Byte
            or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Char)
        {
            NormalizeShiftResult(model.Compilation.GetSpecialType(SpecialType.System_Int32));
            EnsureIntegerInRange(type);
        }
        else
            NormalizeShiftResult(type);
    }
}
