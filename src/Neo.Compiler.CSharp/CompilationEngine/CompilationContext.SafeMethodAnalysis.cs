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
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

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

                if (TryFindReachableViolation(roots, (m, _) => WritesStorageDirectly(m), out MethodConvert? writer))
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
        /// Tracks abstract delegate pointer targets (and optional small integer constants for
        /// stack/pack indexing) for per-<c>CALLA</c> interprocedural <c>[Safe]</c> analysis.
        /// </summary>
        private readonly struct DelegateValue : IEquatable<DelegateValue>
        {
            public static readonly DelegateValue Empty = new(false, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet<int>.Empty, null);
            public static readonly DelegateValue Any = new(true, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet<int>.Empty, null);

            public bool IsAny { get; }
            public ImmutableHashSet<MethodConvert> Targets { get; }
            public ImmutableHashSet<int> ContainerIds { get; }
            public int? IntConst { get; }

            private DelegateValue(bool isAny, ImmutableHashSet<MethodConvert> targets, ImmutableHashSet<int> containerIds, int? intConst)
            {
                IsAny = isAny;
                Targets = targets;
                ContainerIds = containerIds;
                IntConst = intConst;
            }

            public static DelegateValue Singleton(MethodConvert target)
                => new(false, ImmutableHashSet.Create(target), ImmutableHashSet<int>.Empty, null);

            public static DelegateValue FromContainer(int containerId)
                => new(false, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet.Create(containerId), null);

            public static DelegateValue FromInt(int value)
                => new(false, ImmutableHashSet<MethodConvert>.Empty, ImmutableHashSet<int>.Empty, value);

            public DelegateValue WithoutInt()
                => IntConst.HasValue ? new(IsAny, Targets, ContainerIds, null) : this;

            public bool HasPayload => IsAny || !Targets.IsEmpty || !ContainerIds.IsEmpty;

            public DelegateValue UnionPayload(DelegateValue other)
            {
                bool any = IsAny || other.IsAny;
                ImmutableHashSet<MethodConvert> targets = any ? ImmutableHashSet<MethodConvert>.Empty : Targets.Union(other.Targets);
                ImmutableHashSet<int> containers = ContainerIds.Union(other.ContainerIds);
                return !any && targets.IsEmpty && containers.IsEmpty
                    ? Empty
                    : new(any, targets, containers, null);
            }

            public DelegateValue Join(DelegateValue other)
            {
                bool any = IsAny || other.IsAny;
                ImmutableHashSet<MethodConvert> targets = any ? ImmutableHashSet<MethodConvert>.Empty : Targets.Union(other.Targets);
                ImmutableHashSet<int> containers = ContainerIds.Union(other.ContainerIds);
                int? intConst = IntConst.HasValue && other.IntConst.HasValue && IntConst.Value == other.IntConst.Value
                    ? IntConst
                    : null;
                return new(any, targets, containers, intConst);
            }

            public bool Equals(DelegateValue other)
                => IsAny == other.IsAny
                   && IntConst == other.IntConst
                   && ContainerIds.SetEquals(other.ContainerIds)
                   && (IsAny || Targets.SetEquals(other.Targets));

            public override bool Equals(object? obj) => obj is DelegateValue other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(IsAny, IntConst, Targets.Count, ContainerIds.Count);
        }

        private readonly record struct ActiveTryFrame(int CatchIdx, int FinallyIdx, bool IsFinally, int EntryStackDepth);

        private sealed record DelegateFlowState(
            ImmutableArray<DelegateValue> Stack,
            ImmutableDictionary<int, DelegateValue> Locals,
            ImmutableDictionary<int, DelegateValue> Args,
            ImmutableArray<ActiveTryFrame> TryFrames,
            ImmutableDictionary<int, ImmutableHashSet<int>> FinallyEndTargets,
            ImmutableHashSet<int> ExceptionalFinallySet)
        {
            public bool StateEquals(DelegateFlowState other)
            {
                if (Stack.Length != other.Stack.Length || !TryFrames.SequenceEqual(other.TryFrames))
                    return false;
                if (!ExceptionalFinallySet.SetEquals(other.ExceptionalFinallySet) || FinallyEndTargets.Count != other.FinallyEndTargets.Count)
                    return false;
                foreach (var (finIdx, targets) in FinallyEndTargets)
                    if (!other.FinallyEndTargets.TryGetValue(finIdx, out var otherTargets) || !targets.SetEquals(otherTargets))
                        return false;
                for (int i = 0; i < Stack.Length; i++)
                    if (!Stack[i].Equals(other.Stack[i]))
                        return false;
                return DictEquals(Locals, other.Locals) && DictEquals(Args, other.Args);
            }

            public DelegateFlowState Join(DelegateFlowState other)
            {
                ImmutableArray<DelegateValue> stack;
                if (Stack.Length == other.Stack.Length)
                {
                    ImmutableArray<DelegateValue>.Builder? sb = null;
                    for (int i = 0; i < Stack.Length; i++)
                    {
                        DelegateValue joined = Stack[i].Join(other.Stack[i]);
                        if (!joined.Equals(Stack[i]))
                        {
                            sb ??= Stack.ToBuilder();
                            sb[i] = joined;
                        }
                    }
                    stack = sb is null ? Stack : sb.ToImmutable();
                }
                else
                {
                    DelegateValue merged = DelegateValue.Empty;
                    foreach (DelegateValue v in Stack) merged = merged.UnionPayload(v);
                    foreach (DelegateValue v in other.Stack) merged = merged.UnionPayload(v);
                    int paddedLen = Math.Min(16, Math.Max(Stack.Length, other.Stack.Length));
                    stack = paddedLen <= 0
                        ? ImmutableArray<DelegateValue>.Empty
                        : [.. Enumerable.Repeat(merged, paddedLen)];
                }

                ImmutableArray<ActiveTryFrame> frames = TryFrames.SequenceEqual(other.TryFrames)
                    ? TryFrames
                    : [.. TryFrames.Union(other.TryFrames)];

                ImmutableDictionary<int, ImmutableHashSet<int>> endTargets = FinallyEndTargets;
                if (!ReferenceEquals(FinallyEndTargets, other.FinallyEndTargets))
                {
                    var eb = FinallyEndTargets.ToBuilder();
                    foreach (var (k, set) in other.FinallyEndTargets)
                        eb[k] = eb.TryGetValue(k, out var cur) ? cur.Union(set) : set;
                    endTargets = eb.ToImmutable();
                }

                return new(
                    stack,
                    JoinDict(Locals, other.Locals),
                    JoinDict(Args, other.Args),
                    frames,
                    endTargets,
                    ExceptionalFinallySet.Union(other.ExceptionalFinallySet));
            }

            private static bool DictEquals(ImmutableDictionary<int, DelegateValue> a, ImmutableDictionary<int, DelegateValue> b)
            {
                if (a.Count != b.Count) return false;
                foreach (var (k, v) in a)
                    if (!b.TryGetValue(k, out var bv) || !v.Equals(bv))
                        return false;
                return true;
            }

            private static ImmutableDictionary<int, DelegateValue> JoinDict(
                ImmutableDictionary<int, DelegateValue> a,
                ImmutableDictionary<int, DelegateValue> b)
            {
                if (ReferenceEquals(a, b)) return a;
                ImmutableDictionary<int, DelegateValue>.Builder builder = a.ToBuilder();
                foreach (var (k, bv) in b)
                {
                    if (builder.TryGetValue(k, out var av))
                    {
                        DelegateValue joined = av.Join(bv);
                        if (!joined.Equals(av))
                            builder[k] = joined;
                    }
                    else
                    {
                        builder[k] = bv;
                    }
                }
                return builder.ToImmutable();
            }
        }

        private static bool CanCarryExternalDelegate(ITypeSymbol? type, HashSet<ITypeSymbol>? visited = null)
        {
            if (type is null) return true;
            if (type.TypeKind == TypeKind.Enum) return false;
            if (type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char
                or SpecialType.System_SByte or SpecialType.System_Byte
                or SpecialType.System_Int16 or SpecialType.System_UInt16
                or SpecialType.System_Int32 or SpecialType.System_UInt32
                or SpecialType.System_Int64 or SpecialType.System_UInt64
                or SpecialType.System_Decimal or SpecialType.System_Single or SpecialType.System_Double
                or SpecialType.System_String or SpecialType.System_IntPtr or SpecialType.System_UIntPtr)
                return false;
            if (type.TypeKind is TypeKind.Delegate or TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Dynamic)
                return true;
            if (type.SpecialType is SpecialType.System_Object)
                return true;
            if (type is IArrayTypeSymbol arr)
                return CanCarryExternalDelegate(arr.ElementType, visited);
            if (type is INamedTypeSymbol named)
            {
                string fullName = named.ToDisplayString();
                if (fullName is "System.Numerics.BigInteger"
                    or "System.Guid" or "System.DateTime" or "System.TimeSpan"
                    or "Neo.SmartContract.Framework.ByteString"
                    or "Neo.SmartContract.Framework.UInt160"
                    or "Neo.SmartContract.Framework.UInt256"
                    or "Neo.SmartContract.Framework.ECPoint")
                    return false;
                if (fullName is "System.Delegate" or "System.MulticastDelegate")
                    return true;
                visited ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                if (!visited.Add(named))
                    return false;
                foreach (ITypeSymbol typeArg in named.TypeArguments)
                    if (CanCarryExternalDelegate(typeArg, visited))
                        return true;
                for (INamedTypeSymbol? cur = named; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
                {
                    foreach (ISymbol member in cur.GetMembers())
                        if (member is IFieldSymbol { IsStatic: false } field && CanCarryExternalDelegate(field.Type, visited))
                            return true;
                }
            }
            return false;
        }

        private bool TryFindReachableViolation(
            IReadOnlyList<MethodConvert> roots,
            Func<MethodConvert, IReadOnlySet<MethodConvert>, bool> predicate,
            out MethodConvert? violatingMethod)
        {
            List<MethodConvert> visitOrder = new();
            HashSet<MethodConvert> reachable = new();
            HashSet<MethodConvert> invokedViaCallA = new();
            Dictionary<Instruction, MethodConvert> entryByFirstIns = new();
            foreach (MethodConvert converted in _methodsConverted)
            {
                if (converted.Instructions.Count > 0)
                    entryByFirstIns.TryAdd(converted.Instructions[0], converted);
            }
            Dictionary<int, DelegateValue> staticSlots = new();
            Dictionary<(MethodConvert Method, int InsIndex), int> containerSiteIds = new();
            Dictionary<int, DelegateValue> containerElements = new();
            Dictionary<int, int> containerFixedArities = new();
            Dictionary<MethodConvert, Dictionary<int, DelegateValue>> argSummaries = new();
            Dictionary<MethodConvert, DelegateValue> returnSummaries = new();

            int GetContainerId(MethodConvert m, int insIdx)
            {
                if (!containerSiteIds.TryGetValue((m, insIdx), out int cid))
                {
                    cid = containerSiteIds.Count;
                    containerSiteIds[(m, insIdx)] = cid;
                }
                return cid;
            }

            bool AddReachable(MethodConvert method)
            {
                if (!reachable.Add(method))
                    return false;
                visitOrder.Add(method);
                return true;
            }

            bool MergeSlot(Dictionary<int, DelegateValue> map, int slot, DelegateValue incoming)
            {
                incoming = incoming.WithoutInt();
                if (!incoming.HasPayload)
                    return false;
                if (map.TryGetValue(slot, out var existing))
                {
                    DelegateValue merged = existing.UnionPayload(incoming);
                    if (merged.Equals(existing))
                        return false;
                    map[slot] = merged;
                    return true;
                }
                map[slot] = incoming;
                return true;
            }

            bool MergeArg(MethodConvert callee, int paramIndex, DelegateValue incoming)
            {
                incoming = incoming.WithoutInt();
                if (!incoming.HasPayload)
                    return false;
                if (!argSummaries.TryGetValue(callee, out var map))
                {
                    map = new Dictionary<int, DelegateValue>();
                    argSummaries[callee] = map;
                }
                return MergeSlot(map, paramIndex, incoming);
            }

            bool MergeReturn(MethodConvert method, DelegateValue incoming)
            {
                incoming = incoming.WithoutInt();
                if (!incoming.HasPayload)
                    return false;
                if (returnSummaries.TryGetValue(method, out var existing))
                {
                    DelegateValue merged = existing.UnionPayload(incoming);
                    if (merged.Equals(existing))
                        return false;
                    returnSummaries[method] = merged;
                    return true;
                }
                returnSummaries[method] = incoming;
                return true;
            }

            bool MergeContainerElement(int cid, DelegateValue incoming)
                => MergeSlot(containerElements, cid, incoming);

            DelegateValue ReadContainerElements(DelegateValue container)
            {
                if (container.IsAny)
                    return DelegateValue.Any;
                DelegateValue acc = DelegateValue.Empty;
                foreach (int cid in container.ContainerIds)
                {
                    if (containerElements.TryGetValue(cid, out var elem))
                        acc = acc.UnionPayload(elem);
                }
                return acc;
            }

            void RecordContainerArity(int cid, int? exactArity)
            {
                if (exactArity is int arity && arity is >= 0 and <= 64)
                {
                    if (!containerFixedArities.TryGetValue(cid, out int prev))
                        containerFixedArities[cid] = arity;
                    else if (prev != arity)
                        containerFixedArities[cid] = -1;
                }
                else
                {
                    containerFixedArities[cid] = -1;
                }
            }

            int? TryGetContainerArity(DelegateValue container)
            {
                if (container.IsAny || container.ContainerIds.Count != 1)
                    return null;
                foreach (int cid in container.ContainerIds)
                    return containerFixedArities.TryGetValue(cid, out int arity) && arity >= 0 ? arity : null;
                return null;
            }

            foreach (MethodConvert root in roots)
            {
                AddReachable(root);
                if (root.Symbol.Name == "_initialize")
                    continue;
                int offset = NeedInstanceConstructor(root.Symbol) && root.Symbol.Parameters.Length < GetParameterSlotCount(root) ? 1 : 0;
                for (int p = 0; p < root.Symbol.Parameters.Length; p++)
                {
                    if (CanCarryExternalDelegate(root.Symbol.Parameters[p].Type))
                        MergeArg(root, p + offset, DelegateValue.Any);
                }
            }

            // Compute fixed point across reachable methods, static/container slots, call arguments, and returns.
            bool changed;
            do
            {
                changed = false;
                for (int mi = 0; mi < visitOrder.Count; mi++)
                {
                    MethodConvert method = visitOrder[mi];
                    if (method.Instructions.Count == 0)
                        continue;

                    changed |= AnalyzeMethodDelegateFlow(
                        method,
                        entryByFirstIns,
                        staticSlots,
                        idx => GetContainerId(method, idx),
                        RecordContainerArity,
                        TryGetContainerArity,
                        ReadContainerElements,
                        argSummaries.TryGetValue(method, out var seedArgs) ? seedArgs : null,
                        returnSummaries,
                        AddReachable,
                        target => invokedViaCallA.Add(target),
                        (slot, val) => MergeSlot(staticSlots, slot, val),
                        MergeContainerElement,
                        MergeArg,
                        val => MergeReturn(method, val));
                }
            }
            while (changed);

            foreach (MethodConvert candidate in visitOrder)
            {
                if (predicate(candidate, invokedViaCallA))
                {
                    violatingMethod = candidate;
                    return true;
                }
            }

            violatingMethod = null;
            return false;
        }

        private static int GetParameterSlotCount(MethodConvert method)
        {
            foreach (Instruction ins in method.Instructions)
            {
                if (ins.OpCode == OpCode.INITSLOT && ins.Operand is { Length: >= 2 })
                    return ins.Operand[1];
            }
            return method.Symbol.Parameters.Length;
        }

        private bool AnalyzeMethodDelegateFlow(
            MethodConvert method,
            IReadOnlyDictionary<Instruction, MethodConvert> entryByFirstIns,
            IReadOnlyDictionary<int, DelegateValue> staticSlots,
            Func<int, int> getContainerId,
            Action<int, int?> recordContainerArity,
            Func<DelegateValue, int?> tryGetContainerArity,
            Func<DelegateValue, DelegateValue> readContainerElements,
            IReadOnlyDictionary<int, DelegateValue>? seedArgs,
            IReadOnlyDictionary<MethodConvert, DelegateValue> returnSummaries,
            Func<MethodConvert, bool> addReachable,
            Action<MethodConvert> recordCallATarget,
            Func<int, DelegateValue, bool> mergeStaticSlot,
            Func<int, DelegateValue, bool> mergeContainerElement,
            Func<MethodConvert, int, DelegateValue, bool> mergeArg,
            Func<DelegateValue, bool> mergeReturn)
        {
            bool globalChanged = false;
            IReadOnlyList<Instruction> instructions = method.Instructions;
            Dictionary<Instruction, int> indexByIns = new(instructions.Count);
            for (int i = 0; i < instructions.Count; i++)
                indexByIns[instructions[i]] = i;

            ImmutableDictionary<int, DelegateValue> initialArgs = seedArgs is null
                ? ImmutableDictionary<int, DelegateValue>.Empty
                : seedArgs.ToImmutableDictionary();
            DelegateFlowState initialState = new(
                ImmutableArray<DelegateValue>.Empty,
                ImmutableDictionary<int, DelegateValue>.Empty,
                initialArgs,
                ImmutableArray<ActiveTryFrame>.Empty,
                ImmutableDictionary<int, ImmutableHashSet<int>>.Empty,
                ImmutableHashSet<int>.Empty);

            Dictionary<int, DelegateFlowState> stateBefore = new();
            Queue<int> worklist = new();
            HashSet<int> queued = new();

            void Enqueue(int idx, DelegateFlowState state)
            {
                if ((uint)idx >= (uint)instructions.Count)
                    return;
                if (stateBefore.TryGetValue(idx, out var existing))
                {
                    DelegateFlowState joined = existing.Join(state);
                    if (joined.StateEquals(existing))
                        return;
                    stateBefore[idx] = joined;
                }
                else
                {
                    stateBefore[idx] = state;
                }
                if (queued.Add(idx))
                    worklist.Enqueue(idx);
            }

            void PropagateToHandlers(
                ImmutableArray<ActiveTryFrame> frames,
                ImmutableDictionary<int, ImmutableHashSet<int>> endTargets,
                ImmutableHashSet<int> excFinally,
                ImmutableDictionary<int, DelegateValue> curLocals,
                ImmutableDictionary<int, DelegateValue> curArgs,
                IReadOnlyList<DelegateValue> curStack)
            {
                for (int f = frames.Length - 1; f >= 0; f--)
                {
                    ActiveTryFrame frame = frames[f];
                    if (frame.IsFinally)
                        continue;
                    var outer = frames.RemoveRange(f, frames.Length - f);
                    int keepDepth = Math.Clamp(frame.EntryStackDepth, 0, curStack.Count);
                    ImmutableArray<DelegateValue> prefix = keepDepth == 0
                        ? ImmutableArray<DelegateValue>.Empty
                        : [.. curStack.Take(keepDepth)];
                    if (frame.CatchIdx >= 0)
                    {
                        var catchFrames = outer.Add(new ActiveTryFrame(-1, frame.FinallyIdx, IsFinally: false, keepDepth));
                        Enqueue(frame.CatchIdx, new(prefix.Add(DelegateValue.Empty), curLocals, curArgs, catchFrames, endTargets, excFinally));
                        return;
                    }
                    if (frame.FinallyIdx >= 0)
                    {
                        var finFrames = outer.Add(new ActiveTryFrame(-1, frame.FinallyIdx, IsFinally: true, keepDepth));
                        Enqueue(
                            frame.FinallyIdx,
                            new(
                                prefix,
                                curLocals,
                                curArgs,
                                finFrames,
                                endTargets.Remove(frame.FinallyIdx),
                                excFinally.Add(frame.FinallyIdx)));
                        return;
                    }
                }
            }

            static DelegateValue Pop(List<DelegateValue> stack)
            {
                if (stack.Count == 0)
                    return DelegateValue.Empty;
                DelegateValue top = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                return top;
            }

            static DelegateValue UnionAndClear(List<DelegateValue> stack)
            {
                DelegateValue acc = DelegateValue.Empty;
                foreach (DelegateValue v in stack)
                    acc = acc.UnionPayload(v);
                stack.Clear();
                return acc;
            }

            void ApplyTargetCall(
                IEnumerable<MethodConvert> targets,
                IReadOnlyList<DelegateValue> poppedArgs,
                bool returnsValue,
                List<DelegateValue> stack,
                bool cdeclOrder)
            {
                DelegateValue ret = DelegateValue.Empty;
                foreach (MethodConvert target in targets)
                {
                    if (addReachable(target))
                        globalChanged = true;

                    bool targetCdecl = cdeclOrder && target.CallingConvention == CallingConvention.Cdecl;
                    for (int p = 0; p < poppedArgs.Count; p++)
                    {
                        int slotIdx = targetCdecl ? p : (poppedArgs.Count - 1 - p);
                        if (mergeArg(target, slotIdx, poppedArgs[p]))
                            globalChanged = true;
                    }

                    if (returnsValue && returnSummaries.TryGetValue(target, out var calleeRet))
                        ret = ret.UnionPayload(calleeRet);
                }

                if (returnsValue)
                    stack.Add(ret);
            }

            Enqueue(0, initialState);

            while (worklist.Count > 0)
            {
                int idx = worklist.Dequeue();
                queued.Remove(idx);

                DelegateFlowState entry = stateBefore[idx];
                Instruction ins = instructions[idx];
                OpCode op = ins.OpCode;

                List<DelegateValue> stack = [.. entry.Stack];
                ImmutableDictionary<int, DelegateValue> locals = entry.Locals;
                ImmutableDictionary<int, DelegateValue> args = entry.Args;
                ImmutableArray<ActiveTryFrame> tryFrames = entry.TryFrames;
                ImmutableDictionary<int, ImmutableHashSet<int>> finallyEndTargets = entry.FinallyEndTargets;
                ImmutableHashSet<int> exceptionalFinallySet = entry.ExceptionalFinallySet;
                bool fallThrough = true;

                DelegateFlowState Snapshot(ImmutableArray<DelegateValue> s)
                    => new(s, locals, args, tryFrames, finallyEndTargets, exceptionalFinallySet);

                if (!tryFrames.IsEmpty && CanInstructionFault(op))
                    PropagateToHandlers(tryFrames, finallyEndTargets, exceptionalFinallySet, locals, args, stack);

                if (TryDecodeSmallIntPush(ins, out int pushedInt))
                {
                    stack.Add(DelegateValue.FromInt(pushedInt));
                }
                else if (op == OpCode.PUSHA)
                {
                    stack.Add(method.PushaTargets.TryGetValue(ins, out var target)
                        ? DelegateValue.Singleton(target)
                        : DelegateValue.Empty);
                }
                else if (TryDecodeSlotAccess(ins, out var slotKind, out bool isStore, out int slotIndex))
                {
                    if (isStore)
                    {
                        DelegateValue val = Pop(stack).WithoutInt();
                        switch (slotKind)
                        {
                            case 0:
                                locals = locals.SetItem(slotIndex, val);
                                break;
                            case 1:
                                args = args.SetItem(slotIndex, val);
                                break;
                            case 2:
                                if (mergeStaticSlot(slotIndex, val))
                                    globalChanged = true;
                                break;
                        }
                    }
                    else
                    {
                        stack.Add(slotKind switch
                        {
                            0 => locals.TryGetValue(slotIndex, out var lv) ? lv : DelegateValue.Empty,
                            1 => args.TryGetValue(slotIndex, out var av) ? av : DelegateValue.Empty,
                            2 => staticSlots.TryGetValue(slotIndex, out var sv) ? sv : DelegateValue.Empty,
                            _ => DelegateValue.Empty,
                        });
                    }
                }
                else if (op == OpCode.INITSLOT)
                {
                    stack.Clear();
                    locals = ImmutableDictionary<int, DelegateValue>.Empty;
                    args = initialArgs;
                }
                else if (op is OpCode.INITSSLOT or OpCode.CLEAR)
                {
                    stack.Clear();
                }
                else if (op == OpCode.DEPTH)
                {
                    stack.Add(DelegateValue.FromInt(stack.Count));
                }
                else if (TryApplyStackShuffle(op, stack))
                {
                }
                else if (op is OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP)
                {
                    int cid = getContainerId(idx);
                    DelegateValue countVal = Pop(stack);
                    if (countVal.IntConst is int count && count >= 0)
                    {
                        recordContainerArity(cid, op == OpCode.PACKMAP ? null : count);
                        int itemCount = op == OpCode.PACKMAP ? 2 * count : count;
                        for (int k = 0; k < itemCount; k++)
                            if (mergeContainerElement(cid, Pop(stack)))
                                globalChanged = true;
                    }
                    else
                    {
                        recordContainerArity(cid, null);
                        if (mergeContainerElement(cid, UnionAndClear(stack)))
                            globalChanged = true;
                    }
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op is OpCode.NEWARRAY or OpCode.NEWSTRUCT or OpCode.NEWARRAY_T)
                {
                    int cid = getContainerId(idx);
                    recordContainerArity(cid, Pop(stack).IntConst);
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op is OpCode.NEWARRAY0 or OpCode.NEWSTRUCT0 or OpCode.NEWMAP)
                {
                    int cid = getContainerId(idx);
                    recordContainerArity(cid, op == OpCode.NEWMAP ? null : 0);
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op is OpCode.SETITEM or OpCode.APPEND)
                {
                    DelegateValue val = Pop(stack);
                    DelegateValue keyOrCol = Pop(stack);
                    DelegateValue col = op == OpCode.SETITEM ? Pop(stack) : keyOrCol;
                    DelegateValue elem = op == OpCode.SETITEM ? val.UnionPayload(keyOrCol) : val;
                    foreach (int cid in col.ContainerIds)
                    {
                        if (op == OpCode.APPEND)
                            recordContainerArity(cid, null);
                        if (mergeContainerElement(cid, elem))
                            globalChanged = true;
                    }
                }
                else if (op is OpCode.PICKITEM or OpCode.POPITEM)
                {
                    if (op == OpCode.PICKITEM)
                        Pop(stack);
                    DelegateValue col = Pop(stack);
                    if (op == OpCode.POPITEM)
                    {
                        foreach (int cid in col.ContainerIds)
                            recordContainerArity(cid, null);
                    }
                    stack.Add(readContainerElements(col));
                }
                else if (op is OpCode.VALUES or OpCode.KEYS)
                {
                    int cid = getContainerId(idx);
                    recordContainerArity(cid, null);
                    DelegateValue src = Pop(stack);
                    if (op == OpCode.VALUES && mergeContainerElement(cid, readContainerElements(src)))
                        globalChanged = true;
                    stack.Add(DelegateValue.FromContainer(cid));
                }
                else if (op == OpCode.CONVERT)
                {
                    stack.Add(Pop(stack).WithoutInt());
                }
                else if (op == OpCode.UNPACK)
                {
                    DelegateValue col = Pop(stack);
                    DelegateValue elem = readContainerElements(col);
                    if (tryGetContainerArity(col) is int arity)
                    {
                        for (int k = 0; k < arity; k++)
                            stack.Add(elem);
                        stack.Add(DelegateValue.FromInt(arity));
                    }
                    else
                    {
                        for (int k = 0; k < 8; k++)
                            stack.Add(elem);
                        stack.Add(DelegateValue.Empty);
                    }
                }
                else if (op is OpCode.CALL or OpCode.CALL_L)
                {
                    if (method.DirectCallTargets.TryGetValue(ins, out var callee))
                    {
                        int paramCount = GetParameterSlotCount(callee);
                        DelegateValue[] popped = new DelegateValue[paramCount];
                        for (int p = 0; p < paramCount; p++)
                            popped[p] = Pop(stack);
                        bool hasRet = !callee.Symbol.ReturnsVoid || callee.Symbol.MethodKind == MethodKind.Constructor && callee.Symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty;
                        ApplyTargetCall([callee], popped, hasRet, stack, cdeclOrder: true);
                    }
                }
                else if (op == OpCode.CALLA)
                {
                    if (method.VirtualCallInstructions.TryGetValue(ins, out var vcall))
                    {
                        int paramCount = vcall.TargetSymbol.Parameters.Length + (NeedInstanceConstructor(vcall.TargetSymbol) ? 1 : 0);
                        Pop(stack);
                        DelegateValue[] popped = new DelegateValue[paramCount];
                        for (int p = 0; p < paramCount; p++)
                            popped[p] = Pop(stack);
                        var vTargets = ResolveVirtualCallTargets(vcall.ReceiverType, vcall.SlotIndex, vcall.TargetSymbol);
                        ApplyTargetCall(vTargets, popped, !vcall.TargetSymbol.ReturnsVoid, stack, cdeclOrder: true);
                    }
                    else
                    {
                        DelegateValue targetVal = Pop(stack);
                        bool hasSig = method.DelegateCallSignatures.TryGetValue(ins, out var sig);
                        int argCount = hasSig ? sig.ArgumentCount : 0;
                        bool returnsValue = hasSig && sig.ReturnsValue;
                        DelegateValue[] popped = new DelegateValue[argCount];
                        for (int p = 0; p < argCount; p++)
                            popped[p] = Pop(stack);

                        if (targetVal.IsAny)
                        {
                            var allTargets = EnumerateAllDelegateTargets().ToArray();
                            foreach (MethodConvert t in allTargets)
                                recordCallATarget(t);
                            ApplyTargetCall(allTargets, popped, returnsValue, stack, cdeclOrder: true);
                            if (returnsValue)
                            {
                                Pop(stack);
                                stack.Add(DelegateValue.Any);
                            }
                        }
                        else if (!targetVal.Targets.IsEmpty)
                        {
                            foreach (MethodConvert t in targetVal.Targets)
                                recordCallATarget(t);
                            ApplyTargetCall(targetVal.Targets, popped, returnsValue, stack, cdeclOrder: true);
                        }
                        else if (returnsValue)
                        {
                            stack.Add(DelegateValue.Empty);
                        }
                    }
                }
                else if (op == OpCode.SYSCALL && ins.Operand is { Length: >= 4 })
                {
                    uint hash = BitConverter.ToUInt32(ins.Operand, 0);
                    if (ApplicationEngine.Services.TryGetValue(hash, out var desc))
                    {
                        for (int p = 0; p < desc.Parameters.Count; p++)
                            Pop(stack);
                        bool returnsValue = desc.Handler.ReturnType != typeof(void)
                            || hash == ApplicationEngine.System_Contract_Call.Hash
                            || hash == ApplicationEngine.System_Runtime_LoadScript.Hash
                            || hash == ApplicationEngine.System_Iterator_Value.Hash
                            || hash == ApplicationEngine.System_Runtime_CurrentSigners.Hash;
                        if (returnsValue)
                        {
                            int cid = getContainerId(idx);
                            recordContainerArity(cid, null);
                            DelegateValue selfContainer = DelegateValue.FromContainer(cid);
                            mergeContainerElement(cid, selfContainer);
                            stack.Add(selfContainer);
                        }
                    }
                }
                else if (op == OpCode.CALLT && ins.Operand is { Length: >= 2 })
                {
                    ushort tokenIndex = BitConverter.ToUInt16(ins.Operand, 0);
                    if (tokenIndex < _methodTokens.Count)
                    {
                        var token = _methodTokens[tokenIndex];
                        for (int p = 0; p < token.ParametersCount; p++)
                            Pop(stack);
                        if (token.HasReturnValue)
                        {
                            int cid = getContainerId(idx);
                            recordContainerArity(cid, null);
                            DelegateValue selfContainer = DelegateValue.FromContainer(cid);
                            mergeContainerElement(cid, selfContainer);
                            stack.Add(selfContainer);
                        }
                    }
                }
                else if (op is OpCode.JMP or OpCode.JMP_L)
                {
                    if (ins.Target?.Instruction is { } targetIns)
                    {
                        if (indexByIns.TryGetValue(targetIns, out int targetIdx))
                        {
                            Enqueue(targetIdx, Snapshot([.. stack]));
                        }
                        else if (entryByFirstIns.TryGetValue(targetIns, out MethodConvert? tailTarget))
                        {
                            if (addReachable(tailTarget))
                                globalChanged = true;
                            if (stack.Count > 0 && mergeArg(tailTarget, 0, stack[^1]))
                                globalChanged = true;
                        }
                    }
                    fallThrough = false;
                }
                else if (op is OpCode.JMPIF or OpCode.JMPIF_L or OpCode.JMPIFNOT or OpCode.JMPIFNOT_L)
                {
                    Pop(stack);
                    if (ins.Target?.Instruction is { } targetIns && indexByIns.TryGetValue(targetIns, out int targetIdx))
                        Enqueue(targetIdx, Snapshot([.. stack]));
                }
                else if (op is >= OpCode.JMPEQ and <= OpCode.JMPLE_L)
                {
                    Pop(stack);
                    Pop(stack);
                    if (ins.Target?.Instruction is { } targetIns && indexByIns.TryGetValue(targetIns, out int targetIdx))
                        Enqueue(targetIdx, Snapshot([.. stack]));
                }
                else if (op is OpCode.TRY or OpCode.TRY_L)
                {
                    int catchIdx = ins.Target?.Instruction is { } catchIns && indexByIns.TryGetValue(catchIns, out int cIdx) ? cIdx : -1;
                    int finallyIdx = ins.Target2?.Instruction is { } finallyIns && indexByIns.TryGetValue(finallyIns, out int fIdx) ? fIdx : -1;
                    if (catchIdx >= 0 || finallyIdx >= 0)
                        tryFrames = tryFrames.Add(new ActiveTryFrame(catchIdx, finallyIdx, IsFinally: false, stack.Count));
                }
                else if (op is OpCode.ENDTRY or OpCode.ENDTRY_L)
                {
                    int endIdx = ins.Target?.Instruction is { } endIns && indexByIns.TryGetValue(endIns, out int eIdx) ? eIdx : -1;
                    if (!tryFrames.IsEmpty)
                    {
                        ActiveTryFrame ended = tryFrames[^1];
                        var outer = tryFrames.RemoveAt(tryFrames.Length - 1);
                        if (!ended.IsFinally && ended.FinallyIdx >= 0)
                        {
                            var finFrames = outer.Add(new ActiveTryFrame(-1, ended.FinallyIdx, IsFinally: true, ended.EntryStackDepth));
                            var curTargets = finallyEndTargets.TryGetValue(ended.FinallyIdx, out var set) ? set : ImmutableHashSet<int>.Empty;
                            if (endIdx >= 0)
                                curTargets = curTargets.Add(endIdx);
                            Enqueue(
                                ended.FinallyIdx,
                                new([.. stack], locals, args, finFrames, finallyEndTargets.SetItem(ended.FinallyIdx, curTargets), exceptionalFinallySet.Remove(ended.FinallyIdx)));
                        }
                        else if (endIdx >= 0)
                        {
                            Enqueue(endIdx, new([.. stack], locals, args, outer, finallyEndTargets, exceptionalFinallySet));
                        }
                    }
                    else if (endIdx >= 0)
                    {
                        Enqueue(endIdx, Snapshot([.. stack]));
                    }
                    fallThrough = false;
                }
                else if (op == OpCode.ENDFINALLY)
                {
                    if (!tryFrames.IsEmpty && tryFrames[^1].IsFinally)
                    {
                        ActiveTryFrame ended = tryFrames[^1];
                        var outer = tryFrames.RemoveAt(tryFrames.Length - 1);
                        var nextEndTargets = finallyEndTargets.Remove(ended.FinallyIdx);
                        var nextExc = exceptionalFinallySet.Remove(ended.FinallyIdx);

                        if (finallyEndTargets.TryGetValue(ended.FinallyIdx, out var endSet))
                        {
                            foreach (int contIdx in endSet)
                                Enqueue(contIdx, new([.. stack], locals, args, outer, nextEndTargets, nextExc));
                        }
                        if (exceptionalFinallySet.Contains(ended.FinallyIdx))
                            PropagateToHandlers(outer, nextEndTargets, nextExc, locals, args, stack);
                    }
                    fallThrough = false;
                }
                else if (op is OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG)
                {
                    fallThrough = false;
                }
                else if (op == OpCode.RET)
                {
                    if (stack.Count > 0 && mergeReturn(stack[^1]))
                        globalChanged = true;
                    fallThrough = false;
                }
                else
                {
                    ApplyValueOpStackEffect(op, stack);
                }

                if (fallThrough && idx + 1 < instructions.Count)
                    Enqueue(idx + 1, Snapshot([.. stack]));
            }

            return globalChanged;
        }

        private static bool CanInstructionFault(OpCode op) => op switch
        {
            OpCode.NOP or OpCode.PUSHA or OpCode.PUSHNULL or OpCode.PUSHT or OpCode.PUSHF or OpCode.PUSHM1
                or (>= OpCode.PUSH0 and <= OpCode.PUSH16)
                or (>= OpCode.PUSHINT8 and <= OpCode.PUSHINT256)
                or OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4
                or OpCode.INITSLOT or OpCode.INITSSLOT
                or (>= OpCode.LDSFLD0 and <= OpCode.STARG)
                or OpCode.JMP or OpCode.JMP_L or OpCode.TRY or OpCode.TRY_L
                or OpCode.ENDTRY or OpCode.ENDTRY_L or OpCode.ENDFINALLY
                or OpCode.RET or OpCode.ABORT or OpCode.ABORTMSG => false,
            _ => true,
        };

        private static bool TryApplyStackShuffle(OpCode op, List<DelegateValue> stack)
        {
            static DelegateValue Pop(List<DelegateValue> s)
            {
                if (s.Count == 0) return DelegateValue.Empty;
                DelegateValue top = s[^1];
                s.RemoveAt(s.Count - 1);
                return top;
            }

            switch (op)
            {
                case OpCode.DUP:
                    { DelegateValue a = Pop(stack); stack.Add(a); stack.Add(a); return true; }
                case OpCode.DROP:
                    Pop(stack); return true;
                case OpCode.NIP:
                    { DelegateValue b = Pop(stack); Pop(stack); stack.Add(b); return true; }
                case OpCode.OVER:
                    { DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(a); stack.Add(b); stack.Add(a); return true; }
                case OpCode.SWAP:
                    { DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(b); stack.Add(a); return true; }
                case OpCode.TUCK:
                    { DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(b); stack.Add(a); stack.Add(b); return true; }
                case OpCode.ROT:
                    { DelegateValue c = Pop(stack); DelegateValue b = Pop(stack); DelegateValue a = Pop(stack); stack.Add(b); stack.Add(c); stack.Add(a); return true; }
                case OpCode.REVERSE3 when stack.Count >= 3:
                    stack.Reverse(stack.Count - 3, 3); return true;
                case OpCode.REVERSE4 when stack.Count >= 4:
                    stack.Reverse(stack.Count - 4, 4); return true;
                case OpCode.PICK:
                    {
                        if (Pop(stack).IntConst is int pickIdx && (uint)pickIdx < (uint)stack.Count)
                            stack.Add(stack[stack.Count - 1 - pickIdx]);
                        else
                        {
                            DelegateValue acc = DelegateValue.Empty;
                            foreach (DelegateValue v in stack) acc = acc.UnionPayload(v);
                            stack.Add(acc);
                        }
                        return true;
                    }
                case OpCode.ROLL:
                    {
                        if (Pop(stack).IntConst is int rollIdx && (uint)rollIdx < (uint)stack.Count)
                        {
                            int pos = stack.Count - 1 - rollIdx;
                            DelegateValue picked = stack[pos];
                            stack.RemoveAt(pos);
                            stack.Add(picked);
                        }
                        else
                        {
                            DelegateValue acc = DelegateValue.Empty;
                            foreach (DelegateValue v in stack) acc = acc.UnionPayload(v);
                            stack.Clear();
                            stack.Add(acc);
                        }
                        return true;
                    }
                case OpCode.XDROP:
                    if (Pop(stack).IntConst is int dropIdx && (uint)dropIdx < (uint)stack.Count)
                    {
                        stack.RemoveAt(stack.Count - 1 - dropIdx);
                    }
                    else if (stack.Count > 0)
                    {
                        DelegateValue acc = DelegateValue.Empty;
                        foreach (DelegateValue v in stack) acc = acc.UnionPayload(v);
                        stack.RemoveAt(stack.Count - 1);
                        for (int i = 0; i < stack.Count; i++) stack[i] = acc;
                    }
                    return true;
                case OpCode.REVERSEN:
                    if (Pop(stack).IntConst is int revCount && revCount >= 0 && revCount <= stack.Count)
                    {
                        stack.Reverse(stack.Count - revCount, revCount);
                    }
                    else if (stack.Count > 0)
                    {
                        DelegateValue acc = DelegateValue.Empty;
                        foreach (DelegateValue v in stack) acc = acc.UnionPayload(v);
                        for (int i = 0; i < stack.Count; i++) stack[i] = acc;
                    }
                    return true;
                default:
                    return false;
            }
        }

        private static void ApplyValueOpStackEffect(OpCode op, List<DelegateValue> stack)
        {
            (int pops, int pushes) = op switch
            {
                OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4 or OpCode.PUSHNULL or OpCode.PUSHT or OpCode.PUSHF
                    or OpCode.PUSHINT64 or OpCode.PUSHINT128 or OpCode.PUSHINT256 => (0, 1),
                OpCode.ASSERT or OpCode.CLEARITEMS or OpCode.REVERSEITEMS => (1, 0),
                OpCode.ASSERTMSG or OpCode.REMOVE => (2, 0),
                OpCode.MEMCPY => (5, 0),
                OpCode.SIZE or OpCode.ISNULL or OpCode.ISTYPE or OpCode.NOT or OpCode.NZ or OpCode.INC or OpCode.DEC
                    or OpCode.NEGATE or OpCode.ABS or OpCode.SIGN or OpCode.INVERT or OpCode.SQRT
                    or OpCode.NEWBUFFER => (1, 1),
                OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD or OpCode.POW
                    or OpCode.AND or OpCode.OR or OpCode.XOR or OpCode.SHL or OpCode.SHR
                    or OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL
                    or OpCode.LT or OpCode.LE or OpCode.GT or OpCode.GE or OpCode.CAT or OpCode.BOOLAND or OpCode.BOOLOR
                    or OpCode.MIN or OpCode.MAX or OpCode.HASKEY or OpCode.LEFT or OpCode.RIGHT => (2, 1),
                OpCode.SUBSTR or OpCode.WITHIN or OpCode.MODMUL or OpCode.MODPOW => (3, 1),
                _ => (0, 0),
            };
            for (int i = 0; i < pops && stack.Count > 0; i++)
                stack.RemoveAt(stack.Count - 1);
            for (int i = 0; i < pushes; i++)
                stack.Add(DelegateValue.Empty);
        }

        private static bool TryDecodeSmallIntPush(Instruction ins, out int value)
        {
            OpCode op = ins.OpCode;
            if (op == OpCode.PUSHM1) { value = -1; return true; }
            if (op is >= OpCode.PUSH0 and <= OpCode.PUSH16) { value = (int)(op - OpCode.PUSH0); return true; }
            if (op == OpCode.PUSHINT8 && ins.Operand is { Length: 1 }) { value = (sbyte)ins.Operand[0]; return true; }
            if (op == OpCode.PUSHINT16 && ins.Operand is { Length: 2 }) { value = BitConverter.ToInt16(ins.Operand, 0); return true; }
            if (op == OpCode.PUSHINT32 && ins.Operand is { Length: 4 }) { value = BitConverter.ToInt32(ins.Operand, 0); return true; }
            value = 0;
            return false;
        }

        private static bool TryDecodeSlotAccess(Instruction ins, out int kind, out bool isStore, out int slotIndex)
        {
            OpCode op = ins.OpCode;
            if (op is >= OpCode.LDLOC0 and <= OpCode.LDLOC6) { kind = 0; isStore = false; slotIndex = op - OpCode.LDLOC0; return true; }
            if (op is >= OpCode.STLOC0 and <= OpCode.STLOC6) { kind = 0; isStore = true; slotIndex = op - OpCode.STLOC0; return true; }
            if (op is >= OpCode.LDARG0 and <= OpCode.LDARG6) { kind = 1; isStore = false; slotIndex = op - OpCode.LDARG0; return true; }
            if (op is >= OpCode.STARG0 and <= OpCode.STARG6) { kind = 1; isStore = true; slotIndex = op - OpCode.STARG0; return true; }
            if (op is >= OpCode.LDSFLD0 and <= OpCode.LDSFLD6) { kind = 2; isStore = false; slotIndex = op - OpCode.LDSFLD0; return true; }
            if (op is >= OpCode.STSFLD0 and <= OpCode.STSFLD6) { kind = 2; isStore = true; slotIndex = op - OpCode.STSFLD0; return true; }
            if (ins.Operand is { Length: >= 1 })
            {
                if (op == OpCode.LDLOC) { kind = 0; isStore = false; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.STLOC) { kind = 0; isStore = true; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.LDARG) { kind = 1; isStore = false; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.STARG) { kind = 1; isStore = true; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.LDSFLD) { kind = 2; isStore = false; slotIndex = ins.Operand[0]; return true; }
                if (op == OpCode.STSFLD) { kind = 2; isStore = true; slotIndex = ins.Operand[0]; return true; }
            }
            kind = -1;
            isStore = false;
            slotIndex = -1;
            return false;
        }

        private IEnumerable<MethodConvert> ResolveVirtualCallTargets(
            INamedTypeSymbol receiverType,
            int slotIndex,
            IMethodSymbol targetSymbol)
        {
            HashSet<MethodConvert> targets = new();
            HashSet<INamedTypeSymbol> candidateTypes = new(SymbolEqualityComparer.Default);

            if (!receiverType.IsAbstract)
                candidateTypes.Add(receiverType);

            foreach (ITypeSymbol vtableType in _vtables.Keys)
            {
                if (vtableType is INamedTypeSymbol namedType &&
                    (SymbolEqualityComparer.Default.Equals(namedType, receiverType) ||
                     Helper.InheritsFrom(namedType, receiverType)))
                {
                    candidateTypes.Add(namedType);
                }
            }

            foreach (MethodConvert converted in _methodsConverted)
            {
                if (converted.Symbol.ContainingType is INamedTypeSymbol containingType &&
                    !containingType.IsAbstract &&
                    (SymbolEqualityComparer.Default.Equals(containingType, receiverType) ||
                     Helper.InheritsFrom(containingType, receiverType)))
                {
                    candidateTypes.Add(containingType);
                }
            }

            foreach (INamedTypeSymbol namedType in candidateTypes)
            {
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
                if (converted.Symbol.ContainingType is INamedTypeSymbol containingType &&
                    (SymbolEqualityComparer.Default.Equals(containingType, receiverType) ||
                     Helper.InheritsFrom(containingType, receiverType)) &&
                    OverridesOrEquals(converted.Symbol, targetSymbol))
                {
                    AddWithByRefAliases(converted, targets);
                }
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
        private bool MakesWriteCapableExternalCall(MethodConvert method, IReadOnlySet<MethodConvert> invokedViaCallA)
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
                // checked at the inline syscall or CALL/CALL_L emitted in each caller, unless the
                // extern stub itself was invoked dynamically as a delegate via CALLA.
                if (i == 0 && method.Symbol.IsExtern && !invokedViaCallA.Contains(method))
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
