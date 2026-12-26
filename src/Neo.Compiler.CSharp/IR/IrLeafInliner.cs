// Copyright (C) 2015-2026 The Neo Project.
//
// IrLeafInliner.cs file belongs to the neo project and is free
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
/// Small single-block leaf-function template inliner (including single-caller <c>SYSCALL</c>
/// and <c>CALLT</c> wrappers) with code-size and recursion guards.
/// </summary>
internal static class IrLeafInliner
{
    private const int MaxSingleCallerInlineInstructions = 16;

    public static (IrModule Module, IrOptimizationReport Report) InlineLeafFunctions(IrModule module)
        => InlineLeafFunctions(module, out _);

    public static (IrModule Module, IrOptimizationReport Report) InlineLeafFunctions(
        IrModule module,
        out HashSet<IrFunction> modifiedCallers)
    {
        modifiedCallers = new HashSet<IrFunction>(ReferenceEqualityComparer.Instance);
        IrCallGraph callGraph = module.BuildCallGraph();
        bool hasExplicitRoots = module.Functions.Any(static f => f.IsExported || f.Kind == IrFunctionKind.StaticInitializer);

        // Count direct CALL/CALL_L sites and record tail-jump targets across reachable functions.
        Dictionary<IrFunction, int> directCallCounts = new(ReferenceEqualityComparer.Instance);
        HashSet<IrFunction> tailJumpTargets = new(ReferenceEqualityComparer.Instance);

        foreach (IrFunction fn in module.Functions)
        {
            if (hasExplicitRoots && !callGraph.IsReachable(fn))
                continue;

            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (ins.TargetFunction is not { } target)
                        continue;

                    if (IrOpStackEffect.IsDirectCall(ins.OpCode))
                    {
                        directCallCounts[target] = directCallCounts.GetValueOrDefault(target) + 1;
                    }
                    else if (IrOpStackEffect.IsUnconditionalBranch(ins.OpCode))
                    {
                        tailJumpTargets.Add(target);
                    }
                }
            }
        }

        // Identify inlinable single-block leaf functions and precompute their inline instruction templates.
        Dictionary<IrFunction, List<IrInstruction>> inlineTemplates = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction candidate in module.Functions)
        {
            if (candidate.Kind == IrFunctionKind.StaticInitializer ||
                callGraph.IsRecursive(candidate) ||
                candidate.BasicBlocks.Count != 1 ||
                candidate.LocalSlotCount != 0)
            {
                continue;
            }

            int callCount = directCallCounts.GetValueOrDefault(candidate);
            if (callCount == 0)
                continue;

            bool isPrivateLeaf =
                !candidate.IsExported &&
                !callGraph.IsAddressTaken(candidate) &&
                !tailJumpTargets.Contains(candidate);
            bool willEliminateCallee = isPrivateLeaf && (!hasExplicitRoots || callGraph.IsReachable(candidate));
            bool isSingleCallerPrivate = willEliminateCallee && callCount == 1;

            IrSequenceCost calleeDefCost = IrOpCodeCostModel.MeasureFunction(candidate);
            int maxMultiCallerBytes = willEliminateCallee
                ? Math.Min(12, (callCount * 2 + calleeDefCost.ByteSize) / callCount)
                : 2;

            if (TryBuildLeafInlineTemplate(
                candidate,
                calleeDefCost,
                callCount,
                isSingleCallerPrivate,
                willEliminateCallee,
                maxMultiCallerBytes,
                out List<IrInstruction>? template))
            {
                inlineTemplates[candidate] = template!;
            }
        }

        if (inlineTemplates.Count == 0)
            return (module, default);

        int callsInlined = 0;
        Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> updatedFunctions = new(module.Functions.Count);
        bool anyChanged = false;

        foreach (IrFunction fn in module.Functions)
        {
            bool fnModified = false;
            List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(fn);

            foreach (IrOptimizer.MutableBlock block in blocks)
            {
                List<IrInstruction> src = block.Instructions;
                List<IrInstruction>? dst = null;

                for (int i = 0; i < src.Count; i++)
                {
                    IrInstruction ins = src[i];
                    if (IrOpStackEffect.IsDirectCall(ins.OpCode) &&
                        ins.TargetFunction is { } callee &&
                        !ReferenceEquals(callee, fn) &&
                        inlineTemplates.TryGetValue(callee, out List<IrInstruction>? template))
                    {
                        dst ??= new List<IrInstruction>(src.Count + template.Count);
                        if (dst.Count == 0 && i > 0)
                        {
                            for (int k = 0; k < i; k++)
                                dst.Add(src[k]);
                        }

                        foreach (IrInstruction tmpl in template)
                        {
                            dst.Add(tmpl.CloneWith(offset: ins.Offset, sourceLocation: ins.SourceLocation, overrideSourceLocation: true));
                        }

                        callsInlined++;
                        fnModified = true;
                        continue;
                    }

                    dst?.Add(ins);
                }

                if (dst is not null)
                {
                    if (dst.Count == 0)
                        dst.Add(new IrInstruction(0, src[0].Offset, OpCode.NOP) { SourceLocation = src[0].SourceLocation });
                    block.Instructions = dst;
                }
            }

            if (fnModified)
            {
                IrFunction rebuilt = IrOptimizer.RebuildFunction(fn, blocks, fn.HasInitSlot, fn.LocalSlotCount, fn.Locals);
                updatedFunctions.Add(rebuilt);
                remap[fn] = rebuilt;
                modifiedCallers.Add(rebuilt);
                anyChanged = true;
            }
            else
            {
                updatedFunctions.Add(fn);
                remap[fn] = fn;
            }
        }

        if (!anyChanged)
            return (module, default);

        for (int i = 0; i < updatedFunctions.Count; i++)
        {
            if (ReferenceEquals(updatedFunctions[i], module.Functions[i]))
            {
                IrFunction cloned = IrOptimizer.CloneFunction(updatedFunctions[i]);
                updatedFunctions[i] = cloned;
                remap[module.Functions[i]] = cloned;
            }
        }

        IrOptimizer.RemapTargetFunctions(updatedFunctions, remap);

        IrModule updatedModule = new(
            module.ContractName,
            module.StaticSlotCount,
            updatedFunctions,
            module.StaticFields,
            module.MethodTokens)
        {
            StaticSlotRemap = module.StaticSlotRemap,
        };

        IrOptimizationReport report = new(
            UnreachableFunctionsRemoved: 0,
            UnreachableBlocksRemoved: 0,
            BlocksCoalesced: 0,
            BranchesSimplified: 0,
            InstructionsEliminated: 0,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0,
            CallsInlined: callsInlined);

        return (updatedModule, report);
    }

    private static bool TryBuildLeafInlineTemplate(
        IrFunction callee,
        IrSequenceCost calleeDefCost,
        int callCount,
        bool isSingleCallerPrivate,
        bool willEliminateCallee,
        int maxMultiCallerBytes,
        out List<IrInstruction>? template)
    {
        template = null;
        if (callee.EntryStackDepth != callee.ParameterSlotCount)
            return false;
        IReadOnlyList<IrInstruction> instructions = callee.BasicBlocks[0].Instructions;
        if (instructions.Count == 0 || instructions[^1].OpCode != OpCode.RET)
            return false;

        int start = 0;
        if (callee.HasInitSlot)
        {
            if (instructions[0].OpCode != OpCode.INITSLOT)
                return false;
            start = 1;
        }

        int bodyLength = instructions.Count - 1 - start;
        if (bodyLength < 0 || bodyLength > MaxSingleCallerInlineInstructions)
            return false;

        List<IrInstruction> body = new(bodyLength);
        for (int i = start; i < instructions.Count - 1; i++)
        {
            IrInstruction ins = instructions[i];
            if (ins.OpCode == OpCode.NOP)
                continue;
            if (!CanInlineInstruction(ins, isSingleCallerPrivate))
                return false;
            body.Add(ins);
        }

        List<IrInstruction> result;
        if (!callee.HasInitSlot)
        {
            // No INITSLOT: callee consumes arguments directly from the evaluation stack.
            foreach (IrInstruction ins in body)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out _, out _) &&
                    kind is IrSlotKind.Local or IrSlotKind.Argument)
                {
                    return false;
                }
            }
            result = body;
        }
        else if (callee.ParameterSlotCount == 0)
        {
            foreach (IrInstruction ins in body)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out _, out _) &&
                    kind is IrSlotKind.Local or IrSlotKind.Argument)
                {
                    return false;
                }
            }
            result = body;
        }
        else if (callee.ParameterSlotCount == 1)
        {
            List<int> argPositions = [];
            for (int i = 0; i < body.Count; i++)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(body[i].OpCode, body[i].Operand.Span, out var kind, out bool isStore, out int slot))
                {
                    if (kind == IrSlotKind.Local || (kind == IrSlotKind.Argument && (isStore || slot != 0)))
                        return false;
                    if (kind == IrSlotKind.Argument)
                        argPositions.Add(i);
                }
            }

            if (argPositions.Count == 0)
            {
                result = [new IrInstruction(0, 0, OpCode.DROP), .. body];
            }
            else if (argPositions.Count == 1 && argPositions[0] == 0)
            {
                result = body[1..];
            }
            else if (argPositions.Count == 2 && argPositions[0] == 0 && argPositions[1] == 1)
            {
                result = [new IrInstruction(0, 0, OpCode.DUP), .. body[2..]];
            }
            else if (argPositions.Count == 1 && argPositions[0] == 1 && IrPeepholeOptimizer.IsReorderablePurePush(body[0].OpCode))
            {
                result = [body[0], new IrInstruction(0, 0, OpCode.SWAP), .. body[2..]];
            }
            else
            {
                return false;
            }
        }
        else if (callee.ParameterSlotCount == 2)
        {
            // Caller leaves [arg1, arg0] on the evaluation stack (arg0 on top).
            List<(int Pos, int Slot)> argReads = [];
            for (int i = 0; i < body.Count; i++)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(body[i].OpCode, body[i].Operand.Span, out var kind, out bool isStore, out int slot))
                {
                    if (kind == IrSlotKind.Local || (kind == IrSlotKind.Argument && (isStore || slot is < 0 or > 1)))
                        return false;
                    if (kind == IrSlotKind.Argument)
                        argReads.Add((i, slot));
                }
            }

            if (argReads.Count == 2 && argReads[0] == (0, 1) && argReads[1] == (1, 0))
            {
                result = body[2..];
            }
            else if (argReads.Count == 2 && argReads[0] == (0, 0) && argReads[1] == (1, 1))
            {
                result = [new IrInstruction(0, 0, OpCode.SWAP), .. body[2..]];
            }
            else
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (!isSingleCallerPrivate)
        {
            IrSequenceCost tmplCost = IrOpCodeCostModel.MeasureSequence(result);
            if (tmplCost.ByteSize > maxMultiCallerBytes)
                return false;

            long staticGasBefore = callCount * IrOpCodeCostModel.GetOpCodePrice(OpCode.CALL) +
                (willEliminateCallee ? calleeDefCost.GasPrice : 0);
            long staticGasAfter = callCount * tmplCost.GasPrice;
            if (staticGasAfter > staticGasBefore)
                return false;

            long perCallLegacyBefore = IrOpCodeCostModel.GetOpCodePrice(OpCode.CALL) + calleeDefCost.GasPrice;
            long perCallHuyaoBefore = IrOpCodeCostModel.GetHuyaoBaseWeight(OpCode.CALL) + calleeDefCost.HuyaoWeight;
            if (tmplCost.GasPrice > perCallLegacyBefore || tmplCost.HuyaoWeight > perCallHuyaoBefore)
                return false;
        }

        if (result.Count > MaxSingleCallerInlineInstructions)
            return false;

        template = result;
        return true;
    }

    private static bool CanInlineInstruction(IrInstruction ins, bool isSingleCallerPrivate)
    {
        OpCode op = ins.OpCode;
        if (op is OpCode.SYSCALL or OpCode.CALLT)
            return isSingleCallerPrivate && ins.CallSignature is not null;

        return IsLeafInlineAllowedOp(op);
    }

    private static bool IsLeafInlineAllowedOp(OpCode op)
    {
        if (IrOpStackEffect.IsConditionalBranch(op) ||
            IrOpStackEffect.IsUnconditionalBranch(op) ||
            IrOpStackEffect.IsDirectCall(op) ||
            IrOpStackEffect.IsTry(op) ||
            IrOpStackEffect.IsEndTry(op))
        {
            return false;
        }

        return op switch
        {
            OpCode.INITSLOT or OpCode.INITSSLOT or OpCode.RET or OpCode.ENDFINALLY or
            OpCode.THROW or OpCode.ABORT or OpCode.ABORTMSG or OpCode.ASSERT or OpCode.ASSERTMSG or
            OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL or OpCode.PUSHA or
            OpCode.DEPTH or OpCode.CLEAR or
            OpCode.PACK or OpCode.PACKSTRUCT or OpCode.PACKMAP or OpCode.UNPACK or
            OpCode.PICK or OpCode.ROLL or OpCode.XDROP or OpCode.REVERSEN => false,
            _ => IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect eff) && !eff.IsDynamic,
        };
    }

}
