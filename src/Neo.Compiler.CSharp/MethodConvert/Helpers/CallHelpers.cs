// Copyright (C) 2015-2026 The Neo Project.
//
// CallHelpers.cs file belongs to the neo project and is free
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
using Neo.IO;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private readonly record struct ByRefAliasLocation(ISymbol Symbol, ISymbol? Receiver, bool IsThisReceiver);

    private sealed class ByRefAliasLocationComparer : IEqualityComparer<ByRefAliasLocation>
    {
        public bool Equals(ByRefAliasLocation x, ByRefAliasLocation y)
            => SymbolEqualityComparer.Default.Equals(x.Symbol, y.Symbol) &&
               SymbolEqualityComparer.Default.Equals(x.Receiver, y.Receiver) &&
               x.IsThisReceiver == y.IsThisReceiver;

        public int GetHashCode(ByRefAliasLocation obj)
            => HashCode.Combine(
                SymbolEqualityComparer.Default.GetHashCode(obj.Symbol),
                obj.Receiver is null ? 0 : SymbolEqualityComparer.Default.GetHashCode(obj.Receiver),
                obj.IsThisReceiver);
    }

    private readonly record struct DeferredByRefStore(byte FieldIndex, byte CanonicalSlot, int ParameterStackIndex, bool IsCalleeByRefSlot);

    private sealed class DeferredByRefStoreScope
    {
        public List<DeferredByRefStore> Stores { get; } = [];
        public int CurrentParameterIndex { get; set; }
    }

    private readonly Stack<Dictionary<IParameterSymbol, List<CompilationContext.OutSyncTarget>>> _outStaticFieldSyncScopes = new();
    private readonly Stack<Dictionary<ByRefAliasLocation, IParameterSymbol>> _byRefAliasScopes = new();
    private readonly Stack<Dictionary<IParameterSymbol, (byte Original, byte Alias)>> _byRefAliasParameters = new();
    private readonly Stack<ByRefCallSiteInfo?> _byRefCallSiteScopes = new();
    private readonly Stack<DeferredByRefStoreScope> _deferredByRefStoreScopes = new();
    private readonly Stack<int> _deferredByRefStoreDepths = new();
    private ExpressionSyntax? _preEvaluatedInstanceExpression;
    private byte? _preEvaluatedInstanceSlot;

    /// <summary>
    /// Creates an instruction to call an interop method using the given descriptor.
    /// </summary>
    /// <param name="descriptor">The interop descriptor representing the method to call.</param>
    /// <returns>The instruction to perform the interop call.</returns>
    private Instruction CallInteropMethod(InteropDescriptor descriptor)
        => AddInstruction(new Instruction
        {
            OpCode = OpCode.SYSCALL,
            Operand = BitConverter.GetBytes(descriptor)
        });

    /// <summary>
    /// Creates an instruction to call a method in another smart contract identified by its hash.
    /// </summary>
    /// <param name="hash">The hash of the contract containing the method.</param>
    /// <param name="method">The name of the method to call.</param>
    /// <param name="parametersCount">The number of parameters the method takes.</param>
    /// <param name="hasReturnValue">Whether the method returns a value.</param>
    /// <param name="callFlags">The call flags to use for the method call.</param>
    /// <returns>The instruction to perform the contract method call.</returns>
    private Instruction CallContractMethod(UInt160 hash, string method, ushort parametersCount, bool hasReturnValue, CallFlags callFlags = CallFlags.ReadOnly)
    {
        ushort token = _context.AddMethodToken(hash, method, parametersCount, hasReturnValue, callFlags);
        return AddInstruction(new Instruction
        {
            OpCode = OpCode.CALLT,
            Operand = BitConverter.GetBytes(token)
        });
    }

    /// <summary>
    /// Creates instructions to call an instance method, handling the instance on the stack and preparing the arguments.
    /// </summary>
    /// <param name="model">The semantic model of the code.</param>
    /// <param name="symbol">The method symbol representing the method to call.</param>
    /// <param name="instanceOnStack">Whether the instance is on the stack.</param>
    /// <param name="arguments">The list of arguments for the method call.</param>
    /// <param name="evaluatedInstanceExpression">The source expression for a receiver already evaluated by conditional access.</param>
    private void CallInstanceMethod(SemanticModel model, IMethodSymbol symbol, bool instanceOnStack, IReadOnlyList<ArgumentSyntax> arguments, ExpressionSyntax? evaluatedInstanceExpression = null, ITypeSymbol? receiverType = null)
    {
        using var anonymousVariableScope = PreserveAnonymousVariables();
        PushOutStaticFieldSyncScope();
        var previousInstanceExpression = _preEvaluatedInstanceExpression;
        var previousInstanceSlot = _preEvaluatedInstanceSlot;
        try
        {
            bool captureInstance = instanceOnStack && evaluatedInstanceExpression is not null
                && (IsSpecialMethodWithInstance(symbol) || (symbol.ReducedFrom ?? symbol).IsAggressiveInlineMethod());
            if (captureInstance)
            {
                // Conditional access has already evaluated the receiver. Special handlers
                // may emit arguments before the receiver, so read it from a local slot.
                byte slot = AddAnonymousVariable();
                AccessSlot(OpCode.STLOC, slot);
                _preEvaluatedInstanceExpression = evaluatedInstanceExpression;
                _preEvaluatedInstanceSlot = slot;
            }

            symbol = ResolveDelegateInvokeSymbol(model, symbol);
            if (TryProcessSpecialMethods(model, symbol, captureInstance ? evaluatedInstanceExpression : null, arguments))
            {
                EmitOutStaticFieldSync(symbol.Parameters, skipBoundInstanceParams: IsDelegateInvoke(symbol));
                return;
            }

            RejectUnsupportedValueTypeMember(model, symbol, evaluatedInstanceExpression);

            if (captureInstance)
                AccessSlot(OpCode.LDLOC, _preEvaluatedInstanceSlot!.Value);

            var (convert, methodCallingConvention) = GetMethodConvertAndCallingConvention(model, symbol);

            if (symbol.MethodKind == MethodKind.Constructor
                && convert != null
                && convert.Instructions.Count == 1
                && convert.Instructions[0].OpCode == OpCode.RET
                && !symbol.IsExtern)
                return;  // Do not call meaningless contructors
            if (NeedInstanceConstructor(symbol)
                && convert != null
                && convert.Instructions.Count >= 2
                && (symbol.MethodKind == MethodKind.Constructor || symbol.ReturnsVoid))
            {
                Instruction initslot = convert.Instructions[0];
                Instruction ret = convert.Instructions[1];
                if (initslot.OpCode == OpCode.INITSLOT && initslot.Operand?[0] == 0 && initslot.Operand[1] == 1
                 && ret.OpCode == OpCode.RET)
                {
                    if (instanceOnStack && symbol.MethodKind != MethodKind.Constructor)
                        Drop();
                    return;  // Do not call meaningless constructors or empty void instance methods
                }
            }

            if (instanceOnStack && convert is not null
                && symbol.MethodKind != MethodKind.Constructor
                && !symbol.IsStatic
                && symbol.ReducedFrom is null
                && !NeedInstanceConstructor(symbol))
            {
                AddInstruction(OpCode.DROP);
                instanceOnStack = false;
            }

            HandleConstructorDuplication(instanceOnStack, methodCallingConvention, symbol);

            var savedRecursiveParameters = SaveRecursiveByRefParameters(model, symbol, arguments);
            PrepareArgumentsForMethod(model, symbol, arguments, methodCallingConvention);

            HandleInstanceOnStack(symbol, instanceOnStack, methodCallingConvention);

            EmitMethodCall(model, convert, symbol, evaluatedInstanceExpression, receiverType);
            RestoreRecursiveByRefParameters(savedRecursiveParameters);
        }
        finally
        {
            _preEvaluatedInstanceExpression = previousInstanceExpression;
            _preEvaluatedInstanceSlot = previousInstanceSlot;
            PopOutStaticFieldSyncScope();
        }
    }

    /// <summary>
    /// Creates instructions to call a method with an optional instance expression, handling both instance and static methods.
    /// </summary>
    /// <param name="model">The semantic model of the code.</param>
    /// <param name="symbol">The method symbol representing the method to call.</param>
    /// <param name="instanceExpression">The optional instance expression for the method call.</param>
    /// <param name="arguments">The list of arguments for the method call.</param>
    private void CallMethodWithInstanceExpression(SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, params SyntaxNode[] arguments)
    {
        // Receiver temporaries are only live for this call lowering. Keep nested
        // calls independent and release the slot after the special handler has
        // consumed it, including when optimization is enabled.
        using var anonymousVariableScope = PreserveAnonymousVariables();
        PushOutStaticFieldSyncScope();
        var previousInstanceExpression = _preEvaluatedInstanceExpression;
        var previousInstanceSlot = _preEvaluatedInstanceSlot;
        try
        {
            bool hasReceiverSideEffects = instanceExpression is not null && HasPotentialSideEffects(model, instanceExpression);
            bool hasArgumentSideEffects = arguments.Any(argument => HasPotentialSideEffects(model, argument));
            bool preserveInstanceEvaluationOrder = NeedInstanceConstructor(symbol)
                && instanceExpression is not null
                && arguments.Length > 0
                && (hasReceiverSideEffects || hasArgumentSideEffects);
            bool usePreEvaluatedInstanceSlot = preserveInstanceEvaluationOrder && IsSpecialMethodWithInstance(symbol);

            // Special method handlers normally emit the receiver after their arguments.
            // Capture it first so handlers such as string methods and delegate Invoke
            // still follow C# receiver-before-argument evaluation order.
            if (usePreEvaluatedInstanceSlot)
            {
                byte slot = AddAnonymousVariable();
                ConvertInstanceExpression(model, instanceExpression, symbol);
                AccessSlot(OpCode.STLOC, slot);
                _preEvaluatedInstanceExpression = instanceExpression;
                _preEvaluatedInstanceSlot = slot;
            }

            symbol = ResolveDelegateInvokeSymbol(model, symbol);
            if (TryProcessSpecialMethods(model, symbol, instanceExpression, arguments))
            {
                EmitOutStaticFieldSync(symbol.Parameters, skipBoundInstanceParams: IsDelegateInvoke(symbol));
                return;
            }

            RejectUnsupportedValueTypeMember(model, symbol, instanceExpression);

            var (convert, methodCallingConvention) = GetMethodConvertAndCallingConvention(model, symbol, instanceExpression);

            if (symbol.MethodKind == MethodKind.Constructor
                && convert != null
                && convert.Instructions.Count == 1
                && convert.Instructions[0].OpCode == OpCode.RET
                && !symbol.IsExtern)
                return;  // Do not call meaningless contructors
            if (NeedInstanceConstructor(symbol)
                && convert != null
                && convert.Instructions.Count >= 2
                && (symbol.MethodKind == MethodKind.Constructor || (symbol.ReturnsVoid && arguments.Length == 0)))
            {
                Instruction initslot = convert.Instructions[0];
                Instruction ret = convert.Instructions[1];
                if (initslot.OpCode == OpCode.INITSLOT && initslot.Operand?[0] == 0 && initslot.Operand[1] == 1
                 && ret.OpCode == OpCode.RET)
                {
                    if (symbol.MethodKind == MethodKind.Constructor || IsNonFaultingReceiver(model, instanceExpression))
                        return;  // Do not call meaningless constructors or empty void instance methods on safe receivers

                    ConvertInstanceExpression(model, instanceExpression);
                    Drop();
                    return;
                }
            }

            // Fix the receiver before argument evaluation: an argument can replace it,
            // and evaluating the receiver can change a value read by an argument.
            if (preserveInstanceEvaluationOrder)
            {
                if (usePreEvaluatedInstanceSlot)
                    AccessSlot(OpCode.LDLOC, _preEvaluatedInstanceSlot!.Value);
                else
                    ConvertInstanceExpression(model, instanceExpression, symbol);
            }
            else
            {
                HandleInstanceExpression(model, symbol, instanceExpression, methodCallingConvention, beforeArguments: true);
            }

            var savedRecursiveParameters = SaveRecursiveByRefParameters(model, symbol, arguments);
            PrepareArgumentsForMethod(model, symbol, arguments, methodCallingConvention);

            if (preserveInstanceEvaluationOrder)
                HandleInstanceOnStack(symbol, true, methodCallingConvention);
            else
                HandleInstanceExpression(model, symbol, instanceExpression, methodCallingConvention, beforeArguments: false);

            EmitMethodCall(model, convert, symbol, instanceExpression, isImplicitThis: instanceExpression is null);
            RestoreRecursiveByRefParameters(savedRecursiveParameters);
        }
        finally
        {
            _preEvaluatedInstanceExpression = previousInstanceExpression;
            _preEvaluatedInstanceSlot = previousInstanceSlot;
            PopOutStaticFieldSyncScope();
        }
    }

    private static bool IsNonFaultingReceiver(SemanticModel model, ExpressionSyntax? receiver) => receiver switch
    {
        null or ThisExpressionSyntax => true,
        IdentifierNameSyntax id => model.GetSymbolInfo(id).Symbol is ILocalSymbol or IParameterSymbol or IFieldSymbol { IsStatic: true },
        _ => false,
    };

    private static bool HasPotentialSideEffects(SemanticModel model, SyntaxNode node)
    {
        var expression = node is ArgumentSyntax argument ? argument.Expression : node as ExpressionSyntax;
        if (expression is not null && HasObservableEvaluationOrder(model, expression))
            return true;

        return node.DescendantNodesAndSelf().Any(static syntax => syntax switch
        {
            InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or AssignmentExpressionSyntax => true,
            PrefixUnaryExpressionSyntax unary => unary.IsKind(SyntaxKind.PreIncrementExpression) || unary.IsKind(SyntaxKind.PreDecrementExpression),
            PostfixUnaryExpressionSyntax unary => unary.IsKind(SyntaxKind.PostIncrementExpression) || unary.IsKind(SyntaxKind.PostDecrementExpression),
            _ => false
        }) || node.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(syntax =>
            (syntax is SimpleNameSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax)
            && model.GetSymbolInfo(syntax).Symbol is IPropertySymbol);
    }

    private static bool SharesByRefParameterChain(IMethodSymbol caller, IMethodSymbol callee)
    {
        IMethodSymbol callerRoot = GetOverriddenMethodRoot(caller.ReducedFrom ?? caller).OriginalDefinition;
        IMethodSymbol calleeRoot = GetOverriddenMethodRoot(callee.ReducedFrom ?? callee).OriginalDefinition;
        return SymbolEqualityComparer.Default.Equals(callerRoot, calleeRoot);
    }

    private static IMethodSymbol GetOverriddenMethodRoot(IMethodSymbol method)
    {
        while (method.OverriddenMethod is not null)
            method = method.OverriddenMethod;
        return method;
    }

    private static bool IsSameParameter(ISymbol? symbol, IParameterSymbol parameter)
        => SymbolEqualityComparer.Default.Equals(symbol, parameter) ||
           SymbolEqualityComparer.Default.Equals(symbol, parameter.OriginalDefinition);

    private Instruction AccessCalleeByRefSlot(OpCode opcode, byte fieldIndex, byte canonicalSlot)
    {
        Instruction instruction = AccessSlot(opcode, fieldIndex);
        if (_byRefCallSiteScopes.Count > 0 &&
            _byRefCallSiteScopes.Peek() is { } callInfo)
        {
            callInfo.CalleeSlotInstructions[instruction] = canonicalSlot;
        }
        return instruction;
    }

    private Instruction AccessCalleeByRefBindingSlot(OpCode opcode, byte bindingFieldIndex)
    {
        Instruction instruction = AccessSlot(opcode, bindingFieldIndex);
        if (_byRefCallSiteScopes.Count > 0 &&
            _byRefCallSiteScopes.Peek() is { } callInfo)
        {
            callInfo.CalleeBindingInstructions[instruction] = bindingFieldIndex;
        }
        return instruction;
    }

    private void RecordByRefParameterSource(IParameterSymbol calleeParameter, byte sourceSlot, bool isForwardedInPlace)
    {
        if (_byRefCallSiteScopes.Count == 0 || _byRefCallSiteScopes.Peek() is not { } callInfo)
            return;

        byte calleeSlot = _context.GetOrAddCapturedStaticField(calleeParameter);
        if (callInfo.Parameters.TryGetValue(calleeSlot, out ByRefParameterArgumentInfo existing))
        {
            callInfo.Parameters[calleeSlot] = existing with
            {
                SourceSlot = sourceSlot,
                IsForwardedInPlace = isForwardedInPlace
            };
        }
    }

    private void SaveCalleeByRefSlot(
        byte calleeField,
        List<(byte FieldIndex, byte SavedSlot, Instruction SaveLoad, Instruction SaveStoreLoc)> saved,
        bool permanentSlot = false)
    {
        byte savedSlot = permanentSlot ? AddPermanentAnonymousVariable() : AddAnonymousVariable();
        Instruction load = AccessSlot(OpCode.LDSFLD, calleeField);
        Instruction storeLoc = AccessSlot(OpCode.STLOC, savedSlot);
        saved.Add((calleeField, savedSlot, load, storeLoc));
    }

    private List<(byte FieldIndex, byte SavedSlot, Instruction SaveLoad, Instruction SaveStoreLoc)> SaveRecursiveByRefParameters(
        SemanticModel model, IMethodSymbol callee, IReadOnlyList<SyntaxNode> arguments)
    {
        var saved = new List<(byte, byte, Instruction, Instruction)>();
        bool hasAnyByRef = callee.Parameters.Any(p => IsByRef(p.RefKind));
        if (!hasAnyByRef)
            return saved;

        ByRefCallSiteInfo callInfo = new() { CalleeSymbol = callee };
        foreach (IParameterSymbol calleeParam in callee.Parameters)
        {
            if (!IsByRef(calleeParam.RefKind))
                continue;
            byte calleeField = _context.GetOrAddCapturedStaticField(calleeParam);
            byte bindingField = _context.GetOrAddByRefInstanceBinding(calleeParam);
            callInfo.Parameters[calleeField] = new ByRefParameterArgumentInfo(
                calleeField,
                bindingField,
                IsReadOnlyByRef(calleeParam.RefKind),
                SourceSlot: null,
                IsForwardedInPlace: false);
        }

        if (SharesByRefParameterChain(Symbol, callee))
        {
            var argumentExpressions = MapArgumentExpressionsToParameters(callee, arguments);
            HashSet<IParameterSymbol> forwardedMutableCallerParams = new(SymbolEqualityComparer.Default);
            foreach (IParameterSymbol calleeParam in callee.Parameters)
            {
                if (!IsByRef(calleeParam.RefKind) || IsReadOnlyByRef(calleeParam.RefKind))
                    continue;

                if (argumentExpressions.TryGetValue(calleeParam, out ExpressionSyntax? argExpr) &&
                    model.GetConversion(argExpr).IsIdentity)
                {
                    ISymbol? rawSymbol = model.GetSymbolInfo(UnwrapParentheses(argExpr)).Symbol;
                    if (rawSymbol is ILocalSymbol refLocal &&
                        TryGetRefBinding(refLocal, out RefBinding refBinding) &&
                        refBinding.Kind == RefBindingKind.Parameter &&
                        refBinding.FieldPath is null or { Length: 0 })
                    {
                        rawSymbol = refBinding.ParameterSymbol;
                    }

                    if (rawSymbol is IParameterSymbol argSymbol)
                    {
                        foreach (IParameterSymbol callerParam in Symbol.Parameters)
                        {
                            if (IsByRef(callerParam.RefKind) && IsSameParameter(argSymbol, callerParam))
                                forwardedMutableCallerParams.Add(callerParam);
                        }
                    }
                }
            }

            for (int i = 0; i < Symbol.Parameters.Length && i < callee.Parameters.Length; i++)
            {
                IParameterSymbol callerParam = Symbol.Parameters[i];
                IParameterSymbol calleeParam = callee.Parameters[i];
                if (!IsByRef(callerParam.RefKind) || !IsByRef(calleeParam.RefKind))
                    continue;

                byte callerField = _context.GetOrAddCapturedStaticField(callerParam);
                byte calleeField = _context.GetOrAddCapturedStaticField(calleeParam);
                if (callerField != calleeField)
                {
                    if (IsReadOnlyByRef(calleeParam.RefKind))
                        SaveCalleeByRefSlot(calleeField, saved);
                    continue;
                }

                bool isForwardedInPlace =
                    argumentExpressions.TryGetValue(calleeParam, out ExpressionSyntax? argExpr) &&
                    model.GetConversion(argExpr).IsIdentity &&
                    IsSameParameter(model.GetSymbolInfo(UnwrapParentheses(argExpr)).Symbol, callerParam);

                if (isForwardedInPlace)
                    continue;

                if (forwardedMutableCallerParams.Contains(callerParam))
                    continue;

                SaveCalleeByRefSlot(callerField, saved, permanentSlot: true);
            }
        }
        else
        {
            foreach (IParameterSymbol calleeParam in callee.Parameters)
            {
                if (!IsReadOnlyByRef(calleeParam.RefKind))
                    continue;

                byte calleeField = _context.GetOrAddCapturedStaticField(calleeParam);
                SaveCalleeByRefSlot(calleeField, saved);
            }
        }

        _byRefCallSites.Add(callInfo);
        _byRefCallSiteScopes.Pop();
        _byRefCallSiteScopes.Push(callInfo);

        return saved;
    }

    private void RestoreRecursiveByRefParameters(
        List<(byte FieldIndex, byte SavedSlot, Instruction SaveLoad, Instruction SaveStoreLoc)> saved)
    {
        ByRefCallSiteInfo? callInfo = _byRefCallSiteScopes.Peek();
        foreach ((byte fieldIndex, byte savedSlot, Instruction saveLoad, Instruction saveStoreLoc) in saved)
        {
            Instruction loadLoc = AccessSlot(OpCode.LDLOC, savedSlot);
            Instruction store = AccessSlot(OpCode.STSFLD, fieldIndex);
            callInfo?.SavedSlots.Add(new SavedByRefSlotPair(fieldIndex, saveLoad, saveStoreLoc, loadLoc, store));
        }
    }

    private static bool IsDelegateInvoke(IMethodSymbol symbol)
        => symbol.ContainingType.TypeKind == TypeKind.Delegate && symbol.Name == "Invoke";

    private IMethodSymbol ResolveDelegateInvokeSymbol(SemanticModel model, IMethodSymbol symbol)
    {
        if (!IsDelegateInvoke(symbol))
            return symbol;
        return ResolveTypeParameters(model, symbol.ContainingType) is INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke }
            ? invoke
            : symbol;
    }

    private static bool IsSpecialMethodWithInstance(IMethodSymbol symbol)
    {
        string? containingNamespace = symbol.ContainingNamespace?.ToDisplayString();
        return IsDelegateInvoke(symbol)
            || symbol.ContainingType.SpecialType is SpecialType.System_String or SpecialType.System_Enum
            || containingNamespace?.StartsWith("System.", StringComparison.Ordinal) == true;
    }

    /// <summary>
    /// Creates instructions to call a method with a specified calling convention.
    /// </summary>
    /// <param name="model">The semantic model of the code.</param>
    /// <param name="symbol">The method symbol representing the method to call.</param>
    /// <param name="callingConvention">The calling convention to use for the method call.</param>
    /// <param name="instanceExpression">The receiver used to resolve virtual dispatch.</param>
    private void CallMethodWithConvention(SemanticModel model, IMethodSymbol symbol, CallingConvention callingConvention = CallingConvention.Cdecl, ExpressionSyntax? instanceExpression = null, ITypeSymbol? receiverType = null, bool isImplicitThis = false)
    {
        using var anonymousVariableScope = PreserveAnonymousVariables();
        PushOutStaticFieldSyncScope();
        try
        {
            if (TryProcessSystemMethods(model, symbol, null, null) || TryProcessInlineMethods(model, symbol, null, null))
            {
                EmitOutStaticFieldSync(symbol.Parameters);
                return;
            }

            var (convert, methodCallingConvention) = GetMethodConvertAndCallingConvention(model, symbol, instanceExpression);

            int pc = symbol.Parameters.Length + (!NeedInstanceConstructor(symbol) ? 0 : 1);
            if (pc > 1 && methodCallingConvention != callingConvention)
                ReverseStackItems(pc);

            if (convert is null)
                CallVirtual(symbol, ResolveReceiverStaticType(model, symbol, instanceExpression, receiverType, isImplicitThis));
            else
                EmitCall(convert);

            EmitOutStaticFieldSync(symbol.Parameters, skipBoundInstanceParams: !symbol.IsExtern, skipAliasedStaticFields: !symbol.IsExtern);
        }
        finally
        {
            PopOutStaticFieldSyncScope();
        }
    }

    private bool TryProcessSpecialMethods(SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode> arguments)
    {
        return TryProcessSystemMethods(model, symbol, instanceExpression, arguments) ||
               TryProcessInlineMethods(model, symbol, instanceExpression, arguments);
    }

    private void RejectUnsupportedValueTypeMember(SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression)
    {
        if (symbol.IsStatic || symbol.Name is not ("Equals" or "GetHashCode")
            || (!symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty
                && symbol.ContainingType is not INamedTypeSymbol { IsTupleType: true }))
            return;

        ITypeSymbol? receiverType = instanceExpression is null
            ? Symbol.ContainingType
            : model.GetTypeInfo(instanceExpression).Type;
        if (receiverType?.IsValueType == true)
        {
            string message = $"Unsupported value type method: {symbol}";
            throw instanceExpression is null
                ? new CompilationException(Symbol, DiagnosticId.ExternMethod, message)
                : new CompilationException(instanceExpression, DiagnosticId.ExternMethod, message);
        }
    }

    private void PushOutStaticFieldSyncScope()
    {
        _outStaticFieldSyncScopes.Push(new Dictionary<IParameterSymbol, List<CompilationContext.OutSyncTarget>>(SymbolEqualityComparer.Default));
        _byRefAliasScopes.Push(new Dictionary<ByRefAliasLocation, IParameterSymbol>(new ByRefAliasLocationComparer()));
        _byRefAliasParameters.Push(new Dictionary<IParameterSymbol, (byte Original, byte Alias)>(SymbolEqualityComparer.Default));
        _byRefCallSiteScopes.Push(null);
        _deferredByRefStoreDepths.Push(_deferredByRefStoreScopes.Count);
    }

    private void PopOutStaticFieldSyncScope()
    {
        if (_outStaticFieldSyncScopes.Count == 0)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, "Internal compiler error: out-parameter synchronization scope underflow.");
        _outStaticFieldSyncScopes.Pop();
        _byRefAliasScopes.Pop();
        _byRefCallSiteScopes.Pop();
        int targetDeferredDepth = _deferredByRefStoreDepths.Pop();
        while (_deferredByRefStoreScopes.Count > targetDeferredDepth)
            _deferredByRefStoreScopes.Pop();
        _byRefAliasParameters.Pop();
    }

    private Dictionary<IParameterSymbol, List<CompilationContext.OutSyncTarget>> GetCurrentOutStaticFieldSyncScope()
    {
        if (_outStaticFieldSyncScopes.Count == 0)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, "Internal compiler error: missing out-parameter synchronization scope.");
        return _outStaticFieldSyncScopes.Peek();
    }

    private void AddOutStaticFieldSyncTarget(IParameterSymbol parameter, CompilationContext.OutSyncTarget target)
    {
        var scope = GetCurrentOutStaticFieldSyncScope();
        if (!scope.TryGetValue(parameter, out var syncTargets))
        {
            syncTargets = new List<CompilationContext.OutSyncTarget>();
            scope[parameter] = syncTargets;
        }

        bool exists = syncTargets.Any(existing =>
            SymbolEqualityComparer.Default.Equals(existing.Symbol, target.Symbol) &&
            existing.InstanceSlot == target.InstanceSlot);
        if (!exists)
            syncTargets.Add(target);
    }

    private bool NeedsDeferredByRefStaging(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<SyntaxNode> arguments, CallingConvention callingConvention)
    {
        if (!HasMultipleByRefParameters(symbol))
            return false;

        var argumentExpressions = MapArgumentExpressionsToParameters(symbol, arguments);
        HashSet<byte> writtenSlots = [];
        HashSet<ISymbol> distinctSources = new(SymbolEqualityComparer.Default);
        bool hasNonInPlaceRecursiveArg = false;
        bool sharesChain = SharesByRefParameterChain(Symbol, symbol);

        foreach (IParameterSymbol parameter in DetermineParameterOrder(symbol, callingConvention))
        {
            if (!IsByRef(parameter.RefKind))
                continue;

            if (argumentExpressions.TryGetValue(parameter, out ExpressionSyntax? expression))
            {
                ExpressionSyntax root = UnwrapValueTypeFieldRoot(model, expression, out _);
                ISymbol? argSymbol = model.GetSymbolInfo(root).Symbol;
                if (argSymbol is ILocalSymbol refLocal && TryGetRefBinding(refLocal, out RefBinding binding))
                {
                    argSymbol = binding.Kind switch
                    {
                        RefBindingKind.LocalSlot => binding.LocalSymbol,
                        RefBindingKind.Parameter => binding.ParameterSymbol,
                        RefBindingKind.StaticField => binding.StaticFieldSymbol,
                        _ => null
                    };
                }

                if (argSymbol is not null)
                {
                    distinctSources.Add(argSymbol);
                    if (sharesChain &&
                        !(argSymbol is IParameterSymbol argParam && IsSameParameter(argParam, parameter)))
                        hasNonInPlaceRecursiveArg = true;

                    byte? sourceSlot = argSymbol switch
                    {
                        IParameterSymbol callerParam when _byRefInstanceBindingSlots.TryGetValue(callerParam, out var bindingInfo) =>
                            _context.GetOrAddCapturedStaticField(bindingInfo.Parameter),
                        IFieldSymbol { IsStatic: true } staticField =>
                            AddStaticField(staticField),
                        _ when _context.TryGetCapturedStaticField(argSymbol, out byte capturedSlot) =>
                            capturedSlot,
                        _ => null
                    };

                    if (sourceSlot is byte slot && writtenSlots.Contains(slot))
                        return true;
                }
            }

            writtenSlots.Add(_context.GetOrAddCapturedStaticField(parameter));
        }

        return sharesChain && hasNonInPlaceRecursiveArg && distinctSources.Count >= 2;
    }

    private bool TryGetOutSyncTargetStaticSlot(CompilationContext.OutSyncTarget sync, bool skipBoundInstanceParams, out byte targetSlot)
    {
        byte? resolved = sync.Symbol switch
        {
            IParameterSymbol boundParam when skipBoundInstanceParams &&
                _byRefInstanceBindingSlots.TryGetValue(boundParam, out var boundInfo) =>
                _context.GetOrAddCapturedStaticField(boundInfo.Parameter),
            IFieldSymbol { IsStatic: true } staticField =>
                AddStaticField(staticField),
            IParameterSymbol param when !_parameters.ContainsKey(param) &&
                !_parameters.ContainsKey(param.OriginalDefinition) &&
                _context.TryGetCapturedStaticField(param, out byte paramSlot) =>
                paramSlot,
            ILocalSymbol local when (!_byRefCapturedSymbols.Contains(local) || _lambdaCapturedSymbols.Contains(local) || !_localVariables.ContainsKey(local)) &&
                _context.TryGetCapturedStaticField(local, out byte localSlot) =>
                localSlot,
            _ => null
        };

        if (resolved is byte slot)
        {
            targetSlot = slot;
            return true;
        }
        targetSlot = 0;
        return false;
    }

    private bool HasOutSyncStaticSlotHazard(
        List<(byte ParameterStaticSlot, byte CanonicalParameterSlot, List<CompilationContext.OutSyncTarget> SyncTargets)> pendingSyncs,
        bool skipBoundInstanceParams)
    {
        if (pendingSyncs.Count < 2)
            return false;

        if (_byRefCallSiteScopes.Count > 0 &&
            _byRefCallSiteScopes.Peek() is { CalleeSymbol: { } callee } &&
            SharesByRefParameterChain(Symbol, callee))
            return true;

        for (int i = 0; i < pendingSyncs.Count; i++)
        {
            foreach (CompilationContext.OutSyncTarget sync in pendingSyncs[i].SyncTargets)
            {
                if (!TryGetOutSyncTargetStaticSlot(sync, skipBoundInstanceParams, out byte writeSlot))
                    continue;

                for (int j = i + 1; j < pendingSyncs.Count; j++)
                {
                    if (pendingSyncs[j].ParameterStaticSlot == writeSlot)
                        return true;
                }
            }
        }

        return false;
    }

    private void BeginDeferredByRefStores()
        => _deferredByRefStoreScopes.Push(new DeferredByRefStoreScope());

    private void SetDeferredByRefParameterIndex(int parameterIndex)
    {
        if (_deferredByRefStoreScopes.Count > 0)
            _deferredByRefStoreScopes.Peek().CurrentParameterIndex = parameterIndex;
    }

    private void FlushDeferredByRefStores(int totalParameters)
    {
        DeferredByRefStoreScope scope = _deferredByRefStoreScopes.Pop();
        foreach (DeferredByRefStore store in scope.Stores)
        {
            int depthFromTop = totalParameters - 1 - store.ParameterStackIndex;
            switch (depthFromTop)
            {
                case 0:
                    AddInstruction(OpCode.DUP);
                    break;
                case 1:
                    AddInstruction(OpCode.OVER);
                    break;
                default:
                    Push(depthFromTop);
                    AddInstruction(OpCode.PICK);
                    break;
            }

            if (store.IsCalleeByRefSlot)
                AccessCalleeByRefSlot(OpCode.STSFLD, store.FieldIndex, store.CanonicalSlot);
            else
                AccessSlot(OpCode.STSFLD, store.FieldIndex);
        }
    }

    private byte GetCalleeByRefSlot(IParameterSymbol parameter)
        => _byRefAliasParameters.Count > 0 && _byRefAliasParameters.Peek().TryGetValue(parameter, out var alias)
            ? alias.Alias
            : _context.GetOrAddCapturedStaticField(parameter);

    private void EmitCalleeByRefValueStore(IParameterSymbol parameter, bool duplicateOnStack)
        => EmitCalleeByRefValueStore(GetCalleeByRefSlot(parameter), _context.GetOrAddCapturedStaticField(parameter), duplicateOnStack);

    private void EmitCalleeByRefValueStore(byte fieldIndex, byte canonicalSlot, bool duplicateOnStack)
    {
        if (_deferredByRefStoreScopes.Count > 0)
        {
            DeferredByRefStoreScope scope = _deferredByRefStoreScopes.Peek();
            scope.Stores.Add(new DeferredByRefStore(fieldIndex, canonicalSlot, scope.CurrentParameterIndex, IsCalleeByRefSlot: true));
            return;
        }

        if (duplicateOnStack)
            AddInstruction(OpCode.DUP);
        AccessCalleeByRefSlot(OpCode.STSFLD, fieldIndex, canonicalSlot);
        if (!duplicateOnStack)
            AddInstruction(OpCode.PUSHNULL);
    }

    private void EmitRegularByRefMirrorStore(byte fieldIndex)
    {
        if (_deferredByRefStoreScopes.Count > 0)
        {
            DeferredByRefStoreScope scope = _deferredByRefStoreScopes.Peek();
            scope.Stores.Add(new DeferredByRefStore(fieldIndex, fieldIndex, scope.CurrentParameterIndex, IsCalleeByRefSlot: false));
            return;
        }

        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STSFLD, fieldIndex);
    }

    private void EmitOutStaticFieldSync(IEnumerable<IParameterSymbol> parameters, bool skipBoundInstanceParams = false, bool skipAliasedStaticFields = false)
    {
        var scope = GetCurrentOutStaticFieldSyncScope();
        ByRefCallSiteInfo? callInfo = _byRefCallSiteScopes.Count > 0 ? _byRefCallSiteScopes.Peek() : null;
        List<(byte ParameterStaticSlot, byte CanonicalParameterSlot, List<CompilationContext.OutSyncTarget> SyncTargets)> pendingSyncs = [];
        foreach (var parameter in parameters)
        {
            if (scope.TryGetValue(parameter, out var syncTargets) && syncTargets.Count > 0)
            {
                // Field bindings write through during managed calls. Built-ins and
                // delegates without an aliased clone still need explicit writeback.
                if (skipBoundInstanceParams || skipAliasedStaticFields)
                {
                    syncTargets.RemoveAll(sync => sync.Symbol is IFieldSymbol field &&
                        (field.IsStatic ? skipAliasedStaticFields || _context.IsBoxedStaticField(field) : skipBoundInstanceParams));
                    if (syncTargets.Count == 0)
                        continue;
                }

                byte canonicalSlot = _context.GetOrAddCapturedStaticField(parameter);
                byte syncSlot = syncTargets.Any(sync => sync.Symbol is IFieldSymbol { IsStatic: true })
                    ? canonicalSlot : GetCalleeByRefSlot(parameter);
                pendingSyncs.Add((syncSlot, canonicalSlot, syncTargets));
                if (callInfo is not null)
                {
                    foreach (var sync in syncTargets)
                    {
                        if (TryGetOutSyncTargetStaticSlot(sync, skipBoundInstanceParams, out byte writeSlot))
                            callInfo.OutSyncWriteTargetSlots.Add(writeSlot);
                    }
                }
            }
        }

        if (pendingSyncs.Count == 0)
            return;

        if (!HasOutSyncStaticSlotHazard(pendingSyncs, skipBoundInstanceParams))
        {
            foreach (var (parameterStaticSlot, canonicalParameterSlot, syncTargets) in pendingSyncs)
            {
                foreach (var sync in syncTargets)
                    EmitSingleOutStaticFieldSync(parameterStaticSlot, canonicalParameterSlot, sync, skipBoundInstanceParams);
            }
            return;
        }

        foreach (var (parameterStaticSlot, canonicalParameterSlot, _) in pendingSyncs)
            AccessCalleeByRefSlot(OpCode.LDSFLD, parameterStaticSlot, canonicalParameterSlot);

        for (int i = pendingSyncs.Count - 1; i >= 0; i--)
        {
            var syncTargets = pendingSyncs[i].SyncTargets;
            for (int j = 0; j < syncTargets.Count; j++)
            {
                if (j < syncTargets.Count - 1)
                    AddInstruction(OpCode.DUP);
                EmitStoreOutSyncTarget(syncTargets[j], skipBoundInstanceParams);
            }
        }
    }

    private void EmitSingleOutStaticFieldSync(byte parameterStaticSlot, byte canonicalParameterSlot, CompilationContext.OutSyncTarget sync, bool skipBoundInstanceParams)
    {
        if (skipBoundInstanceParams &&
            sync.Symbol is IParameterSymbol boundParam &&
            _byRefInstanceBindingSlots.TryGetValue(boundParam, out var boundInfo))
        {
            JumpTarget skipSync = new();
            AccessSlot(OpCode.LDLOC, boundInfo.Slot);
            AddInstruction(OpCode.ISNULL);
            JumpIfFalseLong(skipSync);
            AccessCalleeByRefSlot(OpCode.LDSFLD, parameterStaticSlot, canonicalParameterSlot);
            AccessSlot(OpCode.STSFLD, _context.GetOrAddCapturedStaticField(boundInfo.Parameter));
            skipSync.Instruction = AddInstruction(OpCode.NOP);
            return;
        }

        AccessCalleeByRefSlot(OpCode.LDSFLD, parameterStaticSlot, canonicalParameterSlot);
        EmitStoreOutSyncTarget(sync, skipBoundInstanceParams: false);
    }

    private void EmitStoreOutSyncTarget(CompilationContext.OutSyncTarget sync, bool skipBoundInstanceParams)
    {
        if (skipBoundInstanceParams &&
            sync.Symbol is IParameterSymbol boundParam &&
            _byRefInstanceBindingSlots.TryGetValue(boundParam, out var boundInfo))
        {
            JumpTarget skipSync = new();
            JumpTarget done = new();
            AccessSlot(OpCode.LDLOC, boundInfo.Slot);
            AddInstruction(OpCode.ISNULL);
            JumpIfFalseLong(skipSync);
            AccessSlot(OpCode.STSFLD, _context.GetOrAddCapturedStaticField(boundInfo.Parameter));
            Jump(OpCode.JMP_L, done);
            skipSync.Instruction = AddInstruction(OpCode.DROP);
            done.Instruction = AddInstruction(OpCode.NOP);
            return;
        }

        switch (sync.Symbol)
        {
            case IParameterSymbol param:
                StArgSlot(param);
                break;
            case ILocalSymbol local:
                StLocSlot(local);
                break;
            case IFieldSymbol fieldSync:
                StoreOutFieldValue(fieldSync, sync.InstanceSlot, sync.InstanceSlotIsLocal);
                break;
            default:
                throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Unsupported symbol type '{sync.Symbol.GetType().Name}' for parameter synchronization. Only parameters, local variables, and fields are supported.");
        }
    }

    private static Dictionary<IParameterSymbol, ArgumentSyntax> MapArgumentsToParameters(SemanticModel model, IMethodSymbol symbol, IEnumerable<SyntaxNode> arguments)
    {
        Dictionary<IParameterSymbol, ArgumentSyntax> map = new(SymbolEqualityComparer.Default);
        int positionalIndex = 0;
        foreach (SyntaxNode node in arguments)
        {
            if (node is not ArgumentSyntax argument) continue;

            IParameterSymbol? targetParameter;
            if (argument.NameColon is null)
            {
                targetParameter = symbol.Parameters.ElementAtOrDefault(positionalIndex++);
            }
            else
            {
                string parameterName = argument.NameColon.Name.Identifier.ValueText;
                targetParameter = symbol.Parameters.FirstOrDefault(p => p.Name == parameterName);
                if (targetParameter is not null)
                    positionalIndex = Math.Max(positionalIndex, targetParameter.Ordinal + 1);
            }

            if (targetParameter is null) continue;
            if (!map.ContainsKey(targetParameter))
                map[targetParameter] = argument;
        }
        return map;
    }

    private static ExpressionSyntax UnwrapByRefExpression(ExpressionSyntax expression)
    {
        // Parentheses and the null-forgiving operator preserve the storage location.
        expression = UnwrapParentheses(expression);
        while (expression is PostfixUnaryExpressionSyntax postfix && postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            expression = UnwrapParentheses(postfix.Operand);
        return expression;
    }

    private void UnwrapValueTypeFieldPath(SemanticModel model, ExpressionSyntax expression,
        out ExpressionSyntax rootExpression, out int[] fieldOffsets)
    {
        List<int>? offsets = null;
        ExpressionSyntax current = UnwrapByRefExpression(expression);
        while (current is MemberAccessExpressionSyntax member &&
            model.GetSymbolInfo(member).Symbol is IFieldSymbol { IsStatic: false } field &&
            IsAddressableField(field) &&
            field.ContainingType.IsValueType)
        {
            offsets ??= [];
            offsets.Add(GetInstanceFieldIndex(field));
            current = UnwrapByRefExpression(member.Expression);
        }

        rootExpression = current;
        if (offsets is null)
        {
            fieldOffsets = [];
            return;
        }

        offsets.Reverse();
        fieldOffsets = offsets.ToArray();
    }

    private static ExpressionSyntax UnwrapValueTypeFieldRoot(SemanticModel model, ExpressionSyntax expression, out bool hasFieldPath)
    {
        hasFieldPath = false;
        ExpressionSyntax current = UnwrapByRefExpression(expression);
        while (current is MemberAccessExpressionSyntax member &&
            model.GetSymbolInfo(member).Symbol is IFieldSymbol { IsStatic: false } field &&
            IsAddressableField(field) &&
            field.ContainingType.IsValueType)
        {
            hasFieldPath = true;
            current = UnwrapByRefExpression(member.Expression);
        }
        return current;
    }

    private bool IsAddressableReadOnlyByRefArgument(SemanticModel model, IParameterSymbol parameter, ExpressionSyntax expression)
    {
        if (!model.GetConversion(expression).IsIdentity)
            return false;

        ExpressionSyntax root = UnwrapValueTypeFieldRoot(model, expression, out bool hasFieldPath);
        return root switch
        {
            IdentifierNameSyntax => model.GetSymbolInfo(root).Symbol switch
            {
                ILocalSymbol { IsConst: false } => true,
                IParameterSymbol => true,
                IFieldSymbol field => IsAddressableField(field),
                _ => false
            },
            ThisExpressionSyntax or BaseExpressionSyntax => hasFieldPath,
            MemberAccessExpressionSyntax => model.GetSymbolInfo(root).Symbol is IFieldSymbol field &&
                IsAddressableField(field),
            ElementAccessExpressionSyntax elementAccess => IsAddressableArrayElement(model, elementAccess),
            _ => false
        };
    }

    private bool IsAddressableArrayElement(SemanticModel model, ElementAccessExpressionSyntax elementAccess)
    {
        if (model.GetSymbolInfo(elementAccess).Symbol is IPropertySymbol)
            return false;

        ITypeSymbol? receiverType = model.GetTypeInfo(elementAccess.Expression).Type;
        if (receiverType is null || ResolveTypeParameters(model, receiverType) is not IArrayTypeSymbol arrayType)
            return false;

        if (elementAccess.ArgumentList.Arguments.Count != arrayType.Rank)
            return false;

        foreach (ArgumentSyntax argument in elementAccess.ArgumentList.Arguments)
        {
            TypeInfo indexType = model.GetTypeInfo(argument.Expression);
            if ((indexType.ConvertedType ?? indexType.Type)?.ToDisplayString() == "System.Range")
                return false;
        }

        return true;
    }

    private static bool IsAddressableField(IFieldSymbol field)
        => !field.IsConst &&
           (!field.IsStatic
               ? !field.ContainingType.DeclaringSyntaxReferences.IsEmpty || field.ContainingType.IsTupleType
               : !field.ContainingType.DeclaringSyntaxReferences.IsEmpty);

    private void ProcessReadOnlyByRefDefaultValue(IParameterSymbol parameter)
    {
        AddInstruction(OpCode.PUSHNULL);
        AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
        PushParameterDefaultValue(parameter);
        EmitCalleeByRefValueStore(parameter, duplicateOnStack: false);
    }

    private void ProcessReadOnlyByRefRValue(SemanticModel model, IParameterSymbol parameter, ExpressionSyntax expression)
    {
        ConvertExpression(model, expression);
        AddInstruction(OpCode.PUSHNULL);
        AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
        EmitCalleeByRefValueStore(parameter, duplicateOnStack: false);
    }

    private Action CaptureByRefArgument(SemanticModel model, IMethodSymbol methodSymbol, IParameterSymbol parameter, SyntaxNode argument)
    {
        ExpressionSyntax expression = ExtractExpression(argument);
        if (IsReadOnlyByRef(parameter.RefKind) && !IsAddressableReadOnlyByRefArgument(model, parameter, expression))
        {
            ConvertExpression(model, expression);
            byte valueSlot = AddAnonymousVariable();
            AccessSlot(OpCode.STLOC, valueSlot);
            return () =>
            {
                AddInstruction(OpCode.PUSHNULL);
                AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
                AccessSlot(OpCode.LDLOC, valueSlot);
                EmitCalleeByRefValueStore(parameter, duplicateOnStack: false);
            };
        }

        UnwrapValueTypeFieldPath(model, expression, out ExpressionSyntax rootExpr, out int[] structFieldOffsets);

        if (IsReadOnlyByRef(parameter.RefKind) &&
            rootExpr is ElementAccessExpressionSyntax elementAccess &&
            IsAddressableArrayElement(model, elementAccess))
        {
            // Capture the innermost array container and final index in left-to-right order
            // so later arguments cannot redirect the array or mutate indices, and probe bounds immediately.
            EmitByRefArrayElementCapture(model, elementAccess, out byte arraySlot, out byte indexSlot, probeElement: true, structFieldOffsets);

            return () => ProcessByRefArrayElement(model, parameter, elementAccess,
                structFieldOffsets, arraySlot, indexSlot);
        }

        if (rootExpr is ThisExpressionSyntax or BaseExpressionSyntax && structFieldOffsets.Length > 0)
        {
            byte thisSlot = AddAnonymousVariable();
            AddInstruction(OpCode.LDARG0);
            AddInstruction(OpCode.DUP);
            AccessSlot(OpCode.STLOC, thisSlot);
            foreach (int offset in structFieldOffsets)
            {
                Push(offset);
                AddInstruction(OpCode.PICKITEM);
            }
            AddInstruction(OpCode.DROP);

            int firstOffset = structFieldOffsets[0];
            int[] extraOffsets = structFieldOffsets.Length > 1 ? structFieldOffsets[1..] : [];
            return () => ProcessByRefCapturedContainerPath(
                parameter,
                () => AccessSlot(OpCode.LDLOC, thisSlot),
                () => Push(firstOffset),
                extraOffsets,
                parameter.RefKind != RefKind.Out);
        }

        // Locals, parameters, ref locals, and static fields have stable locations. Delay their inbound
        // values until every argument has run; later arguments can change those values.
        if (model.GetSymbolInfo(rootExpr).Symbol is not IFieldSymbol { IsStatic: false } field)
            return () => ProcessByRefArgument(model, methodSymbol, parameter, argument);

        // An instance field's location includes its receiver. Capture it now so that
        // later arguments cannot redirect the reference by replacing that receiver.
        // The enclosing call scope keeps this slot alive through writeback.
        byte instanceSlot = AddAnonymousVariable();
        if (rootExpr is MemberAccessExpressionSyntax member)
            ConvertExpression(model, member.Expression);
        else
            AddInstruction(OpCode.LDARG0);
        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, instanceSlot);
        Push(GetInstanceFieldIndex(field));
        AddInstruction(OpCode.PICKITEM);
        foreach (int offset in structFieldOffsets)
        {
            Push(offset);
            AddInstruction(OpCode.PICKITEM);
        }
        AddInstruction(OpCode.DROP);

        if (structFieldOffsets.Length > 0)
        {
            int fieldOffset = GetInstanceFieldIndex(field);
            return () => ProcessByRefCapturedContainerPath(
                parameter,
                () => AccessSlot(OpCode.LDLOC, instanceSlot),
                () => Push(fieldOffset),
                structFieldOffsets,
                parameter.RefKind != RefKind.Out);
        }

        return () => ProcessByRefField(model, parameter, field, parameter.RefKind != RefKind.Out,
            instanceExpression: null, argument, instanceSlot, capturedInstanceSlotIsLocal: true);
    }

    private void ProcessByRefArgument(SemanticModel model, IMethodSymbol methodSymbol, IParameterSymbol parameter, SyntaxNode argument)
    {
        bool isReadOnly = IsReadOnlyByRef(parameter.RefKind);
        bool isRef = parameter.RefKind == RefKind.Ref || isReadOnly;
        bool isOut = parameter.RefKind == RefKind.Out;
        if (!isRef && !isOut)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Parameter '{parameter.Name}' is not by-ref.");

        if (!isReadOnly)
        {
            if (argument is not ArgumentSyntax argumentSyntax)
                throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Argument for parameter '{parameter.Name}' must use the '{(isRef ? "ref" : "out")}' keyword.");

            SyntaxKind expectedKeyword = isRef ? SyntaxKind.RefKeyword : SyntaxKind.OutKeyword;
            if (!argumentSyntax.RefKindKeyword.IsKind(expectedKeyword))
                throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Argument for parameter '{parameter.Name}' must use the '{expectedKeyword.ToString().ToLowerInvariant()}' keyword.");
        }

        ExpressionSyntax expression = ExtractExpression(argument);
        if (isReadOnly && !IsAddressableReadOnlyByRefArgument(model, parameter, expression))
        {
            ProcessReadOnlyByRefRValue(model, parameter, expression);
            return;
        }

        ExpressionSyntax unwrapped = UnwrapParentheses(expression);
        if (unwrapped is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax designation })
        {
            if (!isOut)
                throw CompilationException.UnsupportedSyntax(argument, $"ref parameters cannot use declaration expressions. Use an existing variable instead.");
            ProcessByRefDeclaration(model, methodSymbol, parameter, designation);
            return;
        }

        UnwrapValueTypeFieldPath(model, unwrapped, out ExpressionSyntax rootExpr, out int[] structFieldOffsets);
        switch (rootExpr)
        {
            case IdentifierNameSyntax identifierName:
                ProcessByRefIdentifier(model, parameter, identifierName, isRef, structFieldOffsets);
                break;
            case MemberAccessExpressionSyntax memberAccess:
                ProcessByRefMemberAccess(model, parameter, memberAccess, isRef, structFieldOffsets);
                break;
            case ElementAccessExpressionSyntax elementAccess when isReadOnly && IsAddressableArrayElement(model, elementAccess):
                ProcessByRefArrayElement(model, parameter, elementAccess, structFieldOffsets);
                break;
            case ThisExpressionSyntax or BaseExpressionSyntax when structFieldOffsets.Length > 0:
                ProcessByRefThisStructFieldPath(parameter, structFieldOffsets, isRef);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(argument, $"Unsupported by-ref argument syntax '{argument.GetType().Name}'. Use 'out var variable', 'out existingVariable', or 'ref existingVariable'.");
        }
    }

    private void EmitPackByRefBindingFromContainer(
        Action emitContainer,
        Action emitFirstKey,
        int[] extraFieldOffsets,
        IParameterSymbol parameter)
    {
        for (int i = extraFieldOffsets.Length - 1; i >= 0; i--)
            Push(extraFieldOffsets[i]);
        emitFirstKey();
        emitContainer();
        Push(extraFieldOffsets.Length + 2);
        AddInstruction(OpCode.PACK);
        AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
    }

    private void EmitPackByRefBindingFromSlotRoot(int[] fieldOffsets, IParameterSymbol parameter)
    {
        for (int i = fieldOffsets.Length - 1; i >= 0; i--)
            Push(fieldOffsets[i]);
        AddInstruction(OpCode.PUSHT);
        Push(fieldOffsets.Length + 1);
        AddInstruction(OpCode.PACK);
        AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
    }

    private void EmitExtendByRefBinding(byte baseBindingSlot, int[] fieldOffsets, IParameterSymbol parameter)
    {
        JumpTarget nullBase = new();
        JumpTarget done = new();
        AccessSlot(OpCode.LDLOC, baseBindingSlot);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIF_L, nullBase);

        for (int i = fieldOffsets.Length - 1; i >= 0; i--)
            Push(fieldOffsets[i]);
        AccessSlot(OpCode.LDLOC, baseBindingSlot);
        AddInstruction(OpCode.UNPACK);
        Push(fieldOffsets.Length);
        AddInstruction(OpCode.ADD);
        AddInstruction(OpCode.PACK);
        Jump(OpCode.JMP_L, done);

        nullBase.Instruction = Push(fieldOffsets[^1]);
        for (int i = fieldOffsets.Length - 2; i >= 0; i--)
            Push(fieldOffsets[i]);
        AddInstruction(OpCode.PUSHT);
        Push(fieldOffsets.Length + 1);
        AddInstruction(OpCode.PACK);

        done.Instruction = AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
    }

    private void ProcessByRefCapturedContainerPath(
        IParameterSymbol parameter,
        Action emitContainer,
        Action emitFirstKey,
        int[] extraFieldOffsets,
        bool isRef)
    {
        EmitPackByRefBindingFromContainer(emitContainer, emitFirstKey, extraFieldOffsets, parameter);

        if (isRef)
        {
            emitContainer();
            emitFirstKey();
            AddInstruction(OpCode.PICKITEM);
            foreach (int offset in extraFieldOffsets)
            {
                Push(offset);
                AddInstruction(OpCode.PICKITEM);
            }
        }
        else
        {
            AddInstruction(OpCode.PUSHNULL);
        }

        EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
    }

    private void ProcessByRefThisStructFieldPath(IParameterSymbol parameter, int[] fieldOffsets, bool isRef)
    {
        byte thisSlot = AddAnonymousVariable();
        AddInstruction(OpCode.LDARG0);
        AccessSlot(OpCode.STLOC, thisSlot);
        int[] extraOffsets = fieldOffsets.Length > 1 ? fieldOffsets[1..] : [];
        ProcessByRefCapturedContainerPath(
            parameter,
            () => AccessSlot(OpCode.LDLOC, thisSlot),
            () => Push(fieldOffsets[0]),
            extraOffsets,
            isRef);
        RemoveAnonymousVariable(thisSlot);
    }

    private void EmitByRefArrayElementCapture(
        SemanticModel model,
        ElementAccessExpressionSyntax elementAccess,
        out byte arraySlot,
        out byte indexSlot,
        bool probeElement,
        int[]? extraFieldOffsets = null)
    {
        SeparatedSyntaxList<ArgumentSyntax> arguments = elementAccess.ArgumentList.Arguments;
        ConvertExpression(model, elementAccess.Expression);
        if (arguments.Count > 1)
            EmitArrayDimensionNavigation(model, arguments, arguments.Count - 1);

        arraySlot = AddAnonymousVariable();
        AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.STLOC, arraySlot);

        ConvertExpression(model, arguments[^1].Expression);
        indexSlot = AddAnonymousVariable();
        if (probeElement)
        {
            AddInstruction(OpCode.DUP);
            AccessSlot(OpCode.STLOC, indexSlot);
            AddInstruction(OpCode.PICKITEM);
            if (extraFieldOffsets is { Length: > 0 })
            {
                foreach (int offset in extraFieldOffsets)
                {
                    Push(offset);
                    AddInstruction(OpCode.PICKITEM);
                }
            }
            AddInstruction(OpCode.DROP);
        }
        else
        {
            AccessSlot(OpCode.STLOC, indexSlot);
            AddInstruction(OpCode.DROP);
        }
    }

    private void ProcessByRefArrayElement(
        SemanticModel model,
        IParameterSymbol parameter,
        ElementAccessExpressionSyntax elementAccess,
        int[] fieldOffsets,
        byte? capturedArraySlot = null,
        byte? capturedIndexSlot = null)
    {
        byte arraySlot;
        byte indexSlot;
        if (capturedArraySlot is byte existingArraySlot && capturedIndexSlot is byte existingIndexSlot)
        {
            arraySlot = existingArraySlot;
            indexSlot = existingIndexSlot;
        }
        else
        {
            EmitByRefArrayElementCapture(model, elementAccess, out arraySlot, out indexSlot, probeElement: false);
        }

        ProcessByRefCapturedContainerPath(
            parameter,
            () => AccessSlot(OpCode.LDLOC, arraySlot),
            () => AccessSlot(OpCode.LDLOC, indexSlot),
            fieldOffsets,
            isRef: true);

        if (capturedArraySlot is null)
        {
            RemoveAnonymousVariable(indexSlot);
            RemoveAnonymousVariable(arraySlot);
        }
    }

    private void ProcessByRefDeclaration(SemanticModel model, IMethodSymbol methodSymbol, IParameterSymbol parameter, SingleVariableDesignationSyntax designation)
    {
        var local = (ILocalSymbol)model.GetDeclaredSymbol(designation)!;
        if (_blockSymbols.Count > 0 && !_localVariables.ContainsKey(local))
            AddLocalVariable(local);
        ProcessOutSymbol(parameter, local);
        PushDefault(local.Type);
        AddInstruction(OpCode.DUP);
        StLocSlot(local); // initialize the local variable with default value
    }

    private void ProcessByRefRefBinding(IParameterSymbol parameter, RefBinding binding, int[] extraOffsets, bool isRef)
    {
        int[] combinedOffsets = CombineFieldPaths(binding.FieldPath, extraOffsets);
        switch (binding.Kind)
        {
            case RefBindingKind.LocalSlot:
                ProcessByRefLocalSymbol(parameter, binding.LocalSymbol!, isRef, combinedOffsets);
                break;
            case RefBindingKind.Parameter:
                ProcessByRefParameterSymbol(parameter, binding.ParameterSymbol!, isRef, combinedOffsets);
                break;
            case RefBindingKind.StaticField:
                ProcessByRefStaticField(parameter, binding.StaticFieldSymbol!, isRef, combinedOffsets);
                break;
            case RefBindingKind.InstanceField:
                ProcessByRefCapturedContainerPath(
                    parameter,
                    () => AccessSlot(OpCode.LDLOC, binding.InstanceSlot),
                    () => Push(binding.FieldIndex),
                    combinedOffsets,
                    isRef);
                break;
            case RefBindingKind.ArrayElement:
                ProcessByRefCapturedContainerPath(
                    parameter,
                    () => AccessSlot(OpCode.LDLOC, binding.ArraySlot),
                    () => AccessSlot(OpCode.LDLOC, binding.IndexSlot),
                    combinedOffsets,
                    isRef);
                break;
            default:
                throw new CompilationException(Symbol, DiagnosticId.SyntaxNotSupported, $"Unsupported ref binding kind '{binding.Kind}'.");
        }
    }

    private void ProcessByRefLocalSymbol(IParameterSymbol parameter, ILocalSymbol local, bool isRef, int[] fieldOffsets)
    {
        if (IsLambdaCaptured(local) && _context.TryGetCapturedStaticField(local, out byte localSlot))
            RecordByRefParameterSource(parameter, localSlot, isForwardedInPlace: false);

        if (fieldOffsets.Length > 0)
        {
            LdLocSlot(local);
            ProcessOutSymbol(parameter, local);
            EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
            EmitPackByRefBindingFromSlotRoot(fieldOffsets, parameter);
            return;
        }

        if (isRef)
            LdLocSlot(local);
        else
            PushDefault(local.Type);
        bool skipLocalStore = ProcessOutSymbol(parameter, local) && !isRef;
        if (!skipLocalStore)
            EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
    }

    private void ProcessByRefParameterSymbol(IParameterSymbol parameter, IParameterSymbol param, bool isRef, int[] fieldOffsets)
    {
        if (_byRefInstanceBindingSlots.TryGetValue(param, out var bindingInfo))
        {
            byte sourceSlot = _context.GetOrAddCapturedStaticField(bindingInfo.Parameter);
            bool isForwardedInPlace = fieldOffsets.Length == 0 &&
                _byRefCallSiteScopes.Count > 0 &&
                _byRefCallSiteScopes.Peek() is { CalleeSymbol: { } calleeSymbol } &&
                SharesByRefParameterChain(Symbol, calleeSymbol) &&
                _context.GetOrAddCapturedStaticField(parameter) == sourceSlot;
            RecordByRefParameterSource(parameter, sourceSlot, isForwardedInPlace);

            if (fieldOffsets.Length > 0)
            {
                AccessSlot(OpCode.LDSFLD, sourceSlot);
                ProcessOutSymbol(parameter, param);
                EmitExtendByRefBinding(bindingInfo.Slot, fieldOffsets, parameter);
                EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
                return;
            }

            AccessSlot(OpCode.LDSFLD, sourceSlot);
            bool skipBoundParamStore = ProcessOutSymbol(parameter, param) && !isRef;
            AccessSlot(OpCode.LDLOC, bindingInfo.Slot);
            AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
            if (!skipBoundParamStore)
                EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
            return;
        }

        if (IsLambdaCaptured(param) && _context.TryGetCapturedStaticField(param, out byte paramSlot))
            RecordByRefParameterSource(parameter, paramSlot, isForwardedInPlace: false);

        if (fieldOffsets.Length > 0)
        {
            LdArgSlot(param);
            ProcessOutSymbol(parameter, param);
            EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
            EmitPackByRefBindingFromSlotRoot(fieldOffsets, parameter);
            return;
        }

        if (isRef)
            LdArgSlot(param);
        else
            PushDefault(param.Type);
        bool skipParamStore = ProcessOutSymbol(parameter, param) && !isRef;
        if (!skipParamStore)
            EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
    }

    private void ProcessByRefStaticField(IParameterSymbol parameter, IFieldSymbol field, bool isRef, int[] fieldOffsets)
    {
        field = ResolveFieldSymbol(field);
        byte fieldIndex = _context.AddStaticField(field);
        RecordByRefParameterSource(parameter, fieldIndex, isForwardedInPlace: false);
        if (_context.IsBoxedStaticField(field))
        {
            // Keep the box as the binding root even when a ref local adds a struct field path.
            ProcessByRefCapturedContainerPath(parameter,
                () => AccessSlot(OpCode.LDSFLD, fieldIndex), () => Push(0), fieldOffsets, isRef);
            if (fieldOffsets.Length == 0)
                AddOutStaticFieldSyncTarget(parameter, new CompilationContext.OutSyncTarget(field));
            return;
        }
        if (fieldOffsets.Length > 0)
        {
            ProcessOutSymbol(parameter, field);
            EmitPackByRefBindingFromSlotRoot(fieldOffsets, parameter);
            AddInstruction(OpCode.PUSHNULL);
            return;
        }

        if (isRef)
            AccessSlot(OpCode.LDSFLD, fieldIndex);
        else
            PushDefault(field.Type);
        bool skipInitialStore = ProcessOutSymbol(parameter, field) && !isRef;
        if (!skipInitialStore)
        {
            byte canonicalSlot = _context.GetOrAddCapturedStaticField(parameter);
            EmitCalleeByRefValueStore(canonicalSlot, canonicalSlot, duplicateOnStack: true);
            EmitRegularByRefMirrorStore(fieldIndex);
        }
    }

    private void ProcessByRefInstanceFieldWithPath(SemanticModel model, IParameterSymbol parameter, IFieldSymbol field, bool isRef, ExpressionSyntax? instanceExpression, int[] fieldOffsets)
    {
        byte instanceSlot = AddAnonymousVariable();
        if (instanceExpression is null)
            AddInstruction(OpCode.LDARG0);
        else
            ConvertExpression(model, instanceExpression);
        AccessSlot(OpCode.STLOC, instanceSlot);

        int fieldOffset = GetInstanceFieldIndex(field);
        ProcessByRefCapturedContainerPath(
            parameter,
            () => AccessSlot(OpCode.LDLOC, instanceSlot),
            () => Push(fieldOffset),
            fieldOffsets,
            isRef);
        RemoveAnonymousVariable(instanceSlot);
    }

    private void ProcessByRefIdentifier(SemanticModel model, IParameterSymbol parameter, IdentifierNameSyntax identifierName, bool isRef, int[] fieldOffsets)
    {
        var symbol = model.GetSymbolInfo(identifierName).Symbol!;
        switch (symbol)
        {
            case ILocalSymbol local:
                if (TryGetRefBinding(local, out RefBinding refBinding))
                {
                    ProcessByRefRefBinding(parameter, refBinding, fieldOffsets, isRef);
                    return;
                }
                ProcessByRefLocalSymbol(parameter, local, isRef, fieldOffsets);
                break;
            case IParameterSymbol param:
                ProcessByRefParameterSymbol(parameter, param, isRef, fieldOffsets);
                break;
            case IFieldSymbol field:
                if (field.IsStatic)
                    ProcessByRefStaticField(parameter, field, isRef, fieldOffsets);
                else if (fieldOffsets.Length > 0)
                    ProcessByRefInstanceFieldWithPath(model, parameter, field, isRef, instanceExpression: null, fieldOffsets);
                else
                    ProcessByRefField(model, parameter, field, isRef, instanceExpression: null, identifierName);
                break;
            case IDiscardSymbol when fieldOffsets.Length == 0:
                if (isRef)
                    throw CompilationException.UnsupportedSyntax(identifierName, $"ref arguments cannot target discards.");
                ProcessOutSymbol(parameter, parameter);
                PushDefault(parameter.Type);
                EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(identifierName, $"Unsupported identifier '{identifierName.Identifier.ValueText}' in out parameter. Use a variable name or discard ('_').");
        }
    }

    private void ProcessByRefMemberAccess(SemanticModel model, IParameterSymbol parameter, MemberAccessExpressionSyntax memberAccess, bool isRef, int[] fieldOffsets)
    {
        var symbol = model.GetSymbolInfo(memberAccess).Symbol!;
        switch (symbol)
        {
            case IFieldSymbol field:
                if (field.IsStatic)
                    ProcessByRefStaticField(parameter, field, isRef, fieldOffsets);
                else if (fieldOffsets.Length > 0)
                    ProcessByRefInstanceFieldWithPath(model, parameter, field, isRef, memberAccess.Expression, fieldOffsets);
                else
                    ProcessByRefField(model, parameter, field, isRef, memberAccess.Expression, memberAccess);
                break;
            default:
                throw CompilationException.UnsupportedSyntax(memberAccess, $"Unsupported member access '{memberAccess}' in out parameter. Only fields are supported.");
        }
    }

    private void ProcessByRefField(SemanticModel model, IParameterSymbol parameter, IFieldSymbol field, bool isRef, ExpressionSyntax? instanceExpression, SyntaxNode syntaxNode, byte? capturedInstanceSlot = null, bool capturedInstanceSlotIsLocal = false)
    {
        byte instanceSlot = capturedInstanceSlot ?? _context.AddAnonymousStaticField();
        if (capturedInstanceSlot is null)
        {
            if (instanceExpression is null)
                AddInstruction(OpCode.LDARG0);
            else
                ConvertExpression(model, instanceExpression);
            AccessSlot(OpCode.STSFLD, instanceSlot);
        }

        if (isRef)
        {
            AccessSlot(capturedInstanceSlotIsLocal ? OpCode.LDLOC : OpCode.LDSFLD, instanceSlot);
            int fieldOffset = GetInstanceFieldIndex(field);
            Push(fieldOffset);
            AddInstruction(OpCode.PICKITEM);
        }
        else
        {
            PushDefault(field.Type);
        }

        ExpressionSyntax? receiverExpression = instanceExpression ?? syntaxNode switch
        {
            MemberAccessExpressionSyntax member => member.Expression,
            ArgumentSyntax { Expression: var argExpr } when UnwrapParentheses(argExpr) is MemberAccessExpressionSyntax member => member.Expression,
            _ => null,
        };
        bool usesImplicitThis = receiverExpression is null && syntaxNode switch
        {
            IdentifierNameSyntax => true,
            ArgumentSyntax { Expression: var argExpr } => UnwrapParentheses(argExpr) is IdentifierNameSyntax,
            _ => false,
        };
        bool hasStableReceiver = TryGetStableReceiver(model, receiverExpression, usesImplicitThis,
            out ISymbol? receiverSymbol, out bool isThisReceiver);
        ProcessOutSymbol(parameter, field, instanceSlot, capturedInstanceSlotIsLocal,
            hasStableReceiver ? receiverSymbol : null, hasStableReceiver && isThisReceiver);
        if (!_context.TryGetCapturedStaticField(field, out var fieldStorageIndex))
            fieldStorageIndex = _context.GetOrAddCapturedStaticField(field);
        EmitCalleeByRefValueStore(parameter, duplicateOnStack: true);
        EmitRegularByRefMirrorStore(fieldStorageIndex);
    }

    private static bool TryGetStableReceiver(SemanticModel model, ExpressionSyntax? receiver,
        bool usesImplicitThis, out ISymbol? receiverSymbol, out bool isThisReceiver)
    {
        while (receiver is ParenthesizedExpressionSyntax parenthesized)
            receiver = parenthesized.Expression;

        if (usesImplicitThis || receiver is ThisExpressionSyntax or BaseExpressionSyntax)
        {
            receiverSymbol = null;
            isThisReceiver = true;
            return true;
        }

        receiverSymbol = receiver is IdentifierNameSyntax identifier
            ? model.GetSymbolInfo(identifier).Symbol
            : null;
        isThisReceiver = false;
        return receiverSymbol is ILocalSymbol or IParameterSymbol or IFieldSymbol;
    }

    private bool TryShareByRefAlias(IParameterSymbol parameter, ISymbol symbol,
        out IParameterSymbol? existingAlias, ISymbol? receiverSymbol = null, bool isThisReceiver = false)
    {
        existingAlias = null;
        if (symbol is not ILocalSymbol and not IParameterSymbol and not IFieldSymbol)
            return false;

        if (symbol is IFieldSymbol { IsStatic: false } && receiverSymbol is null && !isThisReceiver)
            return false;

        var scope = _byRefAliasScopes.Peek();
        ByRefAliasLocation location = new(symbol, receiverSymbol, isThisReceiver);
        if (scope.TryGetValue(location, out IParameterSymbol? alias))
        {
            existingAlias = alias;
            byte index = GetCalleeByRefSlot(alias);
            byte original = _context.GetOrAddCapturedStaticField(parameter);
            if (original != index)
                _byRefAliasParameters.Peek()[parameter] = (original, index);
            return true;
        }

        scope.Add(location, parameter);
        return false;
    }

    private bool ProcessOutSymbol(IParameterSymbol parameter, ISymbol symbol, byte? instanceSlot = null,
        bool instanceSlotIsLocal = false, ISymbol? receiverSymbol = null, bool isThisReceiver = false)
    {
        if (symbol is IFieldSymbol { IsStatic: true } staticField)
            symbol = ResolveFieldSymbol(staticField);

        if (TryShareByRefAlias(parameter, symbol, out IParameterSymbol? existingAlias, receiverSymbol, isThisReceiver))
        {
            if (symbol is IFieldSymbol aliasedField)
            {
                if (!aliasedField.IsStatic && instanceSlot is not null)
                    BindByRefInstanceField(parameter, aliasedField, instanceSlot.Value, instanceSlotIsLocal);
                if (aliasedField.IsStatic || instanceSlot is not null)
                    AddOutStaticFieldSyncTarget(parameter, new CompilationContext.OutSyncTarget(aliasedField, instanceSlot, instanceSlotIsLocal));
            }
            else if (existingAlias is not null &&
                IsReadOnlyByRef(existingAlias.RefKind) &&
                !IsReadOnlyByRef(parameter.RefKind) &&
                symbol is ILocalSymbol or IParameterSymbol)
                AddOutStaticFieldSyncTarget(existingAlias, new CompilationContext.OutSyncTarget(symbol));
            return existingAlias is not null && existingAlias.RefKind != RefKind.Out;
        }

        if (symbol is IFieldSymbol fieldSymbol)
        {
            ProcessOutFieldSymbol(parameter, fieldSymbol, instanceSlot, instanceSlotIsLocal);
            return false;
        }

        if (parameter.RefKind == RefKind.Out)
        {
            if (!_context.TryGetCapturedStaticField(parameter, out var outParameterIndex))
                outParameterIndex = _context.GetOrAddCapturedStaticField(parameter);
            if (!_context.TryGetCapturedStaticField(symbol, out var outSymbolIndex))
                outSymbolIndex = _context.GetOrAddCapturedStaticField(symbol);

            // Out arguments do not need an inbound value from the target symbol. Keeping each target in
            // its own captured slot prevents sequential out declarations from aliasing each other.
            if (outParameterIndex != outSymbolIndex)
                AddOutStaticFieldSyncTarget(parameter, new CompilationContext.OutSyncTarget(symbol));
            return false;
        }

        bool parameterCaptured = _context.TryGetCapturedStaticField(parameter, out var parameterIndex);
        bool symbolCaptured = _context.TryGetCapturedStaticField(symbol, out var symbolIndex);

        if (IsLambdaCaptured(symbol) && symbolCaptured)
        {
            if (!parameterCaptured)
                parameterIndex = _context.GetOrAddCapturedStaticField(parameter);
            if (parameterIndex != symbolIndex)
                _byRefAliasParameters.Peek()[parameter] = (parameterIndex, symbolIndex);
            return false;
        }

        if (parameterCaptured && !symbolCaptured)
        {
            if (!IsReadOnlyByRef(parameter.RefKind))
                _context.AssociateCapturedStaticField(symbol, parameterIndex);
        }
        else if (!parameterCaptured && symbolCaptured)
        {
            _context.AssociateCapturedStaticField(parameter, symbolIndex);
        }
        else if (parameterCaptured && symbolCaptured && parameterIndex != symbolIndex)
        {
            if (!IsReadOnlyByRef(parameter.RefKind))
                AddOutStaticFieldSyncTarget(parameter, new CompilationContext.OutSyncTarget(symbol));
        }
        else if (!parameterCaptured && !symbolCaptured)
        {
            var index = _context.GetOrAddCapturedStaticField(symbol);
            _context.AssociateCapturedStaticField(parameter, index);
        }
        return false;
    }

    private void ProcessOutFieldSymbol(IParameterSymbol parameter, IFieldSymbol field, byte? instanceSlot, bool instanceSlotIsLocal = false)
    {
        if (field.IsStatic)
            field = ResolveFieldSymbol(field);
        bool parameterCaptured = _context.TryGetCapturedStaticField(parameter, out var parameterIndex);
        byte fieldIndex = field.IsStatic
            ? _context.AddStaticField(field)
            : _context.GetOrAddCapturedStaticField(field);

        if (field.IsStatic)
            _context.AssociateCapturedStaticField(field, fieldIndex);

        if (!parameterCaptured)
            parameterIndex = _context.GetOrAddCapturedStaticField(parameter);

        if (!field.IsStatic)
        {
            if (instanceSlot is null)
                throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Missing instance context for field '{field.Name}' in by-ref binding.");
            BindByRefInstanceField(parameter, field, instanceSlot.Value, instanceSlotIsLocal);
            AddOutStaticFieldSyncTarget(parameter, new CompilationContext.OutSyncTarget(field, instanceSlot, instanceSlotIsLocal));
            return;
        }

        if (parameterIndex != fieldIndex)
        {
            // A static field passed by ref must remain the same storage location
            // throughout the call. Delayed writeback would erase direct writes to
            // the field made by the callee (or one of its callees). Call sites
            // that cannot dispatch to an aliased clone (delegates, built-in
            // TryParse) still need the sync target so writes are copied back.
            _byRefAliasParameters.Peek()[parameter] = (parameterIndex, fieldIndex);
            AddOutStaticFieldSyncTarget(parameter, new CompilationContext.OutSyncTarget(field));
        }
    }

    private void BindByRefInstanceField(IParameterSymbol parameter, IFieldSymbol field, byte instanceSlot, bool instanceSlotIsLocal)
    {
        EmitPackByRefBindingFromContainer(
            () => AccessSlot(instanceSlotIsLocal ? OpCode.LDLOC : OpCode.LDSFLD, instanceSlot),
            () => Push(GetInstanceFieldIndex(field)),
            [],
            parameter);
    }

    private void StoreOutFieldValue(IFieldSymbol field, byte? instanceSlot, bool instanceSlotIsLocal = false)
    {
        if (field.IsStatic)
        {
            StoreStaticField(field);
            return;
        }

        if (instanceSlot is null)
            throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Missing instance context for field '{field.Name}' in out argument synchronization.");

        AccessSlot(instanceSlotIsLocal ? OpCode.LDLOC : OpCode.LDSFLD, instanceSlot.Value);
        int fieldOffset = GetInstanceFieldIndex(field);
        Push(fieldOffset);
        AddInstruction(OpCode.ROT);
        AddInstruction(OpCode.SETITEM);
    }

    private void HandleConstructorDuplication(bool instanceOnStack, CallingConvention methodCallingConvention, IMethodSymbol symbol)
    {
        if (instanceOnStack && methodCallingConvention != CallingConvention.Cdecl && symbol.MethodKind == MethodKind.Constructor)
            AddInstruction(OpCode.DUP);
    }

    private void HandleInstanceExpression(SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression,
                                        CallingConvention methodCallingConvention, bool beforeArguments)
    {
        // A virtual call always needs a receiver, even for a method that takes no `this`
        // argument: CallVirtual reads the vtable from it before dropping it.
        if (!NeedInstanceConstructor(symbol) && !symbol.IsVirtualMethod()) return;

        bool shouldConvert = beforeArguments ? (methodCallingConvention != CallingConvention.Cdecl)
                                             : (methodCallingConvention == CallingConvention.Cdecl);

        if (shouldConvert)
            ConvertInstanceExpression(model, instanceExpression, symbol);
    }

    private static ExpressionSyntax? TryGetConditionalAccessReceiver(SyntaxNode binding)
    {
        SyntaxNode current = binding;
        while (current.Parent is not null)
        {
            switch (current.Parent)
            {
                case ConditionalAccessExpressionSyntax conditional when ReferenceEquals(conditional.WhenNotNull, current):
                    return conditional.Expression;
                case ConditionalAccessExpressionSyntax conditional when ReferenceEquals(conditional.Expression, current):
                case InvocationExpressionSyntax invocation when ReferenceEquals(invocation.Expression, current):
                case MemberAccessExpressionSyntax memberAccess when ReferenceEquals(memberAccess.Expression, current):
                case ElementAccessExpressionSyntax elementAccess when ReferenceEquals(elementAccess.Expression, current):
                case AssignmentExpressionSyntax assignment when ReferenceEquals(assignment.Left, current):
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) && ReferenceEquals(postfix.Operand, current):
                    current = current.Parent;
                    continue;
                default:
                    return null;
            }
        }
        return null;
    }

    private static ITypeSymbol? TryGetConditionalAccessReceiverType(SemanticModel model, SyntaxNode binding)
    {
        ExpressionSyntax? receiver = TryGetConditionalAccessReceiver(binding);
        return receiver is null ? null : model.GetModelForNode(receiver).GetTypeInfo(receiver).Type;
    }

    private INamedTypeSymbol ResolveReceiverStaticType(
        SemanticModel model,
        IMethodSymbol symbol,
        ExpressionSyntax? instanceExpression,
        ITypeSymbol? receiverType = null,
        bool isImplicitThis = false)
    {
        ITypeSymbol? candidateType = receiverType;
        if (candidateType is null && instanceExpression is not null)
            candidateType = model.GetModelForNode(instanceExpression).GetTypeInfo(instanceExpression).Type;

        if (candidateType is INamedTypeSymbol namedReceiver &&
            (SymbolEqualityComparer.Default.Equals(namedReceiver, symbol.ContainingType) ||
             Helper.InheritsFrom(namedReceiver, symbol.ContainingType)))
        {
            return namedReceiver;
        }

        if (isImplicitThis &&
            !Symbol.IsStatic &&
            !symbol.IsStatic &&
            Symbol.ContainingType is INamedTypeSymbol selfType &&
            (SymbolEqualityComparer.Default.Equals(selfType, symbol.ContainingType) ||
             Helper.InheritsFrom(selfType, symbol.ContainingType)))
        {
            return selfType;
        }

        return symbol.ContainingType;
    }

    private void EmitMethodCall(
        SemanticModel model,
        MethodConvert? convert,
        IMethodSymbol symbol,
        ExpressionSyntax? instanceExpression,
        ITypeSymbol? receiverType = null,
        bool isImplicitThis = false)
    {
        Dictionary<byte, byte>? aliases = _byRefAliasParameters.Count > 0 && _byRefAliasParameters.Peek().Count > 0
            ? _byRefAliasParameters.Peek().ToDictionary(p => p.Value.Original, p => p.Value.Alias)
            : null;

        if (_byRefCallSiteScopes.Count > 0 &&
            _byRefCallSiteScopes.Peek() is { } callSiteInfo)
        {
            callSiteInfo.OriginalCallee = convert;
            if (aliases is not null)
            {
                foreach (var kv in aliases)
                    callSiteInfo.CallSiteAliases[kv.Key] = kv.Value;
            }
        }

        if (convert is null)
            CallVirtual(symbol, ResolveReceiverStaticType(model, symbol, instanceExpression, receiverType, isImplicitThis), aliases is null ? -1 : _context.GetOrAddByRefAliasSignature(aliases));
        else if (aliases is not null)
            EmitCall(_context.AddByRefAliasMethod(convert, aliases));
        else
            EmitCall(convert);

        EmitOutStaticFieldSync(symbol.Parameters, skipBoundInstanceParams: !symbol.IsExtern, skipAliasedStaticFields: !symbol.IsExtern);
    }

    // Helper method to get MethodConvert and CallingConvention
    private void RegisterVirtualByRefParameters(IMethodSymbol symbol)
    {
        foreach (IParameterSymbol parameter in symbol.Parameters)
        {
            if (IsByRef(parameter.RefKind))
                _context.GetOrAddCapturedStaticField(parameter);
        }
    }

    private (MethodConvert? convert, CallingConvention methodCallingConvention) GetMethodConvertAndCallingConvention(SemanticModel model, IMethodSymbol symbol)
    {
        if (symbol.IsVirtualMethod())
        {
            RegisterVirtualByRefParameters(symbol);
            return (null, CallingConvention.Cdecl);
        }

        var convert = _context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol));
        return (convert, convert._callingConvention);
    }

    // Helper method to handle instance on stack
    private void HandleInstanceOnStack(IMethodSymbol symbol, bool instanceOnStack, CallingConvention methodCallingConvention)
    {
        if (!instanceOnStack || methodCallingConvention != CallingConvention.Cdecl)
            return;

        bool isConstructor = symbol.MethodKind == MethodKind.Constructor;

        switch (symbol.Parameters.Length)
        {
            case 0:
                if (isConstructor && NeedInstanceConstructor(symbol))
                    AddInstruction(OpCode.DUP);
                break;
            case 1:
                AddInstruction(isConstructor ? OpCode.OVER : OpCode.SWAP);
                break;
            default:
                Push(symbol.Parameters.Length);
                AddInstruction(isConstructor ? OpCode.PICK : OpCode.ROLL);
                break;
        }
    }

    // Helper method to get MethodConvert and CallingConvention for instance expression
    private (MethodConvert? convert, CallingConvention methodCallingConvention) GetMethodConvertAndCallingConvention(SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression)
    {
        if (symbol.IsVirtualMethod() && instanceExpression is not BaseExpressionSyntax)
        {
            RegisterVirtualByRefParameters(symbol);
            return (null, CallingConvention.Cdecl);
        }

        var convert = symbol.ReducedFrom is null
            ? _context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol))
            : _context.ConvertMethod(model, ResolveMethodTypeArguments(model, symbol.ReducedFrom));
        return (convert, convert._callingConvention);
    }

    // Helper method to convert instance expression
    private void ConvertInstanceExpression(SemanticModel model, ExpressionSyntax? instanceExpression, IMethodSymbol? targetMethod = null)
    {
        if (instanceExpression is null ||
            (!NeedInstanceConstructor(Symbol) && UnwrapIdentityReceiver(model, instanceExpression) is ThisExpressionSyntax))
        {
            // A field-less contract has no `this` argument, whether the receiver is
            // implicit or explicitly written. Materialize its vtable for virtual calls.
            if (!NeedInstanceConstructor(Symbol))
                CreateObject(model, Symbol.ContainingType);
            else
                AddInstruction(OpCode.LDARG0);
        }
        else if (targetMethod is not null &&
            AcceptsFreshByteArrayBufferReceiver(targetMethod) &&
            TryConvertFreshByteArrayCastForByteConsumer(model, instanceExpression, out _))
        {
            return;
        }
        else
        {
            ConvertExpression(model, instanceExpression);
            if (targetMethod is not null &&
                !targetMethod.IsReadOnly &&
                !targetMethod.ContainingType.IsReadOnly &&
                targetMethod.ContainingType.IsStructArray() &&
                IsReadOnlyStructReceiver(model, instanceExpression))
            {
                CopyStructValue(targetMethod.ContainingType);
            }
        }
    }

    private static bool IsReadOnlyStructReceiver(SemanticModel model, ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            IdentifierNameSyntax => model.GetSymbolInfo(expression).Symbol is IParameterSymbol
            {
                RefKind: RefKind.RefReadOnlyParameter or RefKind.In
            },
            MemberAccessExpressionSyntax member =>
                model.GetSymbolInfo(member).Symbol is IFieldSymbol { IsStatic: false } &&
                model.GetTypeInfo(member.Expression).Type?.IsValueType == true &&
                IsReadOnlyStructReceiver(model, member.Expression),
            _ => false
        };
    }

    private static bool AcceptsFreshByteArrayBufferReceiver(IMethodSymbol symbol)
    {
        return symbol.ReducedFrom is { Parameters.Length: > 0 } original
            && AcceptsFreshByteArrayBuffer(original, original.Parameters[0]);
    }

    private static bool AcceptsFreshByteArrayBuffer(IMethodSymbol symbol, IParameterSymbol parameter)
    {
        IMethodSymbol target = symbol.ReducedFrom ?? symbol;
        int ordinal = symbol.ReducedFrom is not null ? parameter.Ordinal + 1 : parameter.Ordinal;
        if (ordinal < 0 || ordinal >= target.Parameters.Length)
            return false;

        if (!HasDeclarativeLowering(target))
            return false;

        if (target.Parameters[ordinal].Type.ToDisplayString() != "Neo.SmartContract.Framework.ByteString")
            return false;

        return target.ContainingType.ToDisplayString() switch
        {
            "Neo.SmartContract.Framework.ByteStringExtension" => target.Name == "Concat",
            "Neo.SmartContract.Framework.Helper" => target.Name == "Concat",
            "Neo.SmartContract.Framework.Services.Storage" => target.Name is "Get" or "Put" or "Delete" or "Find" or "FindWithStart",
            "Neo.SmartContract.Framework.Services.StorageMap" => target.MethodKind != MethodKind.Constructor,
            _ => false
        };
    }

    private void EmitCall(MethodConvert target)
    {
        // Record the static call edge so post-codegen analyses (such as [Safe]-flag
        // verification) can follow the intra-contract call graph.
        _callees.Add(target);
        if (target._inline && !_context.Options.NoInline)
            EmitInlineInstructions(target);
        else
        {
            Instruction call = Jump(OpCode.CALL_L, target._startTarget);
            _directCallTargets[call] = target;
            if (_byRefCallSiteScopes.Count > 0 &&
                _byRefCallSiteScopes.Peek() is { } callInfo &&
                callInfo.OriginalCallee is not null &&
                callInfo.CalleeSymbol is not null &&
                SharesByRefParameterChain(callInfo.CalleeSymbol, target.Symbol))
            {
                callInfo.DirectCallInstruction = call;
            }
        }
    }

    // Helper method to emit inline instructions
    private void EmitInlineInstructions(MethodConvert target)
    {
        foreach (MethodConvert delegateTarget in target._delegateTargets)
            _delegateTargets.Add(delegateTarget);
        for (int i = 0; i < target._instructions.Count - 1; i++)
        {
            Instruction source = target._instructions[i];
            Instruction cloned = AddInstruction(source.Clone());
            if (target._virtualCallInstructions.TryGetValue(source, out var vcall))
                _virtualCallInstructions[cloned] = vcall;
            if (target._pushaTargets.TryGetValue(source, out var pushaTarget))
                _pushaTargets[cloned] = pushaTarget;
            if (target._directCallTargets.TryGetValue(source, out var directTarget))
                _directCallTargets[cloned] = directTarget;
            if (target._delegateCallSignatures.TryGetValue(source, out var delegateSig))
                _delegateCallSignatures[cloned] = delegateSig;
        }
    }

    private static bool HasByRefAliasVariants(IMethodSymbol symbol)
        => symbol.Parameters.Any(p => IsByRef(p.RefKind));

    private void CallVirtual(IMethodSymbol symbol, INamedTypeSymbol receiverType, int byRefAliasIndex = -1)
    {
        if (symbol.ContainingType.TypeKind == TypeKind.Interface)
            throw new CompilationException(symbol.ContainingType, DiagnosticId.InterfaceCall, "Interfaces are not supported.");

        var members = symbol.ContainingType.GetAllMembers().Where(p => !p.IsStatic).ToArray();
        var virtualMethods = members.OfType<IMethodSymbol>().Where(p => p.IsVirtualMethod()).ToArray();

        int index = Array.IndexOf(virtualMethods, symbol);
        if (index < 0)
            throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, $"Virtual method '{symbol.Name}' not found in type '{symbol.ContainingType.Name}'. Ensure the method is properly declared as virtual or override.");

        AddInstruction(OpCode.DUP);
        // The virtual table follows all fields of the runtime type.
        AddInstruction(OpCode.DUP);
        AddInstruction(OpCode.SIZE);
        AddInstruction(OpCode.DEC);
        AddInstruction(OpCode.PICKITEM);
        Push(index);
        AddInstruction(OpCode.PICKITEM);
        if (HasByRefAliasVariants(symbol))
        {
            Push(byRefAliasIndex + 1);
            AddInstruction(OpCode.PICKITEM);
        }
        if (!NeedInstanceConstructor(symbol))
        {
            // The method takes no `this` argument, so the receiver was only needed to read
            // the vtable. Drop it: [receiver, pointer] -> [pointer].
            AddInstruction(OpCode.SWAP);
            AddInstruction(OpCode.DROP);
        }
        Instruction callInstruction = AddInstruction(OpCode.CALLA);
        int argumentCount = symbol.Parameters.Length + (NeedInstanceConstructor(symbol) ? 1 : 0);
        callInstruction.IndirectCallSignature = new IR.IrCallSignature(argumentCount, !symbol.ReturnsVoid);
        var callInfo = (receiverType, index, symbol);
        _virtualCallInstructions[callInstruction] = callInfo;
    }

    private void InvokeMethod(SemanticModel model, IMethodSymbol method, ITypeSymbol? delegateType = null, bool isVTableEntry = false)
    {
        var convert = _context.ConvertMethod(model, ResolveMethodTypeArguments(model, method));
        InvokeMethod(convert, delegateType is null ? null : ResolveTypeParameters(model, delegateType), isVTableEntry);
    }

    private void InvokeMethod(MethodConvert convert, ITypeSymbol? delegateType = null, bool isVTableEntry = false)
    {
        if (delegateType is INamedTypeSymbol { TypeKind: TypeKind.Delegate } type)
        {
            // The call site uses the delegate's Invoke parameter slots. Rebind the
            // target method's captured ref/out slots to those same slots so CALLA
            // writes are visible regardless of which method the delegate holds.
            var aliases = new Dictionary<byte, byte>();
            var parameters = type.DelegateInvokeMethod!.Parameters;
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!IsByRef(parameters[i].RefKind))
                    continue;
                byte source = _context.GetOrAddCapturedStaticField(convert.Symbol.Parameters[i]);
                byte target = _context.GetOrAddCapturedStaticField(parameters[i]);
                if (source != target)
                    aliases[source] = target;
                byte sourceBinding = _context.GetOrAddByRefInstanceBinding(convert.Symbol.Parameters[i]);
                byte targetBinding = _context.GetOrAddByRefInstanceBinding(parameters[i]);
                if (sourceBinding != targetBinding)
                    aliases[sourceBinding] = targetBinding;
            }
            if (aliases.Count > 0)
                convert = _context.AddByRefAliasMethod(convert, aliases);
        }
        Instruction pusha = Jump(OpCode.PUSHA, convert._startTarget);
        if (!isVTableEntry)
        {
            _delegateTargets.Add(convert);
            _pushaTargets[pusha] = convert;
        }
    }
}
