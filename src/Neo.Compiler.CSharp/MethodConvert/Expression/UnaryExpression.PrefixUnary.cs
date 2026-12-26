// Copyright (C) 2015-2026 The Neo Project.
//
// UnaryExpression.PrefixUnary.cs file belongs to the neo project and is free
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
using System;
using System.Runtime.InteropServices;
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Converts the prefix operator into OpCodes.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about the prefix operator.</param>
    /// <param name="expression">The syntax representation of the prefix operator being converted.</param>
    /// <example>
    /// The result of ++x is the value of x before the operation, as the following example shows:
    /// <code>
    /// int i = 3;
    /// Runtime.Log(i.ToString());
    /// Runtime.Log(++i.ToString());
    /// Runtime.Log(i.ToString());
    /// </code>
    /// output: 3、4、4
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/arithmetic-operators#prefix-increment-operator">Prefix increment operator</seealso>
    private void ConvertPrefixUnaryExpression(SemanticModel model, PrefixUnaryExpressionSyntax expression)
    {
        if (expression.OperatorToken.ValueText is not ("++" or "--") &&
            model.GetOperation(expression) is IUnaryOperation
            { OperatorMethod: { IsImplicitlyDeclared: false } symbol } operation &&
            IsDeclaredByCurrentCompilation(model, symbol))
        {
            ConvertExpression(model, expression.Operand);
            if (operation.IsLifted)
                EmitLiftedUnaryOperation(model.GetTypeInfo(expression.Operand).Type,
                    () => EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol))));
            else
                EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol)));
            return;
        }

        switch (expression.OperatorToken.ValueText)
        {
            case "+":
                ConvertExpression(model, expression.Operand);
                break;
            case "-":
                ConvertExpression(model, expression.Operand);
                var negativeType = model.GetTypeInfo(expression.Operand).Type;
                EmitLiftedUnaryOperation(negativeType, () => EmitNegativeInteger(negativeType));
                break;
            case "~":
                ConvertExpression(model, expression.Operand);
                var complementType = model.GetTypeInfo(expression).Type;
                var complementValueType = GetNonNullableValueType(complementType!);
                if (complementValueType is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: not null } enumType)
                    complementValueType = enumType.EnumUnderlyingType;
                EmitLiftedUnaryOperation(model.GetTypeInfo(expression.Operand).Type, () =>
                {
                    AddInstruction(OpCode.INVERT);
                    // INVERT produces a signed result; unsigned complements retain their width even in checked code.
                    switch (complementValueType.SpecialType)
                    {
                        case SpecialType.System_Byte:
                            Push(byte.MaxValue);
                            AddInstruction(OpCode.AND);
                            break;
                        case SpecialType.System_UInt16:
                            Push(ushort.MaxValue);
                            AddInstruction(OpCode.AND);
                            break;
                        case SpecialType.System_UInt32:
                            Push(uint.MaxValue);
                            AddInstruction(OpCode.AND);
                            break;
                        case SpecialType.System_UInt64:
                            Push(ulong.MaxValue);
                            AddInstruction(OpCode.AND);
                            break;
                    }
                });
                break;
            case "!":
                ConvertExpression(model, expression.Operand);
                EmitLiftedUnaryOperation(model.GetTypeInfo(expression.Operand).Type, () => AddInstruction(OpCode.NOT));
                break;
            case "++":
            case "--":
                ConvertPreIncrementOrDecrementExpression(model, expression);
                break;
            case "^":
                if (!HasActiveElementReceiver(model, expression))
                {
                    throw new CompilationException(expression, DiagnosticId.SyntaxNotSupported,
                        "Standalone from-end Index expressions are not supported. Store the distance as an int and inline '^' in an element or range access, for example values[^distance] or values[^distance..].");
                }
                if (TryGetUserDefinedIndexerLengthGetter(model, expression, out ITypeSymbol? lengthReceiverType) is IMethodSymbol lengthGetter)
                {
                    ConvertExpression(model, expression.Operand);
                    AddInstruction(OpCode.OVER);
                    CallMethodWithConvention(model, lengthGetter, receiverType: lengthReceiverType);
                    AddInstruction(OpCode.SWAP);
                    AddInstruction(OpCode.SUB);
                    break;
                }
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.SIZE);
                ConvertExpression(model, expression.Operand);
                AddInstruction(OpCode.SUB);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression.OperatorToken, $"Prefix unary operator '{expression.OperatorToken.ValueText}' is not supported. Supported operators are: +, -, ~, !, ++, --, and ^.");
        }
    }

    private static bool HasActiveElementReceiver(SemanticModel model, PrefixUnaryExpressionSyntax expression)
    {
        SyntaxNode current = expression;
        while (true)
        {
            switch (current.Parent)
            {
                case ParenthesizedExpressionSyntax parenthesized
                    when ReferenceEquals(parenthesized.Expression, current):
                    current = parenthesized;
                    break;
                case CheckedExpressionSyntax checkedExpression
                    when ReferenceEquals(checkedExpression.Expression, current):
                    current = checkedExpression;
                    break;
                case CastExpressionSyntax cast
                    when ReferenceEquals(cast.Expression, current) && IsIdentityIndexCast(model, cast):
                    current = cast;
                    break;
                case PostfixUnaryExpressionSyntax postfix
                    when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression)
                        && ReferenceEquals(postfix.Operand, current):
                    current = postfix;
                    break;
                case ConditionalExpressionSyntax conditional
                    when ReferenceEquals(conditional.WhenTrue, current)
                        || ReferenceEquals(conditional.WhenFalse, current):
                    current = conditional;
                    break;
                case SwitchExpressionArmSyntax arm
                    when ReferenceEquals(arm.Expression, current)
                        && arm.Parent is SwitchExpressionSyntax switchExpression:
                    current = switchExpression;
                    break;
                case RangeExpressionSyntax range
                    when ReferenceEquals(range.LeftOperand, current)
                        || ReferenceEquals(range.RightOperand, current):
                    current = range;
                    break;
                case ArgumentSyntax argument when ReferenceEquals(argument.Expression, current):
                    return HasBuiltInElementReceiver(model, argument);
                default:
                    return false;
            }
        }
    }

    private static bool IsIdentityIndexCast(SemanticModel model, CastExpressionSyntax expression)
    {
        INamedTypeSymbol? indexType = model.Compilation.GetTypeByMetadataName("System.Index");
        return indexType is not null
            && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(expression.Type).Type, indexType)
            && model.ClassifyConversion(expression.Expression, indexType).IsIdentity;
    }

    private static bool HasBuiltInElementReceiver(SemanticModel model, ArgumentSyntax argument)
    {
        SyntaxNode? elementAccess = argument.Parent?.Parent;
        ITypeSymbol? receiverType = elementAccess switch
        {
            ElementAccessExpressionSyntax accessExpression => model.GetTypeInfo(accessExpression.Expression).Type,
            ElementBindingExpressionSyntax binding
                when binding.Parent is ConditionalAccessExpressionSyntax conditionalAccess
                => model.GetTypeInfo(conditionalAccess.Expression).Type,
            _ => null
        };

        if (receiverType is IArrayTypeSymbol || receiverType?.SpecialType == SpecialType.System_String)
            return true;

        if (elementAccess is not ExpressionSyntax boundExpression ||
            model.GetSymbolInfo(boundExpression).Symbol is not IPropertySymbol property)
            return false;

        int argumentIndex = elementAccess switch
        {
            ElementAccessExpressionSyntax access => access.ArgumentList.Arguments.IndexOf(argument),
            ElementBindingExpressionSyntax binding => binding.ArgumentList.Arguments.IndexOf(argument),
            _ => -1
        };

        return argumentIndex >= 0 && argumentIndex < property.Parameters.Length &&
            property.Parameters[argumentIndex].Type.SpecialType == SpecialType.System_Int32;
    }

    private static IMethodSymbol? TryGetUserDefinedIndexerLengthGetter(SemanticModel model, PrefixUnaryExpressionSyntax expression, out ITypeSymbol? receiverType)
    {
        receiverType = null;
        SyntaxNode? current = expression;
        while (current is not null && current is not ArgumentSyntax)
            current = current.Parent;

        if (current?.Parent?.Parent is not ElementAccessExpressionSyntax elementAccess ||
            model.GetSymbolInfo(elementAccess).Symbol is not IPropertySymbol property ||
            property.ContainingType.SpecialType == SpecialType.System_String ||
            property.ContainingType.IsReadOnlySpanOfByte() ||
            (property.GetMethod is not null && HasDeclarativeLowering(property.GetMethod)) ||
            (property.SetMethod is not null && HasDeclarativeLowering(property.SetMethod)))
            return null;

        receiverType = model.GetTypeInfo(elementAccess.Expression).Type;

        IImplicitIndexerReferenceOperation? implicitIndexer = model.GetOperation(elementAccess) as IImplicitIndexerReferenceOperation;
        if (implicitIndexer is null && elementAccess.Parent is not null)
        {
            implicitIndexer = model.GetOperation(elementAccess.Parent) switch
            {
                ISimpleAssignmentOperation assignment => assignment.Target as IImplicitIndexerReferenceOperation,
                IIncrementOrDecrementOperation increment => increment.Target as IImplicitIndexerReferenceOperation,
                _ => null
            };
        }

        return (implicitIndexer?.LengthSymbol as IPropertySymbol)?.GetMethod;
    }

    private void ConvertPreIncrementOrDecrementExpression(SemanticModel model, PrefixUnaryExpressionSyntax expression)
    {
        switch (expression.Operand)
        {
            case ElementAccessExpressionSyntax operand:
                ConvertElementAccessPreIncrementOrDecrementExpression(model, expression.OperatorToken, operand);
                break;
            case IdentifierNameSyntax operand:
                ConvertIdentifierNamePreIncrementOrDecrementExpression(model, expression.OperatorToken, operand);
                break;
            case MemberAccessExpressionSyntax operand:
                ConvertMemberAccessPreIncrementOrDecrementExpression(model, expression.OperatorToken, operand);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression, $"Prefix increment/decrement can only be applied to element access, identifiers, or member access expressions. Found: {expression.Operand.GetType().Name}");
        }
    }

    private void ConvertElementAccessPreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, ElementAccessExpressionSyntax operand)
    {
        if (model.GetSymbolInfo(operand).Symbol is IPropertySymbol property)
        {
            if (operand.ArgumentList.Arguments.Count != 1)
                throw new CompilationException(operand.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {operand.ArgumentList.Arguments}");
            if (!NeedInstanceConstructor(property.GetMethod!))
            {
                EmitIgnoredReceiverIfNeeded(model, property, operand.Expression);
                ConvertExpression(model, operand.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.DUP);
                CallMethodWithConvention(model, property.GetMethod!, CallingConvention.StdCall, operand.Expression);
                EmitIncrementOrDecrement(operatorToken, property.Type, model);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE3);
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, operand.Expression);
            }
            else
            {
                ConvertExpression(model, operand.Expression);
                ConvertExpression(model, operand.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                CallMethodWithConvention(model, property.GetMethod!, CallingConvention.StdCall, operand.Expression);
                EmitIncrementOrDecrement(operatorToken, property.Type, model);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, operand.Expression);
            }
        }
        else
        {
            IArrayTypeSymbol? arrayType = model.GetTypeInfo(operand.Expression).Type as IArrayTypeSymbol;
            if (arrayType is not null && arrayType.Rank > 1)
            {
                EnsureMultiDimensionalArguments(operand.ArgumentList.Arguments, arrayType.Rank, operand.ArgumentList);
                ConvertExpression(model, operand.Expression);
                EmitArrayDimensionNavigation(model, operand.ArgumentList.Arguments, arrayType.Rank - 1);
                ConvertExpression(model, operand.ArgumentList.Arguments[operand.ArgumentList.Arguments.Count - 1].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.PICKITEM);
                EmitIncrementOrDecrement(operatorToken, model.GetTypeInfo(operand).Type, model);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
                AddInstruction(OpCode.SETITEM);
            }
            else
            {
                if (operand.ArgumentList.Arguments.Count != 1)
                    throw new CompilationException(operand.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {operand.ArgumentList.Arguments}");
                ConvertExpression(model, operand.Expression);
                ConvertExpression(model, operand.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.PICKITEM);
                EmitIncrementOrDecrement(operatorToken, model.GetTypeInfo(operand).Type, model);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
                AddInstruction(OpCode.SETITEM);
            }
        }
    }

    private void ConvertIdentifierNamePreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IdentifierNameSyntax operand)
    {
        ISymbol symbol = model.GetSymbolInfo(operand).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldIdentifierNamePreIncrementOrDecrementExpression(model, operatorToken, field);
                break;
            case ILocalSymbol local:
                ConvertLocalIdentifierNamePreIncrementOrDecrementExpression(model, operatorToken, local);
                break;
            case IParameterSymbol parameter:
                ConvertParameterIdentifierNamePreIncrementOrDecrementExpression(model, operatorToken, parameter);
                break;
            case IPropertySymbol property:
                ConvertPropertyIdentifierNamePreIncrementOrDecrementExpression(model, operatorToken, property);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(operand, $"Prefix increment/decrement cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertFieldIdentifierNamePreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IFieldSymbol symbol)
    {
        if (symbol.IsStatic)
        {
            byte index = AddStaticField(symbol, model.Compilation);
            AccessSlot(OpCode.LDSFLD, index);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.DUP);
            AccessSlot(OpCode.STSFLD, index);
        }
        else
        {
            int index = GetInstanceFieldIndex(symbol);
            AddInstruction(OpCode.LDARG0);
            AddInstruction(OpCode.DUP);
            Push(index);
            AddInstruction(OpCode.PICKITEM);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.TUCK);
            Push(index);
            AddInstruction(OpCode.SWAP);
            AddInstruction(OpCode.SETITEM);
        }
    }

    private void ConvertLocalIdentifierNamePreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, ILocalSymbol symbol)
    {
        LdLocSlot(symbol);
        EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
        AddInstruction(OpCode.DUP);
        StLocSlot(symbol);
    }

    private void ConvertParameterIdentifierNamePreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IParameterSymbol symbol)
    {
        LdArgSlot(symbol);
        EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
        AddInstruction(OpCode.DUP);
        StArgSlot(symbol);
    }

    private void ConvertPropertyIdentifierNamePreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IPropertySymbol symbol)
    {
        bool isImplicitThis = !symbol.IsStatic;
        if (!NeedInstanceConstructor(symbol.GetMethod!))
        {
            CallMethodWithConvention(model, symbol.GetMethod!, isImplicitThis: isImplicitThis);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, symbol.SetMethod!, isImplicitThis: isImplicitThis);
        }
        else
        {
            AddInstruction(OpCode.LDARG0);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, symbol.GetMethod!, isImplicitThis: isImplicitThis);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.TUCK);
            CallMethodWithConvention(model, symbol.SetMethod!, CallingConvention.StdCall, isImplicitThis: isImplicitThis);
        }
    }

    private void ConvertMemberAccessPreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, MemberAccessExpressionSyntax operand)
    {
        ISymbol symbol = model.GetSymbolInfo(operand).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldMemberAccessPreIncrementOrDecrementExpression(model, operatorToken, operand, field);
                break;
            case IPropertySymbol property:
                ConvertPropertyMemberAccessPreIncrementOrDecrementExpression(model, operatorToken, operand, property);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(operand, $"Prefix increment/decrement cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertFieldMemberAccessPreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, MemberAccessExpressionSyntax operand, IFieldSymbol symbol)
    {
        if (symbol.IsStatic)
        {
            byte index = AddStaticField(symbol, model.Compilation);
            AccessSlot(OpCode.LDSFLD, index);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.DUP);
            AccessSlot(OpCode.STSFLD, index);
        }
        else
        {
            int index = GetInstanceFieldIndex(symbol);
            ConvertExpression(model, operand.Expression);
            AddInstruction(OpCode.DUP);
            Push(index);
            AddInstruction(OpCode.PICKITEM);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.TUCK);
            Push(index);
            AddInstruction(OpCode.SWAP);
            AddInstruction(OpCode.SETITEM);
        }
    }

    private void ConvertPropertyMemberAccessPreIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, MemberAccessExpressionSyntax operand, IPropertySymbol symbol)
    {
        if (!NeedInstanceConstructor(symbol.GetMethod!))
        {
            EmitIgnoredReceiverIfNeeded(model, symbol, operand.Expression);
            CallMethodWithConvention(model, symbol.GetMethod!, CallingConvention.Cdecl, operand.Expression);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, symbol.SetMethod!, CallingConvention.Cdecl, operand.Expression);
        }
        else
        {
            ConvertExpression(model, operand.Expression);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, symbol.GetMethod!, CallingConvention.Cdecl, operand.Expression);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AddInstruction(OpCode.TUCK);
            CallMethodWithConvention(model, symbol.SetMethod!, CallingConvention.StdCall, operand.Expression);
        }
    }

    private void EmitIncrementOrDecrement(SyntaxToken operatorToken, ITypeSymbol? typeSymbol, SemanticModel? model = null)
    {
        // An increment/decrement bound to a user-defined operator lowers to a call to the
        // operator method. The old value of the target is on top of the stack, which is
        // exactly the single argument the operator method takes.
        SyntaxNode? operatorNode = operatorToken.Parent;
        if (model is not null &&
            operatorNode is PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax &&
            model.GetSymbolInfo(operatorNode).Symbol is IMethodSymbol operatorSymbol &&
            operatorSymbol is { MethodKind: MethodKind.UserDefinedOperator, IsImplicitlyDeclared: false } &&
            IsDeclaredByCurrentCompilation(model, operatorSymbol))
        {
            if (model.GetOperation(operatorNode) is IIncrementOrDecrementOperation { IsLifted: true })
                EmitLiftedUnaryOperation(typeSymbol, () => EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, operatorSymbol))));
            else
                EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, operatorSymbol)));
            return;
        }

        EmitLiftedUnaryOperation(typeSymbol, () =>
        {
            AddInstruction(operatorToken.ValueText switch
            {
                "++" => OpCode.INC,
                "--" => OpCode.DEC,
                _ => throw CompilationException.UnsupportedSyntax(operatorToken, $"Invalid increment/decrement operator '{operatorToken.ValueText}'. Only '++' and '--' are supported.")
            });
            if (typeSymbol != null) EnsureIntegerInRange(typeSymbol);
        });
    }

    private void EmitLiftedUnaryOperation(ITypeSymbol? typeSymbol, Action emitOperation)
    {
        if (typeSymbol is not INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            emitOperation();
            return;
        }

        var endTarget = new JumpTarget();
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIF_L, endTarget);
        emitOperation();
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void EmitNegativeInteger(ITypeSymbol? typeSymbol)
    {
        if (typeSymbol is null) return;
        while (typeSymbol.NullableAnnotation == NullableAnnotation.Annotated)
        {
            // Supporting nullable integer like `byte?`
            typeSymbol = ((INamedTypeSymbol)typeSymbol).TypeArguments.First();
        }

        if (typeSymbol.Name != "Int32" && typeSymbol.Name != "Int64")
        {
            //  -sbyte, -byte, -short, -ushort, -char -> int, -int, -uint -> long
            AddInstruction(OpCode.NEGATE); // Emit NEGATE for other integer types
            return;
        }

        var minValue = typeSymbol.Name == "Int64" ? long.MinValue : int.MinValue; // int32 or int64

        JumpTarget negateTarget = new(), endTarget = new();
        AddInstruction(OpCode.DUP);
        Push(minValue);
        Jump(OpCode.JMPNE_L, negateTarget);

        if (_checkedStack.Peek()) // if `checked` is true, throw exception
        {
            AddInstruction(OpCode.THROW);
        }
        else // -int.MinValue == -int.MinValue, -long.MinValue == -long.MinValue, i.e. same value
        {
            Jump(endTarget);
        }
        negateTarget.Instruction = AddInstruction(OpCode.NEGATE);
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }
}
