// Copyright (C) 2015-2026 The Neo Project.
//
// IrCallGraph.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.IR;

/// <summary>
/// Interprocedural call and function-pointer reference graph over an <see cref="IrModule"/>.
/// </summary>
public sealed class IrCallGraph
{
    private readonly Dictionary<IrFunction, IReadOnlyList<IrFunction>> _directCallees;
    private readonly Dictionary<IrFunction, IReadOnlyList<IrFunction>> _addressTakenRefs;
    private readonly Dictionary<IrFunction, IReadOnlyList<IrFunction>> _allOutgoing;
    private readonly Dictionary<IrFunction, IReadOnlyList<IrFunction>> _incomingCallers;
    private readonly HashSet<IrFunction> _reachableSet;
    private readonly HashSet<IrFunction> _addressTakenFunctions;
    private readonly HashSet<IrFunction> _recursiveFunctions;
    private readonly HashSet<IrFunction> _noReturnFunctions;

    private IrCallGraph(
        IReadOnlyList<IrFunction> rootFunctions,
        IReadOnlyList<IrFunction> reachableFunctions,
        IReadOnlyList<IrFunction> unreachableFunctions,
        IReadOnlyList<IrFunction> postOrderFunctions,
        Dictionary<IrFunction, IReadOnlyList<IrFunction>> directCallees,
        Dictionary<IrFunction, IReadOnlyList<IrFunction>> addressTakenRefs,
        Dictionary<IrFunction, IReadOnlyList<IrFunction>> allOutgoing,
        Dictionary<IrFunction, IReadOnlyList<IrFunction>> incomingCallers,
        HashSet<IrFunction> addressTakenFunctions,
        HashSet<IrFunction> recursiveFunctions,
        HashSet<IrFunction> noReturnFunctions)
    {
        RootFunctions = rootFunctions;
        ReachableFunctions = reachableFunctions;
        UnreachableFunctions = unreachableFunctions;
        PostOrderFunctions = postOrderFunctions;
        _directCallees = directCallees;
        _addressTakenRefs = addressTakenRefs;
        _allOutgoing = allOutgoing;
        _incomingCallers = incomingCallers;
        _reachableSet = [.. reachableFunctions];
        _addressTakenFunctions = addressTakenFunctions;
        _recursiveFunctions = recursiveFunctions;
        _noReturnFunctions = noReturnFunctions;
    }

    public IReadOnlyList<IrFunction> RootFunctions { get; }
    public IReadOnlyList<IrFunction> ReachableFunctions { get; }
    public IReadOnlyList<IrFunction> UnreachableFunctions { get; }
    public IReadOnlyList<IrFunction> PostOrderFunctions { get; }

    public bool IsReachable(IrFunction function) => _reachableSet.Contains(function);
    public bool IsAddressTaken(IrFunction function) => _addressTakenFunctions.Contains(function);
    public bool IsRecursive(IrFunction function) => _recursiveFunctions.Contains(function);
    public bool IsNoReturn(IrFunction function) => _noReturnFunctions.Contains(function);

    public IReadOnlyList<IrFunction> DirectCalleesOf(IrFunction function)
        => _directCallees.TryGetValue(function, out var list) ? list : [];

    public IReadOnlyList<IrFunction> AddressTakenTargetsOf(IrFunction function)
        => _addressTakenRefs.TryGetValue(function, out var list) ? list : [];

    public IReadOnlyList<IrFunction> OutgoingTargetsOf(IrFunction function)
        => _allOutgoing.TryGetValue(function, out var list) ? list : [];

    public IReadOnlyList<IrFunction> CallersOf(IrFunction function)
        => _incomingCallers.TryGetValue(function, out var list) ? list : [];

    public static IrCallGraph Build(IrModule module)
    {
        ArgumentNullException.ThrowIfNull(module);

        Dictionary<IrFunction, List<IrFunction>> directMap = new(ReferenceEqualityComparer.Instance);
        Dictionary<IrFunction, List<IrFunction>> addressMap = new(ReferenceEqualityComparer.Instance);
        Dictionary<IrFunction, List<IrFunction>> outgoingMap = new(ReferenceEqualityComparer.Instance);
        Dictionary<IrFunction, List<IrFunction>> callersMap = new(ReferenceEqualityComparer.Instance);
        Dictionary<IrFunction, List<IrCallSignature?>> indirectCallsByFunction = new(ReferenceEqualityComparer.Instance);
        HashSet<IrFunction> addressTakenSet = new(ReferenceEqualityComparer.Instance);

        foreach (IrFunction fn in module.Functions)
        {
            directMap[fn] = [];
            addressMap[fn] = [];
            outgoingMap[fn] = [];
            callersMap[fn] = [];
            indirectCallsByFunction[fn] = [];
        }

        List<IrFunction> roots = module.Functions
            .Where(static f => f.IsExported || f.Kind == IrFunctionKind.StaticInitializer)
            .ToList();

        // When explicit roots exist, discover reachable functions first so dead functions
        // containing PUSHA or direct calls never pollute IsAddressTaken, CallersOf, or CALLA cycles.
        HashSet<IrFunction> visited = new(ReferenceEqualityComparer.Instance);
        if (roots.Count > 0)
        {
            Queue<IrFunction> reachQueue = new();
            foreach (IrFunction root in roots)
            {
                if (visited.Add(root))
                    reachQueue.Enqueue(root);
            }

            while (reachQueue.TryDequeue(out IrFunction? fn))
            {
                foreach (IrBasicBlock block in fn.BasicBlocks)
                {
                    foreach (IrInstruction instruction in block.Instructions)
                    {
                        if (instruction.OpCode == OpCode.CALLA ||
                            instruction.TargetFunction is not { } target ||
                            !outgoingMap.ContainsKey(target))
                        {
                            continue;
                        }

                        if (visited.Add(target))
                            reachQueue.Enqueue(target);
                    }
                }
            }
        }

        IReadOnlyList<IrFunction> graphFunctions = roots.Count > 0
            ? module.Functions.Where(visited.Contains).ToList()
            : module.Functions;

        foreach (IrFunction fn in graphFunctions)
        {
            List<IrFunction> direct = directMap[fn];
            List<IrFunction> addr = addressMap[fn];
            List<IrFunction> all = outgoingMap[fn];
            List<IrCallSignature?> indirectCalls = indirectCallsByFunction[fn];

            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction instruction in block.Instructions)
                {
                    if (instruction.OpCode == OpCode.CALLA)
                    {
                        indirectCalls.Add(instruction.CallSignature);
                        continue;
                    }

                    if (instruction.TargetFunction is not { } target || !outgoingMap.ContainsKey(target))
                        continue;

                    if (instruction.OpCode == OpCode.PUSHA)
                    {
                        addressTakenSet.Add(target);
                        if (!addr.Contains(target))
                            addr.Add(target);
                    }
                    else
                    {
                        if (!direct.Contains(target))
                            direct.Add(target);
                    }

                    if (!all.Contains(target))
                    {
                        all.Add(target);
                        callersMap[target].Add(fn);
                    }
                }
            }
        }

        List<IrFunction> reachable = roots.Count > 0
            ? module.Functions.Where(visited.Contains).ToList()
            : [];
        List<IrFunction> unreachable = roots.Count > 0
            ? module.Functions.Where(f => !visited.Contains(f)).ToList()
            : module.Functions.ToList();

        // Conservatively account for CALLA indirect call sites targeting signature-compatible
        // address-taken functions when computing recursion and caller relationships.
        Dictionary<IrFunction, List<IrFunction>> effectiveCallMap = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in module.Functions)
        {
            List<IrFunction> edges = [.. outgoingMap[fn]];
            List<IrCallSignature?> indirectCalls = indirectCallsByFunction[fn];
            if (indirectCalls.Count > 0 && addressTakenSet.Count > 0)
            {
                bool filterToReachable = roots.Count > 0 && visited.Contains(fn);
                foreach (IrFunction candidate in addressTakenSet)
                {
                    if (filterToReachable && !visited.Contains(candidate))
                        continue;

                    bool matchesAnyCalla = false;
                    foreach (IrCallSignature? sig in indirectCalls)
                    {
                        if (sig is null ||
                            (candidate.EntryStackDepth == sig.Value.ArgumentCount &&
                             candidate.ReturnsValue == sig.Value.ReturnsValue))
                        {
                            matchesAnyCalla = true;
                            break;
                        }
                    }

                    if (!matchesAnyCalla)
                        continue;

                    if (!edges.Contains(candidate))
                        edges.Add(candidate);
                    if (!callersMap[candidate].Contains(fn))
                        callersMap[candidate].Add(fn);
                }
            }
            effectiveCallMap[fn] = edges;
        }

        // Compute iterative post-order over effectiveCallMap (handles both rooted and unrooted modules).
        List<IrFunction> postOrder = [];
        HashSet<IrFunction> poVisited = new(ReferenceEqualityComparer.Instance);
        IReadOnlyList<IrFunction> poSeeds = roots.Count > 0 ? roots : module.Functions;
        Stack<(IrFunction Function, int NextEdgeIndex)> poStack = new();
        foreach (IrFunction seed in poSeeds)
        {
            if (!poVisited.Add(seed))
                continue;
            poStack.Push((seed, 0));
            while (poStack.Count > 0)
            {
                var (current, nextIdx) = poStack.Pop();
                List<IrFunction> callees = effectiveCallMap[current];
                if (nextIdx < callees.Count)
                {
                    poStack.Push((current, nextIdx + 1));
                    IrFunction next = callees[nextIdx];
                    if (poVisited.Add(next))
                        poStack.Push((next, 0));
                }
                else
                {
                    postOrder.Add(current);
                }
            }
        }

        HashSet<IrFunction> recursive = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction start in module.Functions)
        {
            if (CanReachNonEmpty(start, start, effectiveCallMap))
                recursive.Add(start);
        }

        HashSet<IrFunction> noReturn = ComputeNoReturnFunctions(module.Functions);

        return new IrCallGraph(
            roots,
            reachable,
            unreachable,
            postOrder,
            directMap.ToDictionary<KeyValuePair<IrFunction, List<IrFunction>>, IrFunction, IReadOnlyList<IrFunction>>(static kv => kv.Key, static kv => kv.Value.ToArray(), ReferenceEqualityComparer.Instance),
            addressMap.ToDictionary<KeyValuePair<IrFunction, List<IrFunction>>, IrFunction, IReadOnlyList<IrFunction>>(static kv => kv.Key, static kv => kv.Value.ToArray(), ReferenceEqualityComparer.Instance),
            outgoingMap.ToDictionary<KeyValuePair<IrFunction, List<IrFunction>>, IrFunction, IReadOnlyList<IrFunction>>(static kv => kv.Key, static kv => kv.Value.ToArray(), ReferenceEqualityComparer.Instance),
            callersMap.ToDictionary<KeyValuePair<IrFunction, List<IrFunction>>, IrFunction, IReadOnlyList<IrFunction>>(static kv => kv.Key, static kv => kv.Value.ToArray(), ReferenceEqualityComparer.Instance),
            addressTakenSet,
            recursive,
            noReturn);
    }

    private static HashSet<IrFunction> ComputeNoReturnFunctions(IReadOnlyList<IrFunction> functions)
    {
        HashSet<IrFunction> canReturn = new(ReferenceEqualityComparer.Instance);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (IrFunction fn in functions)
            {
                if (!canReturn.Contains(fn) && CanFunctionReturn(fn, canReturn))
                {
                    canReturn.Add(fn);
                    changed = true;
                }
            }
        }

        HashSet<IrFunction> noReturn = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in functions)
        {
            if (!canReturn.Contains(fn))
                noReturn.Add(fn);
        }
        return noReturn;
    }

    private static bool CanFunctionReturn(IrFunction function, HashSet<IrFunction> canReturn)
    {
        HashSet<int> visited = [function.EntryBlock.Id];
        Queue<int> queue = new();
        queue.Enqueue(function.EntryBlock.Id);

        while (queue.TryDequeue(out int blockId))
        {
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            bool terminatedByNoReturnCall = false;
            foreach (IrInstruction ins in block.Instructions)
            {
                if (ins.OpCode == OpCode.RET)
                    return true;

                if (ins.OpCode is OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG)
                {
                    terminatedByNoReturnCall = true;
                    break;
                }

                if (IrOpStackEffect.IsUnconditionalBranch(ins.OpCode) && ins.TargetFunction is { } tailTarget)
                {
                    if (canReturn.Contains(tailTarget))
                        return true;
                    terminatedByNoReturnCall = true;
                    break;
                }

                if (IrOpStackEffect.IsDirectCall(ins.OpCode) &&
                    ins.TargetFunction is { } callee &&
                    !canReturn.Contains(callee))
                {
                    terminatedByNoReturnCall = true;
                    break;
                }
            }

            if (terminatedByNoReturnCall)
                continue;

            foreach (IrControlFlowEdge edge in block.OutgoingEdges)
            {
                if (visited.Add(edge.TargetBlockId))
                    queue.Enqueue(edge.TargetBlockId);
            }
        }

        return false;
    }

    private static bool CanReachNonEmpty(
        IrFunction origin,
        IrFunction target,
        Dictionary<IrFunction, List<IrFunction>> outgoingMap)
    {
        HashSet<IrFunction> seen = new(ReferenceEqualityComparer.Instance);
        Queue<IrFunction> queue = new();
        foreach (IrFunction next in outgoingMap[origin])
        {
            if (seen.Add(next))
                queue.Enqueue(next);
        }

        while (queue.TryDequeue(out IrFunction? current))
        {
            if (ReferenceEquals(current, target))
                return true;

            foreach (IrFunction next in outgoingMap[current])
            {
                if (seen.Add(next))
                    queue.Enqueue(next);
            }
        }

        return false;
    }
}
