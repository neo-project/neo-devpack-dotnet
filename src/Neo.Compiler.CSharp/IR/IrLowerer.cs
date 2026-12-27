// Copyright (C) 2015-2026 The Neo Project.
//
// IrLowerer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.ControlFlow;
using Neo.Compiler.Optimizer;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.IR;

/// <summary>
/// Lowers a (potentially transformed/optimized) <see cref="IrModule"/> back into <see cref="MethodConvert"/>
/// instruction streams on <see cref="CompilationContext"/>, reconstructing intra- and inter-procedural
/// <see cref="JumpTarget"/> links, debug local-slot mappings, optimal jump relaxation, and encoded operands.
/// </summary>
internal static class IrLowerer
{
    public static void ApplyToContext(CompilationContext context, IrModule module)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(module);

        HashSet<MethodConvert> survivingMethods = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in module.Functions)
        {
            if (fn.SourceMethod is not null)
                survivingMethods.Add(fn.SourceMethod);
        }

        // Prune unreachable MethodConvert units removed by IrOptimizer.
        context.PruneUnreachableMethods(survivingMethods);

        if (module.StaticSlotRemap is { } staticSlotRemap)
            context.ApplyStaticSlotRemap(staticSlotRemap);

        // Materialize lowered Instruction lists per IrFunction while tracking block leader instructions.
        Dictionary<IrFunction, List<Instruction>> loweredByFunction = new(ReferenceEqualityComparer.Instance);
        Dictionary<IrFunction, JumpTarget> synthesizedEntryTargets = new(ReferenceEqualityComparer.Instance);
        List<CompilationContext.SynthesizedIrMethod> synthesizedHelpers = [];
        Dictionary<(IrFunction Function, int BlockStartOffset), JumpTarget> blockTargets = [];
        List<(IrFunction Function, IrBasicBlock Block, IrInstruction IrIns, Instruction RawIns)> pendingLinks = [];

        foreach (IrFunction fn in module.Functions)
        {
            bool isSynthesized = fn.SourceMethod is null && fn.Kind == IrFunctionKind.OutlinedHelper;
            if (fn.SourceMethod is null && !isSynthesized)
                continue;

            List<Instruction> rawList = [];
            Dictionary<Instruction, List<JumpTarget>> incomingBlockTargets = new(ReferenceEqualityComparer.Instance);
            HashSet<Instruction> handlerEntryInstructions = new(ReferenceEqualityComparer.Instance);
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                JumpTarget blockLeaderTarget = new();
                blockTargets[(fn, block.StartOffset)] = blockLeaderTarget;

                for (int i = 0; i < block.Instructions.Count; i++)
                {
                    IrInstruction irIns = block.Instructions[i];
                    OpCode loweredOp = NormalizeToLongBranchForm(irIns.OpCode);
                    byte[]? operandCopy = NeedsJumpOperandRebuild(loweredOp)
                        ? null
                        : (irIns.Operand.IsEmpty ? null : irIns.Operand.ToArray());

                    Instruction raw = new()
                    {
                        OpCode = loweredOp,
                        Operand = operandCopy,
                        Location = irIns.SourceLocation,
                        IndirectCallSignature = irIns.OpCode == OpCode.CALLA ? irIns.CallSignature : null,
                    };

                    if (i == 0)
                    {
                        blockLeaderTarget.Instruction = raw;
                        if (!incomingBlockTargets.TryGetValue(raw, out List<JumpTarget>? targets))
                        {
                            targets = [];
                            incomingBlockTargets[raw] = targets;
                        }
                        targets.Add(blockLeaderTarget);
                        if (block.IsCatchHandlerEntry || block.IsFinallyHandlerEntry)
                            handlerEntryInstructions.Add(raw);
                    }

                    rawList.Add(raw);

                    if (NeedsJumpOperandRebuild(loweredOp))
                        pendingLinks.Add((fn, block, irIns, raw));
                }
            }

            if (rawList.Count == 0)
            {
                rawList.Add(new Instruction { OpCode = OpCode.RET });
            }
            else
            {
                StripPlaceholderNops(rawList, incomingBlockTargets, handlerEntryInstructions);
            }

            if (isSynthesized)
            {
                CompilationContext.SynthesizedIrMethod synth = new(
                    fn.Name,
                    fn.EntryStackDepth,
                    fn.ReturnsValue,
                    fn.ReturnType,
                    fn.ReturnValueKind,
                    rawList);
                synthesizedHelpers.Add(synth);
                synthesizedEntryTargets[fn] = synth.StartTarget;
            }
            else
            {
                fn.SourceMethod!.ApplyLoweredIr(rawList, fn.Locals, fn.LocalSlotRemap);
            }
            loweredByFunction[fn] = rawList;
        }

        context.SetSynthesizedIrMethods(synthesizedHelpers);

        // Resolve intra-function block targets and cross-function _startTarget links.
        foreach (var (fn, block, irIns, raw) in pendingLinks)
        {
            OpCode op = raw.OpCode;

            if (op == OpCode.TRY_L)
            {
                JumpTarget catchJump = new();
                JumpTarget finallyJump = new();

                foreach (IrControlFlowEdge edge in block.OutgoingEdges)
                {
                    if (edge.Kind == IrEdgeKind.TryCatch &&
                        fn.BlocksById.TryGetValue(edge.TargetBlockId, out IrBasicBlock? catchBlock) &&
                        blockTargets.TryGetValue((fn, catchBlock.StartOffset), out JumpTarget? resolvedCatch))
                    {
                        catchJump.Instruction = resolvedCatch.Instruction;
                    }
                    else if (edge.Kind == IrEdgeKind.TryFinally &&
                        fn.BlocksById.TryGetValue(edge.TargetBlockId, out IrBasicBlock? finallyBlock) &&
                        blockTargets.TryGetValue((fn, finallyBlock.StartOffset), out JumpTarget? resolvedFinally))
                    {
                        finallyJump.Instruction = resolvedFinally.Instruction;
                    }
                }

                // Fallback to explicit target offsets when constructed without edges.
                if (catchJump.Instruction is null && irIns.BranchTargetOffset is int cOff &&
                    blockTargets.TryGetValue((fn, cOff), out JumpTarget? cTarget))
                {
                    catchJump.Instruction = cTarget.Instruction;
                }
                if (finallyJump.Instruction is null && irIns.SecondaryBranchTargetOffset is int fOff &&
                    blockTargets.TryGetValue((fn, fOff), out JumpTarget? fTarget))
                {
                    finallyJump.Instruction = fTarget.Instruction;
                }

                raw.Target = catchJump;
                raw.Target2 = finallyJump;
                continue;
            }

            if (irIns.TargetFunction is { SourceMethod: { } targetMethod })
            {
                raw.Target = targetMethod.StartTarget;
                continue;
            }

            if (irIns.TargetFunction is { } synthTarget &&
                synthesizedEntryTargets.TryGetValue(synthTarget, out JumpTarget? synthStart))
            {
                raw.Target = synthStart;
                continue;
            }

            // Intra-function branch or ENDTRY_L: resolve via outgoing edge first (only for terminators,
            // never for interior CALL_L / PUSHA instructions), then BranchTargetOffset.
            JumpTarget? targetLeader = null;
            if (ReferenceEquals(irIns, block.Terminator) && op is not (OpCode.CALL_L or OpCode.PUSHA))
            {
                foreach (IrControlFlowEdge edge in block.OutgoingEdges)
                {
                    if (edge.Kind is IrEdgeKind.ConditionalTrue or IrEdgeKind.UnconditionalBranch or IrEdgeKind.EndTryResume &&
                        fn.BlocksById.TryGetValue(edge.TargetBlockId, out IrBasicBlock? targetBlock) &&
                        blockTargets.TryGetValue((fn, targetBlock.StartOffset), out JumpTarget? found))
                    {
                        targetLeader = found;
                        break;
                    }
                }
            }

            if (targetLeader is null && irIns.BranchTargetOffset is int targetOffset)
            {
                if (!blockTargets.TryGetValue((fn, targetOffset), out targetLeader))
                {
                    // Check cross-function target by entry offset if TargetFunction was not populated.
                    IrFunction? crossFn = module.Functions.FirstOrDefault(f => f.EntryOffset == targetOffset);
                    if (crossFn?.SourceMethod is not null)
                        targetLeader = crossFn.SourceMethod.StartTarget;
                    else if (crossFn is not null && synthesizedEntryTargets.TryGetValue(crossFn, out JumpTarget? crossSynth))
                        targetLeader = crossSynth;
                }
            }

            raw.Target = targetLeader ?? throw new InvalidOperationException(
                $"Unresolved jump target on {op} in IR function '{fn.Name}' at offset 0x{irIns.Offset:X4}.");
        }

        Dictionary<Instruction, MethodConvert> methodsByStartInstruction = new(ReferenceEqualityComparer.Instance);
        foreach (IrFunction fn in module.Functions)
        {
            if (fn.SourceMethod?.StartTarget.Instruction is { } startIns)
                methodsByStartInstruction[startIns] = fn.SourceMethod;
        }
        foreach (IrFunction fn in module.Functions)
        {
            fn.SourceMethod?.RebuildCallees(methodsByStartInstruction);
        }

        context.CompactMethodTokens();
        context.RebuildScriptFromMethods();
    }

    private static void StripPlaceholderNops(
        List<Instruction> rawList,
        Dictionary<Instruction, List<JumpTarget>> incomingBlockTargets,
        HashSet<Instruction> handlerEntryInstructions)
    {
        List<Instruction> retained = new(rawList.Count);
        Instruction? nextRetained = null;

        for (int i = rawList.Count - 1; i >= 0; i--)
        {
            Instruction instruction = rawList[i];
            bool keepInstruction = instruction.OpCode != OpCode.NOP
                || (nextRetained is null && (incomingBlockTargets.ContainsKey(instruction) || retained.Count == 0))
                || (handlerEntryInstructions.Contains(instruction) && nextRetained?.OpCode == OpCode.TRY_L);

            if (keepInstruction)
            {
                retained.Add(instruction);
                nextRetained = instruction;
                continue;
            }

            if (nextRetained!.Location is null && instruction.Location is not null)
                nextRetained.Location = instruction.Location;

            if (incomingBlockTargets.TryGetValue(instruction, out List<JumpTarget>? targets))
            {
                foreach (JumpTarget target in targets)
                    target.Instruction = nextRetained;
            }
        }

        if (retained.Count == rawList.Count)
            return;

        retained.Reverse();
        rawList.Clear();
        rawList.AddRange(retained);
    }

    private static OpCode NormalizeToLongBranchForm(OpCode opCode)
    {
        if (OpCodeTypes.shortInstructions.Contains(opCode))
            return OpCodeTypes.ToLongVersion(opCode);
        return opCode;
    }

    private static bool NeedsJumpOperandRebuild(OpCode longFormOpCode)
    {
        return longFormOpCode == OpCode.PUSHA ||
               longFormOpCode == OpCode.TRY_L ||
               longFormOpCode == OpCode.ENDTRY_L ||
               longFormOpCode == OpCode.CALL_L ||
               longFormOpCode == OpCode.JMP_L ||
               OpCodeTypes.conditionalJump_L.Contains(longFormOpCode);
    }
}
