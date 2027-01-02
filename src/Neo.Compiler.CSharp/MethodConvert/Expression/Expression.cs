// Copyright (C) 2015-2027 The Neo Project.
//
// Expression.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;
using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using Neo.Wallets;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private bool IsPreEvaluatedInstanceExpression(ExpressionSyntax syntax, out byte instanceSlot)
    {
        instanceSlot = 0;
        if (_preEvaluatedInstanceExpression is not null
            && ReferenceEquals(_preEvaluatedInstanceExpression, syntax)
            && _preEvaluatedInstanceSlot is byte slot)
        {
            instanceSlot = slot;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Converts an expression to NeoVM instructions.
    /// </summary>
    /// <param name="model">The semantic model of the compilation.</param>
    /// <param name="syntax">The expression syntax to convert.</param>
    /// <param name="syntaxNode">Optional parent syntax node for context.</param>
    private void ConvertExpression(SemanticModel model, ExpressionSyntax syntax, SyntaxNode? syntaxNode = null)
    {
        if (IsPreEvaluatedInstanceExpression(syntax, out byte instanceSlot))
        {
            AccessSlot(OpCode.LDLOC, instanceSlot);
            return;
        }

        // Insert a sequence point for debugging purposes
        using var sequence = InsertSequencePoint(syntax);

        if (!TryConvertConstant(model, syntax, syntaxNode))
            ConvertNonConstantExpression(model, syntax);

        ApplyUserDefinedImplicitConversion(model, syntax);
    }

    private static bool IsDeclaredByCurrentCompilation(SemanticModel model, ISymbol symbol) =>
        SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, model.Compilation.Assembly);

    private void ApplyUserDefinedImplicitConversion(SemanticModel model, ExpressionSyntax syntax)
    {
        // Parentheses defer their contextual conversion to the outer expression. Casts
        // dispatch their own conversion method in ConvertCastExpression.
        if (syntax.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
            return;

        model = model.GetModelForNode(syntax);
        var conversion = model.GetConversion(syntax);
        if (!conversion.IsImplicit)
            return;

        if (TryApplyNullToEmptySpanConversion(model, syntax))
            return;

        if (!conversion.IsUserDefined ||
            conversion.MethodSymbol is not IMethodSymbol method ||
            !IsDeclaredByCurrentCompilation(model, method))
            return;

        void EmitConversion()
        {
            var parameterType = method.Parameters[0].Type;
            var valueType = GetNonNullableValueType(parameterType);
            if (valueType.IsStructArray())
                EmitLiftedUnaryOperation(parameterType, () => CopyStructValue(valueType));
            EmitCall(_context.ConvertMethod(model, ResolveMethodTypeArguments(model, method)));
        }

        var sourceType = model.GetTypeInfo(syntax).Type;
        if (IsNullableValueType(sourceType) && !IsNullableValueType(method.Parameters[0].Type))
            EmitLiftedUnaryOperation(sourceType, EmitConversion);
        else
            EmitConversion();
    }

    private const string StringToReadOnlySpanCharNotSupportedMessage =
        "Converting 'string' to 'ReadOnlySpan<char>' is not supported because NeoVM strings are UTF-8 ByteStrings rather than UTF-16 char sequences. Use 'char[]' or 'ReadOnlySpan<byte>' instead.";

    private bool TryApplyNullToEmptySpanConversion(SemanticModel model, ExpressionSyntax syntax)
    {
        var typeInfo = model.GetTypeInfo(syntax);
        if (typeInfo.ConvertedType is null || !typeInfo.ConvertedType.IsSpanType())
            return false;

        if (typeInfo.Type?.SpecialType == SpecialType.System_String)
            throw CompilationException.UnsupportedSyntax(syntax, StringToReadOnlySpanCharNotSupportedMessage);

        if (typeInfo.Type is IArrayTypeSymbol
            || UnwrapParentheses(syntax).IsKind(SyntaxKind.NullLiteralExpression))
        {
            ITypeSymbol targetType = ResolveTypeParameters(model, typeInfo.ConvertedType);
            EmitNullToEmptySpan(targetType);
            return true;
        }

        return false;
    }

    private void EmitNullToEmptySpan(ITypeSymbol targetSpanType)
    {
        JumpTarget notNullTarget = new();
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIFNOT_L, notNullTarget);
        AddInstruction(OpCode.DROP);
        PushDefault(targetSpanType);
        notNullTarget.Instruction = AddInstruction(OpCode.NOP);
    }

    private bool TryConvertConstant(SemanticModel model, ExpressionSyntax syntax, SyntaxNode? syntaxNode)
    {
        ITypeSymbol? typeSymbol = null;
        try
        {
            // Get the correct model for the syntax node (fixes partial class issues)
            model = model.GetModelForNode(syntax);

            ThrowIfFloatingPointDefault(model, syntax);

            var constant = model.GetConstantValue(syntax);
            var value = constant.Value;
            if (value == null)
                return false;

            bool isByteStringConstant = value is string && IsByteStringConstant(model, syntax);

            typeSymbol = GetTypeSymbol(syntaxNode, model);

            // Outside field initializers (locals, assignments, returns, arguments), a constant string
            // reaches UInt160/UInt256/ECPoint through the framework's implicit operator.
            if (typeSymbol is null && value is string &&
                model.GetConversion(syntax) is { IsImplicit: true, IsUserDefined: true, MethodSymbol: { } conversion })
                typeSymbol = conversion.ContainingType;

            if (typeSymbol != null)
            {
                value = ConvertComplexConstantTypes(typeSymbol, value, syntax);
            }

            if (isByteStringConstant && value is string byteString)
                PushByteString(byteString);
            else
                Push(value);
            return true;
        }
        catch (CompilationException)
        {
            throw;
        }
        catch (Exception e) when (typeSymbol is not null && e is FormatException or ArgumentException)
        {
            throw new CompilationException(syntax, DiagnosticId.InvalidInitialValue, $"Invalid {typeSymbol.Name} literal");
        }
        catch (Exception e)
        {
            throw CompilationException.Unexpected("evaluating constant expression during conversion", e);
        }
    }

    private static bool IsByteStringConstant(SemanticModel model, ExpressionSyntax syntax)
    {
        var byteStringType = model.Compilation.GetTypeByMetadataName("Neo.SmartContract.Framework.ByteString");
        if (byteStringType is null)
            return false;

        if (SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(syntax).ConvertedType, byteStringType))
            return true;

        return syntax.Parent is CastExpressionSyntax cast
            && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(cast.Type).Type, byteStringType);
    }

    private static void ThrowIfFloatingPointDefault(SemanticModel model, ExpressionSyntax syntax)
    {
        var floatingPointDefault = syntax.DescendantNodesAndSelf()
            .OfType<ExpressionSyntax>()
            .FirstOrDefault(expression =>
            {
                if (expression is not DefaultExpressionSyntax &&
                    !expression.IsKind(SyntaxKind.DefaultLiteralExpression))
                    return false;

                var typeInfo = model.GetTypeInfo(expression);
                var type = typeInfo.Type ?? typeInfo.ConvertedType;
                bool isBuiltInFloatingPoint = type?.SpecialType is SpecialType.System_Single
                    or SpecialType.System_Double
                    or SpecialType.System_Decimal;
                return isBuiltInFloatingPoint || IsSystemHalf(type);
            });

        if (floatingPointDefault is not null)
            throw new CompilationException(floatingPointDefault, DiagnosticId.FloatingPointNumber, FloatingPointNotSupportedMessage);
    }

    private static bool IsSystemHalf(ITypeSymbol? type)
    {
        return type is INamedTypeSymbol { MetadataName: "Half", Arity: 0 } namedType
            && namedType.ContainingNamespace.Name == "System"
            && namedType.ContainingNamespace.ContainingNamespace.IsGlobalNamespace;
    }

    private void ConvertNonConstantExpression(SemanticModel model, ExpressionSyntax syntax)
    {
        switch (syntax)
        {
            case AnonymousObjectCreationExpressionSyntax expression:
                // Example: new { Name = "John", Age = 30 }
                ConvertAnonymousObjectCreationExpression(model, expression);
                break;
            case ArrayCreationExpressionSyntax expression:
                // Example: new int[] { 1, 2, 3 }
                ConvertArrayCreationExpression(model, expression);
                break;
            case AssignmentExpressionSyntax expression:
                // Example: x = 5
                ConvertAssignmentExpression(model, expression);
                break;
            case BaseObjectCreationExpressionSyntax expression:
                // Example: new MyClass()
                ConvertObjectCreationExpression(model, expression);
                break;
            case BinaryExpressionSyntax expression:
                // Example: a + b
                ConvertBinaryExpression(model, expression);
                break;
            case CastExpressionSyntax expression:
                // Example: (int)myDouble
                ConvertCastExpression(model, expression);
                break;
            case CheckedExpressionSyntax expression:
                // Example: checked(x + y)
                ConvertCheckedExpression(model, expression);
                break;
            case ConditionalAccessExpressionSyntax expression:
                // Example: person?.Name
                ConvertConditionalAccessExpression(model, expression);
                break;
            case ConditionalExpressionSyntax expression:
                // Example: isTrue ? "Yes" : "No"
                ConvertConditionalExpression(model, expression);
                break;
            case ElementAccessExpressionSyntax expression:
                // Example: myArray[0]
                ConvertElementAccessExpression(model, expression);
                break;
            case ElementBindingExpressionSyntax expression:
                // Example: obj?[0]
                ConvertElementBindingExpression(model, expression);
                break;
            case FieldExpressionSyntax expression:
                // Example: field (auto-property backing field access)
                ConvertFieldExpression(model, expression);
                break;
            case SimpleNameSyntax expression:
                // Example: myVariable, Method<int> (generic method group)
                ConvertIdentifierNameExpression(model, expression);
                break;
            case ImplicitArrayCreationExpressionSyntax expression:
                // Example: new[] { 1, 2, 3 }
                ConvertImplicitArrayCreationExpression(model, expression);
                break;
            case InitializerExpressionSyntax expression:
                // Example: { 1, 2, 3 }
                if (model.GetTypeInfo(expression).ConvertedType is not IArrayTypeSymbol)
                {
                    // An embedded nested initializer like `Inner = { X = 1 }` has no type of
                    // its own; treating it as an array initializer crashed with a
                    // NullReferenceException instead of a diagnostic.
                    throw CompilationException.UnsupportedSyntax(expression,
                        "Embedded nested object initializers ('member = { ... }') are not supported. Assign a fully-typed value instead, for example 'member = new Point { X = 1 }'.");
                }
                ConvertInitializerExpression(model, expression);
                break;
            case InterpolatedStringExpressionSyntax expression:
                // Example: $"Hello, {name}!"
                ConvertInterpolatedStringExpression(model, expression);
                break;
            case InvocationExpressionSyntax expression:
                // Example: MyMethod()
                ConvertInvocationExpression(model, expression);
                break;
            case IsPatternExpressionSyntax expression:
                // Example: obj is string s
                ConvertIsPatternExpression(model, expression);
                break;
            case MemberAccessExpressionSyntax expression:
                // Example: myObject.Property
                ConvertMemberAccessExpression(model, expression);
                break;
            case MemberBindingExpressionSyntax expression:
                // Example: ?.Property
                ConvertMemberBindingExpression(model, expression);
                break;
            case ParenthesizedExpressionSyntax expression:
                // Example: (x + y)
                ConvertExpression(model, expression.Expression);
                break;
            case PostfixUnaryExpressionSyntax expression:
                // Example: x++
                ConvertPostfixUnaryExpression(model, expression);
                break;
            case PrefixUnaryExpressionSyntax expression:
                // Example: ++x
                ConvertPrefixUnaryExpression(model, expression);
                break;
            case SwitchExpressionSyntax expression:
                // Example: x switch { 1 => "One", 2 => "Two", _ => "Other" }
                ConvertSwitchExpression(model, expression);
                break;
            case BaseExpressionSyntax:
            case ThisExpressionSyntax:
                // Example: base.Method() or this.Property
                AddInstruction(OpCode.LDARG0);
                break;
            case ThrowExpressionSyntax expression:
                // Example: throw new Exception("Error")
                Throw(model, expression.Expression);
                break;
            case TupleExpressionSyntax expression:
                // Example: (1, "Hello")
                ConvertTupleExpression(model, expression);
                break;
            case ParenthesizedLambdaExpressionSyntax expression:
                // Example: (x, y) => x + y
                ConvertParenthesizedLambdaExpression(model, expression);
                break;
            case SimpleLambdaExpressionSyntax expression:
                // Example: x => x * x
                ConvertSimpleLambdaExpression(model, expression);
                break;
            case CollectionExpressionSyntax expression:
                // Example: [1, 2, 3]
                ConvertCollectionExpression(model, expression);
                break;
            case WithExpressionSyntax expression:
                // Example: person with { Name = "John" }
                ConvertWithExpressionSyntax(model, expression);
                break;
            case LiteralExpressionSyntax expression:
                // Example: 42 or "Hello"
                ConvertLiteralExpression(model, expression);
                break;
            case DefaultExpressionSyntax expression:
                // Example: default(int?)
                ConvertDefaultExpression(model, expression);
                break;
            case TypeOfExpressionSyntax expression:
                // Example: typeof(int)
                // Note: Neo currently does not support the Type type of C#. The typeof operator here
                // will return a string identifying the class/type. This support is added
                // to ensure we can process enum parse methods.
                ConvertTypeOfExpression(model, expression);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(syntax, $"Unsupported expression syntax '{syntax.GetType().Name}'. Consider using supported expressions: assignments, method calls, operators, or literal values.");
        }
    }

    private void ConvertTypeOfExpression(SemanticModel model, TypeOfExpressionSyntax expression)
    {
        var typeInfo = model.GetTypeInfo(expression.Type);
        if (typeInfo.Type == null)
            throw new CompilationException(expression, DiagnosticId.InvalidType, $"Invalid type in typeof expression: {expression.Type}");

        ITypeSymbol resolved = ResolveTypeParameters(model, typeInfo.Type);
        Push(resolved is IArrayTypeSymbol or INamedTypeSymbol { IsGenericType: true }
            ? resolved.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            : resolved.Name);
    }

    internal const int MaxGenericTypeDepth = 8;

    private static int GetGenericTypeDepth(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => 1 + GetGenericTypeDepth(array.ElementType),
        INamedTypeSymbol named =>
            Math.Max(
                named.ContainingType is { } containing ? GetGenericTypeDepth(containing) : 0,
                named.IsGenericType && named.TypeArguments.Length > 0
                    ? 1 + named.TypeArguments.Max(GetGenericTypeDepth)
                    : 0),
        _ => 0
    };

    private static int GetGenericDepth(IMethodSymbol method)
    {
        int depth = GetGenericTypeDepth(method.ContainingType);
        if (method.IsGenericMethod && method.TypeArguments.Length > 0)
            depth = Math.Max(depth, 1 + method.TypeArguments.Max(GetGenericTypeDepth));
        return depth;
    }

    private static bool ContainsTypeParameters(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => ContainsTypeParameters(array.ElementType),
        INamedTypeSymbol { IsGenericType: true } named =>
            (named.ContainingType is { } containing && ContainsTypeParameters(containing)) ||
            named.TypeArguments.Any(ContainsTypeParameters),
        _ => false
    };

    /// <summary>
    /// Replaces the type parameters in <paramref name="type"/> with the type arguments of the method
    /// being converted, or of the constructed type whose field initializer is being emitted.
    /// </summary>
    private ITypeSymbol ResolveTypeParameters(SemanticModel model, ITypeSymbol type)
        => ResolveTypeParameters(type, model.Compilation);

    private ITypeSymbol ResolveTypeParameters(ITypeSymbol type, Compilation? compilation = null)
        => ResolveTypeParameters(type, compilation, null);

    private ITypeSymbol ResolveTypeParameters(
        ITypeSymbol type,
        Compilation? compilation,
        HashSet<ITypeParameterSymbol>? expanding)
    {
        if (type is ITypeParameterSymbol parameter)
        {
            ITypeParameterSymbol key = parameter.OriginalDefinition;
            if (expanding is not null && expanding.Contains(key))
                return parameter;

            ITypeSymbol? resolved = null;
            if (!TryResolveTypeParameterFromScope(_fieldInitializerContext, parameter, out resolved))
            {
                foreach (IMethodSymbol inlineSymbol in _inlineMethodSymbols)
                {
                    if (TryResolveTypeParameterFromScope(inlineSymbol, parameter, out resolved))
                        break;
                }

                if (resolved is null)
                    TryResolveTypeParameterFromScope(_typeOfContext ?? Symbol, parameter, out resolved);
            }

            if (resolved is null)
                return parameter;

            expanding ??= new HashSet<ITypeParameterSymbol>(SymbolEqualityComparer.Default);
            expanding.Add(key);
            try
            {
                return ResolveTypeParameters(resolved, compilation, expanding);
            }
            finally
            {
                expanding.Remove(key);
            }
        }

        if (type is IArrayTypeSymbol array)
        {
            ITypeSymbol elementType = ResolveTypeParameters(array.ElementType, compilation, expanding);
            if (!SymbolEqualityComparer.Default.Equals(elementType, array.ElementType))
                return (compilation ?? _context.Compilation).CreateArrayTypeSymbol(elementType, array.Rank);
            return array;
        }

        if (type is INamedTypeSymbol named && !named.IsUnboundGenericType)
        {
            INamedTypeSymbol? template = null;
            if (named.ContainingType is { } containingType)
            {
                ITypeSymbol substitutedContaining = ResolveTypeParameters(containingType, compilation, expanding);
                if (substitutedContaining is INamedTypeSymbol namedContaining &&
                    !SymbolEqualityComparer.Default.Equals(namedContaining, containingType))
                {
                    template = namedContaining.GetTypeMembers(named.Name, named.Arity)
                        .FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, named.OriginalDefinition));
                }
            }

            if (named.IsGenericType && named.TypeArguments.Length > 0)
            {
                bool changed = template is not null;
                ITypeSymbol[] arguments = new ITypeSymbol[named.TypeArguments.Length];
                for (int i = 0; i < named.TypeArguments.Length; i++)
                {
                    ITypeSymbol arg = named.TypeArguments[i];
                    ITypeSymbol substituted = ResolveTypeParameters(arg, compilation, expanding);
                    arguments[i] = substituted;
                    if (!SymbolEqualityComparer.Default.Equals(substituted, arg))
                        changed = true;
                }
                if (changed)
                    return (template ?? named.OriginalDefinition).Construct(arguments);
            }

            return template ?? named;
        }

        return type;

        static bool TryResolveTypeParameterFromScope(ISymbol? startScope, ITypeParameterSymbol parameter, out ITypeSymbol? resolved)
        {
            for (ISymbol? scope = startScope; scope is not null; scope = scope.ContainingSymbol)
            {
                if (scope is IMethodSymbol method)
                {
                    for (int i = 0; i < method.TypeParameters.Length; i++)
                    {
                        if (SymbolEqualityComparer.Default.Equals(parameter.OriginalDefinition, method.TypeParameters[i].OriginalDefinition) &&
                            !SymbolEqualityComparer.Default.Equals(parameter, method.TypeArguments[i]))
                        {
                            resolved = method.TypeArguments[i];
                            return true;
                        }
                    }
                }

                if (scope is INamedTypeSymbol containingType)
                {
                    for (int i = 0; i < containingType.TypeParameters.Length; i++)
                    {
                        if (SymbolEqualityComparer.Default.Equals(parameter.OriginalDefinition, containingType.TypeParameters[i].OriginalDefinition) &&
                            !SymbolEqualityComparer.Default.Equals(parameter, containingType.TypeArguments[i]))
                        {
                            resolved = containingType.TypeArguments[i];
                            return true;
                        }
                    }
                }
            }

            resolved = null;
            return false;
        }
    }

    private ImmutableDictionary<ISymbol, int> GetCurrentGenericExpansionChain(out int currentTypeDepth)
    {
        if (_fieldInitializerContext is not null)
        {
            currentTypeDepth = GetGenericTypeDepth(_fieldInitializerContext);
            return _context.GetGenericExpansionChain(_fieldInitializerContext);
        }

        ISymbol scope = _inlineMethodSymbols.Count > 0 ? _inlineMethodSymbols.Peek() : _typeOfContext ?? Symbol;
        currentTypeDepth = scope switch
        {
            IMethodSymbol methodScope => GetGenericDepth(methodScope),
            ITypeSymbol typeScope => GetGenericTypeDepth(typeScope),
            _ => 0
        };
        return _context.GetGenericExpansionChain(scope);
    }

    private IFieldSymbol ResolveFieldSymbol(IFieldSymbol field, Compilation? compilation = null)
    {
        IFieldSymbol resolved = field;
        if (ResolveTypeParameters(field.ContainingType, compilation) is INamedTypeSymbol containingType &&
            !SymbolEqualityComparer.Default.Equals(containingType, field.ContainingType))
        {
            ImmutableDictionary<ISymbol, int> currentChain = GetCurrentGenericExpansionChain(out int currentTypeDepth);
            if (!CompilationContext.TryAdvanceGenericExpansionChain(
                    currentChain,
                    containingType,
                    GetGenericTypeDepth(containingType),
                    currentTypeDepth,
                    out ImmutableDictionary<ISymbol, int> nextChain))
            {
                if (field.IsStatic && !field.IsConst)
                    throw new CompilationException(field, DiagnosticId.SyntaxNotSupported,
                        $"Generic type instantiation depth exceeded the supported limit ({MaxGenericTypeDepth}) for '{containingType}'.");
                return field;
            }

            _context.RecordGenericExpansionChain(containingType, nextChain);
            resolved = containingType.GetMembers(field.Name)
                .OfType<IFieldSymbol>()
                .FirstOrDefault(f => SymbolEqualityComparer.Default.Equals(f.OriginalDefinition, field.OriginalDefinition))
                ?? field;
        }

        if (resolved.IsStatic && !resolved.IsConst && resolved.ContainingType is not null &&
            ContainsTypeParameters(resolved.ContainingType))
        {
            ISymbol currentScope = _fieldInitializerContext ?? (_inlineMethodSymbols.Count > 0 ? _inlineMethodSymbols.Peek() : _typeOfContext ?? Symbol);
            bool scopeIsOpen = currentScope switch
            {
                IMethodSymbol m => m.TypeArguments.Any(ContainsTypeParameters) || (m.ContainingType is not null && ContainsTypeParameters(m.ContainingType)),
                ITypeSymbol t => ContainsTypeParameters(t),
                _ => false
            };
            if (!scopeIsOpen)
                throw new CompilationException(field, DiagnosticId.SyntaxNotSupported,
                    $"Generic type instantiation depth exceeded the supported limit ({MaxGenericTypeDepth}) for '{resolved.ContainingType}'.");
        }

        return resolved;
    }

    private byte AddStaticField(IFieldSymbol field, Compilation? compilation = null)
        => _context.AddStaticField(ResolveFieldSymbol(field, compilation));

    private static bool MethodReachesOpenGenericStaticField(IMethodSymbol root, Compilation compilation)
    {
        HashSet<IMethodSymbol> visited = new(SymbolEqualityComparer.Default);
        Queue<IMethodSymbol> worklist = new();
        visited.Add(root.OriginalDefinition);
        worklist.Enqueue(root.OriginalDefinition);
        while (worklist.Count > 0)
        {
            IMethodSymbol current = worklist.Dequeue();
            if (current.DeclaringSyntaxReferences.IsEmpty)
                continue;
            Compilation currentCompilation = current.ContainingAssembly is ISourceAssemblySymbol sourceAssembly
                ? sourceAssembly.Compilation
                : compilation;
            foreach (SyntaxReference syntaxRef in current.DeclaringSyntaxReferences)
            {
                SyntaxNode syntax = syntaxRef.GetSyntax();
                if (!currentCompilation.SyntaxTrees.Contains(syntax.SyntaxTree))
                    continue;
                SemanticModel model = currentCompilation.GetSemanticModel(syntax.SyntaxTree);
                foreach (SyntaxNode node in syntax.DescendantNodes())
                {
                    ISymbol? sym = model.GetSymbolInfo(node).Symbol;
                    if (sym is IFieldSymbol { IsStatic: true, IsConst: false } field &&
                        field.ContainingType is not null &&
                        ContainsTypeParameters(field.ContainingType))
                    {
                        return true;
                    }
                    if (sym is IMethodSymbol callee &&
                        !callee.DeclaringSyntaxReferences.IsEmpty &&
                        visited.Add(callee.OriginalDefinition))
                    {
                        worklist.Enqueue(callee.OriginalDefinition);
                    }
                }
            }
        }
        return false;
    }

    private IMethodSymbol ResolveMethodTypeArguments(SemanticModel model, IMethodSymbol method)
    {
        IMethodSymbol target = method;
        bool containingChanged = false;
        ImmutableDictionary<ISymbol, int> currentChain = GetCurrentGenericExpansionChain(out int currentTypeDepth);
        if (method.ReducedFrom is null &&
            method.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction) &&
            method.ContainingType is not null)
        {
            if (ResolveTypeParameters(model, method.ContainingType) is INamedTypeSymbol containingType &&
                !SymbolEqualityComparer.Default.Equals(containingType, method.ContainingType))
            {
                if (CompilationContext.TryAdvanceGenericExpansionChain(
                        currentChain,
                        containingType,
                        GetGenericTypeDepth(containingType),
                        currentTypeDepth,
                        out ImmutableDictionary<ISymbol, int> containingChain))
                {
                    IMethodSymbol? rebound = (method.MethodKind == MethodKind.Constructor
                            ? containingType.Constructors
                            : containingType.GetMembers(method.Name).OfType<IMethodSymbol>())
                        .FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, method.OriginalDefinition));
                    if (rebound is not null)
                    {
                        target = rebound;
                        containingChanged = true;
                        _context.RecordGenericExpansionChain(target, containingChain);
                        _context.RecordGenericExpansionChain(target.ContainingType, containingChain);
                    }
                }
            }
        }

        if (method.IsGenericMethod && method.TypeArguments.Length > 0 && target.IsGenericMethod &&
            target.TypeParameters.Length == method.TypeArguments.Length)
        {
            bool argsChanged = containingChanged;
            ITypeSymbol[] arguments = new ITypeSymbol[method.TypeArguments.Length];
            for (int i = 0; i < method.TypeArguments.Length; i++)
            {
                ITypeSymbol arg = method.TypeArguments[i];
                ITypeSymbol substituted = ResolveTypeParameters(model, arg);
                arguments[i] = substituted;
                if (!SymbolEqualityComparer.Default.Equals(substituted, arg))
                    argsChanged = true;
            }
            if (argsChanged)
            {
                IMethodSymbol constructed = target.ConstructedFrom.Construct(arguments);
                if (!CompilationContext.TryAdvanceGenericExpansionChain(
                        currentChain,
                        constructed,
                        GetGenericDepth(constructed),
                        currentTypeDepth,
                        out ImmutableDictionary<ISymbol, int> nextChain))
                {
                    if (MethodReachesOpenGenericStaticField(target, model.Compilation))
                        throw new CompilationException(method, DiagnosticId.SyntaxNotSupported,
                            $"Generic type instantiation depth exceeded the supported limit ({MaxGenericTypeDepth}) for '{constructed}'.");
                    return method;
                }
                _context.RecordGenericExpansionChain(constructed, nextChain);
                _context.RecordGenericExpansionChain(constructed.ContainingType, nextChain);
                return constructed;
            }
        }

        return containingChanged ? target : method;
    }

    private static ITypeSymbol? GetTypeSymbol(SyntaxNode? syntaxNode, SemanticModel model)
    {
        return syntaxNode switch
        {
            VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration }
                => ModelExtensions.GetTypeInfo(model, declaration.Type).Type,
            PropertyDeclarationSyntax propertyDeclaration
                => ModelExtensions.GetTypeInfo(model, propertyDeclaration.Type).Type,
            _ => null
        };
    }

    private object ConvertComplexConstantTypes(ITypeSymbol typeSymbol, object value, ExpressionSyntax syntax)
    {
        string fullName = typeSymbol.ToDisplayString();
        return fullName switch
        {
            "Neo.SmartContract.Framework.UInt160" => ConvertToUInt160((string)value!),
            "Neo.SmartContract.Framework.UInt256" => ConvertToUInt256((string)value!, syntax),
            "Neo.SmartContract.Framework.ECPoint" => ConvertToECPoint((string)value!, syntax),
            "Neo.SmartContract.Framework.ByteArray" => ((string)value!).HexToBytes(true),
            _ => value
        };
    }

    private byte[] ConvertToUInt160(string strValue)
    {
        return (UInt160.TryParse(strValue, out var hash)
            ? hash
            : strValue.ToScriptHash(_context.Options.AddressVersion)).ToArray();
    }

    private static byte[] ConvertToUInt256(string strValue, ExpressionSyntax syntax)
    {
        string hex = strValue.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? strValue[2..] : strValue;
        if (!UInt256.TryParse(hex, out var value))
            throw new CompilationException(syntax, DiagnosticId.InvalidInitialValue, "Invalid UInt256 literal");
        return value.ToArray();
    }

    private static byte[] ConvertToECPoint(string strValue, ExpressionSyntax syntax)
    {
        try
        {
            if (!ECPoint.TryParse(strValue, ECCurve.Secp256r1, out var value))
                throw new CompilationException(syntax, DiagnosticId.InvalidInitialValue, "Invalid ECPoint literal");
            return value.EncodePoint(true);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IndexOutOfRangeException)
        {
            throw new CompilationException(syntax, DiagnosticId.InvalidInitialValue, "Invalid ECPoint literal", ex);
        }
    }


    /// <summary>
    /// Ensures that the value of the incoming integer type is within the specified range.
    /// If the type is BigInteger, no range check is performed.
    /// </summary>
    /// <param name="type">The integer type to be checked.</param>
    private void EnsureIntegerInRange(ITypeSymbol type)
    {
        while (type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            // Supporting nullable integer like `byte?`
            type = ((INamedTypeSymbol)type).TypeArguments.First();
        }
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: not null } enumType)
            type = enumType.EnumUnderlyingType;
        if (type.Name == "BigInteger") return;

        var (minValue, maxValue, mask) = type.Name switch
        {
            "SByte" => ((BigInteger)sbyte.MinValue, (BigInteger)sbyte.MaxValue, (BigInteger)0xff),
            "Int16" => (short.MinValue, short.MaxValue, 0xffff),
            "Char" => (ushort.MinValue, ushort.MaxValue, 0xffff),
            "Int32" => (int.MinValue, int.MaxValue, 0xffffffff),
            "Int64" => (long.MinValue, long.MaxValue, 0xffffffffffffffff),
            "Byte" => (byte.MinValue, byte.MaxValue, 0xff),
            "UInt16" => (ushort.MinValue, ushort.MaxValue, 0xffff),
            "UInt32" => (uint.MinValue, uint.MaxValue, 0xffffffff),
            "UInt64" => (ulong.MinValue, ulong.MaxValue, 0xffffffffffffffff),
            _ => throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Unsupported integer type '{type}'. Supported integer types: sbyte, byte, short, ushort, int, uint, long, ulong, char, BigInteger.")
        };

        var endTarget = new JumpTarget();
        if (minValue < 0) // Signed integer
        {
            Dup();
            Size(); // Get the bytes length of the integer
            Push(maxValue.GetByteCount());
            JumpIfLessOrEqual(endTarget);
            if (_checkedStack.Peek())
            {
                Throw();
            }
            else
            {
                Push(mask);
                And(); // Adjust
                Dup();
                Push(maxValue);
                JumpIfLessOrEqual(endTarget);
                Push(mask + 1);
                Sub();
            }
        }
        else // Unsigned integer
        {
            if (_checkedStack.Peek())
            {
                var throwTarget = new JumpTarget();
                Dup();
                Push(minValue);
                JumpIfLess(throwTarget);
                Dup();
                Push(maxValue);
                JumpIfLessOrEqual(endTarget);
                throwTarget.Instruction = Throw();
            }
            else
            {
                Push(mask);
                And(); // Adjust
            }
        }
        endTarget.Instruction = Nop();
    }


    private void NullableNumberToString(SemanticModel model, ExpressionSyntax? expression = null)
    {
        JumpTarget notNullTarget = new(), endTarget = new();
        if (expression is not null) ConvertExpression(model, expression);
        Dup();
        IsNull();
        JumpIfFalse(notNullTarget);
        Drop();
        Push("");
        JumpAlways(endTarget);
        notNullTarget.Instruction = Nop();
        CallContractMethod(NativeContract.StdLib.Hash, "itoa", 1, true);
        endTarget.Instruction = Nop();
    }

    private void NullableCharToString(SemanticModel model, ExpressionSyntax? expression = null)
    {
        JumpTarget notNullTarget = new(), endTarget = new();
        if (expression is not null) ConvertExpression(model, expression);
        Dup();
        IsNull();
        JumpIfFalse(notNullTarget);
        Drop();
        Push("");
        JumpAlways(endTarget);
        notNullTarget.Instruction = Nop();
        ConvertCharToUtf8(toByteString: true);
        endTarget.Instruction = Nop();
    }

    private void NullableBoolToString(SemanticModel model, ExpressionSyntax? expression = null)
    {
        JumpTarget notNullTarget = new(), trueTarget = new(), endTarget = new();
        if (expression is not null) ConvertExpression(model, expression);
        Dup();                                       // Duplicate value for null check
        IsNull();                                    // Check if value is null
        JumpIfFalse(notNullTarget);                  // Jump if not null
        Drop();                                      // Drop null value
        Push("");                                    // Push empty string
        JumpAlways(endTarget);

        notNullTarget.Instruction = Nop();
        JumpIfTrue(trueTarget);                      // Jump if true
        Push("False");                               // Push "False" for false values
        JumpAlways(endTarget);                       // Jump to end
        trueTarget.Instruction = Push("True");       // Push "True" for true values
        endTarget.Instruction = Nop();               // End target
    }

    /// <summary>
    /// Converts an object to a string. Different conversion methods are used based on the type of the object.
    /// </summary>
    /// <param name="model">The semantic model used to obtain type information of the expression.</param>
    /// <param name="expression">The expression to be converted to a string.</param>
    /// <remarks>
    /// For integer types and BigInteger type, call the itoa method of NativeContract.StdLib.Hash for conversion.
    /// For string type and specific types in Neo.SmartContract.Framework, directly perform expression conversion.
    /// </remarks>
    /// <exception cref="CompilationException">For unsupported types, throw a compilation exception.</exception>
    private bool ConvertObjectToString(SemanticModel model, ExpressionSyntax expression)
    {
        ITypeSymbol? type = ModelExtensions.GetTypeInfo(model, expression).Type;
        switch (type?.ToString())
        {
            case "sbyte?":
            case "byte?":
            case "short?":
            case "ushort?":
            case "int?":
            case "uint?":
            case "long?":
            case "ulong?":
            case "System.Numerics.BigInteger?":
                NullableNumberToString(model, expression);
                return false; // NonNullable
            case "sbyte":
            case "byte":
            case "short":
            case "ushort":
            case "int":
            case "uint":
            case "long":
            case "ulong":
            case "System.Numerics.BigInteger":
                ConvertExpression(model, expression);
                CallContractMethod(NativeContract.StdLib.Hash, "itoa", 1, true);
                return false; // NonNullable
            case "char?":
                NullableCharToString(model, expression);
                return false; // NonNullable
            case "char":
                ConvertExpression(model, expression);
                ConvertCharToUtf8(toByteString: true);
                return false; // NonNullable
            case "string":
            case "string?":
            case "Neo.SmartContract.Framework.ECPoint":
            case "Neo.SmartContract.Framework.ByteString":
            case "Neo.SmartContract.Framework.UInt160":
            case "Neo.SmartContract.Framework.UInt256":
                ConvertExpression(model, expression);
                return true; // Nullable
            case "bool?":
                NullableBoolToString(model, expression);
                return false; // NonNullable
            case "bool":
                ConvertExpression(model, expression);
                JumpTarget falseTarget = new();
                JumpIfFalse(falseTarget);
                Push("True");
                JumpTarget endTarget = new();
                JumpAlways(endTarget);
                falseTarget.Instruction = Push("False");
                endTarget.Instruction = Nop();
                return false; // NonNullable
            case "byte[]":
                ConvertExpression(model, expression);
                Drop();
                Push("System.Byte[]");
                return false; // the result of `byte[].ToString()` cannot be null
            default:
                if (type is not null && type.IsSubclassOf(nameof(Exception), true))
                {
                    ConvertExpression(model, expression);
                    return true; // Exception is represented as ByteString, so just return.
                }
                throw new CompilationException(expression, DiagnosticId.InvalidToStringType, $"'{expression}' (type '{type}') ToString() is not supported");
        }
    }
}
