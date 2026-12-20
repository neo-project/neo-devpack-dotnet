// Copyright (C) 2015-2026 The Neo Project.
//
// CompilationContext.SafeMethodAnalysis.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Neo.Compiler.ABI;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler
{
    public partial class CompilationContext
    {
        // Interop services that mutate persistent contract storage. A method that can reach any
        // of these is not read-only and therefore cannot honestly carry the [Safe] ABI flag.
        private static readonly uint[] StorageWriteSyscalls =
        {
            ApplicationEngine.System_Storage_Put.Hash,
            ApplicationEngine.System_Storage_Delete.Hash,
            ApplicationEngine.System_Storage_Local_Put.Hash,
            ApplicationEngine.System_Storage_Local_Delete.Hash,
        };

        /// <summary>
        /// Verifies that every exported method marked <c>[Safe]</c> is free of contract-state
        /// mutation. The manifest's <c>safe</c> flag tells wallets, explorers and dApps that a
        /// method is read-only and can be invoked without a signature prompt, so a Safe method
        /// that writes storage advertises a false on-chain guarantee — the direct analog of a
        /// Solidity <c>view</c> function performing an <c>SSTORE</c>, which solc rejects at
        /// compile time.
        /// </summary>
        /// <remarks>
        /// A violation is reported when a Safe method, or any method transitively reachable from it
        /// through direct calls, virtual dispatch, or dynamic delegate (CALLA) invocations, emits a
        /// storage-write syscall or an external call that is not provably read-only.
        /// <c>Runtime.Notify</c> is intentionally not treated as a mutation: emitting an event does
        /// not change contract state.
        /// </remarks>
        private IEnumerable<CompilationException> GetSafeMethodViolations()
        {
            AbiMethod? initializeAbi = null;
            foreach (AbiMethod exported in _methodsExported)
            {
                if (exported.Name == "_initialize")
                {
                    initializeAbi = exported;
                    break;
                }
            }
            MethodConvert? initializeEntry = initializeAbi is not null &&
                _methodsConverted.TryGetValue(initializeAbi.Symbol, out MethodConvert? initConvert)
                ? initConvert
                : null;

            foreach (AbiMethod method in _methodsExported)
            {
                if (!method.Safe) continue;
                if (!_methodsConverted.TryGetValue(method.Symbol, out MethodConvert? entry)) continue;
                _methodsForward.TryGetValue(method.Symbol, out MethodConvert? forwardEntry);

                List<MethodConvert> roots = new(3) { entry! };
                if (forwardEntry is not null)
                    roots.Add(forwardEntry);
                if (initializeEntry is not null)
                    roots.Add(initializeEntry);

                if (TryFindReachableViolation(roots, WritesStorageDirectly, out MethodConvert? writer))
                {
                    string detail = ReferenceEquals(writer, entry)
                        ? "writes to contract storage"
                        : ReferenceEquals(writer, forwardEntry)
                            ? "reaches a contract-storage write through instance initialization"
                            : $"reaches a contract-storage write through '{writer!.Symbol.Name}'";
                    yield return new CompilationException(method.Symbol, DiagnosticId.SafeMethodStateMutation,
                        $"Method '{method.Symbol.Name}' is marked [Safe] but {detail}. " +
                        "A Safe method must not modify contract state; remove the [Safe] attribute or the state mutation.");
                }

                if (TryFindReachableViolation(roots, MakesWriteCapableExternalCall, out MethodConvert? caller))
                {
                    string detail = ReferenceEquals(caller, entry)
                        ? "calls another contract without provably read-only call flags"
                        : ReferenceEquals(caller, forwardEntry)
                            ? "reaches an external contract call without provably read-only flags through instance initialization"
                            : $"reaches an external contract call without provably read-only flags through '{caller!.Symbol.Name}'";
                    yield return new CompilationException(method.Symbol, DiagnosticId.SafeMethodWriteCapableCall,
                        $"Method '{method.Symbol.Name}' is marked [Safe] but {detail}. " +
                        "The [Safe] flag tells wallets the method is read-only and can be invoked without a " +
                        "signature prompt, but an external call that may permit CallFlags.WriteStates can mutate state. " +
                        "Use read-only call flags (e.g. CallFlags.ReadOnly / CallFlags.None) or remove the [Safe] attribute.");
                }
            }
        }

        /// <summary>
        /// Walks the intra-contract call graph from <paramref name="roots"/> (preserving root check
        /// order) across direct <c>CALL</c>/inline edges, virtual vtable dispatch, and delegate
        /// <c>CALLA</c> invocations, reporting the first reachable method satisfying
        /// <paramref name="predicate"/>.
        /// </summary>
        private bool TryFindReachableViolation(
            IReadOnlyList<MethodConvert> roots,
            Func<MethodConvert, bool> predicate,
            out MethodConvert? violatingMethod)
        {
            List<MethodConvert> visitOrder = new();
            HashSet<MethodConvert> visited = new();
            Queue<MethodConvert> pending = new();
            HashSet<MethodConvert> reachableDelegateTargets = new();
            bool hasDelegateInvocation = false;
            bool hasExternalDelegateParameter = false;

            void Enqueue(MethodConvert candidate)
            {
                if (visited.Add(candidate))
                    pending.Enqueue(candidate);
            }

            foreach (MethodConvert root in roots)
                Enqueue(root);

            while (pending.Count > 0)
            {
                MethodConvert current = pending.Dequeue();
                visitOrder.Add(current);

                foreach (MethodConvert callee in current.Callees)
                    Enqueue(callee);

                foreach (var (receiverType, slotIndex, targetSymbol) in current.VirtualCalls)
                {
                    foreach (MethodConvert virtualTarget in ResolveVirtualCallTargets(receiverType, slotIndex, targetSymbol))
                        Enqueue(virtualTarget);
                }

                if (current.Symbol.Parameters.Any(p => p.Type.TypeKind == TypeKind.Delegate))
                    hasExternalDelegateParameter = true;

                foreach (MethodConvert delegateTarget in current.DelegateTargets)
                {
                    if (reachableDelegateTargets.Add(delegateTarget) && hasDelegateInvocation)
                        Enqueue(delegateTarget);
                }

                if (current.HasNonVirtualCallA)
                {
                    if (!hasDelegateInvocation)
                    {
                        hasDelegateInvocation = true;
                        foreach (MethodConvert delegateTarget in reachableDelegateTargets)
                            Enqueue(delegateTarget);
                    }

                    if (hasExternalDelegateParameter || reachableDelegateTargets.Count == 0)
                    {
                        foreach (MethodConvert contractDelegateTarget in EnumerateAllDelegateTargets())
                            Enqueue(contractDelegateTarget);
                    }
                }
                else if (hasDelegateInvocation && hasExternalDelegateParameter)
                {
                    foreach (MethodConvert contractDelegateTarget in EnumerateAllDelegateTargets())
                        Enqueue(contractDelegateTarget);
                }
            }

            foreach (MethodConvert candidate in visitOrder)
            {
                if (predicate(candidate))
                {
                    violatingMethod = candidate;
                    return true;
                }
            }

            violatingMethod = null;
            return false;
        }

        private IEnumerable<MethodConvert> ResolveVirtualCallTargets(
            INamedTypeSymbol receiverType,
            int slotIndex,
            IMethodSymbol targetSymbol)
        {
            HashSet<MethodConvert> targets = new();

            foreach (ITypeSymbol vtableType in _vtables.Keys)
            {
                if (vtableType is not INamedTypeSymbol namedType)
                    continue;
                if (!SymbolEqualityComparer.Default.Equals(namedType, receiverType)
                    && !Helper.InheritsFrom(namedType, receiverType))
                    continue;

                IMethodSymbol[] virtualMethods = namedType.GetAllMembers()
                    .Where(p => !p.IsStatic)
                    .OfType<IMethodSymbol>()
                    .Where(p => p.IsVirtualMethod())
                    .ToArray();
                if ((uint)slotIndex >= (uint)virtualMethods.Length)
                    continue;

                IMethodSymbol resolvedSymbol = virtualMethods[slotIndex];
                if (!resolvedSymbol.IsAbstract && _methodsConverted.TryGetValue(resolvedSymbol, out MethodConvert? resolvedConvert))
                    AddWithByRefAliases(resolvedConvert, targets);
            }

            foreach (MethodConvert converted in _methodsConverted)
            {
                if (OverridesOrEquals(converted.Symbol, targetSymbol))
                    AddWithByRefAliases(converted, targets);
            }

            return targets;
        }

        private void AddWithByRefAliases(MethodConvert convert, HashSet<MethodConvert> targets)
        {
            if (!targets.Add(convert))
                return;

            foreach (var ((method, _), alias) in _byRefAliasMethods)
            {
                if (ReferenceEquals(method, convert))
                    targets.Add(alias);
            }
        }

        private static bool OverridesOrEquals(IMethodSymbol candidate, IMethodSymbol target)
        {
            for (IMethodSymbol? current = candidate; current is not null; current = current.OverriddenMethod)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target.OriginalDefinition))
                    return true;
            }
            return false;
        }

        private IEnumerable<MethodConvert> EnumerateAllDelegateTargets()
        {
            foreach (MethodConvert method in _methodsConverted)
                foreach (MethodConvert target in method.DelegateTargets)
                    yield return target;

            foreach (MethodConvert lambda in _contextualLambdas)
                foreach (MethodConvert target in lambda.DelegateTargets)
                    yield return target;

            foreach (MethodConvert alias in _methodsByRefAliases)
                foreach (MethodConvert target in alias.DelegateTargets)
                    yield return target;
        }

        /// <summary>
        /// Returns <see langword="true"/> when the method's own emitted instructions contain a
        /// storage-write syscall (which also covers writes pulled in by inline expansion).
        /// </summary>
        private static bool WritesStorageDirectly(MethodConvert method)
        {
            foreach (Instruction instruction in method.Instructions)
            {
                if (instruction.OpCode != OpCode.SYSCALL || instruction.Operand is not { Length: 4 })
                    continue;
                uint token = BitConverter.ToUInt32(instruction.Operand, 0);
                if (Array.IndexOf(StorageWriteSyscalls, token) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Returns <see langword="true"/> when the method emits a tokenized call that permits state
        /// writes, or a <c>System.Contract.Call</c> whose flags are not provably read-only.
        /// </summary>
        /// <remarks>
        /// At the call the eval stack (top→down) is <c>scriptHash, method, callFlags, args</c>.
        /// The call is accepted only when the script-hash and method operands are single value
        /// pushes and the preceding flags operand is a constant without the WriteStates bit. A
        /// dynamic or otherwise unresolved flag may carry WriteStates and is therefore rejected.
        /// </remarks>
        private bool MakesWriteCapableExternalCall(MethodConvert method)
        {
            IReadOnlyList<Instruction> instructions = method.Instructions;
            HashSet<Instruction>? branchTargets = null;
            for (int i = 0; i < instructions.Count; i++)
            {
                Instruction instruction = instructions[i];

                if (instruction.OpCode == OpCode.CALLT)
                {
                    if (instruction.Operand is not { Length: 2 })
                        return true;

                    ushort tokenIndex = BitConverter.ToUInt16(instruction.Operand, 0);
                    if (tokenIndex >= _methodTokens.Count ||
                        (_methodTokens[tokenIndex].CallFlags & CallFlags.WriteStates) != 0)
                        return true;

                    continue;
                }

                if (!IsSystemContractCall(instruction))
                    continue;

                // The standalone extern Contract.Call stub has only the syscall. Its arguments are
                // checked at the inline syscall or CALL/CALL_L emitted in each caller.
                if (i == 0 && method.Symbol.IsExtern)
                    continue;
                if (i < 3)
                    return true;

                branchTargets ??= CollectBranchTargets(instructions);
                if (branchTargets.Contains(instruction) ||
                    branchTargets.Contains(instructions[i - 1]) ||
                    branchTargets.Contains(instructions[i - 2]))
                    return true;

                if (!IsSingleValuePush(instructions[i - 1].OpCode) || // scriptHash
                    !IsSingleValuePush(instructions[i - 2].OpCode) || // method
                    !TryGetPushedInteger(instructions[i - 3], out BigInteger flags)) // callFlags
                    return true;

                if ((flags & (int)CallFlags.WriteStates) != 0)
                    return true;
            }
            return false;
        }

        private static HashSet<Instruction> CollectBranchTargets(IReadOnlyList<Instruction> instructions)
        {
            HashSet<Instruction> targets = new();
            foreach (Instruction instruction in instructions)
            {
                if (instruction.Target?.Instruction is Instruction target)
                    targets.Add(target);
                if (instruction.Target2?.Instruction is Instruction target2)
                    targets.Add(target2);
            }
            return targets;
        }

        private static bool IsSystemContractCall(Instruction instruction)
        {
            if (instruction.OpCode == OpCode.SYSCALL && instruction.Operand is { Length: 4 })
                return BitConverter.ToUInt32(instruction.Operand, 0) == ApplicationEngine.System_Contract_Call.Hash;

            Instruction? target = instruction.Target?.Instruction;
            return instruction.OpCode is OpCode.CALL or OpCode.CALL_L &&
                target?.OpCode == OpCode.SYSCALL &&
                target.Operand is { Length: 4 } &&
                BitConverter.ToUInt32(target.Operand, 0) == ApplicationEngine.System_Contract_Call.Hash;
        }

        /// <summary>
        /// True for opcodes that push exactly one item onto the stack and pop nothing, so that the
        /// instruction can be skipped over when locating an argument by stack position.
        /// </summary>
        private static bool IsSingleValuePush(OpCode opCode)
        {
            if (opCode >= OpCode.PUSH0 && opCode <= OpCode.PUSH16)
                return true;
            switch (opCode)
            {
                case OpCode.PUSHINT8:
                case OpCode.PUSHINT16:
                case OpCode.PUSHINT32:
                case OpCode.PUSHINT64:
                case OpCode.PUSHINT128:
                case OpCode.PUSHINT256:
                case OpCode.PUSHM1:
                case OpCode.PUSHT:
                case OpCode.PUSHF:
                case OpCode.PUSHA:
                case OpCode.PUSHNULL:
                case OpCode.PUSHDATA1:
                case OpCode.PUSHDATA2:
                case OpCode.PUSHDATA4:
                case OpCode.LDARG0:
                case OpCode.LDARG1:
                case OpCode.LDARG2:
                case OpCode.LDARG3:
                case OpCode.LDARG4:
                case OpCode.LDARG5:
                case OpCode.LDARG6:
                case OpCode.LDARG:
                case OpCode.LDLOC0:
                case OpCode.LDLOC1:
                case OpCode.LDLOC2:
                case OpCode.LDLOC3:
                case OpCode.LDLOC4:
                case OpCode.LDLOC5:
                case OpCode.LDLOC6:
                case OpCode.LDLOC:
                case OpCode.LDSFLD0:
                case OpCode.LDSFLD1:
                case OpCode.LDSFLD2:
                case OpCode.LDSFLD3:
                case OpCode.LDSFLD4:
                case OpCode.LDSFLD5:
                case OpCode.LDSFLD6:
                case OpCode.LDSFLD:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Decodes a compile-time integer constant from a push instruction, covering the opcodes the
        /// compiler emits for a <see cref="CallFlags"/> literal. Returns <see langword="false"/> for
        /// any non-constant or non-integer push so the caller can bail out without a false positive.
        /// </summary>
        private static bool TryGetPushedInteger(Instruction instruction, out BigInteger value)
        {
            OpCode opCode = instruction.OpCode;
            if (opCode >= OpCode.PUSH0 && opCode <= OpCode.PUSH16)
            {
                value = opCode - OpCode.PUSH0;
                return true;
            }
            if (opCode == OpCode.PUSHM1)
            {
                value = BigInteger.MinusOne;
                return true;
            }
            switch (opCode)
            {
                case OpCode.PUSHINT8:
                case OpCode.PUSHINT16:
                case OpCode.PUSHINT32:
                case OpCode.PUSHINT64:
                case OpCode.PUSHINT128:
                case OpCode.PUSHINT256:
                    if (instruction.Operand is { Length: > 0 } operand)
                    {
                        value = new BigInteger(operand);
                        return true;
                    }
                    break;
            }
            value = BigInteger.Zero;
            return false;
        }
    }
}
