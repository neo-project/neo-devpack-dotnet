// Copyright (C) 2015-2027 The Neo Project.
//
// SlotHelpers.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM.Types;
using OpCode = Neo.VM.OpCode;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    #region Variables

    /// <summary>
    /// Adds a local variable to the method's scope.
    /// </summary>
    /// <remarks>
    /// ILocalSymbols defined by the 'out' parameter will not be processed here
    /// but are considered as static fields.
    /// </remarks>
    /// <param name="symbol">The ILocalSymbol representing the local variable to be added.</param>
    /// <returns>The index of the newly added local variable.</returns>
    private byte AddLocalVariable(ILocalSymbol symbol)
    {
        byte index = GetAvailableVariableSlot();
        _variableSymbols.Add((symbol, index));
        _localVariables.Add(symbol, index);
        if (_localsCount < index + 1)
            _localsCount = index + 1;
        // Expression bodies (methods, properties, lambdas, field initializers) have no enclosing
        // block, so a pattern variable declared there stays in scope until the method ends.
        if (_blockSymbols.Count > 0)
            _blockSymbols.Peek().Add(symbol);
        return index;
    }

    private byte AddAnonymousVariable()
    {
        byte index = GetAvailableVariableSlot();
        _anonymousVariables.Add(index);
        if (_localsCount < index + 1)
            _localsCount = index + 1;
        return index;
    }

    private byte AddPermanentAnonymousVariable()
    {
        // The depth initialization is inserted earlier than this allocation point, so a
        // previously used slot could still be written before the depth is restored.
        RequireByteSizedSlotCount(Symbol, _localsCount + 1, "local slots");
        byte index = (byte)_localsCount;
        _permanentAnonymousVariables.Add(index);
        _localsCount++;
        return index;
    }

    private byte GetAvailableVariableSlot()
    {
        int preferredIndex = _localVariables.Count + _anonymousVariables.Count + _permanentAnonymousVariables.Count;
        RequireByteSizedSlotCount(Symbol, preferredIndex + 1, "local slots");

        Span<bool> occupied = stackalloc bool[byte.MaxValue + 1];
        occupied.Clear();
        foreach (byte index in _localVariables.Values)
            occupied[index] = true;
        foreach (byte index in _anonymousVariables)
            occupied[index] = true;
        foreach (byte index in _permanentAnonymousVariables)
            occupied[index] = true;

        if (!occupied[preferredIndex])
            return (byte)preferredIndex;

        for (int index = 0; index < byte.MaxValue; index++)
        {
            if (!occupied[index])
                return (byte)index;
        }

        return RequireByteSizedSlotCount(Symbol, byte.MaxValue + 1, "local slots");
    }

    private void RemoveAnonymousVariable(byte index)
    {
        if (_context.Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Basic))
            _anonymousVariables.Remove(index);
    }

    private AnonymousVariableScope PreserveAnonymousVariables()
        => new(this);

    private readonly struct AnonymousVariableScope(MethodConvert convert) : IDisposable
    {
        private readonly MethodConvert _convert = convert;
        private readonly int _count = convert._anonymousVariables.Count;

        public void Dispose()
        {
            if (!_convert._context.Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Basic))
                return;

            while (_convert._anonymousVariables.Count > _count)
                _convert._anonymousVariables.RemoveAt(_convert._anonymousVariables.Count - 1);
        }
    }

    private void RemoveLocalVariable(ILocalSymbol symbol)
    {
        if (HasRefBinding(symbol))
            RemoveRefBinding(symbol);
        if (_context.Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Basic))
            _localVariables.Remove(symbol);
        // Without optimization the slot is never reused, so each debug-info variable keeps its own slot.
        // Release only the symbol, so a method inlined twice in one caller can declare it again.
        else if (_localVariables.Remove(symbol, out byte index))
            _permanentAnonymousVariables.Add(index);
    }

    #endregion

    #region Helper

    /// <summary>
    /// Loads the value of a parameter onto the evaluation stack.
    /// </summary>
    /// <param name="parameter">The parameter symbol to load.</param>
    /// <param name="method">Optional method symbol, used for determining if it's a built-in type method.</param>
    /// <returns>An instruction representing the load operation.</returns>
    private Instruction LdArgSlot(IParameterSymbol parameter)
    {
        if (TryGetInlineParameterSlot(parameter, out byte inlineSlot))
            return AccessSlot(OpCode.LDLOC, inlineSlot);

        if (_byRefInstanceBindingSlots.TryGetValue(parameter, out var binding))
            return LoadByRefParameter(binding.Parameter, binding.Slot);

        if (!IsByRef(parameter.RefKind) &&
            IsByRefCaptured(parameter) &&
            !IsLambdaCaptured(parameter) &&
            (_parameters.TryGetValue(parameter, out byte frameSlot) ||
             _parameters.TryGetValue(parameter.OriginalDefinition, out frameSlot)))
            return AccessSlot(OpCode.LDARG, frameSlot);

        if (_context.TryGetCapturedStaticField(parameter, out var staticFieldIndex))
        {
            //using created static fields
            return AccessSlot(OpCode.LDSFLD, staticFieldIndex);
        }

        if ((Symbol.MethodKind == MethodKind.AnonymousFunction && !_parameters.ContainsKey(parameter)) ||
            (Symbol.MethodKind == MethodKind.Ordinary && parameter.RefKind == RefKind.Out))
        {
            //create static fields from captured parameter
            var staticIndex = _context.GetOrAddCapturedStaticField(parameter);
            CapturedLocalSymbols.Add(parameter);
            return AccessSlot(OpCode.LDSFLD, staticIndex);
        }
        // local parameter in current method
        // Roslyn may hand us reduced symbols (e.g. through record synthesized members) that differ from
        // the ones we stored when we registered the signature. Fall back to the original definition before
        // giving up so record-generated accessors continue to function.
        if (!_parameters.TryGetValue(parameter, out var index) &&
            !_parameters.TryGetValue(parameter.OriginalDefinition, out index))
            throw new KeyNotFoundException(parameter.ToDisplayString());
        return AccessSlot(OpCode.LDARG, index);
    }

    /// <summary>
    /// Stores the value from the evaluation stack to a parameter.
    /// </summary>
    /// <param name="parameter">The parameter symbol to store the value to.</param>
    /// <param name="method">Optional method symbol, used for determining if it's a built-in type method.</param>
    /// <returns>An instruction representing the store operation.</returns>
    private Instruction StArgSlot(IParameterSymbol parameter)
    {
        if (TryGetInlineParameterSlot(parameter, out byte inlineSlot))
            return AccessSlot(OpCode.STLOC, inlineSlot);

        if (_byRefInstanceBindingSlots.TryGetValue(parameter, out var binding))
            return StoreByRefParameter(binding.Parameter, binding.Slot);

        if (!IsByRef(parameter.RefKind) &&
            IsByRefCaptured(parameter) &&
            !IsLambdaCaptured(parameter) &&
            (_parameters.TryGetValue(parameter, out byte frameSlot) ||
             _parameters.TryGetValue(parameter.OriginalDefinition, out frameSlot)))
            return AccessSlot(OpCode.STARG, frameSlot);

        if (_context.TryGetCapturedStaticField(parameter, out var staticFieldIndex))
        {
            //using created static fields
            return AccessSlot(OpCode.STSFLD, staticFieldIndex);
        }

        if ((Symbol.MethodKind == MethodKind.AnonymousFunction && !_parameters.ContainsKey(parameter)) ||
            (Symbol.MethodKind == MethodKind.Ordinary && parameter.RefKind == RefKind.Out))
        {
            //create static fields from captured parameter
            var staticIndex = _context.GetOrAddCapturedStaticField(parameter);
            CapturedLocalSymbols.Add(parameter);
            return AccessSlot(OpCode.STSFLD, staticIndex);
        }
        // local parameter in current method
        // Same rationale as above: prefer the current symbol, but allow the original definition as a
        // fallback for record-generated methods where the parameter symbol instance differs.
        if (!_parameters.TryGetValue(parameter, out var index) &&
            !_parameters.TryGetValue(parameter.OriginalDefinition, out index))
            throw new KeyNotFoundException(parameter.ToDisplayString());
        return AccessSlot(OpCode.STARG, index);
    }

    private bool TryGetInlineParameterSlot(IParameterSymbol parameter, out byte index)
    {
        foreach (Dictionary<IParameterSymbol, byte> scope in _inlineParameterScopes)
        {
            if (scope.TryGetValue(parameter, out index) ||
                scope.TryGetValue(parameter.OriginalDefinition, out index))
                return true;
        }

        index = 0;
        return false;
    }

    private Instruction LoadByRefParameter(IParameterSymbol parameter, byte bindingSlot)
    {
        byte valueSlot = _context.GetOrAddCapturedStaticField(parameter);
        JumpTarget ordinary = new();
        JumpTarget haveRoot = new();
        JumpTarget loop = new();
        JumpTarget done = new();
        JumpTarget end = new();

        Instruction start = AccessSlot(OpCode.LDLOC, bindingSlot);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIF_L, ordinary);

        AccessSlot(OpCode.LDLOC, bindingSlot);
        Push(0);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.DUP);
        IsType(StackItemType.Boolean);
        Jump(OpCode.JMPIFNOT_L, haveRoot);
        AddInstruction(OpCode.DROP);
        AccessSlot(OpCode.LDSFLD, valueSlot);

        haveRoot.Instruction = Push(1);
        loop.Instruction = AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.LDLOC, bindingSlot);
        AddInstruction(OpCode.SIZE);
        AddInstruction(OpCode.LT);
        Jump(OpCode.JMPIFNOT_L, done);
        AddInstruction(OpCode.SWAP);
        AccessSlot(OpCode.LDLOC, bindingSlot);
        Push(2);
        AddInstruction(OpCode.PICK);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.SWAP);
        AddInstruction(OpCode.INC);
        Jump(OpCode.JMP_L, loop);

        done.Instruction = AddInstruction(OpCode.DROP);
        Jump(OpCode.JMP_L, end);

        ordinary.Instruction = AccessSlot(OpCode.LDSFLD, valueSlot);
        end.Instruction = AddInstruction(OpCode.NOP);
        return start;
    }

    private Instruction StoreByRefParameter(IParameterSymbol parameter, byte bindingSlot)
    {
        byte valueSlot = _context.GetOrAddCapturedStaticField(parameter);
        JumpTarget ordinary = new();
        JumpTarget haveRoot = new();
        JumpTarget loop = new();
        JumpTarget done = new();
        JumpTarget end = new();

        Instruction start = AccessSlot(OpCode.LDLOC, bindingSlot);
        AddInstruction(OpCode.ISNULL);
        Jump(OpCode.JMPIF_L, ordinary);

        AccessSlot(OpCode.LDLOC, bindingSlot);
        Push(0);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.DUP);
        IsType(StackItemType.Boolean);
        Jump(OpCode.JMPIFNOT_L, haveRoot);
        AddInstruction(OpCode.DROP);
        AccessSlot(OpCode.LDSFLD, valueSlot);

        haveRoot.Instruction = Push(1);
        loop.Instruction = AddInstruction(OpCode.DUP);
        AccessSlot(OpCode.LDLOC, bindingSlot);
        AddInstruction(OpCode.SIZE);
        AddInstruction(OpCode.DEC);
        AddInstruction(OpCode.LT);
        Jump(OpCode.JMPIFNOT_L, done);
        AddInstruction(OpCode.SWAP);
        AccessSlot(OpCode.LDLOC, bindingSlot);
        Push(2);
        AddInstruction(OpCode.PICK);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.SWAP);
        AddInstruction(OpCode.INC);
        Jump(OpCode.JMP_L, loop);

        done.Instruction = AccessSlot(OpCode.LDLOC, bindingSlot);
        AddInstruction(OpCode.SWAP);
        AddInstruction(OpCode.PICKITEM);
        AddInstruction(OpCode.ROT);
        AddInstruction(OpCode.SETITEM);
        Jump(OpCode.JMP_L, end);

        ordinary.Instruction = AccessSlot(OpCode.STSFLD, valueSlot);
        end.Instruction = AddInstruction(OpCode.NOP);
        return start;
    }

    /// <summary>
    /// Loads the value of a local variable onto the evaluation stack.
    /// </summary>
    /// <param name="local">The local variable symbol to load.</param>
    /// <param name="method">Optional method symbol, used for determining if it's a built-in type method.</param>
    /// <returns>An instruction representing the load operation.</returns>
    private Instruction LdLocSlot(ILocalSymbol local)
    {
        if (TryGetRefBinding(local, out RefBinding binding))
            return LoadRefBinding(binding);

        if (_byRefCapturedSymbols.Contains(local) && !_lambdaCapturedSymbols.Contains(local) &&
            _localVariables.TryGetValue(local, out byte frameSlot))
            return AccessSlot(OpCode.LDLOC, frameSlot);

        if (_context.TryGetCapturedStaticField(local, out var staticFieldIndex))
        {
            //using created static fields
            return AccessSlot(OpCode.LDSFLD, staticFieldIndex);
        }

        if ((Symbol.MethodKind == MethodKind.AnonymousFunction && !_localVariables.ContainsKey(local)) ||
            (Symbol.MethodKind == MethodKind.Ordinary && local.RefKind == RefKind.Out))
        {
            //create static fields from captured local
            var staticIndex = _context.GetOrAddCapturedStaticField(local);
            CapturedLocalSymbols.Add(local);
            return AccessSlot(OpCode.LDSFLD, staticIndex);
        }
        // local variables in current method
        var index = _localVariables[local];
        return AccessSlot(OpCode.LDLOC, index);
    }

    /// <summary>
    /// Stores the value from the evaluation stack into a local variable.
    /// </summary>
    /// <param name="local">The local variable symbol to store the value into.</param>
    /// <param name="method">Optional method symbol, used for determining if it's a built-in type method.</param>
    /// <returns>An instruction representing the store operation.</returns>
    private Instruction StLocSlot(ILocalSymbol local)
    {
        if (TryGetRefBinding(local, out RefBinding binding))
            return StoreRefBinding(binding);

        if (_byRefCapturedSymbols.Contains(local) && !_lambdaCapturedSymbols.Contains(local) &&
            _localVariables.TryGetValue(local, out byte frameSlot))
            return AccessSlot(OpCode.STLOC, frameSlot);

        if (_context.TryGetCapturedStaticField(local, out var staticFieldIndex))
        {
            //using created static fields
            return AccessSlot(OpCode.STSFLD, staticFieldIndex);
        }

        if ((Symbol.MethodKind == MethodKind.AnonymousFunction && !_localVariables.ContainsKey(local)) ||
            (Symbol.MethodKind == MethodKind.Ordinary && local.RefKind == RefKind.Out))
        {
            //create static fields from captured local
            var staticIndex = _context.GetOrAddCapturedStaticField(local);
            CapturedLocalSymbols.Add(local);
            return AccessSlot(OpCode.STSFLD, staticIndex);
        }
        var index = _localVariables[local];
        return AccessSlot(OpCode.STLOC, index);
    }

    private Instruction LoadStaticField(IFieldSymbol field, Compilation? compilation = null)
    {
        field = ResolveFieldSymbol(field, compilation);
        byte index = _context.AddStaticField(field);
        Instruction start = AccessSlot(OpCode.LDSFLD, index);
        if (_context.IsBoxedStaticField(field))
        {
            Push(0);
            AddInstruction(OpCode.PICKITEM);
        }
        return start;
    }

    private Instruction StoreStaticField(IFieldSymbol field, Compilation? compilation = null)
    {
        field = ResolveFieldSymbol(field, compilation);
        byte index = _context.AddStaticField(field);
        if (_context.IsBoxedStaticField(field))
        {
            Instruction start = AccessSlot(OpCode.LDSFLD, index);
            Push(0);
            AddInstruction(OpCode.ROT);
            AddInstruction(OpCode.SETITEM);
            return start;
        }
        return AccessSlot(OpCode.STSFLD, index);
    }

    private Instruction AccessSlot(OpCode opcode, byte index)
    {
        return index >= 7
            ? AddInstruction(new Instruction { OpCode = opcode, Operand = new[] { index } })
            : AddInstruction(opcode - 7 + index);
    }

    private void EmitPackedItemsLeftToRight<T>(IReadOnlyList<T> items, Action<T> emitItem, OpCode packOpCode, Func<T, bool>? canDeferEmission = null)
    {
        if (canDeferEmission is not null && items.All(canDeferEmission))
        {
            for (int i = items.Count - 1; i >= 0; i--)
                emitItem(items[i]);
        }
        else
        {
            for (int i = 0; i < items.Count; i++)
                emitItem(items[i]);

            if (items.Count > 1)
                ReverseStackItems(items.Count);
        }

        Push(items.Count);
        AddInstruction(packOpCode);
    }

    private static bool CanDeferExpressionEmission(SemanticModel model, ExpressionSyntax expression)
    {
        return expression switch
        {
            InitializerExpressionSyntax initializer =>
                initializer.Expressions.All(child => CanDeferExpressionEmission(model, child)),
            ArrayCreationExpressionSyntax { Initializer: { } initializer } =>
                CanDeferExpressionEmission(model, initializer),
            ImplicitArrayCreationExpressionSyntax { Initializer: { } initializer } =>
                CanDeferExpressionEmission(model, initializer),
            CollectionExpressionSyntax collection =>
                collection.Elements.All(element => element is ExpressionElementSyntax expressionElement &&
                    CanDeferExpressionEmission(model, expressionElement.Expression)),
            TupleExpressionSyntax tuple =>
                tuple.Arguments.All(argument => CanDeferExpressionEmission(model, argument.Expression)),
            AnonymousObjectCreationExpressionSyntax anonymousObject =>
                anonymousObject.Initializers.All(initializer => CanDeferExpressionEmission(model, initializer.Expression)),
            _ => model.GetConstantValue(expression).HasValue,
        };
    }

    /// <summary>
    /// Prepares arguments for a method call, handling various parameter types and calling conventions.
    /// </summary>
    /// <param name="model">The semantic model used for analysis.</param>
    /// <param name="symbol">The method symbol being called.</param>
    /// <param name="arguments">The list of argument syntax nodes.</param>
    /// <param name="callingConvention">The calling convention to use (default is Cdecl).</param>
    /// <param name="isSysCall">Indicates whether the method is a system call.</param>
    /// <remarks>
    /// This method processes named arguments, determines parameter order based on calling convention,
    /// and handles regular, params, and out arguments. It also takes into account system calls for
    /// special processing of out parameters.
    /// </remarks>
    private void ResetByRefInstanceBindings(IMethodSymbol symbol)
    {
        foreach (IParameterSymbol parameter in symbol.Parameters)
        {
            if (IsByRef(parameter.RefKind))
            {
                AddInstruction(OpCode.PUSHNULL);
                AccessCalleeByRefBindingSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
            }
        }
    }

    private static bool HasMultipleByRefParameters(IMethodSymbol symbol)
    {
        int count = 0;
        foreach (IParameterSymbol parameter in symbol.Parameters)
        {
            if (IsByRef(parameter.RefKind) && ++count >= 2)
                return true;
        }
        return false;
    }

    private void PrepareArgumentsForMethod(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<SyntaxNode> arguments, CallingConvention callingConvention = CallingConvention.Cdecl)
    {
        // 1. Process named arguments
        var namedArguments = ProcessNamedArguments(model, arguments);
        var argumentMap = MapArgumentsToParameters(model, symbol, arguments);
        var argumentExpressions = MapArgumentExpressionsToParameters(symbol, arguments);

        if (ShouldPreserveArgumentEvaluationOrder(model, symbol, arguments, callingConvention))
        {
            if (TryPrepareParamsArgumentsPreservingEvaluationOrder(model, symbol, arguments, callingConvention))
                return;

            PrepareArgumentsPreservingEvaluationOrder(model, symbol, arguments, callingConvention);
            return;
        }

        ResetByRefInstanceBindings(symbol);

        // 2. Determine parameter order based on calling convention
        var parameters = DetermineParameterOrder(symbol, callingConvention);

        // 3. Process each parameter
        foreach (var parameter in parameters)
        {
            if (IsByRef(parameter.RefKind))
            {
                if (argumentMap.TryGetValue(parameter, out var argument))
                {
                    ProcessByRefArgument(model, symbol, parameter, argument);
                    continue;
                }

                if (IsReadOnlyByRef(parameter.RefKind))
                {
                    if (argumentExpressions.TryGetValue(parameter, out var expression))
                        ProcessByRefArgument(model, symbol, parameter, expression);
                    else
                        ProcessReadOnlyByRefDefaultValue(parameter);
                    continue;
                }

                throw new CompilationException(DiagnosticId.SyntaxNotSupported,
                    $"Missing argument for by-ref parameter '{parameter.Name}'.");
            }

            // a. Named Arguments
            // Example: MethodCall(paramName: value)
            if (TryProcessNamedArgument(model, symbol, namedArguments, parameter))
                continue;

            if (parameter.IsParams)
            {
                // b. Params Arguments
                // Example: MethodCall(1, 2, 3, 4, 5)
                // Where method signature is: void MethodCall(params int[] numbers)
                ProcessParamsArgument(model, arguments, parameter);
            }
            else
            {
                // d. Regular Arguments
                // Example: MethodCall(42, "Hello")
                // Where method signature is: void MethodCall(int num, string message)
                ProcessRegularArgument(model, symbol, argumentExpressions, parameter);
            }
        }
    }

    // Helper methods
    private static Dictionary<IParameterSymbol, ExpressionSyntax> ProcessNamedArguments(SemanticModel model, IReadOnlyList<SyntaxNode> arguments)
    {
        // NameColon is not null means the argument is a named argument
        // so we need to get the parameter symbol and the expression
        // and put them into a dictionary
        return arguments.OfType<ArgumentSyntax>()
             .Where(p => p.NameColon is not null)
             .Select(p => (Symbol: (IParameterSymbol)ModelExtensions.GetSymbolInfo(model, p.NameColon!.Name).Symbol!, p.Expression))
             .ToDictionary(p => p.Symbol, p => p.Expression, (IEqualityComparer<IParameterSymbol>)SymbolEqualityComparer.Default);
    }

    private static Dictionary<IParameterSymbol, ExpressionSyntax> MapArgumentExpressionsToParameters(IMethodSymbol symbol, IEnumerable<SyntaxNode> arguments)
    {
        Dictionary<IParameterSymbol, ExpressionSyntax> map = new(SymbolEqualityComparer.Default);
        int positionalIndex = 0;

        foreach (SyntaxNode node in arguments)
        {
            IParameterSymbol? targetParameter;
            ExpressionSyntax expression;

            switch (node)
            {
                case ArgumentSyntax argument:
                    expression = argument.Expression;
                    if (argument.NameColon is null)
                    {
                        targetParameter = symbol.Parameters.ElementAtOrDefault(positionalIndex);
                        positionalIndex++;
                    }
                    else
                    {
                        targetParameter = symbol.Parameters.FirstOrDefault(p => p.Name == argument.NameColon.Name.Identifier.ValueText);
                        if (targetParameter is not null)
                            positionalIndex = Math.Max(positionalIndex, targetParameter.Ordinal + 1);
                    }
                    break;
                case ExpressionSyntax exp:
                    expression = exp;
                    targetParameter = symbol.Parameters.ElementAtOrDefault(positionalIndex);
                    positionalIndex++;
                    break;
                default:
                    continue;
            }

            if (targetParameter is not null && !map.ContainsKey(targetParameter))
                map[targetParameter] = expression;
        }

        return map;
    }

    private static IEnumerable<IParameterSymbol> DetermineParameterOrder(IMethodSymbol symbol, CallingConvention callingConvention)
    {
        return UsesReversedParameterOrder(callingConvention) ? symbol.Parameters.Reverse() : symbol.Parameters;
    }

    private static bool UsesReversedParameterOrder(CallingConvention callingConvention) => callingConvention == CallingConvention.Cdecl;

    private static bool ArgumentsAlreadyFollowEmissionOrder(IMethodSymbol symbol, IReadOnlyList<SyntaxNode> arguments, CallingConvention callingConvention)
    {
        bool reversed = UsesReversedParameterOrder(callingConvention);
        int previousOrdinal = reversed ? symbol.Parameters.Length : -1;
        bool[] seenParameters = new bool[symbol.Parameters.Length];
        int positionalIndex = 0;
        foreach (SyntaxNode argument in arguments)
        {
            if (!TryGetRegularArgumentExpression(symbol, argument, ref positionalIndex, out var parameter, out var expression) ||
                parameter is null || expression is null || seenParameters[parameter.Ordinal])
            {
                return false;
            }
            if (reversed ? parameter.Ordinal >= previousOrdinal : parameter.Ordinal <= previousOrdinal) return false;
            seenParameters[parameter.Ordinal] = true;
            previousOrdinal = parameter.Ordinal;
        }
        return true;
    }

    private void PrepareArgumentsPreservingEvaluationOrder(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<SyntaxNode> arguments, CallingConvention callingConvention)
    {
        if (TryPrepareArgumentsWithStackReversal(model, symbol, arguments, callingConvention))
            return;

        Dictionary<IParameterSymbol, byte> slots = new(SymbolEqualityComparer.Default);
        Dictionary<IParameterSymbol, Action> byRefArguments = new(SymbolEqualityComparer.Default);
        List<byte> anonymousSlots = [];
        int positionalIndex = 0;
        foreach (SyntaxNode argument in arguments)
        {
            if (!TryGetRegularArgumentExpression(symbol, argument, ref positionalIndex, out var parameter, out var expression) || parameter is null || expression is null)
                continue;

            if (IsByRef(parameter.RefKind))
            {
                byRefArguments[parameter] = CaptureByRefArgument(model, symbol, parameter, argument);
                continue;
            }

            ConvertArgumentExpression(model, symbol, parameter, expression);
            CopyStructValueBeforeStore(model, parameter.Type, expression);
            byte slot = AddAnonymousVariable();
            AccessSlot(OpCode.STLOC, slot);
            anonymousSlots.Add(slot);
            slots[parameter] = slot;
        }

        ResetByRefInstanceBindings(symbol);

        bool stageByRefStores = NeedsDeferredByRefStaging(model, symbol, arguments, callingConvention);
        if (stageByRefStores)
            BeginDeferredByRefStores();

        int emittedParameterCount = 0;
        foreach (IParameterSymbol parameter in DetermineParameterOrder(symbol, callingConvention))
        {
            if (stageByRefStores)
                SetDeferredByRefParameterIndex(emittedParameterCount);
            emittedParameterCount++;

            if (byRefArguments.TryGetValue(parameter, out var emitByRefArgument))
                emitByRefArgument();
            else if (slots.TryGetValue(parameter, out byte slot))
                AccessSlot(OpCode.LDLOC, slot);
            else if (IsReadOnlyByRef(parameter.RefKind))
                ProcessReadOnlyByRefDefaultValue(parameter);
            else
                PushParameterDefaultValue(parameter);
        }

        if (stageByRefStores)
            FlushDeferredByRefStores(emittedParameterCount);

        foreach (byte slot in anonymousSlots)
            RemoveAnonymousVariable(slot);
    }

    private bool TryPrepareParamsArgumentsPreservingEvaluationOrder(
        SemanticModel model,
        IMethodSymbol symbol,
        IReadOnlyList<SyntaxNode> arguments,
        CallingConvention callingConvention)
    {
        if (symbol.Parameters.LastOrDefault() is not { IsParams: true } paramsParameter)
            return false;

        Dictionary<IParameterSymbol, byte> regularSlots = new(SymbolEqualityComparer.Default);
        Dictionary<IParameterSymbol, Action> byRefArguments = new(SymbolEqualityComparer.Default);
        List<(ExpressionSyntax Expression, byte Slot)> paramsSlots = [];
        List<byte> anonymousSlots = [];
        int positionalIndex = 0;

        foreach (SyntaxNode argument in arguments)
        {
            ExpressionSyntax expression;
            IParameterSymbol? parameter;

            switch (argument)
            {
                case ArgumentSyntax syntax:
                    expression = syntax.Expression;
                    if (syntax.NameColon is null)
                    {
                        parameter = symbol.Parameters.ElementAtOrDefault(Math.Min(positionalIndex, paramsParameter.Ordinal));
                        if (parameter is not null && !parameter.IsParams)
                            positionalIndex++;
                    }
                    else
                    {
                        parameter = symbol.Parameters.FirstOrDefault(p => p.Name == syntax.NameColon.Name.Identifier.ValueText);
                        if (parameter is not null)
                            positionalIndex = Math.Max(positionalIndex, parameter.Ordinal + 1);
                    }
                    break;
                case ExpressionSyntax syntax:
                    expression = syntax;
                    parameter = symbol.Parameters.ElementAtOrDefault(Math.Min(positionalIndex, paramsParameter.Ordinal));
                    if (parameter is not null && !parameter.IsParams)
                        positionalIndex++;
                    break;
                default:
                    return false;
            }

            if (parameter is null)
                return false;

            if (IsByRef(parameter.RefKind))
            {
                byRefArguments[parameter] = CaptureByRefArgument(model, symbol, parameter, argument);
                continue;
            }

            ConvertArgumentExpression(model, symbol, parameter, expression);
            CopyStructValueBeforeStore(model, parameter.Type, expression);
            byte slot = AddAnonymousVariable();
            AccessSlot(OpCode.STLOC, slot);
            anonymousSlots.Add(slot);

            if (parameter.IsParams)
                paramsSlots.Add((expression, slot));
            else
                regularSlots[parameter] = slot;
        }

        ResetByRefInstanceBindings(symbol);

        bool stageByRefStores = NeedsDeferredByRefStaging(model, symbol, arguments, callingConvention);
        if (stageByRefStores)
            BeginDeferredByRefStores();

        int emittedParameterCount = 0;
        foreach (IParameterSymbol parameter in DetermineParameterOrder(symbol, callingConvention))
        {
            if (stageByRefStores)
                SetDeferredByRefParameterIndex(emittedParameterCount);
            emittedParameterCount++;

            if (!parameter.IsParams)
            {
                if (byRefArguments.TryGetValue(parameter, out var emitByRefArgument))
                    emitByRefArgument();
                else if (regularSlots.TryGetValue(parameter, out byte slot))
                    AccessSlot(OpCode.LDLOC, slot);
                else if (IsReadOnlyByRef(parameter.RefKind))
                    ProcessReadOnlyByRefDefaultValue(parameter);
                else
                    PushParameterDefaultValue(parameter);
                continue;
            }

            if (paramsSlots.Count == 1 &&
                model.ClassifyConversion(paramsSlots[0].Expression, paramsParameter.Type).Exists)
            {
                AccessSlot(OpCode.LDLOC, paramsSlots[0].Slot);
                continue;
            }

            if (paramsSlots.Count == 0)
            {
                AddInstruction(OpCode.NEWARRAY0);
            }
            else
            {
                for (int i = paramsSlots.Count - 1; i >= 0; i--)
                    AccessSlot(OpCode.LDLOC, paramsSlots[i].Slot);
                Push(paramsSlots.Count);
                AddInstruction(OpCode.PACK);
            }
        }

        if (stageByRefStores)
            FlushDeferredByRefStores(emittedParameterCount);

        foreach (byte slot in anonymousSlots)
            RemoveAnonymousVariable(slot);

        return true;
    }

    private bool TryPrepareArgumentsWithStackReversal(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<SyntaxNode> arguments, CallingConvention callingConvention)
    {
        if (callingConvention != CallingConvention.Cdecl ||
            symbol.Parameters.Any(parameter => IsByRef(parameter.RefKind)) ||
            !TryMapArgumentsInParameterOrder(symbol, arguments, out ExpressionSyntax?[] orderedExpressions))
            return false;

        for (int i = 0; i < symbol.Parameters.Length; i++)
        {
            if (orderedExpressions[i] is { } expression)
            {
                ConvertArgumentExpression(model, symbol, symbol.Parameters[i], expression);
                CopyStructValueBeforeStore(model, symbol.Parameters[i].Type, expression);
            }
            else
                PushParameterDefaultValue(symbol.Parameters[i]);
        }

        if (symbol.Parameters.Length > 1)
            ReverseStackItems(symbol.Parameters.Length);

        return true;
    }

    private static bool TryMapArgumentsInParameterOrder(IMethodSymbol symbol, IReadOnlyList<SyntaxNode> arguments, out ExpressionSyntax?[] orderedExpressions)
    {
        orderedExpressions = new ExpressionSyntax?[symbol.Parameters.Length];
        int positionalIndex = 0;
        int lastOrdinal = -1;

        foreach (SyntaxNode argument in arguments)
        {
            if (!TryGetRegularArgumentExpression(symbol, argument, ref positionalIndex, out IParameterSymbol? parameter, out ExpressionSyntax? expression) ||
                parameter is null ||
                expression is null ||
                parameter.Ordinal < lastOrdinal ||
                orderedExpressions[parameter.Ordinal] is not null)
                return false;

            orderedExpressions[parameter.Ordinal] = expression;
            lastOrdinal = parameter.Ordinal;
        }

        return true;
    }

    private static bool TryGetRegularArgumentExpression(IMethodSymbol symbol, SyntaxNode argument, ref int positionalIndex, out IParameterSymbol? parameter, out ExpressionSyntax? expression)
    {
        switch (argument)
        {
            case ArgumentSyntax syntax:
                expression = syntax.Expression;
                if (syntax.NameColon is null)
                {
                    parameter = symbol.Parameters.ElementAtOrDefault(positionalIndex++);
                }
                else
                {
                    parameter = symbol.Parameters.FirstOrDefault(p => p.Name == syntax.NameColon.Name.Identifier.ValueText);
                    if (parameter is not null)
                        positionalIndex = Math.Max(positionalIndex, parameter.Ordinal + 1);
                }
                return parameter is not null;
            case ExpressionSyntax syntax:
                expression = syntax;
                parameter = symbol.Parameters.ElementAtOrDefault(positionalIndex++);
                return parameter is not null;
            default:
                expression = null;
                parameter = null;
                return false;
        }
    }

    private static bool ShouldPreserveArgumentEvaluationOrder(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<SyntaxNode> arguments, CallingConvention callingConvention)
    {
        bool hasParams = symbol.Parameters.Any(parameter => parameter.IsParams);
        if (!hasParams && symbol.Parameters.Length <= 1) return false;

        foreach (SyntaxNode argument in arguments)
        {
            if (argument is not ArgumentSyntax and not ExpressionSyntax)
                return false;
        }

        bool hasByRef = symbol.Parameters.Any(parameter => IsByRef(parameter.RefKind));
        if (!hasByRef && !arguments.Select(ExtractExpression).Any(expression => HasObservableEvaluationOrder(model, expression)))
            return false;
        if (!hasParams && !hasByRef && ArgumentsAlreadyFollowEmissionOrder(symbol, arguments, callingConvention))
            return false;
        return true;
    }

    private static bool HasObservableEvaluationOrder(SemanticModel model, ExpressionSyntax expression)
    {
        foreach (SyntaxNode node in expression.DescendantNodesAndSelf(descendIntoChildren: node =>
            node is not LambdaExpressionSyntax and not AnonymousMethodExpressionSyntax &&
            (node is not ExpressionSyntax childExpression || !model.GetConstantValue(childExpression).HasValue)))
        {
            switch (node)
            {
                case InvocationExpressionSyntax invocation when !model.GetConstantValue(invocation).HasValue:
                case AssignmentExpressionSyntax:
                case AwaitExpressionSyntax:
                case ThrowExpressionSyntax:
                case ObjectCreationExpressionSyntax:
                case ImplicitObjectCreationExpressionSyntax:
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression):
                case PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression):
                case ConditionalAccessExpressionSyntax:
                case SpreadElementSyntax:
                    return true;
                case ExpressionSyntax convertedExpression when model.GetConversion(convertedExpression) is { IsUserDefined: true, MethodSymbol: { } conversion } &&
                    !IsNoOpConversion(conversion):
                    return true;
                case IdentifierNameSyntax identifier when model.GetSymbolInfo(identifier).Symbol is IPropertySymbol:
                    return true;
                case BinaryExpressionSyntax binary when model.GetSymbolInfo(binary).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator }:
                case PrefixUnaryExpressionSyntax prefixOperator when model.GetSymbolInfo(prefixOperator).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator }:
                case PostfixUnaryExpressionSyntax postfixOperator when model.GetSymbolInfo(postfixOperator).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator }:
                case MemberAccessExpressionSyntax memberAccess when model.GetSymbolInfo(memberAccess).Symbol is IPropertySymbol:
                case ElementAccessExpressionSyntax elementAccess when model.GetSymbolInfo(elementAccess).Symbol is IPropertySymbol:
                    return true;
            }
        }

        return false;
    }

    private static bool IsNoOpConversion(IMethodSymbol conversion)
    {
        // Integral values already use the VM Integer type. Widening to BigInteger
        // emits no instructions, unlike explicit, range-checked narrowing conversions.
        if (conversion.Name == "op_Implicit" &&
            conversion.ContainingType.ToDisplayString() == "System.Numerics.BigInteger")
            return true;

        // The conversion itself emits no instructions. The operand is still checked
        // for observable effects while traversing its syntax nodes.
        return conversion.IsExtern && conversion.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "Neo.SmartContract.Framework.Attributes.OpCodeAttribute" &&
            attribute.ConstructorArguments.Length > 0 &&
            (OpCode)attribute.ConstructorArguments[0].Value! == OpCode.NOP);
    }
    private void ConvertArgumentExpression(SemanticModel model, IMethodSymbol symbol, IParameterSymbol parameter, ExpressionSyntax expression)
    {
        if (AcceptsFreshByteArrayBuffer(symbol, parameter) &&
            TryConvertFreshByteArrayCastForByteConsumer(model, expression, out _))
            return;

        ConvertExpression(model, expression);
    }

    private bool TryProcessNamedArgument(SemanticModel model, IMethodSymbol symbol, Dictionary<IParameterSymbol, ExpressionSyntax> namedArguments, IParameterSymbol parameter)
    {
        if (!namedArguments.TryGetValue(parameter, out var expression)) return false;
        ConvertArgumentExpression(model, symbol, parameter, expression);
        CopyStructValueBeforeStore(model, parameter.Type, expression);
        return true;
    }

    private void ProcessParamsArgument(SemanticModel model, IReadOnlyList<SyntaxNode> arguments, IParameterSymbol parameter)
    {
        if (arguments.Count > parameter.Ordinal)
        {
            if (TryProcessSingleParamsArgument(model, arguments, parameter))
                return;

            ProcessMultipleParamsArguments(model, arguments, parameter);
        }
        else
        {
            AddInstruction(OpCode.NEWARRAY0);
        }
    }

    private bool TryProcessSingleParamsArgument(SemanticModel model, IReadOnlyList<SyntaxNode> arguments, IParameterSymbol parameter)
    {
        if (arguments.Count != parameter.Ordinal + 1) return false;
        var expression = ExtractExpression(arguments[parameter.Ordinal]);
        var conversion = model.ClassifyConversion(expression, parameter.Type);
        if (!conversion.Exists) return false;
        ConvertExpression(model, expression);
        return true;
    }

    private void ProcessMultipleParamsArguments(SemanticModel model, IReadOnlyList<SyntaxNode> arguments, IParameterSymbol parameter)
    {
        var elementType = ((IArrayTypeSymbol)parameter.Type).ElementType;
        for (int i = arguments.Count - 1; i >= parameter.Ordinal; i--)
        {
            var expression = ExtractExpression(arguments[i]);
            ConvertExpression(model, expression);
            CopyStructValueBeforeStore(model, elementType, expression);
        }
        Push(arguments.Count - parameter.Ordinal);
        AddInstruction(OpCode.PACK);
    }

    private void ProcessRegularArgument(SemanticModel model, IMethodSymbol symbol, IReadOnlyDictionary<IParameterSymbol, ExpressionSyntax> argumentExpressions, IParameterSymbol parameter)
    {
        if (argumentExpressions.TryGetValue(parameter, out var expression))
        {
            ConvertArgumentExpression(model, symbol, parameter, expression);
            CopyStructValueBeforeStore(model, parameter.Type, expression);
        }
        else
            PushParameterDefaultValue(parameter);
    }

    private void PushParameterDefaultValue(IParameterSymbol parameter)
    {
        if (parameter.ExplicitDefaultValue is null &&
            (parameter.Type.IsSpanType() || parameter.Type.IsStructArray()))
            PushDefault(parameter.Type);
        else
            Push(parameter.ExplicitDefaultValue);
    }

    private static ExpressionSyntax ExtractExpression(SyntaxNode node)
    {
        return node switch
        {
            ArgumentSyntax argument => argument.Expression,
            ExpressionSyntax exp => exp,
            _ => throw CompilationException.UnsupportedSyntax(node, $"Unsupported argument node type '{node.GetType().Name}'. Expected ArgumentSyntax or ExpressionSyntax."),
        };
    }
    #endregion
}
