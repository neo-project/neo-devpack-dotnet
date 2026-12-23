// Copyright (C) 2015-2026 The Neo Project.
//
// LiteralExpression.cs file belongs to the neo project and is free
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
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Convert literal expression to NeoVM instructions
    /// </summary>
    /// <param name="model">The semantic model of the method</param>
    /// <param name="expression">The literal expression to convert</param>
    /// <example>
    /// <code>
    /// public void ExampleMethod()
    /// {
    ///     int intLiteral = 42;
    ///     string stringLiteral = "Hello, Neo!";
    ///     bool boolLiteral = true;
    ///     object nullLiteral = null;
    ///     int defaultLiteral = default;
    /// }
    /// </code>
    /// </example>
    private void ConvertLiteralExpression(SemanticModel model, LiteralExpressionSyntax expression)
    {
        if (expression.IsKind(SyntaxKind.DefaultLiteralExpression))
        {
            ConvertDefaultLiteralExpression(model, expression);
        }
        else if (expression.IsKind(SyntaxKind.NullLiteralExpression))
        {
            AddInstruction(OpCode.PUSHNULL);
        }
        else if (expression.IsKind(SyntaxKind.Utf8StringLiteralExpression))
        {
            Push(Utility.StrictUTF8.GetBytes(expression.Token.ValueText));
        }
        else
        {
            throw CompilationException.UnsupportedSyntax(expression, $"Unsupported literal expression type. Use supported literals: numbers, strings, booleans, null, or default expressions.");
        }
    }

    /// <summary>
    /// Convert default literal expression to NeoVM instructions
    /// </summary>
    /// <param name="model">The semantic model of the method</param>
    /// <param name="expression">The literal expression to convert</param>
    /// <example>
    /// <code>
    /// public void ExampleMethod()
    /// {
    ///     int defaultLiteral = default;
    /// }
    /// </code>
    /// </example>
    private void ConvertDefaultLiteralExpression(SemanticModel model, LiteralExpressionSyntax expression)
    {
        var type = model.GetTypeInfo(expression).Type;
        if (type == null)
        {
            throw CompilationException.UnsupportedSyntax(expression, "Cannot determine type for default expression. Ensure the expression has a clear type context.");
        }

        ConvertDefaultValueForType(model, expression, type);
    }

    /// <summary>
    /// Convert default expression with explicit type to NeoVM instructions
    /// </summary>
    /// <param name="model">The semantic model of the method</param>
    /// <param name="expression">The default expression to convert</param>
    /// <example>
    /// <code>
    /// public void ExampleMethod()
    /// {
    ///     int? x = default(int?);
    /// }
    /// </code>
    /// </example>
    private void ConvertDefaultExpression(SemanticModel model, DefaultExpressionSyntax expression)
    {
        var type = model.GetTypeInfo(expression.Type).Type;
        if (type == null)
        {
            throw CompilationException.UnsupportedSyntax(expression, "Cannot determine type for default expression. Ensure the expression has a valid type.");
        }

        ConvertDefaultValueForType(model, expression, type);
    }

    /// <summary>
    /// Convert default value for a given type to NeoVM instructions
    /// </summary>
    private void ConvertDefaultValueForType(SemanticModel model, ExpressionSyntax expression, ITypeSymbol type)
    {
        type = ResolveTypeParameters(model, type);
        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                {
                    AddInstruction(OpCode.PUSHF);
                    break;
                }
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Decimal:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Char:
                AddInstruction(OpCode.PUSH0);
                break;
            case SpecialType.System_String:
            case SpecialType.System_Object:
                AddInstruction(OpCode.PUSHNULL);
                break;
            default:
                if (type.ToString() == "System.Numerics.BigInteger")
                {
                    // BigInteger's default value is 0
                    AddInstruction(OpCode.PUSH0);
                }
                else if (type.IsReferenceType)
                {
                    AddInstruction(OpCode.PUSHNULL);
                }
                else if (type.TypeKind == TypeKind.Enum)
                {
                    // An enum's default value is its underlying zero, not a struct.
                    AddInstruction(OpCode.PUSH0);
                }
                else if (type.IsReadOnlySpanOfByte())
                {
                    Push(Array.Empty<byte>());
                }
                else if (type.IsValueType)
                {
                    // Check if this is Nullable<T>
                    if (type is INamedTypeSymbol namedType &&
                        namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                    {
                        // For Nullable<T>, default should be null, not an empty struct
                        AddInstruction(OpCode.PUSHNULL);
                    }
                    else
                    {
                        // Keep the struct's field layout without running field initializers.
                        CreateDefaultStruct(type);
                    }
                }
                else
                {
                    throw CompilationException.UnsupportedSyntax(expression, $"Unsupported type '{type}' for default expression. Use supported types: primitives, strings, or custom structs.");
                }
                break;
        }
    }
}
