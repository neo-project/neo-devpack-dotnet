// Copyright (C) 2015-2026 The Neo Project.
//
// InstructionCoverage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using static Neo.Compiler.ControlFlow.JumpTarget;
using static Neo.Compiler.ControlFlow.OpCodeTypes;
using VmInstruction = Neo.VM.Instruction;

namespace Neo.Compiler.ControlFlow
{
    [Flags]
    public enum TryType
    {
        NONE = 1 << 0,
        TRY = 1 << 1,
        CATCH = 1 << 2,
        FINALLY = 1 << 3,
    }

    [DebuggerDisplay("{catchAddr}, {finallyAddr}, {tryType}, {continueAfterFinally}")]
    public struct TryState
    {
        public int catchAddr { get; init; }
        public int finallyAddr { get; init; }
        public TryType tryType { get; init; }
        public bool continueAfterFinally { get; init; }

        public TryState(int catchAddr, int finallyAddr, TryType tryStateType, bool continueAfterFinally)
        {
            this.catchAddr = catchAddr;
            this.finallyAddr = finallyAddr;
            this.tryType = tryStateType;
            this.continueAfterFinally = continueAfterFinally;
        }

        internal void Deconstruct(out int catchAddr, out int finallyAddr,
            out TryType tryStackType, out bool continueAfterFinally)
        {
            catchAddr = this.catchAddr;
            finallyAddr = this.finallyAddr;
            tryStackType = this.tryType;
            continueAfterFinally = this.continueAfterFinally;
        }
    }

    public enum BranchType
    {
        OK = 1,     // One of the branches may return without exception
        THROW = 2,  // All branches surely have exceptions, but can be caught
        ABORT = 3,  // All branches abort, and cannot be caught
        UNCOVERED = 4,
    }

    public class InstructionCoverage
    {
        internal const int MaxControlFlowAnalysisDepth = 1024;

        Script script;
        // Starting from the address, whether the call will surely throw or surely abort, or may be OK
        public Dictionary<int, BranchType> coveredMap { get; protected set; }

        // key: starting address of basic block
        // value: addr -> instruction of all instructions in this basic block
        public Dictionary<int, Dictionary<int, VmInstruction>> basicBlocksInDict { get; protected set; }

        // key: starting address of basic block
        // value: starting address of the next basic block,
        //   which is reached by increased instruction pointer in normal execution
        public Dictionary<int, int> basicBlockContinuation { get; protected set; } = new();

        // key: starting address of basic block
        // value: starting address of basic blocks that is jumped to, from this basic block
        public Dictionary<int, HashSet<int>> basicBlockJump { get; protected set; } = new();
        public List<(int a, VmInstruction i)> addressAndInstructions { get; init; }
        public Dictionary<int, VmInstruction> addressToInstructions { get; init; }
        public Dictionary<VmInstruction, VmInstruction> jumpInstructionSourceToTargets { get; init; }
        public Dictionary<VmInstruction, (VmInstruction, VmInstruction)> tryInstructionSourceToTargets { get; init; }
        /// <summary>
        /// key: target of all kinds of instruction that has 1 or 2 jump targets
        /// value: sources of that jump target
        /// </summary>
        public Dictionary<VmInstruction, HashSet<VmInstruction>> jumpTargetToSources { get; init; }
        public Dictionary<int, EntryType> pushaTargets { get; init; }
        public Dictionary<int, EntryType> entryPointsByMethod { get; init; }

        public InstructionCoverage(NefFile nef, ContractManifest manifest)
        {
            this.script = nef.Script;
            coveredMap = new();
            basicBlocksInDict = new();
            addressAndInstructions = script.EnumerateInstructions().ToList();
            addressToInstructions = addressAndInstructions.ToDictionary(e => e.a, e => e.i);
            (jumpInstructionSourceToTargets, tryInstructionSourceToTargets, jumpTargetToSources) =
                FindAllJumpAndTrySourceToTargets(addressAndInstructions);
            pushaTargets = EntryPoint.EntryPointsByPusha(nef);
            entryPointsByMethod = EntryPoint.EntryPointsByMethod(manifest);
            ResetCoveredMap(init: true);

            // It is unsafe to go parallel, because the coveredMap value is not true/false
            //Parallel.ForEach(manifest.Abi.Methods, method =>
            //    CoverInstruction(method.Offset, script, coveredMap)
            //);
            foreach (int addr in entryPointsByMethod.Keys)
                CoverInstruction(addr);
            foreach (int addr in pushaTargets.Keys)
                CoverInstruction(addr);
        }

        private readonly record struct FinallySummary(HashSet<int> EndBlocks, bool CanFault, bool CanReturn)
        {
            public bool CanComplete => EndBlocks.Count > 0;
        }

        private readonly Dictionary<int, FinallySummary> _finallySummaries = new();
        private int _finallySummariesVersion = -1;
        private int _cfgVersion;

        private sealed class DeferredFinallySite
        {
            public required bool IsEndTry { get; init; }
            public required int EntranceAddr { get; init; }
            public required int FinallyAddr { get; init; }
            public required int EndTryPointer { get; init; }
            public required Stack<TryState>? OuterTryStack { get; init; }
            public required int AnalysisDepth { get; init; }
            public bool CoveredContinuation;
            public bool UnwoundFault;
        }

        private readonly Dictionary<int, int> _activeFinallyCounts = new();
        private readonly List<DeferredFinallySite> _deferredFinallySites = new();
        private readonly HashSet<(bool IsEndTry, int EntranceAddr, int FinallyAddr, int EndTryPointer, int StackDepth)> _deferredFinallySiteKeys = new();
        private int _activeFinallyTotal;
        private bool _sawActiveFinallyCycle;
        private bool _drainingDeferredFinallies;

        private sealed record InnerTryNode(
            int TryAddr,
            int CatchAddr,
            int FinallyAddr,
            int Depth,
            InnerTryNode? Parent);

        private static bool HasActiveTry(InnerTryNode? node, int tryAddr)
        {
            for (InnerTryNode? cur = node; cur is not null; cur = cur.Parent)
            {
                if (cur.TryAddr == tryAddr)
                    return true;
            }
            return false;
        }

        private static bool HasCatchableThrowInBlock(Dictionary<int, VmInstruction> instrs)
        {
            foreach (VmInstruction instruction in instrs.Values)
            {
                if (instruction.OpCode is OpCode.PICKITEM or OpCode.SETITEM or OpCode.CALLT or OpCode.SYSCALL
                    or OpCode.THROW or OpCode.CALL or OpCode.CALL_L or OpCode.CALLA)
                {
                    return true;
                }
            }
            return false;
        }

        private bool AbortsWithoutFault(int blockAddr)
            => basicBlocksInDict.TryGetValue(blockAddr, out Dictionary<int, VmInstruction>? instructions)
                && instructions.Values.Any(i => i.OpCode is OpCode.ABORT or OpCode.ABORTMSG)
                && !HasCatchableThrowInBlock(instructions);

        private FinallySummary GetFinallySummary(int finallyEntryAddr)
        {
            if (_finallySummariesVersion != _cfgVersion)
            {
                _finallySummaries.Clear();
                _finallySummariesVersion = _cfgVersion;
            }

            if (_finallySummaries.TryGetValue(finallyEntryAddr, out FinallySummary cached))
                return cached;

            Dictionary<int, FinallySummary> working = new();
            List<int> discoveredOrder = new();
            HashSet<int> evaluatedInPass = new();
            HashSet<int> active = new();
            bool hasCycle = false;
            bool inFixedPointPass = false;

            FinallySummary GetSummary(int entryAddr)
            {
                if (_finallySummaries.TryGetValue(entryAddr, out FinallySummary finalized))
                    return finalized;
                if (inFixedPointPass)
                {
                    if (!working.TryGetValue(entryAddr, out FinallySummary current))
                    {
                        current = new FinallySummary(new HashSet<int>(), false, false);
                        working[entryAddr] = current;
                        discoveredOrder.Add(entryAddr);
                    }
                    return current;
                }
                if (active.Contains(entryAddr))
                {
                    hasCycle = true;
                    return working.TryGetValue(entryAddr, out FinallySummary partial)
                        ? partial
                        : new FinallySummary(new HashSet<int>(), false, false);
                }
                if (evaluatedInPass.Contains(entryAddr))
                    return working[entryAddr];

                if (!working.ContainsKey(entryAddr))
                {
                    working[entryAddr] = new FinallySummary(new HashSet<int>(), false, false);
                    discoveredOrder.Add(entryAddr);
                }

                active.Add(entryAddr);
                FinallySummary computed = EvaluateFinally(entryAddr);
                active.Remove(entryAddr);
                working[entryAddr] = computed;
                evaluatedInPass.Add(entryAddr);
                return computed;
            }

            FinallySummary EvaluateFinally(int entryAddr)
            {
                HashSet<int> endBlocks = new();
                bool canFault = false;
                bool canReturn = false;
                Queue<(int BlockAddr, InnerTryNode? Inner)> queue = new();
                HashSet<(int BlockAddr, InnerTryNode? Inner)> visited = new();

                void EnqueueState(int addr, InnerTryNode? inner)
                {
                    if (inner is not null && inner.Depth > MaxControlFlowAnalysisDepth)
                        return;
                    if (visited.Add((addr, inner)))
                        queue.Enqueue((addr, inner));
                }

                void UnwindInner(InnerTryNode? node)
                {
                    while (node is not null)
                    {
                        int nextDepth = (node.Parent?.Depth ?? 0) + 1;
                        if (node.CatchAddr != -1)
                        {
                            EnqueueState(node.CatchAddr, new InnerTryNode(node.TryAddr, -1, node.FinallyAddr, nextDepth, node.Parent));
                            return;
                        }
                        if (node.FinallyAddr != -1)
                        {
                            FinallySummary innerFinally = GetSummary(node.FinallyAddr);
                            canReturn |= innerFinally.CanReturn;
                            if (!innerFinally.CanComplete && !innerFinally.CanFault)
                                return;
                        }
                        node = node.Parent;
                    }
                    canFault = true;
                }

                EnqueueState(entryAddr, null);
                while (queue.Count > 0)
                {
                    (int blockAddr, InnerTryNode? inner) = queue.Dequeue();
                    if (!basicBlocksInDict.TryGetValue(blockAddr, out Dictionary<int, VmInstruction>? instrs) || instrs.Count == 0)
                        continue;

                    int lastAddr = -1;
                    VmInstruction? lastIns = null;
                    foreach (var kv in instrs)
                    {
                        if (kv.Key > lastAddr)
                        {
                            lastAddr = kv.Key;
                            lastIns = kv.Value;
                        }
                    }
                    if (lastIns is null)
                        continue;

                    if (HasCatchableThrowInBlock(instrs))
                        UnwindInner(inner);

                    OpCode op = lastIns.OpCode;
                    if (op == OpCode.ENDFINALLY)
                    {
                        if (inner is null)
                            endBlocks.Add(blockAddr);
                        continue;
                    }

                    if (op == OpCode.RET)
                    {
                        canReturn = true;
                        continue;
                    }

                    if (op is OpCode.ABORT or OpCode.ABORTMSG or OpCode.THROW)
                        continue;

                    if (op is OpCode.TRY or OpCode.TRY_L)
                    {
                        if (!HasActiveTry(inner, lastAddr))
                        {
                            (int catchTarget, int finallyTarget) = ComputeTryTarget(lastAddr, lastIns);
                            int nextDepth = (inner?.Depth ?? 0) + 1;
                            EnqueueState(lastAddr + lastIns.Size, new InnerTryNode(lastAddr, catchTarget, finallyTarget, nextDepth, inner));
                        }
                        continue;
                    }

                    if (op is OpCode.ENDTRY or OpCode.ENDTRY_L)
                    {
                        if (inner is not null)
                        {
                            int endPtr = ComputeJumpTarget(lastAddr, lastIns);
                            if (inner.FinallyAddr != -1)
                            {
                                FinallySummary innerFinally = GetSummary(inner.FinallyAddr);
                                canReturn |= innerFinally.CanReturn;
                                if (innerFinally.CanComplete)
                                    EnqueueState(endPtr, inner.Parent);
                                if (innerFinally.CanFault)
                                    UnwindInner(inner.Parent);
                            }
                            else
                            {
                                EnqueueState(endPtr, inner.Parent);
                            }
                        }
                        continue;
                    }

                    if (unconditionalJump.Contains(op))
                    {
                        EnqueueState(ComputeJumpTarget(lastAddr, lastIns), inner);
                        continue;
                    }

                    if (conditionalJump.Contains(op) || conditionalJump_L.Contains(op))
                    {
                        EnqueueState(lastAddr + lastIns.Size, inner);
                        EnqueueState(ComputeJumpTarget(lastAddr, lastIns), inner);
                        continue;
                    }

                    if (basicBlockContinuation.TryGetValue(blockAddr, out int nextBlock))
                        EnqueueState(nextBlock, inner);
                }

                return new FinallySummary(endBlocks, canFault, canReturn);
            }

            GetSummary(finallyEntryAddr);
            if (hasCycle)
            {
                inFixedPointPass = true;
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    int prevCount = discoveredOrder.Count;
                    for (int i = 0; i < discoveredOrder.Count; i++)
                    {
                        int addr = discoveredOrder[i];
                        FinallySummary prev = working[addr];
                        FinallySummary next = EvaluateFinally(addr);
                        working[addr] = next;
                        if (!next.EndBlocks.SetEquals(prev.EndBlocks) || next.CanFault != prev.CanFault
                            || next.CanReturn != prev.CanReturn)
                            changed = true;
                    }
                    if (discoveredOrder.Count != prevCount)
                        changed = true;
                }
            }

            foreach (var kv in working)
                _finallySummaries[kv.Key] = kv.Value;

            return _finallySummaries[finallyEntryAddr];
        }

        public void ResetCoveredMap(bool init = false)
        {
            _finallySummaries.Clear();
            _finallySummariesVersion = -1;
            _activeFinallyCounts.Clear();
            _deferredFinallySites.Clear();
            _deferredFinallySiteKeys.Clear();
            _activeFinallyTotal = 0;
            _sawActiveFinallyCycle = false;
            _drainingDeferredFinallies = false;
            foreach ((int addr, VmInstruction _) in addressAndInstructions)
                if (init)
                    // This throws exception when there exists duplicate addr
                    coveredMap.Add(addr, BranchType.UNCOVERED);
                else
                    coveredMap[addr] = BranchType.UNCOVERED;
        }

        public static Stack<T> CopyStack<T>(Stack<T> stack) => new(stack.Reverse());

        public BranchType HandleThrow(int entranceAddr, int throwFromAddr, Stack<TryState> stack, int analysisDepth = 0)
        {
            Frame frame = new()
            {
                EntranceAddr = entranceAddr,
                TryStack = stack,
                AnalysisDepth = analysisDepth,
                PendingExceptionCompletion = ExceptionCompletion.ReturnThrowUnassigned,
            };
            Stack<Frame> frames = new();
            frames.Push(frame);
            if (!BeginException(frame, frames, ExceptionCompletion.ReturnThrowUnassigned))
                return BranchType.THROW;
            return RunFrames(frames);
        }

        /// <summary>
        /// ABORT and ABORTMSG terminate execution without being caught.
        /// Exception handlers are still covered conservatively for other faults in the protected region.
        /// </summary>
        public BranchType HandleAbort(int entranceAddr, int abortFromAddr, Stack<TryState> stack, int analysisDepth = 0)
        {
            Frame frame = new()
            {
                EntranceAddr = entranceAddr,
                TryStack = stack,
                AnalysisDepth = analysisDepth,
                PendingExceptionCompletion = ExceptionCompletion.ReturnAbortUnassigned,
            };
            Stack<Frame> frames = new();
            frames.Push(frame);
            if (!BeginException(frame, frames, ExceptionCompletion.ReturnAbortUnassigned))
                return BranchType.ABORT;
            return RunFrames(frames);
        }

        private sealed class Frame
        {
            public int Addr;
            public Stack<TryState>? TryStackParam;
            public int? ContinueFrom;
            public int? JumpFrom;
            public int AnalysisDepth;

            public int EntranceAddr;
            public Stack<TryState> TryStack = null!;
            public readonly List<int> TailChainEntrances = new();
            public PendingKind Pending;
            public int PendingInstrAddr;
            public int PendingInstrSize;
            public IEnumerator<int>? PendingCallaTargets;
            public BranchType PendingCallaBest;
            public BranchType PendingBranchResult;
            public ExceptionResult PendingExceptionResult;
            public ExceptionCompletion PendingExceptionCompletion;
            // Try stack below the TRY whose finally is running, used to keep propagating a pending exception after ENDFINALLY
            public Stack<TryState>? PendingOuterTryStack;
            public int PendingFinallyAddr;
            public int PendingEndTryPointer;
            public bool PendingFinallyCanReturn;
            public bool PendingFinallyCanFault;
            public int? IsolatedFinallyAddr;
            // Best result of the TRY's catch block, UNCOVERED if it has none
            public BranchType PendingCatchResult;
        }

        private enum PendingKind
        {
            None,
            Call,
            Calla,
            ConditionalNoJump,
            ConditionalJump,
            Exception,
            EndTryFinally,
            EndTryFinallyContinuation,
            TryHandlers,
            TryBody,
        }

        private enum ExceptionResult
        {
            Catch,
            Finally,
        }

        private enum ExceptionCompletion
        {
            ReturnThrow,
            ReturnAbort,
            ReturnOk,
            ReturnBest,
            ContinueEndTry,
            ReturnThrowUnassigned,
            ReturnAbortUnassigned,
            ReturnOkUnassigned,
        }

        private static Stack<TryState> CreateFreshTryStack()
        {
            Stack<TryState> stack = new();
            stack.Push(new TryState(-1, -1, TryType.NONE, false));
            return stack;
        }

        private static Stack<TryState> CreateIsolatedFinallyStack(int finallyAddr)
        {
            Stack<TryState> stack = new();
            stack.Push(new TryState(-1, finallyAddr, TryType.FINALLY, false));
            return stack;
        }

        private void PushIsolatedFinallyFrame(Stack<Frame> frames, int finallyAddr, int jumpFrom, int analysisDepth)
        {
            if (_activeFinallyCounts.TryGetValue(finallyAddr, out int count) && count > 0)
                _sawActiveFinallyCycle = true;
            _activeFinallyCounts[finallyAddr] = count + 1;
            _activeFinallyTotal++;
            frames.Push(new Frame
            {
                Addr = finallyAddr,
                TryStackParam = CreateIsolatedFinallyStack(finallyAddr),
                JumpFrom = jumpFrom,
                AnalysisDepth = analysisDepth,
                IsolatedFinallyAddr = finallyAddr,
            });
        }

        private void RegisterDeferredFinallySite(bool isEndTry, int entranceAddr, int finallyAddr,
            int endTryPointer, Stack<TryState>? outerTryStack, int analysisDepth)
        {
            int stackDepth = outerTryStack?.Count ?? 0;
            if (!_deferredFinallySiteKeys.Add((isEndTry, entranceAddr, finallyAddr, endTryPointer, stackDepth)))
                return;
            _deferredFinallySites.Add(new DeferredFinallySite
            {
                IsEndTry = isEndTry,
                EntranceAddr = entranceAddr,
                FinallyAddr = finallyAddr,
                EndTryPointer = endTryPointer,
                OuterTryStack = outerTryStack == null ? null : CopyStack(outerTryStack),
                AnalysisDepth = analysisDepth,
            });
        }

        private void DrainDeferredFinallySites()
        {
            _drainingDeferredFinallies = true;
            try
            {
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    for (int i = 0; i < _deferredFinallySites.Count; i++)
                    {
                        DeferredFinallySite site = _deferredFinallySites[i];
                        FinallySummary summary = GetFinallySummary(site.FinallyAddr);
                        if (site.IsEndTry)
                        {
                            if (summary.CanComplete)
                            {
                                foreach (int endBlock in summary.EndBlocks)
                                {
                                    if (!basicBlockJump.TryGetValue(endBlock, out HashSet<int>? jumpTargets))
                                    {
                                        jumpTargets = new();
                                        basicBlockJump[endBlock] = jumpTargets;
                                    }
                                    if (jumpTargets.Add(site.EndTryPointer))
                                        changed = true;
                                }
                                if (!site.CoveredContinuation)
                                {
                                    site.CoveredContinuation = true;
                                    changed = true;
                                    CoverInstruction(site.EndTryPointer,
                                        site.OuterTryStack == null ? null : CopyStack(site.OuterTryStack),
                                        analysisDepth: site.AnalysisDepth + 1);
                                }
                            }
                            if (!site.UnwoundFault
                                && (summary.CanFault || coveredMap[site.FinallyAddr] == BranchType.THROW)
                                && site.OuterTryStack != null)
                            {
                                site.UnwoundFault = true;
                                changed = true;
                                HandleThrow(site.EntranceAddr, site.EntranceAddr, CopyStack(site.OuterTryStack), site.AnalysisDepth + 1);
                            }
                        }
                        else if (!site.UnwoundFault
                            && (summary.CanComplete || summary.CanFault || coveredMap[site.FinallyAddr] == BranchType.THROW)
                            && site.OuterTryStack != null)
                        {
                            site.UnwoundFault = true;
                            changed = true;
                            HandleThrow(site.EntranceAddr, site.EntranceAddr, CopyStack(site.OuterTryStack), site.AnalysisDepth + 1);
                        }
                    }
                }
            }
            finally
            {
                _drainingDeferredFinallies = false;
                _sawActiveFinallyCycle = false;
                _deferredFinallySites.Clear();
                _deferredFinallySiteKeys.Clear();
            }
        }

        private BranchType Finalize(Frame frame, BranchType result)
        {
            foreach (int e in frame.TailChainEntrances)
                coveredMap[e] = result;
            return result;
        }

        private BranchType ReturnWithAssign(Frame frame, int entrance, BranchType result)
        {
            frame.TailChainEntrances.Add(entrance);
            return Finalize(frame, result);
        }

        private bool BeginException(Frame frame, Stack<Frame> frames, ExceptionCompletion completion, Stack<TryState>? sourceStack = null)
        {
            Stack<TryState> stack = CopyStack(sourceStack ?? frame.TryStack);
            int handlerAddr;
            ExceptionResult exceptionResult;
            frame.PendingOuterTryStack = null;
            while (true)
            {
                TryType tryStateType;
                int catchAddr;
                int finallyAddr;
                do
                    (catchAddr, finallyAddr, tryStateType, _) = stack.Pop();
                while (tryStateType != TryType.TRY && tryStateType != TryType.CATCH && stack.Count > 0);

                if (tryStateType == TryType.TRY && catchAddr != -1)
                {
                    handlerAddr = catchAddr;
                    stack.Push(new TryState(-1, finallyAddr, TryType.CATCH, true));
                    exceptionResult = ExceptionResult.Catch;
                    break;
                }
                if ((tryStateType == TryType.TRY || tryStateType == TryType.CATCH) && finallyAddr != -1)
                {
                    handlerAddr = finallyAddr;
                    frame.PendingFinallyAddr = finallyAddr;
                    frame.PendingOuterTryStack = CopyStack(stack);
                    stack = CreateIsolatedFinallyStack(finallyAddr);
                    exceptionResult = ExceptionResult.Finally;
                    break;
                }
                if (tryStateType == TryType.TRY)
                    throw new BadScriptException("Try without catch or finally");
                // An exception inside a catch without finally leaves this try and is handled by outer handlers
                if (tryStateType == TryType.CATCH && stack.Count > 0)
                    continue;
                return false;
            }

            frame.Pending = PendingKind.Exception;
            frame.PendingExceptionResult = exceptionResult;
            frame.PendingExceptionCompletion = completion;
            if (exceptionResult == ExceptionResult.Finally)
            {
                PushIsolatedFinallyFrame(frames, handlerAddr, frame.EntranceAddr, frame.AnalysisDepth + 1);
            }
            else
            {
                frames.Push(new Frame
                {
                    Addr = handlerAddr,
                    TryStackParam = stack,
                    JumpFrom = frame.EntranceAddr,
                    AnalysisDepth = frame.AnalysisDepth + 1,
                });
            }
            return true;
        }

        private BranchType? CompleteException(Frame frame, Stack<Frame> frames, BranchType throwResult)
        {
            switch (frame.PendingExceptionCompletion)
            {
                case ExceptionCompletion.ReturnThrow:
                    return ReturnWithAssign(frame, frame.EntranceAddr, throwResult);
                case ExceptionCompletion.ReturnAbort:
                    return ReturnWithAssign(frame, frame.EntranceAddr, BranchType.ABORT);
                case ExceptionCompletion.ReturnOk:
                    return ReturnWithAssign(frame, frame.EntranceAddr, BranchType.OK);
                case ExceptionCompletion.ReturnBest:
                    return ReturnWithAssign(frame, frame.EntranceAddr,
                        throwResult < frame.PendingBranchResult ? throwResult : frame.PendingBranchResult);
                case ExceptionCompletion.ContinueEndTry:
                    ContinueAfterEndTry(frame, frames);
                    return null;
                case ExceptionCompletion.ReturnThrowUnassigned:
                    return throwResult;
                case ExceptionCompletion.ReturnAbortUnassigned:
                    return BranchType.ABORT;
                case ExceptionCompletion.ReturnOkUnassigned:
                    return BranchType.OK;
                default:
                    throw new InvalidOperationException($"Unknown {nameof(ExceptionCompletion)} {frame.PendingExceptionCompletion}");
            }
        }

        private void ContinueAfterEndTry(Frame frame, Stack<Frame> frames)
        {
            Stack<TryState> tryStack = frame.TryStack;
            (_, int finallyAddr, TryType stackType, _) = tryStack.Peek();
            if (stackType != TryType.TRY && stackType != TryType.CATCH)
                throw new BadScriptException("No try stack on ENDTRY");

            tryStack.Pop();
            int endPointer = ComputeJumpTarget(frame.PendingInstrAddr, script.GetInstruction(frame.PendingInstrAddr));
            if (finallyAddr != -1)
            {
                // Analyze the finally body with an isolated stack so its cached BranchType reflects
                // only the finally body itself, independent of outer handlers or ENDTRY continuations.
                frame.TryStack = tryStack;
                frame.PendingFinallyAddr = finallyAddr;
                frame.PendingEndTryPointer = endPointer;
                frame.Pending = PendingKind.EndTryFinally;
                PushIsolatedFinallyFrame(frames, finallyAddr, frame.EntranceAddr, frame.AnalysisDepth + 1);
                return;
            }
            frame.TailChainEntrances.Add(frame.EntranceAddr);
            frame.Addr = endPointer;
            frame.TryStackParam = tryStack;
            frame.ContinueFrom = null;
            frame.JumpFrom = frame.EntranceAddr;
            frame.AnalysisDepth += 1;
        }

        /// <summary>
        /// Cover a basic block and iteratively cover all branches.
        /// </summary>
        /// <param name="addr">Starting address of script. Should start at a basic block</param>
        /// <param name="tryStack">try-catch-finally stack</param>
        /// <param name="continueFromBasicBlockEntranceAddr">Specify the previous basic block entrance address, if we continue execution from the previous basic block</param>
        /// <param name="jumpFromBasicBlockEntranceAddr">Specify the entrance address of the basic block as the source of jump, if we jumped to current address from that basic block</param>
        /// <returns>Whether it is possible to return without exception</returns>
        /// <exception cref="BadScriptException"></exception>
        /// <exception cref="NotImplementedException"></exception>
        public BranchType CoverInstruction(int addr, Stack<TryState>? tryStack = null,
            int? continueFromBasicBlockEntranceAddr = null, int? jumpFromBasicBlockEntranceAddr = null,
            int analysisDepth = 0)
        {
            Stack<Frame> frames = new();
            frames.Push(new Frame
            {
                Addr = addr,
                TryStackParam = tryStack,
                ContinueFrom = continueFromBasicBlockEntranceAddr,
                JumpFrom = jumpFromBasicBlockEntranceAddr,
                AnalysisDepth = analysisDepth,
            });

            return RunFrames(frames);
        }

        private BranchType RunFrames(Stack<Frame> frames)
        {
            BranchType? childResult = null;
            try
            {
                while (true)
                {
                    Frame frame = frames.Peek();
                    BranchType? result = RunFrame(frame, frames, childResult);
                    childResult = null;
                    if (result == null)
                        // frame pushed a child frame and is waiting for its result
                        continue;
                    frames.Pop();
                    if (frame.IsolatedFinallyAddr is int isolatedFinallyAddr)
                    {
                        _activeFinallyCounts[isolatedFinallyAddr]--;
                        _activeFinallyTotal--;
                        if (_activeFinallyTotal == 0 && !_drainingDeferredFinallies && _deferredFinallySites.Count > 0)
                            DrainDeferredFinallySites();
                        if (result.Value != BranchType.OK && GetFinallySummary(isolatedFinallyAddr).CanComplete)
                        {
                            coveredMap[isolatedFinallyAddr] = BranchType.OK;
                            result = BranchType.OK;
                        }
                    }
                    if (frames.Count == 0)
                        return result.Value;
                    childResult = result.Value;
                }
            }
            catch
            {
                while (frames.Count > 0)
                {
                    if (frames.Pop().IsolatedFinallyAddr is int isolatedFinallyAddr)
                    {
                        _activeFinallyCounts[isolatedFinallyAddr]--;
                        _activeFinallyTotal--;
                    }
                }
                if (_activeFinallyTotal == 0 && !_drainingDeferredFinallies)
                {
                    _sawActiveFinallyCycle = false;
                    _deferredFinallySites.Clear();
                    _deferredFinallySiteKeys.Clear();
                }
                throw;
            }
        }

        private BranchType? RunFrame(Frame frame, Stack<Frame> frames, BranchType? childResult)
        {
            if (frame.Pending != PendingKind.None)
            {
                PendingKind pending = frame.Pending;
                frame.Pending = PendingKind.None;
                BranchType result = childResult!.Value;

                if (pending == PendingKind.Exception)
                {
                    if (frame.PendingExceptionResult == ExceptionResult.Catch)
                        return CompleteException(frame, frames, result);

                    if (_sawActiveFinallyCycle || _drainingDeferredFinallies)
                    {
                        RegisterDeferredFinallySite(false, frame.EntranceAddr, frame.PendingFinallyAddr,
                            -1, frame.PendingOuterTryStack, frame.AnalysisDepth);
                    }
                    FinallySummary summary = GetFinallySummary(frame.PendingFinallyAddr);
                    if (summary.CanComplete || result == BranchType.THROW)
                    {
                        if (frame.PendingOuterTryStack != null
                            && BeginException(frame, frames, frame.PendingExceptionCompletion, frame.PendingOuterTryStack))
                            return null;
                        return CompleteException(frame, frames, BranchType.THROW);
                    }

                    if (result == BranchType.OK)
                    {
                        if (summary.CanFault && frame.PendingOuterTryStack != null)
                        {
                            ExceptionCompletion faultCompletion = frame.PendingExceptionCompletion switch
                            {
                                ExceptionCompletion.ReturnThrow => ExceptionCompletion.ReturnOk,
                                ExceptionCompletion.ReturnThrowUnassigned => ExceptionCompletion.ReturnOkUnassigned,
                                _ => frame.PendingExceptionCompletion,
                            };
                            frame.PendingExceptionCompletion = faultCompletion;
                            if (BeginException(frame, frames, faultCompletion, frame.PendingOuterTryStack))
                                return null;
                        }
                        return CompleteException(frame, frames, BranchType.OK);
                    }

                    if (frame.PendingOuterTryStack != null)
                    {
                        ExceptionCompletion abortCompletion = frame.PendingExceptionCompletion switch
                        {
                            ExceptionCompletion.ReturnThrow => ExceptionCompletion.ReturnAbort,
                            ExceptionCompletion.ReturnThrowUnassigned => ExceptionCompletion.ReturnAbortUnassigned,
                            _ => frame.PendingExceptionCompletion,
                        };
                        frame.PendingExceptionCompletion = abortCompletion;
                        if (BeginException(frame, frames, abortCompletion, frame.PendingOuterTryStack))
                            return null;
                    }
                    return CompleteException(frame, frames, BranchType.ABORT);
                }
                else if (pending == PendingKind.EndTryFinally)
                {
                    if (_sawActiveFinallyCycle || _drainingDeferredFinallies)
                    {
                        RegisterDeferredFinallySite(true, frame.EntranceAddr, frame.PendingFinallyAddr,
                            frame.PendingEndTryPointer, frame.TryStack, frame.AnalysisDepth);
                    }
                    FinallySummary summary = GetFinallySummary(frame.PendingFinallyAddr);
                    if (summary.CanComplete)
                    {
                        foreach (int endBlock in summary.EndBlocks)
                        {
                            if (!basicBlockJump.TryGetValue(endBlock, out HashSet<int>? jumpTargets))
                            {
                                jumpTargets = new();
                                basicBlockJump[endBlock] = jumpTargets;
                            }
                            jumpTargets.Add(frame.PendingEndTryPointer);
                        }
                        // A RET in the finally bypasses the ENDTRY target. Still visit that
                        // target for ENDFINALLY paths, but keep the direct return as an alternative.
                        if (summary.CanReturn || result == BranchType.THROW || summary.CanFault)
                        {
                            frame.PendingFinallyCanReturn = summary.CanReturn;
                            frame.PendingFinallyCanFault = result == BranchType.THROW || summary.CanFault;
                            frame.Pending = PendingKind.EndTryFinallyContinuation;
                            frames.Push(new Frame
                            {
                                Addr = frame.PendingEndTryPointer,
                                TryStackParam = frame.TryStack,
                                AnalysisDepth = frame.AnalysisDepth + 1,
                            });
                            return null;
                        }
                        frame.TailChainEntrances.Add(frame.EntranceAddr);
                        frame.Addr = frame.PendingEndTryPointer;
                        frame.TryStackParam = frame.TryStack;
                        frame.ContinueFrom = null;
                        frame.JumpFrom = null;
                        frame.AnalysisDepth += 1;
                    }
                    else if (result == BranchType.THROW)
                    {
                        frame.PendingExceptionCompletion = ExceptionCompletion.ReturnThrow;
                        if (BeginException(frame, frames, ExceptionCompletion.ReturnThrow, frame.TryStack))
                            return null;
                        return CompleteException(frame, frames, BranchType.THROW);
                    }
                    else if (result == BranchType.OK)
                    {
                        if (summary.CanFault)
                        {
                            frame.PendingExceptionCompletion = ExceptionCompletion.ReturnOk;
                            if (BeginException(frame, frames, ExceptionCompletion.ReturnOk, frame.TryStack))
                                return null;
                        }
                        return ReturnWithAssign(frame, frame.EntranceAddr, BranchType.OK);
                    }
                    else
                    {
                        frame.PendingExceptionCompletion = ExceptionCompletion.ReturnAbort;
                        if (BeginException(frame, frames, ExceptionCompletion.ReturnAbort, frame.TryStack))
                            return null;
                        return CompleteException(frame, frames, BranchType.ABORT);
                    }
                }
                else if (pending == PendingKind.EndTryFinallyContinuation)
                {
                    if (frame.PendingFinallyCanReturn)
                        result = BranchType.OK;
                    if (!frame.PendingFinallyCanFault)
                        return ReturnWithAssign(frame, frame.EntranceAddr, result);

                    frame.PendingBranchResult = result;
                    frame.PendingExceptionCompletion = ExceptionCompletion.ReturnBest;
                    if (BeginException(frame, frames, ExceptionCompletion.ReturnBest, frame.TryStack))
                        return null;
                    return ReturnWithAssign(frame, frame.EntranceAddr, result);
                }
                else if (pending == PendingKind.TryHandlers)
                {
                    // The catch block runs last, so its result is the one received here
                    (int catchTarget, _) = ComputeTryTarget(frame.PendingInstrAddr, script.GetInstruction(frame.PendingInstrAddr));
                    if (catchTarget != -1)
                        frame.PendingCatchResult = result;
                    frame.Pending = PendingKind.TryBody;
                    frames.Push(new Frame
                    {
                        Addr = frame.PendingInstrAddr + frame.PendingInstrSize,
                        TryStackParam = frame.TryStack,
                        ContinueFrom = frame.EntranceAddr,
                        AnalysisDepth = frame.AnalysisDepth + 1,
                    });
                    return null;
                }
                else if (pending == PendingKind.TryBody)
                {
                    // A try block that may fault before it aborts can still return through its handlers
                    if (!AbortsWithoutFault(frame.PendingInstrAddr + frame.PendingInstrSize))
                    {
                        if (frame.PendingCatchResult < result)
                            result = frame.PendingCatchResult;
                        if (frame.PendingFinallyAddr != -1 && GetFinallySummary(frame.PendingFinallyAddr).CanReturn)
                            result = BranchType.OK;
                    }
                    return ReturnWithAssign(frame, frame.EntranceAddr, result);
                }
                else if (pending == PendingKind.ConditionalNoJump)
                {
                    frame.PendingBranchResult = result;
                    frame.Pending = PendingKind.ConditionalJump;
                    frames.Push(new Frame
                    {
                        Addr = ComputeJumpTarget(frame.PendingInstrAddr, script.GetInstruction(frame.PendingInstrAddr)),
                        TryStackParam = frame.TryStack,
                        JumpFrom = frame.EntranceAddr,
                        AnalysisDepth = frame.AnalysisDepth + 1,
                    });
                    return null;
                }
                else if (pending == PendingKind.ConditionalJump)
                {
                    BranchType noJump = frame.PendingBranchResult;
                    BranchType jump = result;
                    ExceptionCompletion completion;
                    if (noJump == BranchType.OK || jump == BranchType.OK)
                        completion = ExceptionCompletion.ReturnOk;
                    else if (noJump == BranchType.ABORT && jump == BranchType.ABORT)
                        completion = ExceptionCompletion.ReturnAbort;
                    else if (noJump == BranchType.THROW || jump == BranchType.THROW)
                        completion = ExceptionCompletion.ReturnThrow;
                    else
                        throw new Exception($"Unknown {nameof(BranchType)} {noJump} {jump}");

                    frame.PendingExceptionCompletion = completion;
                    if (BeginException(frame, frames, completion))
                        return null;
                    return CompleteException(frame, frames, BranchType.THROW);
                }
                else
                {
                    if (pending == PendingKind.Calla)
                    {
                        if (result < frame.PendingCallaBest)
                            frame.PendingCallaBest = result;
                        if (frame.PendingCallaTargets!.MoveNext())
                        {
                            // TODO: if a PUSHA cannot be covered, do not add it as a CALLA target
                            frames.Push(new Frame
                            {
                                Addr = frame.PendingCallaTargets.Current,
                                TryStackParam = null,
                                JumpFrom = frame.EntranceAddr,
                                AnalysisDepth = frame.AnalysisDepth + 1,
                            });
                            frame.Pending = PendingKind.Calla;
                            return null;
                        }
                        result = frame.PendingCallaBest;
                    }

                    int instrAddr = frame.PendingInstrAddr;
                    int instrSize = frame.PendingInstrSize;
                    if (result == BranchType.OK)
                    {
                        frame.TailChainEntrances.Add(frame.EntranceAddr);
                        frame.Addr = instrAddr + instrSize;
                        frame.TryStackParam = frame.TryStack;
                        frame.ContinueFrom = frame.EntranceAddr;
                        frame.JumpFrom = null;
                        frame.AnalysisDepth += 1;
                    }
                    else
                    {
                        ExceptionCompletion completion = result == BranchType.ABORT
                            ? ExceptionCompletion.ReturnAbort
                            : ExceptionCompletion.ReturnThrow;
                        frame.PendingExceptionCompletion = completion;
                        if (BeginException(frame, frames, completion))
                            return null;
                        return CompleteException(frame, frames, BranchType.THROW);
                    }
                }
            }

            while (true)
            {
                if (frame.AnalysisDepth > MaxControlFlowAnalysisDepth)
                    throw new BadScriptException($"Control flow analysis depth exceeds {MaxControlFlowAnalysisDepth}");
                if (frame.ContinueFrom != null)
                {
                    basicBlockContinuation[(int)frame.ContinueFrom] = frame.Addr;
                    _cfgVersion++;
                }
                if (frame.JumpFrom != null)
                {
                    if (!basicBlockJump.TryGetValue((int)frame.JumpFrom, out HashSet<int>? jumpTargets))
                    {
                        jumpTargets = new();
                        basicBlockJump[(int)frame.JumpFrom] = jumpTargets;
                    }
                    jumpTargets.Add(frame.Addr);
                }
                int entranceAddr = frame.Addr;
                frame.EntranceAddr = entranceAddr;

                Stack<TryState> tryStack = frame.TryStackParam == null
                    ? CreateFreshTryStack()
                    : CopyStack(frame.TryStackParam);
                frame.TryStack = tryStack;

                (int catchAddr, int finallyAddr, TryType stackType, bool continueAfterFinally) = tryStack.Peek();

                int addr = entranceAddr;
                bool startedNewBlock = false;

                while (true)
                {
                    // For the analysis of basic blocks,
                    // we launched a new iteration when exception is catched.
                    // Here we have the exception not catched
                    if (!coveredMap.TryGetValue(addr, out BranchType value))
                        throw new BadScriptException($"wrong address {addr}");
                    VmInstruction instruction = script.GetInstruction(addr);
                    if (jumpTargetToSources.ContainsKey(instruction) && addr != entranceAddr)
                    {
                        // on target of jump, start a new iteration to split basic blocks
                        frame.TailChainEntrances.Add(entranceAddr);
                        frame.Addr = addr;
                        frame.TryStackParam = tryStack;
                        frame.ContinueFrom = entranceAddr;
                        frame.JumpFrom = null;
                        frame.AnalysisDepth += 1;
                        startedNewBlock = true;
                        break;
                    }
                    if (value != BranchType.UNCOVERED)
                    {
                        if (stackType != TryType.FINALLY)
                            // We have visited the code. Skip it.
                            return ReturnWithAssign(frame, entranceAddr, value);
                        if (!continueAfterFinally)
                            return ReturnWithAssign(frame, entranceAddr, value);
                        // if we are in finally, we may visit the codes after ENDFINALLY
                        // when previous codes did not throw
                        if (value != BranchType.OK)  // the codes in finally or the codes after ENDFINALLY will THROW or ABORT
                            return ReturnWithAssign(frame, entranceAddr, value);
                        tryStack.Pop();  // end current finally
                        // No THROW or ABORT in try, catch or finally
                        // visit codes after ENDFINALLY
                        frame.TailChainEntrances.Add(entranceAddr);
                        frame.Addr = finallyAddr;
                        frame.TryStackParam = tryStack;
                        frame.ContinueFrom = null;
                        frame.JumpFrom = entranceAddr;
                        frame.AnalysisDepth += 1;
                        startedNewBlock = true;
                        break;
                    }
                    //if (instruction.OpCode != OpCode.NOP)
                    {
                        coveredMap[addr] = BranchType.OK;
                        // Add a basic block starting from entranceAddr
                        if (!basicBlocksInDict.TryGetValue(entranceAddr, out Dictionary<int, VmInstruction>? instructions))
                        {
                            instructions = new Dictionary<int, VmInstruction>();
                            basicBlocksInDict.Add(entranceAddr, instructions);
                        }
                        // Add this instruction to the basic block starting from entranceAddr
                        instructions.Add(addr, instruction);
                        _cfgVersion++;
                    }

                    // ABORT and ABORTMSG terminate execution and cannot be caught.
                    if (instruction.OpCode == OpCode.ABORT || instruction.OpCode == OpCode.ABORTMSG)
                    {
                        frame.PendingExceptionCompletion = ExceptionCompletion.ReturnAbort;
                        if (BeginException(frame, frames, ExceptionCompletion.ReturnAbort))
                            return null;
                        return CompleteException(frame, frames, BranchType.THROW);
                    }
                    if (callWithJump.Contains(instruction.OpCode))
                    {
                        frame.PendingInstrAddr = addr;
                        frame.PendingInstrSize = instruction.Size;
                        frame.TryStack = tryStack;
                        if (instruction.OpCode == OpCode.CALLA)
                        {
                            IEnumerator<int> targets = pushaTargets.Keys.GetEnumerator();
                            if (!targets.MoveNext())
                            {
                                frame.PendingExceptionCompletion = ExceptionCompletion.ReturnAbort;
                                if (BeginException(frame, frames, ExceptionCompletion.ReturnAbort))
                                    return null;
                                return CompleteException(frame, frames, BranchType.THROW);
                            }
                            frame.PendingCallaTargets = targets;
                            frame.PendingCallaBest = BranchType.ABORT;
                            frame.Pending = PendingKind.Calla;
                            // Use `tryStack: null` to avoid using current try stack in a deeper call stack
                            frames.Push(new Frame
                            {
                                Addr = targets.Current,
                                TryStackParam = null,
                                JumpFrom = entranceAddr,
                                AnalysisDepth = frame.AnalysisDepth + 1,
                            });
                            return null;
                        }
                        else
                        {
                            int callTarget = ComputeJumpTarget(addr, instruction);
                            frame.Pending = PendingKind.Call;
                            // Use `tryStack: null` to avoid using current try stack in a deeper call stack
                            frames.Push(new Frame
                            {
                                Addr = callTarget,
                                TryStackParam = null,
                                JumpFrom = entranceAddr,
                                AnalysisDepth = frame.AnalysisDepth + 1,
                            });
                            return null;
                        }
                    }
                    if (instruction.OpCode == OpCode.RET)
                    {
                        frame.PendingExceptionCompletion = ExceptionCompletion.ReturnOk;
                        if (BeginException(frame, frames, ExceptionCompletion.ReturnOk))
                            return null;
                        return CompleteException(frame, frames, BranchType.THROW);
                    }
                    if (tryThrowFinally.Contains(instruction.OpCode))
                    {
                        if (instruction.OpCode == OpCode.TRY || instruction.OpCode == OpCode.TRY_L)
                        {
                            (int catchTarget, int finallyTarget) = ComputeTryTarget(addr, instruction);
                            Stack<TryState> outerTryStack = CopyStack(tryStack);
                            tryStack.Push(new(catchTarget, finallyTarget, TryType.TRY, true));
                            frame.PendingInstrAddr = addr;
                            frame.PendingInstrSize = instruction.Size;
                            frame.PendingFinallyAddr = finallyTarget;
                            frame.PendingCatchResult = BranchType.UNCOVERED;
                            frame.Pending = PendingKind.TryHandlers;
                            // Any instruction in the try block may fault, so its handlers are reachable
                            // even if the block never leaves normally (endless loop, ABORT in an inner try).
                            // This frame covers the try block after the handlers are covered.
                            if (catchTarget != -1)
                            {
                                outerTryStack.Push(new(-1, finallyTarget, TryType.CATCH, true));
                                frames.Push(new Frame
                                {
                                    Addr = catchTarget,
                                    TryStackParam = outerTryStack,
                                    JumpFrom = entranceAddr,
                                    AnalysisDepth = frame.AnalysisDepth + 1,
                                });
                            }
                            // Pushed last so that it runs first: a pushed finally counts as active, and the
                            // catch block must not see it as active before it has started.
                            if (finallyTarget != -1)
                                PushIsolatedFinallyFrame(frames, finallyTarget, entranceAddr, frame.AnalysisDepth + 1);
                            return null;
                        }
                        if (instruction.OpCode == OpCode.THROW)
                        {
                            frame.PendingExceptionCompletion = ExceptionCompletion.ReturnThrow;
                            if (BeginException(frame, frames, ExceptionCompletion.ReturnThrow))
                                return null;
                            return CompleteException(frame, frames, BranchType.THROW);
                        }
                        if (instruction.OpCode == OpCode.ENDTRY || instruction.OpCode == OpCode.ENDTRY_L)
                        {
                            if (stackType != TryType.TRY && stackType != TryType.CATCH)
                                throw new BadScriptException("No try stack on ENDTRY");

                            frame.PendingInstrAddr = addr;
                            frame.PendingExceptionCompletion = ExceptionCompletion.ContinueEndTry;
                            if (BeginException(frame, frames, ExceptionCompletion.ContinueEndTry))
                                return null;
                            return CompleteException(frame, frames, BranchType.THROW);
                        }
                        if (instruction.OpCode == OpCode.ENDFINALLY)
                        {
                            int endPointer = finallyAddr;
                            if (stackType != TryType.FINALLY)
                                throw new BadScriptException("No finally stack on ENDFINALLY");
                            tryStack.Pop();  // pop the ending FINALLY
                            if (continueAfterFinally)
                            {
                                frame.TailChainEntrances.Add(entranceAddr);
                                frame.Addr = endPointer;
                                frame.TryStackParam = tryStack;
                                frame.ContinueFrom = null;
                                frame.JumpFrom = entranceAddr;
                                frame.AnalysisDepth += 1;
                                startedNewBlock = true;
                                break;
                            }
                            // For this basic block in finally, the branch type is OK
                            // The throw or continuation is tracked by the caller frame.
                            return Finalize(frame, BranchType.OK);
                        }
                    }
                    if (unconditionalJump.Contains(instruction.OpCode))
                    {
                        // For the analysis of basic blocks, we launch a new iteration
                        frame.TailChainEntrances.Add(entranceAddr);
                        frame.Addr = ComputeJumpTarget(addr, instruction);
                        frame.TryStackParam = tryStack;
                        frame.ContinueFrom = null;
                        frame.JumpFrom = entranceAddr;
                        frame.AnalysisDepth += 1;
                        startedNewBlock = true;
                        break;
                    }
                    if (conditionalJump.Contains(instruction.OpCode) || conditionalJump_L.Contains(instruction.OpCode))
                    {
                        frame.PendingInstrAddr = addr;
                        frame.PendingInstrSize = instruction.Size;
                        frame.Pending = PendingKind.ConditionalNoJump;
                        frames.Push(new Frame
                        {
                            Addr = addr + instruction.Size,
                            TryStackParam = tryStack,
                            ContinueFrom = entranceAddr,
                            AnalysisDepth = frame.AnalysisDepth + 1,
                        });
                        return null;
                    }

                    addr += instruction.Size;
                }

                if (!startedNewBlock)
                    throw new InvalidOperationException("Unreachable: inner loop exited without scheduling next iteration or returning");
            }
        }
    }
}
