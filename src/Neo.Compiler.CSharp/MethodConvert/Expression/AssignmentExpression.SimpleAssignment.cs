// Copyright (C) 2015-2026 The Neo Project.
//
// AssignmentExpression.SimpleAssignment.cs file belongs to the neo project and is free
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
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private readonly Dictionary<SyntaxNode, (byte Slot, Stack<int>? Fields)> _tupleAssignmentReceiverSlots = new();

    /// <summary>
    /// Converts the code for simple assignment expression into OpCodes.
    /// The assignment operator = assigns the value of its right-hand operand to a variable,
    /// a property, or an indexer element given by its left-hand operand.
    /// </summary>
    /// <param name="model">The semantic model providing context and information about simple assignment expression.</param>
    /// <param name="expression">The syntax representation of the simple assignment expression statement being converted.</param>
    /// <exception cref="CompilationException">Thrown when the syntax is not supported.</exception>
    /// <remarks>
    /// The result of an assignment expression is the value assigned to the left-hand operand.
    /// The type of the right-hand operand must be the same as the type of the left-hand operand or implicitly convertible to it.
    /// </remarks>
    /// <example>
    /// The assignment operator = is right-associative, that is, an expression of the form
    /// <c>a = b = c</c> is evaluated as <c>a = (b = c)</c>
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/assignment-operator">Assignment operators</seealso>
    /// <param name="leaveResultOnStack">
    /// When <see langword="true"/> (the default, and the only value used in expression context) the
    /// assigned value is left on the stack as the expression result. When <see langword="false"/>
    /// (statement context) the result is not produced, avoiding a dead <c>DUP</c> that the statement
    /// would immediately <c>DROP</c>.
    /// </param>
    private void ConvertSimpleAssignmentExpression(SemanticModel model, AssignmentExpressionSyntax expression, bool leaveResultOnStack = true)
    {
        if (expression.Left is TupleExpressionSyntax tupleLeft)
        {
            // Evaluate receivers before the RHS. A value-type variable still denotes
            // the same storage location if the RHS replaces its contents.
            using var scope = PreserveAnonymousVariables();
            try
            {
                CaptureTupleAssignmentReceivers(model, tupleLeft, expression.Right);
                ConvertExpression(model, expression.Right);
                if (leaveResultOnStack)
                {
                    CopyTupleElement(model, expression.Right);
                    AddInstruction(OpCode.DUP);
                }
                ConvertTupleAssignment(model, tupleLeft);
                return;
            }
            finally
            {
                foreach (ArgumentSyntax argument in tupleLeft.Arguments)
                    _tupleAssignmentReceiverSlots.Remove(argument.Expression);
            }
        }

        ITypeSymbol assignedType = model.GetTypeInfo(expression).Type ?? model.Compilation.GetSpecialType(SpecialType.System_Object);

        if (expression.Right is RefExpressionSyntax refExpression &&
            expression.Left is IdentifierNameSyntax identifierLeft)
        {
            if (model.GetSymbolInfo(identifierLeft).Symbol is not ILocalSymbol local || !HasRefBinding(local))
            {
                throw CompilationException.UnsupportedSyntax(expression,
                    "Ref assignments are only supported for previously-declared ref locals.");
            }

            ValidateRefReassignment(expression);
            BindRefLocal(model, local, refExpression);
            if (leaveResultOnStack)
                LdLocSlot(local);
            return;
        }

        switch (expression.Left)
        {
            case ElementAccessExpressionSyntax left:
                ConvertElementAccessAssignment(model, left, expression.Right, leaveResultOnStack);
                return;
            case MemberAccessExpressionSyntax left:
                ConvertMemberAccessAssignment(model, left, expression.Right, leaveResultOnStack);
                return;
        }

        ConvertExpression(model, expression.Right);
        CopyStructValueBeforeStore(model, assignedType, expression.Right);
        if (leaveResultOnStack)
            AddInstruction(OpCode.DUP);
        switch (expression.Left)
        {
            case DeclarationExpressionSyntax left:
                ConvertDeclarationAssignment(model, left);
                break;
            case IdentifierNameSyntax left:
                ConvertIdentifierNameAssignment(model, left);
                break;
            case FieldExpressionSyntax left:
                ConvertFieldAssignment(model, left);
                break;
            case TupleExpressionSyntax left:
                ConvertTupleAssignment(model, left);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression.Left,
                    $"Assignment can only be performed on declarations, element access, identifiers, member access, or tuple expressions. Found: {expression.Left.GetType().Name}");
        }
    }

    private void ConvertFieldAssignment(SemanticModel model, FieldExpressionSyntax left)
    {
        if (model.GetSymbolInfo(left).Symbol is not IFieldSymbol fieldSymbol)
        {
            throw CompilationException.UnsupportedSyntax(left, "Field expressions must resolve to a compiler-generated backing field.");
        }

        if (fieldSymbol.IsStatic)
        {
            StoreStaticField(fieldSymbol, model.Compilation);
            return;
        }

        int fieldIndex = GetInstanceFieldIndex(fieldSymbol);
        AccessSlot(OpCode.LDARG, 0);
        Push(fieldIndex);
        AddInstruction(OpCode.ROT);
        AddInstruction(OpCode.SETITEM);
    }

    private void ConvertDeclarationAssignment(SemanticModel model, DeclarationExpressionSyntax left)
    {
        ITypeSymbol type = model.GetTypeInfo(left).Type!;
        if (!type.IsValueType)
            throw CompilationException.UnsupportedSyntax(left, $"Declaration assignments in tuples must be value types. Found: {type.Name}. Consider using a different assignment pattern.");
        AddInstruction(OpCode.UNPACK);
        AddInstruction(OpCode.DROP);
        foreach (VariableDesignationSyntax variable in ((ParenthesizedVariableDesignationSyntax)left.Designation).Variables)
        {
            switch (variable)
            {
                case SingleVariableDesignationSyntax singleVariableDesignation:
                    ILocalSymbol local = (ILocalSymbol)model.GetDeclaredSymbol(singleVariableDesignation)!;
                    AddLocalVariable(local);
                    StLocSlot(local);
                    break;
                case DiscardDesignationSyntax:
                    AddInstruction(OpCode.DROP);
                    break;
                default:
                    throw CompilationException.UnsupportedSyntax(variable, $"Variable designation type '{variable.GetType().Name}' is not supported. Only single variable and discard designations are allowed.");
            }
        }
    }

    private void ConvertElementAccessAssignment(SemanticModel model, ElementAccessExpressionSyntax left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        if (model.GetSymbolInfo(left).Symbol is IPropertySymbol property)
        {
            if (left.ArgumentList.Arguments.Count != 1)
                throw new CompilationException(left.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {left.ArgumentList.Arguments}");
            if (property.SetMethod is null)
                throw CompilationException.UnsupportedSyntax(left, $"Element assignment through indexer '{property.Name}' is not supported because the indexer does not expose a setter.");
            if (!NeedInstanceConstructor(property.SetMethod))
            {
                EmitIgnoredReceiverIfNeeded(model, property, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                ConvertExpression(model, right);
                CopyStructValueBeforeStore(model, property.Type, right);
                if (leaveResultOnStack)
                {
                    AddInstruction(OpCode.DUP);
                    AddInstruction(OpCode.REVERSE3);
                }
                else
                {
                    AddInstruction(OpCode.SWAP);
                }
            }
            else
            {
                ConvertExpression(model, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                ConvertExpression(model, right);
                CopyStructValueBeforeStore(model, property.Type, right);
                if (leaveResultOnStack)
                {
                    AddInstruction(OpCode.DUP);
                    AddInstruction(OpCode.REVERSE4);
                }
                else
                {
                    AddInstruction(OpCode.REVERSE3);
                }
            }
            CallMethodWithConvention(model, property.SetMethod, CallingConvention.Cdecl, left.Expression);
        }
        else
        {
            IArrayTypeSymbol? arrayType = model.GetTypeInfo(left.Expression).Type as IArrayTypeSymbol;
            if (arrayType is not null && arrayType.Rank > 1)
            {
                EnsureMultiDimensionalArguments(left.ArgumentList.Arguments, arrayType.Rank, left.ArgumentList);
                ConvertExpression(model, left.Expression);
                EmitArrayDimensionNavigation(model, left.ArgumentList.Arguments, arrayType.Rank - 1);
                ConvertExpression(model, left.ArgumentList.Arguments[left.ArgumentList.Arguments.Count - 1].Expression);
            }
            else
            {
                if (left.ArgumentList.Arguments.Count != 1)
                    throw new CompilationException(left.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {left.ArgumentList.Arguments}");
                ConvertExpression(model, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
            }

            ConvertExpression(model, right);
            CopyStructValueBeforeStore(model, model.GetTypeInfo(left).Type, right);
            if (leaveResultOnStack)
            {
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
            }
            AddInstruction(OpCode.SETITEM);
        }
    }

    private void ConvertIdentifierNameAssignment(SemanticModel model, IdentifierNameSyntax left)
    {
        ISymbol symbol = model.GetSymbolInfo(left).Symbol!;
        switch (symbol)
        {
            case IDiscardSymbol:
                AddInstruction(OpCode.DROP);
                break;
            case IFieldSymbol field:
                if (field.IsStatic)
                {
                    StoreStaticField(field, model.Compilation);
                }
                else
                {
                    int index = GetInstanceFieldIndex(field);
                    AddInstruction(OpCode.LDARG0);
                    Push(index);
                    AddInstruction(OpCode.ROT);
                    AddInstruction(OpCode.SETITEM);
                }
                break;
            case ILocalSymbol local:
                StLocSlot(local);
                break;
            case IParameterSymbol parameter:
                StArgSlot(parameter);
                break;
            case IPropertySymbol property:
                // Check if the property is within a constructor and is readonly
                // C# document here https://learn.microsoft.com/en-us/dotnet/csharp/properties
                // example of this syntax:
                // public class Person
                // {
                //     public Person(string firstName) => FirstName = firstName;
                //     // Readonly property
                //     public string FirstName { get; }
                // }
                if (property.SetMethod == null)
                {
                    IFieldSymbol[] fields = property.ContainingType.GetAllMembers().OfType<IFieldSymbol>().ToArray();
                    fields = fields.Where(p => !p.IsStatic).ToArray();
                    int backingFieldIndex = ResolveInstancePropertyBackingFieldIndex(property, fields);
                    AccessSlot(OpCode.LDARG, 0);
                    Push(backingFieldIndex);
                    AddInstruction(OpCode.ROT);
                    AddInstruction(OpCode.SETITEM);
                }
                else
                {
                    if (NeedInstanceConstructor(property.SetMethod)) AddInstruction(OpCode.LDARG0);
                    CallMethodWithConvention(model, property.SetMethod, CallingConvention.Cdecl, isImplicitThis: !property.IsStatic);
                }
                break;
            default:
                throw CompilationException.UnsupportedSyntax(left, $"Cannot assign to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, properties, and discard symbols are supported.");
        }
    }

    private void ConvertMemberAccessAssignment(SemanticModel model, MemberAccessExpressionSyntax left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        ISymbol symbol = model.GetSymbolInfo(left.Name).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                if (field.IsStatic)
                {
                    ConvertExpression(model, right);
                    CopyStructValueBeforeStore(model, field.Type, right);
                    if (leaveResultOnStack)
                        AddInstruction(OpCode.DUP);
                    StoreStaticField(field, model.Compilation);
                }
                else
                {
                    int index = GetFieldIndex(model.GetTypeInfo(left.Expression).Type, field);
                    bool reload = ShouldReloadFieldReceiver(model, left.Expression, right);
                    if (!reload)
                    {
                        ConvertExpression(model, left.Expression);
                        Push(index);
                    }
                    ConvertExpression(model, right);
                    CopyStructValueBeforeStore(model, field.Type, right);
                    if (reload)
                    {
                        StoreFieldOnCurrentReceiver(model, left.Expression, index, leaveResultOnStack);
                        return;
                    }
                    if (leaveResultOnStack)
                    {
                        AddInstruction(OpCode.DUP);
                        AddInstruction(OpCode.REVERSE4);
                        AddInstruction(OpCode.REVERSE3);
                    }
                    AddInstruction(OpCode.SETITEM);
                }
                break;
            case IPropertySymbol property:
                if (!NeedInstanceConstructor(property.SetMethod!))
                {
                    EmitIgnoredReceiverIfNeeded(model, property, left.Expression);
                    ConvertExpression(model, right);
                    CopyStructValueBeforeStore(model, property.Type, right);
                    if (leaveResultOnStack)
                        AddInstruction(OpCode.DUP);
                }
                else
                {
                    ConvertExpression(model, left.Expression);
                    ConvertExpression(model, right);
                    CopyStructValueBeforeStore(model, property.Type, right);
                    if (leaveResultOnStack)
                    {
                        AddInstruction(OpCode.DUP);
                        AddInstruction(OpCode.REVERSE3);
                    }
                    else
                    {
                        AddInstruction(OpCode.SWAP);
                    }
                }
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(left, $"Cannot assign to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, properties, and discard symbols are supported.");
        }
    }

    private void CaptureTupleAssignmentReceivers(SemanticModel model, TupleExpressionSyntax tuple, ExpressionSyntax right)
    {
        foreach (ArgumentSyntax argument in tuple.Arguments)
        {
            if (argument.Expression is not MemberAccessExpressionSyntax memberAccess)
                continue;

            ISymbol? symbol = model.GetSymbolInfo(memberAccess.Name).Symbol;
            if (symbol is IPropertySymbol propertySymbol && !NeedInstanceConstructor(propertySymbol.SetMethod!))
            {
                EmitIgnoredReceiverIfNeeded(model, propertySymbol, memberAccess.Expression);
                continue;
            }
            bool instanceMember = symbol switch
            {
                IFieldSymbol field => !field.IsStatic,
                IPropertySymbol property => !property.IsStatic,
                _ => false,
            };
            if (!instanceMember)
                continue;

            // Earlier targets write left to right. Other receivers are evaluated before the RHS.
            if (symbol is IFieldSymbol && GetValueTypeSlot(model, memberAccess.Expression) is { } variable &&
                (MayReplaceSlot(model, variable, right) || tuple.Arguments.Any(target => target.Expression switch
                {
                    IdentifierNameSyntax name => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, variable),
                    MemberAccessExpressionSyntax other when other != memberAccess =>
                        GetValueTypeSlot(model, other.Expression) is { } otherSlot
                            ? other.SpanStart < memberAccess.SpanStart &&
                                SymbolEqualityComparer.Default.Equals(otherSlot, variable) &&
                                IsReceiverField(model, memberAccess.Expression, other)
                            : MayReplaceSlot(model, variable, other.Expression),
                    _ => false,
                })))
                continue;

            // Capture the object once, then follow its struct fields at writeback.
            // An earlier target may replace one of those fields.
            ExpressionSyntax receiver = memberAccess.Expression;
            Stack<int>? fields = null;
            if (symbol is IFieldSymbol)
            {
                ExpressionSyntax root = UnwrapIdentityReceiver(model, receiver);
                while (root is MemberAccessExpressionSyntax part &&
                    model.GetSymbolInfo(part.Name).Symbol is IFieldSymbol { IsStatic: false, RefKind: RefKind.None, Type.IsValueType: true } field)
                {
                    (fields ??= new()).Push(GetFieldIndex(model.GetTypeInfo(part.Expression).Type, field));
                    root = UnwrapIdentityReceiver(model, part.Expression);
                }
                if (fields is not null && model.GetTypeInfo(root).Type?.IsReferenceType == true)
                    receiver = root;
                else
                    fields = null;
            }
            byte slot = AddAnonymousVariable();
            ConvertExpression(model, receiver);
            AccessSlot(OpCode.STLOC, slot);
            _tupleAssignmentReceiverSlots.Add(memberAccess, (slot, fields));
        }
    }

    private static bool IsReceiverField(SemanticModel model, ExpressionSyntax receiver, MemberAccessExpressionSyntax target)
    {
        if (model.GetSymbolInfo(target.Name).Symbol is not IFieldSymbol targetField)
            return false;
        while (UnwrapIdentityReceiver(model, receiver) is MemberAccessExpressionSyntax member)
        {
            if (model.GetSymbolInfo(member.Name).Symbol is IFieldSymbol field &&
                SymbolEqualityComparer.Default.Equals(field.CorrespondingTupleField ?? field,
                    targetField.CorrespondingTupleField ?? targetField))
                return true;
            receiver = member.Expression;
        }
        return false;
    }

    private void EmitIgnoredReceiverIfNeeded(SemanticModel model, IPropertySymbol property, ExpressionSyntax receiver)
    {
        if (property.IsStatic)
            return;

        receiver = UnwrapIdentityReceiver(model, receiver);
        if (receiver is not (ThisExpressionSyntax or BaseExpressionSyntax))
        {
            ConvertExpression(model, receiver);
            AddInstruction(OpCode.DROP);
        }
    }

    private static ExpressionSyntax UnwrapIdentityReceiver(SemanticModel model, ExpressionSyntax receiver)
    {
        while (true)
        {
            if (receiver is ParenthesizedExpressionSyntax parenthesized)
                receiver = parenthesized.Expression;
            else if (receiver is PostfixUnaryExpressionSyntax { OperatorToken.ValueText: "!" } nullForgiving)
                receiver = nullForgiving.Operand;
            else if (receiver is CastExpressionSyntax cast &&
                model.GetTypeInfo(cast.Type).Type is ITypeSymbol targetType &&
                model.ClassifyConversion(cast.Expression, targetType).IsIdentity)
                // An identity cast does not create a receiver argument for this/base.
                receiver = cast.Expression;
            else
                break;
        }

        return receiver;
    }

    private void ConvertTupleMemberAccessAssignment(SemanticModel model, MemberAccessExpressionSyntax left)
    {
        ISymbol symbol = model.GetSymbolInfo(left.Name).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                if (field.IsStatic)
                {
                    CopyStructTarget(field.Type);
                    StoreStaticField(field, model.Compilation);
                }
                else
                {
                    int index = GetFieldIndex(model.GetTypeInfo(left.Expression).Type, field);
                    if (!_tupleAssignmentReceiverSlots.TryGetValue(left, out var receiver))
                    {
                        StoreFieldOnCurrentReceiver(model, left.Expression, index, leaveResultOnStack: false);
                        break;
                    }
                    AccessSlot(OpCode.LDLOC, receiver.Slot);
                    if (receiver.Fields is not null)
                    {
                        foreach (int fieldIndex in receiver.Fields)
                        {
                            Push(fieldIndex);
                            PickItem();
                        }
                    }
                    Push(index);
                    AddInstruction(OpCode.ROT);
                    AddInstruction(OpCode.SETITEM);
                }
                break;
            case IPropertySymbol property:
                if (NeedInstanceConstructor(property.SetMethod!))
                    AccessSlot(OpCode.LDLOC, _tupleAssignmentReceiverSlots[left].Slot);
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(left, $"Cannot assign to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, properties, and discard symbols are supported.");
        }
    }

    private void CopyStructTarget(ITypeSymbol? type)
    {
        if (type is null)
            return;
        ITypeSymbol underlying = GetNonNullableValueType(type);
        if (underlying.IsStructArray())
            EmitLiftedUnaryOperation(type, () => CopyStructValue(underlying));
    }

    private void ConvertTupleAssignment(SemanticModel model, TupleExpressionSyntax left)
    {
        AddInstruction(OpCode.UNPACK);
        AddInstruction(OpCode.DROP);
        foreach (ArgumentSyntax argument in left.Arguments)
        {
            switch (argument.Expression)
            {
                case DeclarationExpressionSyntax declaration:
                    switch (declaration.Designation)
                    {
                        case SingleVariableDesignationSyntax singleVariableDesignation:
                            ILocalSymbol local = (ILocalSymbol)model.GetDeclaredSymbol(singleVariableDesignation)!;
                            AddLocalVariable(local);
                            CopyStructTarget(local.Type);
                            StLocSlot(local);
                            break;
                        case DiscardDesignationSyntax:
                            AddInstruction(OpCode.DROP);
                            break;
                        default:
                            throw CompilationException.UnsupportedSyntax(argument, $"Tuple assignment designation type '{declaration.Designation.GetType().Name}' is not supported. Only single variable and discard designations are allowed.");
                    }
                    break;
                case IdentifierNameSyntax identifier:
                    switch (model.GetSymbolInfo(identifier).Symbol)
                    {
                        case ILocalSymbol localTarget:
                            CopyStructTarget(localTarget.Type);
                            break;
                        case IParameterSymbol parameterTarget:
                            CopyStructTarget(parameterTarget.Type);
                            break;
                        case IFieldSymbol { IsStatic: true } fieldTarget:
                            CopyStructTarget(fieldTarget.Type);
                            break;
                    }
                    ConvertIdentifierNameAssignment(model, identifier);
                    break;
                case MemberAccessExpressionSyntax memberAccess:
                    ConvertTupleMemberAccessAssignment(model, memberAccess);
                    break;
                default:
                    throw CompilationException.UnsupportedSyntax(argument, $"Tuple assignment element type '{argument.Expression.GetType().Name}' is not supported. Only declarations, identifiers, and member access expressions are allowed.");
            }
        }
    }

    private static bool IsSupportedConditionalAccessAssignment(AssignmentExpressionSyntax assignment)
    {
        return assignment.Kind() switch
        {
            SyntaxKind.SimpleAssignmentExpression or
            SyntaxKind.AddAssignmentExpression or
            SyntaxKind.SubtractAssignmentExpression or
            SyntaxKind.MultiplyAssignmentExpression or
            SyntaxKind.DivideAssignmentExpression or
            SyntaxKind.ModuloAssignmentExpression or
            SyntaxKind.AndAssignmentExpression or
            SyntaxKind.ExclusiveOrAssignmentExpression or
            SyntaxKind.OrAssignmentExpression or
            SyntaxKind.LeftShiftAssignmentExpression or
            SyntaxKind.RightShiftAssignmentExpression or
            SyntaxKind.UnsignedRightShiftAssignmentExpression or
            SyntaxKind.CoalesceAssignmentExpression => true,
            _ => false
        };
    }

    private void ConvertConditionalAccessAssignment(SemanticModel model, ConditionalAccessExpressionSyntax conditional, AssignmentExpressionSyntax assignment)
    {
        if (assignment.Left is not MemberBindingExpressionSyntax and not ElementBindingExpressionSyntax)
            throw CompilationException.UnsupportedSyntax(assignment.Left, $"Unsupported null-conditional assignment target '{assignment.Left.GetType().Name}'. Only member and element bindings are supported.");

        // Build the full ?. chain (outermost to innermost) so we can conditionally guard every hop
        // before the setter runs. This mirrors Roslyn's lowering but keeps the receivers alive for
        // ref-aware setters like field-backed properties.
        List<ConditionalAccessExpressionSyntax> chain = [];
        ConditionalAccessExpressionSyntax? cursor = conditional;
        while (cursor is not null)
        {
            chain.Add(cursor);
            if (cursor.WhenNotNull == assignment)
                break;
            if (cursor.WhenNotNull is not ConditionalAccessExpressionSyntax next)
            {
                throw CompilationException.UnsupportedSyntax(assignment, "Unable to resolve the full conditional access chain for the null-conditional assignment target.");
            }
            cursor = next;
        }

        JumpTarget nullSkipTarget = new();
        JumpTarget endTarget = new();

        if (!NeedInstanceConstructor(Symbol) &&
            UnwrapIdentityReceiver(model, chain[0].Expression) is ThisExpressionSyntax)
        {
            // Receiverless methods have no hidden argument slot. Their stateless this is
            // nevertheless non-null; represent it as an empty instance for the guard.
            AddInstruction(OpCode.NEWARRAY0);
        }
        else
        {
            ConvertExpression(model, chain[0].Expression);
        }

        byte receiverSlot = 0;
        for (int i = 0; i < chain.Count; i++)
        {
            bool isLast = i == chain.Count - 1;
            AddInstruction(OpCode.DUP);
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIF_L, nullSkipTarget);

            if (!isLast)
            {
                ConvertConditionalBindingExpression(model, chain[i + 1].Expression);
                continue;
            }

            receiverSlot = AddAnonymousVariable();
            AccessSlot(OpCode.STLOC, receiverSlot);
        }

        switch (assignment.Left)
        {
            case MemberBindingExpressionSyntax memberBinding:
                if (assignment.Kind() == SyntaxKind.SimpleAssignmentExpression)
                    ConvertConditionalMemberBindingAssignment(model, memberBinding, assignment.Right, receiverSlot);
                else if (assignment.Kind() == SyntaxKind.CoalesceAssignmentExpression)
                    ConvertConditionalMemberBindingCoalesceAssignment(model, memberBinding, assignment.Right, receiverSlot);
                else
                    ConvertConditionalMemberBindingComplexAssignment(model, memberBinding, assignment.Right, assignment.OperatorToken, receiverSlot);
                break;
            case ElementBindingExpressionSyntax elementBinding:
                ITypeSymbol receiverType = model.GetTypeInfo(chain[^1].Expression).Type
                    ?? model.Compilation.GetSpecialType(SpecialType.System_Object);
                if (assignment.Kind() == SyntaxKind.SimpleAssignmentExpression)
                    ConvertConditionalElementBindingAssignment(model, elementBinding, assignment.Right, receiverSlot, receiverType);
                else if (assignment.Kind() == SyntaxKind.CoalesceAssignmentExpression)
                    ConvertConditionalElementBindingCoalesceAssignment(model, elementBinding, assignment.Right, receiverSlot, receiverType);
                else
                    ConvertConditionalElementBindingComplexAssignment(model, elementBinding, assignment.Right, assignment.OperatorToken, receiverSlot, receiverType);
                break;
        }

        RemoveAnonymousVariable(receiverSlot);
        Jump(OpCode.JMP_L, endTarget);

        nullSkipTarget.Instruction = Nop(); // the value is null
        endTarget.Instruction = Nop();
    }

    // Conditional access nodes can expose either ?.Member or ?[index] shapes. This helper keeps the
    // main lowering loop agnostic about which one we are dealing with.
    private void ConvertConditionalBindingExpression(SemanticModel model, ExpressionSyntax expression)
    {
        switch (expression)
        {
            case MemberBindingExpressionSyntax memberBinding:
                ConvertMemberBindingExpression(model, memberBinding);
                break;
            case ElementBindingExpressionSyntax elementBinding:
                ConvertElementBindingExpression(model, elementBinding);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression, $"Unsupported conditional binding expression '{expression.GetType().Name}'.");
        }
    }

    private byte StoreConditionalAssignmentValue(SemanticModel model, ExpressionSyntax value)
    {
        byte valueSlot = AddAnonymousVariable();
        ConvertExpression(model, value);
        AccessSlot(OpCode.STLOC, valueSlot);
        return valueSlot;
    }

    private void ConvertConditionalMemberBindingAssignment(SemanticModel model, MemberBindingExpressionSyntax memberBinding, ExpressionSyntax value, byte receiverSlot)
    {
        byte valueSlot = StoreConditionalAssignmentValue(model, value);
        StoreConditionalMemberBindingValue(model, memberBinding, valueSlot, receiverSlot);
        AccessSlot(OpCode.LDLOC, valueSlot);
        RemoveAnonymousVariable(valueSlot);
    }

    private void StoreConditionalMemberBindingValue(SemanticModel model, MemberBindingExpressionSyntax memberBinding, byte valueSlot, byte receiverSlot)
    {
        ISymbol? symbol = model.GetSymbolInfo(memberBinding).Symbol;
        if (symbol is null)
            throw CompilationException.UnsupportedSyntax(memberBinding, "Unable to resolve symbol for conditional member binding.");

        switch (symbol)
        {
            case IPropertySymbol property when property.SetMethod is not null:
                AccessSlot(OpCode.LDLOC, valueSlot);
                if (NeedInstanceConstructor(property.SetMethod))
                    AccessSlot(OpCode.LDLOC, receiverSlot);
                CallMethodWithConvention(model, property.SetMethod, CallingConvention.Cdecl, receiverType: TryGetConditionalAccessReceiverType(model, memberBinding));
                break;
            case IFieldSymbol field:
                if (field.IsStatic)
                {
                    AccessSlot(OpCode.LDLOC, valueSlot);
                    StoreStaticField(field, model.Compilation);
                }
                else
                {
                    int fieldIndex = GetInstanceFieldIndex(field);
                    AccessSlot(OpCode.LDLOC, valueSlot);
                    AccessSlot(OpCode.LDLOC, receiverSlot);
                    Push(fieldIndex);
                    AddInstruction(OpCode.ROT);
                    AddInstruction(OpCode.SETITEM);
                }
                break;
            default:
                throw CompilationException.UnsupportedSyntax(memberBinding, $"Unsupported null-conditional member assignment for symbol type '{symbol.GetType().Name}'.");
        }
    }

    private void LoadConditionalMemberBindingValue(SemanticModel model, MemberBindingExpressionSyntax memberBinding, byte receiverSlot)
    {
        ISymbol? symbol = model.GetSymbolInfo(memberBinding).Symbol;
        if (symbol is null)
            throw CompilationException.UnsupportedSyntax(memberBinding, "Unable to resolve symbol for conditional member binding.");

        switch (symbol)
        {
            case IPropertySymbol property when property.GetMethod is not null:
                if (NeedInstanceConstructor(property.GetMethod)) AccessSlot(OpCode.LDLOC, receiverSlot);
                CallMethodWithConvention(model, property.GetMethod, receiverType: TryGetConditionalAccessReceiverType(model, memberBinding));
                break;
            case IFieldSymbol field:
                if (field.IsStatic)
                {
                    LoadStaticField(field, model.Compilation);
                }
                else
                {
                    int fieldIndex = Array.IndexOf(field.ContainingType.GetFields(), field);
                    AccessSlot(OpCode.LDLOC, receiverSlot);
                    Push(fieldIndex);
                    AddInstruction(OpCode.PICKITEM);
                }
                break;
            default:
                throw CompilationException.UnsupportedSyntax(memberBinding, $"Unsupported null-conditional member assignment for symbol type '{symbol.GetType().Name}'.");
        }
    }

    private void ConvertConditionalMemberBindingCoalesceAssignment(SemanticModel model, MemberBindingExpressionSyntax memberBinding, ExpressionSyntax right, byte receiverSlot)
    {
        JumpTarget endTarget = new();

        LoadConditionalMemberBindingValue(model, memberBinding, receiverSlot);
        Dup();
        IsNull();
        JumpIfFalseLong(endTarget);

        Drop();
        byte valueSlot = StoreConditionalAssignmentValue(model, right);
        StoreConditionalMemberBindingValue(model, memberBinding, valueSlot, receiverSlot);
        AccessSlot(OpCode.LDLOC, valueSlot);
        RemoveAnonymousVariable(valueSlot);

        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertConditionalMemberBindingComplexAssignment(SemanticModel model, MemberBindingExpressionSyntax memberBinding, ExpressionSyntax right, SyntaxToken operatorToken, byte receiverSlot)
    {
        ISymbol? symbol = model.GetSymbolInfo(memberBinding).Symbol;
        if (symbol is null)
            throw CompilationException.UnsupportedSyntax(memberBinding, "Unable to resolve symbol for conditional member binding.");

        ITypeSymbol type = model.GetTypeInfo(memberBinding).Type
            ?? model.GetTypeInfo(right).Type
            ?? model.Compilation.GetSpecialType(SpecialType.System_Object);

        switch (symbol)
        {
            case IPropertySymbol property when property.GetMethod is not null && property.SetMethod is not null:
                ITypeSymbol? bindingReceiverType = TryGetConditionalAccessReceiverType(model, memberBinding);
                if (NeedInstanceConstructor(property.GetMethod)) AccessSlot(OpCode.LDLOC, receiverSlot);
                CallMethodWithConvention(model, property.GetMethod, receiverType: bindingReceiverType);
                EmitComplexAssignmentOperator(model, type, operatorToken, right);
                AddInstruction(OpCode.DUP);
                if (NeedInstanceConstructor(property.SetMethod)) AccessSlot(OpCode.LDLOC, receiverSlot);
                CallMethodWithConvention(model, property.SetMethod, CallingConvention.Cdecl, receiverType: bindingReceiverType);
                break;
            case IFieldSymbol field:
                if (field.IsStatic)
                {
                    LoadStaticField(field, model.Compilation);
                    EmitComplexAssignmentOperator(model, type, operatorToken, right);
                    AddInstruction(OpCode.DUP);
                    StoreStaticField(field, model.Compilation);
                }
                else
                {
                    int fieldIndex = Array.IndexOf(field.ContainingType.GetFields(), field);
                    AccessSlot(OpCode.LDLOC, receiverSlot);
                    Push(fieldIndex);
                    AddInstruction(OpCode.PICKITEM);
                    EmitComplexAssignmentOperator(model, type, operatorToken, right);
                    byte fieldValueSlot = AddAnonymousVariable();
                    AccessSlot(OpCode.STLOC, fieldValueSlot);
                    AccessSlot(OpCode.LDLOC, receiverSlot);
                    Push(fieldIndex);
                    AccessSlot(OpCode.LDLOC, fieldValueSlot);
                    AddInstruction(OpCode.SETITEM);
                    AccessSlot(OpCode.LDLOC, fieldValueSlot);
                    RemoveAnonymousVariable(fieldValueSlot);
                }
                break;
            default:
                throw CompilationException.UnsupportedSyntax(memberBinding, $"Unsupported null-conditional member compound assignment for symbol type '{symbol.GetType().Name}'.");
        }
    }

    private void ConvertConditionalElementBindingAssignment(SemanticModel model, ElementBindingExpressionSyntax elementBinding, ExpressionSyntax value, byte receiverSlot, ITypeSymbol receiverType)
    {
        byte[] indexSlots = StoreConditionalElementIndices(model, elementBinding, receiverType);
        byte valueSlot = StoreConditionalAssignmentValue(model, value);
        StoreConditionalElementBindingValue(model, elementBinding, valueSlot, receiverSlot, receiverType, indexSlots);
        AccessSlot(OpCode.LDLOC, valueSlot);
        RemoveAnonymousVariable(valueSlot);
        RemoveAnonymousVariables(indexSlots);
    }

    private void ConvertConditionalElementBindingComplexAssignment(SemanticModel model, ElementBindingExpressionSyntax elementBinding, ExpressionSyntax right, SyntaxToken operatorToken, byte receiverSlot, ITypeSymbol receiverType)
    {
        byte[] indexSlots = StoreConditionalElementIndices(model, elementBinding, receiverType);
        LoadConditionalElementBindingValue(model, elementBinding, receiverSlot, receiverType, indexSlots);
        ITypeSymbol type = model.GetTypeInfo(elementBinding).Type
            ?? model.GetTypeInfo(right).Type
            ?? model.Compilation.GetSpecialType(SpecialType.System_Object);
        EmitComplexAssignmentOperator(model, type, operatorToken, right);
        byte valueSlot = AddAnonymousVariable();
        AccessSlot(OpCode.STLOC, valueSlot);
        StoreConditionalElementBindingValue(model, elementBinding, valueSlot, receiverSlot, receiverType, indexSlots);
        AccessSlot(OpCode.LDLOC, valueSlot);
        RemoveAnonymousVariable(valueSlot);
        RemoveAnonymousVariables(indexSlots);
    }

    private void ConvertConditionalElementBindingCoalesceAssignment(SemanticModel model, ElementBindingExpressionSyntax elementBinding, ExpressionSyntax right, byte receiverSlot, ITypeSymbol receiverType)
    {
        byte[] indexSlots = StoreConditionalElementIndices(model, elementBinding, receiverType);
        JumpTarget endTarget = new();

        LoadConditionalElementBindingValue(model, elementBinding, receiverSlot, receiverType, indexSlots);
        Dup();
        IsNull();
        JumpIfFalseLong(endTarget);

        Drop();
        byte valueSlot = StoreConditionalAssignmentValue(model, right);
        StoreConditionalElementBindingValue(model, elementBinding, valueSlot, receiverSlot, receiverType, indexSlots);
        AccessSlot(OpCode.LDLOC, valueSlot);
        RemoveAnonymousVariable(valueSlot);

        endTarget.Instruction = AddInstruction(OpCode.NOP);
        RemoveAnonymousVariables(indexSlots);
    }

    private byte[] StoreConditionalElementIndices(SemanticModel model, ElementBindingExpressionSyntax elementBinding, ITypeSymbol receiverType)
    {
        if (model.GetSymbolInfo(elementBinding).Symbol is IPropertySymbol)
        {
            if (elementBinding.ArgumentList.Arguments.Count != 1)
                throw new CompilationException(elementBinding.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported indexer rank: {elementBinding.ArgumentList.Arguments}");
        }
        else
        {
            IArrayTypeSymbol arrayType = GetConditionalElementArrayType(elementBinding, receiverType);
            if (arrayType.Rank > 1)
            {
                EnsureMultiDimensionalArguments(elementBinding.ArgumentList.Arguments, arrayType.Rank, elementBinding.ArgumentList);
            }
            else if (elementBinding.ArgumentList.Arguments.Count != 1)
            {
                throw new CompilationException(elementBinding.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {elementBinding.ArgumentList.Arguments}");
            }
        }

        byte[] indexSlots = new byte[elementBinding.ArgumentList.Arguments.Count];
        for (int i = 0; i < elementBinding.ArgumentList.Arguments.Count; i++)
        {
            ArgumentSyntax argument = elementBinding.ArgumentList.Arguments[i];
            if (argument.Expression is RangeExpressionSyntax)
                throw new CompilationException(argument.Expression, DiagnosticId.ArrayRange, "Range expressions cannot be used as assignment targets.");
            byte indexSlot = AddAnonymousVariable();
            ConvertExpression(model, argument.Expression);
            AccessSlot(OpCode.STLOC, indexSlot);
            indexSlots[i] = indexSlot;
        }
        return indexSlots;
    }

    private IArrayTypeSymbol GetConditionalElementArrayType(ElementBindingExpressionSyntax elementBinding, ITypeSymbol receiverType)
    {
        if (receiverType is IArrayTypeSymbol arrayType)
            return arrayType;

        throw CompilationException.UnsupportedSyntax(elementBinding, $"Unsupported null-conditional element assignment receiver type '{receiverType}'. Only arrays and indexers are supported.");
    }

    private void LoadConditionalElementBindingValue(SemanticModel model, ElementBindingExpressionSyntax elementBinding, byte receiverSlot, ITypeSymbol receiverType, IReadOnlyList<byte> indexSlots)
    {
        if (model.GetSymbolInfo(elementBinding).Symbol is IPropertySymbol property)
        {
            if (property.GetMethod is null)
                throw CompilationException.UnsupportedSyntax(elementBinding, $"Element access through indexer '{property.Name}' is not supported because the indexer does not expose a getter.");
            if (NeedInstanceConstructor(property.GetMethod))
                AccessSlot(OpCode.LDLOC, receiverSlot);
            AccessSlot(OpCode.LDLOC, indexSlots[0]);
            CallMethodWithConvention(model, property.GetMethod, CallingConvention.StdCall, receiverType: receiverType);
            return;
        }

        IArrayTypeSymbol arrayType = GetConditionalElementArrayType(elementBinding, receiverType);
        AccessSlot(OpCode.LDLOC, receiverSlot);
        for (int i = 0; i < arrayType.Rank - 1; i++)
        {
            AccessSlot(OpCode.LDLOC, indexSlots[i]);
            AddInstruction(OpCode.PICKITEM);
        }
        AccessSlot(OpCode.LDLOC, indexSlots[arrayType.Rank - 1]);
        AddInstruction(OpCode.PICKITEM);
    }

    private void StoreConditionalElementBindingValue(SemanticModel model, ElementBindingExpressionSyntax elementBinding, byte valueSlot, byte receiverSlot, ITypeSymbol receiverType, IReadOnlyList<byte> indexSlots)
    {
        if (model.GetSymbolInfo(elementBinding).Symbol is IPropertySymbol property)
        {
            if (property.SetMethod is null)
                throw CompilationException.UnsupportedSyntax(elementBinding, $"Element assignment through indexer '{property.Name}' is not supported because the indexer does not expose a setter.");
            AccessSlot(OpCode.LDLOC, valueSlot);
            AccessSlot(OpCode.LDLOC, indexSlots[0]);
            if (NeedInstanceConstructor(property.SetMethod))
                AccessSlot(OpCode.LDLOC, receiverSlot);
            CallMethodWithConvention(model, property.SetMethod, CallingConvention.Cdecl, receiverType: receiverType);
            return;
        }

        IArrayTypeSymbol arrayType = GetConditionalElementArrayType(elementBinding, receiverType);
        AccessSlot(OpCode.LDLOC, receiverSlot);
        for (int i = 0; i < arrayType.Rank - 1; i++)
        {
            AccessSlot(OpCode.LDLOC, indexSlots[i]);
            AddInstruction(OpCode.PICKITEM);
        }
        AccessSlot(OpCode.LDLOC, indexSlots[arrayType.Rank - 1]);
        AccessSlot(OpCode.LDLOC, valueSlot);
        AddInstruction(OpCode.SETITEM);
    }

    private void RemoveAnonymousVariables(IEnumerable<byte> slots)
    {
        foreach (byte slot in slots)
            RemoveAnonymousVariable(slot);
    }
}
