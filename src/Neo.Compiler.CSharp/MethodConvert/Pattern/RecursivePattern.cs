// Copyright (C) 2015-2026 The Neo Project.
//
// RecursivePattern.cs file belongs to the neo project and is free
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
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private void ConvertRecursivePattern(SemanticModel model, RecursivePatternSyntax pattern, byte localIndex)
    {
        if (pattern.PositionalPatternClause is not null)
        {
            throw CompilationException.UnsupportedSyntax(pattern, "Positional recursive patterns are not supported. Use property pattern syntax like 'Type { Property: value }' or '{ Property: value }'.");
        }

        if (pattern.PropertyPatternClause is not { } propertyClause)
        {
            throw CompilationException.UnsupportedSyntax(pattern, "Recursive patterns must include a property pattern clause. Use syntax like 'Type { Property: value }' or '{ Property: value }'.");
        }

        if (pattern.Designation is not (null or DiscardDesignationSyntax or SingleVariableDesignationSyntax))
        {
            throw CompilationException.UnsupportedSyntax(pattern, $"Recursive pattern designation type '{pattern.Designation.GetType().Name}' is not supported. Only single variable and discard designations are allowed.");
        }

        IRecursivePatternOperation? patternOperation = model.GetOperation(pattern) as IRecursivePatternOperation;
        ITypeSymbol? inputType = patternOperation?.InputType;
        ITypeSymbol? matchedType = patternOperation?.MatchedType;
        if (matchedType is null && pattern.Type is not null)
            matchedType = model.GetTypeInfo(pattern.Type).Type;

        if (propertyClause.Subpatterns.Count == 0)
        {
            if (pattern.Type is not null)
            {
                ITypeSymbol targetType = model.GetTypeInfo(pattern.Type).Type!;
                EmitPatternTypeCheck(model, pattern, targetType, localIndex);
            }
            else if (CanPatternTypeBeNull(inputType))
            {
                // `{ }` matches any non-null value.
                AccessSlot(OpCode.LDLOC, localIndex);
                AddInstruction(OpCode.ISNULL);
                AddInstruction(OpCode.NOT);
            }
            else
            {
                Push(true);
            }

            if (pattern.Designation is SingleVariableDesignationSyntax emptyVariable)
            {
                ILocalSymbol local = (ILocalSymbol)model.GetDeclaredSymbol(emptyVariable)!;
                AddLocalVariable(local);
                AddInstruction(OpCode.DUP);
                JumpTarget skipAssignment = new();
                Jump(GetNonNullableValueType(local.Type).IsStructArray() ? OpCode.JMPIFNOT_L : OpCode.JMPIFNOT, skipAssignment);
                AccessSlot(OpCode.LDLOC, localIndex);
                CopyStructPatternValue(local.Type);
                StLocSlot(local);
                skipAssignment.Instruction = AddInstruction(OpCode.NOP);
            }
            return;
        }

        JumpTarget noMatch = new();
        JumpTarget endPattern = new();
        bool hasNoMatchBranch = false;

        void JumpToNoMatch(OpCode jumpOp)
        {
            Jump(jumpOp, noMatch);
            hasNoMatchBranch = true;
        }

        if (pattern.Type is not null)
        {
            ITypeSymbol targetType = model.GetTypeInfo(pattern.Type).Type!;
            if (inputType is not null && IsStaticallyGuaranteedPatternType(inputType, targetType))
            {
                if (CanPatternTypeBeNull(inputType))
                {
                    AccessSlot(OpCode.LDLOC, localIndex);
                    AddInstruction(OpCode.ISNULL);
                    JumpToNoMatch(OpCode.JMPIF_L);
                }
            }
            else
            {
                AccessSlot(OpCode.LDLOC, localIndex);
                IsType(targetType.GetPatternType());
                JumpToNoMatch(OpCode.JMPIFNOT_L);
            }
        }
        else if (CanPatternTypeBeNull(inputType))
        {
            // A typeless property pattern such as `obj is { Prop: value }` must first
            // null-check the scrutinee: in C# a null value never matches, and dereferencing
            // a member on null would fault the VM.
            AccessSlot(OpCode.LDLOC, localIndex);
            AddInstruction(OpCode.ISNULL);
            JumpToNoMatch(OpCode.JMPIF_L);
        }

        ITypeSymbol? rootReceiverType = matchedType is not null
            ? GetNonNullableValueType(matchedType)
            : (inputType is not null ? GetNonNullableValueType(inputType) : null);

        bool hasVariableDesignation = pattern.Designation is SingleVariableDesignationSyntax;

        for (int subIndex = 0; subIndex < propertyClause.Subpatterns.Count; subIndex++)
        {
            SubpatternSyntax subpattern = propertyClause.Subpatterns[subIndex];
            bool isLast = subIndex == propertyClause.Subpatterns.Count - 1;
            ExpressionSyntax? memberExpression = subpattern.ExpressionColon?.Expression ?? subpattern.NameColon?.Name;
            if (memberExpression is null)
            {
                throw CompilationException.UnsupportedSyntax(subpattern, "Recursive property patterns must specify a property or field name. Use syntax like '{ PropertyName: pattern }' or '{ Inner.PropertyName: pattern }'.");
            }

            List<ExpressionSyntax> memberChain = FlattenSubpatternMemberChain(subpattern, memberExpression);
            ITypeSymbol? currentReceiverType = rootReceiverType;

            AccessSlot(OpCode.LDLOC, localIndex);
            for (int i = 0; i < memberChain.Count; i++)
            {
                ITypeSymbol memberType = EmitRecursiveSubpatternMemberAccess(model, subpattern, memberChain[i], currentReceiverType);
                if (i < memberChain.Count - 1)
                {
                    if (CanPatternTypeBeNull(memberType))
                    {
                        JumpTarget notNull = new();
                        AddInstruction(OpCode.DUP);
                        AddInstruction(OpCode.ISNULL);
                        Jump(OpCode.JMPIFNOT_L, notNull);
                        AddInstruction(OpCode.DROP);
                        JumpToNoMatch(OpCode.JMP_L);
                        notNull.Instruction = AddInstruction(OpCode.NOP);
                    }

                    currentReceiverType = GetNonNullableValueType(memberType);
                }
            }

            if (subpattern.Pattern is DiscardPatternSyntax)
            {
                AddInstruction(OpCode.DROP);
                continue;
            }

            if (subpattern.Pattern is ConstantPatternSyntax constantPattern)
            {
                ConvertExpression(model, constantPattern.Expression);
                AddInstruction(OpCode.EQUAL);
            }
            else
            {
                byte memberSlot = AddAnonymousVariable();
                AccessSlot(OpCode.STLOC, memberSlot);
                ConvertPattern(model, subpattern.Pattern, memberSlot);
                RemoveAnonymousVariable(memberSlot);
            }

            if (isLast && !hasVariableDesignation)
            {
                if (hasNoMatchBranch)
                {
                    Jump(OpCode.JMP_L, endPattern);
                    noMatch.Instruction = AddInstruction(OpCode.NOP);
                    Push(false);
                    endPattern.Instruction = AddInstruction(OpCode.NOP);
                }
                return;
            }

            JumpToNoMatch(OpCode.JMPIFNOT_L);
        }

        if (pattern.Designation is SingleVariableDesignationSyntax variable)
        {
            ILocalSymbol local = (ILocalSymbol)model.GetDeclaredSymbol(variable)!;
            AddLocalVariable(local);
            AccessSlot(OpCode.LDLOC, localIndex);
            CopyStructPatternValue(local.Type);
            StLocSlot(local);
        }

        Push(true);
        if (hasNoMatchBranch)
        {
            Jump(OpCode.JMP_L, endPattern);
            noMatch.Instruction = AddInstruction(OpCode.NOP);
            Push(false);
            endPattern.Instruction = AddInstruction(OpCode.NOP);
        }
    }

    private static List<ExpressionSyntax> FlattenSubpatternMemberChain(SubpatternSyntax subpattern, ExpressionSyntax memberExpression)
    {
        List<ExpressionSyntax> chain = [];
        ExpressionSyntax current = memberExpression;
        while (true)
        {
            switch (current)
            {
                case MemberAccessExpressionSyntax memberAccess when memberAccess.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                    chain.Add(memberAccess);
                    current = memberAccess.Expression;
                    break;
                case SimpleNameSyntax simpleName:
                    chain.Add(simpleName);
                    chain.Reverse();
                    return chain;
                default:
                    throw CompilationException.UnsupportedSyntax(subpattern, $"Unsupported member expression '{memberExpression}' in recursive property pattern.");
            }
        }
    }

    private ITypeSymbol EmitRecursiveSubpatternMemberAccess(
        SemanticModel model,
        SubpatternSyntax subpattern,
        ExpressionSyntax segment,
        ITypeSymbol? receiverType)
    {
        ISymbol? memberSymbol = model.GetSymbolInfo(segment).Symbol;
        if (memberSymbol is null && segment is MemberAccessExpressionSyntax memberAccess)
            memberSymbol = model.GetSymbolInfo(memberAccess.Name).Symbol;

        switch (memberSymbol)
        {
            case IPropertySymbol property:
                if (property.IsStatic || property.IsIndexer)
                {
                    throw CompilationException.UnsupportedSyntax(subpattern, $"Property '{property.Name}' cannot be used in a recursive property pattern.");
                }

                if (property.GetMethod is null)
                {
                    throw CompilationException.UnsupportedSyntax(subpattern, $"Property '{property.Name}' must have a getter to be used in a recursive pattern.");
                }

                if (property.ContainingType.SpecialType == SpecialType.System_Array &&
                    property.Name == nameof(System.Array.Length) &&
                    receiverType is IArrayTypeSymbol { Rank: > 1 } arrayType)
                {
                    EmitMultiDimensionalArrayLength(this, arrayType.Rank);
                }
                else
                {
                    if (!property.GetMethod.IsStatic && !property.GetMethod.IsVirtualMethod() && !NeedInstanceConstructor(property.GetMethod))
                        AddInstruction(OpCode.DROP);
                    CallMethodWithConvention(model, property.GetMethod, receiverType: receiverType);
                }

                return property.Type;

            case IFieldSymbol field:
                if (field.IsStatic || field.IsConst)
                {
                    throw CompilationException.UnsupportedSyntax(subpattern, $"Field '{field.Name}' cannot be used in a recursive property pattern.");
                }

                int fieldIndex = GetFieldIndex(receiverType, field);
                Push(fieldIndex);
                AddInstruction(OpCode.PICKITEM);
                return field.Type;

            default:
                throw CompilationException.UnsupportedSyntax(subpattern, $"Recursive pattern can only match instance properties and fields, not '{memberSymbol?.GetType().Name ?? "null"}'. Ensure '{segment}' is a readable property or field.");
        }
    }
}
