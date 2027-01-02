// Copyright (C) 2015-2026 The Neo Project.
//
// AssignmentExpression.CoalesceAssignment.cs file belongs to the neo project and is free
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
using System.Runtime.InteropServices;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    /// <summary>
    /// Converts the code for null-coalescing assignment expression into OpCodes.
    /// The null-coalescing assignment operator ??= assigns the value of its right-hand operand to its left-hand operand only if the left-hand operand evaluates to null.
    /// The ??= operator doesn't evaluate its right-hand operand if the left-hand operand evaluates to non-null.
    /// Null-coalescing assignment expressions are a new feature introduced in C# 8.0(Released September, 2019).
    /// </summary>
    /// <param name="model">The semantic model providing context and information about coalesce assignment expression.</param>
    /// <param name="expression">The syntax representation of the coalesce assignment expression statement being converted.</param>
    /// <exception cref="CompilationException">Thrown when the syntax is not supported.</exception>
    /// <example>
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
    /// Runtime.Log("Nullable cat: " + nullableCat.Name);
    /// </code>
    /// <c>nullableCat ??= nonNullableCat;</c> this line is evaluated as
    /// <c>nullableCat = nullableCat ?? nonNullableCat;</c> is evaluated as <c>if (nullableCat == null) nullableCat = nonNullableCat;</c>
    /// </example>
    /// <seealso href="https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/null-coalescing-operator">?? and ??= operators - the null-coalescing operators</seealso>
    /// <param name="leaveResultOnStack">
    /// When <see langword="true"/> (the default, and the only value used in expression context) the
    /// resulting value is left on the stack. When <see langword="false"/> (statement context) the
    /// result is not produced, avoiding result-preserving stack operations and a dead <c>DROP</c>.
    /// </param>
    private void ConvertCoalesceAssignmentExpression(SemanticModel model, AssignmentExpressionSyntax expression, bool leaveResultOnStack = true)
    {
        switch (expression.Left)
        {
            case ElementAccessExpressionSyntax left:
                ConvertElementAccessCoalesceAssignment(model, left, expression.Right, leaveResultOnStack);
                break;
            case IdentifierNameSyntax left:
                ConvertIdentifierNameCoalesceAssignment(model, left, expression.Right, leaveResultOnStack);
                break;
            case MemberAccessExpressionSyntax left:
                ConvertMemberAccessCoalesceAssignment(model, left, expression.Right, leaveResultOnStack);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(expression, $"Coalesce assignment (??=) can only be used with element access, identifiers, or member access expressions. Found: {expression.Left.GetType().Name}");
        }
    }

    private void ConvertElementAccessCoalesceAssignment(SemanticModel model, ElementAccessExpressionSyntax left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        JumpTarget assignmentTarget = new();
        JumpTarget endTarget = new();
        if (model.GetSymbolInfo(left).Symbol is IPropertySymbol property)
        {
            if (left.ArgumentList.Arguments.Count != 1)
                throw new CompilationException(left.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {left.ArgumentList.Arguments}");
            if (!NeedInstanceConstructor(property.GetMethod!))
            {
                EmitIgnoredReceiverIfNeeded(model, property, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.DUP);
                CallMethodWithConvention(model, property.GetMethod!, CallingConvention.StdCall, left.Expression);
                if (leaveResultOnStack) Dup();
                AddInstruction(OpCode.ISNULL);
                Jump(OpCode.JMPIF_L, assignmentTarget);
                AddInstruction(leaveResultOnStack ? OpCode.NIP : OpCode.DROP);
                Jump(OpCode.JMP_L, endTarget);
                assignmentTarget.Instruction = leaveResultOnStack ? Drop() : Nop();
                ConvertExpression(model, right);
                if (leaveResultOnStack)
                {
                    AddInstruction(OpCode.DUP);
                    AddInstruction(OpCode.REVERSE3);
                }
                else
                {
                    AddInstruction(OpCode.SWAP);
                }
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
            }
            else
            {
                ConvertExpression(model, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                CallMethodWithConvention(model, property.GetMethod!, CallingConvention.StdCall, left.Expression);
                if (leaveResultOnStack) Dup();
                AddInstruction(OpCode.ISNULL);
                Jump(OpCode.JMPIF_L, assignmentTarget);
                if (leaveResultOnStack)
                {
                    AddInstruction(OpCode.NIP);
                    AddInstruction(OpCode.NIP);
                }
                else
                {
                    AddInstruction(OpCode.DROP);
                    AddInstruction(OpCode.DROP);
                }
                Jump(OpCode.JMP_L, endTarget);
                assignmentTarget.Instruction = leaveResultOnStack ? Drop() : Nop(); ;
                ConvertExpression(model, right);
                if (leaveResultOnStack)
                {
                    AddInstruction(OpCode.DUP);
                    AddInstruction(OpCode.REVERSE4);
                }
                else
                {
                    AddInstruction(OpCode.REVERSE3);
                }
                CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
            }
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
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.PICKITEM);
                AddInstruction(OpCode.ISNULL);
                Jump(OpCode.JMPIF_L, assignmentTarget);
                _ = leaveResultOnStack ? PickItem() : Drop(2);
                Jump(OpCode.JMP_L, endTarget);
                assignmentTarget.Instruction = AddInstruction(OpCode.NOP);
                ConvertExpression(model, right);
                if (leaveResultOnStack)
                {
                    AddInstruction(OpCode.DUP);
                    AddInstruction(OpCode.REVERSE4);
                    AddInstruction(OpCode.REVERSE3);
                }
                AddInstruction(OpCode.SETITEM);
            }
            else
            {
                if (left.ArgumentList.Arguments.Count != 1)
                    throw new CompilationException(left.ArgumentList, DiagnosticId.MultidimensionalArray, $"Unsupported array rank: {left.ArgumentList.Arguments}");
                ConvertExpression(model, left.Expression);
                ConvertExpression(model, left.ArgumentList.Arguments[0].Expression);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.OVER);
                AddInstruction(OpCode.PICKITEM);
                AddInstruction(OpCode.ISNULL);
                Jump(OpCode.JMPIF_L, assignmentTarget);
                _ = leaveResultOnStack ? PickItem() : Drop(2);
                Jump(OpCode.JMP_L, endTarget);
                assignmentTarget.Instruction = AddInstruction(OpCode.NOP);
                ConvertExpression(model, right);
                if (leaveResultOnStack)
                {
                    AddInstruction(OpCode.DUP);
                    AddInstruction(OpCode.REVERSE4);
                    AddInstruction(OpCode.REVERSE3);
                }
                AddInstruction(OpCode.SETITEM);
            }
        }
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertIdentifierNameCoalesceAssignment(SemanticModel model, IdentifierNameSyntax left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        ISymbol symbol = model.GetSymbolInfo(left).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldIdentifierNameCoalesceAssignment(model, field, right, leaveResultOnStack);
                break;
            case ILocalSymbol local:
                ConvertLocalIdentifierNameCoalesceAssignment(model, local, right, leaveResultOnStack);
                break;
            case IParameterSymbol parameter:
                ConvertParameterIdentifierNameCoalesceAssignment(model, parameter, right, leaveResultOnStack);
                break;
            case IPropertySymbol property:
                ConvertPropertyIdentifierNameCoalesceAssignment(model, property, right, leaveResultOnStack);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(left, $"Coalesce assignment (??=) cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertMemberAccessCoalesceAssignment(SemanticModel model, MemberAccessExpressionSyntax left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        ISymbol symbol = model.GetSymbolInfo(left).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                ConvertFieldMemberAccessCoalesceAssignment(model, left, right, field, leaveResultOnStack);
                break;
            case IPropertySymbol property:
                ConvertPropertyMemberAccessCoalesceAssignment(model, left, right, property, leaveResultOnStack);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(left, $"Coalesce assignment (??=) cannot be applied to symbol type '{symbol.GetType().Name}'. Only fields, locals, parameters, and properties are supported.");
        }
    }

    private void ConvertFieldIdentifierNameCoalesceAssignment(SemanticModel model, IFieldSymbol left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        JumpTarget assignmentTarget = new();
        JumpTarget endTarget = new();
        if (left.IsStatic)
        {
            LoadStaticField(left, model.Compilation);
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIF_L, assignmentTarget);
            if (leaveResultOnStack) LoadStaticField(left, model.Compilation);
            Jump(OpCode.JMP_L, endTarget);
            assignmentTarget.Instruction = AddInstruction(OpCode.NOP);
            ConvertExpression(model, right);
            if (leaveResultOnStack) Dup();
            StoreStaticField(left, model.Compilation);
        }
        else
        {
            int index = GetInstanceFieldIndex(left);
            AddInstruction(OpCode.LDARG0);
            Push(index);
            AddInstruction(OpCode.OVER);
            AddInstruction(OpCode.OVER);
            AddInstruction(OpCode.PICKITEM);
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIF_L, assignmentTarget);
            _ = leaveResultOnStack ? PickItem() : Drop(2);
            Jump(OpCode.JMP_L, endTarget);
            assignmentTarget.Instruction = AddInstruction(OpCode.NOP);
            ConvertExpression(model, right);
            if (leaveResultOnStack)
            {
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
            }
            AddInstruction(OpCode.SETITEM);
        }
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertLocalIdentifierNameCoalesceAssignment(SemanticModel model, ILocalSymbol left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        JumpTarget assignmentTarget = new();
        JumpTarget endTarget = new();
        LdLocSlot(left);
        IsNull();
        if (leaveResultOnStack)
        {
            JumpIfTrueLong(assignmentTarget);
            LdLocSlot(left);
            JumpAlwaysLong(endTarget);
        }
        else
        {
            JumpIfFalseLong(endTarget);
        }
        assignmentTarget.Instruction = Nop();
        ConvertExpression(model, right);
        if (leaveResultOnStack) Dup();
        StLocSlot(left);
        endTarget.Instruction = Nop();
    }

    private void ConvertParameterIdentifierNameCoalesceAssignment(SemanticModel model, IParameterSymbol left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        JumpTarget assignmentTarget = new();
        JumpTarget endTarget = new();
        LdArgSlot(left);
        AddInstruction(OpCode.ISNULL);
        if (leaveResultOnStack)
        {
            JumpIfTrueLong(assignmentTarget);
            LdArgSlot(left);
            JumpAlwaysLong(endTarget);
        }
        else
        {
            JumpIfFalseLong(endTarget);
        }
        assignmentTarget.Instruction = AddInstruction(OpCode.NOP);
        ConvertExpression(model, right);
        if (leaveResultOnStack) Dup();
        StArgSlot(left);
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertPropertyIdentifierNameCoalesceAssignment(SemanticModel model, IPropertySymbol left, ExpressionSyntax right, bool leaveResultOnStack)
    {
        bool isImplicitThis = !left.IsStatic;
        JumpTarget endTarget = new();
        if (!NeedInstanceConstructor(left.GetMethod!))
        {
            CallMethodWithConvention(model, left.GetMethod!, isImplicitThis: isImplicitThis);
            if (leaveResultOnStack) Dup();
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIFNOT_L, endTarget);
            if (leaveResultOnStack) Drop();
            ConvertExpression(model, right);
            if (leaveResultOnStack) Dup();
            CallMethodWithConvention(model, left.SetMethod!, isImplicitThis: isImplicitThis);
        }
        else
        {
            AddInstruction(OpCode.LDARG0);
            CallMethodWithConvention(model, left.GetMethod!, isImplicitThis: isImplicitThis);
            if (leaveResultOnStack) Dup();
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIFNOT_L, endTarget);
            if (leaveResultOnStack) Drop();
            AddInstruction(OpCode.LDARG0);
            ConvertExpression(model, right);
            if (leaveResultOnStack) Tuck();
            CallMethodWithConvention(model, left.SetMethod!, CallingConvention.StdCall, isImplicitThis: isImplicitThis);
        }
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertFieldMemberAccessCoalesceAssignment(SemanticModel model, MemberAccessExpressionSyntax left, ExpressionSyntax right, IFieldSymbol field, bool leaveResultOnStack)
    {
        using var scope = PreserveAnonymousVariables();
        JumpTarget assignmentTarget = new();
        JumpTarget endTarget = new();
        if (field.IsStatic)
        {
            LoadStaticField(field, model.Compilation);
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIF_L, assignmentTarget);
            if (leaveResultOnStack) LoadStaticField(field, model.Compilation);
            Jump(OpCode.JMP_L, endTarget);
            assignmentTarget.Instruction = AddInstruction(OpCode.NOP);
            ConvertExpression(model, right);
            if (leaveResultOnStack) Dup();
            StoreStaticField(field, model.Compilation);
        }
        else if (CaptureValueReceiver(model, left, right) is { } reload)
        {
            int index = GetInstanceFieldIndex(field);
            reload();
            Push(index);
            PickItem();
            if (leaveResultOnStack) Dup();
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIFNOT_L, endTarget);
            if (leaveResultOnStack) Drop();
            ConvertExpression(model, right);
            StoreFieldOnCurrentReceiver(reload, index, leaveResultOnStack);
        }
        else
        {
            int index = GetInstanceFieldIndex(field);
            ConvertExpression(model, left.Expression);
            Push(index);
            AddInstruction(OpCode.OVER);
            AddInstruction(OpCode.OVER);
            AddInstruction(OpCode.PICKITEM);
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIF_L, assignmentTarget);
            _ = leaveResultOnStack ? PickItem() : Drop(2);
            Jump(OpCode.JMP_L, endTarget);
            assignmentTarget.Instruction = AddInstruction(OpCode.NOP);
            ConvertExpression(model, right);
            if (leaveResultOnStack)
            {
                AddInstruction(OpCode.DUP);
                AddInstruction(OpCode.REVERSE4);
                AddInstruction(OpCode.REVERSE3);
            }
            AddInstruction(OpCode.SETITEM);
        }
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private void ConvertPropertyMemberAccessCoalesceAssignment(SemanticModel model, MemberAccessExpressionSyntax left, ExpressionSyntax right, IPropertySymbol property, bool leaveResultOnStack)
    {
        JumpTarget endTarget = new();
        if (!NeedInstanceConstructor(property.GetMethod!))
        {
            EmitIgnoredReceiverIfNeeded(model, property, left.Expression);
            CallMethodWithConvention(model, property.GetMethod!, CallingConvention.Cdecl, left.Expression);
            if (leaveResultOnStack) Dup();
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIFNOT_L, endTarget);
            if (leaveResultOnStack) Drop();
            ConvertExpression(model, right);
            if (leaveResultOnStack) Dup();
            CallMethodWithConvention(model, property.SetMethod!, CallingConvention.Cdecl, left.Expression);
        }
        else
        {
            JumpTarget assignmentTarget = new();
            ConvertExpression(model, left.Expression);
            AddInstruction(OpCode.DUP);
            CallMethodWithConvention(model, property.GetMethod!, CallingConvention.Cdecl, left.Expression);
            if (leaveResultOnStack) Dup();
            AddInstruction(OpCode.ISNULL);
            Jump(OpCode.JMPIF_L, assignmentTarget);
            AddInstruction(leaveResultOnStack ? OpCode.NIP : OpCode.DROP);
            Jump(OpCode.JMP_L, endTarget);
            assignmentTarget.Instruction = leaveResultOnStack ? Drop() : Nop(); ;
            ConvertExpression(model, right);
            if (leaveResultOnStack) Tuck();
            CallMethodWithConvention(model, property.SetMethod!, CallingConvention.StdCall, left.Expression);
        }
        endTarget.Instruction = AddInstruction(OpCode.NOP);
    }
}
