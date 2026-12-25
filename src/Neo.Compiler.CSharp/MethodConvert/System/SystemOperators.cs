// Copyright (C) 2015-2026 The Neo Project.
//
// SystemOperators.cs file belongs to the neo project and is free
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
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{

    private void CatIfTopNotNull(SemanticModel model, ExpressionSyntax? operand, bool leftIsBuffer = false)
    {
        if (operand is not null && model.GetConstantValue(operand) is { HasValue: true, Value: var value })
        {
            if (value is null)
            {
                Drop();
                if (leftIsBuffer)
                    ChangeType(VM.Types.StackItemType.ByteString);
            }
            else
            {
                Cat();
                ChangeType(VM.Types.StackItemType.ByteString);
            }
            return;
        }

        JumpTarget catTarget = new(), endTarget = new();
        Dup();
        IsNull();
        JumpIfFalse(catTarget);
        Drop();
        JumpAlways(endTarget);
        catTarget.Instruction = Cat();
        if (!leftIsBuffer)
            ChangeType(VM.Types.StackItemType.ByteString);
        endTarget.Instruction = leftIsBuffer
            ? ChangeType(VM.Types.StackItemType.ByteString)
            : Nop();
    }

    /// <summary>
    /// Attempts to process system operators. Performs different processing operations based on the method symbol.
    /// </summary>
    /// <param name="model">The semantic model used to obtain detailed information about the symbol.</param>
    /// <param name="symbol">The method symbol to be processed.</param>
    /// <param name="arguments">An array of expression parameters.</param>
    /// <returns>True if system operators are successfully processed; otherwise, false.</returns>
    private bool TryProcessSystemOperators(SemanticModel model, IMethodSymbol symbol, params ExpressionSyntax[] arguments)
    {
        switch (symbol.ToString())
        {
            //Handles cases of equality operator (==), comparing whether two objects or strings are equal.
            case "object.operator ==(object, object)":
            case "string.operator ==(string, string)":
                ConvertExpression(model, arguments[0]);
                ConvertExpression(model, arguments[1]);
                Equal();
                return true;
            //Handles cases of inequality operator (!=), comparing whether two objects are not equal.
            case "object.operator !=(object, object)":
                ConvertExpression(model, arguments[0]);
                ConvertExpression(model, arguments[1]);
                NotEqual();
                return true;
            //Handles cases of string concatenation operator (+), concatenating two strings into one.
            case "string.operator +(string, string)":
                {
                    bool leftIsFreshByteArray = TryConvertFreshByteArrayCastForByteConsumer(model, arguments[0], out bool leftIsBuffer);
                    if (!leftIsFreshByteArray)
                    {
                        ConvertExpression(model, arguments[0]);
                        CoalesceNullStringToEmpty(model, arguments[0]);
                    }
                    if (TryConvertFreshByteArrayCastForByteConsumer(model, arguments[1], out _))
                    {
                        Cat();
                        ChangeType(VM.Types.StackItemType.ByteString);
                    }
                    else
                    {
                        ConvertExpression(model, arguments[1]);
                        CatIfTopNotNull(model, arguments[1], leftIsBuffer);
                    }
                    return true;
                }
            //Handles cases of string concatenation operator (+), concatenating a string with an object.
            //Unsupported interpolation: object
            case "string.operator +(string, object)":
                {
                    bool leftIsFreshByteArray = TryConvertFreshByteArrayCastForByteConsumer(model, arguments[0], out bool leftIsBuffer);
                    if (!leftIsFreshByteArray)
                    {
                        ConvertExpression(model, arguments[0]);
                        CoalesceNullStringToEmpty(model, arguments[0]);
                    }
                    if (ConvertObjectToString(model, arguments[1]))
                    {
                        CatIfTopNotNull(model, arguments[1], leftIsBuffer);
                    }
                    else
                    {
                        Cat();
                        ChangeType(VM.Types.StackItemType.ByteString);
                    }
                    return true;
                }
            //Handles cases of string concatenation operator (+), concatenating an object with a string.
            //Unsupported interpolation: object
            case "string.operator +(object, string)":
                if (ConvertObjectToString(model, arguments[0]))
                    CoalesceNullStringToEmpty(model, arguments[0]);
                if (TryConvertFreshByteArrayCastForByteConsumer(model, arguments[1], out _))
                {
                    Cat();
                    ChangeType(VM.Types.StackItemType.ByteString);
                }
                else
                {
                    ConvertExpression(model, arguments[1]);
                    CatIfTopNotNull(model, arguments[1]);
                }
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// C# treats a null string operand of concatenation as an empty string.
    /// Replace a possible null on top of the stack before CAT, which faults on Null.
    /// </summary>
    private void CoalesceNullStringToEmpty(SemanticModel model, ExpressionSyntax? operand = null)
    {
        if (operand is not null && model.GetConstantValue(operand) is { HasValue: true, Value: not null })
            return;

        JumpTarget nonNullTarget = new();
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIFNOT_L, nonNullTarget);
        AddInstruction(OpCode.DROP);
        Push(string.Empty);
        nonNullTarget.Instruction = AddInstruction(OpCode.NOP);
    }
}
