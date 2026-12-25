// Copyright (C) 2015-2026 The Neo Project.
//
// BinaryPattern.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Convert a binary pattern to OpCodes.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about binary pattern.</param>
    /// <param name="pattern">The binary pattern to be converted.</param>
    /// <param name="localIndex">The index of the local variable.</param>
    /// <param name="prefixNode">Optional shared property-pattern prefix node for the current scrutinee.</param>
    /// <param name="cachedPrefixSlots">Optional list tracking allocated prefix cache slots.</param>
    private void ConvertBinaryPattern(
        SemanticModel model,
        BinaryPatternSyntax pattern,
        byte localIndex,
        SubpatternPrefixNode? prefixNode,
        List<byte>? cachedPrefixSlots)
    {
        switch (pattern.OperatorToken.ValueText)
        {
            case "and":
                ConvertAndPattern(model, pattern.Left, pattern.Right, localIndex, prefixNode, cachedPrefixSlots);
                break;
            case "or":
                ConvertOrPattern(model, pattern.Left, pattern.Right, localIndex, prefixNode, cachedPrefixSlots);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(pattern, $"Binary pattern operator '{pattern.OperatorToken.ValueText}' is not supported. Only 'and' and 'or' operators are allowed in binary patterns.");
        }
    }

    /// <summary>
    /// Convert an "and" pattern to OpCodes.
    /// </summary>
    /// <remarks>
    /// Conjunctive "and" pattern that matches an expression when both patterns match the expression.
    /// </remarks>
    /// <param name="model">The semantic model providing context and information about "and" pattern.</param>
    /// <param name="left">The left pattern to be converted.</param>
    /// <param name="right">The right pattern to be converted.</param>
    /// <param name="localIndex">The index of the local variable.</param>
    /// <param name="prefixNode">Optional shared property-pattern prefix node for the current scrutinee.</param>
    /// <param name="cachedPrefixSlots">Optional list tracking allocated prefix cache slots.</param>
    /// <example>
    /// The following example shows how you can combine relational patterns to check if a value is in a certain range:
    /// <code>
    /// public static string Classify(int measurement) => measurement switch
    /// {
    ///     < -40 => "Too low",
    ///     >= -40 and < 0 => "Low",
    ///     >= 0 and < 10 => "Acceptable",
    ///     >= 10 and < 20 => "High",
    ///     >= 20 => "Too high"
    /// };
    /// </code>
    /// </example>
    private void ConvertAndPattern(
        SemanticModel model,
        PatternSyntax left,
        PatternSyntax right,
        byte localIndex,
        SubpatternPrefixNode? prefixNode,
        List<byte>? cachedPrefixSlots)
    {
        // Define jump targets for the right pattern and the end of the conversion process
        JumpTarget rightTarget = new();
        JumpTarget endTarget = new();

        // Convert the left pattern
        ConvertPattern(model, left, localIndex, prefixNode, cachedPrefixSlots);

        // Jump to the right pattern if the left pattern matches
        Jump(OpCode.JMPIF_L, rightTarget);

        // Push 'false' onto the evaluation stack and jump to the end if the left pattern does not match
        Push(false);
        Jump(OpCode.JMP_L, endTarget);

        // Define an instruction for the right pattern and convert it
        rightTarget.Instruction = AddInstruction(OpCode.NOP);
        ConvertPattern(model, right, localIndex, prefixNode, cachedPrefixSlots);

        // Define an instruction for the end of the conversion process
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    /// <summary>
    /// Convert an "or" pattern to OpCodes.
    /// </summary>
    /// <remarks>
    /// Disjunctive "or" pattern that matches an expression when either pattern matches the expression.
    /// </remarks>
    /// <param name="model">The semantic model providing context and information about "or" pattern.</param>
    /// <param name="left">The left pattern to be converted.</param>
    /// <param name="right">The right pattern to be converted.</param>
    /// <param name="localIndex">The index of the local variable.</param>
    /// <param name="prefixNode">Optional shared property-pattern prefix node for the current scrutinee.</param>
    /// <param name="cachedPrefixSlots">Optional list tracking allocated prefix cache slots.</param>
    /// <example>
    /// As the following example shows:
    /// <code>
    /// public static string GetCalendarSeason(int month) => month switch
    /// {
    ///     3 or 4 or 5 => "spring",
    ///     6 or 7 or 8 => "summer",
    ///     9 or 10 or 11 => "autumn",
    ///     12 or 1 or 2 => "winter",
    ///     _ => throw new Exception($"Unexpected month: {month}."),
    /// };
    /// </code>
    /// As the preceding example shows, you can repeatedly use the pattern combinators in a pattern.
    /// </example>
    private void ConvertOrPattern(
        SemanticModel model,
        PatternSyntax left,
        PatternSyntax right,
        byte localIndex,
        SubpatternPrefixNode? prefixNode,
        List<byte>? cachedPrefixSlots)
    {
        if (prefixNode is not null && cachedPrefixSlots is not null)
            EnsureLazyPrefixSlotsAllocated(prefixNode, cachedPrefixSlots);

        PatternPrefixSnapshot? snapshot = prefixNode is not null
            ? PatternPrefixSnapshot.Capture(prefixNode)
            : null;

        // Define jump targets for the right pattern and the end of the conversion process
        JumpTarget rightTarget = new();
        JumpTarget endTarget = new();

        // Convert the left pattern; restore compile-time definite-init/null-check state
        // before emitting the right branch while keeping lazy-cached member slots alive
        // so failed-branch member reads are reused instead of re-evaluated.
        ConvertPattern(model, left, localIndex, prefixNode, cachedPrefixSlots);
        snapshot?.Restore();

        // Jump to the right pattern if the left pattern does not match
        Jump(OpCode.JMPIFNOT_L, rightTarget);

        // Push 'true' onto the evaluation stack and jump to the end if the left pattern matches
        Push(true);
        Jump(OpCode.JMP_L, endTarget);

        // Define an instruction for the right pattern and convert it; restore flow state
        // again so siblings after the 'or' only skip lazy/null checks when guaranteed.
        rightTarget.Instruction = AddInstruction(OpCode.NOP);
        ConvertPattern(model, right, localIndex, prefixNode, cachedPrefixSlots);
        snapshot?.Restore();

        // Define an instruction for the end of the conversion process
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }
}
