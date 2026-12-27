// Copyright (C) 2015-2026 The Neo Project.
//
// Pattern.cs file belongs to the neo project and is free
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

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Convert pattern to OpCodes.
    /// </summary>
    /// <param name="model"></param>
    /// <param name="pattern"></param>
    /// <param name="localIndex"></param>
    /// <exception cref="CompilationException"></exception>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/patterns#logical-patterns">
    /// Pattern matching - the is and switch expressions, and operators and, or and not in patterns
    /// </seealso>
    private void ConvertPattern(SemanticModel model, PatternSyntax pattern, byte localIndex)
    {
        SubpatternPrefixNode? prefixRoot = TryBuildPatternPrefixTrie(model, pattern);
        if (prefixRoot is null)
        {
            ConvertPattern(model, pattern, localIndex, prefixNode: null, cachedPrefixSlots: null);
            return;
        }

        List<byte> cachedPrefixSlots = [];
        try
        {
            ConvertPattern(model, pattern, localIndex, prefixRoot, cachedPrefixSlots);
        }
        finally
        {
            for (int i = cachedPrefixSlots.Count - 1; i >= 0; i--)
                RemoveAnonymousVariable(cachedPrefixSlots[i]);
        }
    }

    private void ConvertPattern(
        SemanticModel model,
        PatternSyntax pattern,
        byte localIndex,
        SubpatternPrefixNode? prefixNode,
        List<byte>? cachedPrefixSlots)
    {
        switch (pattern)
        {
            // Convert "and" / "or" patterns to OpCodes.
            //Example: return value is > 1 and < 100;
            //Example: return value is >= 80 or <= 20;
            case BinaryPatternSyntax binaryPattern:
                ConvertBinaryPattern(model, binaryPattern, localIndex, prefixNode, cachedPrefixSlots);
                break;
            // Convert a constant pattern to OpCodes.
            //Example: return value is > 1;
            //Example: return value is null;
            case ConstantPatternSyntax constantPattern:
                ConvertConstantPattern(model, constantPattern, localIndex);
                break;
            // Convert a declaration pattern to OpCodes.
            //Example: if (greeting is string message)
            case DeclarationPatternSyntax declarationPattern:
                ConvertDeclarationPattern(model, declarationPattern, localIndex);
                break;
            // Convert a discard pattern (_) to OpCodes.
            //Example: if (greeting2 is string _)
            case DiscardPatternSyntax:
                Push(true);
                break;
            // Convert a relational pattern to OpCodes.
            //Example: return value is > 1;
            case RelationalPatternSyntax relationalPattern:
                ConvertRelationalPattern(model, relationalPattern, localIndex);
                break;
            //Convert type pattern to OpCodes.
            //Example:
            //switch (o1)
            //{
            //    case byte[]: break;
            //    case string: break;
            //}
            case TypePatternSyntax typePattern:
                ConvertTypePattern(model, typePattern, localIndex);
                break;
            // Convert a "not" pattern to OpCodes.
            //Example: return value is not null;
            case UnaryPatternSyntax unaryPattern when unaryPattern.OperatorToken.ValueText == "not":
                ConvertNotPattern(model, unaryPattern, localIndex, prefixNode, cachedPrefixSlots);
                break;
            // Convert a parenthesized pattern to OpCodes.
            //Example: return value is (> 1 and < 100);
            case ParenthesizedPatternSyntax parenthesizedPattern:
                ConvertParenthesizedPatternSyntax(model, parenthesizedPattern, localIndex, prefixNode, cachedPrefixSlots);
                break;
            case RecursivePatternSyntax recursivePattern:
                ConvertRecursivePattern(model, recursivePattern, localIndex, prefixNode, cachedPrefixSlots);
                break;
            // Convert a list pattern on an array to OpCodes.
            //Example: return values is [1, .., > 3];
            case ListPatternSyntax listPattern:
                ConvertListPattern(model, listPattern, localIndex);
                break;
            // Convert a var pattern to OpCodes.
            //Example: if (greeting is var message)
            case VarPatternSyntax varPattern:
                ConvertVarPattern(model, varPattern, localIndex);
                break;
            default:
                //Example:
                //public static void M(object o1, object o2)
                //{
                //  var t = (o1, o2);
                //  if (t is (int, string)) { }
                //}
                throw CompilationException.UnsupportedSyntax(pattern, $"Pattern type '{pattern.GetType().Name}' is not supported. Supported patterns are: binary (and/or), constant, declaration, discard (_), relational, type, unary (not), parenthesized, recursive, list, and var patterns.");
        }
    }
}
