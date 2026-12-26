// Copyright (C) 2015-2026 The Neo Project.
//
// IrInterproceduralSummary.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Interprocedural argument and return kind/constant/range/pointer summary propagation
/// for non-exported, non-address-taken, non-recursive private helper functions.
/// </summary>
internal static class IrInterproceduralSummary
{
    public static (IrModule Module, Dictionary<IrFunction, IrSlotValue[]> SeedArgs) Compute(IrModule module)
    {
        IrCallGraph callGraph = module.BuildCallGraph();

        // Exclude functions reachable through tail-jumps (e.g. ABI forwarders jumping to the
        // underlying method with untrusted external arguments) from private argument seeding.
        HashSet<IrFunction> tailJumpTargets = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (IrOpStackEffect.IsUnconditionalBranch(ins.OpCode) && ins.TargetFunction is { } target)
                        tailJumpTargets.Add(target);
                }
            }
        }

        HashSet<IrFunction> argSeedEligible = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in callGraph.ReachableFunctions)
        {
            if (!fn.IsExported &&
                fn.Kind != IrFunctionKind.StaticInitializer &&
                !callGraph.IsAddressTaken(fn) &&
                !callGraph.IsRecursive(fn) &&
                !tailJumpTargets.Contains(fn) &&
                fn.ParameterSlotCount > 0 &&
                fn.EntryStackDepth == fn.ParameterSlotCount)
            {
                argSeedEligible.Add(fn);
            }
        }

        // Step A (bottom-up post-order): refine ReturnValueKind from bytecode for reachable helpers.
        // Functions start at ReturnValueKind.Unknown, so recursive self-calls yield Unknown and any
        // inferred return kind is sound by induction.
        Dictionary<IrFunction, IrValueKind> refinedReturns = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in callGraph.PostOrderFunctions)
        {
            if (!fn.ReturnsValue || fn.ReturnValueKind != IrValueKind.Unknown)
                continue;

            IrFunctionDataFlow fnFlow = fn.AnalyzeDataFlow();
            IrValueKind inferred = fnFlow.InferReturnValueKind();
            if (inferred != IrValueKind.Unknown)
                refinedReturns[fn] = inferred;
        }

        IrModule workingModule = module;
        if (refinedReturns.Count > 0)
        {
            Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
            List<IrFunction> clonedFunctions = new(module.Functions.Count);
            foreach (IrFunction fn in module.Functions)
            {
                IrValueKind updatedRetKind = refinedReturns.TryGetValue(fn, out IrValueKind r) ? r : fn.ReturnValueKind;
                IrFunction cloned = IrOptimizer.CloneFunction(fn, overrideReturnValueKind: updatedRetKind);
                clonedFunctions.Add(cloned);
                remap[fn] = cloned;
            }

            foreach (IrFunction fn in clonedFunctions)
            {
                foreach (IrBasicBlock block in fn.BasicBlocks)
                {
                    foreach (IrInstruction ins in block.Instructions)
                    {
                        if (ins.TargetFunction is { } oldTarget && remap.TryGetValue(oldTarget, out IrFunction? newTarget))
                        {
                            ins.TargetFunction = newTarget;
                            if (ins.CallSignature is { } sig && newTarget.ReturnValueKind != IrValueKind.Unknown && sig.ReturnValueKind == IrValueKind.Unknown)
                            {
                                ins.CallSignature = sig with { ReturnValueKind = newTarget.ReturnValueKind };
                            }
                        }
                    }
                }
            }

            workingModule = new IrModule(
                module.ContractName,
                module.StaticSlotCount,
                clonedFunctions,
                module.StaticFields,
                module.MethodTokens)
            {
                StaticSlotRemap = module.StaticSlotRemap,
            };

            callGraph = workingModule.BuildCallGraph();
            HashSet<IrFunction> remappedEligible = new(ReferenceEqualityComparer.Instance);
            foreach (IrFunction oldEligible in argSeedEligible)
            {
                if (remap.TryGetValue(oldEligible, out IrFunction? newEligible))
                    remappedEligible.Add(newEligible);
            }
            argSeedEligible = remappedEligible;
        }

        // Step B (top-down reverse post-order): meet call-site argument summaries into eligible private helpers.
        Dictionary<IrFunction, IrSlotValue[]> accumulatedArgs = new(ReferenceEqualityComparer.Instance);
        HashSet<IrFunction> poisoned = new(ReferenceEqualityComparer.Instance);

        for (int i = callGraph.PostOrderFunctions.Count - 1; i >= 0; i--)
        {
            IrFunction caller = callGraph.PostOrderFunctions[i];
            IReadOnlyList<IrSlotValue>? callerSeed = !poisoned.Contains(caller) && accumulatedArgs.TryGetValue(caller, out var acc)
                ? acc
                : null;
            IrFunctionDataFlow callerFlow = IrDataFlow.Analyze(caller, callerSeed);

            foreach (IrBasicBlock block in caller.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (!IrOpStackEffect.IsDirectCall(ins.OpCode) ||
                        ins.TargetFunction is not { } callee ||
                        !argSeedEligible.Contains(callee) ||
                        poisoned.Contains(callee))
                    {
                        continue;
                    }

                    if (!callerFlow.IsInstructionReachable(ins))
                        continue;

                    var consumed = callerFlow.GetConsumedValues(ins);
                    int paramCount = callee.ParameterSlotCount;
                    if (consumed.Count != paramCount)
                    {
                        poisoned.Add(callee);
                        accumulatedArgs.Remove(callee);
                        continue;
                    }

                    if (!accumulatedArgs.TryGetValue(callee, out IrSlotValue[]? summary))
                    {
                        summary = new IrSlotValue[paramCount];
                        for (int p = 0; p < paramCount; p++)
                        {
                            // NeoVM calling convention places arg0 at the top of the call's consumed slice.
                            summary[p] = IrSlotValue.FromStackValue(consumed[paramCount - 1 - p]);
                        }
                        accumulatedArgs[callee] = summary;
                    }
                    else
                    {
                        for (int p = 0; p < paramCount; p++)
                        {
                            summary[p] = summary[p].Meet(IrSlotValue.FromStackValue(consumed[paramCount - 1 - p]));
                        }
                    }
                }
            }
        }

        // Keep only non-trivial summaries (at least one parameter with known kind, range, non-null, or constant).
        Dictionary<IrFunction, IrSlotValue[]> seedArgs = new(ReferenceEqualityComparer.Instance);
        foreach (var (fn, summary) in accumulatedArgs)
        {
            if (poisoned.Contains(fn))
                continue;
            if (summary.Any(static s => s.Kind != IrValueKind.Unknown || s.KnownNonNull))
                seedArgs[fn] = summary;
        }

        // Step C (post-seeding bottom-up refinement): refine ReturnValueKind using seeded argument summaries.
        if (seedArgs.Count > 0)
        {
            Dictionary<IrFunction, IrValueKind> postRefined = new(ReferenceEqualityComparer.Instance);
            foreach (IrFunction fn in callGraph.PostOrderFunctions)
            {
                if (!fn.ReturnsValue || fn.ReturnValueKind != IrValueKind.Unknown || callGraph.IsRecursive(fn))
                    continue;
                if (!seedArgs.TryGetValue(fn, out IrSlotValue[]? seeded))
                    continue;

                IrValueKind inferred = IrDataFlow.Analyze(fn, seeded).InferReturnValueKind();
                if (inferred != IrValueKind.Unknown)
                    postRefined[fn] = inferred;
            }

            if (postRefined.Count > 0)
            {
                Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
                List<IrFunction> clonedFunctions = new(workingModule.Functions.Count);
                foreach (IrFunction fn in workingModule.Functions)
                {
                    IrValueKind updatedRet = postRefined.TryGetValue(fn, out IrValueKind r) ? r : fn.ReturnValueKind;
                    IrFunction cloned = IrOptimizer.CloneFunction(fn, overrideReturnValueKind: updatedRet);
                    clonedFunctions.Add(cloned);
                    remap[fn] = cloned;
                }

                foreach (IrFunction fn in clonedFunctions)
                {
                    foreach (IrBasicBlock block in fn.BasicBlocks)
                    {
                        foreach (IrInstruction ins in block.Instructions)
                        {
                            if (ins.TargetFunction is { } oldTarget && remap.TryGetValue(oldTarget, out IrFunction? newTarget))
                            {
                                ins.TargetFunction = newTarget;
                                if (ins.CallSignature is { } sig && newTarget.ReturnValueKind != IrValueKind.Unknown && sig.ReturnValueKind == IrValueKind.Unknown)
                                    ins.CallSignature = sig with { ReturnValueKind = newTarget.ReturnValueKind };
                            }
                        }
                    }
                }

                workingModule = new IrModule(
                    workingModule.ContractName,
                    workingModule.StaticSlotCount,
                    clonedFunctions,
                    workingModule.StaticFields,
                    workingModule.MethodTokens)
                {
                    StaticSlotRemap = workingModule.StaticSlotRemap,
                };

                Dictionary<IrFunction, IrSlotValue[]> remappedSeedArgs = new(ReferenceEqualityComparer.Instance);
                foreach (var (oldFn, args) in seedArgs)
                {
                    if (!remap.TryGetValue(oldFn, out IrFunction? newFn))
                        continue;

                    // Devirtualized calls must target functions in the cloned module.
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (args[i].PointerTarget is { } target)
                            args[i] = args[i] with { PointerTarget = remap.GetValueOrDefault(target) };
                    }
                    remappedSeedArgs[newFn] = args;
                }
                seedArgs = remappedSeedArgs;
            }
        }

        return (workingModule, seedArgs);
    }

}
