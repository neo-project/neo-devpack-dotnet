// Copyright (C) 2015-2026 The Neo Project.
//
// IrDevirtualizer.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.IR;

/// <summary>
/// Closed-world monomorphic devirtualization pass: rewrites indirect <c>CALLA</c> instructions whose
/// function pointer target is statically proven by <see cref="IrDataFlow"/> (from <c>PUSHA</c> via
/// stack/local/argument flow or read-only <c>_initialize</c> vtable slots) into direct <c>CALL_L</c>
/// calls, unlocking inlining, interprocedural summaries, and <c>NoReturn</c> analysis.
/// </summary>
internal static class IrDevirtualizer
{
    public static (IrModule Module, IrOptimizationReport Report) Devirtualize(
        IrModule module,
        Dictionary<IrFunction, IrSlotValue[]>? seedArgsByFunction = null)
    {
        // Also extract any immutable single-write vtable arrays initialized in _initialize:
        // pattern `[PUSHA fn_n-1, ..., PUSHA fn_0, PUSH n, PACK, STSFLD v]`.
        Dictionary<int, IrFunction[]> readOnlyVtables = ExtractReadOnlyVtables(module);

        int devirtualized = 0;
        Dictionary<IrFunction, IrFunction> remap = new(ReferenceEqualityComparer.Instance);
        List<IrFunction> updatedFunctions = new(module.Functions.Count);
        bool anyChanged = false;

        foreach (IrFunction fn in module.Functions)
        {
            bool hasCalla = false;
            foreach (IrBasicBlock b in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in b.Instructions)
                {
                    if (ins.OpCode == OpCode.CALLA)
                    {
                        hasCalla = true;
                        break;
                    }
                }
                if (hasCalla)
                    break;
            }

            if (!hasCalla)
            {
                updatedFunctions.Add(fn);
                remap[fn] = fn;
                continue;
            }

            IReadOnlyList<IrSlotValue>? seedArgs = seedArgsByFunction is not null && seedArgsByFunction.TryGetValue(fn, out var seeded)
                ? seeded
                : null;
            IrFunctionDataFlow flow = IrDataFlow.Analyze(fn, seedArgs);
            List<IrOptimizer.MutableBlock> blocks = IrOptimizer.ToMutableBlocks(fn);
            bool fnChanged = false;

            foreach (IrOptimizer.MutableBlock block in blocks)
            {
                List<IrInstruction> src = block.Instructions;
                List<IrInstruction>? dst = null;

                for (int i = 0; i < src.Count; i++)
                {
                    IrInstruction ins = src[i];
                    if (ins.OpCode == OpCode.CALLA)
                    {
                        IrFunction? target = ResolveDevirtualizedTarget(src, i, flow, readOnlyVtables);
                        if (target is not null &&
                            ins.CallSignature is { } sig &&
                            target.EntryStackDepth == sig.ArgumentCount &&
                            target.ReturnsValue == sig.ReturnsValue)
                        {
                            dst ??= CopyPrefix(src, i);
                            // If the pointer was directly pushed by a pure producer (PUSHA / LDLOC / LDARG),
                            // drop that pure producer directly; otherwise emit DROP to keep stack balance exact.
                            if (dst.Count >= 1 && IsDroppablePointerProducer(dst[^1]))
                            {
                                dst.RemoveAt(dst.Count - 1);
                            }
                            else
                            {
                                dst.Add(new IrInstruction(0, ins.Offset, OpCode.DROP) { SourceLocation = ins.SourceLocation });
                            }

                            IrCallSignature directSig = new(
                                target.EntryStackDepth,
                                target.ReturnsValue,
                                target.ReturnValueKind != IrValueKind.Unknown ? target.ReturnValueKind : sig.ReturnValueKind);

                            dst.Add(new IrInstruction(
                                0,
                                ins.Offset,
                                OpCode.CALL_L,
                                branchTargetOffset: target.EntryOffset,
                                callSignature: directSig)
                            {
                                TargetFunction = target,
                                SourceLocation = ins.SourceLocation,
                            });

                            devirtualized++;
                            fnChanged = true;
                            continue;
                        }
                    }

                    dst?.Add(ins);
                }

                if (dst is not null)
                    block.Instructions = dst;
            }

            if (fnChanged)
            {
                IrFunction rebuilt = IrOptimizer.RebuildFunction(fn, blocks, fn.HasInitSlot, fn.LocalSlotCount, fn.Locals);
                updatedFunctions.Add(rebuilt);
                remap[fn] = rebuilt;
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

        IrModule updated = new(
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
            InstructionsEliminated: devirtualized,
            RedundantConversionsRemoved: 0,
            DeadLocalStoresRemoved: 0,
            LocalSlotsCompacted: 0,
            InitSlotsEliminated: 0);

        return (updated, report);
    }

    private static IrFunction? ResolveDevirtualizedTarget(
        List<IrInstruction> instructions,
        int callaIndex,
        IrFunctionDataFlow flow,
        Dictionary<int, IrFunction[]> readOnlyVtables)
    {
        var consumed = flow.GetConsumedValues(instructions[callaIndex]);
        if (consumed.Count > 0 && consumed[^1].PointerTarget is { } flowTarget)
            return flowTarget;

        // Direct vtable index pattern: `LDSFLD vtable; PUSH idx; PICKITEM; CALLA`
        if (callaIndex >= 3 &&
            instructions[callaIndex - 1].OpCode == OpCode.PICKITEM &&
            IrOpStackEffect.TryDecodePushInteger(instructions[callaIndex - 2].OpCode, instructions[callaIndex - 2].Operand.Span, out var idxBig) &&
            IrOpStackEffect.TryDecodeSlotAccess(instructions[callaIndex - 3].OpCode, instructions[callaIndex - 3].Operand.Span, out var kind, out bool isStore, out int sSlot) &&
            kind == IrSlotKind.Static && !isStore &&
            readOnlyVtables.TryGetValue(sSlot, out IrFunction[]? entries) &&
            idxBig >= 0 && idxBig < entries.Length)
        {
            return entries[(int)idxBig];
        }

        return null;
    }

    private static Dictionary<int, IrFunction[]> ExtractReadOnlyVtables(IrModule module)
    {
        Dictionary<int, IrFunction[]> result = [];
        IrFunction? initFn = null;
        foreach (IrFunction fn in module.Functions)
        {
            if (fn.Kind == IrFunctionKind.StaticInitializer)
            {
                if (initFn is not null)
                    return result;
                initFn = fn;
            }
        }

        if (initFn is null || initFn.BasicBlocks.Count != 1)
            return result;

        // Identify static slots written outside _initialize, mutated in place, or escaping to non-PICKITEM uses.
        HashSet<int> writtenOutside = [];
        HashSet<int> escapingSlots = [];
        bool anyMutatingArrayOp = false;
        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock b in fn.BasicBlocks)
            {
                IReadOnlyList<IrInstruction> insList = b.Instructions;
                for (int idx = 0; idx < insList.Count; idx++)
                {
                    IrInstruction ins = insList[idx];
                    if (ins.OpCode is OpCode.SETITEM or OpCode.CLEARITEMS or OpCode.REMOVE or OpCode.POPITEM or OpCode.REVERSEITEMS or OpCode.APPEND)
                        anyMutatingArrayOp = true;
                    if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                        kind == IrSlotKind.Static)
                    {
                        if (isStore)
                        {
                            if (!ReferenceEquals(fn, initFn))
                                writtenOutside.Add(slot);
                        }
                        else
                        {
                            // Ensure the static array reference never escapes into a call, local, return, or mutation.
                            bool safeRead =
                                (idx + 1 < insList.Count && insList[idx + 1].OpCode == OpCode.SIZE) ||
                                (idx + 2 < insList.Count &&
                                 IrOpStackEffect.TryDecodePushInteger(insList[idx + 1].OpCode, insList[idx + 1].Operand.Span, out _) &&
                                 insList[idx + 2].OpCode == OpCode.PICKITEM);
                            if (!safeRead)
                                escapingSlots.Add(slot);
                        }
                    }
                }
            }
        }

        if (anyMutatingArrayOp)
            return result;

        var initIns = initFn.BasicBlocks[0].Instructions;
        Dictionary<int, int> writesInInit = [];
        for (int i = 0; i < initIns.Count; i++)
        {
            if (IrOpStackEffect.TryDecodeSlotAccess(initIns[i].OpCode, initIns[i].Operand.Span, out var kind, out bool isStore, out int slot) &&
                kind == IrSlotKind.Static && isStore)
            {
                writesInInit[slot] = writesInInit.GetValueOrDefault(slot) + 1;
            }
        }

        for (int i = 2; i < initIns.Count; i++)
        {
            if (!IrOpStackEffect.TryDecodeSlotAccess(initIns[i].OpCode, initIns[i].Operand.Span, out var kind, out bool isStore, out int slot) ||
                kind != IrSlotKind.Static || !isStore ||
                writtenOutside.Contains(slot) || escapingSlots.Contains(slot) || writesInInit.GetValueOrDefault(slot) != 1)
            {
                continue;
            }

            if (initIns[i - 1].OpCode != OpCode.PACK ||
                !IrOpStackEffect.TryDecodePushInteger(initIns[i - 2].OpCode, initIns[i - 2].Operand.Span, out var countBig) ||
                countBig <= 0 || countBig > 64)
            {
                continue;
            }

            int count = (int)countBig;
            if (i - 2 - count < 0)
                continue;

            // NeoVM PACK pops elements top-down into index 0..count-1, so initIns[i - 3] is index 0.
            IrFunction[] table = new IrFunction[count];
            bool allPointers = true;
            for (int k = 0; k < count; k++)
            {
                IrInstruction pIns = initIns[i - 3 - k];
                if (pIns.OpCode != OpCode.PUSHA || pIns.TargetFunction is null)
                {
                    allPointers = false;
                    break;
                }
                table[k] = pIns.TargetFunction;
            }

            if (allPointers)
                result[slot] = table;
        }

        return result;
    }

    private static bool IsDroppablePointerProducer(IrInstruction ins)
    {
        if (ins.OpCode == OpCode.PUSHA)
            return true;
        return IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out _) &&
            !isStore && kind is IrSlotKind.Local or IrSlotKind.Argument;
    }

    private static List<IrInstruction> CopyPrefix(List<IrInstruction> src, int count)
    {
        List<IrInstruction> list = new(src.Count);
        for (int k = 0; k < count; k++)
            list.Add(src[k]);
        return list;
    }
}
