// Copyright (C) 2015-2026 The Neo Project.
//
// SystemCall.String.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private enum SplitSeparatorKind
    {
        Char,
        String,
        CharArray,
        StringArray,
    }

    private bool TryProcessStringConstructor(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<ArgumentSyntax> arguments)
    {
        if (!IsStringCharCountConstructor(symbol))
            return false;

        if (arguments.Count != 2)
            throw new CompilationException(symbol, DiagnosticId.InvalidArgument, "string(char, int) requires exactly two arguments.");

        var charExpression = GetConstructorArgument(arguments, symbol.Parameters[0], symbol);
        var countExpression = GetConstructorArgument(arguments, symbol.Parameters[1], symbol);
        var charConstant = model.GetConstantValue(charExpression);
        var countConstant = model.GetConstantValue(countExpression);

        ValidateConstantStringCharCountSize(countExpression, charConstant, countConstant);

        if (charConstant.HasValue && charConstant.Value is char character &&
            countConstant.HasValue && countConstant.Value is int repeatCount &&
            repeatCount >= 0)
        {
            Push(new string(NormalizeCharForUtf8(character), repeatCount));
            return true;
        }

        EmitStringCharCountConstructor(model, charExpression, countExpression, charConstant);
        return true;
    }

    private static bool IsStringCharCountConstructor(IMethodSymbol symbol)
    {
        return symbol.MethodKind == MethodKind.Constructor &&
               symbol.ContainingType.SpecialType == SpecialType.System_String &&
               symbol.Parameters.Length == 2 &&
               symbol.Parameters[0].Type.SpecialType == SpecialType.System_Char &&
               symbol.Parameters[1].Type.SpecialType == SpecialType.System_Int32;
    }

    private static ExpressionSyntax GetConstructorArgument(IReadOnlyList<ArgumentSyntax> arguments, IParameterSymbol parameter, IMethodSymbol symbol)
    {
        foreach (var argument in arguments)
        {
            if (argument.NameColon?.Name.Identifier.ValueText == parameter.Name)
                return argument.Expression;
        }

        if (parameter.Ordinal < arguments.Count && arguments[parameter.Ordinal].NameColon is null)
            return arguments[parameter.Ordinal].Expression;

        throw new CompilationException(symbol, DiagnosticId.InvalidArgument, $"string(char, int) requires an argument for '{parameter.Name}'.");
    }

    private static void ValidateConstantStringCharCountSize(ExpressionSyntax countExpression, Optional<object?> charConstant, Optional<object?> countConstant)
    {
        if (!countConstant.HasValue || countConstant.Value is not int repeatCount || repeatCount < 0)
            return;

        long maxItemSize = ExecutionEngineLimits.Default.MaxItemSize;
        long byteCount = repeatCount;
        if (charConstant.HasValue && charConstant.Value is char character)
            byteCount *= Encoding.UTF8.GetByteCount(NormalizeCharForUtf8(character).ToString());

        if (byteCount > maxItemSize)
            throw new CompilationException(countExpression, DiagnosticId.InvalidArgument, $"String byte length {byteCount} exceeds VM max item size {maxItemSize}.");
    }

    private void EmitStringCharCountConstructor(SemanticModel model, ExpressionSyntax charExpression, ExpressionSyntax countExpression, Optional<object?> charConstant)
    {
        using var tempScope = PreserveAnonymousVariables();
        byte charSlot = AddAnonymousVariable();
        byte countSlot = AddAnonymousVariable();

        // Named arguments may be reordered, but C# still evaluates them in source order.
        bool countFirst = countExpression.SpanStart < charExpression.SpanStart;
        if (countFirst)
            EvaluateCount();

        if (charConstant.HasValue && charConstant.Value is char character)
        {
            Push(NormalizeCharForUtf8(character).ToString());
        }
        else
        {
            ConvertExpression(model, charExpression);
            ConvertCharToUtf8(toByteString: false);
        }
        StLoc(charSlot);

        if (!countFirst)
            EvaluateCount();

        JumpTarget validCountTarget = new();
        LdLoc(countSlot);
        Push(0);
        JumpIfGreaterOrEqual(validCountTarget);
        Push("Negative count");
        Throw();

        validCountTarget.Instruction = Push(""); // [result]
        JumpTarget conditionTarget = new();
        JumpTarget endTarget = new();
        conditionTarget.Instruction = LdLoc(countSlot);
        Push(0);
        JumpIfLessOrEqual(endTarget);

        LdLoc(charSlot);                      // [result, unit]
        Cat();                                // [result']
        LdLoc(countSlot);
        Dec();
        StLoc(countSlot);
        JumpAlways(conditionTarget);

        endTarget.Instruction = Nop();
        ChangeType(StackItemType.ByteString);

        void EvaluateCount()
        {
            ConvertExpression(model, countExpression);
            StLoc(countSlot);
        }
    }

    private static void HandleStringPickItem(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression,
        IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        methodConvert.PickItem();
    }

    private static void HandleStringLength(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        methodConvert.Size();
    }

    private static void HandleStringContains(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        if (symbol.Parameters.Length == 1 && symbol.Parameters[0].Type.SpecialType == SpecialType.System_Char)
            methodConvert.ConvertCharToUtf8(toByteString: false);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memorySearch", 2, true);
        methodConvert.Push0();
        methodConvert.Ge();
    }

    private static void HandleStringStartsWith(MethodConvert methodConvert, SemanticModel model,
        IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        JumpTarget endTarget = new();
        if (TryGetConstantArgument(model, symbol, "value", arguments, out string? value))
        {
            var valueBytes = Utility.StrictUTF8.GetBytes(value!);
            if (valueBytes.Length == 1)
            {
                if (instanceExpression is not null)
                    methodConvert.ConvertExpression(model, instanceExpression);

                JumpTarget nonEmptyTarget = new();
                methodConvert.Dup();                                      // [source, source]
                methodConvert.Size();                                     // [source, sourceSize]
                methodConvert.JumpIfTrue(nonEmptyTarget);                 // [source]
                methodConvert.Drop();                                     // []
                methodConvert.PushF();                                    // An empty source can not start with the value.
                methodConvert.JumpAlways(endTarget);

                nonEmptyTarget.Instruction = methodConvert.Nop();
                methodConvert.PickItem(0);                                // [source[0]]
                methodConvert.Push(valueBytes[0]);                        // [source[0], value]
                methodConvert.NumEqual();                                 // [bool]

                endTarget.Instruction = methodConvert.Nop();
                return;
            }

            if (valueBytes.Length > 1)
            {
                HandleStringStartsWithConstant(methodConvert, model, instanceExpression, valueBytes);
                return;
            }
        }

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        JumpTarget compareTarget = new();
        methodConvert.Over();                 // [value, source]
        methodConvert.Size();                 // [value, source, value-size]
        methodConvert.Over();                 // [value, source, value-size, source]
        methodConvert.Size();                 // [value, source, value-size, source-size]
        methodConvert.Over();                 // [value, source, value-size, source-size, value-size]
        methodConvert.JumpIfGreaterOrEqual(compareTarget); // [value, source, value-size]
        methodConvert.Drop(3);
        methodConvert.PushF();
        methodConvert.JumpAlways(endTarget);
        compareTarget.Instruction = methodConvert.Left(null);
        methodConvert.ChangeType(StackItemType.ByteString); // [value, source[:value-size]]
        methodConvert.Equal();                              // [result]
        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleStringStartsWithConstant(MethodConvert methodConvert, SemanticModel model, ExpressionSyntax? instanceExpression, byte[] valueBytes)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        JumpTarget validCountTarget = new();
        JumpTarget endTarget = new();
        methodConvert.Dup();                                      // [source, source]
        methodConvert.Size();                                     // [source, sourceSize]
        methodConvert.Push(valueBytes.Length);                    // [source, sourceSize, valueSize]
        methodConvert.JumpIfGreaterOrEqual(validCountTarget);     // [source]
        methodConvert.Drop();                                     // []
        methodConvert.PushF();                                    // source shorter than value.
        methodConvert.JumpAlways(endTarget);

        validCountTarget.Instruction = methodConvert.Push(valueBytes.Length); // [source, valueSize]
        methodConvert.Left(null);                                 // [prefix]
        methodConvert.ChangeType(StackItemType.ByteString);       // [prefix]
        methodConvert.Push(valueBytes);                           // [prefix, value]
        methodConvert.Equal();                                    // [bool]

        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleStringIndexOf(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null &&
            symbol.Parameters.Length == 1 &&
            symbol.Parameters[0].Type.SpecialType == SpecialType.System_String &&
            TryGetConstantArgument(model, symbol, "value", arguments, out string? constantValue) &&
            constantValue is { Length: 0 })
        {
            JumpTarget nonNullTarget = new();
            JumpTarget endTarget = new();
            methodConvert.ConvertExpression(model, instanceExpression); // [source]
            methodConvert.Dup();                                        // [source, source]
            methodConvert.IsNull();                                     // [source, isNull]
            methodConvert.JumpIfNot(nonNullTarget);                     // [source]
            methodConvert.Push("");                                     // [null, ""]
            methodConvert.Swap();                                       // ["", null]
            methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memorySearch", 2, true);
            methodConvert.JumpAlways(endTarget);
            nonNullTarget.Instruction = methodConvert.Drop();           // []
            methodConvert.Push(0);                                      // [0]
            endTarget.Instruction = methodConvert.Nop();
            return;
        }

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, CallingConvention.StdCall);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memorySearch", 2, true);
    }

    private static void HandleStringLastIndexOf(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        methodConvert.Push(true);                                    // [true]
        methodConvert.ConvertExpression(model, instanceExpression!); // [true, string]
        methodConvert.Dup();                                         // [true, string, string]
        methodConvert.Size();                                        // [true, string, size]

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        methodConvert.Rot(); // [true, size, value, string]

        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memorySearch", 4, true);
    }

    private static void HandleStringSplit(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (symbol.Parameters.Length == 0)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, "string.Split() without separators is not supported.");

        var separatorParameterType = symbol.Parameters[0].Type;
        SplitSeparatorKind separatorKind = separatorParameterType switch
        {
            { SpecialType: SpecialType.System_Char } => SplitSeparatorKind.Char,
            { SpecialType: SpecialType.System_String } => SplitSeparatorKind.String,
            IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Char } => SplitSeparatorKind.CharArray,
            IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_String } => SplitSeparatorKind.StringArray,
            _ => throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, $"Unsupported string.Split separator type '{separatorParameterType}'.")
        };

        var parameters = symbol.Parameters;
        int optionsParameterIndex = -1;
        int countParameterIndex = -1;
        for (int i = 1; i < parameters.Length; i++)
        {
            ITypeSymbol paramType = parameters[i].Type;
            if (paramType.SpecialType == SpecialType.System_Int32)
            {
                countParameterIndex = i;
                continue;
            }
            if (paramType.ToDisplayString() == "System.StringSplitOptions")
            {
                optionsParameterIndex = i;
                continue;
            }
            throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, $"Unsupported parameter type '{paramType}' in string.Split overload.");
        }

        bool hasOptions = optionsParameterIndex >= 0;
        bool hasCount = countParameterIndex >= 0;

        bool substituteArraySeparator = separatorKind is SplitSeparatorKind.CharArray or SplitSeparatorKind.StringArray;
        char? arrayCharSeparator = null;
        string? arrayStringSeparator = null;

        if (substituteArraySeparator)
        {
            if (arguments is null)
                throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unable to analyze separator array for string.Split.");

            if (!TryGetArgument(model, arguments, 0, out var separatorArgument))
                throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported argument syntax for string.Split separator.");

            if (!TryExtractSingleSeparator(model, separatorArgument.Expression, separatorKind, out arrayCharSeparator, out arrayStringSeparator, out var errorNode))
                throw new CompilationException(errorNode, DiagnosticId.SyntaxNotSupported, "Only single-element constant separator arrays are supported for string.Split.");

            separatorKind = separatorKind == SplitSeparatorKind.CharArray ? SplitSeparatorKind.Char : SplitSeparatorKind.String;
        }

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, CallingConvention.StdCall);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        byte strSlot = methodConvert.AddAnonymousVariable();
        byte separatorSlot = methodConvert.AddAnonymousVariable();
        byte optionsSlot = hasOptions ? methodConvert.AddAnonymousVariable() : (byte)0;
        byte countSlot = hasCount ? methodConvert.AddAnonymousVariable() : (byte)0;

        methodConvert.AccessSlot(OpCode.STLOC, strSlot);
        if (hasOptions)
            methodConvert.AccessSlot(OpCode.STLOC, optionsSlot);
        if (hasCount)
            methodConvert.AccessSlot(OpCode.STLOC, countSlot);
        methodConvert.AccessSlot(OpCode.STLOC, separatorSlot);

        if (substituteArraySeparator)
        {
            methodConvert.AccessSlot(OpCode.LDLOC, separatorSlot);
            methodConvert.Drop();

            if (arrayCharSeparator.HasValue)
                methodConvert.Push(NormalizeCharForUtf8(arrayCharSeparator.Value).ToString());
            else
                methodConvert.Push(arrayStringSeparator!);

            methodConvert.AccessSlot(OpCode.STLOC, separatorSlot);
        }

        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.ChangeType(StackItemType.ByteString);
        methodConvert.AccessSlot(OpCode.STLOC, strSlot);
        if (separatorKind == SplitSeparatorKind.Char && !substituteArraySeparator)
        {
            var separatorConstant = TryGetArgument(model, arguments, 0, out var charSeparatorSyntax)
                ? model.GetConstantValue(charSeparatorSyntax.Expression)
                : default;
            if (separatorConstant.HasValue && separatorConstant.Value is char constantChar)
            {
                methodConvert.Push(NormalizeCharForUtf8(constantChar).ToString());
            }
            else
            {
                methodConvert.AccessSlot(OpCode.LDLOC, separatorSlot);
                methodConvert.ConvertCharToUtf8(toByteString: true);
            }
            methodConvert.AccessSlot(OpCode.STLOC, separatorSlot);
        }
        else if (!substituteArraySeparator)
        {
            methodConvert.AccessSlot(OpCode.LDLOC, separatorSlot);
            methodConvert.ChangeType(StackItemType.ByteString);
            methodConvert.AccessSlot(OpCode.STLOC, separatorSlot);
        }

        if (hasCount && TryGetArgument(model, arguments, countParameterIndex, out var countSyntax))
        {
            var countValue = model.GetConstantValue(countSyntax.Expression);
            if (!countValue.HasValue || countValue.Value is not int countInt || countInt != int.MaxValue)
                throw new CompilationException(countSyntax, DiagnosticId.SyntaxNotSupported, "Only the default count value is supported for string.Split.");
        }

        if (!hasOptions)
        {
            methodConvert.AccessSlot(OpCode.LDLOC, separatorSlot);
            methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
            methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "stringSplit", 2, true);
            return;
        }

        bool removeEmptyEntries = false;
        if (hasOptions && TryGetArgument(model, arguments, optionsParameterIndex, out var optionSyntax))
        {
            var constantValue = model.GetConstantValue(optionSyntax.Expression);
            if (!constantValue.HasValue)
                throw new CompilationException(optionSyntax, DiagnosticId.SyntaxNotSupported, "StringSplitOptions must be a compile-time constant.");

            int optionInt = constantValue.Value switch
            {
                int i => i,
                StringSplitOptions opt => (int)opt,
                _ => throw new CompilationException(optionSyntax, DiagnosticId.SyntaxNotSupported, "Unsupported StringSplitOptions value."),
            };

            var options = (StringSplitOptions)optionInt;
            if ((options & ~StringSplitOptions.RemoveEmptyEntries) != 0)
                throw new CompilationException(optionSyntax, DiagnosticId.SyntaxNotSupported, "Only StringSplitOptions.None and RemoveEmptyEntries are supported.");

            removeEmptyEntries = options.HasFlag(StringSplitOptions.RemoveEmptyEntries);
        }

        if (removeEmptyEntries)
            methodConvert.PushT();
        else
            methodConvert.PushF();

        methodConvert.AccessSlot(OpCode.LDLOC, separatorSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "stringSplit", 3, true);

        static bool TryGetArgument(SemanticModel semanticModel, IReadOnlyList<SyntaxNode>? args, int index, out ArgumentSyntax argument)
        {
            if (args is not null)
            {
                foreach (SyntaxNode syntax in args)
                {
                    if (syntax is ArgumentSyntax argSyntax
                        && semanticModel.GetOperation(argSyntax) is IArgumentOperation { Parameter: { } parameter }
                        && parameter.Ordinal == index)
                    {
                        argument = argSyntax;
                        return true;
                    }
                }
            }
            argument = null!;
            return false;
        }

        static bool TryExtractSingleSeparator(SemanticModel semanticModel, ExpressionSyntax expression, SplitSeparatorKind kind, out char? charSeparator, out string? stringSeparator, out SyntaxNode errorNode)
        {
            charSeparator = null;
            stringSeparator = null;
            errorNode = expression;

            static SeparatedSyntaxList<ExpressionSyntax>? GetInitializerExpressions(ExpressionSyntax expr) =>
                expr switch
                {
                    ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
                    ImplicitArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
                    InitializerExpressionSyntax initializer => initializer.Expressions,
                    _ => null
                };

            var initializerExpressions = GetInitializerExpressions(expression);
            if (initializerExpressions is null || initializerExpressions.Value.Count != 1)
                return false;

            var elementExpression = initializerExpressions.Value[0];
            var elementValue = semanticModel.GetConstantValue(elementExpression);
            if (!elementValue.HasValue)
            {
                errorNode = elementExpression;
                return false;
            }

            switch (kind)
            {
                case SplitSeparatorKind.CharArray:
                    if (elementValue.Value is char c)
                    {
                        charSeparator = c;
                        return true;
                    }
                    if (elementValue.Value is string s && s.Length == 1)
                    {
                        charSeparator = s[0];
                        return true;
                    }
                    errorNode = elementExpression;
                    return false;

                case SplitSeparatorKind.StringArray:
                    if (elementValue.Value is string strValue)
                    {
                        stringSeparator = strValue;
                        return true;
                    }
                    if (elementValue.Value is char charValue)
                    {
                        stringSeparator = charValue.ToString();
                        return true;
                    }
                    errorNode = elementExpression;
                    return false;

                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// Handles the string.EndsWith method by checking if a string ends with a specified substring.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    /// <remarks>
    /// Algorithm: Compares the end portion of the string with the target substring
    /// </remarks>
    private static void HandleStringEndsWith(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (TryGetConstantArgument(model, symbol, "value", arguments, out string? value))
        {
            HandleStringEndsWithConstant(methodConvert, model, instanceExpression, value!);
            return;
        }

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        JumpTarget compareTarget = new(), endTarget = new();
        methodConvert.Over();                                 // [value, source, value]
        methodConvert.Size();                                 // [value, source, valueSize]
        methodConvert.Over();                                 // [value, source, valueSize, source]
        methodConvert.Size();                                 // [value, source, valueSize, sourceSize]
        methodConvert.Over();                                 // [value, source, valueSize, sourceSize, valueSize]
        methodConvert.JumpIfGreaterOrEqual(compareTarget);    // [value, source, valueSize]
        methodConvert.Drop(3);                                // []
        methodConvert.PushF();                                // source shorter than value.
        methodConvert.JumpAlways(endTarget);

        compareTarget.Instruction = methodConvert.Right(null);    // [value, suffix]
        methodConvert.ChangeType(StackItemType.ByteString);       // [value, suffix]
        methodConvert.Equal();                                    // [bool]
        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleStringEndsWithConstant(MethodConvert methodConvert, SemanticModel model, ExpressionSyntax? instanceExpression, string value)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        if (value.Length == 0)
        {
            methodConvert.Drop();                                 // Any string ends with an empty value.
            methodConvert.Push(true);
            return;
        }

        JumpTarget endTarget = new();
        methodConvert.Dup();                                      // [source, source]
        methodConvert.Size();                                     // [source, sourceSize]

        var valueBytes = Utility.StrictUTF8.GetBytes(value);
        if (valueBytes.Length == 1)
        {
            JumpTarget nonEmptyTarget = new();
            methodConvert.Dup();                                      // [source, sourceSize, sourceSize]
            methodConvert.JumpIfTrue(nonEmptyTarget);                 // [source, sourceSize]
            methodConvert.Drop(2);                                    // []
            methodConvert.PushF();                                    // An empty source can not end with the value.
            methodConvert.JumpAlways(endTarget);

            nonEmptyTarget.Instruction = methodConvert.Nop();
            methodConvert.Dec();                                      // [source, sourceSize - 1]
            methodConvert.PickItem();                                 // [source[^1]]
            methodConvert.Push(valueBytes[0]);                        // [source[^1], value]
            methodConvert.NumEqual();                                 // [bool]
        }
        else
        {
            JumpTarget validCountTarget = new();
            methodConvert.Push(valueBytes.Length);                    // [source, sourceSize, valueSize]
            methodConvert.JumpIfGreaterOrEqual(validCountTarget);     // [source]
            methodConvert.Drop();                                     // []
            methodConvert.PushF();                                    // source shorter than value.
            methodConvert.JumpAlways(endTarget);

            validCountTarget.Instruction = methodConvert.Nop();
            methodConvert.Push(valueBytes.Length);                    // [source, valueSize]
            methodConvert.Right(null);                                // [source, suffix]
            methodConvert.ChangeType(StackItemType.ByteString);       // [source, suffix]
            methodConvert.Push(valueBytes);                           // [source, suffix, value]
            methodConvert.Equal();                                    // [bool]
        }
        endTarget.Instruction = methodConvert.Nop();
    }

    /// <summary>
    /// Handles string.Substring(startIndex, length).
    /// </summary>
    /// <remarks>
    /// The native SUBSTR opcode raises a non-catchable engine fault for an out-of-range
    /// start or length, so a C# catch block would never observe the
    /// <see cref="ArgumentOutOfRangeException"/> that .NET requires.
    /// </remarks>
    private static void HandleStringSubstring(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, CallingConvention.StdCall);

        bool startIsConstant = TryGetConstantArgument(model, symbol, "startIndex", arguments, out int startIndex);
        bool lengthIsConstant = TryGetConstantArgument(model, symbol, "length", arguments, out int length);
        if (startIsConstant || lengthIsConstant)
        {
            EmitStringSubstringWithConstants(methodConvert, startIsConstant ? startIndex : null, lengthIsConstant ? length : null);
            return;
        }

        using var tempScope = methodConvert.PreserveAnonymousVariables();
        byte lengthSlot = methodConvert.AddAnonymousVariable();
        byte startSlot = methodConvert.AddAnonymousVariable();
        byte sourceSlot = methodConvert.AddAnonymousVariable();
        methodConvert.StLoc(lengthSlot);       // [source, startIndex]
        methodConvert.StLoc(startSlot);        // [source]
        methodConvert.StLoc(sourceSlot);       // []

        JumpTarget startOk = new();
        methodConvert.LdLoc(startSlot);
        methodConvert.Push(0);
        methodConvert.JumpIfGreaterOrEqual(startOk);
        EmitSubstringThrow(methodConvert, "startIndex");
        startOk.Instruction = methodConvert.Nop();

        JumpTarget lengthFailed = new();
        methodConvert.LdLoc(lengthSlot);
        methodConvert.Push(0);
        methodConvert.JumpIfLess(lengthFailed);

        JumpTarget rangeOk = new();
        methodConvert.LdLoc(sourceSlot);
        methodConvert.Size();
        methodConvert.LdLoc(startSlot);
        methodConvert.LdLoc(lengthSlot);
        methodConvert.Add();
        methodConvert.JumpIfGreaterOrEqual(rangeOk);               // size >= startIndex + length

        lengthFailed.Instruction = methodConvert.Nop();
        EmitSubstringThrow(methodConvert, "length");
        rangeOk.Instruction = methodConvert.Nop();

        methodConvert.LdLoc(sourceSlot);
        methodConvert.LdLoc(startSlot);
        methodConvert.LdLoc(lengthSlot);
        methodConvert.SubStr();
        methodConvert.ChangeType(StackItemType.ByteString);        // Convert to ByteString
    }

    /// <summary>
    /// Emits Substring when at least one bound is a compile-time constant.
    /// </summary>
    private static void EmitStringSubstringWithConstants(MethodConvert methodConvert, int? startIndex, int? length)
    {
        if (startIndex < 0)
        {
            methodConvert.Drop(3);
            EmitSubstringThrow(methodConvert, "startIndex");
            return;
        }
        if (length < 0)
        {
            methodConvert.Drop(3);
            EmitSubstringThrow(methodConvert, "length");
            return;
        }

        if (startIndex.HasValue && length.HasValue)
        {
            if (length == 0)
            {
                JumpTarget inRange = new();
                methodConvert.Drop(2);
                methodConvert.Size();                              // [size]
                methodConvert.Push(startIndex.Value);              // [size, startIndex]
                methodConvert.JumpIfGreaterOrEqual(inRange);       // size >= startIndex
                EmitSubstringThrow(methodConvert, "length");
                inRange.Instruction = methodConvert.Nop();
                methodConvert.Push("");
                return;
            }

            JumpTarget rangeOk = new();
            methodConvert.Pick(2);                                 // [source, startIndex, length, source]
            methodConvert.Size();                                  // [source, startIndex, length, size]
            methodConvert.Push((long)startIndex.Value + length.Value); // [source, startIndex, length, size, end]
            methodConvert.JumpIfGreaterOrEqual(rangeOk);               // size >= end
            methodConvert.Drop(3);
            EmitSubstringThrow(methodConvert, "length");

            rangeOk.Instruction = methodConvert.Nop();
            methodConvert.SubStr();
            methodConvert.ChangeType(StackItemType.ByteString);
            return;
        }

        if (startIndex.HasValue)
        {
            JumpTarget rangeFailed = new();
            methodConvert.Dup();                            // [source, startIndex, length, length]
            methodConvert.Push(0);
            methodConvert.JumpIfLess(rangeFailed);          // length < 0

            JumpTarget rangeOk = new();
            methodConvert.Pick(2);                          // [source, startIndex, length, source]
            methodConvert.Size();                           // [source, startIndex, length, size]
            methodConvert.Over();                           // [source, startIndex, length, size, length]
            methodConvert.Push(startIndex.Value);
            methodConvert.Add();                            // [source, startIndex, length, size, startIndex + length]
            methodConvert.JumpIfGreaterOrEqual(rangeOk);    // size >= startIndex + length
            rangeFailed.Instruction = methodConvert.Nop();
            methodConvert.Drop(3);
            EmitSubstringThrow(methodConvert, "length");

            rangeOk.Instruction = methodConvert.Nop();
        }
        else  // Only length is constant
        {
            JumpTarget startFailed = new();
            methodConvert.Over();                                // [source, startIndex, length, startIndex]
            methodConvert.Push(0);
            methodConvert.JumpIfLess(startFailed);               // startIndex >= 0

            JumpTarget constantRangeOk = new();
            methodConvert.Pick(2);                                // [source, startIndex, length, source]
            methodConvert.Size();                                 // [source, startIndex, length, size]
            methodConvert.Pick(2);                                // [source, startIndex, length, size, startIndex]
            if (length > 0)
            {
                methodConvert.Push(length.Value);
                methodConvert.Add();                              // [source, startIndex, length, size, startIndex + length]
            }
            methodConvert.JumpIfGreaterOrEqual(constantRangeOk);  // size >= startIndex + length
            startFailed.Instruction = methodConvert.Drop(3);
            EmitSubstringThrow(methodConvert, "startIndex");

            constantRangeOk.Instruction = methodConvert.Nop();
            if (length == 0)
            {
                methodConvert.Drop(3);
                methodConvert.Push("");
                return;
            }
        }
        methodConvert.SubStr();
        methodConvert.ChangeType(StackItemType.ByteString);
    }

    /// <summary>
    /// Handles string.Substring(startIndex).
    /// </summary>
    /// <remarks>
    /// Like the two-argument overload, an out-of-range startIndex must surface as a
    /// catchable <see cref="ArgumentOutOfRangeException"/> rather than the native
    /// SUBSTR engine fault. The guard checks 0 &lt;= startIndex &lt;= size before
    /// computing the remaining length and lowering to RIGHT.
    /// </remarks>
    private static void HandleStringSubStringToEnd(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        JumpTarget invalidRange = new();
        JumpTarget rangeOk = new();
        methodConvert.Dup();                                      // [source, startIndex, startIndex]
        methodConvert.Push(0);                                    // [source, startIndex, startIndex, 0]
        methodConvert.JumpIfLess(invalidRange);                   // [source, startIndex]
        methodConvert.Over();                                     // [source, startIndex, source]
        methodConvert.Size();                                     // [source, startIndex, size]
        methodConvert.Over();                                     // [source, startIndex, size, startIndex]
        methodConvert.Over();                                     // [source, startIndex, size, startIndex, size]
        methodConvert.JumpIfLessOrEqual(rangeOk);                 // [source, startIndex, size]

        methodConvert.Drop();  // Drop the size
        invalidRange.Instruction = methodConvert.Nop();
        methodConvert.Drop(2); // Drop 'source' and 'startIndex'
        EmitSubstringThrow(methodConvert, "startIndex");
        rangeOk.Instruction = methodConvert.Nop();

        methodConvert.Swap();                                     // [source, size, startIndex]
        methodConvert.Sub();                                      // [source, size - startIndex]
        methodConvert.Right(null);
        methodConvert.ChangeType(StackItemType.ByteString);        // Convert to ByteString
    }

    /// <summary>
    /// Throws a catchable Substring range exception, restoring the evaluation stack to
    /// the nearest inline or method boundary first so outer temporaries are not leaked.
    /// </summary>
    private static void EmitSubstringThrow(MethodConvert methodConvert, string parameterName)
    {
        methodConvert.RestoreMethodStackDepth();
        methodConvert.Push(parameterName);
        methodConvert.Throw();
    }

    private static void HandleStringIsNullOrEmpty(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, CallingConvention.StdCall);
        JumpTarget endTarget = new();
        JumpTarget nullOrEmptyTarget = new();
        methodConvert.Dup();
        methodConvert.IsNull();
        methodConvert.JumpIfTrue(nullOrEmptyTarget);
        methodConvert.Size();
        methodConvert.Not();
        methodConvert.JumpAlways(endTarget);
        nullOrEmptyTarget.Instruction = methodConvert.Drop();
        methodConvert.PushT();
        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleStringIsNullOrWhiteSpace(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, CallingConvention.StdCall);

        JumpTarget falseTarget = new();
        JumpTarget trueTarget = new();
        JumpTarget loopStart = new();
        JumpTarget endTarget = new();

        byte strSlot = methodConvert.AddAnonymousVariable();
        byte lengthSlot = methodConvert.AddAnonymousVariable();
        byte indexSlot = methodConvert.AddAnonymousVariable();

        methodConvert.Dup();
        methodConvert.AccessSlot(OpCode.STLOC, strSlot);
        methodConvert.IsNull();
        methodConvert.JumpIfTrue(trueTarget);

        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.Size();
        methodConvert.AccessSlot(OpCode.STLOC, lengthSlot);

        methodConvert.Push(0);
        methodConvert.AccessSlot(OpCode.STLOC, indexSlot);

        loopStart.Instruction = methodConvert.Nop();
        methodConvert.AccessSlot(OpCode.LDLOC, indexSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, lengthSlot);
        methodConvert.JumpIfGreaterOrEqual(trueTarget);

        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, indexSlot);
        methodConvert.PickItem();
        CheckIsWhiteSpaceByte(methodConvert, falseTarget);

        methodConvert.AccessSlot(OpCode.LDLOC, indexSlot);
        methodConvert.Inc();
        methodConvert.AccessSlot(OpCode.STLOC, indexSlot);

        methodConvert.JumpAlways(loopStart);

        falseTarget.Instruction = methodConvert.PushF();
        methodConvert.JumpAlways(endTarget);

        trueTarget.Instruction = methodConvert.PushT();

        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleObjectEquals(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        methodConvert.Equal();
    }

    /// <summary>
    /// Handles string.Compare(strA, strB) using StdLib.MemoryCompare with null handling.
    /// </summary>
    /// <remarks>
    /// Behavior:
    /// - null == null =&gt; 0
    /// - null &lt; non-null =&gt; -1
    /// - non-null &gt; null =&gt; 1
    /// - otherwise uses StdLib.MemoryCompare for ordinal byte comparison
    /// </remarks>
    private static void HandleStringCompare(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        // A null left operand loses against everything, including the empty string, so its
        // result is ISNULL(right) - 1 (0 when both are null, -1 otherwise); ISNULL pushes a
        // Boolean, whose numeric value is exactly 0/1.
        JumpTarget leftNotNullTarget = new();
        JumpTarget bothNotNullTarget = new();
        JumpTarget endTarget = new();

        // if (left is null) -> ISNULL(right) - 1
        methodConvert.Dup();                                       // [right, left, left]
        methodConvert.IsNull();                                    // [right, left, isNull]
        methodConvert.JumpIfFalse(leftNotNullTarget);              // [right, left]

        methodConvert.Drop();                                      // [right]
        methodConvert.IsNull();                                    // [isNull]
        methodConvert.Dec();                                       // [0 | -1]
        methodConvert.JumpAlways(endTarget);

        // if (right is null) -> 1, otherwise StdLib.memoryCompare(left, right)
        leftNotNullTarget.Instruction = methodConvert.Nop();
        methodConvert.Over();                                      // [right, left, right]
        methodConvert.IsNull();
        methodConvert.JumpIfFalse(bothNotNullTarget);
        methodConvert.Drop(2);                                     // []
        methodConvert.Push(1);
        methodConvert.JumpAlways(endTarget);

        // [right, left] is exactly the order the native memoryCompare(mem, value) pops.
        bothNotNullTarget.Instruction = methodConvert.Nop();
        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memoryCompare", 2, true);

        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleBoolToString(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        JumpTarget trueTarget = new(), endTarget = new();
        methodConvert.JumpIfTrueLong(trueTarget);
        methodConvert.Push("False");
        methodConvert.JumpAlwaysLong(endTarget);
        trueTarget.Instruction = methodConvert.Push("True");
        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleCharToString(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is null)
            return;

        var constant = model.GetConstantValue(instanceExpression);
        if (constant.HasValue && constant.Value is char character)
        {
            methodConvert.Push(NormalizeCharForUtf8(character).ToString());
            return;
        }

        methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.ConvertCharToUtf8(toByteString: true);
    }

    private static char NormalizeCharForUtf8(char character)
    {
        return char.IsSurrogate(character) ? '\ufffd' : character;
    }

    /// <summary>
    /// Encodes one runtime UTF-16 code unit for Neo's UTF-8 string representation.
    /// Isolated surrogate code units cannot be represented and are replaced with U+FFFD.
    /// </summary>
    /// <remarks>
    /// Algorithm: The last byte of a multi-byte UTF-8 sequence is always in the range
    /// [0x80, 0xBF], so packing the whole sequence into a little-endian integer and subtracting
    /// 256<sup>n</sup> makes it negative, and the minimal two's complement representation used by
    /// CONVERT is then exactly the UTF-8 sequence. ASCII characters convert directly, and only
    /// '\0' needs a one byte string pushed because integer zero converts to an empty string.
    /// </remarks>
    private void ConvertCharToUtf8(bool toByteString)
    {
        byte charSlot = AddAnonymousVariable();
        AccessSlot(OpCode.STLOC, charSlot);

        JumpTarget asciiTarget = new();
        JumpTarget twoByteTarget = new();
        JumpTarget replacementTarget = new();
        JumpTarget asciiConvertTarget = new();
        JumpTarget endTarget = new();

        AccessSlot(OpCode.LDLOC, charSlot);
        Push(0x7f);
        JumpIfLessOrEqual(asciiTarget);

        AccessSlot(OpCode.LDLOC, charSlot);
        Push(0x7ff);
        JumpIfLessOrEqual(twoByteTarget);

        AccessSlot(OpCode.LDLOC, charSlot);
        Within(0xd800, 0xdfff);
        JumpIfTrue(replacementTarget);

        // 0xE0 | (c >> 12), 0x80 | ((c >> 6) & 0x3F) and 0x80 | (c & 0x3F) packed little-endian.
        AccessSlot(OpCode.LDLOC, charSlot);
        Push(0x3f);
        And();
        Push(16);
        ShL();
        AccessSlot(OpCode.LDLOC, charSlot);
        Push(6);
        ShR();
        Push(0x3f);
        And();
        Push(8);
        ShL();
        Add();
        AccessSlot(OpCode.LDLOC, charSlot);
        Push(12);
        ShR();
        Push(0x0f);
        And();
        Add();
        Push(-0x7f7f20);                       // 0x8080E0 - 0x1000000
        Add();
        if (toByteString) ChangeType(StackItemType.ByteString);
        JumpAlways(endTarget);

        replacementTarget.Instruction = Push("\ufffd");
        JumpAlways(endTarget);

        // 0xC0 | (c >> 6) and 0x80 | (c & 0x3F) packed little-endian.
        twoByteTarget.Instruction = Nop();
        AccessSlot(OpCode.LDLOC, charSlot);
        Push(0x3f);
        And();
        Push(8);
        ShL();
        AccessSlot(OpCode.LDLOC, charSlot);
        Push(6);
        ShR();
        Add();
        Push(-0x7f40);                         // 0x80C0 - 0x10000
        Add();
        if (toByteString) ChangeType(StackItemType.ByteString);
        JumpAlways(endTarget);

        asciiTarget.Instruction = Nop();
        AccessSlot(OpCode.LDLOC, charSlot);
        Dup();
        JumpIfTrue(asciiConvertTarget);
        Drop();
        Push([(byte)0]);                // '\0' converts to an empty string
        JumpAlways(endTarget);

        asciiConvertTarget.Instruction = Nop();
        if (toByteString) ChangeType(StackItemType.ByteString);

        endTarget.Instruction = Nop();
        RemoveAnonymousVariable(charSlot);
    }

    /// <summary>
    /// Converts a NeoVM <see cref="string"/> (<see cref="StackItemType.ByteString"/> in UTF-8 or <see langword="null"/>)
    /// into an array of UTF-16 code units backing <see cref="ReadOnlySpan{T}"/> of <see cref="char"/>.
    /// </summary>
    private void EmitStringToCharSpan(SemanticModel model)
    {
        EmitCall(_context.GetOrAddStringToCharSpanHelper(model));
    }

    internal void ConvertStringToCharSpanHelper()
    {
        AccessSlot(OpCode.LDARG, 0);
        EmitStringToCharSpanBody();
        _instructions.Insert(0, new Instruction
        {
            OpCode = OpCode.INITSLOT,
            Operand = [(byte)_localsCount, 1]
        });
        FinalizeMethod();
        if (_context.Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Basic))
            Optimizer.BasicOptimizer.RemoveNops(_instructions);
        _startTarget.Instruction = _instructions[0];
    }

    private void EmitStringToCharSpanBody()
    {
        using var tempScope = PreserveAnonymousVariables();
        byte strSlot = AddAnonymousVariable();
        byte resultSlot = AddAnonymousVariable();
        byte lengthSlot = AddAnonymousVariable();
        byte indexSlot = AddAnonymousVariable();
        byte b0Slot = AddAnonymousVariable();
        byte codePointSlot = AddAnonymousVariable();

        JumpTarget notNullTarget = new();
        JumpTarget doneTarget = new();
        JumpTarget loopCondition = new();
        JumpTarget loopBody = new();
        JumpTarget twoByteTarget = new();
        JumpTarget threeByteTarget = new();
        JumpTarget fourByteTarget = new();
        JumpTarget invalidTarget = new();

        void EmitReadContinuationByte(int offset, JumpTarget validTarget)
        {
            AccessSlot(OpCode.LDLOC, strSlot);
            AccessSlot(OpCode.LDLOC, indexSlot);
            if (offset == 1)
            {
                AddInstruction(OpCode.INC);
            }
            else
            {
                Push(offset);
                AddInstruction(OpCode.ADD);
            }
            AddInstruction(OpCode.PICKITEM);
            AddInstruction(OpCode.DUP);
            Push(0xC0);
            AddInstruction(OpCode.AND);
            Push(0x80);
            Jump(OpCode.JMPEQ_L, validTarget);
            AddInstruction(OpCode.DROP);
            Jump(OpCode.JMP_L, invalidTarget);
        }

        // null -> empty ReadOnlySpan<char>
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIFNOT_L, notNullTarget);
        AddInstruction(OpCode.DROP);
        AddInstruction(OpCode.NEWARRAY0);
        Jump(OpCode.JMP_L, doneTarget);

        notNullTarget.Instruction = AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, strSlot);
        AddInstruction(OpCode.SIZE);
        AccessSlot(OpCode.STLOC, lengthSlot);
        AddInstruction(OpCode.NEWARRAY0);
        AccessSlot(OpCode.STLOC, resultSlot);
        Push(0);
        AccessSlot(OpCode.STLOC, indexSlot);
        Jump(OpCode.JMP_L, loopCondition);

        // 1-byte ASCII: 0x00..0x7F
        loopBody.Instruction = AccessSlot(OpCode.LDLOC, strSlot);
        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, b0Slot);
        Push(0x80);
        Jump(OpCode.JMPGE_L, twoByteTarget);
        AccessSlot(OpCode.LDLOC, resultSlot);
        AccessSlot(OpCode.LDLOC, b0Slot);
        AddInstruction(OpCode.APPEND);
        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.INC);
        AccessSlot(OpCode.STLOC, indexSlot);
        Jump(OpCode.JMP_L, loopCondition);

        // 2-byte UTF-8: 0xC2..0xDF, 0x80..0xBF -> U+0080..U+07FF
        twoByteTarget.Instruction = AccessSlot(OpCode.LDLOC, b0Slot);
        Push(0xE0);
        Jump(OpCode.JMPGE_L, threeByteTarget);
        AccessSlot(OpCode.LDLOC, b0Slot);
        Push(0xC2);
        Jump(OpCode.JMPLT_L, invalidTarget);
        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.INC);
        AccessSlot(OpCode.LDLOC, lengthSlot);
        Jump(OpCode.JMPGE_L, invalidTarget);

        JumpTarget twoByteValid = new();
        EmitReadContinuationByte(1, twoByteValid);
        twoByteValid.Instruction = Push(0x3F);
        AddInstruction(OpCode.AND);
        AccessSlot(OpCode.LDLOC, b0Slot);
        Push(0x1F);
        AddInstruction(OpCode.AND);
        Push(6);
        AddInstruction(OpCode.SHL);
        AddInstruction(OpCode.OR);
        AccessSlot(OpCode.LDLOC, resultSlot);
        AddInstruction(OpCode.SWAP);
        AddInstruction(OpCode.APPEND);
        AccessSlot(OpCode.LDLOC, indexSlot);
        Push(2);
        AddInstruction(OpCode.ADD);
        AccessSlot(OpCode.STLOC, indexSlot);
        Jump(OpCode.JMP_L, loopCondition);

        // 3-byte UTF-8: 0xE0..0xEF -> U+0800..U+FFFF (excluding surrogates)
        threeByteTarget.Instruction = AccessSlot(OpCode.LDLOC, b0Slot);
        Push(0xF0);
        Jump(OpCode.JMPGE_L, fourByteTarget);
        AccessSlot(OpCode.LDLOC, indexSlot);
        Push(2);
        AddInstruction(OpCode.ADD);
        AccessSlot(OpCode.LDLOC, lengthSlot);
        Jump(OpCode.JMPGE_L, invalidTarget);

        JumpTarget threeByteB1Valid = new();
        EmitReadContinuationByte(1, threeByteB1Valid);
        threeByteB1Valid.Instruction = Push(0x3F);
        AddInstruction(OpCode.AND);
        Push(6);
        AddInstruction(OpCode.SHL);
        AccessSlot(OpCode.LDLOC, b0Slot);
        Push(0x0F);
        AddInstruction(OpCode.AND);
        Push(12);
        AddInstruction(OpCode.SHL);
        AddInstruction(OpCode.OR);
        AccessSlot(OpCode.STLOC, codePointSlot);

        JumpTarget threeByteB2Valid = new();
        EmitReadContinuationByte(2, threeByteB2Valid);
        threeByteB2Valid.Instruction = Push(0x3F);
        AddInstruction(OpCode.AND);
        AccessSlot(OpCode.LDLOC, codePointSlot);
        AddInstruction(OpCode.OR);
        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, codePointSlot);
        Push(0x800);
        Jump(OpCode.JMPLT_L, invalidTarget);
        AccessSlot(OpCode.LDLOC, codePointSlot);
        Within(0xD800, 0xDFFF);
        Jump(OpCode.JMPIF_L, invalidTarget);
        AccessSlot(OpCode.LDLOC, resultSlot);
        AccessSlot(OpCode.LDLOC, codePointSlot);
        AddInstruction(OpCode.APPEND);
        AccessSlot(OpCode.LDLOC, indexSlot);
        Push(3);
        AddInstruction(OpCode.ADD);
        AccessSlot(OpCode.STLOC, indexSlot);
        Jump(OpCode.JMP_L, loopCondition);

        // 4-byte UTF-8: 0xF0..0xF4 -> U+10000..U+10FFFF (UTF-16 surrogate pair)
        fourByteTarget.Instruction = AccessSlot(OpCode.LDLOC, b0Slot);
        Push(0xF4);
        Jump(OpCode.JMPGT_L, invalidTarget);
        AccessSlot(OpCode.LDLOC, indexSlot);
        Push(3);
        AddInstruction(OpCode.ADD);
        AccessSlot(OpCode.LDLOC, lengthSlot);
        Jump(OpCode.JMPGE_L, invalidTarget);

        JumpTarget fourByteB1Valid = new();
        EmitReadContinuationByte(1, fourByteB1Valid);
        fourByteB1Valid.Instruction = Push(0x3F);
        AddInstruction(OpCode.AND);
        Push(12);
        AddInstruction(OpCode.SHL);
        AccessSlot(OpCode.LDLOC, b0Slot);
        Push(0x07);
        AddInstruction(OpCode.AND);
        Push(18);
        AddInstruction(OpCode.SHL);
        AddInstruction(OpCode.OR);
        AccessSlot(OpCode.STLOC, codePointSlot);

        JumpTarget fourByteB2Valid = new();
        EmitReadContinuationByte(2, fourByteB2Valid);
        fourByteB2Valid.Instruction = Push(0x3F);
        AddInstruction(OpCode.AND);
        Push(6);
        AddInstruction(OpCode.SHL);
        AccessSlot(OpCode.LDLOC, codePointSlot);
        AddInstruction(OpCode.OR);
        AccessSlot(OpCode.STLOC, codePointSlot);

        JumpTarget fourByteB3Valid = new();
        EmitReadContinuationByte(3, fourByteB3Valid);
        fourByteB3Valid.Instruction = Push(0x3F);
        AddInstruction(OpCode.AND);
        AccessSlot(OpCode.LDLOC, codePointSlot);
        AddInstruction(OpCode.OR);
        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, codePointSlot);
        Within(0x10000, 0x10FFFF);
        Jump(OpCode.JMPIFNOT_L, invalidTarget);

        AccessSlot(OpCode.LDLOC, codePointSlot);
        Push(0x10000);
        AddInstruction(OpCode.SUB);
        AccessSlot(OpCode.STLOC, codePointSlot);

        // High surrogate: 0xD800 | (u >> 10)
        AccessSlot(OpCode.LDLOC, resultSlot);
        AccessSlot(OpCode.LDLOC, codePointSlot);
        Push(10);
        AddInstruction(OpCode.SHR);
        Push(0xD800);
        AddInstruction(OpCode.OR);
        AddInstruction(OpCode.APPEND);

        // Low surrogate: 0xDC00 | (u & 0x3FF)
        AccessSlot(OpCode.LDLOC, resultSlot);
        AccessSlot(OpCode.LDLOC, codePointSlot);
        Push(0x3FF);
        AddInstruction(OpCode.AND);
        Push(0xDC00);
        AddInstruction(OpCode.OR);
        AddInstruction(OpCode.APPEND);

        AccessSlot(OpCode.LDLOC, indexSlot);
        Push(4);
        AddInstruction(OpCode.ADD);
        AccessSlot(OpCode.STLOC, indexSlot);
        Jump(OpCode.JMP_L, loopCondition);

        // Invalid or truncated UTF-8 byte -> U+FFFD
        invalidTarget.Instruction = AccessSlot(OpCode.LDLOC, resultSlot);
        Push(0xFFFD);
        AddInstruction(OpCode.APPEND);
        AccessSlot(OpCode.LDLOC, indexSlot);
        AddInstruction(OpCode.INC);
        AccessSlot(OpCode.STLOC, indexSlot);

        loopCondition.Instruction = AccessSlot(OpCode.LDLOC, indexSlot);
        AccessSlot(OpCode.LDLOC, lengthSlot);
        Jump(OpCode.JMPLT_L, loopBody);
        AccessSlot(OpCode.LDLOC, resultSlot);

        doneTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    // Handler for object.ToString()
    private static void HandleObjectToString(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
        {
            ITypeSymbol? instanceType = model.GetTypeInfo(instanceExpression).Type;
            if (!IsSupportedObjectToStringType(instanceType))
            {
                string typeName = instanceType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "unknown";
                throw new CompilationException(instanceExpression, DiagnosticId.InvalidToStringType, $"ToString() is not supported for type '{typeName}'. Use StdLib.Serialize(...) for maps and arrays, or convert a supported primitive type.");
            }

            methodConvert.ConvertExpression(model, instanceExpression);
        }

        methodConvert.ChangeType(StackItemType.ByteString);
    }

    private static bool IsSupportedObjectToStringType(ITypeSymbol? type)
    {
        if (type?.SpecialType is SpecialType.System_String or SpecialType.System_Object)
            return true;

        return type?.ToString() switch
        {
            "char" or
            "Neo.SmartContract.Framework.ECPoint" or
            "Neo.SmartContract.Framework.ByteString" or
            "Neo.SmartContract.Framework.UInt160" or
            "Neo.SmartContract.Framework.UInt256" => true,
            _ => false
        };
    }

    // Handler for numeric types' ToString() methods
    private static void HandleToString(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "itoa", 1, true);
    }

    private static void HandleStringToString(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
    }

    /// <summary>
    /// Handles the string.Concat method by concatenating two strings with null handling.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    /// <remarks>
    /// Algorithm: Concatenates strings after converting null values to empty strings
    /// </remarks>
    private static void HandleStringConcat(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (arguments is not null && symbol.Parameters.Length == 2)
        {
            var expressions = MapArgumentExpressionsToParameters(symbol, arguments);
            if (expressions.TryGetValue(symbol.Parameters[0], out var first)
                && expressions.TryGetValue(symbol.Parameters[1], out var second))
            {
                bool firstEmpty = IsConstantEmptyString(model, first);
                bool secondEmpty = IsConstantEmptyString(model, second);
                if (firstEmpty || secondEmpty)
                {
                    // Constant empty operands have no side effects, so only the other operand is evaluated.
                    if (firstEmpty && secondEmpty)
                    {
                        methodConvert.Push("");
                        return;
                    }
                    var value = firstEmpty ? second : first;
                    methodConvert.ConvertExpression(model, value);
                    var notNull = new JumpTarget();
                    methodConvert.Dup();
                    methodConvert.IsNull();
                    methodConvert.JumpIfNot(notNull);
                    methodConvert.Drop();
                    methodConvert.Push("");
                    notNull.Instruction = methodConvert.Nop();
                    // Runtime strings can be backed by buffers, for example StringBuilder contents.
                    // Preserve Concat's byte-string result even when CAT is unnecessary.
                    if (!model.GetConstantValue(value).HasValue)
                        methodConvert.ChangeType(StackItemType.ByteString);
                    return;
                }
            }
        }

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        var firstNotNull = new JumpTarget();
        var secondNotNull = new JumpTarget();
        methodConvert.Dup();                                       // Duplicate first string
        methodConvert.IsNull();                                    // Check if null
        methodConvert.JumpIfNot(firstNotNull);                     // Jump if not null
        methodConvert.Drop();                                      // Drop null value
        methodConvert.Push("");                                    // Push empty string
        firstNotNull.Instruction = methodConvert.Nop();            // First not null target
        methodConvert.Swap();                                      // Swap strings
        methodConvert.Dup();                                       // Duplicate second string
        methodConvert.IsNull();                                    // Check if null
        methodConvert.JumpIfNot(secondNotNull);                    // Jump if not null
        methodConvert.Drop();                                      // Drop null value
        methodConvert.Push("");                                    // Push empty string
        secondNotNull.Instruction = methodConvert.Nop();           // Second not null target
        methodConvert.Cat();                                       // Concatenate strings
        methodConvert.ChangeType(StackItemType.ByteString);        // The CAT result is a buffer, so add CONVERT opcode.
    }

    private static bool IsConstantEmptyString(SemanticModel model, ExpressionSyntax expression)
    {
        var constant = model.GetConstantValue(expression);
        return constant.HasValue && constant.Value is string { Length: 0 };
    }

    private static void HandleStringPadLeft(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol,
        ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
        => EmitStringPad(methodConvert, model, symbol, instanceExpression, arguments, padLeft: true);

    private static void HandleStringPadRight(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol,
        ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
        => EmitStringPad(methodConvert, model, symbol, instanceExpression, arguments, padLeft: false);

    /// <summary>
    /// Handles string.PadLeft / string.PadRight by prepending or appending the padding
    /// character until the length reaches totalWidth. The string is returned unchanged when it
    /// is already at least totalWidth long (no truncation), matching .NET. The default padding
    /// character is a space (' ').
    /// </summary>
    /// <remarks>
    /// Width is measured in bytes, consistent with how the compiler treats string length
    /// (<see cref="OpCode.SIZE"/>); for ASCII text this matches .NET's character semantics.
    /// The padding character is encoded as its UTF-8 bytes, so non-ASCII fills stay valid
    /// strings. That allows the padding to be doubled and trimmed once instead of concatenating
    /// the character one byte group at a time.
    /// </remarks>
    private static void EmitStringPad(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol,
        ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments, bool padLeft)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, callingConvention: CallingConvention.StdCall);

        using var tempScope = methodConvert.PreserveAnonymousVariables();
        byte fillSlot = methodConvert.AddAnonymousVariable();
        byte padLengthSlot = methodConvert.AddAnonymousVariable();

        JumpTarget loopStart = new();
        JumpTarget loopEnd = new();
        JumpTarget noPaddingTarget = new();
        JumpTarget endTarget = new();

        // stack: [string, count, char]
        // Store the padding character (default is a space) before measuring the padding.
        if (arguments?.Count < 2) methodConvert.Push(' ');
        methodConvert.AccessSlot(OpCode.STLOC, fillSlot);          // stack: [string, count]

        // reps = totalWidth - size(str), keeping the string on the stack.
        methodConvert.Over();                                      // stack: [string, count, string]
        methodConvert.Size();
        methodConvert.Sub();                                       // stack: [string, reps]
        methodConvert.Dup();
        methodConvert.Push0();
        methodConvert.Jump(OpCode.JMPLE_L, noPaddingTarget);        // UTF-8 encoding can exceed a short branch.
        methodConvert.AccessSlot(OpCode.STLOC, padLengthSlot);     // stack: [string]

        // Encode the fill as UTF-8, then padLength = reps * size(fill).
        methodConvert.AccessSlot(OpCode.LDLOC, fillSlot);
        methodConvert.ConvertCharToUtf8(toByteString: true);
        methodConvert.AccessSlot(OpCode.STLOC, fillSlot);          // stack: [string]
        methodConvert.AccessSlot(OpCode.LDLOC, fillSlot);
        methodConvert.Size();                                      // stack: [string, size(fill)]
        methodConvert.AccessSlot(OpCode.LDLOC, padLengthSlot);
        methodConvert.Mul();                                       // stack: [string, padLength]
        methodConvert.AccessSlot(OpCode.STLOC, padLengthSlot);     // stack: [string]

        // Double the fill until it covers padLength bytes, keeping the padding on the stack.
        methodConvert.AccessSlot(OpCode.LDLOC, fillSlot);          // stack: [string, pad]
        loopStart.Instruction = methodConvert.Nop();
        methodConvert.Dup();                                       // stack: [string, pad, pad]
        methodConvert.Size();
        methodConvert.AccessSlot(OpCode.LDLOC, padLengthSlot);
        methodConvert.JumpIfGreaterOrEqual(loopEnd);               // stack: [string, pad]
        methodConvert.Dup();
        methodConvert.Cat();
        methodConvert.JumpAlways(loopStart);                       // stack: [string, pad * 2]
        loopEnd.Instruction = methodConvert.Nop();

        // Trim the padding to the exact number of bytes: [string, padding].
        methodConvert.AccessSlot(OpCode.LDLOC, padLengthSlot);
        methodConvert.Left(null);

        // Combine: PadLeft -> padding + str ; PadRight -> str + padding.
        if (padLeft)
            methodConvert.Swap();                                  // stack: [padding, string]
        methodConvert.Cat();
        methodConvert.ChangeType(StackItemType.ByteString);
        methodConvert.JumpAlways(endTarget);

        // The string is already at least as wide as requested.
        noPaddingTarget.Instruction = methodConvert.Drop();        // stack: [string]
        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleStringToLower(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol,
    ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        ConvertToLower(methodConvert);
    }

    /// <summary>
    /// Converts ASCII uppercase bytes to lowercase while preserving all other UTF-8 bytes.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <remarks>
    /// Algorithm: Copies the UTF-8 bytes into a mutable buffer, then rewrites only the ASCII uppercase bytes.
    /// </remarks>
    private static void ConvertToLower(MethodConvert methodConvert, bool preserveInput = false)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        byte sizeSlot = methodConvert.AddAnonymousVariable();
        byte indexSlot = methodConvert.AddAnonymousVariable();
        var loopStart = new JumpTarget();
        var loopEnd = new JumpTarget();
        var skipTarget = new JumpTarget();

        if (preserveInput)
            methodConvert.Dup();                                   // stack: [string]; duplicate the input when it must be preserved
        methodConvert.Dup();                                       // stack: [string]; keep one copy to measure and convert
        methodConvert.Size();                                      // stack: [string, string]; get string length
        methodConvert.Dup();                                       // stack: [string, size]; store the size
        methodConvert.StLoc(sizeSlot);                             // stack: [string, size, size]; store the size
        methodConvert.Left(null);                                  // stack: [string, size]; copy the string into a mutable buffer
        methodConvert.Push0();                                     // stack: [buffer]; initialize index to 0
        methodConvert.StLoc(indexSlot);                            // stack: [buffer, 0]

        loopStart.Instruction = methodConvert.LdLoc(indexSlot);    // stack: [buffer]; loop start, load index
        methodConvert.LdLoc(sizeSlot);                             // stack: [buffer, index]; load size
        methodConvert.JumpIfGreaterOrEqual(loopEnd);               // stack: [buffer, index, size]; exit if done
        methodConvert.Dup();                                       // stack: [buffer]; duplicate the buffer to read one byte
        methodConvert.LdLoc(indexSlot);                            // stack: [buffer, buffer]; load index
        methodConvert.PickItem();                                  // stack: [buffer, buffer, index]; read the byte at index
        methodConvert.Within('A', 'Z');                            // stack: [buffer, byte]; is it ASCII uppercase?
        methodConvert.JumpIfNot(skipTarget);                       // stack: [buffer, isUpper]; skip when it is not uppercase
        methodConvert.Dup();                                       // stack: [buffer]; duplicate the buffer to keep it
        methodConvert.Dup();                                       // stack: [buffer, buffer]; duplicate again for SETITEM
        methodConvert.LdLoc(indexSlot);                            // stack: [buffer, buffer, buffer]; load index
        methodConvert.PickItem();                                  // stack: [buffer, buffer, buffer, index]; read the byte again
        methodConvert.Push(32);                                    // stack: [buffer, buffer, byte]; push 32 (uppercase to lowercase delta)
        methodConvert.Add();                                       // stack: [buffer, buffer, byte, 32]; byte + 32
        methodConvert.LdLoc(indexSlot);                            // stack: [buffer, buffer, lower]; load index
        methodConvert.Swap();                                      // stack: [buffer, buffer, lower, index]; order for SETITEM
        methodConvert.SetItem();                                   // stack: [buffer, buffer, index, lower]; buffer[index] = lower
        skipTarget.Instruction = methodConvert.LdLoc(indexSlot);   // stack: [buffer]; load index
        methodConvert.Inc();                                       // stack: [buffer, index]; next byte
        methodConvert.StLoc(indexSlot);                            // stack: [buffer, index + 1]
        methodConvert.JumpAlways(loopStart);                       // stack: [buffer]; continue loop

        loopEnd.Instruction = methodConvert.ChangeType(StackItemType.ByteString); // stack: [buffer]; convert the buffer to a ByteString
    }

    /// <summary>
    /// Handles string.ToUpper by converting ASCII lowercase bytes to uppercase.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    /// <remarks>
    /// Algorithm: Iterates through UTF-8 bytes and preserves bytes outside the ASCII lowercase range.
    /// </remarks>
    private static void HandleStringToUpper(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        ConvertToUpper(methodConvert);
    }

    /// <summary>
    /// Converts ASCII lowercase bytes to uppercase while preserving all other UTF-8 bytes.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <remarks>
    /// Algorithm: Iterates through UTF-8 bytes, converting only the ASCII lowercase range.
    /// </remarks>
    private static void ConvertToUpper(MethodConvert methodConvert, bool preserveInput = false)
    {
        byte strSlot = methodConvert.AddAnonymousVariable();
        var loopStart = new JumpTarget();
        var loopEnd = new JumpTarget();
        var charIsLower = new JumpTarget();
        var appendAsciiByte = new JumpTarget();
        var copyOriginalByte = new JumpTarget();

        if (preserveInput)
            methodConvert.Dup();
        methodConvert.AccessSlot(OpCode.STLOC, strSlot);
        methodConvert.Push("");                                    // Create empty result string

        methodConvert.Push0();                                     // Initialize index to 0
        loopStart.Instruction = methodConvert.Nop();               // Loop start marker

        methodConvert.Dup();                                       // Duplicate index
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);           // Load string
        methodConvert.Size();                                      // Get string length
        methodConvert.JumpIfGreaterOrEqual(loopEnd);               // Exit if done

        methodConvert.Dup();                                       // Duplicate index
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);           // Load string
        methodConvert.Swap();                                      // Swap for PickItem
        methodConvert.PickItem();                                  // Get character at index
        methodConvert.Dup();                                       // Duplicate character
        methodConvert.Within('a', 'z');                            // Check if lowercase
        methodConvert.JumpIfTrue(charIsLower);                     // Jump if lowercase
        methodConvert.Dup();                                       // Integer zero converts to an empty byte string
        methodConvert.Push0();
        methodConvert.JumpIfLessOrEqual(copyOriginalByte);
        methodConvert.Dup();                                       // Preserve the byte while checking whether it is ASCII
        methodConvert.Push(0x80);
        methodConvert.JumpIfLess(appendAsciiByte);
        copyOriginalByte.Instruction = methodConvert.Nop();        // Copy NUL and non-ASCII bytes from the original string
        AppendCurrentStringByte(methodConvert, strSlot);
        methodConvert.JumpAlways(loopStart);

        appendAsciiByte.Instruction = methodConvert.Nop();
        AppendStringByte(methodConvert);
        methodConvert.JumpAlways(loopStart);                       // Continue loop

        charIsLower.Instruction = methodConvert.Nop();             // Lowercase processing
        methodConvert.Push(32);                                    // Push 32 (difference between uppercase and lowercase for ASCII)
        methodConvert.Sub();                                       // Subtract 32 to get uppercase for ASCII
        AppendStringByte(methodConvert);
        methodConvert.JumpAlways(loopStart);                       // Continue loop

        loopEnd.Instruction = methodConvert.Nop();                 // Loop end marker
        methodConvert.Drop();                                      // Drop index
        methodConvert.ChangeType(StackItemType.ByteString);        // Convert to ByteString
        methodConvert.RemoveAnonymousVariable(strSlot);
    }

    private static void AppendCurrentStringByte(MethodConvert methodConvert, byte strSlot)
    {
        methodConvert.Drop();
        methodConvert.Dup();
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.Swap();
        methodConvert.Push1();
        methodConvert.SubStr();
        AppendStringByte(methodConvert);
    }

    private static void AppendStringByte(MethodConvert methodConvert)
    {
        // stack: [result, index, char]
        methodConvert.Rot();   // [index, char, result]
        methodConvert.Swap();  // [index, result, char]
        methodConvert.Cat();   // [index, result']
        methodConvert.Swap();  // [result', index]
        methodConvert.Inc();   // [result', index+1]
    }

    /// <summary>
    /// Initializes the string length variable.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="stringIndex">Variable to store string</param>
    /// <param name="lengthIndex">Variable to store string length</param>
    /// <remarks>
    /// Algorithm: Gets string size and stores it in local variable
    /// </remarks>
    private static void InitStringLength(MethodConvert methodConvert, byte stringIndex, byte lengthIndex)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, stringIndex);       // Get string
        methodConvert.Size();                                      // Get string size
        methodConvert.AccessSlot(OpCode.STLOC, lengthIndex);       // Store in local variable
    }

    /// <summary>
    /// Gets the string length from a local variable.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="lengthIndex">Variable containing string length</param>
    /// <returns>String length on stack</returns>
    private static void GetStringLength(MethodConvert methodConvert, byte lengthIndex)
        => methodConvert.AccessSlot(OpCode.LDLOC, lengthIndex);

    /// <summary>
    /// Initializes the start index variable to 0.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="startIndex">Variable to store start index</param>
    /// <remarks>
    /// Algorithm: Sets start index to 0 for trimming operations
    /// </remarks>
    private static void InitStartIndex(MethodConvert methodConvert, byte startIndex)
    {
        methodConvert.Push(0);                                     // Push initial value 0
        methodConvert.AccessSlot(OpCode.STLOC, startIndex);        // Store in local variable
    }

    /// <summary>
    /// Initializes the end index variable to string length - 1.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="endIndex">Variable to store end index</param>
    /// <param name="lengthIndex">Variable containing string length</param>
    /// <remarks>
    /// Algorithm: Sets end index to last character position
    /// </remarks>
    private static void InitEndIndex(MethodConvert methodConvert, byte endIndex, byte lengthIndex)
    {
        GetStringLength(methodConvert, lengthIndex);               // Get string length
        methodConvert.Dec();                                       // Subtract 1 for last index
        methodConvert.AccessSlot(OpCode.STLOC, endIndex);          // Store in local variable
    }

    /// <summary>
    /// Gets the end index from a local variable.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="endIndex">Variable containing end index</param>
    /// <returns>End index on stack</returns>
    private static void GetEndIndex(MethodConvert methodConvert, byte endIndex) => methodConvert.AccessSlot(OpCode.LDLOC, endIndex);


    /// <summary>
    /// Gets the start index from a local variable.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="startIndex">Variable containing start index</param>
    /// <returns>Start index on stack</returns>
    private static void GetStartIndex(MethodConvert methodConvert, byte startIndex) => methodConvert.AccessSlot(OpCode.LDLOC, startIndex);

    /// <summary>
    /// Checks if start index is less than string length.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopEnd">Jump target for loop end</param>
    /// <param name="startIndex">Variable containing start index</param>
    /// <param name="lengthIndex">Variable containing string length</param>
    /// <remarks>
    /// Algorithm: Exits loop if start index >= string length
    /// </remarks>
    private static void CheckStartIndex(MethodConvert methodConvert, JumpTarget loopEnd, byte startIndex, byte lengthIndex)
    {
        GetStartIndex(methodConvert, startIndex);                  // Get start index
        GetStringLength(methodConvert, lengthIndex);                    // Get string length
        methodConvert.JumpIfGreaterOrEqual(loopEnd);               //  Check if index < length, Exit if not less than
    }

    /// <summary>
    /// Increments start index and loops back.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopStart">Jump target for loop start</param>
    /// <param name="startIndex">Variable containing start index</param>
    /// <remarks>
    /// Algorithm: Increments start index and continues loop
    /// </remarks>
    private static void MoveStartIndexAndLoop(MethodConvert methodConvert, JumpTarget loopStart, byte startIndex)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, startIndex);        // Load start index
        methodConvert.Inc();                                       // Increment by 1
        methodConvert.AccessSlot(OpCode.STLOC, startIndex);        // Store back
        methodConvert.JumpAlways(loopStart);                       // Continue loop
    }

    /// <summary>
    /// Advances the start index by the trim character byte length and loops back.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopStart">Jump target for loop start</param>
    /// <param name="startIndex">Variable containing the start index</param>
    /// <param name="trimLenIndex">Variable containing the trim character UTF-8 byte length</param>
    /// <remarks>
    /// Used by the UTF-8 aware char trim loop so a multi-byte character is skipped as one unit.
    /// </remarks>
    private static void MoveStartIndexAndLoop(MethodConvert methodConvert, JumpTarget loopStart, byte startIndex, byte trimLenIndex)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, startIndex);        // Load start index
        methodConvert.AccessSlot(OpCode.LDLOC, trimLenIndex);      // Load trim length
        methodConvert.Add();                                       // startIndex += trimLen
        methodConvert.AccessSlot(OpCode.STLOC, startIndex);        // Store back
        methodConvert.JumpAlways(loopStart);                       // Continue loop
    }

    /// <summary>
    /// Picks character at the start index position for processing.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="stringIndex">Variable to store string</param>
    /// <param name="startIndex">Variable containing start index</param>
    /// <remarks>
    /// Algorithm: Gets character at the current start position
    /// </remarks>
    private static void PickCharStart(MethodConvert methodConvert, byte stringIndex, byte startIndex)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, stringIndex);       // Get string
        GetStartIndex(methodConvert, startIndex);                  // Get start index
        methodConvert.PickItem();                                  // Get character at index
    }

    /// <summary>
    /// Decrements end index and loops back.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopStart">Jump target for loop start</param>
    /// <param name="endIndex">Variable containing end index</param>
    /// <remarks>
    /// Algorithm: Decrements end index and continues loop
    /// </remarks>
    private static void MoveEndIndexAndLoop(MethodConvert methodConvert, JumpTarget loopStart, byte endIndex)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, endIndex);          // Load end index
        methodConvert.Dec();                                       // Decrement by 1
        methodConvert.AccessSlot(OpCode.STLOC, endIndex);          // Store back
        methodConvert.JumpAlways(loopStart);                 // Continue loop
    }

    /// <summary>
    /// Moves the end index back by the trim character byte length and loops back.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopStart">Jump target for loop start</param>
    /// <param name="endIndex">Variable containing the end index</param>
    /// <param name="trimLenIndex">Variable containing the trim character UTF-8 byte length</param>
    /// <remarks>
    /// Used by the UTF-8 aware char trim loop so a multi-byte character is skipped as one unit.
    /// </remarks>
    private static void MoveEndIndexAndLoop(MethodConvert methodConvert, JumpTarget loopStart, byte endIndex, byte trimLenIndex)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, endIndex);          // Load end index
        methodConvert.AccessSlot(OpCode.LDLOC, trimLenIndex);      // Load trim length
        methodConvert.Sub();                                       // endIndex -= trimLen
        methodConvert.AccessSlot(OpCode.STLOC, endIndex);          // Store back
        methodConvert.JumpAlways(loopStart);                       // Continue loop
    }

    /// <summary>
    /// Mask of the whitespace bytes: '\t' (0x09) to '\r' (0x0D) and ' ' (0x20).
    /// </summary>
    private const long WhiteSpaceByteMask = (1L << 9) | (1L << 10) | (1L << 11) | (1L << 12) | (1L << 13) | (1L << 32);

    /// <summary>
    /// Checks if the byte on the top of the stack is an ASCII whitespace byte and exits loop if not.
    /// The top stack item should be a byte picked from a string, so it is always in the range [0, 255].
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopEnd">Jump target for loop end</param>
    /// <remarks>
    /// Algorithm: Shifts <see cref="WhiteSpaceByteMask"/> right by the byte value, the lowest bit of the
    /// result is set only when the byte is a whitespace byte. The shift amount is at most 255, which is
    /// within <see cref="ExecutionEngineLimits.MaxShift"/>.
    /// </remarks>
    private static void CheckIsWhiteSpaceByte(MethodConvert methodConvert, JumpTarget loopEnd)
    {
        methodConvert.Push(WhiteSpaceByteMask);                    // Mask of the whitespace bytes
        methodConvert.Swap();                                      // Put the byte on the top as the shift amount
        methodConvert.ShR();                                       // Move the bit of the byte value to the lowest bit
        methodConvert.Push(1);                                     // Test the lowest bit
        methodConvert.And();                                       // 1 if the byte is whitespace
        methodConvert.JumpIfFalse(loopEnd);                        // Exit if not whitespace
    }

    /// <summary>
    /// Checks if character equals the trim character and exits loop if not.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopEnd">Jump target for loop end</param>
    /// <remarks>
    /// Algorithm: Compares character with the specified trim character
    /// </remarks>
    private static void CheckTrimChar(MethodConvert methodConvert, JumpTarget loopEnd, byte trimCharIndex, char? constantTrimChar)
    {
        if (constantTrimChar.HasValue)
            methodConvert.Push((ushort)constantTrimChar.Value);
        else
            methodConvert.LdLoc(trimCharIndex);             // Load trim character
        methodConvert.JumpIfNotEqual(loopEnd);              // Exit if not equal
    }

    /// <summary>
    /// Returns true when the trim character is a compile-time constant whose UTF-8 encoding is a
    /// single byte (i.e. an ASCII character), so the faster byte-wise trim path can be used.
    /// </summary>
    /// <param name="constantTrimChar">The constant trim character, if any</param>
    /// <remarks>
    /// Non-ASCII and runtime characters need the UTF-8 boundary comparison, which costs more gas.
    /// </remarks>
    private static bool IsSingleByteConstantTrimChar(char? constantTrimChar)
    {
        return constantTrimChar is { } c && c <= 0x7f;
    }

    /// <summary>
    /// Stores the UTF-8 byte sequence for the trim character into a slot.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="constantTrimChar">The constant trim character, if any</param>
    /// <param name="trimBytesIndex">Output slot that holds the UTF-8 byte sequence</param>
    /// <param name="trimLenIndex">Output slot that holds the UTF-8 byte length</param>
    /// <remarks>
    /// For a constant character the sequence is emitted directly at compile time. For a runtime
    /// character it is produced with <see cref="ConvertCharToUtf8"/> and measured with <c>SIZE</c>.
    /// </remarks>
    private static void EmitTrimCharUtf8(MethodConvert methodConvert, char? constantTrimChar, out byte trimBytesIndex, out byte trimLenIndex)
    {
        trimBytesIndex = methodConvert.AddAnonymousVariable();
        trimLenIndex = methodConvert.AddAnonymousVariable();

        if (constantTrimChar is { } character)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(NormalizeCharForUtf8(character).ToString());
            methodConvert.Push(bytes);
            methodConvert.AccessSlot(OpCode.STLOC, trimBytesIndex);
            methodConvert.Push(bytes.Length);
            methodConvert.AccessSlot(OpCode.STLOC, trimLenIndex);
        }
        else
        {
            methodConvert.ConvertCharToUtf8(toByteString: true);
            methodConvert.AccessSlot(OpCode.STLOC, trimBytesIndex);
            methodConvert.AccessSlot(OpCode.LDLOC, trimBytesIndex);
            methodConvert.Size();
            methodConvert.AccessSlot(OpCode.STLOC, trimLenIndex);
        }
    }

    /// <summary>
    /// Checks whether the character at the leading boundary equals the trim character encoded as UTF-8.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopEnd">Jump target for loop end</param>
    /// <param name="stringIndex">Slot holding the string</param>
    /// <param name="indexIndex">Slot holding the byte index of the leading boundary</param>
    /// <param name="trimBytesIndex">Slot holding the trim character UTF-8 byte sequence</param>
    /// <param name="trimLenIndex">Slot holding the trim character UTF-8 byte length</param>
    /// <param name="lengthIndex">Slot holding the string byte length</param>
    /// <remarks>
    /// Compares the leading bytes with the trim character. Exits the loop when there is
    /// not enough room or the slice does not equal the trim character.
    /// </remarks>
    private static void CheckTrimCharUtf8Start(MethodConvert methodConvert, JumpTarget loopEnd, byte stringIndex, byte indexIndex, byte trimBytesIndex, byte trimLenIndex, byte lengthIndex)
    {
        // If index + trimLen > length there is not enough room for the character, stop trimming.
        GetStartIndex(methodConvert, indexIndex);
        methodConvert.AccessSlot(OpCode.LDLOC, trimLenIndex);
        methodConvert.Add();
        GetStringLength(methodConvert, lengthIndex);
        methodConvert.JumpIfGreater(loopEnd);

        CheckTrimCharUtf8Bytes(methodConvert, loopEnd, stringIndex, indexIndex, trimBytesIndex, trimLenIndex, fromEnd: false);
    }

    /// <summary>
    /// Checks whether the character at the trailing boundary equals the trim character encoded as UTF-8.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopEnd">Jump target for loop end</param>
    /// <param name="stringIndex">Slot holding the string</param>
    /// <param name="endIndex">Slot holding the byte index of the trailing boundary</param>
    /// <param name="trimBytesIndex">Slot holding the trim character UTF-8 byte sequence</param>
    /// <param name="trimLenIndex">Slot holding the trim character UTF-8 byte length</param>
    /// <param name="startIndex">Slot holding the leading boundary (0 for a one-sided trailing trim)</param>
    /// <remarks>
    /// Compares the trailing bytes with the trim character. Exits the loop when there is
    /// not enough room (the boundary slice would start below the leading boundary) or the slice does
    /// not equal the trim character.
    /// </remarks>
    private static void CheckTrimCharUtf8End(MethodConvert methodConvert, JumpTarget loopEnd, byte stringIndex, byte endIndex, byte trimBytesIndex, byte trimLenIndex, byte startIndex)
    {
        // If end - trimLen + 1 < startIndex there is not enough room for the character, stop trimming.
        GetEndIndex(methodConvert, endIndex);
        methodConvert.AccessSlot(OpCode.LDLOC, trimLenIndex);
        methodConvert.Sub();
        methodConvert.Push1();
        methodConvert.Add();
        GetStartIndex(methodConvert, startIndex);
        methodConvert.JumpIfLess(loopEnd);

        CheckTrimCharUtf8Bytes(methodConvert, loopEnd, stringIndex, endIndex, trimBytesIndex, trimLenIndex, fromEnd: true);
    }

    private static void CheckTrimCharUtf8Bytes(MethodConvert methodConvert, JumpTarget loopEnd,
        byte stringIndex, byte boundaryIndex, byte trimBytesIndex, byte trimLenIndex, bool fromEnd)
    {
        // One UTF-16 code unit encodes as at most three UTF-8 bytes. Compare integer bytes:
        // SUBSTR returns a Buffer, whose EQUAL operation compares identity rather than content.
        var matched = new JumpTarget();
        for (int offset = 0; offset < 3; offset++)
        {
            if (offset != 0)
            {
                methodConvert.AccessSlot(OpCode.LDLOC, trimLenIndex);
                methodConvert.Push(offset);
                methodConvert.JumpIfLessOrEqual(matched);
            }
            methodConvert.AccessSlot(OpCode.LDLOC, stringIndex);
            methodConvert.AccessSlot(OpCode.LDLOC, boundaryIndex);
            if (fromEnd)
            {
                methodConvert.AccessSlot(OpCode.LDLOC, trimLenIndex);
                methodConvert.Sub();
                methodConvert.Inc();
            }
            if (offset != 0)
            {
                methodConvert.Push(offset);
                methodConvert.Add();
            }
            methodConvert.PickItem();
            methodConvert.AccessSlot(OpCode.LDLOC, trimBytesIndex);
            methodConvert.Push(offset);
            methodConvert.PickItem();
            methodConvert.JumpIfNotEqual(loopEnd);
        }
        matched.Instruction = methodConvert.Nop();
    }

    /// <summary>
    /// Checks if end index is greater than start index.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopEnd">Jump target for loop end</param>
    /// <param name="endIndex">Variable containing end index</param>
    /// <param name="startIndex">Variable containing start index</param>
    /// <remarks>
    /// Algorithm: Exits loop if end index <= start index
    /// </remarks>
    private static void CheckEndIndex(MethodConvert methodConvert, JumpTarget loopEnd, byte endIndex, byte startIndex)
    {
        GetEndIndex(methodConvert, endIndex);                      // Get end index
        GetStartIndex(methodConvert, startIndex);                  // Get start index
        methodConvert.JumpIfLessOrEqual(loopEnd);                  // Check if end > start, Exit if not greater
    }

    /// <summary>
    /// Checks if end index is non-negative and exits loop if not.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="loopEnd">Jump target for loop end</param>
    /// <param name="endIndex">Variable containing end index</param>
    private static void CheckEndIndexNonNegative(MethodConvert methodConvert, JumpTarget loopEnd, byte endIndex)
    {
        GetEndIndex(methodConvert, endIndex);
        methodConvert.Push(-1);
        methodConvert.JumpIfLessOrEqual(loopEnd);                  // Check if end > start, Exit if not greater
    }

    /// <summary>
    /// Picks character at the end index position for processing.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="stringIndex">Variable to store string</param>
    /// <param name="endIndex">Variable containing end index</param>
    /// <remarks>
    /// Algorithm: Gets character at the current end position
    /// </remarks>
    private static void PickCharEnd(MethodConvert methodConvert, byte stringIndex, byte endIndex)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, stringIndex);       // Get string
        GetEndIndex(methodConvert, endIndex);                      // Get end index
        methodConvert.PickItem();                                  // Get character at index
    }

    /// <summary>
    /// Handles the string.Trim method by removing leading and trailing whitespace.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    /// <remarks>
    /// Algorithm: Finds first and last non-whitespace characters, then extracts substring
    /// </remarks>
    private static void HandleStringTrim(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        var stringIndex = methodConvert.AddAnonymousVariable();
        var endIndex = methodConvert.AddAnonymousVariable();

        methodConvert.StLoc(stringIndex);       // Store string
        methodConvert.LdLoc(stringIndex);
        methodConvert.Dup();
        methodConvert.Size();
        methodConvert.StLoc(endIndex);          // [string, endIndex = string.Length]
        methodConvert.Push0();                  // [string, start]

        // Keep start on the evaluation stack. Only the source and end are locals.
        var loopLeft = new JumpTarget();
        var leadingDoneTarget = new JumpTarget();
        loopLeft.Instruction = methodConvert.Nop();                 // [start]
        methodConvert.Dup();                                        // [start, start]
        methodConvert.LdLoc(endIndex);                              // [start, start, end]
        methodConvert.JumpIfGreaterOrEqual(leadingDoneTarget);      // [start]
        methodConvert.LdLoc(stringIndex);                           // [start, source]
        methodConvert.Over();                                       // [start, source, start]
        methodConvert.PickItem();                                   // [start, byte]
        methodConvert.Push(WhiteSpaceByteMask);
        methodConvert.Swap();
        methodConvert.ShR();
        methodConvert.Push1();
        methodConvert.And();
        methodConvert.JumpIfFalse(leadingDoneTarget);               // [start]
        methodConvert.Inc();                                        // [start + 1]
        methodConvert.JumpAlways(loopLeft);

        leadingDoneTarget.Instruction = methodConvert.Nop();        // [start]
        methodConvert.LdLoc(endIndex);                              // [start, end]

        // Scan from the right while preserving both boundaries for SUBSTR.
        var loopRight = new JumpTarget();
        var trailingDoneTarget = new JumpTarget();
        loopRight.Instruction = methodConvert.Nop();                // [start, end]
        methodConvert.Dec();                                        // [start, end - 1]
        methodConvert.Over();                                       // [start, end, start]
        methodConvert.Over();                                       // [start, end, start, end]
        methodConvert.JumpIfGreaterOrEqual(trailingDoneTarget);     // [start, end]
        methodConvert.LdLoc(stringIndex);                           // [start, end, source]
        methodConvert.Over();                                       // [start, end, source, end]
        methodConvert.PickItem();                                   // [start, end, byte]
        methodConvert.Push(WhiteSpaceByteMask);
        methodConvert.Swap();
        methodConvert.ShR();
        methodConvert.Push1();
        methodConvert.And();
        methodConvert.JumpIfFalse(trailingDoneTarget);              // [start, end]
        methodConvert.JumpAlways(loopRight);

        trailingDoneTarget.Instruction = methodConvert.Nop();       // [string, start, end]
        methodConvert.Over();                                       // [string, start, end, start]
        methodConvert.Sub();                                        // [string, start, count - 1]
        methodConvert.Inc();                                        // [string, start, count]
        methodConvert.SubStr();
        methodConvert.ChangeType(StackItemType.ByteString);
    }

    /// <summary>
    /// Handles the string.Trim(char) method by removing leading and trailing specified characters.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    /// <remarks>
    /// Algorithm: Finds first and last characters that don't match the trim character
    /// </remarks>
    private static void HandleStringTrimChar(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        char? trimChar = GetConstantCharArgument(model, symbol, arguments);
        HandleStringTrimCharInternal(methodConvert, model, symbol, instanceExpression, arguments, trimChar);
    }

    private static void HandleStringTrimCharArray(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (arguments is null || arguments.Count == 0 || arguments[0] is not ArgumentSyntax separatorArgument)
            throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported trim array usage.");

        if (!TryGetSingleCharFromArray(model, separatorArgument.Expression, out var trimChar, out var errorNode))
            throw new CompilationException(errorNode, DiagnosticId.SyntaxNotSupported, "Only single-element constant trim arrays are supported for string trim operations.");

        HandleStringTrimCharInternal(methodConvert, model, symbol, instanceExpression, arguments, trimChar);
    }

    private static void HandleStringTrimCharInternal(MethodConvert methodConvert, SemanticModel model,
        IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments, char? constantTrimChar)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        var stringIndex = methodConvert.AddAnonymousVariable();
        var lengthIndex = methodConvert.AddAnonymousVariable();
        var startIndex = methodConvert.AddAnonymousVariable();
        var endIndex = methodConvert.AddAnonymousVariable();
        methodConvert.StLoc(stringIndex);      // Store string
        if (constantTrimChar is null && arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        // Single-byte constant characters (ASCII) keep the cheaper byte-wise trim path; any
        // other character requires the UTF-8 boundary comparison below.
        if (IsSingleByteConstantTrimChar(constantTrimChar))
        {
            InitStringLength(methodConvert, stringIndex, lengthIndex);
            InitStartIndex(methodConvert, startIndex);
            InitEndIndex(methodConvert, endIndex, lengthIndex);

            // Loop to trim leading characters
            var loopStart = new JumpTarget();
            var loopEnd = new JumpTarget();
            loopStart.Instruction = methodConvert.Nop();
            CheckStartIndex(methodConvert, loopEnd, startIndex, lengthIndex);
            PickCharStart(methodConvert, stringIndex, startIndex);
            CheckTrimChar(methodConvert, loopEnd, 0, constantTrimChar);
            MoveStartIndexAndLoop(methodConvert, loopStart, startIndex);
            loopEnd.Instruction = methodConvert.Nop();

            // Process trailing characters
            var loopStart2 = new JumpTarget();
            var loopEnd2 = new JumpTarget();
            loopStart2.Instruction = methodConvert.Nop();
            CheckEndIndex(methodConvert, loopEnd2, endIndex, startIndex);
            PickCharEnd(methodConvert, stringIndex, endIndex);
            CheckTrimChar(methodConvert, loopEnd2, 0, constantTrimChar);
            MoveEndIndexAndLoop(methodConvert, loopStart2, endIndex);
            loopEnd2.Instruction = methodConvert.Nop();
        }
        else
        {
            EmitTrimCharUtf8(methodConvert, constantTrimChar, out byte trimBytesIndex, out byte trimLenIndex);

            InitStringLength(methodConvert, stringIndex, lengthIndex);
            InitStartIndex(methodConvert, startIndex);
            InitEndIndex(methodConvert, endIndex, lengthIndex);

            // Loop to trim leading characters
            var loopStart = new JumpTarget();
            var loopEnd = new JumpTarget();
            loopStart.Instruction = methodConvert.Nop();
            CheckTrimCharUtf8Start(methodConvert, loopEnd, stringIndex, startIndex, trimBytesIndex, trimLenIndex, lengthIndex);
            MoveStartIndexAndLoop(methodConvert, loopStart, startIndex, trimLenIndex);
            loopEnd.Instruction = methodConvert.Nop();

            // Process trailing characters
            var loopStart2 = new JumpTarget();
            var loopEnd2 = new JumpTarget();
            loopStart2.Instruction = methodConvert.Nop();
            CheckTrimCharUtf8End(methodConvert, loopEnd2, stringIndex, endIndex, trimBytesIndex, trimLenIndex, startIndex);
            MoveEndIndexAndLoop(methodConvert, loopStart2, endIndex, trimLenIndex);
            loopEnd2.Instruction = methodConvert.Nop();
        }

        // Extract the trimmed substring
        methodConvert.LdLoc(stringIndex);                          // Load string
        GetStartIndex(methodConvert, startIndex);                  // Get start position
        GetEndIndex(methodConvert, endIndex);                      // Get end position
        GetStartIndex(methodConvert, startIndex);                  // Get start for calculation
        methodConvert.Sub();                                       // Calculate length
        methodConvert.Inc();                                       // Increment for inclusive end
        methodConvert.SubStr();                                    // Extract substring
        methodConvert.ChangeType(StackItemType.ByteString);        // The SUBSTR result is a buffer, so add CONVERT opcode.
    }

    private static void HandleStringTrimStart(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        var lengthIndex = methodConvert.AddAnonymousVariable();
        var loopStart = new JumpTarget();
        var loopEndTarget = new JumpTarget();
        var unchangedTarget = new JumpTarget();
        var endTarget = new JumpTarget();
        methodConvert.Dup();
        methodConvert.Size();
        methodConvert.Dup();
        methodConvert.StLoc(lengthIndex);                 // [source]
        methodConvert.JumpIfFalse(endTarget);             // [source]
        methodConvert.Push0();                            // [source, start]

        loopStart.Instruction = methodConvert.Nop();      // [source, start]
        methodConvert.Over();                             // [source, start, source]
        methodConvert.Over();                             // [source, start, source, start]
        methodConvert.PickItem();                         // [source, start, byte]
        methodConvert.Push(WhiteSpaceByteMask);
        methodConvert.Swap();
        methodConvert.ShR();
        methodConvert.Push1();
        methodConvert.And();
        methodConvert.JumpIfFalse(loopEndTarget);         // [source, start]
        methodConvert.Inc();                              // [source, start + 1]
        methodConvert.Dup();                              // [source, start', start]
        methodConvert.LdLoc(lengthIndex);                 // [source, start', start', length]
        methodConvert.JumpIfLess(loopStart);          // [source, start']

        loopEndTarget.Instruction = methodConvert.Nop();  // [source, start]
        methodConvert.Dup();                              // [source, start, start]
        methodConvert.JumpIfFalse(unchangedTarget);       // [source, start]
        methodConvert.LdLoc(lengthIndex);                 // [source, start, length]
        methodConvert.Swap();
        methodConvert.Sub();
        methodConvert.Right(null);
        methodConvert.ChangeType(StackItemType.ByteString);
        methodConvert.JumpAlways(endTarget);

        unchangedTarget.Instruction = methodConvert.Nop(); // [source, 0]
        methodConvert.Drop();
        endTarget.Instruction = methodConvert.Nop();
    }

    private static void HandleStringTrimStartChar(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        char? trimChar = GetConstantCharArgument(model, symbol, arguments);
        HandleStringTrimStartInternal(methodConvert, model, symbol, instanceExpression, arguments, useTrimChar: true, constantTrimChar: trimChar);
    }

    private static void HandleStringTrimStartCharArray(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (arguments is null || arguments.Count == 0 || arguments[0] is not ArgumentSyntax trimArgument)
            throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported trim array usage.");

        if (!TryGetSingleCharFromArray(model, trimArgument.Expression, out var trimChar, out var errorNode))
            throw new CompilationException(errorNode, DiagnosticId.SyntaxNotSupported, "Only single-element constant trim arrays are supported for string trim operations.");

        HandleStringTrimStartInternal(methodConvert, model, symbol, instanceExpression, arguments, useTrimChar: true, constantTrimChar: trimChar);
    }

    private static void HandleStringTrimStartInternal(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments, bool useTrimChar, char? constantTrimChar)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        var stringIndex = methodConvert.AddAnonymousVariable();
        var lengthIndex = methodConvert.AddAnonymousVariable();
        var startIndex = methodConvert.AddAnonymousVariable();
        methodConvert.StLoc(stringIndex);       // Store string
        if (useTrimChar && constantTrimChar is null && arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        bool singleByteConstant = useTrimChar && IsSingleByteConstantTrimChar(constantTrimChar);

        byte trimBytesIndex = 0;
        byte trimLenIndex = 0;
        if (useTrimChar && !singleByteConstant)
            EmitTrimCharUtf8(methodConvert, constantTrimChar, out trimBytesIndex, out trimLenIndex);

        InitStringLength(methodConvert, stringIndex, lengthIndex);
        InitStartIndex(methodConvert, startIndex);

        var loopStart = new JumpTarget();
        var loopEnd = new JumpTarget();
        loopStart.Instruction = methodConvert.Nop();
        if (useTrimChar && !singleByteConstant)
            CheckTrimCharUtf8Start(methodConvert, loopEnd, stringIndex, startIndex, trimBytesIndex, trimLenIndex, lengthIndex);
        else
            CheckStartIndex(methodConvert, loopEnd, startIndex, lengthIndex);
        if (!useTrimChar || singleByteConstant)
            PickCharStart(methodConvert, stringIndex, startIndex);
        if (!useTrimChar)
            CheckIsWhiteSpaceByte(methodConvert, loopEnd);
        else if (singleByteConstant)
            CheckTrimChar(methodConvert, loopEnd, 0, constantTrimChar);
        if (useTrimChar && !singleByteConstant)
            MoveStartIndexAndLoop(methodConvert, loopStart, startIndex, trimLenIndex);
        else
            MoveStartIndexAndLoop(methodConvert, loopStart, startIndex);
        loopEnd.Instruction = methodConvert.Nop();

        methodConvert.LdLoc(stringIndex);    // Load string
        GetStartIndex(methodConvert, startIndex);
        GetStringLength(methodConvert, lengthIndex);
        GetStartIndex(methodConvert, startIndex);
        methodConvert.Sub();
        methodConvert.SubStr();
        methodConvert.ChangeType(StackItemType.ByteString); // The SUBSTR result is a buffer, so add CONVERT opcode.
    }

    private static void HandleStringTrimEnd(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        var stringIndex = methodConvert.AddAnonymousVariable();
        methodConvert.Dup();                                        // [source, source]
        methodConvert.StLoc(stringIndex);                           // [source]
        methodConvert.Dup();                                        // [source, source]
        methodConvert.Size();                                       // [source, length]

        var loopStart = new JumpTarget();
        var trimmedTarget = new JumpTarget();
        var emptyTarget = new JumpTarget();
        loopStart.Instruction = methodConvert.Nop();            // [source, count]
        methodConvert.Dup();                                    // [source, count, count]
        methodConvert.JumpIfFalse(emptyTarget);                 // [source, count]
        methodConvert.Dec();                                    // [source, index]
        methodConvert.LdLoc(stringIndex);                       // [source, index, source]
        methodConvert.Over();                                   // [source, index, source, index]
        methodConvert.PickItem();                               // [source, index, byte]
        methodConvert.Push(WhiteSpaceByteMask);
        methodConvert.Swap();
        methodConvert.ShR();
        methodConvert.Push1();
        methodConvert.And();
        methodConvert.JumpIfFalse(trimmedTarget);               // [source, index]
        methodConvert.JumpAlways(loopStart);

        trimmedTarget.Instruction = methodConvert.Nop();        // [source, index]
        methodConvert.Inc();                                    // [source, count]
        emptyTarget.Instruction = methodConvert.Nop();          // [source, 0]
        methodConvert.Left(null);
        methodConvert.ChangeType(StackItemType.ByteString);
    }

    private static void HandleStringTrimEndChar(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        char? trimChar = GetConstantCharArgument(model, symbol, arguments);
        HandleStringTrimEndInternal(methodConvert, model, symbol, instanceExpression, arguments, useTrimChar: true, constantTrimChar: trimChar);
    }

    private static void HandleStringTrimEndCharArray(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (arguments is null || arguments.Count == 0 || arguments[0] is not ArgumentSyntax trimArgument)
            throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported trim array usage.");

        if (!TryGetSingleCharFromArray(model, trimArgument.Expression, out var trimChar, out var errorNode))
            throw new CompilationException(errorNode, DiagnosticId.SyntaxNotSupported, "Only single-element constant trim arrays are supported for string trim operations.");

        HandleStringTrimEndInternal(methodConvert, model, symbol, instanceExpression, arguments, useTrimChar: true, constantTrimChar: trimChar);
    }

    private static void HandleStringTrimEndInternal(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments, bool useTrimChar, char? constantTrimChar)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        var stringIndex = methodConvert.AddAnonymousVariable();
        var lengthIndex = methodConvert.AddAnonymousVariable();
        var endIndex = methodConvert.AddAnonymousVariable();
        var startIndex = methodConvert.AddAnonymousVariable();
        methodConvert.StLoc(stringIndex);       // Store string
        if (useTrimChar && constantTrimChar is null && arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);

        byte trimBytesIndex = 0;
        byte trimLenIndex = 0;
        if (useTrimChar && !IsSingleByteConstantTrimChar(constantTrimChar))
        {
            EmitTrimCharUtf8(methodConvert, constantTrimChar, out trimBytesIndex, out trimLenIndex);
            methodConvert.Push0();                               // Leading boundary is fixed at 0
            methodConvert.AccessSlot(OpCode.STLOC, startIndex);
        }
        InitStringLength(methodConvert, stringIndex, lengthIndex);
        InitEndIndex(methodConvert, endIndex, lengthIndex);

        var loopStart = new JumpTarget();
        var loopEnd = new JumpTarget();
        loopStart.Instruction = methodConvert.Nop();
        if (useTrimChar && !IsSingleByteConstantTrimChar(constantTrimChar))
            CheckTrimCharUtf8End(methodConvert, loopEnd, stringIndex, endIndex, trimBytesIndex, trimLenIndex, startIndex);
        else
            CheckEndIndexNonNegative(methodConvert, loopEnd, endIndex);
        if (!useTrimChar || IsSingleByteConstantTrimChar(constantTrimChar))
            PickCharEnd(methodConvert, stringIndex, endIndex);
        if (!useTrimChar)
            CheckIsWhiteSpaceByte(methodConvert, loopEnd);
        else if (IsSingleByteConstantTrimChar(constantTrimChar))
            CheckTrimChar(methodConvert, loopEnd, 0, constantTrimChar);
        if (useTrimChar && !IsSingleByteConstantTrimChar(constantTrimChar))
            MoveEndIndexAndLoop(methodConvert, loopStart, endIndex, trimLenIndex);
        else
            MoveEndIndexAndLoop(methodConvert, loopStart, endIndex);
        loopEnd.Instruction = methodConvert.Nop();

        JumpTarget allTrimmed = new();
        JumpTarget endTarget = new();

        GetEndIndex(methodConvert, endIndex);
        methodConvert.Push(-1);
        methodConvert.JumpIfEqual(allTrimmed);

        methodConvert.LdLoc(stringIndex);    // Load string
        methodConvert.Push0();
        GetEndIndex(methodConvert, endIndex);
        methodConvert.Inc();
        methodConvert.SubStr();
        methodConvert.ChangeType(StackItemType.ByteString); // The SUBSTR result is a buffer, so add CONVERT opcode.
        methodConvert.JumpAlways(endTarget);

        allTrimmed.Instruction = methodConvert.Nop();
        methodConvert.Push("");
        endTarget.Instruction = methodConvert.Nop();
    }

    private static bool TryGetSingleCharFromArray(SemanticModel model, ExpressionSyntax expression, out char value, out SyntaxNode errorNode)
    {
        errorNode = expression;
        value = default;

        static SeparatedSyntaxList<ExpressionSyntax>? GetInitializerExpressions(ExpressionSyntax expr) =>
            expr switch
            {
                ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
                ImplicitArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
                InitializerExpressionSyntax initializer => initializer.Expressions,
                _ => null
            };

        var initializerExpressions = GetInitializerExpressions(expression);
        if (initializerExpressions is null || initializerExpressions.Value.Count != 1)
            return false;

        var elementExpression = initializerExpressions.Value[0];
        errorNode = elementExpression;

        var constantValue = model.GetConstantValue(elementExpression);
        if (!constantValue.HasValue)
            return false;

        switch (constantValue.Value)
        {
            case char c:
                value = c;
                return true;
            case string s when s.Length == 1:
                value = s[0];
                return true;
            default:
                return false;
        }
    }

    private static char? GetConstantCharArgument(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<SyntaxNode>? arguments)
    {
        // Only one char parameter is supported for string.Trim/TrimStart/TrimEnd.
        if (arguments is null || arguments.Count != 1) return null;

        if (arguments[0] is not ArgumentSyntax argument)
            return null;

        var constant = model.GetConstantValue(argument.Expression);
        return constant.HasValue && constant.Value is char value ? value : null;
    }

    /// <summary>
    /// Handles the string.Replace method by replacing all occurrences of a substring.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    private static void HandleStringReplace(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        // Stack (top-down) after the calls above: instance, oldValue, newValue.
        byte strSlot = methodConvert.AddAnonymousVariable();
        byte oldSlot = methodConvert.AddAnonymousVariable();
        byte newSlot = methodConvert.AddAnonymousVariable();
        byte oldLenSlot = methodConvert.AddAnonymousVariable();
        byte cursorSlot = methodConvert.AddAnonymousVariable();
        byte indexSlot = methodConvert.AddAnonymousVariable();

        methodConvert.AccessSlot(OpCode.STLOC, strSlot);           // instance
        methodConvert.AccessSlot(OpCode.STLOC, oldSlot);           // oldValue
        // string.Replace removes matches when newValue is null. Normalize it once before scanning.
        var storeReplacement = new JumpTarget();
        methodConvert.Dup();
        methodConvert.IsNull();
        methodConvert.JumpIfFalse(storeReplacement);
        methodConvert.Drop();
        methodConvert.Push("");
        storeReplacement.Instruction = methodConvert.AccessSlot(OpCode.STLOC, newSlot);

        // oldLen = oldValue.Length; C# throws on an empty oldValue, so fault here too
        // (ASSERT faults on a zero length) instead of looping forever.
        methodConvert.AccessSlot(OpCode.LDLOC, oldSlot);
        methodConvert.Size();
        methodConvert.AccessSlot(OpCode.STLOC, oldLenSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, oldLenSlot);
        methodConvert.Assert();

        var loopStart = new JumpTarget();
        var appendTail = new JumpTarget();
        var unchanged = new JumpTarget();
        var done = new JumpTarget();

        // index = StdLib.memorySearch(str, oldValue, start); goto notFound if it is -1.
        // Consumes start from the top of the stack.
        void FindMatch(JumpTarget notFound)
        {
            methodConvert.AccessSlot(OpCode.LDLOC, oldSlot);
            methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
            methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memorySearch", 3, true);
            methodConvert.AccessSlot(OpCode.STLOC, indexSlot);

            methodConvert.AccessSlot(OpCode.LDLOC, indexSlot);
            methodConvert.PushM1();
            methodConvert.JumpIfEqual(notFound);
        }

        // result += newValue; cursor = index + oldLen. Scanning resumes right after the match,
        // which also avoids re-matching inside newValue when it contains oldValue.
        void AppendNewValue()
        {
            methodConvert.AccessSlot(OpCode.LDLOC, newSlot);
            methodConvert.Cat();

            methodConvert.AccessSlot(OpCode.LDLOC, indexSlot);
            methodConvert.AccessSlot(OpCode.LDLOC, oldLenSlot);
            methodConvert.Add();
            methodConvert.AccessSlot(OpCode.STLOC, cursorSlot);
        }

        // The first match creates the accumulator: result = str[..index] + newValue. It then
        // stays on the evaluation stack, so it is neither stored nor reloaded per iteration.
        // CAT/LEFT/SUBSTR/RIGHT push buffers, so it is only converted once, at the end.
        methodConvert.Push0();
        FindMatch(unchanged);
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, indexSlot);
        methodConvert.Left(null);
        AppendNewValue();

        // Skip the next search if oldValue no longer fits. Checked only once: doing it on
        // every iteration costs more GAS than it saves when there are many matches.
        methodConvert.AccessSlot(OpCode.LDLOC, cursorSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, oldLenSlot);
        methodConvert.Add();
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.Size();
        methodConvert.JumpIfGreater(appendTail);

        loopStart.Instruction = methodConvert.Nop();

        methodConvert.AccessSlot(OpCode.LDLOC, cursorSlot);
        FindMatch(appendTail);

        // result += str[cursor..index] + newValue   (stack: [result] -> [result'])
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, cursorSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, indexSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, cursorSlot);
        methodConvert.Sub();                                       // length of the gap
        methodConvert.SubStr();                                    // str[cursor..index]
        methodConvert.Cat();
        AppendNewValue();

        methodConvert.JumpAlways(loopStart);

        // No further match: append the remaining tail and return.
        // stack: [result] -> [result + str[cursor..]]
        appendTail.Instruction = methodConvert.Nop();
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.Size();
        methodConvert.AccessSlot(OpCode.LDLOC, cursorSlot);
        methodConvert.Sub();                                       // length of the tail
        methodConvert.Right(null);                                 // str[cursor..]
        methodConvert.Cat();
        methodConvert.ChangeType(StackItemType.ByteString);
        methodConvert.JumpAlways(done);

        // No occurrence at all: the input is already the result.
        unchanged.Instruction = methodConvert.Nop();
        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.ChangeType(StackItemType.ByteString);

        done.Instruction = methodConvert.Nop();
    }

    private static void HandleStringRemove(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol,
        ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        bool hasCount = symbol.Parameters.Length == 2;

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);
        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, callingConvention: CallingConvention.StdCall);

        if (!hasCount) // [string, start]
        {
            methodConvert.Left(null);
            methodConvert.ChangeType(StackItemType.ByteString);
            return;
        }

        // stack: [string, start, count]
        byte startSlot = methodConvert.AddAnonymousVariable();
        byte countSlot = methodConvert.AddAnonymousVariable();
        byte strSlot = methodConvert.AddAnonymousVariable();
        methodConvert.AccessSlot(OpCode.STLOC, countSlot);
        methodConvert.AccessSlot(OpCode.STLOC, startSlot);

        JumpTarget validStartTarget = new();
        JumpTarget validCountTarget = new();
        JumpTarget validRangeTarget = new();

        methodConvert.AccessSlot(OpCode.LDLOC, startSlot);
        methodConvert.Push0();
        methodConvert.JumpIfGreaterOrEqual(validStartTarget);
        methodConvert.Push("Invalid startIndex");
        methodConvert.Throw();

        validStartTarget.Instruction = methodConvert.Nop();
        methodConvert.AccessSlot(OpCode.LDLOC, countSlot);
        methodConvert.Push0();
        methodConvert.JumpIfGreaterOrEqual(validCountTarget);
        methodConvert.Push("Invalid count");
        methodConvert.Throw();

        validCountTarget.Instruction = methodConvert.Nop();
        methodConvert.Dup();                               // [string, string]
        methodConvert.Size();                              // [string, size]
        methodConvert.AccessSlot(OpCode.LDLOC, startSlot); // [string, size, start]
        methodConvert.Sub();                               // [string, size - start]
        methodConvert.AccessSlot(OpCode.LDLOC, countSlot); // [string, size - start, count]
        methodConvert.JumpIfGreaterOrEqual(validRangeTarget);
        methodConvert.Push("Invalid range");
        methodConvert.Throw();

        validRangeTarget.Instruction = methodConvert.Nop();
        methodConvert.Dup();                               // [string, string]
        methodConvert.AccessSlot(OpCode.LDLOC, startSlot); // [string, string, start]
        methodConvert.Left(null);                          // [string, prefix]

        methodConvert.Swap();                              // [prefix, string]
        methodConvert.Dup();                               // [prefix, string, string]
        methodConvert.Size();                              // [prefix, string, size]
        methodConvert.AccessSlot(OpCode.LDLOC, startSlot); // [prefix, string, size, start]
        methodConvert.Sub();                               // [prefix, string, remain]
        methodConvert.AccessSlot(OpCode.LDLOC, countSlot); // [prefix, string, remain, count]
        methodConvert.Sub();                               // [prefix, string, remain']

        methodConvert.Right(null);                         // [prefix, suffix]
        methodConvert.Cat();                               // [result]
        methodConvert.ChangeType(StackItemType.ByteString);
    }

    private static void HandleStringInsert(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        using var tempScope = methodConvert.PreserveAnonymousVariables();

        if (arguments is not null)
            methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        byte strSlot = methodConvert.AddAnonymousVariable();
        byte startSlot = methodConvert.AddAnonymousVariable();

        methodConvert.AccessSlot(OpCode.STLOC, strSlot);
        methodConvert.AccessSlot(OpCode.STLOC, startSlot);

        methodConvert.Dup();
        methodConvert.IsNull();
        methodConvert.Not();
        methodConvert.Assert();

        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.AccessSlot(OpCode.LDLOC, startSlot);
        methodConvert.Left(null);
        methodConvert.Swap();
        methodConvert.Cat();

        methodConvert.AccessSlot(OpCode.LDLOC, strSlot);
        methodConvert.Dup();
        methodConvert.Size();
        methodConvert.AccessSlot(OpCode.LDLOC, startSlot);
        methodConvert.Sub();
        methodConvert.Right(null);
        methodConvert.Cat();
        methodConvert.ChangeType(StackItemType.ByteString); // The CAT result is a buffer, so add CONVERT opcode.
    }

    /// <summary>
    /// Handles the string.IndexOf(char) method by finding the index of a character.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    /// <remarks>
    /// Algorithm: Uses StdLib memorySearch to find the character position
    /// </remarks>
    private static void HandleStringIndexOfChar(MethodConvert methodConvert, SemanticModel model,
        IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (TryGetConstantArgument(model, symbol, "value", arguments, out char value))
        {
            methodConvert.Push(NormalizeCharForUtf8(value).ToString());
        }
        else
        {
            if (arguments is not null)
                methodConvert.PrepareArgumentsForMethod(model, symbol, arguments);
            methodConvert.ConvertCharToUtf8(toByteString: false);
        }

        if (instanceExpression is not null)
            methodConvert.ConvertExpression(model, instanceExpression);

        // Call the StdLib memorySearch method to find the index of the character
        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memorySearch", 2, true);
    }

    /// <summary>
    /// Handles the string.LastIndexOf(char) method by finding the last index of a character.
    /// </summary>
    /// <param name="methodConvert">The method converter instance</param>
    /// <param name="model">The semantic model</param>
    /// <param name="symbol">The method symbol</param>
    /// <param name="instanceExpression">The instance expression (if any)</param>
    /// <param name="arguments">The method arguments</param>
    /// <remarks>
    /// Algorithm: Uses StdLib memorySearch with backward = true, starting from the end of the
    /// string, to find the last occurrence of the character.
    /// </remarks>
    private static void HandleStringLastIndexOfChar(MethodConvert methodConvert, SemanticModel model,
        IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        // The native memorySearch(mem, value, start, backward) takes its parameters back to
        // front, so the stack is built as [backward, start, value, mem].
        methodConvert.Push(true);                                    // [true]
        methodConvert.ConvertExpression(model, instanceExpression!); // [true, string]
        methodConvert.Dup();                                         // [true, string, string]
        methodConvert.Size();                                        // [true, string, size]

        if (TryGetConstantArgument(model, symbol, "value", arguments, out char value))
        {
            methodConvert.Push(NormalizeCharForUtf8(value).ToString());
        }
        else
        {
            if (arguments is not null)
                methodConvert.PrepareArgumentsForMethod(model, symbol, arguments); // [true, string, size, char]
            methodConvert.ConvertCharToUtf8(toByteString: false);
        }

        methodConvert.Rot();                                                   // [true, size, char, string]
        methodConvert.CallContractMethod(NativeContract.StdLib.Hash, "memorySearch", 4, true);
    }
}
