// Copyright (C) 2015-2026 The Neo Project.
//
// MethodConvert.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.Compiler.Optimizer;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.SmartContract;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Array = System.Array;

namespace Neo.Compiler
{
    internal partial class MethodConvert
    {
        #region Fields

        private readonly CompilationContext _context;
        private readonly ISymbol? _typeOfContext;
        private INamedTypeSymbol? _fieldInitializerContext;
        private CallingConvention _callingConvention = CallingConvention.Cdecl;
        private bool _inline;
        // _initSlot is a boolean flag that determines whether an INITSLOT instruction
        // should be added at the beginning of the method's bytecode.
        // It's used to allocate space for local variables and parameters in the Neo VM.
        // The _initSlot flag allows the compiler to avoid adding unnecessary INITSLOT
        // instructions for methods that don't need local variables or parameters.
        // It's typically set to false for inline methods or external method calls.
        // By using this flag, the compiler can efficiently manage stack space allocation
        // for method execution in the Neo VM, only allocating space when necessary.
        private bool _initSlot;
        private readonly Dictionary<IParameterSymbol, byte> _parameters = new(SymbolEqualityComparer.Default);
        private readonly List<(ILocalSymbol, byte)> _variableSymbols = new();
        private readonly Dictionary<ILocalSymbol, byte> _localVariables = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _byRefCapturedSymbols = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _lambdaCapturedSymbols = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<IParameterSymbol, (byte Slot, IParameterSymbol Parameter)> _byRefInstanceBindingSlots = new(SymbolEqualityComparer.Default);
        private readonly List<byte> _anonymousVariables = new();
        private readonly HashSet<byte> _permanentAnonymousVariables = new();
        private int _localsCount;
        private readonly Stack<List<ILocalSymbol>> _blockSymbols = new();
        private readonly List<Instruction> _instructions = new();
        private readonly HashSet<MethodConvert> _callees = new();
        private readonly HashSet<MethodConvert> _delegateTargets = new();
        private readonly Dictionary<Instruction, MethodConvert> _pushaTargets = new();
        internal readonly record struct ByRefParameterArgumentInfo(
            byte CalleeSlot,
            byte CalleeBindingSlot,
            bool IsReadOnly,
            byte? SourceSlot,
            bool IsForwardedInPlace);

        internal readonly record struct SavedByRefSlotPair(
            byte CalleeSlot,
            Instruction SaveLoad,
            Instruction SaveStoreLoc,
            Instruction RestoreLoadLoc,
            Instruction RestoreStore);

        internal sealed class ByRefCallSiteInfo
        {
            public IMethodSymbol? CalleeSymbol { get; set; }
            public MethodConvert? OriginalCallee { get; set; }
            public Instruction? DirectCallInstruction { get; set; }
            public Dictionary<byte, ByRefParameterArgumentInfo> Parameters { get; } = new();
            public Dictionary<byte, byte> CallSiteAliases { get; } = new();
            public Dictionary<Instruction, byte> CalleeSlotInstructions { get; } = new();
            public Dictionary<Instruction, byte> CalleeBindingInstructions { get; } = new();
            public List<SavedByRefSlotPair> SavedSlots { get; } = new();
            public HashSet<byte> OutSyncWriteTargetSlots { get; } = new();
        }

        internal sealed class ByRefCallSitePlan
        {
            public Dictionary<byte, byte> CalleeAliases { get; } = new();
            public Dictionary<byte, byte> EffectiveCalleeSlots { get; } = new();
            public Dictionary<byte, byte> EffectiveBindingSlots { get; } = new();
            public HashSet<int> SuppressedSavedSlotIndices { get; } = new();
        }

        private readonly Dictionary<Instruction, MethodConvert> _directCallTargets = new();
        private readonly List<ByRefCallSiteInfo> _byRefCallSites = new();
        private readonly Dictionary<Instruction, (int ArgumentCount, bool ReturnsValue)> _delegateCallSignatures = new();
        private readonly Dictionary<Instruction, (INamedTypeSymbol ReceiverType, int SlotIndex, IMethodSymbol TargetSymbol)> _virtualCallInstructions = new();
        private readonly HashSet<ITypeSymbol> _typesBeingCreated = new(SymbolEqualityComparer.Default);
        private readonly JumpTarget _startTarget = new();
        private readonly Dictionary<ILabelSymbol, JumpTarget> _labels = new(SymbolEqualityComparer.Default);
        private readonly Stack<JumpTarget> _continueTargets = new();
        private readonly Stack<JumpTarget> _breakTargets = new();
        private readonly JumpTarget _returnTarget = new();
        private readonly Stack<Dictionary<IParameterSymbol, byte>> _inlineParameterScopes = new();
        private readonly Stack<IMethodSymbol> _inlineMethodSymbols = new();
        private readonly Stack<JumpTarget> _inlineReturnTargets = new();
        private readonly Stack<int> _inlineStatementDepths = new();
        private readonly Stack<ExceptionHandling> _tryStack = new();
        private readonly Stack<byte> _exceptionStack = new();
        private readonly Stack<(SwitchLabelSyntax, JumpTarget)[]> _switchStack = new();
        private readonly Stack<bool> _checkedStack = new();
        private byte? _methodStackDepthIndex;
        private readonly Stack<StackDepthScope> _inlineStackDepthScopes = new();
        private readonly Dictionary<int, byte> _inlineStackDepthSlots = new();

        #endregion

        #region Properties

        public IMethodSymbol Symbol { get; }
        public ISymbol? TypeOfContext => _typeOfContext;
        public SyntaxNode? SyntaxNode { get; private set; }
        public IReadOnlyList<Instruction> Instructions => _instructions;

        /// <summary>
        /// The set of in-contract methods this method directly calls through a statically
        /// resolvable CALL (or inline expansion).
        /// </summary>
        public IReadOnlyCollection<MethodConvert> Callees => _callees;

        /// <summary>
        /// Delegate or method-group targets materialized via PUSHA outside vtable construction.
        /// </summary>
        public IReadOnlyCollection<MethodConvert> DelegateTargets => _delegateTargets;

        internal CallingConvention CallingConvention => _callingConvention;

        /// <summary>
        /// Maps non-vtable <c>PUSHA</c> instructions to their target methods.
        /// </summary>
        internal IReadOnlyDictionary<Instruction, MethodConvert> PushaTargets => _pushaTargets;

        /// <summary>
        /// Maps direct <c>CALL</c>/<c>CALL_L</c> instructions to their target methods.
        /// </summary>
        internal IReadOnlyDictionary<Instruction, MethodConvert> DirectCallTargets => _directCallTargets;
        internal IReadOnlyList<ByRefCallSiteInfo> ByRefCallSites => _byRefCallSites;

        internal HashSet<byte> GetDirectStaticFieldSlots()
        {
            HashSet<byte> slots = new();
            foreach (Instruction instruction in _instructions)
            {
                if (TryGetStaticFieldSlot(instruction, out byte slot))
                    slots.Add(slot);
            }
            return slots;
        }

        private static bool TryGetStaticFieldSlot(Instruction instruction, out byte slot)
        {
            OpCode opCode = instruction.OpCode;
            if (opCode is OpCode.LDSFLD or OpCode.STSFLD)
            {
                slot = instruction.Operand![0];
                return true;
            }
            if (opCode is >= OpCode.LDSFLD0 and <= OpCode.LDSFLD6)
            {
                slot = (byte)(opCode - OpCode.LDSFLD0);
                return true;
            }
            if (opCode is >= OpCode.STSFLD0 and <= OpCode.STSFLD6)
            {
                slot = (byte)(opCode - OpCode.STSFLD0);
                return true;
            }
            slot = 0;
            return false;
        }

        /// <summary>
        /// Maps non-virtual delegate <c>CALLA</c> instructions to their argument count and return flag.
        /// </summary>
        internal IReadOnlyDictionary<Instruction, (int ArgumentCount, bool ReturnsValue)> DelegateCallSignatures => _delegateCallSignatures;

        /// <summary>
        /// Maps virtual-dispatch <c>CALLA</c> instructions to their receiver type, slot index, and target symbol.
        /// </summary>
        internal IReadOnlyDictionary<Instruction, (INamedTypeSymbol ReceiverType, int SlotIndex, IMethodSymbol TargetSymbol)> VirtualCallInstructions => _virtualCallInstructions;

        public IReadOnlyList<(ILocalSymbol Symbol, byte SlotIndex)> Variables => _variableSymbols;
        internal JumpTarget StartTarget => _startTarget;
        public bool IsEmpty => _instructions.Count == 0
            || _instructions is [{ OpCode: OpCode.RET }]
            || _instructions is [{ OpCode: OpCode.INITSLOT }, { OpCode: OpCode.RET }];

        /// <summary>
        /// captured local variable/parameter symbols when converting current method
        /// </summary>
        public HashSet<ISymbol> CapturedLocalSymbols { get; } = new(SymbolEqualityComparer.Default);

        internal void ApplyLoweredIr(
            List<Instruction> loweredInstructions,
            IReadOnlyList<IR.IrSlotDescriptor> updatedLocals,
            IReadOnlyDictionary<byte, byte>? localSlotRemap = null)
        {
            _instructions.Clear();
            _instructions.AddRange(loweredInstructions);
            _startTarget.Instruction = _instructions[0];

            if (_variableSymbols.Count > 0)
            {
                List<(ILocalSymbol Symbol, byte SlotIndex)> remapped = new(updatedLocals.Count);
                if (localSlotRemap is not null)
                {
                    foreach (var (localSym, oldSlot) in _variableSymbols)
                    {
                        if (localSlotRemap.TryGetValue(oldSlot, out byte newSlot))
                            remapped.Add((localSym, newSlot));
                    }
                }
                else
                {
                    bool[] usedDescriptors = new bool[updatedLocals.Count];
                    foreach (var (localSym, oldSlot) in _variableSymbols)
                    {
                        ContractParameterType paramType = localSym.Type.GetContractParameterType();
                        int matchedIndex = -1;
                        for (int i = 0; i < updatedLocals.Count; i++)
                        {
                            if (!usedDescriptors[i] &&
                                updatedLocals[i].Index == oldSlot &&
                                updatedLocals[i].Name == localSym.Name &&
                                updatedLocals[i].ParameterType == paramType)
                            {
                                matchedIndex = i;
                                break;
                            }
                        }

                        if (matchedIndex < 0)
                        {
                            for (int i = 0; i < updatedLocals.Count; i++)
                            {
                                if (!usedDescriptors[i] &&
                                    updatedLocals[i].Name == localSym.Name &&
                                    updatedLocals[i].ParameterType == paramType)
                                {
                                    matchedIndex = i;
                                    break;
                                }
                            }
                        }

                        if (matchedIndex >= 0)
                        {
                            usedDescriptors[matchedIndex] = true;
                            remapped.Add((localSym, updatedLocals[matchedIndex].Index));
                        }
                    }
                }
                _variableSymbols.Clear();
                _variableSymbols.AddRange(remapped);
            }
        }

        internal void RebuildCallees(IReadOnlyDictionary<Instruction, MethodConvert> methodsByStartInstruction)
        {
            _callees.Clear();
            foreach (Instruction instruction in _instructions)
            {
                if (instruction.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.JMP or OpCode.JMP_L or OpCode.PUSHA &&
                    instruction.Target?.Instruction is { } targetIns &&
                    methodsByStartInstruction.TryGetValue(targetIns, out MethodConvert? targetMethod) &&
                    !ReferenceEquals(targetMethod, this))
                {
                    _callees.Add(targetMethod);
                }
            }
        }

        #endregion

        #region Constructors

        public MethodConvert(CompilationContext context, IMethodSymbol symbol, ISymbol? typeOfContext = null)
        {
            this.Symbol = symbol;
            this._context = context;
            this._typeOfContext = typeOfContext;
            this._checkedStack.Push(InitialCheckedContext(symbol, context.Options.Checked));
        }

        private static bool InitialCheckedContext(IMethodSymbol symbol, bool defaultChecked)
        {
            // Lambdas are emitted as separate methods, but their overflow context
            // comes from the declaration site, even if invocation happens elsewhere.
            if (symbol.MethodKind is MethodKind.AnonymousFunction or MethodKind.LocalFunction && !symbol.DeclaringSyntaxReferences.IsEmpty)
            {
                foreach (var scope in symbol.DeclaringSyntaxReferences[0].GetSyntax().Ancestors())
                {
                    if (scope is CheckedStatementSyntax statement)
                        return statement.Keyword.IsKind(SyntaxKind.CheckedKeyword);
                    if (scope is CheckedExpressionSyntax expression)
                        return expression.Keyword.IsKind(SyntaxKind.CheckedKeyword);
                }
            }
            return defaultChecked;
        }
        #endregion

        #region Convert

        /// <summary>
        /// This method is responsible for converting a method into a Neo VM bytecode.
        /// </summary>
        /// <param name="model">The semantic model of the method</param>
        public void Convert(SemanticModel model)
        {
            // Step 1: Determine if the method is extern or empty
            // This checks if:
            // a) The method is marked as extern, e.g.:
            //    public static extern int ExternMethod(int arg);
            // b) The containing type (class) of the method has no declaring syntax references
            //    This can happen with partial classes or classes defined in other assemblies
            if (Symbol.IsExtern || Symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty)
            {
                // Step 2a: Handle extern or empty methods
                // This path is taken for:
                // - Methods explicitly marked as extern (see example above)
                // - Methods in classes defined in other assemblies or partial classes, e.g.:
                //   public partial class MyClass
                //   {
                //       // This method might be defined in another file or assembly
                //       public void EmptyMethod();
                //   }
                if (Symbol.Name == "_initialize")
                {
                    // Special handling for _initialize method
                    // This method is used for contract initialization
                    ProcessStaticFields(model);
                    InsertStaticFieldInitialization();
                    InsertLocalSlotInitialization();
                }
                else
                {
                    // Convert extern method
                    // This usually involves creating a stub or placeholder for the external implementation
                    ConvertExtern();
                }
            }
            else
            {
                // Step 2b: Handle regular methods
                // This path is taken for normal methods with implementations in the current compilation unit
                // These methods require full processing and conversion
                // Example of a regular method:
                // public class MyClass
                // {
                //     public int RegularMethod(int arg)
                //     {
                //         return arg * 2;
                //     }
                // }
                // Set syntax node if available
                if (!Symbol.DeclaringSyntaxReferences.IsEmpty)
                    SyntaxNode = Symbol.DeclaringSyntaxReferences[0].GetSyntax();

                RegisterMethodParameters();
                InitializeByRefInstanceBindings();
                RegisterByRefCapturedSymbols(model);
                RegisterCapturedSymbols(model);
                InitializeByRefCapturedParameters();

                // Step 3: Process method based on its kind
                // This handles special cases for constructors and static constructors
                // Examples:
                // public MyClass() { } // Constructor
                // static MyClass() { } // Static constructor
                InitializeFieldsBasedOnMethodKind(model);

                // Step 4: Validate method name
                // Ensures that method names starting with '_' are valid
                // Example of an invalid method name:
                // public void _invalidMethod() { } // This would throw an exception
                ValidateMethodName();

                // Step 5: Convert modifiers
                // process ModifierAttribute
                var modifiers = ConvertModifier(model).ToArray();

                // Step 6: Convert the main method body
                // This is where the actual method implementation is converted
                if (!_context.Options.UseMir || !TryConvertViaMir(model))
                    ConvertSource(model);

                // Static constructors can introduce static fields, boxed static fields, and vtables
                // through helper calls, so emit static initialization after converting the body and
                // prepend it ahead of the constructor instructions.
                if (Symbol.MethodKind == MethodKind.StaticConstructor)
                    ProcessStaticFields(model);

                // Step 7: Insert initialization instructions if needed
                // This includes initializing static fields and local variables
                // This might insert INITSLOT instruction to the beginning of the method
                // Example:
                // static int staticField = 10;
                // public void Method()
                // {
                //     int localVar = 5;
                //     // ... rest of the method
                // }
                InsertInitializationInstructions();
                InsertMethodStackDepthInitialization();

                // Step 8: Process modifiers (exit)
                // Handle any cleanup or additional instructions required by modifiers
                ProcessModifiersExit(modifiers);
            }

            // Step 9: Finalize the method
            // Add RET instruction to the end of the method
            // This ensures proper method termination and return instruction
            FinalizeMethod();

            // Step 10: Optimize the instructions if needed
            // Basic optimization to remove unnecessary NOP instructions
            if (_context.Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Basic))
                BasicOptimizer.RemoveNops(_instructions);

            // Step 11: Set the start target
            // Mark the first instruction as the entry point of the method
            _startTarget.Instruction = _instructions[0];
        }

        internal MethodConvert CloneWithCapturedStaticFields(
            IReadOnlyDictionary<byte, byte> aliases,
            IReadOnlyDictionary<ByRefCallSiteInfo, ByRefCallSitePlan>? callSitePlans = null)
        {
            var clone = new MethodConvert(_context, Symbol);
            var instructions = new Dictionary<Instruction, Instruction>();
            Dictionary<Instruction, byte>? instructionRebindOverrides = null;
            HashSet<Instruction>? suppressedInstructions = null;

            if (callSitePlans is { Count: > 0 })
            {
                instructionRebindOverrides = new Dictionary<Instruction, byte>();
                foreach ((ByRefCallSiteInfo callInfo, ByRefCallSitePlan plan) in callSitePlans)
                {
                    foreach ((Instruction inst, byte canonicalSlot) in callInfo.CalleeSlotInstructions)
                    {
                        byte effectiveSlot = plan.EffectiveCalleeSlots.TryGetValue(canonicalSlot, out byte mapped)
                            ? mapped
                            : canonicalSlot;
                        instructionRebindOverrides[inst] = effectiveSlot;
                    }

                    foreach ((Instruction inst, byte bindingSlot) in callInfo.CalleeBindingInstructions)
                    {
                        byte effectiveBinding = plan.EffectiveBindingSlots.TryGetValue(bindingSlot, out byte mapped)
                            ? mapped
                            : bindingSlot;
                        instructionRebindOverrides[inst] = effectiveBinding;
                    }

                    for (int i = 0; i < callInfo.SavedSlots.Count; i++)
                    {
                        SavedByRefSlotPair pair = callInfo.SavedSlots[i];
                        if (plan.SuppressedSavedSlotIndices.Contains(i))
                        {
                            suppressedInstructions ??= new HashSet<Instruction>();
                            suppressedInstructions.Add(pair.SaveLoad);
                            suppressedInstructions.Add(pair.SaveStoreLoc);
                            suppressedInstructions.Add(pair.RestoreLoadLoc);
                            suppressedInstructions.Add(pair.RestoreStore);
                        }
                        else
                        {
                            byte effectiveSlot = plan.EffectiveCalleeSlots.TryGetValue(pair.CalleeSlot, out byte mapped)
                                ? mapped
                                : pair.CalleeSlot;
                            instructionRebindOverrides[pair.SaveLoad] = effectiveSlot;
                            instructionRebindOverrides[pair.RestoreStore] = effectiveSlot;
                        }
                    }
                }
            }

            foreach (Instruction instruction in _instructions)
            {
                var copy = suppressedInstructions is not null && suppressedInstructions.Contains(instruction)
                    ? new Instruction
                    {
                        OpCode = OpCode.NOP,
                        Location = instruction.Location
                    }
                    : new Instruction
                    {
                        OpCode = instruction.OpCode,
                        Operand = instruction.Operand,
                        Location = instruction.Location,
                        IndirectCallSignature = instruction.IndirectCallSignature
                    };

                if (suppressedInstructions is null || !suppressedInstructions.Contains(instruction))
                {
                    if (instructionRebindOverrides is not null &&
                        instructionRebindOverrides.TryGetValue(instruction, out byte overrideSlot))
                        RebindStaticFieldTo(copy, overrideSlot);
                    else
                        RebindCapturedStaticField(copy, aliases);
                }

                clone._instructions.Add(copy);
                if (_virtualCallInstructions.TryGetValue(instruction, out var vcall))
                    clone._virtualCallInstructions[copy] = vcall;
                if (_pushaTargets.TryGetValue(instruction, out var pushaTarget))
                    clone._pushaTargets[copy] = pushaTarget;
                if (_directCallTargets.TryGetValue(instruction, out var directTarget))
                    clone._directCallTargets[copy] = directTarget;
                if (_delegateCallSignatures.TryGetValue(instruction, out var delegateSig))
                    clone._delegateCallSignatures[copy] = delegateSig;
                instructions.Add(instruction, copy);
            }

            foreach (ByRefCallSiteInfo callInfo in _byRefCallSites)
            {
                if (callInfo.DirectCallInstruction is not null &&
                    instructions.TryGetValue(callInfo.DirectCallInstruction, out Instruction? clonedCall))
                {
                    ByRefCallSiteInfo clonedInfo = new()
                    {
                        CalleeSymbol = callInfo.CalleeSymbol,
                        OriginalCallee = callInfo.OriginalCallee,
                        DirectCallInstruction = clonedCall
                    };
                    clone._byRefCallSites.Add(clonedInfo);
                }
            }

            foreach ((Instruction source, Instruction target) in instructions)
            {
                target.Target = CloneJumpTarget(source.Target, instructions);
                target.Target2 = CloneJumpTarget(source.Target2, instructions);
            }

            if (suppressedInstructions is not null &&
                _context.Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Basic))
            {
                BasicOptimizer.RemoveNops(clone._instructions);
            }

            foreach (MethodConvert callee in _callees)
                clone._callees.Add(callee);
            foreach (MethodConvert delegateTarget in _delegateTargets)
                clone._delegateTargets.Add(delegateTarget);
            clone._variableSymbols.AddRange(_variableSymbols);
            clone.CapturedLocalSymbols.UnionWith(CapturedLocalSymbols);
            if (clone._instructions.Count > 0)
                clone._startTarget.Instruction = clone._instructions[0];
            return clone;
        }

        internal void CopyAliasFrom(MethodConvert source)
        {
            foreach (Instruction instruction in source._instructions)
            {
                _instructions.Add(instruction);
                if (source._virtualCallInstructions.TryGetValue(instruction, out var vcall))
                    _virtualCallInstructions[instruction] = vcall;
                if (source._pushaTargets.TryGetValue(instruction, out var pushaTarget))
                    _pushaTargets[instruction] = pushaTarget;
                if (source._directCallTargets.TryGetValue(instruction, out var directTarget))
                    _directCallTargets[instruction] = directTarget;
                if (source._delegateCallSignatures.TryGetValue(instruction, out var delegateSig))
                    _delegateCallSignatures[instruction] = delegateSig;
            }
            _byRefCallSites.AddRange(source._byRefCallSites);
            foreach (MethodConvert callee in source._callees)
                _callees.Add(callee);
            foreach (MethodConvert delegateTarget in source._delegateTargets)
                _delegateTargets.Add(delegateTarget);
            _variableSymbols.AddRange(source._variableSymbols);
            CapturedLocalSymbols.UnionWith(source.CapturedLocalSymbols);
            if (_instructions.Count > 0)
                _startTarget.Instruction = _instructions[0];
        }

        internal void ReplaceByRefAliasCall(Instruction instruction, MethodConvert alias)
        {
            _callees.Add(alias);
            instruction.Target = alias._startTarget;
            _directCallTargets[instruction] = alias;
        }

        internal void PruneUnusedByRefAliasCallees(IEnumerable<MethodConvert> replacedTargets)
        {
            foreach (MethodConvert target in replacedTargets)
            {
                if (!_directCallTargets.Values.Contains(target))
                    _callees.Remove(target);
            }
        }

        internal void ReplaceByRefAliasCallee(MethodConvert original, MethodConvert alias)
        {
            _callees.Remove(original);
            _callees.Add(alias);
            foreach (Instruction instruction in _instructions)
            {
                if (instruction.OpCode is OpCode.CALL or OpCode.CALL_L &&
                    instruction.Target?.Instruction == original._startTarget.Instruction)
                {
                    instruction.Target = alias._startTarget;
                    _directCallTargets[instruction] = alias;
                }
            }
        }

        private static JumpTarget? CloneJumpTarget(JumpTarget? target, IReadOnlyDictionary<Instruction, Instruction> instructions)
        {
            if (target is null)
                return null;
            if (target.Instruction is null)
                return target;
            return new JumpTarget
            {
                Instruction = instructions.TryGetValue(target.Instruction, out Instruction? copy)
                    ? copy
                    : target.Instruction
            };
        }

        private static void SetStaticFieldSlot(Instruction instruction, bool load, byte newIndex)
        {
            OpCode baseOpCode = load ? OpCode.LDSFLD : OpCode.STSFLD;
            instruction.OpCode = newIndex >= 7 ? baseOpCode : baseOpCode - 7 + newIndex;
            instruction.Operand = newIndex >= 7 ? new[] { newIndex } : null;
        }

        private static void RebindStaticFieldTo(Instruction instruction, byte newIndex)
        {
            OpCode opCode = instruction.OpCode;
            bool load = opCode == OpCode.LDSFLD || opCode is >= OpCode.LDSFLD0 and <= OpCode.LDSFLD6;
            SetStaticFieldSlot(instruction, load, newIndex);
        }

        private static void RebindCapturedStaticField(Instruction instruction, IReadOnlyDictionary<byte, byte> aliases)
        {
            OpCode opCode = instruction.OpCode;
            bool load = opCode == OpCode.LDSFLD || opCode is >= OpCode.LDSFLD0 and <= OpCode.LDSFLD6;
            bool store = opCode == OpCode.STSFLD || opCode is >= OpCode.STSFLD0 and <= OpCode.STSFLD6;
            if (!load && !store)
                return;

            byte oldIndex = opCode == OpCode.LDSFLD || opCode == OpCode.STSFLD
                ? instruction.Operand![0]
                : (byte)(opCode - (load ? OpCode.LDSFLD0 : OpCode.STSFLD0));
            if (!aliases.TryGetValue(oldIndex, out byte newIndex))
                return;

            SetStaticFieldSlot(instruction, load, newIndex);
        }

        public void ConvertForward(SemanticModel model, MethodConvert target)
        {
            bool needInstance = NeedInstanceConstructor(Symbol);
            if (needInstance)
            {
                INamedTypeSymbol type = Symbol.ContainingType.TypeKind == TypeKind.Interface
                    ? _context.TargetContract
                    : Symbol.ContainingType;
                CreateObject(model, type);
                IMethodSymbol? constructor = type.InstanceConstructors.FirstOrDefault(p => p.Parameters.Length == 0)
                    ?? throw new CompilationException(type, DiagnosticId.NoParameterlessConstructor, "The contract class requires a parameterless constructor.");
                CallInstanceMethod(model, constructor, true, Array.Empty<ArgumentSyntax>());
            }

            int stackOffset = needInstance ? 1 : 0;
            for (int i = 0; i < Symbol.Parameters.Length; i++)
            {
                IParameterSymbol parameter = Symbol.Parameters[i];
                if (!IsReadOnlyByRef(parameter.RefKind))
                    continue;

                int depth = i + stackOffset;
                switch (depth)
                {
                    case 0:
                        AddInstruction(OpCode.DUP);
                        break;
                    case 1:
                        AddInstruction(OpCode.OVER);
                        break;
                    default:
                        Push(depth);
                        AddInstruction(OpCode.PICK);
                        break;
                }
                AccessSlot(OpCode.STSFLD, _context.GetOrAddCapturedStaticField(parameter));
                AddInstruction(OpCode.PUSHNULL);
                AccessSlot(OpCode.STSFLD, _context.GetOrAddByRefInstanceBinding(parameter));
            }

            _returnTarget.Instruction = Jump(OpCode.JMP_L, target._startTarget);
            _startTarget.Instruction = _instructions[0];
        }

        private void ProcessFieldInitializer(SemanticModel model, IFieldSymbol field, Action? preInitialize, Action? postInitialize, Action? onDefaultInitialize = null)
        {
            AttributeData? initialValue = _context.GetInitialValueAttribute(field, out var derivedParameterType);
            if (initialValue is null)
            {
                EqualsValueClauseSyntax? initializer = null;
                SyntaxNode syntaxNode;
                if (field.DeclaringSyntaxReferences.IsEmpty)
                {
                    // Special handling for string.Empty is required as it lacks an AssociatedSymbol.
                    // Without this check, the method would return prematurely, bypassing necessary processing.
                    if (field.ContainingType.ToString() == "string" && field.Name == "Empty")
                    {
                        preInitialize?.Invoke();
                        Push(string.Empty);
                        postInitialize?.Invoke();
                        return;
                    }

                    if (field.AssociatedSymbol is not IPropertySymbol property) return;
                    syntaxNode = property.DeclaringSyntaxReferences[0].GetSyntax();
                    if (syntaxNode is PropertyDeclarationSyntax syntax)
                    {
                        initializer = syntax.Initializer;
                    }
                }
                else
                {
                    VariableDeclaratorSyntax syntax = (VariableDeclaratorSyntax)field.DeclaringSyntaxReferences[0].GetSyntax();
                    syntaxNode = syntax;
                    initializer = syntax.Initializer;
                }

                using (InsertSequencePoint(syntaxNode))
                {
                    preInitialize?.Invoke();
                    if (initializer is null)
                    {
                        onDefaultInitialize?.Invoke();
                        PushDefault(field.Type);
                    }
                    else
                    {
                        var assembly = (ISourceAssemblySymbol)field.ContainingAssembly;
                        model = assembly.Compilation.GetSemanticModel(syntaxNode.SyntaxTree);
                        // The initializer syntax belongs to the generic definition, while this
                        // field may belong to a constructed type such as GenericHolder<int>.
                        INamedTypeSymbol? previousContext = _fieldInitializerContext;
                        _fieldInitializerContext = field.ContainingType;
                        try
                        {
                            ConvertExpression(model, initializer.Value, syntaxNode);
                        }
                        finally
                        {
                            _fieldInitializerContext = previousContext;
                        }
                    }
                    postInitialize?.Invoke();
                }
            }
            else
            {
                preInitialize?.Invoke();
                string value = (string)initialValue.ConstructorArguments[0].Value!;
                ContractParameterType parameterType = derivedParameterType ?? (initialValue.ConstructorArguments.Length > 1
                    ? (ContractParameterType)initialValue.ConstructorArguments[1].Value!
                    : field.Type.GetContractParameterType());

                try
                {
                    switch (parameterType)
                    {
                        case ContractParameterType.String:
                            Push(value);
                            break;
                        case ContractParameterType.Integer:
                            Push(BigInteger.Parse(value));
                            break;
                        case ContractParameterType.ByteArray:
                            Push(value.HexToBytes(true));
                            break;
                        case ContractParameterType.Hash160:
                            Push((UInt160.TryParse(value, out var hash) ? hash : value.ToScriptHash(_context.Options.AddressVersion)).ToArray());
                            break;
                        case ContractParameterType.PublicKey:
                            Push(ECPoint.Parse(value, ECCurve.Secp256r1).EncodePoint(true));
                            break;
                        default:
                            throw new CompilationException(field, DiagnosticId.InvalidInitialValueType, $"Unsupported initial value type: {parameterType}");
                    }
                }
                catch (Exception ex) when (ex is not CompilationException)
                {
                    throw new CompilationException(field, DiagnosticId.InvalidInitialValue, $"Invalid initial value: {value} of type: {parameterType}");
                }
                postInitialize?.Invoke();
            }
        }


        #endregion
    }

    class MethodConvertCollection : KeyedCollection<IMethodSymbol, MethodConvert>
    {
        protected override IMethodSymbol GetKeyForItem(MethodConvert item) => item.Symbol;
    }
}
