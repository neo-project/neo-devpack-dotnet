// Copyright (C) 2015-2026 The Neo Project.
//
// MissingCheckWitnessAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using Neo.Compiler.ControlFlow;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.SecurityAnalyzer
{
    /// <summary>
    /// Detects public methods that perform state changes on a path not guarded by a verified
    /// CheckWitness outcome in the method or its static helper calls. Two classes of privileged
    /// sink are tracked:
    /// <list type="bullet">
    /// <item>Persistent storage writes (<c>Storage.Put</c> / <c>Storage.Delete</c>).</item>
    /// <item>Contract-lifecycle calls (<c>ContractManagement.Update</c> / <c>Destroy</c>), which
    /// replace or remove the deployed contract and are at least as dangerous as a storage write.</item>
    /// </list>
    /// </summary>
    public static class MissingCheckWitnessAnalyzer
    {
        public class MissingCheckWitnessVulnerability
        {
            public readonly IReadOnlyList<string> vulnerableMethodNames;

            /// <summary>
            /// Public methods that reach <c>ContractManagement.Update</c> or <c>Destroy</c> without
            /// a CheckWitness guard. These let any caller replace or remove the deployed contract.
            /// </summary>
            public readonly IReadOnlyList<string> unauthenticatedLifecycleMethodNames;
            public readonly JToken? debugInfo;

            public MissingCheckWitnessVulnerability(
                IReadOnlyList<string> vulnerableMethodNames,
                IReadOnlyList<string>? unauthenticatedLifecycleMethodNames = null,
                JToken? debugInfo = null)
            {
                this.vulnerableMethodNames = vulnerableMethodNames;
                this.unauthenticatedLifecycleMethodNames = unauthenticatedLifecycleMethodNames ?? Array.Empty<string>();
                this.debugInfo = debugInfo;
            }

            public string GetWarningInfo(bool print = false)
            {
                string result = "";
                if (vulnerableMethodNames.Count > 0)
                    result += $"[SECURITY] The following public methods write to storage without CheckWitness verification:{Environment.NewLine}" +
                        $"\t{string.Join(", ", vulnerableMethodNames)}{Environment.NewLine}" +
                        $"Consider adding `Runtime.CheckWitness()` before performing storage writes to prevent unauthorized access.{Environment.NewLine}";
                if (unauthenticatedLifecycleMethodNames.Count > 0)
                    result += $"[SECURITY] The following public methods call ContractManagement.Update/Destroy without CheckWitness verification:{Environment.NewLine}" +
                        $"\t{string.Join(", ", unauthenticatedLifecycleMethodNames)}{Environment.NewLine}" +
                        $"Any caller can replace or destroy the deployed contract. Add an owner/witness check (e.g. `Runtime.CheckWitness()`) before updating or destroying the contract.{Environment.NewLine}";
                if (print && result.Length > 0)
                    Console.Write(result);
                return result;
            }
        }

        /// <summary>
        /// Abstract lattice tracking how an evaluation-stack or local-slot value relates to a
        /// <c>Runtime.CheckWitness</c> verification along unguarded paths:
        /// <list type="bullet">
        /// <item><see cref="ConstantFalse"/>: Provably false/zero (<c>ASSERT</c> always faults).</item>
        /// <item><see cref="ConstantTrue"/>: Provably true/non-zero without requiring a witness.</item>
        /// <item><see cref="Positive"/>: True only when a witness check succeeded.</item>
        /// <item><see cref="Negative"/>: False only when a witness check succeeded.</item>
        /// <item><see cref="Unknown"/>: Arbitrary value that can be true or false without a witness.</item>
        /// </list>
        /// </summary>
        private enum WitnessValue : byte
        {
            Unset = 0,
            ConstantFalse = 1,
            ConstantTrue = 2,
            Positive = 3,
            Negative = 4,
            Unknown = 5,
        }

        private const int MaxTrackedStackDepth = 8;

        /// <summary>
        /// Analyzes the contract for public methods that write to storage or invoke contract
        /// lifecycle operations on a path where <c>CheckWitness</c> is absent, ignored, or inverted.
        /// </summary>
        /// <param name="nef">Nef file</param>
        /// <param name="manifest">Manifest</param>
        /// <param name="debugInfo">Debug information</param>
        public static MissingCheckWitnessVulnerability AnalyzeMissingCheckWitness(
            NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
        {
            (int addr, VM.Instruction instruction)[] instructions =
                ((Script)nef.Script).EnumerateInstructions().ToArray();

            // Build a sorted list of method offsets to determine method boundaries.
            // Include static call targets to cover private helper methods not present in ABI.
            ContractMethodDescriptor[] methods = manifest.Abi.Methods;
            HashSet<int> methodStartOffsets = methods.Select(m => m.Offset).ToHashSet();
            foreach ((int addr, VM.Instruction instruction) in instructions)
            {
                if (instruction.OpCode != OpCode.CALL && instruction.OpCode != OpCode.CALL_L)
                    continue;

                int target = Neo.Compiler.ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                if (target >= 0)
                    methodStartOffsets.Add(target);
            }
            int[] sortedOffsets = methodStartOffsets.OrderBy(o => o).ToArray();

            HashSet<int> storageWriteAddresses = new();
            HashSet<int> lifecycleCallAddresses = new();
            HashSet<int> checkWitnessAddresses = new();
            for (int i = 0; i < instructions.Length; i++)
            {
                (int addr, VM.Instruction instruction) = instructions[i];
                if (instruction.OpCode == OpCode.SYSCALL)
                {
                    if (instruction.TokenU32 == ApplicationEngine.System_Storage_Put.Hash
                        || instruction.TokenU32 == ApplicationEngine.System_Storage_Delete.Hash
                        || instruction.TokenU32 == ApplicationEngine.System_Storage_Local_Put.Hash
                        || instruction.TokenU32 == ApplicationEngine.System_Storage_Local_Delete.Hash)
                        storageWriteAddresses.Add(addr);

                    if (instruction.TokenU32 == ApplicationEngine.System_Runtime_CheckWitness.Hash)
                        checkWitnessAddresses.Add(addr);

                    if (instruction.TokenU32 == ApplicationEngine.System_Contract_Call.Hash
                        && IsContractManagementLifecycleSyscall(instructions, i))
                        lifecycleCallAddresses.Add(addr);

                    continue;
                }

                if (instruction.OpCode == OpCode.CALLT
                    && IsContractManagementLifecycleToken(nef, instruction.TokenU16))
                    lifecycleCallAddresses.Add(addr);

                // Dynamic calls cannot be resolved through the static call graph here.
                // Treat them as potentially reaching storage writes unless guarded.
                if (instruction.OpCode == OpCode.CALLA)
                    storageWriteAddresses.Add(addr);
            }

            ContractInBasicBlocks contractInBasicBlocks = new(nef, manifest, debugInfo);
            HashSet<int> normallyReturningMethods = methodStartOffsets
                .Where(offset => contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(offset, out BasicBlock? block)
                    && block.branchType == BranchType.OK)
                .ToHashSet();
            (HashSet<int> witnessGuaranteedMethods, Dictionary<int, WitnessValue> witnessPredicateMethods) =
                FindWitnessHelperSummaries(
                    sortedOffsets,
                    contractInBasicBlocks,
                    normallyReturningMethods,
                    checkWitnessAddresses);
            Dictionary<int, MethodAnalysisResult> methodResults =
                methodStartOffsets.ToDictionary(offset => offset, _ => default(MethodAnalysisResult));

            // Method summaries are monotonic. Iterating to a fixed point carries unguarded sinks
            // through nested and recursive static helper calls.
            bool changed;
            do
            {
                changed = false;
                foreach (int methodStart in sortedOffsets)
                {
                    MethodAnalysisResult result = AnalyzeMethod(
                        methodStart,
                        GetMethodEnd(methodStart, sortedOffsets),
                        contractInBasicBlocks,
                        methodResults,
                        witnessGuaranteedMethods,
                        witnessPredicateMethods,
                        storageWriteAddresses,
                        lifecycleCallAddresses,
                        checkWitnessAddresses);
                    MethodAnalysisResult previous = methodResults[methodStart];
                    MethodAnalysisResult combined = previous.Union(result);
                    if (!combined.Equals(previous))
                    {
                        methodResults[methodStart] = combined;
                        changed = true;
                    }
                }
            }
            while (changed);

            List<string> vulnerableMethods = new();
            List<string> unauthenticatedLifecycleMethods = new();

            // The callbacks are authenticated by the contract that calls them, which
            // TokenCallbackAuthorizationAnalyzer checks.
            HashSet<string> callbacks = OracleCallbacks.GetConstantCallbackNames(nef, instructions);
            callbacks.UnionWith(new[] { "_deploy", "_initialize", "onNEP17Payment", "onNEP11Payment", "onOracleResponse" });

            foreach (ContractMethodDescriptor method in methods)
            {
                if (callbacks.Contains(method.Name))
                    continue;

                MethodAnalysisResult result = methodResults[method.Offset];
                if (result.HasUnguardedStorageWrite)
                    vulnerableMethods.Add(method.Name);
                if (result.HasUnguardedLifecycleCall)
                    unauthenticatedLifecycleMethods.Add(method.Name);
            }

            return new MissingCheckWitnessVulnerability(vulnerableMethods, unauthenticatedLifecycleMethods, debugInfo);
        }

        private static (HashSet<int> GuaranteedMethods, Dictionary<int, WitnessValue> PredicateMethods) FindWitnessHelperSummaries(
            int[] sortedOffsets,
            ContractInBasicBlocks contractInBasicBlocks,
            HashSet<int> normallyReturningMethods,
            HashSet<int> checkWitnessAddresses)
        {
            HashSet<int> witnessGuaranteedMethods = new();
            Dictionary<int, WitnessValue> witnessPredicateMethods = new();
            Dictionary<int, MethodAnalysisResult> noMethodResults = new();
            HashSet<int> noSinkAddresses = new();

            // Start with no trusted helpers. In each iteration:
            // 1. A method becomes witness-guaranteed if every normal return path is dominated by an
            //    enforced witness check (ASSERT or a guarding branch).
            // 2. A non-guaranteed method becomes a witness predicate if every unguarded normal return
            //    leaves a Positive or Negative witness boolean on top of the evaluation stack.
            bool changed;
            do
            {
                changed = false;
                foreach (int methodStart in sortedOffsets)
                {
                    if (!normallyReturningMethods.Contains(methodStart))
                        continue;

                    MethodAnalysisResult result = AnalyzeMethod(
                        methodStart,
                        GetMethodEnd(methodStart, sortedOffsets),
                        contractInBasicBlocks,
                        noMethodResults,
                        witnessGuaranteedMethods,
                        witnessPredicateMethods,
                        noSinkAddresses,
                        noSinkAddresses,
                        checkWitnessAddresses);

                    if (!result.ReturnsWithoutWitness)
                    {
                        if (witnessGuaranteedMethods.Add(methodStart))
                        {
                            witnessPredicateMethods.Remove(methodStart);
                            changed = true;
                        }
                        continue;
                    }

                    if (result.ReturnedWitnessValue is WitnessValue.Positive or WitnessValue.Negative)
                    {
                        if (!witnessPredicateMethods.TryGetValue(methodStart, out WitnessValue existing)
                            || existing != result.ReturnedWitnessValue)
                        {
                            witnessPredicateMethods[methodStart] = result.ReturnedWitnessValue;
                            changed = true;
                        }
                    }
                    else if (witnessPredicateMethods.Remove(methodStart))
                    {
                        changed = true;
                    }
                }
            }
            while (changed);

            return (witnessGuaranteedMethods, witnessPredicateMethods);
        }

        private static MethodAnalysisResult AnalyzeMethod(
            int methodStart,
            int methodEnd,
            ContractInBasicBlocks contractInBasicBlocks,
            IReadOnlyDictionary<int, MethodAnalysisResult> methodResults,
            HashSet<int> witnessGuaranteedMethods,
            IReadOnlyDictionary<int, WitnessValue> witnessPredicateMethods,
            HashSet<int> storageWriteAddresses,
            HashSet<int> lifecycleCallAddresses,
            HashSet<int> checkWitnessAddresses)
        {
            if (!contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(methodStart, out BasicBlock? entryBlock))
                return default;

            bool hasUnguardedStorageWrite = false;
            bool hasUnguardedLifecycleCall = false;
            bool returnsWithoutWitness = false;
            WitnessValue returnedWitnessValue = WitnessValue.Unset;

            Dictionary<BasicBlock, BlockEntryState> blockStates = new();
            Queue<BasicBlock> pendingBlocks = new();
            EnqueueBlock(entryBlock, BlockEntryState.Initial, methodStart, methodEnd, blockStates, pendingBlocks);

            while (pendingBlocks.Count > 0)
            {
                BasicBlock block = pendingBlocks.Dequeue();
                BlockEntryState entryState = blockStates[block];
                List<WitnessValue> stack = entryState.CloneStack();
                Dictionary<byte, WitnessValue> locals = entryState.CloneLocals();
                List<int> activeCatchTargets = entryState.CloneCatchTargets();

                bool terminatedOrGuarded = false;
                bool handledTerminator = false;
                int addr = block.startAddr;

                for (int idx = 0; idx < block.instructions.Count; idx++)
                {
                    VM.Instruction instruction = block.instructions[idx];
                    OpCode opCode = instruction.OpCode;

                    if (storageWriteAddresses.Contains(addr))
                        hasUnguardedStorageWrite = true;
                    if (lifecycleCallAddresses.Contains(addr))
                        hasUnguardedLifecycleCall = true;

                    if (checkWitnessAddresses.Contains(addr))
                    {
                        PopValue(stack); // scriptHash / ECPoint operand
                        PushValue(stack, WitnessValue.Positive);
                        addr += instruction.Size;
                        continue;
                    }

                    if (opCode is OpCode.CALL or OpCode.CALL_L)
                    {
                        int target = Neo.Compiler.ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                        if (methodResults.TryGetValue(target, out MethodAnalysisResult calledMethodResult))
                        {
                            hasUnguardedStorageWrite |= calledMethodResult.HasUnguardedStorageWrite;
                            hasUnguardedLifecycleCall |= calledMethodResult.HasUnguardedLifecycleCall;
                        }

                        if (witnessGuaranteedMethods.Contains(target))
                        {
                            terminatedOrGuarded = true;
                            break;
                        }

                        stack.Clear();
                        if (witnessPredicateMethods.TryGetValue(target, out WitnessValue predicateValue))
                            PushValue(stack, predicateValue);
                        else
                            PushValue(stack, WitnessValue.Unknown);

                        addr += instruction.Size;
                        continue;
                    }

                    switch (opCode)
                    {
                        case OpCode.NOP:
                            break;

                        case OpCode.INITSLOT:
                        case OpCode.INITSSLOT:
                            break;

                        case OpCode.ASSERT:
                            {
                                WitnessValue condition = PopValue(stack);
                                if (IsGuaranteedFalseWithoutWitness(condition))
                                {
                                    terminatedOrGuarded = true;
                                }
                                break;
                            }

                        case OpCode.ASSERTMSG:
                            {
                                PopValue(stack); // message
                                WitnessValue condition = PopValue(stack);
                                if (IsGuaranteedFalseWithoutWitness(condition))
                                {
                                    terminatedOrGuarded = true;
                                }
                                break;
                            }

                        case OpCode.ABORT:
                        case OpCode.ABORTMSG:
                            terminatedOrGuarded = true;
                            break;

                        case OpCode.THROW:
                            {
                                if (activeCatchTargets.Count > 0)
                                {
                                    int catchAddr = activeCatchTargets[^1];
                                    if (contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(catchAddr, out BasicBlock? catchBlock))
                                    {
                                        List<int> outerCatches = activeCatchTargets.GetRange(0, activeCatchTargets.Count - 1);
                                        EnqueueBlock(
                                            catchBlock,
                                            BlockEntryState.CreateConservative(outerCatches),
                                            methodStart,
                                            methodEnd,
                                            blockStates,
                                            pendingBlocks);
                                    }
                                }
                                terminatedOrGuarded = true;
                                break;
                            }

                        case OpCode.TRY:
                        case OpCode.TRY_L:
                            {
                                (int catchAddr, _) = Neo.Compiler.ControlFlow.JumpTarget.ComputeTryTarget(addr, instruction);
                                if (catchAddr >= methodStart && catchAddr < methodEnd)
                                    activeCatchTargets.Add(catchAddr);
                                break;
                            }

                        case OpCode.ENDTRY:
                        case OpCode.ENDTRY_L:
                            {
                                if (activeCatchTargets.Count > 0)
                                    activeCatchTargets.RemoveAt(activeCatchTargets.Count - 1);
                                break;
                            }

                        case OpCode.RET:
                            {
                                returnsWithoutWitness = true;
                                WitnessValue retVal = stack.Count > 0 ? stack[^1] : WitnessValue.Unknown;
                                returnedWitnessValue = JoinWitnessValue(returnedWitnessValue, retVal);
                                terminatedOrGuarded = true;
                                break;
                            }

                        case OpCode.JMP:
                        case OpCode.JMP_L:
                            {
                                handledTerminator = true;
                                int targetAddr = Neo.Compiler.ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                                if (contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(targetAddr, out BasicBlock? targetBlock))
                                {
                                    EnqueueBlock(
                                        targetBlock,
                                        new BlockEntryState(stack, locals, activeCatchTargets),
                                        methodStart,
                                        methodEnd,
                                        blockStates,
                                        pendingBlocks);
                                }
                                break;
                            }

                        case OpCode.JMPIF:
                        case OpCode.JMPIF_L:
                        case OpCode.JMPIFNOT:
                        case OpCode.JMPIFNOT_L:
                            {
                                handledTerminator = true;
                                bool jumpOnTrue = opCode is OpCode.JMPIF or OpCode.JMPIF_L;
                                WitnessValue condition = PopValue(stack);
                                BlockEntryState nextState = new(stack, locals, activeCatchTargets);

                                bool jumpEdgeUnguarded = jumpOnTrue
                                    ? !IsGuaranteedFalseWithoutWitness(condition)
                                    : !IsGuaranteedTrueWithoutWitness(condition);
                                bool fallthroughUnguarded = jumpOnTrue
                                    ? !IsGuaranteedTrueWithoutWitness(condition)
                                    : !IsGuaranteedFalseWithoutWitness(condition);

                                if (jumpEdgeUnguarded)
                                {
                                    int targetAddr = Neo.Compiler.ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                                    if (contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(targetAddr, out BasicBlock? targetBlock))
                                        EnqueueBlock(targetBlock, nextState, methodStart, methodEnd, blockStates, pendingBlocks);
                                }

                                if (fallthroughUnguarded && block.nextBlock != null)
                                    EnqueueBlock(block.nextBlock, nextState, methodStart, methodEnd, blockStates, pendingBlocks);
                                break;
                            }

                        case OpCode.JMPEQ:
                        case OpCode.JMPEQ_L:
                        case OpCode.JMPNE:
                        case OpCode.JMPNE_L:
                            {
                                handledTerminator = true;
                                WitnessValue right = PopValue(stack);
                                WitnessValue left = PopValue(stack);
                                WitnessValue? comparedCondition = null;
                                if (right == WitnessValue.ConstantFalse)
                                    comparedCondition = left;
                                else if (left == WitnessValue.ConstantFalse)
                                    comparedCondition = right;

                                BlockEntryState nextState = new(stack, locals, activeCatchTargets);
                                bool jumpOnEqualZero = opCode is OpCode.JMPEQ or OpCode.JMPEQ_L;

                                bool jumpEdgeUnguarded = true;
                                bool fallthroughUnguarded = true;
                                if (comparedCondition is WitnessValue cond)
                                {
                                    // Equal to 0 means cond is false; not equal to 0 means cond is true.
                                    jumpEdgeUnguarded = jumpOnEqualZero
                                        ? !IsGuaranteedTrueWithoutWitness(cond)
                                        : !IsGuaranteedFalseWithoutWitness(cond);
                                    fallthroughUnguarded = jumpOnEqualZero
                                        ? !IsGuaranteedFalseWithoutWitness(cond)
                                        : !IsGuaranteedTrueWithoutWitness(cond);
                                }

                                if (jumpEdgeUnguarded)
                                {
                                    int targetAddr = Neo.Compiler.ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                                    if (contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(targetAddr, out BasicBlock? targetBlock))
                                        EnqueueBlock(targetBlock, nextState, methodStart, methodEnd, blockStates, pendingBlocks);
                                }

                                if (fallthroughUnguarded && block.nextBlock != null)
                                    EnqueueBlock(block.nextBlock, nextState, methodStart, methodEnd, blockStates, pendingBlocks);
                                break;
                            }

                        case OpCode.DUP:
                            {
                                WitnessValue top = PeekValue(stack);
                                PushValue(stack, top);
                                break;
                            }

                        case OpCode.DROP:
                            PopValue(stack);
                            break;

                        case OpCode.NIP:
                            {
                                WitnessValue top = PopValue(stack);
                                PopValue(stack);
                                PushValue(stack, top);
                                break;
                            }

                        case OpCode.SWAP:
                            {
                                WitnessValue first = PopValue(stack);
                                WitnessValue second = PopValue(stack);
                                PushValue(stack, first);
                                PushValue(stack, second);
                                break;
                            }

                        case OpCode.OVER:
                            {
                                WitnessValue first = PopValue(stack);
                                WitnessValue second = PeekValue(stack);
                                PushValue(stack, first);
                                PushValue(stack, second);
                                break;
                            }

                        case OpCode.TUCK:
                            {
                                WitnessValue first = PopValue(stack);
                                WitnessValue second = PopValue(stack);
                                PushValue(stack, first);
                                PushValue(stack, second);
                                PushValue(stack, first);
                                break;
                            }

                        case OpCode.NOT:
                            PushValue(stack, InvertWitnessValue(PopValue(stack)));
                            break;

                        case OpCode.NZ:
                            PushValue(stack, PopValue(stack));
                            break;

                        case OpCode.CONVERT:
                            {
                                WitnessValue operand = PopValue(stack);
                                PushValue(stack, instruction.TokenU8 == (byte)VM.Types.StackItemType.Boolean
                                    ? operand
                                    : WitnessValue.Unknown);
                                break;
                            }

                        case OpCode.EQUAL:
                        case OpCode.NUMEQUAL:
                            {
                                WitnessValue right = PopValue(stack);
                                WitnessValue left = PopValue(stack);
                                PushValue(stack, EvaluateEquality(left, right, invert: false));
                                break;
                            }

                        case OpCode.NOTEQUAL:
                        case OpCode.NUMNOTEQUAL:
                            {
                                WitnessValue right = PopValue(stack);
                                WitnessValue left = PopValue(stack);
                                PushValue(stack, EvaluateEquality(left, right, invert: true));
                                break;
                            }

                        case OpCode.BOOLAND:
                            {
                                WitnessValue right = PopValue(stack);
                                WitnessValue left = PopValue(stack);
                                PushValue(stack, EvaluateBoolAnd(left, right));
                                break;
                            }

                        case OpCode.BOOLOR:
                            {
                                WitnessValue right = PopValue(stack);
                                WitnessValue left = PopValue(stack);
                                PushValue(stack, EvaluateBoolOr(left, right));
                                break;
                            }

                        default:
                            if (TryGetLocalStoreSlot(instruction, out byte storeSlot))
                            {
                                locals[storeSlot] = PopValue(stack);
                            }
                            else if (TryGetLocalLoadSlot(instruction, out byte loadSlot))
                            {
                                PushValue(stack, locals.TryGetValue(loadSlot, out WitnessValue val) ? val : WitnessValue.Unknown);
                            }
                            else if (TryGetConstantTruthValue(instruction, out bool truth))
                            {
                                PushValue(stack, truth ? WitnessValue.ConstantTrue : WitnessValue.ConstantFalse);
                            }
                            else if (IsSingleNonConstantPush(opCode))
                            {
                                PushValue(stack, WitnessValue.Unknown);
                            }
                            else
                            {
                                // Conservative fallback for complex stack/heap/syscall opcodes:
                                // local slots stay intact while transient evaluation-stack items become Unknown.
                                stack.Clear();
                            }
                            break;
                    }

                    if (terminatedOrGuarded || handledTerminator)
                        break;

                    addr += instruction.Size;
                }

                if (terminatedOrGuarded || handledTerminator)
                    continue;

                BlockEntryState outgoingState = new(stack, locals, activeCatchTargets);
                if (block.nextBlock != null)
                    EnqueueBlock(block.nextBlock, outgoingState, methodStart, methodEnd, blockStates, pendingBlocks);

                foreach (BasicBlock targetBlock in block.jumpTargetBlocks)
                    EnqueueBlock(targetBlock, outgoingState, methodStart, methodEnd, blockStates, pendingBlocks);
            }

            return new MethodAnalysisResult(
                hasUnguardedStorageWrite,
                hasUnguardedLifecycleCall,
                returnsWithoutWitness,
                returnedWitnessValue);
        }

        private static void EnqueueBlock(
            BasicBlock block,
            BlockEntryState incomingState,
            int methodStart,
            int methodEnd,
            Dictionary<BasicBlock, BlockEntryState> blockStates,
            Queue<BasicBlock> pendingBlocks)
        {
            if (!IsInMethod(block, methodStart, methodEnd))
                return;

            if (!blockStates.TryGetValue(block, out BlockEntryState? existing))
            {
                blockStates[block] = incomingState;
                pendingBlocks.Enqueue(block);
                return;
            }

            if (existing.MergeWith(incomingState))
                pendingBlocks.Enqueue(block);
        }

        private static bool IsGuaranteedFalseWithoutWitness(WitnessValue value)
            => value is WitnessValue.Positive or WitnessValue.ConstantFalse;

        private static bool IsGuaranteedTrueWithoutWitness(WitnessValue value)
            => value is WitnessValue.Negative or WitnessValue.ConstantTrue;

        private static WitnessValue InvertWitnessValue(WitnessValue value) => value switch
        {
            WitnessValue.ConstantFalse => WitnessValue.ConstantTrue,
            WitnessValue.ConstantTrue => WitnessValue.ConstantFalse,
            WitnessValue.Positive => WitnessValue.Negative,
            WitnessValue.Negative => WitnessValue.Positive,
            _ => WitnessValue.Unknown,
        };

        private static WitnessValue EvaluateEquality(WitnessValue left, WitnessValue right, bool invert)
        {
            WitnessValue result;
            if (right == WitnessValue.ConstantFalse)
                result = InvertWitnessValue(left);
            else if (left == WitnessValue.ConstantFalse)
                result = InvertWitnessValue(right);
            else if (right == WitnessValue.ConstantTrue && (left is WitnessValue.Positive or WitnessValue.Negative))
                result = left;
            else if (left == WitnessValue.ConstantTrue && (right is WitnessValue.Positive or WitnessValue.Negative))
                result = right;
            else
                return WitnessValue.Unknown;

            return invert ? InvertWitnessValue(result) : result;
        }

        private static WitnessValue EvaluateBoolAnd(WitnessValue left, WitnessValue right)
        {
            if (left == WitnessValue.ConstantFalse || right == WitnessValue.ConstantFalse)
                return WitnessValue.ConstantFalse;
            if (left == WitnessValue.Positive || right == WitnessValue.Positive)
                return WitnessValue.Positive;
            if (left == WitnessValue.Negative && right == WitnessValue.Negative)
                return WitnessValue.Negative;
            if (left == WitnessValue.ConstantTrue)
                return right;
            if (right == WitnessValue.ConstantTrue)
                return left;
            return WitnessValue.Unknown;
        }

        private static WitnessValue EvaluateBoolOr(WitnessValue left, WitnessValue right)
        {
            if (left == WitnessValue.ConstantTrue || right == WitnessValue.ConstantTrue)
                return WitnessValue.ConstantTrue;
            if (left == WitnessValue.Negative || right == WitnessValue.Negative)
                return WitnessValue.Negative;
            if (left == WitnessValue.Positive && right == WitnessValue.Positive)
                return WitnessValue.Positive;
            if (left == WitnessValue.ConstantFalse)
                return right;
            if (right == WitnessValue.ConstantFalse)
                return left;
            return WitnessValue.Unknown;
        }

        private static WitnessValue JoinWitnessValue(WitnessValue a, WitnessValue b)
        {
            if (a == WitnessValue.Unset)
                return b;
            if (b == WitnessValue.Unset || a == b)
                return a;
            if ((a == WitnessValue.ConstantFalse && b == WitnessValue.Positive)
                || (a == WitnessValue.Positive && b == WitnessValue.ConstantFalse))
                return WitnessValue.Positive;
            if ((a == WitnessValue.ConstantTrue && b == WitnessValue.Negative)
                || (a == WitnessValue.Negative && b == WitnessValue.ConstantTrue))
                return WitnessValue.Negative;
            return WitnessValue.Unknown;
        }

        private static void PushValue(List<WitnessValue> stack, WitnessValue value)
        {
            if (stack.Count >= MaxTrackedStackDepth)
                stack.RemoveAt(0);
            stack.Add(value == WitnessValue.Unset ? WitnessValue.Unknown : value);
        }

        private static WitnessValue PopValue(List<WitnessValue> stack)
        {
            if (stack.Count == 0)
                return WitnessValue.Unknown;
            WitnessValue top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return top;
        }

        private static WitnessValue PeekValue(List<WitnessValue> stack)
            => stack.Count > 0 ? stack[^1] : WitnessValue.Unknown;

        private static bool TryGetConstantTruthValue(VM.Instruction instruction, out bool truth)
        {
            OpCode opCode = instruction.OpCode;
            if (opCode is OpCode.PUSHF or OpCode.PUSH0 or OpCode.PUSHNULL)
            {
                truth = false;
                return true;
            }
            if (opCode == OpCode.PUSHT || (opCode >= OpCode.PUSH1 && opCode <= OpCode.PUSH16) || opCode == OpCode.PUSHM1)
            {
                truth = true;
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
                    truth = !new BigInteger(instruction.Operand.Span).IsZero;
                    return true;
                default:
                    truth = false;
                    return false;
            }
        }

        private static bool IsSingleNonConstantPush(OpCode opCode) => opCode switch
        {
            OpCode.PUSHA or OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4 => true,
            >= OpCode.LDARG0 and <= OpCode.LDARG6 => true,
            OpCode.LDARG => true,
            >= OpCode.LDSFLD0 and <= OpCode.LDSFLD6 => true,
            OpCode.LDSFLD => true,
            OpCode.NEWMAP or OpCode.NEWARRAY0 or OpCode.NEWSTRUCT0 or OpCode.DEPTH => true,
            _ => false,
        };

        private static bool TryGetLocalStoreSlot(VM.Instruction instruction, out byte slot)
        {
            switch (instruction.OpCode)
            {
                case >= OpCode.STLOC0 and <= OpCode.STLOC6:
                    slot = (byte)(instruction.OpCode - OpCode.STLOC0);
                    return true;
                case OpCode.STLOC:
                    slot = instruction.TokenU8;
                    return true;
                default:
                    slot = 0;
                    return false;
            }
        }

        private static bool TryGetLocalLoadSlot(VM.Instruction instruction, out byte slot)
        {
            switch (instruction.OpCode)
            {
                case >= OpCode.LDLOC0 and <= OpCode.LDLOC6:
                    slot = (byte)(instruction.OpCode - OpCode.LDLOC0);
                    return true;
                case OpCode.LDLOC:
                    slot = instruction.TokenU8;
                    return true;
                default:
                    slot = 0;
                    return false;
            }
        }

        private sealed class BlockEntryState
        {
            public static BlockEntryState Initial => new(new List<WitnessValue>(), new Dictionary<byte, WitnessValue>(), new List<int>());

            private List<WitnessValue> _stack;
            private readonly Dictionary<byte, WitnessValue> _locals;
            private readonly List<int> _catchTargets;

            public BlockEntryState(
                List<WitnessValue> stack,
                Dictionary<byte, WitnessValue> locals,
                List<int> catchTargets)
            {
                _stack = new List<WitnessValue>(stack);
                _locals = new Dictionary<byte, WitnessValue>(locals);
                _catchTargets = new List<int>(catchTargets);
            }

            public static BlockEntryState CreateConservative(List<int> catchTargets)
                => new(new List<WitnessValue>(), new Dictionary<byte, WitnessValue>(), catchTargets);

            public List<WitnessValue> CloneStack() => new(_stack);
            public Dictionary<byte, WitnessValue> CloneLocals() => new(_locals);
            public List<int> CloneCatchTargets() => new(_catchTargets);

            public bool MergeWith(BlockEntryState other)
            {
                bool changed = false;

                // Align evaluation-stack suffixes (from top of stack down).
                int minDepth = Math.Min(_stack.Count, other._stack.Count);
                if (_stack.Count != minDepth)
                {
                    _stack = _stack.GetRange(_stack.Count - minDepth, minDepth);
                    changed = true;
                }
                for (int i = 0; i < minDepth; i++)
                {
                    WitnessValue otherVal = other._stack[other._stack.Count - minDepth + i];
                    WitnessValue joined = JoinWitnessValue(_stack[i], otherVal);
                    if (joined != _stack[i])
                    {
                        _stack[i] = joined;
                        changed = true;
                    }
                }

                foreach (byte slot in _locals.Keys.ToArray())
                {
                    WitnessValue otherVal = other._locals.TryGetValue(slot, out WitnessValue v) ? v : WitnessValue.Unknown;
                    WitnessValue joined = JoinWitnessValue(_locals[slot], otherVal);
                    if (joined != _locals[slot])
                    {
                        if (joined == WitnessValue.Unknown)
                            _locals.Remove(slot);
                        else
                            _locals[slot] = joined;
                        changed = true;
                    }
                }

                foreach (int catchTarget in other._catchTargets)
                {
                    if (!_catchTargets.Contains(catchTarget))
                    {
                        _catchTargets.Add(catchTarget);
                        changed = true;
                    }
                }

                return changed;
            }
        }

        private static bool IsInMethod(BasicBlock block, int methodStart, int methodEnd)
            => block.startAddr >= methodStart && block.startAddr < methodEnd;

        private readonly struct MethodAnalysisResult : IEquatable<MethodAnalysisResult>
        {
            public bool HasUnguardedStorageWrite { get; }
            public bool HasUnguardedLifecycleCall { get; }
            public bool ReturnsWithoutWitness { get; }
            public WitnessValue ReturnedWitnessValue { get; }

            public MethodAnalysisResult(
                bool hasUnguardedStorageWrite,
                bool hasUnguardedLifecycleCall,
                bool returnsWithoutWitness,
                WitnessValue returnedWitnessValue)
            {
                HasUnguardedStorageWrite = hasUnguardedStorageWrite;
                HasUnguardedLifecycleCall = hasUnguardedLifecycleCall;
                ReturnsWithoutWitness = returnsWithoutWitness;
                ReturnedWitnessValue = returnedWitnessValue;
            }

            public MethodAnalysisResult Union(MethodAnalysisResult other)
                => new(
                    HasUnguardedStorageWrite || other.HasUnguardedStorageWrite,
                    HasUnguardedLifecycleCall || other.HasUnguardedLifecycleCall,
                    ReturnsWithoutWitness || other.ReturnsWithoutWitness,
                    JoinWitnessValue(ReturnedWitnessValue, other.ReturnedWitnessValue));

            public bool Equals(MethodAnalysisResult other)
                => HasUnguardedStorageWrite == other.HasUnguardedStorageWrite
                    && HasUnguardedLifecycleCall == other.HasUnguardedLifecycleCall
                    && ReturnsWithoutWitness == other.ReturnsWithoutWitness
                    && ReturnedWitnessValue == other.ReturnedWitnessValue;
        }

        private static readonly byte[] s_updateMethodBytes = System.Text.Encoding.UTF8.GetBytes("update");
        private static readonly byte[] s_destroyMethodBytes = System.Text.Encoding.UTF8.GetBytes("destroy");

        /// <summary>
        /// Returns <see langword="true"/> when the CALLT token at <paramref name="tokenId"/> targets
        /// <c>ContractManagement.update</c> or <c>destroy</c> with the <see cref="CallFlags.WriteStates"/>
        /// flag set (the only call shapes that mutate or remove contract state).
        /// </summary>
        private static bool IsContractManagementLifecycleToken(NefFile nef, ushort tokenId)
        {
            if (tokenId >= nef.Tokens.Length)
                return false;
            MethodToken token = nef.Tokens[tokenId];
            return token.Hash == NativeContract.ContractManagement.Hash
                && (token.Method == "update" || token.Method == "destroy")
                && (token.CallFlags & CallFlags.WriteStates) != 0;
        }

        /// <summary>
        /// Returns <see langword="true"/> when the System.Contract.Call syscall at
        /// <paramref name="syscallIndex"/> is preceded by the constant operand pushes that target
        /// <c>ContractManagement.update</c> or <c>destroy</c>, mirroring <see cref="UpdateAnalyzer"/>.
        /// </summary>
        private static bool IsContractManagementLifecycleSyscall(
            (int addr, VM.Instruction instruction)[] instructions, int syscallIndex)
        {
            if (syscallIndex < 2)
                return false;

            VM.Instruction methodPush = instructions[syscallIndex - 2].instruction;
            VM.Instruction hashPush = instructions[syscallIndex - 1].instruction;

            if (methodPush.OpCode != OpCode.PUSHDATA1 || hashPush.OpCode != OpCode.PUSHDATA1)
                return false;

            if (!hashPush.Operand.Span.SequenceEqual(NativeContract.ContractManagement.Hash.GetSpan()))
                return false;

            ReadOnlySpan<byte> method = methodPush.Operand.Span;
            return method.SequenceEqual(s_updateMethodBytes) || method.SequenceEqual(s_destroyMethodBytes);
        }

        private static int GetMethodEnd(int methodStart, int[] sortedOffsets)
        {
            int methodIndex = Array.BinarySearch(sortedOffsets, methodStart);
            if (methodIndex < 0)
                methodIndex = ~methodIndex;

            return methodIndex + 1 < sortedOffsets.Length
                ? sortedOffsets[methodIndex + 1]
                : int.MaxValue;
        }
    }
}
