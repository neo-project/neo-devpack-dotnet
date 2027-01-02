// Copyright (C) 2015-2026 The Neo Project.
//
// MirInliner.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using scfx::Neo.SmartContract.Framework.Attributes;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Neo.Compiler.MIR;

/// <summary>
/// Pre-SROA MIR inliner for small non-recursive static helper calls.
/// Exposes cross-call struct/tuple allocations and scalar bounds to SROA, SSA, SCCP, and range analysis.
/// </summary>
internal static class MirInliner
{
    private const int MaxCalleeInsts = 40;
    private const int MaxCalleeBlocks = 8;
    private const int MaxInlineDepth = 2;
    private const int MaxCallerInsts = 250;
    private const int MaxCallerLocals = 160;

    public static bool Run(
        MirFunction fn,
        IMethodSymbol rootSymbol,
        SemanticModel rootModel,
        List<IMethodSymbol> directCallees,
        List<IMethodSymbol> externCallees)
    {
        HashSet<IMethodSymbol> recursive = new(SymbolEqualityComparer.Default);
        if (!InlineInto(fn, rootModel.Compilation, [rootSymbol], recursive))
            return false;
        fn.RebuildCfgEdges();

        // Rebuild direct and extern callees from remaining calls so fully-inlined helpers are skipped.
        HashSet<IMethodSymbol> remainingDirect = new(SymbolEqualityComparer.Default);
        HashSet<IMethodSymbol> remainingExtern = new(SymbolEqualityComparer.Default);
        directCallees.Clear();
        externCallees.Clear();
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op == MirOp.CallDirect && ins.CalleeSymbol is not null && remainingDirect.Add(ins.CalleeSymbol))
                    directCallees.Add(ins.CalleeSymbol);
                else if (ins.Op == MirOp.CallExtern && ins.CalleeSymbol is not null && remainingExtern.Add(ins.CalleeSymbol))
                    externCallees.Add(ins.CalleeSymbol);
            }
        }
        return true;
    }

    private static bool InlineInto(
        MirFunction caller,
        Compilation compilation,
        ImmutableArray<IMethodSymbol> active,
        HashSet<IMethodSymbol> recursive)
    {
        // Spliced calls have already had their turn at the next depth. Rescanning
        // them here would reset the depth limit and repeatedly unroll recursion.
        var calls = caller.Blocks.SelectMany(static b => b.Insts)
            .Where(static ins => ins.Op == MirOp.CallDirect)
            .ToArray();
        foreach (MirInst callInst in calls)
        {
            if (callInst.CalleeSymbol is not { } calleeSym || !CanInlineCandidate(calleeSym, active))
                continue;
            int totalInsts = caller.Blocks.Sum(static b => b.Insts.Count);
            if (totalInsts >= MaxCallerInsts || caller.Locals.Count >= MaxCallerLocals)
                return true;

            if (calleeSym.DeclaringSyntaxReferences[0].GetSyntax() is not MethodDeclarationSyntax calleeSyntax)
                continue;

            if (!compilation.ContainsSyntaxTree(calleeSyntax.SyntaxTree))
                continue;
            SemanticModel calleeModel = compilation.GetSemanticModel(calleeSyntax.SyntaxTree);
            if (!MirBuilder.TryBuild(calleeSym, calleeSyntax, calleeModel, caller.IsCheckedDefault, out MirFunction? callee, out var nestedCalls, out _) ||
                callee is null || nestedCalls is null)
            {
                if (calleeSym.IsAggressiveInlineMethod())
                    return false;
                continue;
            }

            // Check even known recursive callees. A different path can put more methods on the cycle.
            var path = active.Add(calleeSym);
            foreach (IMethodSymbol target in nestedCalls)
            {
                int start = path.IndexOf(target, 0, path.Length, SymbolEqualityComparer.Default);
                if (start >= 0)
                    recursive.UnionWith(path.Skip(start));
            }
            if (recursive.Contains(calleeSym))
                continue;

            int calleeInsts = callee.Blocks.Sum(static b => b.Insts.Count);
            if (callee.Blocks.Count == 0 ||
                callee.Blocks.Count > MaxCalleeBlocks ||
                calleeInsts > MaxCalleeInsts ||
                totalInsts + calleeInsts > MaxCallerInsts ||
                caller.Locals.Count + callee.Locals.Count > MaxCallerLocals)
                continue;

            if (active.Length < MaxInlineDepth)
            {
                if (!InlineInto(callee, compilation, path, recursive))
                    return false;
                calleeInsts = callee.Blocks.Sum(static b => b.Insts.Count);
                if (recursive.Contains(calleeSym) ||
                    callee.Blocks.Count > MaxCalleeBlocks ||
                    calleeInsts > MaxCalleeInsts ||
                    totalInsts + calleeInsts > MaxCallerInsts ||
                    caller.Locals.Count + callee.Locals.Count > MaxCallerLocals)
                    continue;
            }

            // An earlier splice may have moved this call to a continuation block.
            MirBlock block = caller.Blocks.First(b => b.Insts.Contains(callInst));
            SpliceCallee(caller, block, block.Insts.IndexOf(callInst), callInst, callee);
        }
        return true;
    }

    private static bool CanInlineCandidate(IMethodSymbol symbol, ImmutableArray<IMethodSymbol> active)
    {
        if (active.Contains(symbol, SymbolEqualityComparer.Default) ||
            !symbol.IsStatic ||
            symbol.MethodKind != MethodKind.Ordinary ||
            symbol.IsExtern ||
            symbol.IsAbstract ||
            symbol.IsVirtual ||
            symbol.IsOverride ||
            symbol.IsGenericMethod ||
            symbol.DeclaringSyntaxReferences.Length != 1)
            return false;

        bool aggressive = false;
        foreach (AttributeData attr in symbol.GetAttributesWithInherited())
        {
            if (attr.AttributeClass?.IsSubclassOf(nameof(ModifierAttribute)) == true)
                return false;
            if (attr.AttributeClass?.Name == nameof(MethodImplAttribute) &&
                attr.ConstructorArguments.Length == 1 &&
                attr.ConstructorArguments[0].Value is int flags)
            {
                MethodImplOptions opts = (MethodImplOptions)flags;
                if ((opts & MethodImplOptions.NoInlining) != 0)
                    return false;
                if ((opts & MethodImplOptions.AggressiveInlining) != 0)
                    aggressive = true;
            }
        }

        if (symbol.DeclaredAccessibility == Accessibility.Public && !aggressive)
            return false;

        return true;
    }

    private static void SpliceCallee(
        MirFunction caller,
        MirBlock callBlock,
        int callIdx,
        MirInst callInst,
        MirFunction callee)
    {
        Dictionary<int, MirInst> callerDefs = [];
        Dictionary<int, int> callerUses = [];
        foreach (MirBlock b in caller.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.HasResult)
                    callerDefs[ins.Result] = ins;
                foreach (int a in ins.Args)
                    callerUses[a] = callerUses.GetValueOrDefault(a) + 1;
            }
        }

        // Split callBlock around callInst into callBlock (prefix) and contBlock (suffix).
        MirBlock contBlock = caller.NewBlock();
        List<MirInst> tail = callBlock.Insts.GetRange(callIdx + 1, callBlock.Insts.Count - callIdx - 1);
        callBlock.Insts.RemoveRange(callIdx, callBlock.Insts.Count - callIdx);
        contBlock.Insts.AddRange(tail);

        // Update Phi predecessors that referenced callBlock because its terminator moved to contBlock.
        foreach (MirBlock b in caller.Blocks)
        {
            if (ReferenceEquals(b, contBlock))
                continue;
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Op != MirOp.Phi)
                    break;
                for (int i = 0; i < ins.PhiBlocks.Count; i++)
                {
                    if (ins.PhiBlocks[i] == callBlock.Id)
                        ins.PhiBlocks[i] = contBlock.Id;
                }
            }
        }

        Dictionary<int, int> localMap = [];
        foreach (MirLocal l in callee.Locals)
            localMap[l.Id] = caller.NewLocal($"$in_{l.Name}", l.Type).Id;

        Dictionary<int, int> blockMap = [];
        foreach (MirBlock cb in callee.Blocks)
            blockMap[cb.Id] = caller.NewBlock().Id;

        Dictionary<int, MirBlock> callerBlockById = caller.Blocks.ToDictionary(static b => b.Id);

        Dictionary<int, int> valMap = [];
        HashSet<MirInst> skipInsts = new(ReferenceEqualityComparer.Instance);
        // Track callee Param results so redundant entry CopyAggregate can be dropped for fresh aggregate args.
        Dictionary<int, int> paramValToArgVal = [];
        foreach (MirBlock cb in callee.Blocks)
        {
            foreach (MirInst ci in cb.Insts)
            {
                if (ci.Op == MirOp.Param && ci.ParamIndex >= 0 && ci.ParamIndex < callInst.Args.Count)
                {
                    int argVal = callInst.Args[ci.ParamIndex];
                    valMap[ci.Result] = argVal;
                    paramValToArgVal[ci.Result] = argVal;
                    skipInsts.Add(ci);
                }
            }
        }

        // Drop entry CopyAggregate(Param i) when both caller arg and callee param have a single use.
        Dictionary<int, int> calleeUses = [];
        foreach (MirBlock cb in callee.Blocks)
        {
            foreach (MirInst ci in cb.Insts)
            {
                foreach (int a in ci.Args)
                    calleeUses[a] = calleeUses.GetValueOrDefault(a) + 1;
            }
        }

        foreach (MirInst ci in callee.Blocks[0].Insts)
        {
            if (ci.Op == MirOp.CopyAggregate &&
                ci.Args.Count == 1 &&
                paramValToArgVal.TryGetValue(ci.Args[0], out int callerArgVal) &&
                calleeUses.GetValueOrDefault(ci.Args[0]) == 1 &&
                callerUses.GetValueOrDefault(callerArgVal) == 1 &&
                callerDefs.TryGetValue(callerArgVal, out MirInst? argDef) &&
                argDef.Op is MirOp.AllocAggregate or MirOp.CopyAggregate)
            {
                valMap[ci.Result] = callerArgVal;
                skipInsts.Add(ci);
            }
        }

        int retCount = 0;
        MirInst? singleRet = null;
        foreach (MirBlock cb in callee.Blocks)
        {
            foreach (MirInst ci in cb.Insts)
            {
                if (ci.Op == MirOp.Ret)
                {
                    retCount++;
                    singleRet = ci;
                }
            }
        }

        bool useRetLocal = callInst.HasResult && retCount > 1;
        int retLocalId = useRetLocal ? caller.NewLocal("$in_ret", callInst.Type).Id : -1;

        int MapVal(int oldId)
        {
            if (valMap.TryGetValue(oldId, out int mapped))
                return mapped;
            int fresh = caller.NewValue();
            valMap[oldId] = fresh;
            return fresh;
        }

        foreach (MirBlock cb in callee.Blocks)
        {
            MirBlock dstBlock = callerBlockById[blockMap[cb.Id]];
            foreach (MirInst ci in cb.Insts)
            {
                if (skipInsts.Contains(ci))
                    continue;

                if (ci.Op == MirOp.Ret)
                {
                    if (useRetLocal && ci.Args.Count > 0)
                    {
                        dstBlock.Insts.Add(new MirInst
                        {
                            Op = MirOp.StoreLocal,
                            Type = MirType.Void,
                            LocalId = retLocalId,
                            Args = { MapVal(ci.Args[0]) },
                            Location = ci.Location ?? callInst.Location,
                        });
                    }
                    dstBlock.Insts.Add(new MirInst
                    {
                        Op = MirOp.Br,
                        Type = MirType.Void,
                        TrueBlock = contBlock.Id,
                        Location = ci.Location ?? callInst.Location,
                    });
                    continue;
                }

                MirInst cloned = new()
                {
                    Op = ci.Op,
                    Result = ci.HasResult ? MapVal(ci.Result) : -1,
                    Type = ci.Type,
                    ConstValue = ci.ConstValue,
                    LocalId = ci.LocalId >= 0 ? localMap[ci.LocalId] : -1,
                    ParamIndex = ci.ParamIndex,
                    FieldIndex = ci.FieldIndex,
                    CastWidth = ci.CastWidth,
                    IsChecked = ci.IsChecked,
                    SkipDivOverflow = ci.SkipDivOverflow,
                    SkipDivZero = ci.SkipDivZero,
                    SkipRangeCheck = ci.SkipRangeCheck,
                    CalleeSymbol = ci.CalleeSymbol,
                    TrueBlock = ci.TrueBlock >= 0 ? blockMap[ci.TrueBlock] : -1,
                    FalseBlock = ci.FalseBlock >= 0 ? blockMap[ci.FalseBlock] : -1,
                    Location = ci.Location ?? callInst.Location,
                };
                foreach (int a in ci.Args)
                    cloned.Args.Add(MapVal(a));
                foreach (int pb in ci.PhiBlocks)
                    cloned.PhiBlocks.Add(blockMap[pb]);
                dstBlock.Insts.Add(cloned);
            }
        }

        // Branch from callBlock into the spliced callee entry block.
        callBlock.Insts.Add(new MirInst
        {
            Op = MirOp.Br,
            Type = MirType.Void,
            TrueBlock = blockMap[callee.Blocks[0].Id],
            Location = callInst.Location,
        });

        if (!callInst.HasResult)
            return;

        if (useRetLocal)
        {
            contBlock.Insts.Insert(0, new MirInst
            {
                Op = MirOp.LoadLocal,
                Result = callInst.Result,
                Type = callInst.Type,
                LocalId = retLocalId,
                Location = callInst.Location,
            });
            return;
        }

        if (singleRet is not null && singleRet.Args.Count > 0)
        {
            int retValId = MapVal(singleRet.Args[0]);
            ReplaceAllUses(caller, callInst.Result, retValId);
            EliminateRedundantCallerCopy(caller, retValId);
        }
    }

    private static void ReplaceAllUses(MirFunction fn, int oldVal, int newVal)
    {
        if (oldVal == newVal)
            return;
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                for (int i = 0; i < ins.Args.Count; i++)
                {
                    if (ins.Args[i] == oldVal)
                        ins.Args[i] = newVal;
                }
            }
        }
    }

    private static void EliminateRedundantCallerCopy(MirFunction fn, int freshValId)
    {
        MirInst? def = null;
        int useCount = 0;
        MirInst? onlyUser = null;
        foreach (MirBlock b in fn.Blocks)
        {
            foreach (MirInst ins in b.Insts)
            {
                if (ins.Result == freshValId)
                    def = ins;
                foreach (int a in ins.Args)
                {
                    if (a == freshValId)
                    {
                        useCount++;
                        onlyUser = ins;
                    }
                }
            }
        }

        if (useCount != 1 ||
            def is null ||
            def.Op is not (MirOp.AllocAggregate or MirOp.CopyAggregate) ||
            onlyUser is null ||
            onlyUser.Op != MirOp.CopyAggregate)
            return;

        int copyResult = onlyUser.Result;
        foreach (MirBlock b in fn.Blocks)
            b.Insts.Remove(onlyUser);
        ReplaceAllUses(fn, copyResult, freshValId);
    }
}
