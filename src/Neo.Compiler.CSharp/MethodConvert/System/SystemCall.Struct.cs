// Copyright (C) 2015-2026 The Neo Project.
//
// SystemCall.Struct.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Handles the inherited <c>ValueType.Equals(object)</c> on a struct declared in the contract,
    /// with an argument of the same struct type.
    /// </summary>
    /// <remarks>
    /// .NET compares the instance fields one by one. That is reproduced for fields whose NeoVM
    /// comparison is exact: integers and enums (NUMEQUAL), bool and string (EQUAL, as for <c>==</c>),
    /// and nested structs of these. Other field types, nested structs that override
    /// <c>Equals(object)</c> (.NET calls that override for the field), and an argument whose static
    /// type is not the same struct (NeoVM cannot tell struct types apart at runtime), still report NC1002.
    /// </remarks>
    private static void HandleStructEquals(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol,
        ExpressionSyntax instanceExpression, ArgumentSyntax argument, INamedTypeSymbol structType)
    {
        var argumentType = model.GetTypeInfo(argument.Expression).Type;
        if (!SymbolEqualityComparer.Default.Equals(argumentType, structType))
            throw new CompilationException(argument, DiagnosticId.ExternMethod,
                $"Unsupported value type method: {symbol} with a {argumentType?.ToString() ?? "null"} argument. Only arguments of the same struct type are supported.");
        if (!IsStructEqualsSupported(structType))
            throw new CompilationException(instanceExpression, DiagnosticId.ExternMethod,
                $"Unsupported value type method: {symbol} on {structType}. Only structs whose fields are integers, enums, bool, string or such structs without an Equals override are supported.");

        methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.PrepareArgumentsForMethod(model, symbol, [argument], CallingConvention.StdCall);
        methodConvert.EmitStructEquals(structType);
    }

    private static bool IsStructEqualsSupported(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol { IsTupleType: true } => false,
        _ when type.IsStructArray() => type.GetFields().All(f => !OverridesObjectEquals(f.Type) && IsStructEqualsSupported(f.Type)),
        { TypeKind: TypeKind.Enum } => true,
        { SpecialType: SpecialType.System_Boolean or SpecialType.System_String } => true,
        // GetStackItemType() matches BigInteger by name, which a user type can share.
        { SpecialType: >= SpecialType.System_Char and <= SpecialType.System_UInt64 } => true,
        _ => type is INamedTypeSymbol named
            && named.ToString() == "System.Numerics.BigInteger"
            && named.DeclaringSyntaxReferences.IsEmpty
    };

    // ValueType.Equals compares a nested struct field through its Equals(object) override,
    // which the field-by-field comparison below would not reproduce.
    private static bool OverridesObjectEquals(ITypeSymbol type) =>
        type.IsStructArray() && type.GetMembers(nameof(Equals)).OfType<IMethodSymbol>().Any(m =>
            m.IsOverride && m.Parameters is [{ Type.SpecialType: SpecialType.System_Object }]);

    /// <summary>
    /// Compares the two structs on top of the stack field by field.
    /// Stack: [left, right] → [bool]
    /// </summary>
    private void EmitStructEquals(ITypeSymbol structType)
    {
        JumpTarget notEqual = new(), end = new();
        var fields = structType.GetFields();
        for (int i = 0; i < fields.Length; i++)
        {
            Over();         // [left, right, left]
            PickItem(i);    // [left, right, left[i]]
            Over();         // [left, right, left[i], right]
            PickItem(i);    // [left, right, left[i], right[i]]
            var fieldType = fields[i].Type;
            if (fieldType.IsStructArray())
                EmitStructEquals(fieldType);
            else if (fieldType.SpecialType is SpecialType.System_Boolean or SpecialType.System_String)
                Equal();
            else
                NumEqual();
            Jump(OpCode.JMPIFNOT_L, notEqual);
        }
        Drop(2);
        PushT();
        Jump(OpCode.JMP_L, end);
        notEqual.Instruction = Drop();  // Drop(2) returns its last DROP, which is not the jump target
        Drop();
        PushF();
        end.Instruction = Nop();
    }
}
