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
        HashSet<IrFunction> recursiveFunctions)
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
    }

    public IReadOnlyList<IrFunction> RootFunctions { get; }
    public IReadOnlyList<IrFunction> ReachableFunctions { get; }
    public IReadOnlyList<IrFunction> UnreachableFunctions { get; }
    public IReadOnlyList<IrFunction> PostOrderFunctions { get; }

    public bool IsReachable(IrFunction function) => _reachableSet.Contains(function);
    public bool IsAddressTaken(IrFunction function) => _addressTakenFunctions.Contains(function);
    public bool IsRecursive(IrFunction function) => _recursiveFunctions.Contains(function);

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

        foreach (IrFunction fn in module.Functions)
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

        List<IrFunction> roots = module.Functions
            .Where(static f => f.IsExported || f.Kind == IrFunctionKind.StaticInitializer)
            .ToList();

        HashSet<IrFunction> visited = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> postOrder = [];

        void VisitPostOrder(IrFunction current)
        {
            if (!visited.Add(current))
                return;

            foreach (IrFunction callee in outgoingMap[current])
            {
                VisitPostOrder(callee);
            }
            postOrder.Add(current);
        }

        foreach (IrFunction root in roots)
        {
            VisitPostOrder(root);
        }

        List<IrFunction> reachable = module.Functions.Where(visited.Contains).ToList();
        List<IrFunction> unreachable = module.Functions.Where(f => !visited.Contains(f)).ToList();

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

        HashSet<IrFunction> recursive = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction start in module.Functions)
        {
            if (CanReachNonEmpty(start, start, effectiveCallMap))
                recursive.Add(start);
        }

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
            recursive);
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
