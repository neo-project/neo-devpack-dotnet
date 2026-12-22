// Copyright (C) 2015-2026 The Neo Project.
//
// IrStackVerifier.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Abstract evaluation-stack height, constant-count, exception-scope, and slot-bounds verifier over <see cref="IrModule"/> CFGs.
/// </summary>
public static partial class IrStackVerifier
{
    private readonly record struct ActiveTryScope(
        ImmutableHashSet<int> CatchBlockIds,
        bool CanUnwindPastCatch,
        int? FinallyId);

    private readonly struct StackState
    {
        public StackState(
            int depth,
            bool isLowerBound,
            ImmutableArray<BigInteger?> values,
            ImmutableStack<ActiveTryScope> activeTryScopes,
            ImmutableDictionary<int, int> savedDepths,
            int? topSavedDepth = null,
            bool slotsInitialized = false,
            bool isAbsoluteRestoredDepth = false,
            bool isDynamicArity = false)
        {
            Depth = depth;
            IsLowerBound = isLowerBound;
            IsDynamicArity = isLowerBound && isDynamicArity;
            Values = values;
            ActiveTryScopes = activeTryScopes;
            SavedDepths = IrDataFlow.PruneSavedDepthsAbove(savedDepths, depth);
            TopSavedDepth = topSavedDepth;
            SlotsInitialized = slotsInitialized;
            IsAbsoluteRestoredDepth = isAbsoluteRestoredDepth;
        }

        public int Depth { get; }
        public bool IsLowerBound { get; }
        public bool IsDynamicArity { get; }
        public ImmutableArray<BigInteger?> Values { get; }
        public ImmutableStack<ActiveTryScope> ActiveTryScopes { get; }
        public ImmutableDictionary<int, int> SavedDepths { get; }
        public int? TopSavedDepth { get; }
        public bool SlotsInitialized { get; }
        public bool IsAbsoluteRestoredDepth { get; }

        public static StackState Exact(
            int depth,
            ImmutableStack<ActiveTryScope>? activeTryScopes = null,
            ImmutableDictionary<int, int>? savedDepths = null,
            bool slotsInitialized = false,
            bool isAbsoluteRestoredDepth = false)
        {
            var builder = ImmutableArray.CreateBuilder<BigInteger?>(depth);
            for (int i = 0; i < depth; i++)
                builder.Add(null);
            return new StackState(
                depth,
                isLowerBound: false,
                builder.MoveToImmutable(),
                activeTryScopes ?? ImmutableStack<ActiveTryScope>.Empty,
                savedDepths ?? ImmutableDictionary<int, int>.Empty,
                slotsInitialized: slotsInitialized,
                isAbsoluteRestoredDepth: isAbsoluteRestoredDepth);
        }

        public static StackState AtLeast(
            int minDepth,
            ImmutableStack<ActiveTryScope>? activeTryScopes = null,
            ImmutableDictionary<int, int>? savedDepths = null,
            bool slotsInitialized = false,
            bool isAbsoluteRestoredDepth = false,
            bool isDynamicArity = false)
            => new(
                Math.Max(0, minDepth),
                isLowerBound: true,
                ImmutableArray<BigInteger?>.Empty,
                activeTryScopes ?? ImmutableStack<ActiveTryScope>.Empty,
                savedDepths ?? ImmutableDictionary<int, int>.Empty,
                slotsInitialized: slotsInitialized,
                isAbsoluteRestoredDepth: isAbsoluteRestoredDepth,
                isDynamicArity: isDynamicArity);

        public StackState WithTryScopes(ImmutableStack<ActiveTryScope> tryScopes)
            => new(Depth, IsLowerBound, Values, tryScopes, SavedDepths, TopSavedDepth, SlotsInitialized, IsAbsoluteRestoredDepth, IsDynamicArity);

        public StackState WithSavedDepths(ImmutableDictionary<int, int> savedDepths)
            => new(Depth, IsLowerBound, Values, ActiveTryScopes, savedDepths, TopSavedDepth, SlotsInitialized, IsAbsoluteRestoredDepth, IsDynamicArity);

        public BigInteger? PeekConstant(int distanceFromTop = 0)
        {
            if (IsLowerBound) return null;
            int idx = Values.Length - 1 - distanceFromTop;
            return idx >= 0 && idx < Values.Length ? Values[idx] : null;
        }

        public StackState PopAndPush(int popCount, int pushCount, BigInteger? pushedConstant = null, int? pushedSavedDepth = null)
        {
            if (IsLowerBound)
            {
                int postPop = Math.Max(0, Depth - popCount);
                ImmutableDictionary<int, int> prunedSaved = IrDataFlow.PruneSavedDepthsAbove(SavedDepths, postPop);
                int nextMinDepth = postPop + pushCount;
                return new StackState(
                    nextMinDepth,
                    isLowerBound: true,
                    ImmutableArray<BigInteger?>.Empty,
                    ActiveTryScopes,
                    prunedSaved,
                    slotsInitialized: SlotsInitialized,
                    isAbsoluteRestoredDepth: IsAbsoluteRestoredDepth,
                    isDynamicArity: IsDynamicArity);
            }

            int kept = Values.Length - popCount;
            ImmutableDictionary<int, int> keptSaved = IrDataFlow.PruneSavedDepthsAbove(SavedDepths, Math.Max(0, kept));
            var builder = ImmutableArray.CreateBuilder<BigInteger?>(kept + pushCount);
            for (int i = 0; i < kept; i++)
                builder.Add(Values[i]);
            for (int i = 0; i < pushCount; i++)
                builder.Add(i == pushCount - 1 ? pushedConstant : null);

            return new StackState(
                Depth - popCount + pushCount,
                isLowerBound: false,
                builder.MoveToImmutable(),
                ActiveTryScopes,
                keptSaved,
                pushCount > 0 ? pushedSavedDepth : null,
                SlotsInitialized,
                IsAbsoluteRestoredDepth);
        }

        public StackState WithPermutedValues(ImmutableArray<BigInteger?> newValues)
            => new(newValues.Length, isLowerBound: false, newValues, ActiveTryScopes, SavedDepths, slotsInitialized: SlotsInitialized, isAbsoluteRestoredDepth: IsAbsoluteRestoredDepth);
    }

    public static IReadOnlyList<IrVerificationDiagnostic> Verify(IrModule module)
        => VerifyCore(module, isStandaloneFunctionWrapper: false);

    private static IReadOnlyList<IrVerificationDiagnostic> VerifyCore(IrModule module, bool isStandaloneFunctionWrapper)
    {
        ArgumentNullException.ThrowIfNull(module);
        List<IrVerificationDiagnostic> diagnostics = [];

        // Module-level INITSSLOT uniqueness and existence check (skip existence requirement for
        // standalone single-function verification wrappers that pass an explicit staticSlotCount).
        bool isFullModule = !isStandaloneFunctionWrapper &&
            (module.Functions.Count > 1 ||
             module.Functions.Any(static f => f.IsExported || f.Kind == IrFunctionKind.StaticInitializer));
        int initSSlotCount = 0;
        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                foreach (IrInstruction ins in block.Instructions)
                {
                    if (ins.OpCode != OpCode.INITSSLOT)
                        continue;
                    initSSlotCount++;
                    if (initSSlotCount > 1)
                    {
                        AddDiagnostic(diagnostics, fn, block, ins, "Duplicate INITSSLOT instruction in module.");
                    }
                }
            }
        }

        if (isFullModule && initSSlotCount == 0)
        {
            foreach (IrFunction fn in module.Functions)
            {
                foreach (IrBasicBlock block in fn.BasicBlocks)
                {
                    foreach (IrInstruction ins in block.Instructions)
                    {
                        if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var kind, out _, out _) &&
                            kind == IrSlotKind.Static)
                        {
                            AddDiagnostic(diagnostics, fn, block, ins, "Static slot accessed without an INITSSLOT instruction in module.");
                        }
                    }
                }
            }
        }

        foreach (IrFunction function in module.Functions)
        {
            VerifyFunction(module, function, diagnostics);
        }
        return diagnostics;
    }

    public static IReadOnlyList<IrVerificationDiagnostic> Verify(IrFunction function, int staticSlotCount = 0)
    {
        ArgumentNullException.ThrowIfNull(function);
        IrModule singleModule = new("SingleFunctionModule", staticSlotCount, [function]);
        return VerifyCore(singleModule, isStandaloneFunctionWrapper: true);
    }

    private static void VerifyFunction(IrModule module, IrFunction function, List<IrVerificationDiagnostic> diagnostics)
    {
        // Step 1: Verify INITSSLOT and slot bounds across all blocks.
        int effectiveStaticSlots = module.StaticSlotCount;
        bool functionHasInitSSlot = false;
        int initSSlotEntryIndex = -1;
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            for (int i = 0; i < block.Instructions.Count; i++)
            {
                IrInstruction instruction = block.Instructions[i];
                if (instruction.OpCode == OpCode.INITSSLOT)
                {
                    if (instruction.Operand.Length != 1 || instruction.Operand.Span[0] == 0)
                    {
                        AddDiagnostic(diagnostics, function, block, instruction,
                            "Invalid INITSSLOT operand; count must be a single byte >= 1.");
                        continue;
                    }
                    if (!ReferenceEquals(block, function.EntryBlock) || block.PredecessorBlockIds.Count > 0)
                    {
                        AddDiagnostic(diagnostics, function, block, instruction,
                            "INITSSLOT cannot execute inside a loop or non-entry block.");
                    }
                    if (!functionHasInitSSlot)
                    {
                        functionHasInitSSlot = true;
                        effectiveStaticSlots = instruction.Operand.Span[0];
                        if (ReferenceEquals(block, function.EntryBlock))
                            initSSlotEntryIndex = i;
                    }
                }
            }
        }

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            for (int i = 0; i < block.Instructions.Count; i++)
            {
                IrInstruction instruction = block.Instructions[i];
                if (functionHasInitSSlot &&
                    ReferenceEquals(block, function.EntryBlock) &&
                    i < initSSlotEntryIndex &&
                    IrOpStackEffect.TryDecodeSlotAccess(instruction.OpCode, instruction.Operand.Span, out var preKind, out _, out _) &&
                    preKind == IrSlotKind.Static)
                {
                    AddDiagnostic(diagnostics, function, block, instruction,
                        "Static slot accessed before INITSSLOT.");
                }
                ValidateSlotBounds(function, block, instruction, effectiveStaticSlots, diagnostics);
            }
        }

        // Step 2: Verify finally subgraphs from relative stack depth 0 using fixed-point completion
        // analysis so arbitrarily nested try/finally blocks resolve independent of block ID ordering.
        ImmutableDictionary<int, int> entrySavedDepths = ExtractEntrySavedDepths(function);
        List<IrBasicBlock> finallyEntries = function.BasicBlocks.Where(static b => b.IsFinallyHandlerEntry).ToList();
        Dictionary<int, bool> finallyCompletesNormally = [];
        foreach (IrBasicBlock entry in finallyEntries)
            finallyCompletesNormally[entry.Id] = false;

        if (finallyEntries.Count > 0)
        {
            List<IrVerificationDiagnostic> scratchDiagnostics = [];
            for (int pass = 0; pass <= finallyEntries.Count; pass++)
            {
                bool changed = false;
                foreach (IrBasicBlock entry in finallyEntries)
                {
                    if (finallyCompletesNormally[entry.Id])
                        continue;

                    scratchDiagnostics.Clear();
                    if (VerifyFinallyRegion(function, entry, entrySavedDepths, finallyCompletesNormally, scratchDiagnostics))
                    {
                        finallyCompletesNormally[entry.Id] = true;
                        changed = true;
                    }
                }
                if (!changed)
                    break;
            }

            foreach (IrBasicBlock entry in finallyEntries)
            {
                VerifyFinallyRegion(function, entry, entrySavedDepths, finallyCompletesNormally, diagnostics);
            }
        }

        // Step 3: Forward abstract interpretation from function entry across normal, conditional, and exception edges.
        Dictionary<int, StackState> entryStates = [];
        Queue<int> worklist = new();
        HashSet<int> verifiedRestoreDropBlocks = [];
        Dictionary<int, int> matchedDropByHeader = [];

        entryStates[function.EntryBlock.Id] = StackState.Exact(function.EntryStackDepth);
        worklist.Enqueue(function.EntryBlock.Id);

        while (worklist.TryDequeue(out int blockId))
        {
            if (!function.BlocksById.TryGetValue(blockId, out IrBasicBlock? block))
                continue;

            StackState state = entryStates[blockId];

            if (TryMatchDepthRestoreLoop(function, block, state.SavedDepths, out int restoredDepth, out int resumeBlockId, out int dropBlockId))
            {
                matchedDropByHeader[blockId] = dropBlockId;
                verifiedRestoreDropBlocks.Add(dropBlockId);
                if (!state.IsDynamicArity && state.Depth < restoredDepth)
                {
                    AddDiagnostic(diagnostics, function, block, block.Instructions[0],
                        $"Stack depth {state.Depth} is below saved depth {restoredDepth} in stack-restoration loop.");
                    continue;
                }

                PropagateEdge(
                    function,
                    block,
                    block.Terminator,
                    resumeBlockId,
                    StackState.Exact(restoredDepth, state.ActiveTryScopes, state.SavedDepths, state.SlotsInitialized, state.IsAbsoluteRestoredDepth),
                    entryStates,
                    worklist,
                    diagnostics);
                continue;
            }
            else if (matchedDropByHeader.Remove(blockId, out int prevDropId))
            {
                verifiedRestoreDropBlocks.Remove(prevDropId);
                if (entryStates.ContainsKey(prevDropId))
                    worklist.Enqueue(prevDropId);
            }

            if (verifiedRestoreDropBlocks.Contains(blockId))
                continue;

            if (!ExecuteBlock(function, block, ref state, isFinallyRelativePass: false, finallyCompletesNormally, entryStates, worklist, diagnostics))
                continue;

            IrInstruction term = block.Terminator;
            if (term.OpCode == OpCode.RET)
            {
                SeedUnvisitedEnclosingCatch(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics);
                int expectedReturnDepth = function.ReturnsValue ? 1 : 0;
                if ((!state.IsDynamicArity && state.Depth != expectedReturnDepth) ||
                    (state.IsDynamicArity && state.Depth > expectedReturnDepth))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    AddDiagnostic(diagnostics, function, block, term,
                        $"Expected evaluation stack depth {expectedReturnDepth} at RET, but found {foundDesc}.");
                }
                continue;
            }

            if (IrOpStackEffect.IsUnconditionalBranch(term.OpCode) &&
                term.TargetFunction is { } tailTarget &&
                block.OutgoingEdges.Count == 0)
            {
                SeedUnvisitedEnclosingCatch(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics);
                if ((state.SlotsInitialized || function.HasInitSlot) && tailTarget.HasInitSlot)
                {
                    AddDiagnostic(diagnostics, function, block, term,
                        $"Tail jump from an INITSLOT function into '{tailTarget.Name}' which also executes INITSLOT.");
                }
                if ((!state.IsDynamicArity && state.Depth != tailTarget.EntryStackDepth) ||
                    (state.IsDynamicArity && state.Depth > tailTarget.EntryStackDepth))
                {
                    string foundDesc = state.IsLowerBound ? $"at least {state.Depth}" : state.Depth.ToString();
                    AddDiagnostic(diagnostics, function, block, term,
                        $"Expected evaluation stack depth {tailTarget.EntryStackDepth} for tail jump to '{tailTarget.Name}', but found {foundDesc}.");
                }
                continue;
            }

            DispatchBlockOutgoingEdges(function, block, term, state, finallyCompletesNormally, entryStates, worklist, diagnostics);
        }
    }

    private static ImmutableDictionary<int, int> ExtractEntrySavedDepths(IrFunction function)
    {
        // Only treat an entry DEPTH; STLOC s snapshot as immutable if slot s is written exactly once
        // across the entire function.
        Dictionary<int, int> totalLocalWrites = [];
        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            foreach (IrInstruction ins in block.Instructions)
            {
                if (IrOpStackEffect.TryDecodeSlotAccess(ins.OpCode, ins.Operand.Span, out var k, out bool isSt, out int s) &&
                    k == IrSlotKind.Local && isSt)
                {
                    totalLocalWrites[s] = totalLocalWrites.GetValueOrDefault(s) + 1;
                }
            }
        }

        ImmutableDictionary<int, int>.Builder savedDepths = ImmutableDictionary.CreateBuilder<int, int>();
        int depth = function.EntryStackDepth;
        int? topSavedDepth = null;

        foreach (IrInstruction instruction in function.EntryBlock.Instructions)
        {
            OpCode op = instruction.OpCode;
            if (op == OpCode.INITSLOT)
            {
                depth = 0;
                topSavedDepth = null;
                continue;
            }

            if (op == OpCode.DEPTH)
            {
                topSavedDepth = depth;
                depth++;
                continue;
            }

            if (IrOpStackEffect.TryDecodeSlotAccess(op, instruction.Operand.Span, out var kind, out bool isStore, out int slotIdx) &&
                kind == IrSlotKind.Local && isStore)
            {
                if (depth < 1)
                    break;
                // Only base-depth 0 is guaranteed to be <= actual runtime stack height across all finally entries.
                if (topSavedDepth is 0 && totalLocalWrites.GetValueOrDefault(slotIdx) == 1)
                    savedDepths[slotIdx] = 0;
                else
                    savedDepths.Remove(slotIdx);
                depth--;
                topSavedDepth = null;
                continue;
            }

            topSavedDepth = null;
            if (IrOpStackEffect.TryGetStaticEffect(op, out IrStackEffect effect) && !effect.IsDynamic)
            {
                if (effect.ClearsStack)
                {
                    depth = 0;
                    continue;
                }
                if (depth < effect.PopCount)
                    break;
                depth = depth - effect.PopCount + effect.PushCount;
                continue;
            }

            break;
        }

        return savedDepths.ToImmutable();
    }

    private static void ValidateSlotBounds(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        int effectiveStaticSlots,
        List<IrVerificationDiagnostic> diagnostics)
    {
        if (!IrOpStackEffect.TryDecodeSlotAccess(instruction.OpCode, instruction.Operand.Span, out var kind, out _, out int slotIndex))
            return;

        switch (kind)
        {
            case IrSlotKind.Local:
                if (!function.HasInitSlot || slotIndex < 0 || slotIndex >= function.LocalSlotCount)
                {
                    AddDiagnostic(diagnostics, function, block, instruction,
                        $"Local slot index {slotIndex} is out of bounds (hasInitSlot={function.HasInitSlot}, localSlots={function.LocalSlotCount}).");
                }
                break;

            case IrSlotKind.Argument:
                if (!function.HasInitSlot || slotIndex < 0 || slotIndex >= function.ParameterSlotCount)
                {
                    AddDiagnostic(diagnostics, function, block, instruction,
                        $"Argument slot index {slotIndex} is out of bounds (hasInitSlot={function.HasInitSlot}, parameterSlots={function.ParameterSlotCount}).");
                }
                break;

            case IrSlotKind.Static:
                if (slotIndex < 0 || slotIndex >= effectiveStaticSlots)
                {
                    AddDiagnostic(diagnostics, function, block, instruction,
                        $"Static slot index {slotIndex} is out of bounds (staticSlots={effectiveStaticSlots}).");
                }
                break;
        }
    }

    private static void ReportUnderflow(
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        int required,
        int actual,
        bool isFinallyRelativePass,
        List<IrVerificationDiagnostic> diagnostics)
    {
        string scope = isFinallyRelativePass ? "finally-relative evaluation stack" : "evaluation stack";
        AddDiagnostic(diagnostics, function, block, instruction,
            $"Stack underflow on {scope}: {instruction.OpCode} requires {required} item(s), but only {actual} available.");
    }

    private static void AddDiagnostic(
        List<IrVerificationDiagnostic> diagnostics,
        IrFunction function,
        IrBasicBlock block,
        IrInstruction instruction,
        string message)
    {
        LocationInformation? location = instruction.SourceLocation;
        if (location?.Source is null)
        {
            foreach (IrInstruction candidate in block.Instructions)
            {
                if (candidate.SourceLocation?.Source is not null)
                {
                    location = candidate.SourceLocation;
                    break;
                }
            }
        }

        diagnostics.Add(new IrVerificationDiagnostic(
            function.Name,
            block.Id,
            instruction.Offset,
            instruction.OpCode,
            message)
        {
            SourceLocation = location,
        });
    }
}
