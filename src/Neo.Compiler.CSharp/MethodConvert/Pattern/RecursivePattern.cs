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
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Neo.VM;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private void ConvertRecursivePattern(
        SemanticModel model,
        RecursivePatternSyntax pattern,
        byte localIndex,
        SubpatternPrefixNode? prefixNode,
        List<byte>? cachedPrefixSlots)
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

        bool alreadyNonNull = prefixNode?.NullChecked == true;

        if (propertyClause.Subpatterns.Count == 0)
        {
            if (pattern.Type is not null)
            {
                ITypeSymbol targetType = model.GetTypeInfo(pattern.Type).Type!;
                EmitPatternTypeCheck(model, pattern, targetType, localIndex, alreadyNonNull);
            }
            else if (CanPatternTypeBeNull(inputType) && !alreadyNonNull)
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

            if (prefixNode is not null)
                prefixNode.NullChecked = true;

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
                if (CanPatternTypeBeNull(inputType) && !alreadyNonNull)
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
        else if (CanPatternTypeBeNull(inputType) && !alreadyNonNull)
        {
            // A typeless property pattern such as `obj is { Prop: value }` must first
            // null-check the scrutinee: in C# a null value never matches, and dereferencing
            // a member on null would fault the VM.
            AccessSlot(OpCode.LDLOC, localIndex);
            AddInstruction(OpCode.ISNULL);
            JumpToNoMatch(OpCode.JMPIF_L);
        }

        if (prefixNode is not null)
            prefixNode.NullChecked = true;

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
            int accessCount = GetSubpatternAccessCount(subpattern.Pattern, memberChain.Count);
            if (accessCount == 0)
                continue;

            SubpatternPrefixNode?[] prefixNodes = new SubpatternPrefixNode?[memberChain.Count];
            SubpatternPrefixNode? walk = prefixNode;
            SubpatternPrefixNode? cachedNode = null;
            int startIndex = 0;

            for (int i = 0; i < accessCount; i++)
            {
                ISymbol? memberSymbol = GetCanonicalSubpatternMemberSymbol(model, memberChain[i]);
                if (walk is not null && memberSymbol is not null && walk.Children.TryGetValue(memberSymbol, out SubpatternPrefixNode? nextNode))
                {
                    prefixNodes[i] = nextNode;
                    walk = nextNode;
                    if (nextNode.DefinitelyInitialized)
                    {
                        cachedNode = nextNode;
                        startIndex = i + 1;
                    }
                }
                else
                {
                    walk = null;
                }
            }

            SubpatternPrefixNode? leafNode = prefixNodes[memberChain.Count - 1];
            byte? existingLeafSlot = startIndex == memberChain.Count ? cachedNode!.Slot : null;

            bool discardLeaf = accessCount < memberChain.Count;
            if (discardLeaf && startIndex == accessCount && cachedNode is { NullChecked: true })
                continue;

            byte? directPatternSlot = null;
            if (existingLeafSlot.HasValue)
            {
                if (subpattern.Pattern is ConstantPatternSyntax)
                    AccessSlot(OpCode.LDLOC, existingLeafSlot.Value);
                else
                    directPatternSlot = existingLeafSlot.Value;
            }
            else
            {
                ITypeSymbol? currentReceiverType = rootReceiverType;
                if (cachedNode is not null)
                {
                    AccessSlot(OpCode.LDLOC, cachedNode.Slot!.Value);
                    ITypeSymbol? cachedSegmentType = GetSubpatternMemberType(model, memberChain[startIndex - 1]) ?? cachedNode.MemberType;
                    if (!cachedNode.NullChecked && (CanPatternTypeBeNull(cachedSegmentType) || CanPatternTypeBeNull(cachedNode.MemberType)))
                    {
                        EmitSubpatternIntermediateNullCheck(JumpToNoMatch);
                        cachedNode.NullChecked = true;
                    }
                    currentReceiverType = GetNonNullableValueType(cachedSegmentType!);
                }
                else
                {
                    AccessSlot(OpCode.LDLOC, localIndex);
                }

                for (int i = startIndex; i < accessCount; i++)
                {
                    bool isIntermediate = i < memberChain.Count - 1;
                    if (prefixNodes[i] is { Slot: byte lazyCacheSlot, InitializedSlot: byte lazyInitSlot, DefinitelyInitialized: false } lazyNode)
                    {
                        bool consumeLeafIntoSlot = !isIntermediate && subpattern.Pattern is not ConstantPatternSyntax;
                        JumpTarget alreadyInitialized = new();
                        JumpTarget loadDone = new();
                        AccessSlot(OpCode.LDLOC, lazyInitSlot);
                        Jump(OpCode.JMPIF_L, alreadyInitialized);
                        ITypeSymbol lazyMemberType = EmitRecursiveSubpatternMemberAccess(model, subpattern, memberChain[i], currentReceiverType);
                        if (consumeLeafIntoSlot)
                        {
                            AccessSlot(OpCode.STLOC, lazyCacheSlot);
                        }
                        else
                        {
                            AddInstruction(OpCode.DUP);
                            AccessSlot(OpCode.STLOC, lazyCacheSlot);
                        }
                        Push(true);
                        AccessSlot(OpCode.STLOC, lazyInitSlot);
                        Jump(OpCode.JMP_L, loadDone);
                        alreadyInitialized.Instruction = AddInstruction(OpCode.NOP);
                        AddInstruction(OpCode.DROP);
                        if (!consumeLeafIntoSlot)
                            AccessSlot(OpCode.LDLOC, lazyCacheSlot);
                        loadDone.Instruction = AddInstruction(OpCode.NOP);

                        lazyNode.DefinitelyInitialized = true;
                        lazyNode.MemberType = lazyMemberType;
                        if (consumeLeafIntoSlot)
                            directPatternSlot = lazyCacheSlot;

                        if (isIntermediate)
                        {
                            if (CanPatternTypeBeNull(lazyMemberType))
                                EmitSubpatternIntermediateNullCheck(JumpToNoMatch);
                            lazyNode.NullChecked = true;
                            currentReceiverType = GetNonNullableValueType(lazyMemberType);
                        }
                        continue;
                    }

                    ITypeSymbol memberType = EmitRecursiveSubpatternMemberAccess(model, subpattern, memberChain[i], currentReceiverType);
                    bool nullChecked = false;
                    if (isIntermediate)
                    {
                        if (CanPatternTypeBeNull(memberType))
                            EmitSubpatternIntermediateNullCheck(JumpToNoMatch);
                        nullChecked = true;
                    }

                    if (cachedPrefixSlots is not null && prefixNodes[i] is { Slot: null } node && node.ShouldCache())
                    {
                        byte cacheSlot = AddAnonymousVariable();
                        cachedPrefixSlots.Add(cacheSlot);
                        if (!isIntermediate && subpattern.Pattern is not ConstantPatternSyntax)
                        {
                            AccessSlot(OpCode.STLOC, cacheSlot);
                            directPatternSlot = cacheSlot;
                        }
                        else
                        {
                            AddInstruction(OpCode.DUP);
                            AccessSlot(OpCode.STLOC, cacheSlot);
                        }
                        node.Slot = cacheSlot;
                        node.DefinitelyInitialized = true;
                        node.MemberType = memberType;
                        node.NullChecked = nullChecked;
                    }

                    if (isIntermediate)
                        currentReceiverType = GetNonNullableValueType(memberType);
                }

                if (discardLeaf)
                {
                    AddInstruction(OpCode.DROP);
                    continue;
                }
            }

            if (subpattern.Pattern is ConstantPatternSyntax constantPattern)
            {
                ConvertExpression(model, constantPattern.Expression);
                AddInstruction(OpCode.EQUAL);
            }
            else if (directPatternSlot.HasValue)
            {
                ConvertPattern(model, subpattern.Pattern, directPatternSlot.Value, leafNode, cachedPrefixSlots);
            }
            else
            {
                byte memberSlot = AddAnonymousVariable();
                AccessSlot(OpCode.STLOC, memberSlot);
                ConvertPattern(model, subpattern.Pattern, memberSlot, leafNode, cachedPrefixSlots);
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

    private sealed class SubpatternPrefixNode
    {
        public Dictionary<ISymbol, SubpatternPrefixNode> Children { get; } = new(SymbolEqualityComparer.Default);
        public int UseCount;
        public bool HasDirectUse;
        public bool UsedInBranch;
        public byte? Slot;
        public byte? InitializedSlot;
        public bool DefinitelyInitialized;
        public ITypeSymbol? MemberType;
        public bool NullChecked;

        public bool ShouldCache()
        {
            if (UseCount < 2)
                return false;
            return HasDirectUse || UsedInBranch || Children.Count != 1 || Children.Values.First().UseCount < UseCount;
        }
    }

    private void EnsureLazyPrefixSlotsAllocated(SubpatternPrefixNode root, List<byte> cachedPrefixSlots)
    {
        foreach (SubpatternPrefixNode child in root.Children.Values)
            EnsureLazyPrefixSlotsAllocatedRecursive(child, cachedPrefixSlots);
    }

    private void EnsureLazyPrefixSlotsAllocatedRecursive(SubpatternPrefixNode node, List<byte> cachedPrefixSlots)
    {
        if (node.UsedInBranch && node.Slot is null && node.ShouldCache())
        {
            byte valueSlot = AddAnonymousVariable();
            byte initSlot = AddAnonymousVariable();
            cachedPrefixSlots.Add(valueSlot);
            cachedPrefixSlots.Add(initSlot);
            Push(false);
            AccessSlot(OpCode.STLOC, initSlot);
            node.Slot = valueSlot;
            node.InitializedSlot = initSlot;
        }

        foreach (SubpatternPrefixNode child in node.Children.Values)
            EnsureLazyPrefixSlotsAllocatedRecursive(child, cachedPrefixSlots);
    }

    private readonly struct PatternPrefixSnapshot
    {
        private readonly List<(SubpatternPrefixNode Node, bool DefinitelyInitialized, bool NullChecked)> _states;

        private PatternPrefixSnapshot(
            List<(SubpatternPrefixNode Node, bool DefinitelyInitialized, bool NullChecked)> states)
        {
            _states = states;
        }

        public static PatternPrefixSnapshot Capture(SubpatternPrefixNode root)
        {
            List<(SubpatternPrefixNode, bool, bool)> states = [];
            CaptureNode(root, states);
            return new PatternPrefixSnapshot(states);
        }

        private static void CaptureNode(
            SubpatternPrefixNode node,
            List<(SubpatternPrefixNode, bool, bool)> states)
        {
            states.Add((node, node.DefinitelyInitialized, node.NullChecked));
            foreach (SubpatternPrefixNode child in node.Children.Values)
                CaptureNode(child, states);
        }

        public void Restore()
        {
            foreach (var (node, definitelyInitialized, nullChecked) in _states)
            {
                node.DefinitelyInitialized = definitelyInitialized;
                node.NullChecked = nullChecked;
            }
        }
    }

    private static SubpatternPrefixNode? TryBuildPatternPrefixTrie(SemanticModel model, PatternSyntax pattern)
    {
        SubpatternPrefixNode root = new();
        PopulatePatternPrefixTrie(model, pattern, root, inConditionalBranch: false);
        return HasCacheableNode(root) ? root : null;
    }

    private static bool HasCacheableNode(SubpatternPrefixNode node)
    {
        if (node.ShouldCache())
            return true;
        foreach (SubpatternPrefixNode child in node.Children.Values)
        {
            if (HasCacheableNode(child))
                return true;
        }
        return false;
    }

    private static void PopulatePatternPrefixTrie(
        SemanticModel model,
        PatternSyntax pattern,
        SubpatternPrefixNode currentNode,
        bool inConditionalBranch)
    {
        switch (pattern)
        {
            case ParenthesizedPatternSyntax parenthesized:
                PopulatePatternPrefixTrie(model, parenthesized.Pattern, currentNode, inConditionalBranch);
                break;

            case BinaryPatternSyntax binary when binary.OperatorToken.ValueText == "and":
                PopulatePatternPrefixTrie(model, binary.Left, currentNode, inConditionalBranch);
                PopulatePatternPrefixTrie(model, binary.Right, currentNode, inConditionalBranch);
                break;

            case BinaryPatternSyntax binary when binary.OperatorToken.ValueText == "or":
                PopulatePatternPrefixTrie(model, binary.Left, currentNode, inConditionalBranch: true);
                PopulatePatternPrefixTrie(model, binary.Right, currentNode, inConditionalBranch: true);
                break;

            case UnaryPatternSyntax unary when unary.OperatorToken.ValueText == "not":
                PopulatePatternPrefixTrie(model, unary.Pattern, currentNode, inConditionalBranch: true);
                break;

            case RecursivePatternSyntax { PropertyPatternClause: { } propertyClause }:
                foreach (SubpatternSyntax subpattern in propertyClause.Subpatterns)
                {
                    ExpressionSyntax? memberExpression = subpattern.ExpressionColon?.Expression ?? subpattern.NameColon?.Name;
                    if (memberExpression is null || !TryFlattenSubpatternMemberChain(memberExpression, out List<ExpressionSyntax> chain))
                        continue;

                    SubpatternPrefixNode node = currentNode;
                    bool complete = true;
                    int accessCount = GetSubpatternAccessCount(subpattern.Pattern, chain.Count);
                    for (int i = 0; i < accessCount; i++)
                    {
                        ISymbol? memberSymbol = GetCanonicalSubpatternMemberSymbol(model, chain[i]);
                        if (memberSymbol is null)
                        {
                            complete = false;
                            break;
                        }

                        if (!node.Children.TryGetValue(memberSymbol, out SubpatternPrefixNode? child))
                        {
                            child = new SubpatternPrefixNode();
                            node.Children[memberSymbol] = child;
                        }
                        child.UseCount++;
                        if (inConditionalBranch)
                            child.UsedInBranch = true;
                        node = child;
                    }

                    if (complete)
                    {
                        node.HasDirectUse = true;
                        PopulatePatternPrefixTrie(model, subpattern.Pattern, node, inConditionalBranch);
                    }
                }
                break;
        }
    }

    private static int GetSubpatternAccessCount(PatternSyntax pattern, int memberCount)
    {
        // A discard needs the intermediate null checks but never reads the final member.
        while (pattern is ParenthesizedPatternSyntax parenthesized)
            pattern = parenthesized.Pattern;
        return pattern is DiscardPatternSyntax or VarPatternSyntax { Designation: DiscardDesignationSyntax }
            ? memberCount - 1
            : memberCount;
    }

    private static ISymbol? GetCanonicalSubpatternMemberSymbol(SemanticModel model, ExpressionSyntax segment)
    {
        ISymbol? symbol = model.GetSymbolInfo(segment).Symbol;
        if (symbol is IPropertySymbol property)
        {
            while (property.OverriddenProperty is not null)
                property = property.OverriddenProperty;
            return property;
        }
        return symbol is IFieldSymbol ? symbol : null;
    }

    private static ITypeSymbol? GetSubpatternMemberType(SemanticModel model, ExpressionSyntax segment) =>
        model.GetSymbolInfo(segment).Symbol switch
        {
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            _ => null
        };

    private void EmitSubpatternIntermediateNullCheck(System.Action<OpCode> jumpToNoMatch)
    {
        JumpTarget notNull = new();
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIFNOT_L, notNull);
        AddInstruction(OpCode.DROP);
        jumpToNoMatch(OpCode.JMP_L);
        notNull.Instruction = AddInstruction(OpCode.NOP);
    }

    private static List<ExpressionSyntax> FlattenSubpatternMemberChain(SubpatternSyntax subpattern, ExpressionSyntax memberExpression)
    {
        if (TryFlattenSubpatternMemberChain(memberExpression, out List<ExpressionSyntax> chain))
            return chain;
        throw CompilationException.UnsupportedSyntax(subpattern, $"Unsupported member expression '{memberExpression}' in recursive property pattern.");
    }

    private static bool TryFlattenSubpatternMemberChain(ExpressionSyntax memberExpression, out List<ExpressionSyntax> chain)
    {
        chain = [];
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
                    return true;
                default:
                    return false;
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
        switch (memberSymbol)
        {
            case IPropertySymbol { GetMethod: { } getter } property:
                if (property.ContainingType.SpecialType == SpecialType.System_Array &&
                    property.Name == nameof(System.Array.Length) &&
                    receiverType is IArrayTypeSymbol { Rank: > 1 } arrayType)
                {
                    EmitMultiDimensionalArrayLength(this, arrayType.Rank);
                }
                else
                {
                    if (!getter.IsStatic && !getter.IsVirtualMethod() && !NeedInstanceConstructor(getter))
                        AddInstruction(OpCode.DROP);
                    CallMethodWithConvention(model, getter, receiverType: receiverType);
                }
                return property.Type;

            case IFieldSymbol field:
                Push(GetFieldIndex(receiverType, field));
                AddInstruction(OpCode.PICKITEM);
                return field.Type;

            default:
                throw CompilationException.UnsupportedSyntax(subpattern, $"Recursive pattern can only match instance properties and fields, not '{memberSymbol?.GetType().Name ?? "null"}'.");
        }
    }
}
