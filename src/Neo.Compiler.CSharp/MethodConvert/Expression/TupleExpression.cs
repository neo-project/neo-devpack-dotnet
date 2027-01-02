// Copyright (C) 2015-2026 The Neo Project.
//
// TupleExpression.cs file belongs to the neo project and is free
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
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Converts the code for tuple type into OpCodes.
    /// Tuple types expressions are a new feature introduced in C# 7.0(Released March, 2017).
    /// </summary>
    /// <param name="model">The semantic model providing context and information about the tuple type.</param>
    /// <param name="expression">The syntax representation of the tuple type statement being converted.</param>
    /// <example>
    /// The tuples feature provides concise syntax to group multiple data elements in a lightweight data structure.
    /// The following example shows how you can declare a tuple variable, initialize it, and access its data members:
    /// <code>
    /// (string, int) t1 = ("chris", 3);
    /// Runtime.Log($"Tuple with elements {t1.Item1} and {t1.Item2}.");
    /// (string Name, int Count) t2 = ("chris", 3);
    /// Runtime.Log($"Sum of {t2.Name} elements is {t2.Count}.");
    /// </code>
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/value-tuples">Tuple types</seealso>
    private void ConvertTupleExpression(SemanticModel model, TupleExpressionSyntax expression)
    {
        EmitPackedItemsLeftToRight(
            expression.Arguments.ToArray(),
            argument =>
            {
                ConvertExpression(model, argument.Expression);
                CopyTupleElement(model, argument.Expression);
            },
            OpCode.PACKSTRUCT,
            argument => CanDeferExpressionEmission(model, argument.Expression) &&
                !HasObservableEvaluationOrder(model, argument.Expression));
    }

    private void ConvertTupleAssignmentValue(SemanticModel model, AssignmentExpressionSyntax assignment, bool leaveResultOnStack)
    {
        ExpressionSyntax right = assignment.Right;
        ConvertExpression(model, right);

        // A literal already converted and copied each argument while packing it.
        if (UnwrapParentheses(right) is TupleExpressionSyntax)
            return;
        if (model.GetTypeInfo(right).ConvertedType is not INamedTypeSymbol { IsTupleType: true } source ||
            model.GetTypeInfo(assignment).Type is not INamedTypeSymbol { IsTupleType: true } target)
        {
            if (leaveResultOnStack)
                CopyTupleElement(model, right);
            return;
        }

        var elements = model.GetDeconstructionInfo(assignment).Nested;
        var plans = new SpreadElementConversionPlan[elements.Length];
        for (int i = 0; i < elements.Length; i++)
        {
            plans[i] = PlanSpreadElementConversion(model, right,
                source.TupleElements[i].Type, target.TupleElements[i].Type, boundConversion: elements[i].Conversion);
        }

        // UNPACK detaches scalars, but a struct element can still be mutated by an earlier
        // store. A user-defined conversion can even change the source before its next read.
        if (plans.All(p => p is SpreadElementConversionPlan.Identity))
        {
            if (leaveResultOnStack || source.TupleElements.Any(f => GetNonNullableValueType(f.Type).IsStructArray()))
                CopyStructValue(source);
            return;
        }
        EmitTupleConversion(model, source, new SpreadElementConversionPlan.Tuple(source, plans));
    }

    private void EmitTupleConversion(SemanticModel model, ITypeSymbol source, SpreadElementConversionPlan conversion)
    {
        if (conversion.HasSideEffects)
            CopyStructValue(source);
        EmitSpreadElementConversionPlan(model, source, conversion, copyResultStruct: true);
    }

    private void CopyTupleElement(SemanticModel model, ExpressionSyntax value)
    {
        // A tuple literal already owns its packed elements. Other values may alias a later write.
        var conversion = model.GetConversion(value);
        if (UnwrapParentheses(value) is TupleExpressionSyntax && !conversion.IsUserDefined)
            return;
        var typeInfo = model.GetTypeInfo(value);
        // In (tupleTarget, _) = (tupleVariable, 0) the conversion belongs to the argument.
        if (conversion.IsTupleConversion && typeInfo is { Type: { } source, ConvertedType: { } target })
        {
            var plan = PlanSpreadElementConversion(model, value, source, target, boundConversion: conversion);
            EmitTupleConversion(model, source, plan);
            return;
        }
        CopyStructValueBeforeStore(model, typeInfo.ConvertedType, value);
    }
}
