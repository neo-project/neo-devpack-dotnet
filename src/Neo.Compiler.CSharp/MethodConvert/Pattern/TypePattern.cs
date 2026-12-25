// Copyright (C) 2015-2026 The Neo Project.
//
// TypePattern.cs file belongs to the neo project and is free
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
using Microsoft.CodeAnalysis.Operations;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Convert a type pattern to OpCodes.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about type pattern.</param>
    /// <param name="pattern">The type pattern to be converted.</param>
    /// <param name="localIndex">The index of the local variable.</param>
    /// <example>
    /// <code>
    /// public void M(object o1)
    /// {
    ///     switch (o1)
    ///     {
    ///         case byte[]: break;
    ///         case string: break;
    ///     }
    /// }
    /// </code>
    /// <c>byte[]</c> and <c>string</c> is TypePatternSyntax.
    /// </example>
    /// <remarks>
    /// Only few type judgments are supported, such as: bool, byte[], string,
    /// Not supported ByteString, BigInteger.
    /// <see cref="Helper.GetPatternType(ITypeSymbol)"/>
    /// </remarks>
    private void ConvertTypePattern(SemanticModel model, TypePatternSyntax pattern, byte localIndex)
    {
        ITypeSymbol type = model.GetTypeInfo(pattern.Type).Type!;
        EmitPatternTypeCheck(model, pattern, type, localIndex);
    }

    private void EmitPatternTypeCheck(
        SemanticModel model,
        PatternSyntax pattern,
        ITypeSymbol targetType,
        byte localIndex,
        bool alreadyNonNull = false)
    {
        ITypeSymbol? inputType = (model.GetOperation(pattern) as IPatternOperation)?.InputType;
        if (inputType is not null && IsStaticallyGuaranteedPatternType(inputType, targetType))
        {
            if (CanPatternTypeBeNull(inputType) && !alreadyNonNull)
            {
                AccessSlot(OpCode.LDLOC, localIndex);
                AddInstruction(OpCode.ISNULL);
                AddInstruction(OpCode.NOT);
            }
            else
            {
                Push(true);
            }
            return;
        }

        AccessSlot(OpCode.LDLOC, localIndex);
        IsType(targetType.GetPatternType());
    }

    private static bool IsStaticallyGuaranteedPatternType(ITypeSymbol inputType, ITypeSymbol targetType)
    {
        ITypeSymbol unwrappedInput = GetNonNullableValueType(inputType);
        ITypeSymbol unwrappedTarget = GetNonNullableValueType(targetType);

        if (SymbolEqualityComparer.Default.Equals(unwrappedInput, unwrappedTarget))
            return true;

        if (unwrappedTarget.SpecialType == SpecialType.System_Object)
            return true;

        if (unwrappedInput.IsReferenceType && unwrappedTarget.IsReferenceType)
        {
            for (INamedTypeSymbol? baseType = unwrappedInput.BaseType; baseType is not null; baseType = baseType.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(baseType, unwrappedTarget))
                    return true;
            }
        }

        if (unwrappedTarget.TypeKind == TypeKind.Interface)
        {
            foreach (INamedTypeSymbol iface in unwrappedInput.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(iface, unwrappedTarget))
                    return true;
            }
        }

        return false;
    }

    private static bool CanPatternTypeBeNull(ITypeSymbol? type) =>
        type is null || !type.IsValueType || IsNullableValueType(type);
}
