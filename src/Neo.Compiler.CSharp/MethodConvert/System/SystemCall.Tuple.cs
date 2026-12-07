// Copyright (C) 2015-2026 The Neo Project.
//
// SystemCall.Tuple.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Handles <c>ValueTuple.Equals(ValueTuple)</c> with an argument of the same tuple type.
    /// </summary>
    /// <remarks>
    /// .NET compares the elements pairwise with their default equality. That is reproduced for
    /// elements whose NeoVM comparison is exact: integers and enums (NUMEQUAL), bool and string
    /// (EQUAL, as for <c>==</c>), and nested tuples of these. Other element types still report NC1002.
    /// </remarks>
    private static void HandleTupleEquals(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol,
        ExpressionSyntax instanceExpression, IReadOnlyList<SyntaxNode> arguments)
    {
        var tupleType = (INamedTypeSymbol)symbol.Parameters[0].Type;
        if (!IsTupleEqualsSupported(tupleType))
            throw new CompilationException(instanceExpression, DiagnosticId.ExternMethod,
                $"Unsupported value type method: {symbol}. Only tuples of integers, enums, bool, string and such tuples are supported.");

        methodConvert.ConvertExpression(model, instanceExpression);
        methodConvert.PrepareArgumentsForMethod(model, symbol, arguments, CallingConvention.StdCall);
        methodConvert.EmitTupleEquals(tupleType);
    }

    private static bool IsTupleEqualsSupported(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol { IsTupleType: true } tuple => tuple.TupleElements.All(e => IsTupleEqualsSupported(e.Type)),
        { TypeKind: TypeKind.Enum } => true,
        { SpecialType: SpecialType.System_Boolean or SpecialType.System_String } => true,
        // GetStackItemType() matches BigInteger by name, which a user struct can share.
        { SpecialType: >= SpecialType.System_Char and <= SpecialType.System_UInt64 } => true,
        _ => type is INamedTypeSymbol named
            && named.ToString() == "System.Numerics.BigInteger"
            && named.DeclaringSyntaxReferences.IsEmpty
    };

    /// <summary>
    /// Compares the two tuples on top of the stack element by element.
    /// Stack: [left, right] → [bool]
    /// </summary>
    private void EmitTupleEquals(INamedTypeSymbol tupleType)
    {
        JumpTarget notEqual = new(), end = new();
        var elements = tupleType.TupleElements;
        for (int i = 0; i < elements.Length; i++)
        {
            Over();         // [left, right, left]
            PickItem(i);    // [left, right, left[i]]
            Over();         // [left, right, left[i], right]
            PickItem(i);    // [left, right, left[i], right[i]]
            var elementType = elements[i].Type;
            if (elementType is INamedTypeSymbol { IsTupleType: true } nested)
                EmitTupleEquals(nested);
            else if (elementType.SpecialType is SpecialType.System_Boolean or SpecialType.System_String)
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
