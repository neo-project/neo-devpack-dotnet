// Copyright (C) 2015-2026 The Neo Project.
//
// SystemCall.StringBuilder.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM;
using Neo.VM.Types;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private const string StringBuilderNewLine = "\n";

    private static void RegisterStringBuilderHandlers()
    {
        const string BuilderType = "System.Text.StringBuilder";

        // Core methods
        RegisterHandler((StringBuilder builder, string value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(string)");
        RegisterHandler((StringBuilder builder, char value) => builder.Append(value), HandleStringBuilderAppendChar, $"{BuilderType}.Append(char)");
        RegisterHandler((StringBuilder builder, sbyte value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(sbyte)");
        RegisterHandler((StringBuilder builder, byte value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(byte)");
        RegisterHandler((StringBuilder builder, short value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(short)");
        RegisterHandler((StringBuilder builder, ushort value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(ushort)");
        RegisterHandler((StringBuilder builder, int value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(int)");
        RegisterHandler((StringBuilder builder, uint value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(uint)");
        RegisterHandler((StringBuilder builder, long value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(long)");
        RegisterHandler((StringBuilder builder, ulong value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(ulong)");
        RegisterHandler((StringBuilder builder, bool value) => builder.Append(value), HandleStringBuilderAppendString, $"{BuilderType}.Append(bool)");
        RegisterHandler((StringBuilder builder, StringBuilder other) => builder.Append(other), HandleStringBuilderAppendBuilder, $"{BuilderType}.Append({BuilderType})");
        RegisterHandler((StringBuilder builder) => builder.AppendLine(), HandleStringBuilderAppendLine, $"{BuilderType}.AppendLine()");
        RegisterHandler((StringBuilder builder, string value) => builder.AppendLine(value), HandleStringBuilderAppendLineWithValue, $"{BuilderType}.AppendLine(string)");
        RegisterHandler((StringBuilder builder) => builder.ToString(), HandleStringBuilderToString, $"{BuilderType}.ToString()");
        RegisterHandler((StringBuilder builder) => builder.Length, HandleStringBuilderLength, $"{BuilderType}.Length.get");
        RegisterHandler((StringBuilder builder) => builder.Clear(), HandleStringBuilderClear, $"{BuilderType}.Clear()");
    }

    private static void HandleStringBuilderConstructor(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<ArgumentSyntax>? arguments)
    {
        if (arguments is null || arguments.Count == 0) // StringBuilder()
        {
            methodConvert.Push("");
            methodConvert.Pack(1);
            return;
        }

        var parameters = MapArgumentsToParameters(model, symbol, arguments);
        ArgumentSyntax? GetArgument(string name)
        {
            foreach (var item in parameters)
            {
                if (item.Key.Name == name) return item.Value;
            }
            return null;
        }

        Dictionary<IParameterSymbol, byte> argumentSlots = new(SymbolEqualityComparer.Default);
        if (arguments.Count is 2 or 4 && !TryMapArgumentsInParameterOrder(symbol, arguments, out _))
        {
            // Named arguments can be written in any order. Evaluate every non-constant argument
            // once in textual order, then read the bound values when emitting the constructor.
            foreach (var argument in arguments)
            {
                IParameterSymbol? parameter = null;
                foreach (var item in parameters)
                {
                    if (!ReferenceEquals(item.Value, argument)) continue;
                    parameter = item.Key;
                    break;
                }
                if (parameter is null)
                    throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unable to bind StringBuilder constructor argument.");
                if (model.GetConstantValue(argument.Expression) is { HasValue: true })
                    continue;
                methodConvert.ConvertExpression(model, argument.Expression);
                byte slot = methodConvert.AddAnonymousVariable();
                methodConvert.AccessSlot(OpCode.STLOC, slot);
                argumentSlots[parameter] = slot;
            }
        }

        byte? GetArgumentSlot(string name)
        {
            foreach (var item in parameters)
            {
                if (item.Key.Name == name) return argumentSlots.TryGetValue(item.Key, out var slot) ? slot : null;
            }
            return null;
        }

        void PushIntArgument(string name, ArgumentSyntax argument)
        {
            if (GetArgumentSlot(name) is { } slot)
                methodConvert.AccessSlot(OpCode.LDLOC, slot);
            else
                methodConvert.ConvertExpression(model, argument.Expression);
        }

        void PushValueArgument(ArgumentSyntax valueArg)
        {
            if (GetArgumentSlot("value") is { } slot)
            {
                methodConvert.AccessSlot(OpCode.LDLOC, slot);
                methodConvert.CoalesceNullStringToEmpty(model, valueArg.Expression);
                return;
            }

            if (model.GetConstantValue(valueArg.Expression) is { HasValue: true, Value: var value })
            {
                methodConvert.Push(value is null ? string.Empty : value);
            }
            else
            {
                methodConvert.ConvertExpression(model, valueArg.Expression);
                methodConvert.CoalesceNullStringToEmpty(model, valueArg.Expression);
            }
        }

        try
        {
            if (arguments.Count == 1) // StringBuilder(int capacity) or StringBuilder(string? value)
            {
                if (GetArgument("capacity") is { } capacityArg)
                {
                    if (!IsNonNegativeConstantCapacity(model, capacityArg.Expression))
                    {
                        methodConvert.ConvertExpression(model, capacityArg.Expression);
                        ValidateNonNegative(methodConvert);
                    }
                    methodConvert.Push("");
                    methodConvert.Pack(1);
                }
                else if (GetArgument("value") is { } valueArg)
                {
                    PushValueArgument(valueArg);
                    methodConvert.Pack(1);
                }
                else
                {
                    throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
                }
                return;
            }

            if (arguments.Count == 2) // StringBuilder(int capacity, int maxCapacity) or StringBuilder(string? value, int capacity)
            {
                if (GetArgument("maxCapacity") is not null)
                    throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "`new StringBuilder(int, int)` is not supported.");

                var valueArg = GetArgument("value")
                    ?? throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
                var capacityArg = GetArgument("capacity")
                    ?? throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
                PushValueArgument(valueArg);
                if (GetArgumentSlot("capacity") is { } capacitySlot)
                {
                    methodConvert.AccessSlot(OpCode.LDLOC, capacitySlot);
                    ValidateNonNegative(methodConvert);
                }
                else if (!IsNonNegativeConstantCapacity(model, capacityArg.Expression))
                {
                    methodConvert.ConvertExpression(model, capacityArg.Expression);
                    ValidateNonNegative(methodConvert);
                }
                methodConvert.Pack(1);
                return;
            }

            if (arguments.Count == 4) // StringBuilder(string? value, int startIndex, int length, int capacity)
            {
                var valueArg = GetArgument("value")
                    ?? throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
                var capacityArg = GetArgument("capacity")
                    ?? throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
                var startArg = GetArgument("startIndex")
                    ?? throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
                var lengthArg = GetArgument("length")
                    ?? throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
                JumpTarget substrTarget = new(), throwTarget = new();
                PushValueArgument(valueArg);
                PushIntArgument("startIndex", startArg);
                PushIntArgument("length", lengthArg);
                if (GetArgumentSlot("capacity") is { } capacitySlot)
                {
                    methodConvert.AccessSlot(OpCode.LDLOC, capacitySlot);
                    methodConvert.Push(0);
                    methodConvert.JumpIfLess(throwTarget);
                }
                else if (!IsNonNegativeConstantCapacity(model, capacityArg.Expression))
                {
                    methodConvert.ConvertExpression(model, capacityArg.Expression);
                    methodConvert.Push(0);
                    methodConvert.JumpIfLess(throwTarget);
                }

                // Preserve [value, startIndex, length] while validating copies of both indices.
                if (!(model.GetConstantValue(startArg.Expression) is { HasValue: true, Value: int start } && start >= 0))
                {
                    methodConvert.Over();
                    methodConvert.Push(0);
                    methodConvert.JumpIfLess(throwTarget);
                }
                if (!(model.GetConstantValue(lengthArg.Expression) is { HasValue: true, Value: int length } && length >= 0))
                {
                    methodConvert.Dup();
                    methodConvert.Push(0);
                    methodConvert.JumpIfLess(throwTarget);
                }

                // end = startIndex + length, then check value.Length >= end without consuming the triple.
                methodConvert.Over();
                methodConvert.Over();
                methodConvert.Add();
                methodConvert.Pick(3);
                methodConvert.Size(); // [start, startIndex, length, end, size]
                methodConvert.JumpIfLessOrEqual(substrTarget);

                throwTarget.Instruction = methodConvert.Drop(3);
                methodConvert.Push("ArgumentOutOfRangeException");
                methodConvert.Throw();

                substrTarget.Instruction = methodConvert.SubStr();
                methodConvert.Pack(1);
                return;
            }

            throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unsupported StringBuilder constructor.");
        }
        finally
        {
            foreach (byte slot in argumentSlots.Values)
                methodConvert.RemoveAnonymousVariable(slot);
        }
    }

    private static void ValidateNonNegative(MethodConvert methodConvert)
    {
        JumpTarget endTarget = new();
        methodConvert.Push(0);
        methodConvert.JumpIfGreaterOrEqual(endTarget);
        methodConvert.Push("ArgumentOutOfRangeException");
        methodConvert.Throw();
        endTarget.Instruction = methodConvert.Nop();
    }

    private static bool IsNonNegativeConstantCapacity(SemanticModel model, ExpressionSyntax expression)
    {
        return model.GetConstantValue(expression) is { HasValue: true, Value: int capacity } && capacity >= 0;
    }

    private static void HandleStringBuilderAppendString(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (TryGetConstantArgument(model, symbol, "value", arguments, out string? value) && value is { Length: 0 })
        {
            // Appending a constant empty string is a no-op. Keep the receiver evaluated once and
            // read its content so a null receiver still faults (PICKITEM on null).
            methodConvert.ConvertExpression(model, instanceExpression!);
            methodConvert.Dup();
            methodConvert.Push(0);
            methodConvert.PickItem();
            methodConvert.Drop();
            return;
        }
        AppendStringBuilderValue(methodConvert, model, instanceExpression, arguments!, symbol.Parameters[0].Type, appendNewLine: false, includeArgument: true);
    }

    private static void HandleStringBuilderAppendChar(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        AppendStringBuilderValue(methodConvert, model, instanceExpression, arguments!, symbol.Parameters[0].Type, appendNewLine: false, includeArgument: true);
    }

    private static void HandleStringBuilderAppendBuilder(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        AppendStringBuilderValue(methodConvert, model, instanceExpression, arguments!, symbol.Parameters[0].Type, appendNewLine: false, includeArgument: true);
    }

    private static void HandleStringBuilderAppendLine(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        AppendStringBuilderValue(methodConvert, model, instanceExpression, arguments ?? System.Array.Empty<SyntaxNode>(), symbol.Parameters.Length > 0 ? symbol.Parameters[0].Type : null, appendNewLine: true, includeArgument: symbol.Parameters.Length > 0);
    }

    private static void HandleStringBuilderAppendLineWithValue(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (TryGetConstantArgument(model, symbol, "value", arguments, out string? constantValue) && constantValue is not null)
        {
            AppendStringBuilderValue(methodConvert, model, instanceExpression, arguments!, symbol.Parameters[0].Type, appendNewLine: true, includeArgument: false, constantText: constantValue);
            return;
        }
        AppendStringBuilderValue(methodConvert, model, instanceExpression, arguments!, symbol.Parameters[0].Type, appendNewLine: true, includeArgument: true);
    }

    private static void HandleStringBuilderToString(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is null)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, "A StringBuilder instance is required for this operation.");
        methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.Push(0);
        methodConvert.PickItem();
        methodConvert.ChangeType(StackItemType.ByteString);
    }

    private static void HandleStringBuilderLength(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is null)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, "A StringBuilder instance is required for this operation.");
        methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.Push(0);
        methodConvert.PickItem();
        methodConvert.Size();
    }

    private static void HandleStringBuilderClear(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        if (instanceExpression is null)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, "A StringBuilder instance is required for this operation.");
        methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.Dup();
        methodConvert.Push(0);
        methodConvert.Push("");
        methodConvert.SetItem();
    }

    private static void AppendStringBuilderValue(MethodConvert methodConvert, SemanticModel model, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode> arguments, ITypeSymbol? parameterType, bool appendNewLine, bool includeArgument, string? constantText = null)
    {
        byte builderSlot = CaptureStringBuilderInstance(methodConvert, model, instanceExpression);
        byte currentSlot = methodConvert.AddAnonymousVariable();
        byte? valueSlot = null;
        if (includeArgument && parameterType is not null)
            valueSlot = ConvertStringBuilderArgument(methodConvert, model, parameterType, arguments[0]);

        LoadStringBuilderContent(methodConvert, builderSlot);
        methodConvert.AccessSlot(OpCode.STLOC, currentSlot);

        byte resultSlot = methodConvert.AddAnonymousVariable();
        methodConvert.AccessSlot(OpCode.LDLOC, currentSlot);

        if (valueSlot.HasValue)
        {
            methodConvert.AccessSlot(OpCode.LDLOC, valueSlot.Value);
            methodConvert.Cat();
        }

        if (constantText is not null)
        {
            methodConvert.Push(appendNewLine ? constantText + StringBuilderNewLine : constantText);
            methodConvert.Cat();
        }
        else if (appendNewLine)
        {
            methodConvert.Push(StringBuilderNewLine);
            methodConvert.Cat();
        }

        methodConvert.AccessSlot(OpCode.STLOC, resultSlot);
        StoreStringBuilderContent(methodConvert, builderSlot, resultSlot);

        methodConvert.AccessSlot(OpCode.LDLOC, builderSlot);

        methodConvert.RemoveAnonymousVariable(resultSlot);
        methodConvert.RemoveAnonymousVariable(currentSlot);
        if (valueSlot.HasValue)
            methodConvert.RemoveAnonymousVariable(valueSlot.Value);
        methodConvert.RemoveAnonymousVariable(builderSlot);
    }

    private static byte CaptureStringBuilderInstance(MethodConvert methodConvert, SemanticModel model, ExpressionSyntax? instanceExpression)
    {
        if (instanceExpression is null)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, "A StringBuilder instance is required for this operation.");
        methodConvert.ConvertExpression(model, instanceExpression);
        byte slot = methodConvert.AddAnonymousVariable();
        methodConvert.AccessSlot(OpCode.STLOC, slot);
        return slot;
    }

    private static void LoadStringBuilderContent(MethodConvert methodConvert, byte builderSlot)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, builderSlot);
        methodConvert.Push(0);
        methodConvert.PickItem();
    }

    private static void StoreStringBuilderContent(MethodConvert methodConvert, byte builderSlot, byte valueSlot)
    {
        methodConvert.AccessSlot(OpCode.LDLOC, builderSlot);
        methodConvert.Push(0);
        methodConvert.AccessSlot(OpCode.LDLOC, valueSlot);
        methodConvert.SetItem();
    }

    private static byte ConvertStringBuilderArgument(MethodConvert methodConvert, SemanticModel model, ITypeSymbol parameterType, SyntaxNode argument)
    {
        byte slot;
        switch (parameterType.SpecialType)
        {
            case SpecialType.System_String:
                methodConvert.ConvertExpression(model, ExtractExpression(argument));
                methodConvert.CoalesceNullStringToEmpty(model);
                slot = methodConvert.AddAnonymousVariable();
                methodConvert.AccessSlot(OpCode.STLOC, slot);
                return slot;
            case SpecialType.System_Char:
                var charExpression = ExtractExpression(argument);
                var constant = model.GetConstantValue(charExpression);
                if (constant.HasValue && constant.Value is char character)
                {
                    methodConvert.Push(NormalizeCharForUtf8(character).ToString());
                }
                else
                {
                    methodConvert.ConvertExpression(model, charExpression);
                    methodConvert.ConvertCharToUtf8(toByteString: false);
                }
                slot = methodConvert.AddAnonymousVariable();
                methodConvert.AccessSlot(OpCode.STLOC, slot);
                return slot;
            case SpecialType.System_Object:
                var nullable = methodConvert.ConvertObjectToString(model, ExtractExpression(argument));
                if (nullable) methodConvert.CoalesceNullStringToEmpty(model);
                slot = methodConvert.AddAnonymousVariable();
                methodConvert.AccessSlot(OpCode.STLOC, slot);
                return slot;
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Boolean:
                methodConvert.ConvertObjectToString(model, ExtractExpression(argument));
                slot = methodConvert.AddAnonymousVariable();
                methodConvert.AccessSlot(OpCode.STLOC, slot);
                return slot;
            default:
                var typeName = parameterType.ToString();
                if (typeName == "System.Text.StringBuilder" || typeName == "System.Text.StringBuilder?")
                {
                    methodConvert.ConvertExpression(model, ExtractExpression(argument));
                    byte nestedSlot = methodConvert.AddAnonymousVariable();
                    methodConvert.AccessSlot(OpCode.STLOC, nestedSlot);

                    JumpTarget nullBuilder = new();
                    JumpTarget end = new();
                    methodConvert.AccessSlot(OpCode.LDLOC, nestedSlot);
                    methodConvert.IsNull();
                    methodConvert.JumpIfTrue(nullBuilder);
                    LoadStringBuilderContent(methodConvert, nestedSlot);
                    methodConvert.CoalesceNullStringToEmpty(model);
                    methodConvert.Jump(end);
                    nullBuilder.Instruction = methodConvert.Nop();
                    methodConvert.Push("");
                    end.Instruction = methodConvert.Nop();

                    slot = methodConvert.AddAnonymousVariable();
                    methodConvert.AccessSlot(OpCode.STLOC, slot);
                    methodConvert.RemoveAnonymousVariable(nestedSlot);
                    return slot;
                }
                break;
        }

        throw new CompilationException(parameterType, DiagnosticId.SyntaxNotSupported, $"StringBuilder overload '{parameterType}' is not supported in Neo contracts.");
    }
}
