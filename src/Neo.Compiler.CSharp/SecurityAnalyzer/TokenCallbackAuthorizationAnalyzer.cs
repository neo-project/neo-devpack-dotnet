// Copyright (C) 2015-2026 The Neo Project.
//
// TokenCallbackAuthorizationAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications, are permitted.

using Neo.Compiler.ControlFlow;
using Neo.Json;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using static Neo.Compiler.ControlFlow.OpCodeTypes;
using ControlFlowJumpTarget = Neo.Compiler.ControlFlow.JumpTarget;
using VmInstruction = Neo.VM.Instruction;

namespace Neo.Compiler.SecurityAnalyzer
{
    /// <summary>
    /// Reports NEP-17/NEP-11 payment callbacks and the oracle callback (<c>onOracleResponse</c>)
    /// that can write storage on behalf of a caller that was never validated through
    /// <c>Runtime.CallingScriptHash</c>.
    /// </summary>
    /// <remarks>
    /// A callback is vulnerable when a storage write is reachable from its entry
    /// without passing a caller check first. Writes performed by the methods the
    /// callback calls count as writes of the callback, so a check that precedes the
    /// call protects them, while a helper with an unprotected write of its own keeps
    /// the callback vulnerable no matter where it is called from. Protection is
    /// decided per write with dominator analysis over the callback's control-flow
    /// graph (exception handlers included), not by the mere presence of a check.
    /// </remarks>
    public static class TokenCallbackAuthorizationAnalyzer
    {
        public class TokenCallbackAuthorizationVulnerability
        {
            public readonly IReadOnlyList<string> vulnerableMethodNames;
            public readonly JToken? debugInfo;

            public TokenCallbackAuthorizationVulnerability(
                IReadOnlyList<string> vulnerableMethodNames,
                JToken? debugInfo = null)
            {
                this.vulnerableMethodNames = vulnerableMethodNames;
                this.debugInfo = debugInfo;
            }

            public string GetWarningInfo(bool print = false)
            {
                if (vulnerableMethodNames.Count == 0)
                    return "";

                string result = $"[SECURITY] The following callbacks write storage without validating Runtime.CallingScriptHash:{Environment.NewLine}" +
                    $"\t{string.Join(", ", vulnerableMethodNames)}{Environment.NewLine}" +
                    $"Validate the calling contract hash (the token contract, or the oracle contract for `onOracleResponse`) before mutating state.{Environment.NewLine}";
                if (print)
                    Console.Write(result);
                return result;
            }
        }

        /// <summary>
        /// Upper bound on the (instruction, try-stack) states visited while walking a
        /// method; a contract never comes close to it, the bound only guards the
        /// analysis against pathological scripts.
        /// </summary>
        private const int MaxTraversalStates = 50_000;

        public static TokenCallbackAuthorizationVulnerability AnalyzeTokenCallbacks(
            NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
        {
            (int addr, VmInstruction instruction)[] instructions = ((Script)nef.Script).EnumerateInstructions().ToArray();

            // A callback of the Oracle service is named by the request that registers it.
            HashSet<string> oracleCallbacks = OracleCallbacks.GetConstantCallbackNames(nef, instructions);
            ContractMethodDescriptor[] callbacks = manifest.Abi.Methods
                .Where(m => IsCallback(m.Name, oracleCallbacks))
                .ToArray();
            if (callbacks.Length == 0)
                return new TokenCallbackAuthorizationVulnerability(Array.Empty<string>(), debugInfo);

            ScriptModel script = new(instructions, manifest.Abi.Methods.Select(m => m.Offset));

            // Methods are evaluated callees first so a single pass usually settles the
            // vulnerability of every call target; the loop repeats for cyclic call graphs.
            List<int> evaluationOrder = new();
            HashSet<int> scheduled = new();
            foreach (ContractMethodDescriptor callback in callbacks)
                Schedule(callback.Offset);

            Dictionary<int, bool> vulnerable = evaluationOrder.ToDictionary(start => start, _ => false);
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (int start in evaluationOrder)
                {
                    if (vulnerable[start])
                        continue;
                    if (script.GetFlow(start).HasUnprotectedWrite(target => vulnerable.GetValueOrDefault(target)))
                    {
                        vulnerable[start] = true;
                        changed = true;
                    }
                }
            }

            return new TokenCallbackAuthorizationVulnerability(
                callbacks.Where(c => vulnerable.GetValueOrDefault(c.Offset)).Select(c => c.Name).ToArray(),
                debugInfo);

            void Schedule(int start)
            {
                if (!scheduled.Add(start) || !script.ContainsAddress(start))
                    return;
                foreach (int callee in script.GetFlow(start).Callees)
                    Schedule(callee);
                evaluationOrder.Add(start);
            }
        }

        // The callbacks are authenticated by the contract that calls them: the token contract
        // for a payment callback, the oracle contract for a callback of the Oracle service.
        private static bool IsCallback(string name, HashSet<string> oracleCallbacks) =>
            oracleCallbacks.Contains(name) ||
            string.Equals(name, "onNEP17Payment", StringComparison.Ordinal) ||
            string.Equals(name, "onNEP11Payment", StringComparison.Ordinal) ||
            string.Equals(name, "onOracleResponse", StringComparison.Ordinal);

        private static bool IsStorageWrite(VmInstruction instruction) =>
            instruction.OpCode == OpCode.SYSCALL && (
            instruction.TokenU32 == ApplicationEngine.System_Storage_Put.Hash
            || instruction.TokenU32 == ApplicationEngine.System_Storage_Delete.Hash
            || instruction.TokenU32 == ApplicationEngine.System_Storage_Local_Put.Hash
            || instruction.TokenU32 == ApplicationEngine.System_Storage_Local_Delete.Hash);

        private static bool IsCallingScriptHashFetch(VmInstruction instruction) =>
            instruction.OpCode == OpCode.SYSCALL
            && instruction.TokenU32 == ApplicationEngine.System_Runtime_GetCallingScriptHash.Hash;

        /// <summary>
        /// Indexes the instructions of one script and builds the control-flow model of
        /// each method (every ABI entry point and every CALL target) on demand.
        /// </summary>
        private sealed class ScriptModel
        {
            private readonly (int addr, VmInstruction instruction)[] _instructions;
            private readonly Dictionary<int, int> _indexByAddress;
            private readonly int[] _sortedMethodStarts;
            private readonly Dictionary<int, MethodFlow> _flows = new();

            public ScriptModel((int addr, VmInstruction instruction)[] instructions, IEnumerable<int> abiMethodOffsets)
            {
                _instructions = instructions;
                _indexByAddress = new Dictionary<int, int>(instructions.Length);
                for (int i = 0; i < instructions.Length; i++)
                    _indexByAddress.Add(instructions[i].addr, i);

                HashSet<int> methodStarts = new(abiMethodOffsets);
                foreach ((int addr, VmInstruction instruction) in instructions)
                {
                    if (instruction.OpCode is not (OpCode.CALL or OpCode.CALL_L))
                        continue;
                    int target = ControlFlowJumpTarget.ComputeJumpTarget(addr, instruction);
                    if (target >= 0)
                        methodStarts.Add(target);
                }
                _sortedMethodStarts = methodStarts.OrderBy(o => o).ToArray();
            }

            public int Count => _instructions.Length;

            public bool ContainsAddress(int addr) => _indexByAddress.ContainsKey(addr);

            public bool TryGetIndex(int addr, out int index) => _indexByAddress.TryGetValue(addr, out index);

            public int GetAddress(int index) => _instructions[index].addr;

            public VmInstruction GetInstruction(int index) => _instructions[index].instruction;

            /// <summary>
            /// The first address that belongs to another method, or the end of the script.
            /// </summary>
            public int GetMethodEnd(int methodStart)
            {
                int index = Array.BinarySearch(_sortedMethodStarts, methodStart);
                if (index < 0)
                    return methodStart;
                return index + 1 < _sortedMethodStarts.Length
                    ? _sortedMethodStarts[index + 1]
                    : _instructions[^1].addr + _instructions[^1].instruction.Size;
            }

            public MethodFlow GetFlow(int methodStart) =>
                _flows.TryGetValue(methodStart, out MethodFlow? flow)
                    ? flow
                    : _flows[methodStart] = new MethodFlow(this, methodStart);

            /// <summary>
            /// Whether the method at <paramref name="start"/> is a getter that only
            /// returns <c>Runtime.CallingScriptHash</c> (<c>SYSCALL; RET</c>).
            /// </summary>
            public bool IsCallingScriptHashGetter(int start)
            {
                if (!_indexByAddress.TryGetValue(start, out int index) || index + 1 >= _instructions.Length)
                    return false;
                return IsCallingScriptHashFetch(_instructions[index].instruction)
                    && _instructions[index + 1].instruction.OpCode == OpCode.RET;
            }
        }

        /// <summary>
        /// Exception-handling context of one TRY as the VM keeps it on the try stack.
        /// Entries are immutable; the transitions of the VM create modified copies.
        /// </summary>
        private sealed record TryState(TryPhase Phase, int CatchPointer, int FinallyPointer, int EndPointer, TryState? Next)
        {
            public bool HasCatch => CatchPointer >= 0;
            public bool HasFinally => FinallyPointer >= 0;

            /// <summary>
            /// Mirrors the VM's exception dispatch: pops contexts that cannot handle
            /// an exception and hands it to the innermost catch or finally.
            /// </summary>
            public static TryState? Throw(TryState? stack, out int handlerPointer)
            {
                while (stack is not null)
                {
                    if (stack.Phase == TryPhase.Finally || (stack.Phase == TryPhase.Catch && !stack.HasFinally))
                    {
                        stack = stack.Next;
                        continue;
                    }
                    if (stack.Phase == TryPhase.Try && stack.HasCatch)
                    {
                        handlerPointer = stack.CatchPointer;
                        return stack with { Phase = TryPhase.Catch };
                    }
                    handlerPointer = stack.FinallyPointer;
                    return stack with { Phase = TryPhase.Finally };
                }
                handlerPointer = MethodFlow.NoAddress;
                return null;
            }
        }

        private enum TryPhase : byte { Try, Catch, Finally }

        /// <summary>What a tracked value is: the fetched calling script hash or a comparison of it.</summary>
        private enum TrackedValue : byte { Unknown, Hash, Comparison }

        /// <summary>
        /// Control-flow graph of a single method: reachable instructions, successors
        /// (exception edges included), the caller checks found in it, and dominators.
        /// </summary>
        private sealed class MethodFlow
        {
            public const int NoAddress = -1;

            private readonly ScriptModel _script;
            private readonly int _end;
            private readonly HashSet<int> _reachable = new();
            private readonly Dictionary<int, HashSet<int>> _successors = new();
            private readonly HashSet<int> _callees = new();
            private readonly HashSet<int> _jumpGuards = new();
            private readonly HashSet<int> _assertGuards = new();
            private readonly HashSet<int> _branchTargets = new();

            // Dominator sets as bit sets, indexed by position in the sorted reachable addresses.
            private readonly Dictionary<int, int> _dominatorIndex = new();
            private BitArray[] _dominatorSets = Array.Empty<BitArray>();

            public MethodFlow(ScriptModel script, int start)
            {
                _script = script;
                _end = script.GetMethodEnd(start);
                if (!script.ContainsAddress(start))
                    return;

                Traverse(start);
                FindCallerGuards();
                ComputeDominators(start);
            }

            /// <summary>Call targets reachable from the method entry.</summary>
            public IReadOnlyCollection<int> Callees => _callees;

            /// <summary>
            /// Whether some storage write reachable from the method entry is not
            /// dominated by a caller check that stops execution on a mismatch.
            /// </summary>
            /// <param name="isVulnerable">
            /// Vulnerability of a call target; calling a vulnerable method counts as a write.
            /// </param>
            public bool HasUnprotectedWrite(Func<int, bool> isVulnerable)
            {
                int[] writes = _reachable.Where(addr => IsWritePoint(addr, isVulnerable)).ToArray();
                if (writes.Length == 0)
                    return false;

                List<int> guards = new(_assertGuards);
                foreach (int guard in _jumpGuards)
                {
                    // A check whose both outcomes reach a write does not guard it.
                    bool targetWrites = ReachesWrite(JumpTargetOf(guard), isVulnerable);
                    bool fallthroughWrites = ReachesWrite(guard + SizeOf(guard), isVulnerable);
                    if (targetWrites != fallthroughWrites)
                        guards.Add(guard);
                }

                return writes.Any(write => !guards.Any(guard => Dominates(guard, write)));
            }

            /// <summary>
            /// Walks every (instruction, try-stack) state reachable from the entry,
            /// following jumps, calls and the exception edges the VM would take.
            /// </summary>
            private void Traverse(int start)
            {
                Queue<(int addr, TryState? stack)> pending = new();
                HashSet<(int addr, TryState? stack)> visited = new();
                pending.Enqueue((start, null));

                while (pending.Count > 0 && visited.Count < MaxTraversalStates)
                {
                    (int addr, TryState? stack) = pending.Dequeue();
                    if (!visited.Add((addr, stack)) || !_script.TryGetIndex(addr, out int index))
                        continue;
                    _reachable.Add(addr);

                    VmInstruction instruction = _script.GetInstruction(index);
                    int next = addr + instruction.Size;

                    switch (instruction.OpCode)
                    {
                        case OpCode.RET:
                        case OpCode.THROW:
                        case OpCode.ABORT:
                        case OpCode.ABORTMSG:
                            break;
                        case OpCode.JMP:
                        case OpCode.JMP_L:
                            Enqueue(ControlFlowJumpTarget.ComputeJumpTarget(addr, instruction), stack);
                            break;
                        case OpCode.CALL:
                        case OpCode.CALL_L:
                            _callees.Add(ControlFlowJumpTarget.ComputeJumpTarget(addr, instruction));
                            Enqueue(next, stack);
                            break;
                        case OpCode.TRY:
                        case OpCode.TRY_L:
                            (int catchPointer, int finallyPointer) = ControlFlowJumpTarget.ComputeTryTarget(addr, instruction);
                            Enqueue(next, new TryState(TryPhase.Try, catchPointer, finallyPointer, NoAddress, stack));
                            break;
                        case OpCode.ENDTRY:
                        case OpCode.ENDTRY_L:
                            int endPointer = ControlFlowJumpTarget.ComputeJumpTarget(addr, instruction);
                            // ENDTRY inside a finally is a VM fault, which terminates the path.
                            if (stack is not null && stack.Phase != TryPhase.Finally)
                            {
                                if (stack.HasFinally)
                                    Enqueue(stack.FinallyPointer, stack with { Phase = TryPhase.Finally, EndPointer = endPointer });
                                else
                                    Enqueue(endPointer, stack.Next);
                            }
                            break;
                        case OpCode.ENDFINALLY:
                            // Without a pending exception the finally continues at the
                            // instruction that ended its try; a rethrow is covered by the
                            // exception edge below, computed on the popped stack.
                            if (stack is not null && stack.EndPointer != NoAddress)
                                Enqueue(stack.EndPointer, stack.Next);
                            break;
                        default:
                            Enqueue(next, stack);
                            if (IsConditionalJump(instruction.OpCode))
                                Enqueue(ControlFlowJumpTarget.ComputeJumpTarget(addr, instruction), stack);
                            break;
                    }

                    // Any instruction may fault, so an enclosing handler is always a successor.
                    if (TryState.Throw(instruction.OpCode == OpCode.ENDFINALLY ? stack?.Next : stack, out int handler) is { } after)
                        Enqueue(handler, after);

                    void Enqueue(int target, TryState? targetStack)
                    {
                        if (target < 0 || target >= _end)
                            return;
                        if (target != next)
                            _branchTargets.Add(target);
                        if (!_successors.TryGetValue(addr, out HashSet<int>? successors))
                            _successors[addr] = successors = new();
                        successors.Add(target);
                        pending.Enqueue((target, targetStack));
                    }
                }
            }

            /// <summary>
            /// Finds the checks that act on the calling script hash. The fetched hash
            /// and the boolean produced by comparing it are followed in straight-line
            /// code, through locals as well, so <c>var caller = Runtime.CallingScriptHash;
            /// if (caller != token) throw ...</c> is recognized like a direct comparison.
            /// </summary>
            private void FindCallerGuards()
            {
                Dictionary<int, TrackedValue> locals = new();
                TrackedValue onStack = TrackedValue.Unknown;

                foreach (int addr in _reachable.OrderBy(a => a))
                {
                    _script.TryGetIndex(addr, out int index);
                    VmInstruction instruction = _script.GetInstruction(index);
                    OpCode opCode = instruction.OpCode;

                    if (opCode == OpCode.NOP)
                        continue;
                    // Values on the evaluation stack or in locals at a merge point
                    // may come from another path.
                    if (_branchTargets.Contains(addr))
                    {
                        onStack = TrackedValue.Unknown;
                        locals.Clear();
                    }

                    if (IsCallingScriptHashFetch(instruction)
                        || (opCode is OpCode.CALL or OpCode.CALL_L
                            && _script.IsCallingScriptHashGetter(ControlFlowJumpTarget.ComputeJumpTarget(addr, instruction))))
                    {
                        onStack = TrackedValue.Hash;
                    }
                    else if (opCode is OpCode.STLOC or OpCode.STLOC0 or OpCode.STLOC1 or OpCode.STLOC2
                        or OpCode.STLOC3 or OpCode.STLOC4 or OpCode.STLOC5 or OpCode.STLOC6)
                    {
                        locals[SlotOf(opCode, instruction)] = onStack;
                        onStack = TrackedValue.Unknown;
                    }
                    else if (opCode is OpCode.LDLOC or OpCode.LDLOC0 or OpCode.LDLOC1 or OpCode.LDLOC2
                        or OpCode.LDLOC3 or OpCode.LDLOC4 or OpCode.LDLOC5 or OpCode.LDLOC6)
                    {
                        onStack = locals.TryGetValue(SlotOf(opCode, instruction), out TrackedValue value)
                            ? value
                            : TrackedValue.Unknown;
                    }
                    else if (opCode is OpCode.EQUAL or OpCode.NOTEQUAL)
                    {
                        if (onStack == TrackedValue.Hash)
                            onStack = TrackedValue.Comparison;
                    }
                    else if (opCode is OpCode.ASSERT or OpCode.ASSERTMSG)
                    {
                        if (onStack == TrackedValue.Comparison)
                            _assertGuards.Add(addr);
                        onStack = TrackedValue.Unknown;
                    }
                    else if (IsConditionalJump(opCode))
                    {
                        if (onStack == TrackedValue.Comparison
                            || (onStack == TrackedValue.Hash && opCode is OpCode.JMPEQ or OpCode.JMPEQ_L or OpCode.JMPNE or OpCode.JMPNE_L))
                        {
                            _jumpGuards.Add(addr);
                        }
                        onStack = TrackedValue.Unknown;
                    }
                    else if (!IsNeutral(opCode))
                    {
                        onStack = TrackedValue.Unknown;
                    }
                }
            }

            private static int SlotOf(OpCode opCode, VmInstruction instruction) =>
                opCode == OpCode.STLOC || opCode == OpCode.LDLOC ? instruction.TokenU8
                : loadLocalVariables.Contains(opCode) ? opCode - OpCode.LDLOC0
                : opCode - OpCode.STLOC0;

            /// <summary>
            /// Instructions that leave the tracked values on the evaluation stack alone
            /// (constants, argument and field loads, conversions and copies).
            /// </summary>
            private static bool IsNeutral(OpCode opCode) =>
                pushConst.Contains(opCode)
                || opCode is OpCode.CONVERT or OpCode.NOT or OpCode.DUP or OpCode.ISNULL
                || loadStaticFields.Contains(opCode)
                || loadArguments.Contains(opCode);

            private static bool IsConditionalJump(OpCode opCode) =>
                conditionalJump.Contains(opCode) || conditionalJump_L.Contains(opCode);

            private bool IsWritePoint(int addr, Func<int, bool> isVulnerable)
            {
                VmInstruction instruction = _script.GetInstruction(IndexOf(addr));
                if (IsStorageWrite(instruction))
                    return true;
                return instruction.OpCode switch
                {
                    OpCode.CALL or OpCode.CALL_L => isVulnerable(ControlFlowJumpTarget.ComputeJumpTarget(addr, instruction)),
                    // Indirect call: the target is unknown, so assume it writes.
                    OpCode.CALLA => true,
                    _ => false,
                };
            }

            private bool ReachesWrite(int from, Func<int, bool> isVulnerable)
            {
                if (from == NoAddress)
                    return false;

                Stack<int> pending = new();
                HashSet<int> visited = new();
                pending.Push(from);
                while (pending.Count > 0)
                {
                    int addr = pending.Pop();
                    if (!visited.Add(addr) || !_successors.TryGetValue(addr, out HashSet<int>? successors))
                        continue;
                    if (IsWritePoint(addr, isVulnerable))
                        return true;
                    foreach (int successor in successors)
                        pending.Push(successor);
                }
                return false;
            }

            private bool Dominates(int guard, int addr) =>
                guard == addr
                || _dominatorSets[_dominatorIndex[addr]][_dominatorIndex[guard]];

            private int SizeOf(int addr) => _script.GetInstruction(IndexOf(addr)).Size;

            private int JumpTargetOf(int addr) =>
                ControlFlowJumpTarget.ComputeJumpTarget(addr, _script.GetInstruction(IndexOf(addr)));

            private int IndexOf(int addr) => _script.TryGetIndex(addr, out int index) ? index : throw new InvalidOperationException($"Address {addr} is not an instruction boundary.");

            /// <summary>
            /// Iterative dominator computation (Cooper-Harvey-Kennedy) over the
            /// reachable instructions, in address order. Dominator sets are bit sets
            /// so that large scripts stay affordable.
            /// </summary>
            private void ComputeDominators(int start)
            {
                int[] order = _reachable.OrderBy(a => a).ToArray();
                for (int i = 0; i < order.Length; i++)
                    _dominatorIndex.Add(order[i], i);
                int count = order.Length;
                int startIndex = _dominatorIndex[start];

                List<int>[] predecessors = new List<int>[count];
                foreach ((int addr, HashSet<int> successors) in _successors)
                {
                    if (!_dominatorIndex.TryGetValue(addr, out int from))
                        continue;
                    foreach (int successor in successors)
                    {
                        if (_dominatorIndex.TryGetValue(successor, out int to))
                            (predecessors[to] ??= new()).Add(from);
                    }
                }

                _dominatorSets = new BitArray[count];
                for (int i = 0; i < count; i++)
                    _dominatorSets[i] = i == startIndex ? new BitArray(count) : new BitArray(count, true);

                bool changed = true;
                while (changed)
                {
                    changed = false;
                    for (int i = 0; i < count; i++)
                    {
                        if (i == startIndex)
                            continue;

                        BitArray intersection = new(count, true);
                        foreach (int predecessor in predecessors[i] ?? Enumerable.Empty<int>())
                            intersection.And(_dominatorSets[predecessor]);
                        intersection[i] = true;

                        if (!SameBits(intersection, _dominatorSets[i]))
                        {
                            _dominatorSets[i] = intersection;
                            changed = true;
                        }
                    }
                }
            }

            private static bool SameBits(BitArray left, BitArray right)
            {
                int words = (left.Length + 31) / 32;
                int[] leftWords = new int[words];
                int[] rightWords = new int[words];
                left.CopyTo(leftWords, 0);
                right.CopyTo(rightWords, 0);
                return leftWords.AsSpan().SequenceEqual(rightWords);
            }
        }
    }
}
