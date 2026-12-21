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
using System.Linq;

namespace Neo.Compiler.IR;

/// <summary>
/// Closed-world monomorphic devirtualization pass: rewrites indirect <c>CALLA</c> instructions whose
/// target is statically proven by <see cref="IrDataFlow"/> (from <c>PUSHA</c> via stack/local/argument flow),
/// non-escaping immutable <c>_initialize</c> vtable arrays, or monomorphic C# <c>virtual</c>/<c>override</c>
/// dispatch across closed-world immutable object vtables into direct <c>CALL_L</c> calls.
/// </summary>
internal static class IrDevirtualizer
{
    private readonly record struct DevirtMatch(IrFunction Target, int PrefixInstructionsToRemove, bool EmitReceiverDrop);

    private sealed class VtableAnalysisResult
    {
        public Dictionary<int, IrFunction[]> DirectReadOnlyVtables { get; } = [];
        public List<IrFunction[]> ClosedWorldObjectVtables { get; } = [];
        public bool ClosedWorldObjectVtablesComplete { get; set; }
    }

    public static (IrModule Module, IrOptimizationReport Report) Devirtualize(
        IrModule module,
        Dictionary<IrFunction, IrSlotValue[]>? seedArgsByFunction = null)
    {
        VtableAnalysisResult vtables = ExtractReadOnlyVtables(module);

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
                    if (ins.OpCode == OpCode.CALLA && ins.CallSignature is { } sig)
                    {
                        DevirtMatch? match = ResolveDevirtualizedTarget(src, i, sig, flow, vtables);
                        if (match is { } resolved &&
                            resolved.Target.EntryStackDepth == sig.ArgumentCount &&
                            resolved.Target.ReturnsValue == sig.ReturnsValue)
                        {
                            dst ??= CopyPrefix(src, i);

                            if (resolved.PrefixInstructionsToRemove > 0)
                            {
                                dst.RemoveRange(dst.Count - resolved.PrefixInstructionsToRemove, resolved.PrefixInstructionsToRemove);
                            }
                            else if (dst.Count >= 1 && IsDroppablePointerProducer(dst[^1]))
                            {
                                dst.RemoveAt(dst.Count - 1);
                            }
                            else
                            {
                                dst.Add(new IrInstruction(0, ins.Offset, OpCode.DROP) { SourceLocation = ins.SourceLocation });
                            }

                            if (resolved.EmitReceiverDrop)
                            {
                                dst.Add(new IrInstruction(0, ins.Offset, OpCode.DROP) { SourceLocation = ins.SourceLocation });
                            }

                            IrCallSignature directSig = new(
                                resolved.Target.EntryStackDepth,
                                resolved.Target.ReturnsValue,
                                resolved.Target.ReturnValueKind != IrValueKind.Unknown ? resolved.Target.ReturnValueKind : sig.ReturnValueKind);

                            dst.Add(new IrInstruction(
                                0,
                                ins.Offset,
                                OpCode.CALL_L,
                                branchTargetOffset: resolved.Target.EntryOffset,
                                callSignature: directSig)
                            {
                                TargetFunction = resolved.Target,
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

    private static DevirtMatch? ResolveDevirtualizedTarget(
        List<IrInstruction> instructions,
        int callaIndex,
        IrCallSignature sig,
        IrFunctionDataFlow flow,
        VtableAnalysisResult vtables)
    {
        var consumed = flow.GetConsumedValues(instructions[callaIndex]);
        if (consumed.Count > 0 && consumed[^1].PointerTarget is { } flowTarget)
            return new DevirtMatch(flowTarget, PrefixInstructionsToRemove: 0, EmitReceiverDrop: false);

        // Direct vtable index pattern: `LDSFLD vtable; PUSH idx; PICKITEM; CALLA`.
        // Since vtable is a verified PACKed immutable array and 0 <= idx < entries.Length, remove all 3 instructions.
        if (callaIndex >= 3 &&
            instructions[callaIndex - 1].OpCode == OpCode.PICKITEM &&
            IrOpStackEffect.TryDecodePushInteger(instructions[callaIndex - 2].OpCode, instructions[callaIndex - 2].Operand.Span, out var idxBig) &&
            IrOpStackEffect.TryDecodeSlotAccess(instructions[callaIndex - 3].OpCode, instructions[callaIndex - 3].Operand.Span, out var kind, out bool isStore, out int sSlot) &&
            kind == IrSlotKind.Static && !isStore &&
            vtables.DirectReadOnlyVtables.TryGetValue(sSlot, out IrFunction[]? entries) &&
            idxBig >= 0 && idxBig < entries.Length)
        {
            return new DevirtMatch(entries[(int)idxBig], PrefixInstructionsToRemove: 3, EmitReceiverDrop: false);
        }

        // Closed-world monomorphic C# virtual dispatch emitted by CallHelpers:
        //   Instance:     [DUP, DUP, SIZE, DEC, PICKITEM, PUSH idx, PICKITEM, CALLA]
        //   Non-instance: [DUP, DUP, SIZE, DEC, PICKITEM, PUSH idx, PICKITEM, SWAP, DROP, CALLA]
        if (vtables.ClosedWorldObjectVtablesComplete && vtables.ClosedWorldObjectVtables.Count > 0)
        {
            bool nonInstanceVariant = callaIndex >= 9 &&
                instructions[callaIndex - 1].OpCode == OpCode.DROP &&
                instructions[callaIndex - 2].OpCode == OpCode.SWAP;
            int pickEnd = nonInstanceVariant ? callaIndex - 2 : callaIndex;
            int prefixLen = nonInstanceVariant ? 9 : 7;

            if (pickEnd >= 7 &&
                instructions[pickEnd - 1].OpCode == OpCode.PICKITEM &&
                IrOpStackEffect.TryDecodePushInteger(instructions[pickEnd - 2].OpCode, instructions[pickEnd - 2].Operand.Span, out var vIdxBig) &&
                vIdxBig >= 0 && vIdxBig < 64 &&
                instructions[pickEnd - 3].OpCode == OpCode.PICKITEM &&
                instructions[pickEnd - 4].OpCode == OpCode.DEC &&
                instructions[pickEnd - 5].OpCode == OpCode.SIZE &&
                instructions[pickEnd - 6].OpCode == OpCode.DUP &&
                instructions[pickEnd - 7].OpCode == OpCode.DUP)
            {
                // Receiver consumed by the first DUP must be proven non-null Struct so SIZE; DEC; PICKITEM cannot fault.
                var dupConsumed = flow.GetConsumedValues(instructions[pickEnd - 7]);
                if (dupConsumed is [{ Kind: IrValueKind.Struct }])
                {
                    int vIdx = (int)vIdxBig;
                    IrFunction? uniqueTarget = null;
                    bool conflict = false;

                    foreach (IrFunction[] table in vtables.ClosedWorldObjectVtables)
                    {
                        if (vIdx >= table.Length)
                            continue;
                        IrFunction candidate = table[vIdx];
                        if (candidate.EntryStackDepth != sig.ArgumentCount || candidate.ReturnsValue != sig.ReturnsValue)
                            continue;

                        if (uniqueTarget is null)
                            uniqueTarget = candidate;
                        else if (!ReferenceEquals(uniqueTarget, candidate))
                        {
                            conflict = true;
                            break;
                        }
                    }

                    if (!conflict && uniqueTarget is not null)
                    {
                        return new DevirtMatch(uniqueTarget, PrefixInstructionsToRemove: prefixLen, EmitReceiverDrop: nonInstanceVariant);
                    }
                }
            }
        }

        return null;
    }

    private static VtableAnalysisResult ExtractReadOnlyVtables(IrModule module)
    {
        VtableAnalysisResult result = new();
        bool hasExplicitRoots = module.Functions.Any(static f => f.IsExported || f.Kind == IrFunctionKind.StaticInitializer);
        if (!hasExplicitRoots)
            return result;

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

        IrCallGraph callGraph = module.BuildCallGraph();
        if (callGraph.CallersOf(initFn).Count > 0 || callGraph.IsAddressTaken(initFn))
            return result;

        var initIns = initFn.BasicBlocks[0].Instructions;
        if (initIns.Count < 1 || initIns[0].OpCode != OpCode.INITSSLOT)
            return result;

        // Ensure no other INITSSLOT exists in the module.
        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock b in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in b.Instructions)
                {
                    if (ins.OpCode == OpCode.INITSSLOT && !ReferenceEquals(ins, initIns[0]))
                        return result;
                }
            }
        }

        HashSet<int> writtenOutside = [];
        HashSet<int> directEscapingSlots = [];
        HashSet<int> structPackEscapingSlots = [];
        bool anyArrayResizeOrReorderOp = false;
        bool anySetItemOp = false;
        bool anyPushaOutsideInit = false;

        foreach (IrFunction fn in module.Functions)
        {
            bool isInit = ReferenceEquals(fn, initFn);
            foreach (IrBasicBlock b in fn.BasicBlocks)
            {
                IReadOnlyList<IrInstruction> insList = b.Instructions;
                for (int idx = 0; idx < insList.Count; idx++)
                {
                    IrInstruction ins = insList[idx];
                    if (ins.OpCode is OpCode.CLEARITEMS or OpCode.REMOVE or OpCode.POPITEM or OpCode.REVERSEITEMS or OpCode.APPEND)
                        anyArrayResizeOrReorderOp = true;
                    if (ins.OpCode == OpCode.SETITEM)
                        anySetItemOp = true;
                    if (!isInit && ins.OpCode == OpCode.PUSHA)
                        anyPushaOutsideInit = true;

                    if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) &&
                        kind == IrSlotKind.Static)
                    {
                        if (isStore)
                        {
                            if (!isInit)
                                writtenOutside.Add(slot);
                        }
                        else
                        {
                            bool safeDirectRead =
                                (idx + 1 < insList.Count && insList[idx + 1].OpCode == OpCode.SIZE) ||
                                (idx + 2 < insList.Count &&
                                 IrOpStackEffect.TryDecodePushInteger(insList[idx + 1].OpCode, insList[idx + 1].Operand.Span, out _) &&
                                 insList[idx + 2].OpCode == OpCode.PICKITEM);
                            if (!safeDirectRead)
                            {
                                directEscapingSlots.Add(slot);
                                // Object vtables are loaded by constructors strictly before `PUSH count; PACKSTRUCT`.
                                bool safeStructVtableLoad =
                                    idx + 2 < insList.Count &&
                                    IrOpStackEffect.TryDecodePushInteger(insList[idx + 1].OpCode, insList[idx + 1].Operand.Span, out _) &&
                                    insList[idx + 2].OpCode == OpCode.PACKSTRUCT;
                                if (!safeStructVtableLoad)
                                    structPackEscapingSlots.Add(slot);
                            }
                        }
                    }
                }
            }
        }

        Dictionary<int, int> writesInInit = [];
        for (int i = 0; i < initIns.Count; i++)
        {
            if (IrOpStackEffect.TryDecodeSlotAccess(initIns[i].OpCode, initIns[i].Operand.Span, out var kind, out bool isStore, out int slot) &&
                kind == IrSlotKind.Static && isStore)
            {
                writesInInit[slot] = writesInInit.GetValueOrDefault(slot) + 1;
            }
        }

        bool sawCallOrBranchInInit = false;
        HashSet<int> objectVtableSlots = [];
        bool allInitPushaAccounted = true;
        HashSet<int> accountedPushaIndices = [];

        for (int i = 2; i < initIns.Count; i++)
        {
            IrInstruction ins = initIns[i];
            if (ins.OpCode is OpCode.CALL or OpCode.CALL_L or OpCode.CALLA or OpCode.CALLT or OpCode.SYSCALL ||
                IrOpStackEffect.IsConditionalBranch(ins.OpCode) ||
                IrOpStackEffect.IsUnconditionalBranch(ins.OpCode) ||
                IrOpStackEffect.IsTry(ins.OpCode))
            {
                sawCallOrBranchInInit = true;
                continue;
            }

            if (sawCallOrBranchInInit)
                continue;

            if (!IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out bool isStore, out int slot) ||
                kind != IrSlotKind.Static || !isStore ||
                writtenOutside.Contains(slot) || writesInInit.GetValueOrDefault(slot) != 1)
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

            if (!allPointers)
                continue;

            for (int k = 0; k < count; k++)
                accountedPushaIndices.Add(i - 3 - k);

            if (!anyArrayResizeOrReorderOp && !anySetItemOp && !directEscapingSlots.Contains(slot))
                result.DirectReadOnlyVtables[slot] = table;

            if (!anyArrayResizeOrReorderOp && !anySetItemOp && !structPackEscapingSlots.Contains(slot))
            {
                objectVtableSlots.Add(slot);
                result.ClosedWorldObjectVtables.Add(table);
            }
            else
            {
                allInitPushaAccounted = false;
            }
        }

        for (int i = 0; i < initIns.Count; i++)
        {
            if (initIns[i].OpCode == OpCode.PUSHA && !accountedPushaIndices.Contains(i))
            {
                allInitPushaAccounted = false;
                break;
            }
        }

        // Only treat object vtables as a complete closed world when every PUSHA in the module
        // belongs strictly to the extracted immutable, non-escaping object vtables.
        result.ClosedWorldObjectVtablesComplete =
            !anyArrayResizeOrReorderOp &&
            !anySetItemOp &&
            !anyPushaOutsideInit &&
            allInitPushaAccounted &&
            objectVtableSlots.Count > 0;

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
