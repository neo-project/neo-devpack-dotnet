// Copyright (C) 2015-2026 The Neo Project.
//
// ListPattern.cs file belongs to the neo project and is free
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
    /// Convert a list pattern on a single-dimensional array to OpCodes.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about the list pattern.</param>
    /// <param name="pattern">The list pattern to be converted.</param>
    /// <param name="localIndex">The index of the local variable holding the matched array.</param>
    /// <remarks>
    /// The array must be non-null and have exactly as many elements as the pattern lists, or at least
    /// that many when the pattern contains a slice ('..'). Elements before the slice are read from the
    /// start of the array, elements after it from the end. The slice itself is never materialized, so it
    /// can only be '..' or '.. _'.
    /// </remarks>
    /// <example>
    /// <code>
    /// public static bool StartsAndEndsWell(int[] values) => values is [1, .., > 3];
    /// </code>
    /// </example>
    private void ConvertListPattern(SemanticModel model, ListPatternSyntax pattern, byte localIndex)
    {
        if (model.GetOperation(pattern) is not IListPatternOperation { InputType: IArrayTypeSymbol { IsSZArray: true } })
        {
            throw CompilationException.UnsupportedSyntax(pattern, "List patterns are only supported on single-dimensional arrays.");
        }

        int count = pattern.Patterns.Count;
        int sliceIndex = -1;
        for (int i = 0; i < count; i++)
        {
            if (pattern.Patterns[i] is not SlicePatternSyntax slice) continue;
            if (slice.Pattern is not (null or DiscardPatternSyntax))
            {
                throw CompilationException.UnsupportedSyntax(slice, "Slice patterns inside list patterns cannot match or capture the slice. Use '..' on its own.");
            }
            sliceIndex = i;
        }

        JumpTarget noMatch = new();
        JumpTarget endPattern = new();

        // A null array never matches.
        AccessSlot(OpCode.LDLOC, localIndex);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIF_L, noMatch);

        AccessSlot(OpCode.LDLOC, localIndex);
        AddInstruction(OpCode.SIZE);
        Push(sliceIndex < 0 ? count : count - 1);
        AddInstruction(sliceIndex < 0 ? OpCode.NUMEQUAL : OpCode.GE);
        Jump(OpCode.JMPIFNOT_L, noMatch);

        byte elementIndex = AddAnonymousVariable();
        for (int i = 0; i < count; i++)
        {
            if (i == sliceIndex) continue;

            AccessSlot(OpCode.LDLOC, localIndex);
            if (sliceIndex < 0 || i < sliceIndex)
            {
                Push(i);
            }
            else
            {
                // After the slice, index from the end: values[^(count - i)].
                AccessSlot(OpCode.LDLOC, localIndex);
                AddInstruction(OpCode.SIZE);
                Push(count - i);
                AddInstruction(OpCode.SUB);
            }
            AddInstruction(OpCode.PICKITEM);
            AccessSlot(OpCode.STLOC, elementIndex);
            ConvertPattern(model, pattern.Patterns[i], elementIndex);
            Jump(OpCode.JMPIFNOT_L, noMatch);
        }
        RemoveAnonymousVariable(elementIndex);

        Push(true);
        Jump(OpCode.JMP_L, endPattern);
        noMatch.Instruction = AddInstruction(OpCode.NOP);
        Push(false);
        endPattern.Instruction = AddInstruction(OpCode.NOP);

        switch (pattern.Designation)
        {
            case null:
            case DiscardDesignationSyntax:
                break;
            case SingleVariableDesignationSyntax variable:
                ILocalSymbol local = (ILocalSymbol)model.GetDeclaredSymbol(variable)!;
                AddLocalVariable(local);
                AddInstruction(OpCode.DUP);
                JumpTarget skipAssignment = new();
                Jump(OpCode.JMPIFNOT, skipAssignment);
                AccessSlot(OpCode.LDLOC, localIndex);
                StLocSlot(local);
                skipAssignment.Instruction = AddInstruction(OpCode.NOP);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(pattern, $"List pattern designation type '{pattern.Designation.GetType().Name}' is not supported. Only single variable and discard designations are allowed.");
        }
    }
}
