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
using System.Buffers.Binary;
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
        /// <item><see cref="ConstantBoolFalse"/> / <see cref="ConstantBoolTrue"/>: Boolean constants.</item>
        /// <item><see cref="ConstantIntZero"/> / <see cref="ConstantIntOne"/> / <see cref="ConstantOtherInt"/>: Integer constants.</item>
        /// <item><see cref="ConstantNull"/>: Null constant (falsy in branches, never <c>EQUAL</c> to a boolean).</item>
        /// <item><see cref="Positive"/>: True only when a witness check succeeded.</item>
        /// <item><see cref="Negative"/>: False only when a witness check succeeded.</item>
        /// <item><see cref="Unknown"/>: Arbitrary value that can be true or false without a witness.</item>
        /// </list>
        /// </summary>
        private enum WitnessValue : byte
        {
            Unset = 0,
            ConstantBoolFalse = 1,
            ConstantBoolTrue = 2,
            ConstantIntZero = 3,
            ConstantIntOne = 4,
            ConstantNull = 5,
            ConstantOtherInt = 6,
            Positive = 7,
            Negative = 8,
            Unknown = 9,
        }

        private readonly record struct TryHandlerFrame(
            int CatchAddr,
            int FinallyAddr,
            bool IsFinally = false);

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
            (HashSet<int> witnessGuaranteedMethods, HashSet<int> throwingMethods, Dictionary<int, WitnessValue> witnessPredicateMethods) =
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
                        throwingMethods,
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

        private static (HashSet<int> GuaranteedMethods, HashSet<int> ThrowingMethods, Dictionary<int, WitnessValue> PredicateMethods) FindWitnessHelperSummaries(
            int[] sortedOffsets,
            ContractInBasicBlocks contractInBasicBlocks,
            HashSet<int> normallyReturningMethods,
            HashSet<int> checkWitnessAddresses)
        {
            HashSet<int> witnessGuaranteedMethods = new();
            HashSet<int> throwingMethods = new();
            Dictionary<int, WitnessValue> witnessPredicateMethods = new();
            HashSet<int> invalidatedPredicates = new();
            Dictionary<int, MethodAnalysisResult> noMethodResults = new();
            HashSet<int> noSinkAddresses = new();

            // Outer fixed point monotonically grows proven witness-guaranteed methods and refines
            // witness predicates. For each outer state, the inner fixed point computes catchable
            // exception summaries across ALL static helpers (not only witness-guaranteed helpers)
            // so a try/catch around a throwing non-enforcing helper is never treated as unreachable.
            bool outerChanged;
            do
            {
                outerChanged = false;
                throwingMethods = new HashSet<int>();
                Dictionary<int, MethodAnalysisResult> summaryResults = new();
                bool innerChanged;
                do
                {
                    innerChanged = false;
                    foreach (int methodStart in sortedOffsets)
                    {
                        MethodAnalysisResult result = AnalyzeMethod(
                            methodStart,
                            GetMethodEnd(methodStart, sortedOffsets),
                            contractInBasicBlocks,
                            noMethodResults,
                            witnessGuaranteedMethods,
                            throwingMethods,
                            witnessPredicateMethods,
                            noSinkAddresses,
                            noSinkAddresses,
                            checkWitnessAddresses);

                        summaryResults[methodStart] = result;
                        if (result.ThrowsWithoutWitness && throwingMethods.Add(methodStart))
                            innerChanged = true;
                    }
                }
                while (innerChanged);

                foreach (int methodStart in sortedOffsets)
                {
                    if (!normallyReturningMethods.Contains(methodStart))
                        continue;

                    MethodAnalysisResult result = summaryResults[methodStart];
                    if (!result.ReturnsWithoutWitness)
                    {
                        if (witnessGuaranteedMethods.Add(methodStart))
                        {
                            witnessPredicateMethods.Remove(methodStart);
                            outerChanged = true;
                        }
                        continue;
                    }

                    if (witnessPredicateMethods.TryGetValue(methodStart, out WitnessValue existing))
                    {
                        if (JoinWitnessValue(existing, result.ReturnedWitnessValue) != existing)
                        {
                            witnessPredicateMethods.Remove(methodStart);
                            invalidatedPredicates.Add(methodStart);
                            outerChanged = true;
                        }
                    }
                    else if (!invalidatedPredicates.Contains(methodStart)
                        && result.ReturnedWitnessValue is WitnessValue.Positive or WitnessValue.Negative)
                    {
                        witnessPredicateMethods[methodStart] = result.ReturnedWitnessValue;
                        outerChanged = true;
                    }
                }
            }
            while (outerChanged);

            return (witnessGuaranteedMethods, throwingMethods, witnessPredicateMethods);
        }

        private static MethodAnalysisResult AnalyzeMethod(
            int methodStart,
            int methodEnd,
            ContractInBasicBlocks contractInBasicBlocks,
            IReadOnlyDictionary<int, MethodAnalysisResult> methodResults,
            HashSet<int> witnessGuaranteedMethods,
            HashSet<int> throwingMethods,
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
            bool throwsWithoutWitness = false;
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
                List<TryHandlerFrame> activeTryFrames = entryState.CloneTryFrames();
                Dictionary<int, HashSet<int>> finallyEndPointers = entryState.CloneFinallyEndPointers();
                HashSet<int> exceptionalFinallyAddrs = entryState.CloneExceptionalFinallyAddrs();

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
                        bool calleeThrowsWithoutWitness = throwingMethods.Contains(target);
                        if (methodResults.TryGetValue(target, out MethodAnalysisResult calledMethodResult))
                        {
                            hasUnguardedStorageWrite |= calledMethodResult.HasUnguardedStorageWrite;
                            hasUnguardedLifecycleCall |= calledMethodResult.HasUnguardedLifecycleCall;
                            calleeThrowsWithoutWitness |= calledMethodResult.ThrowsWithoutWitness;
                        }

                        if (calleeThrowsWithoutWitness
                            && !EnqueueExceptionHandlers(activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs, contractInBasicBlocks, methodStart, methodEnd, blockStates, pendingBlocks))
                        {
                            throwsWithoutWitness = true;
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

                    if (CanThrowCatchableException(instruction)
                        && !EnqueueExceptionHandlers(activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs, contractInBasicBlocks, methodStart, methodEnd, blockStates, pendingBlocks))
                    {
                        throwsWithoutWitness = true;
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
                                if (!EnqueueExceptionHandlers(activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs, contractInBasicBlocks, methodStart, methodEnd, blockStates, pendingBlocks))
                                    throwsWithoutWitness = true;
                                terminatedOrGuarded = true;
                                break;
                            }

                        case OpCode.TRY:
                        case OpCode.TRY_L:
                            {
                                (int catchAddr, int finallyAddr) = Neo.Compiler.ControlFlow.JumpTarget.ComputeTryTarget(addr, instruction);
                                int validCatch = catchAddr >= methodStart && catchAddr < methodEnd ? catchAddr : -1;
                                int validFinally = finallyAddr >= methodStart && finallyAddr < methodEnd ? finallyAddr : -1;
                                if (validCatch >= 0 || validFinally >= 0)
                                    activeTryFrames.Add(new TryHandlerFrame(validCatch, validFinally));
                                break;
                            }

                        case OpCode.ENDTRY:
                        case OpCode.ENDTRY_L:
                            {
                                handledTerminator = true;
                                int endPointer = Neo.Compiler.ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                                int targetAddr = endPointer;
                                if (activeTryFrames.Count > 0)
                                {
                                    TryHandlerFrame ended = activeTryFrames[^1];
                                    activeTryFrames.RemoveAt(activeTryFrames.Count - 1);
                                    if (!ended.IsFinally && ended.FinallyAddr >= 0)
                                    {
                                        activeTryFrames.Add(new TryHandlerFrame(-1, ended.FinallyAddr, IsFinally: true));
                                        if (!finallyEndPointers.TryGetValue(ended.FinallyAddr, out HashSet<int>? endTargets))
                                        {
                                            endTargets = new HashSet<int>();
                                            finallyEndPointers[ended.FinallyAddr] = endTargets;
                                        }
                                        endTargets.Add(endPointer);
                                        exceptionalFinallyAddrs.Remove(ended.FinallyAddr);
                                        targetAddr = ended.FinallyAddr;
                                    }
                                }

                                if (contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(targetAddr, out BasicBlock? endTryTarget))
                                {
                                    EnqueueBlock(
                                        endTryTarget,
                                        new BlockEntryState(stack, locals, activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs),
                                        methodStart,
                                        methodEnd,
                                        blockStates,
                                        pendingBlocks);
                                }
                                break;
                            }

                        case OpCode.ENDFINALLY:
                            {
                                handledTerminator = true;
                                if (activeTryFrames.Count > 0 && activeTryFrames[^1].IsFinally)
                                {
                                    TryHandlerFrame ended = activeTryFrames[^1];
                                    activeTryFrames.RemoveAt(activeTryFrames.Count - 1);
                                    bool hadNormalEnd = finallyEndPointers.Remove(ended.FinallyAddr, out HashSet<int>? endTargets)
                                        && endTargets.Count > 0;
                                    bool hadPendingException = exceptionalFinallyAddrs.Remove(ended.FinallyAddr);

                                    if (hadNormalEnd)
                                    {
                                        BlockEntryState nextState = new(stack, locals, activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs);
                                        foreach (int endAddr in endTargets!)
                                        {
                                            if (contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(endAddr, out BasicBlock? endBlock))
                                                EnqueueBlock(endBlock, nextState, methodStart, methodEnd, blockStates, pendingBlocks);
                                        }
                                    }

                                    if (hadPendingException
                                        && !EnqueueExceptionHandlers(activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs, contractInBasicBlocks, methodStart, methodEnd, blockStates, pendingBlocks))
                                    {
                                        throwsWithoutWitness = true;
                                    }
                                }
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
                                        new BlockEntryState(stack, locals, activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs),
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
                                BlockEntryState nextState = new(stack, locals, activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs);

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
                                bool invert = opCode is OpCode.JMPNE or OpCode.JMPNE_L;
                                WitnessValue branchCondition = EvaluateEquality(left, right, numeric: true, invert);

                                BlockEntryState nextState = new(stack, locals, activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs);
                                bool jumpEdgeUnguarded = !IsGuaranteedFalseWithoutWitness(branchCondition);
                                bool fallthroughUnguarded = !IsGuaranteedTrueWithoutWitness(branchCondition);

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

                        case OpCode.JMPGT:
                        case OpCode.JMPGT_L:
                        case OpCode.JMPGE:
                        case OpCode.JMPGE_L:
                        case OpCode.JMPLT:
                        case OpCode.JMPLT_L:
                        case OpCode.JMPLE:
                        case OpCode.JMPLE_L:
                            {
                                handledTerminator = true;
                                PopValue(stack);
                                PopValue(stack);
                                BlockEntryState nextState = new(stack, locals, activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs);

                                int targetAddr = Neo.Compiler.ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                                if (contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(targetAddr, out BasicBlock? targetBlock))
                                    EnqueueBlock(targetBlock, nextState, methodStart, methodEnd, blockStates, pendingBlocks);

                                if (block.nextBlock != null)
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
                            PushValue(stack, NormalizeToBoolean(PopValue(stack)));
                            break;

                        case OpCode.CONVERT:
                            {
                                WitnessValue operand = PopValue(stack);
                                PushValue(stack, instruction.TokenU8 == (byte)VM.Types.StackItemType.Boolean
                                    ? NormalizeToBoolean(operand)
                                    : WitnessValue.Unknown);
                                break;
                            }

                        case OpCode.EQUAL:
                        case OpCode.NOTEQUAL:
                        case OpCode.NUMEQUAL:
                        case OpCode.NUMNOTEQUAL:
                            {
                                WitnessValue right = PopValue(stack);
                                WitnessValue left = PopValue(stack);
                                bool numeric = opCode is OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL;
                                bool invert = opCode is OpCode.NOTEQUAL or OpCode.NUMNOTEQUAL;
                                PushValue(stack, EvaluateEquality(left, right, numeric, invert));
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
                            else if (TryGetConstantValue(instruction, out WitnessValue constantValue))
                            {
                                PushValue(stack, constantValue);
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

                if (block.nextBlock != null)
                {
                    BlockEntryState outgoingState = new(stack, locals, activeTryFrames, finallyEndPointers, exceptionalFinallyAddrs);
                    EnqueueBlock(block.nextBlock, outgoingState, methodStart, methodEnd, blockStates, pendingBlocks);
                }
            }

            return new MethodAnalysisResult(
                hasUnguardedStorageWrite,
                hasUnguardedLifecycleCall,
                returnsWithoutWitness,
                throwsWithoutWitness,
                returnedWitnessValue);
        }

        private static bool CanThrowCatchableException(VM.Instruction instruction)
        {
            // Only opcodes that route errors through NeoVM's ExecuteThrow can enter a catch handler.
            // Host CLR exceptions (e.g. DIV/MOD/CONVERT/UNPACK) trigger OnFault and halt the VM in FAULT.
            switch (instruction.OpCode)
            {
                case OpCode.CALLT:
                case OpCode.CALLA:
                case OpCode.PICKITEM:
                case OpCode.SETITEM:
                    return true;

                case OpCode.SYSCALL:
                    if (instruction.Operand.Length == 4)
                    {
                        uint hash = BinaryPrimitives.ReadUInt32LittleEndian(instruction.Operand.Span);
                        return hash == ApplicationEngine.System_Contract_Call.Hash
                            || hash == ApplicationEngine.System_Runtime_LoadScript.Hash;
                    }
                    return false;

                default:
                    return false;
            }
        }

        private static bool EnqueueExceptionHandlers(
            List<TryHandlerFrame> activeTryFrames,
            Dictionary<int, HashSet<int>> finallyEndPointers,
            HashSet<int> exceptionalFinallyAddrs,
            ContractInBasicBlocks contractInBasicBlocks,
            int methodStart,
            int methodEnd,
            Dictionary<BasicBlock, BlockEntryState> blockStates,
            Queue<BasicBlock> pendingBlocks)
        {
            for (int i = activeTryFrames.Count - 1; i >= 0; i--)
            {
                TryHandlerFrame frame = activeTryFrames[i];
                if (frame.IsFinally)
                    continue;

                List<TryHandlerFrame> outerFrames = activeTryFrames.GetRange(0, i);

                if (frame.CatchAddr >= 0
                    && contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(frame.CatchAddr, out BasicBlock? catchBlock))
                {
                    // Entering a catch block retains a CATCH frame on the VM try stack so its ENDTRY
                    // pops only this catch scope (and a rethrow still runs this try's finally).
                    List<TryHandlerFrame> catchFrames = new(outerFrames.Count + 1);
                    catchFrames.AddRange(outerFrames);
                    catchFrames.Add(new TryHandlerFrame(-1, frame.FinallyAddr));
                    EnqueueBlock(
                        catchBlock,
                        BlockEntryState.CreateConservative(catchFrames, finallyEndPointers, exceptionalFinallyAddrs),
                        methodStart,
                        methodEnd,
                        blockStates,
                        pendingBlocks);
                    return true;
                }

                if (frame.FinallyAddr >= 0
                    && contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(frame.FinallyAddr, out BasicBlock? finallyBlock))
                {
                    List<TryHandlerFrame> finallyFrames = new(outerFrames.Count + 1);
                    finallyFrames.AddRange(outerFrames);
                    finallyFrames.Add(new TryHandlerFrame(-1, frame.FinallyAddr, IsFinally: true));
                    Dictionary<int, HashSet<int>> exceptionalFinallyEndPointers = BlockEntryState.CloneFinallyEndPointers(finallyEndPointers);
                    exceptionalFinallyEndPointers.Remove(frame.FinallyAddr);
                    HashSet<int> nextExceptionalFinally = new(exceptionalFinallyAddrs) { frame.FinallyAddr };
                    EnqueueBlock(
                        finallyBlock,
                        BlockEntryState.CreateConservative(finallyFrames, exceptionalFinallyEndPointers, nextExceptionalFinally),
                        methodStart,
                        methodEnd,
                        blockStates,
                        pendingBlocks);
                    return true;
                }
            }

            return false;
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

        private static bool IsConstantFalsy(WitnessValue value)
            => value is WitnessValue.ConstantBoolFalse or WitnessValue.ConstantIntZero or WitnessValue.ConstantNull;

        private static bool IsConstantTruthy(WitnessValue value)
            => value is WitnessValue.ConstantBoolTrue or WitnessValue.ConstantIntOne or WitnessValue.ConstantOtherInt;

        private static bool IsGuaranteedFalseWithoutWitness(WitnessValue value)
            => value == WitnessValue.Positive || IsConstantFalsy(value);

        private static bool IsGuaranteedTrueWithoutWitness(WitnessValue value)
            => value == WitnessValue.Negative || IsConstantTruthy(value);

        private static WitnessValue NormalizeToBoolean(WitnessValue value) => value switch
        {
            WitnessValue.Positive => WitnessValue.Positive,
            WitnessValue.Negative => WitnessValue.Negative,
            _ when IsConstantFalsy(value) => WitnessValue.ConstantBoolFalse,
            _ when IsConstantTruthy(value) => WitnessValue.ConstantBoolTrue,
            _ => WitnessValue.Unknown,
        };

        private static WitnessValue InvertWitnessValue(WitnessValue value) => value switch
        {
            WitnessValue.Positive => WitnessValue.Negative,
            WitnessValue.Negative => WitnessValue.Positive,
            _ when IsConstantFalsy(value) => WitnessValue.ConstantBoolTrue,
            _ when IsConstantTruthy(value) => WitnessValue.ConstantBoolFalse,
            _ => WitnessValue.Unknown,
        };

        private static WitnessValue EvaluateEquality(WitnessValue left, WitnessValue right, bool numeric, bool invert)
        {
            WitnessValue witness;
            WitnessValue other;
            if (left is WitnessValue.Positive or WitnessValue.Negative)
            {
                witness = left;
                other = right;
            }
            else if (right is WitnessValue.Positive or WitnessValue.Negative)
            {
                witness = right;
                other = left;
            }
            else
            {
                return WitnessValue.Unknown;
            }

            WitnessValue result = other switch
            {
                WitnessValue.ConstantBoolFalse => InvertWitnessValue(witness),
                WitnessValue.ConstantBoolTrue => witness,
                WitnessValue.ConstantIntZero => numeric ? InvertWitnessValue(witness) : WitnessValue.ConstantBoolFalse,
                WitnessValue.ConstantIntOne => numeric ? witness : WitnessValue.ConstantBoolFalse,
                WitnessValue.ConstantOtherInt => WitnessValue.ConstantBoolFalse,
                WitnessValue.ConstantNull => numeric ? WitnessValue.Unknown : WitnessValue.ConstantBoolFalse,
                _ => WitnessValue.Unknown,
            };

            if (result == WitnessValue.Unknown)
                return WitnessValue.Unknown;

            return invert ? InvertWitnessValue(result) : result;
        }

        private static WitnessValue EvaluateBoolAnd(WitnessValue left, WitnessValue right)
        {
            if (IsConstantFalsy(left) || IsConstantFalsy(right))
                return WitnessValue.ConstantBoolFalse;
            if (left == WitnessValue.Positive || right == WitnessValue.Positive)
                return WitnessValue.Positive;
            if (left == WitnessValue.Negative && right == WitnessValue.Negative)
                return WitnessValue.Negative;
            if (IsConstantTruthy(left))
                return NormalizeToBoolean(right);
            if (IsConstantTruthy(right))
                return NormalizeToBoolean(left);
            return WitnessValue.Unknown;
        }

        private static WitnessValue EvaluateBoolOr(WitnessValue left, WitnessValue right)
        {
            if (IsConstantTruthy(left) || IsConstantTruthy(right))
                return WitnessValue.ConstantBoolTrue;
            if (left == WitnessValue.Negative || right == WitnessValue.Negative)
                return WitnessValue.Negative;
            if (left == WitnessValue.Positive && right == WitnessValue.Positive)
                return WitnessValue.Positive;
            if (IsConstantFalsy(left))
                return NormalizeToBoolean(right);
            if (IsConstantFalsy(right))
                return NormalizeToBoolean(left);
            return WitnessValue.Unknown;
        }

        private static WitnessValue JoinWitnessValue(WitnessValue a, WitnessValue b)
        {
            if (a == WitnessValue.Unset)
                return b;
            if (b == WitnessValue.Unset || a == b)
                return a;
            if ((a == WitnessValue.ConstantBoolFalse && b == WitnessValue.Positive)
                || (a == WitnessValue.Positive && b == WitnessValue.ConstantBoolFalse))
                return WitnessValue.Positive;
            if ((a == WitnessValue.ConstantBoolTrue && b == WitnessValue.Negative)
                || (a == WitnessValue.Negative && b == WitnessValue.ConstantBoolTrue))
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

        private static bool TryGetConstantValue(VM.Instruction instruction, out WitnessValue constant)
        {
            OpCode opCode = instruction.OpCode;
            switch (opCode)
            {
                case OpCode.PUSHF:
                    constant = WitnessValue.ConstantBoolFalse;
                    return true;
                case OpCode.PUSHT:
                    constant = WitnessValue.ConstantBoolTrue;
                    return true;
                case OpCode.PUSH0:
                    constant = WitnessValue.ConstantIntZero;
                    return true;
                case OpCode.PUSH1:
                    constant = WitnessValue.ConstantIntOne;
                    return true;
                case OpCode.PUSHNULL:
                    constant = WitnessValue.ConstantNull;
                    return true;
                case OpCode.PUSHM1:
                case >= OpCode.PUSH2 and <= OpCode.PUSH16:
                    constant = WitnessValue.ConstantOtherInt;
                    return true;
                case OpCode.PUSHINT8:
                case OpCode.PUSHINT16:
                case OpCode.PUSHINT32:
                case OpCode.PUSHINT64:
                case OpCode.PUSHINT128:
                case OpCode.PUSHINT256:
                    BigInteger value = new(instruction.Operand.Span);
                    constant = value.IsZero
                        ? WitnessValue.ConstantIntZero
                        : value.IsOne
                            ? WitnessValue.ConstantIntOne
                            : WitnessValue.ConstantOtherInt;
                    return true;
                default:
                    constant = WitnessValue.Unset;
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
            public static BlockEntryState Initial => new(
                new List<WitnessValue>(),
                new Dictionary<byte, WitnessValue>(),
                new List<TryHandlerFrame>(),
                new Dictionary<int, HashSet<int>>(),
                new HashSet<int>());

            private List<WitnessValue> _stack;
            private readonly Dictionary<byte, WitnessValue> _locals;
            private readonly List<TryHandlerFrame> _tryFrames;
            private readonly Dictionary<int, HashSet<int>> _finallyEndPointers;
            private readonly HashSet<int> _exceptionalFinallyAddrs;

            public BlockEntryState(
                List<WitnessValue> stack,
                Dictionary<byte, WitnessValue> locals,
                List<TryHandlerFrame> tryFrames,
                Dictionary<int, HashSet<int>> finallyEndPointers,
                HashSet<int> exceptionalFinallyAddrs)
            {
                _stack = new List<WitnessValue>(stack);
                _locals = new Dictionary<byte, WitnessValue>(locals);
                _tryFrames = new List<TryHandlerFrame>(tryFrames);
                _finallyEndPointers = CloneFinallyEndPointers(finallyEndPointers);
                _exceptionalFinallyAddrs = new HashSet<int>(exceptionalFinallyAddrs);
            }

            public static BlockEntryState CreateConservative(
                List<TryHandlerFrame> tryFrames,
                Dictionary<int, HashSet<int>> finallyEndPointers,
                HashSet<int> exceptionalFinallyAddrs)
                => new(new List<WitnessValue>(), new Dictionary<byte, WitnessValue>(), tryFrames, finallyEndPointers, exceptionalFinallyAddrs);

            public List<WitnessValue> CloneStack() => new(_stack);
            public Dictionary<byte, WitnessValue> CloneLocals() => new(_locals);
            public List<TryHandlerFrame> CloneTryFrames() => new(_tryFrames);
            public Dictionary<int, HashSet<int>> CloneFinallyEndPointers() => CloneFinallyEndPointers(_finallyEndPointers);
            public HashSet<int> CloneExceptionalFinallyAddrs() => new(_exceptionalFinallyAddrs);

            public static Dictionary<int, HashSet<int>> CloneFinallyEndPointers(Dictionary<int, HashSet<int>> source)
            {
                Dictionary<int, HashSet<int>> copy = new(source.Count);
                foreach ((int finallyAddr, HashSet<int> targets) in source)
                    copy[finallyAddr] = new HashSet<int>(targets);
                return copy;
            }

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

                foreach (TryHandlerFrame tryFrame in other._tryFrames)
                {
                    if (!_tryFrames.Contains(tryFrame))
                    {
                        _tryFrames.Add(tryFrame);
                        changed = true;
                    }
                }

                foreach ((int finallyAddr, HashSet<int> otherTargets) in other._finallyEndPointers)
                {
                    if (!_finallyEndPointers.TryGetValue(finallyAddr, out HashSet<int>? existingTargets))
                    {
                        _finallyEndPointers[finallyAddr] = new HashSet<int>(otherTargets);
                        changed = true;
                        continue;
                    }

                    foreach (int target in otherTargets)
                    {
                        if (existingTargets.Add(target))
                            changed = true;
                    }
                }

                foreach (int finallyAddr in other._exceptionalFinallyAddrs)
                {
                    if (_exceptionalFinallyAddrs.Add(finallyAddr))
                        changed = true;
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
            public bool ThrowsWithoutWitness { get; }
            public WitnessValue ReturnedWitnessValue { get; }

            public MethodAnalysisResult(
                bool hasUnguardedStorageWrite,
                bool hasUnguardedLifecycleCall,
                bool returnsWithoutWitness,
                bool throwsWithoutWitness,
                WitnessValue returnedWitnessValue)
            {
                HasUnguardedStorageWrite = hasUnguardedStorageWrite;
                HasUnguardedLifecycleCall = hasUnguardedLifecycleCall;
                ReturnsWithoutWitness = returnsWithoutWitness;
                ThrowsWithoutWitness = throwsWithoutWitness;
                ReturnedWitnessValue = returnedWitnessValue;
            }

            public MethodAnalysisResult Union(MethodAnalysisResult other)
                => new(
                    HasUnguardedStorageWrite || other.HasUnguardedStorageWrite,
                    HasUnguardedLifecycleCall || other.HasUnguardedLifecycleCall,
                    ReturnsWithoutWitness || other.ReturnsWithoutWitness,
                    ThrowsWithoutWitness || other.ThrowsWithoutWitness,
                    JoinWitnessValue(ReturnedWitnessValue, other.ReturnedWitnessValue));

            public bool Equals(MethodAnalysisResult other)
                => HasUnguardedStorageWrite == other.HasUnguardedStorageWrite
                    && HasUnguardedLifecycleCall == other.HasUnguardedLifecycleCall
                    && ReturnsWithoutWitness == other.ReturnsWithoutWitness
                    && ThrowsWithoutWitness == other.ThrowsWithoutWitness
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
