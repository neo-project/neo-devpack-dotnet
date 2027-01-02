// Copyright (C) 2015-2026 The Neo Project.
//
// AssignmentExpression.cs file belongs to the neo project and is free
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
using System.Linq;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    // Follow only value-type fields rooted in an ordinary local or parameter.
    // Reloading a property, reference receiver or ref alias could change the target.
    private static ISymbol? GetValueTypeSlot(SemanticModel model, ExpressionSyntax receiver)
    {
        receiver = UnwrapIdentityReceiver(model, receiver);
        while (receiver is MemberAccessExpressionSyntax member)
        {
            if (model.GetSymbolInfo(member.Name).Symbol is not IFieldSymbol
                { IsStatic: false, RefKind: RefKind.None, Type.IsValueType: true, ContainingType.IsValueType: true })
                return null;
            receiver = UnwrapIdentityReceiver(model, member.Expression);
        }
        if (receiver is not IdentifierNameSyntax name)
            return null;
        ISymbol? slot = model.GetSymbolInfo(name).Symbol;
        return slot is ILocalSymbol { Type.IsValueType: true, RefKind: RefKind.None }
            or IParameterSymbol { Type.IsValueType: true, RefKind: RefKind.None } ? slot : null;
    }

    private bool ShouldReloadFieldReceiver(SemanticModel model, ExpressionSyntax receiver, ExpressionSyntax right) =>
        GetValueTypeSlot(model, receiver) is { } slot && MayReplaceSlot(model, slot, right);

    private bool MayReplaceSlot(SemanticModel model, ISymbol slot, ExpressionSyntax expression)
    {
        // A write to the variable can replace its backing array. Captures and ref aliases
        // can write indirectly, even when the expression never names the variable.
        var flow = model.AnalyzeDataFlow(expression);
        var comparer = SymbolEqualityComparer.Default;
        return flow is not { Succeeded: true } ||
            flow.WrittenInside.Contains(slot, comparer) ||
            flow.Captured.Contains(slot, comparer) ||
            _refLocalBindings.Values.Any(binding => comparer.Equals(binding.LocalSymbol, slot) || comparer.Equals(binding.ParameterSymbol, slot));
    }

    private void StoreFieldOnCurrentReceiver(SemanticModel model, ExpressionSyntax receiver, int index, bool leaveResultOnStack)
    {
        if (leaveResultOnStack) Dup();
        ConvertExpression(model, receiver);
        Push(index);
        Rot();
        SetItem();
    }

    /// <summary>
    /// Converts the code for assignment expression into OpCodes.
    /// Include assignment operator (=), null-coalescing assignment operator (??=) and compound assignment(+=, -=, *=, /= ... )
    /// </summary>
    /// <param name="model">The semantic model providing context and information about assignment expression.</param>
    /// <param name="expression">The syntax representation of the assignment expression statement being converted.</param>
    /// <example>
    /// The following code covers three branches. If you want to see the example code for only one of the branches,
    /// you can look at the comments of the corresponding method.
    /// <code>
    /// public class Cat
    /// {
    ///     public string Name { get; set; }
    /// }
    /// </code>
    /// <code>
    /// Cat nullableCat = null;
    /// Cat nonNullableCat = new() { Name = "Mimi" };
    /// nullableCat ??= nonNullableCat;
    /// var logInfo = "Nullable cat: ";
    /// logInfo += nullableCat.Name;
    /// Runtime.Log(log);
    /// </code>
    /// </example>
    /// <seealso cref="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/assignment-operator"/>
    private void ConvertAssignmentExpression(SemanticModel model, AssignmentExpressionSyntax expression, bool leaveResultOnStack = true)
    {
        switch (expression.OperatorToken.ValueText)
        {
            case "=":
                ConvertSimpleAssignmentExpression(model, expression, leaveResultOnStack);
                break;
            case "??=":
                ConvertCoalesceAssignmentExpression(model, expression, leaveResultOnStack);
                break;
            default:
                ConvertComplexAssignmentExpression(model, expression);
                break;
        }
    }
}
