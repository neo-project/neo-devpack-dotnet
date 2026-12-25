// Copyright (C) 2015-2026 The Neo Project.
//
// VarPattern.cs file belongs to the neo project and is free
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
    /// <summary>
    /// Convert a var pattern to OpCodes.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about the var pattern.</param>
    /// <param name="pattern">The var pattern to be converted.</param>
    /// <param name="localIndex">The index of the local variable holding the matched value.</param>
    private void ConvertVarPattern(SemanticModel model, VarPatternSyntax pattern, byte localIndex)
    {
        switch (pattern.Designation)
        {
            case DiscardDesignationSyntax:
                Push(true);
                break;
            case SingleVariableDesignationSyntax variable:
                ILocalSymbol local = (ILocalSymbol)model.GetDeclaredSymbol(variable)!;
                AddLocalVariable(local);
                AccessSlot(OpCode.LDLOC, localIndex);
                CopyStructPatternValue(local.Type);
                StLocSlot(local);
                Push(true);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(pattern, $"Var pattern designation type '{pattern.Designation.GetType().Name}' is not supported. Only single variable (e.g., 'var value') and discard (e.g., 'var _') designations are allowed.");
        }
    }

    private void CopyStructPatternValue(ITypeSymbol type)
    {
        ITypeSymbol underlying = GetNonNullableValueType(type);
        if (!underlying.IsStructArray())
            return;

        if (IsNullableValueType(type))
            EmitLiftedUnaryOperation(type, () => CopyStructValue(underlying));
        else
            CopyStructValue(underlying);
    }
}
