// Copyright (C) 2015-2026 The Neo Project.
//
// UnaryExpression.PostfixUnary.cs file belongs to the neo project and is free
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
using Neo.VM;
using System;
using System.Runtime.InteropServices;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Converts the postfix operator into OpCodes.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about the postfix operator.</param>
    /// <param name="expression">The syntax representation of the postfix operator being converted.</param>
    /// <example>
    /// The result of x++ is the value of x before the operation, as the following example shows:
    /// <code>
    /// int i = 3;
    /// Runtime.Log(i.ToString());
    /// Runtime.Log(i++.ToString());
    /// Runtime.Log(i.ToString());
    /// </code>
    /// output: 3、3、4
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/arithmetic-operators#postfix-increment-operator">Postfix increment operator</seealso>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/null-forgiving">! (null-forgiving) operator</seealso>
    private void ConvertPostfixUnaryExpression(SemanticModel model, PostfixUnaryExpressionSyntax expression)
    {
        switch (expression.OperatorToken.ValueText)
        {
            case "++":
            case "--":
                ConvertPostIncrementOrDecrementExpression(model, expression);
                break;
            case "!":
                ConvertExpression(model, expression.Operand);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression.OperatorToken, $"Postfix unary operator '{expression.OperatorToken.ValueText}' is not supported. Supported operators are: ++, --, and ! (null-forgiving).");
        }
    }

    private void ConvertPostIncrementOrDecrementExpression(SemanticModel model, PostfixUnaryExpressionSyntax expression)
    {
        switch (expression.Operand)
        {
            case ElementAccessExpressionSyntax operand:
                ConvertElementAccessPostIncrementOrDecrementExpression(model, expression.OperatorToken, operand);
                break;
            case IdentifierNameSyntax operand:
                ConvertIdentifierNamePostIncrementOrDecrementExpression(model, expression.OperatorToken, operand);
                break;
            case MemberAccessExpressionSyntax operand:
                ConvertMemberAccessPostIncrementOrDecrementExpression(model, expression.OperatorToken, operand);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression, $"Postfix increment/decrement can only be applied to element access, identifiers, or member access expressions. Found: {expression.Operand.GetType().Name}");
        }
    }

    private void ConvertElementAccessPostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, ElementAccessExpressionSyntax operand)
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
                AddInstruction(OpCode.TUCK);
                EmitIncrementOrDecrement(operatorToken, property.Type, model);
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.StdCall, operand.Expression);
            }
            else
            {
                ConvertExpression(model, operand.Expression);
                ConvertExpression(model, operand.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                CallMethodWithConvention(model, property.GetMethod!, CallingConvention.StdCall, operand.Expression);
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
                EmitIncrementOrDecrement(operatorToken, property.Type, model);
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.StdCall, operand.Expression);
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
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
                EmitIncrementOrDecrement(operatorToken, model.GetTypeInfo(operand).Type, model);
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
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
                EmitIncrementOrDecrement(operatorToken, model.GetTypeInfo(operand).Type, model);
                AddInstruction(OpCode.SETITEM);
            }
        }
    }

    private void ConvertIdentifierNamePostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IdentifierNameSyntax operand)
    {
        ISymbol symbol = model.GetSymbolInfo(operand).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldIdentifierNamePostIncrementOrDecrementExpression(model, operatorToken, field);
                break;
            case ILocalSymbol local:
                ConvertLocalIdentifierNamePostIncrementOrDecrementExpression(model, operatorToken, local);
                break;
            case IParameterSymbol parameter:
                ConvertParameterIdentifierNamePostIncrementOrDecrementExpression(model, operatorToken, parameter);
                break;
            case IPropertySymbol property:
                ConvertPropertyIdentifierNamePostIncrementOrDecrementExpression(model, operatorToken, property);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(operand, $"Postfix increment/decrement cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertFieldIdentifierNamePostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IFieldSymbol symbol)
    {
        if (symbol.IsStatic)
        {
            byte index = AddStaticField(symbol, model.Compilation);
            AccessSlot(OpCode.LDSFLD, index);
            AddInstruction(OpCode.DUP);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AccessSlot(OpCode.STSFLD, index);
        }
        else
        {
            int index = GetInstanceFieldIndex(symbol);
            AddInstruction(OpCode.LDARG0);
            AddInstruction(OpCode.DUP);
            Push(index);
            AddInstruction(OpCode.PICKITEM);
            AddInstruction(OpCode.TUCK);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            Push(index);
            AddInstruction(OpCode.SWAP);
            AddInstruction(OpCode.SETITEM);
        }
    }

    private void ConvertLocalIdentifierNamePostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, ILocalSymbol symbol)
    {
        LdLocSlot(symbol);
        AddInstruction(OpCode.DUP);
        EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
        StLocSlot(symbol);
    }

    private void ConvertParameterIdentifierNamePostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IParameterSymbol symbol)
    {
        LdArgSlot(symbol);
        AddInstruction(OpCode.DUP);
        EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
        StArgSlot(symbol);
    }

    private void ConvertPropertyIdentifierNamePostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, IPropertySymbol symbol)
    {
        bool isImplicitThis = !symbol.IsStatic;
        if (!NeedInstanceConstructor(symbol.GetMethod!))
        {
            CallMethodWithConvention(model, symbol.GetMethod!, isImplicitThis: isImplicitThis);
            AddInstruction(OpCode.DUP);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            CallMethodWithConvention(model, symbol.SetMethod!, isImplicitThis: isImplicitThis);
        }
        else
        {
            AddInstruction(OpCode.LDARG0);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, symbol.GetMethod!, isImplicitThis: isImplicitThis);
            AddInstruction(OpCode.TUCK);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            CallMethodWithConvention(model, symbol.SetMethod!, CallingConvention.StdCall, isImplicitThis: isImplicitThis);
        }
    }

    private void ConvertMemberAccessPostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, MemberAccessExpressionSyntax operand)
    {
        ISymbol symbol = model.GetSymbolInfo(operand).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldMemberAccessPostIncrementOrDecrementExpression(model, operatorToken, operand, field);
                break;
            case IPropertySymbol property:
                ConvertPropertyMemberAccessPostIncrementOrDecrementExpression(model, operatorToken, operand, property);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(operand, $"Postfix increment/decrement cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertFieldMemberAccessPostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, MemberAccessExpressionSyntax operand, IFieldSymbol symbol)
    {
        if (symbol.IsStatic)
        {
            byte index = AddStaticField(symbol, model.Compilation);
            AccessSlot(OpCode.LDSFLD, index);
            AddInstruction(OpCode.DUP);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            AccessSlot(OpCode.STSFLD, index);
        }
        else
        {
            int index = GetInstanceFieldIndex(symbol);
            ConvertExpression(model, operand.Expression);
            AddInstruction(OpCode.DUP);
            Push(index);
            AddInstruction(OpCode.PICKITEM);
            AddInstruction(OpCode.TUCK);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            Push(index);
            AddInstruction(OpCode.SWAP);
            AddInstruction(OpCode.SETITEM);
        }
    }

    private void ConvertPropertyMemberAccessPostIncrementOrDecrementExpression(SemanticModel model, SyntaxToken operatorToken, MemberAccessExpressionSyntax operand, IPropertySymbol symbol)
    {
        if (!NeedInstanceConstructor(symbol.GetMethod!))
        {
            EmitIgnoredReceiverIfNeeded(model, symbol, operand.Expression);
            CallMethodWithConvention(model, symbol.GetMethod!, CallingConvention.Cdecl, operand.Expression);
            AddInstruction(OpCode.DUP);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            CallMethodWithConvention(model, symbol.SetMethod!, CallingConvention.Cdecl, operand.Expression);
        }
        else
        {
            ConvertExpression(model, operand.Expression);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, symbol.GetMethod!, CallingConvention.Cdecl, operand.Expression);
            AddInstruction(OpCode.TUCK);
            EmitIncrementOrDecrement(operatorToken, symbol.Type, model);
            CallMethodWithConvention(model, symbol.SetMethod!, CallingConvention.StdCall, operand.Expression);
        }
    }
}
