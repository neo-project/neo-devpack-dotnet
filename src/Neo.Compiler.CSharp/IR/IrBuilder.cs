// Copyright (C) 2015-2026 The Neo Project.
//
// IrBuilder.cs file belongs to the neo project and is free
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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.IR;

/// <summary>
/// Lowers a compiled <see cref="CompilationContext"/> into a structured <see cref="IrModule"/>
/// preserving typed method boundaries, slot descriptors, exception handlers, call signatures, and sequence points.
/// </summary>
internal static class IrBuilder
{
    public static IrModule Build(CompilationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Success)
            throw new InvalidOperationException("Cannot construct an IrModule from a failed compilation context.");

        List<(MethodConvert Method, IrFunctionKind Kind)> units = [];
        foreach (MethodConvert method in context.ConvertedMethods)
        {
            if (method.Instructions.Count == 0) continue;
            IrFunctionKind kind = method.Symbol.MethodKind == MethodKind.StaticConstructor ||
                (method.Symbol.MethodKind == MethodKind.Ordinary && method.Symbol.Name == "_initialize")
                ? IrFunctionKind.StaticInitializer
                : IrFunctionKind.Ordinary;
            units.Add((method, kind));
        }
        foreach (MethodConvert lambda in context.ContextualLambdas)
        {
            if (lambda.Instructions.Count > 0)
                units.Add((lambda, IrFunctionKind.ContextualLambda));
        }
        foreach (MethodConvert alias in context.ByRefAliasMethods)
        {
            if (alias.Instructions.Count > 0)
                units.Add((alias, IrFunctionKind.ByRefAlias));
        }
        foreach (MethodConvert forward in context.ForwardMethods)
        {
            if (forward.Instructions.Count > 0)
                units.Add((forward, IrFunctionKind.AbiForwarder));
        }

        Dictionary<string, int> nameCounts = new(StringComparer.Ordinal);
        List<IrFunction> functions = new(units.Count);
        foreach (var (method, kind) in units)
        {
            string baseName = BuildFunctionBaseName(method, kind);
            if (nameCounts.TryGetValue(baseName, out int seen))
            {
                nameCounts[baseName] = seen + 1;
                baseName = $"{baseName}#{seen}";
            }
            else
            {
                nameCounts[baseName] = 1;
            }

            AbiMethod? exported = ResolveExportedMethod(context, method, kind);
            functions.Add(BuildFunction(context, method, kind, baseName, exported));
        }

        foreach (CompilationContext.SynthesizedIrMethod synth in context.SynthesizedIrMethods)
        {
            if (synth.Instructions.Count > 0)
            {
                nameCounts[synth.Name] = nameCounts.GetValueOrDefault(synth.Name) + 1;
                functions.Add(BuildSynthesizedFunction(context, synth));
            }
        }

        IrSlotDescriptor[] staticFields = context.StaticFieldSlots
            .OrderBy(static kv => kv.Value)
            .Select(static kv => new IrSlotDescriptor(
                $"{kv.Key.ContainingType.Name}.{kv.Key.Name}",
                kv.Value,
                kv.Key.Type.GetContractParameterType()))
            .ToArray();

        IrModule module = new(
            context.ContractName ?? context.TargetContract.Name,
            context.StaticFieldCount,
            functions,
            staticFields,
            context.MethodTokens);

        // Link intra-contract CALL / CALL_L / PUSHA / ABI-forwarder tail-jump edges and typed return signatures.
        foreach (IrFunction function in module.Functions)
        {
            foreach (IrBasicBlock block in function.BasicBlocks)
            {
                foreach (IrInstruction instruction in block.Instructions)
                {
                    if (instruction.BranchTargetOffset is not int targetOffset)
                        continue;

                    if (IrOpStackEffect.IsDirectCall(instruction.OpCode) &&
                        module.FunctionsByEntryOffset.TryGetValue(targetOffset, out IrFunction? callee))
                    {
                        instruction.TargetFunction = callee;
                        instruction.CallSignature = new IrCallSignature(
                            callee.EntryStackDepth,
                            callee.ReturnsValue,
                            callee.ReturnValueKind);
                    }
                    else if (instruction.OpCode == OpCode.PUSHA &&
                        module.FunctionsByEntryOffset.TryGetValue(targetOffset, out IrFunction? pointerTarget))
                    {
                        instruction.TargetFunction = pointerTarget;
                    }
                    else if (IrOpStackEffect.IsUnconditionalBranch(instruction.OpCode) &&
                        !function.BlocksByStartOffset.ContainsKey(targetOffset) &&
                        module.FunctionsByEntryOffset.TryGetValue(targetOffset, out IrFunction? tailTarget))
                    {
                        instruction.TargetFunction = tailTarget;
                        instruction.CallSignature = new IrCallSignature(
                            tailTarget.EntryStackDepth,
                            tailTarget.ReturnsValue,
                            tailTarget.ReturnValueKind);
                    }
                }
            }
        }

        return module;
    }

    private static AbiMethod? ResolveExportedMethod(CompilationContext context, MethodConvert method, IrFunctionKind kind)
    {
        if (kind is IrFunctionKind.ContextualLambda or IrFunctionKind.ByRefAlias)
            return null;

        bool hasForwarder = context.ForwardMethods.Any(f => SymbolEqualityComparer.Default.Equals(f.Symbol, method.Symbol));
        if (hasForwarder && kind != IrFunctionKind.AbiForwarder)
            return null;

        return context.ExportedMethods.FirstOrDefault(e => SymbolEqualityComparer.Default.Equals(e.Symbol, method.Symbol));
    }

    private static string BuildFunctionBaseName(MethodConvert method, IrFunctionKind kind)
    {
        string typeName = method.Symbol.ContainingType?.Name ?? "<global>";
        string paramList = string.Join(",", method.Symbol.Parameters.Select(
            static p => p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        string core = $"{typeName}.{method.Symbol.Name}({paramList})";
        return kind switch
        {
            IrFunctionKind.AbiForwarder => $"{core}#forward",
            IrFunctionKind.ContextualLambda => $"{core}#lambda",
            IrFunctionKind.ByRefAlias => $"{core}#byref",
            _ => core,
        };
    }

    private static bool IsAllocatingExternCtor(IMethodSymbol symbol)
        => symbol.MethodKind == MethodKind.Constructor
            && (symbol.IsExtern || symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty);

    private static IrFunction BuildFunction(
        CompilationContext context,
        MethodConvert method,
        IrFunctionKind kind,
        string functionName,
        AbiMethod? exported)
    {
        IReadOnlyList<Instruction> rawInstructions = method.Instructions;
        int entryOffset = rawInstructions[0].Offset;
        bool isAllocatingExternCtor = IsAllocatingExternCtor(method.Symbol);

        bool hasInitSlot = false;
        int localSlotCount = 0;
        int parameterSlotCount = kind == IrFunctionKind.AbiForwarder || isAllocatingExternCtor
            ? method.Symbol.Parameters.Length
            : method.Symbol.Parameters.Length + (context.NeedInstanceConstructor(method.Symbol) ? 1 : 0);

        foreach (Instruction raw in rawInstructions)
        {
            if (raw.OpCode == OpCode.INITSLOT && raw.Operand is { Length: >= 2 })
            {
                hasInitSlot = true;
                localSlotCount = raw.Operand[0];
                parameterSlotCount = raw.Operand[1];
                break;
            }
        }

        int entryStackDepth = parameterSlotCount;
        bool returnsValue = isAllocatingExternCtor || !method.Symbol.ReturnsVoid;
        ContractParameterType returnType = isAllocatingExternCtor
            ? method.Symbol.ContainingType.GetContractParameterType()
            : method.Symbol.ReturnsVoid
                ? ContractParameterType.Void
                : method.Symbol.ReturnType.GetContractParameterType();
        // Derive return value kinds strictly from bytecode (IrInterproceduralSummary), not from
        // declared Roslyn return types, because raw VM inputs (such as Null) can propagate through
        // internal helpers unchanged.
        IrValueKind returnValueKind = IrValueKind.Unknown;

        List<IrInstruction> irInstructions = new(rawInstructions.Count);
        HashSet<int> functionOffsets = new(rawInstructions.Count);
        foreach (Instruction raw in rawInstructions)
            functionOffsets.Add(raw.Offset);

        HashSet<int> leaderOffsets = [entryOffset];
        for (int i = 0; i < rawInstructions.Count; i++)
        {
            Instruction raw = rawInstructions[i];
            (int? primaryTarget, int? secondaryTarget) = ResolveTargets(raw);
            (IrCallSignature? callSig, string? interopName) = ResolveCallInfo(context, raw);

            irInstructions.Add(new IrInstruction(
                i,
                raw.Offset,
                raw.OpCode,
                raw.Operand ?? ReadOnlyMemory<byte>.Empty,
                primaryTarget,
                secondaryTarget,
                callSig,
                interopName)
            {
                SourceLocation = raw.Location,
            });

            bool isIntraFunctionBranch = raw.OpCode != OpCode.PUSHA && !IrOpStackEffect.IsDirectCall(raw.OpCode);
            if (isIntraFunctionBranch)
            {
                if (primaryTarget is int t1 && functionOffsets.Contains(t1))
                    leaderOffsets.Add(t1);
                if (secondaryTarget is int t2 && functionOffsets.Contains(t2))
                    leaderOffsets.Add(t2);
            }

            if (IrOpStackEffect.SplitsBasicBlockAfter(raw.OpCode) && i + 1 < rawInstructions.Count)
            {
                leaderOffsets.Add(rawInstructions[i + 1].Offset);
            }
        }

        List<IrBasicBlock> blocks = [];
        List<IrInstruction> currentSlice = [];
        for (int i = 0; i < irInstructions.Count; i++)
        {
            IrInstruction current = irInstructions[i];
            if (i > 0 && leaderOffsets.Contains(current.Offset) && currentSlice.Count > 0)
            {
                blocks.Add(CreateBlock(blocks.Count, currentSlice));
                currentSlice = [];
            }
            currentSlice.Add(current);
        }
        if (currentSlice.Count > 0)
            blocks.Add(CreateBlock(blocks.Count, currentSlice));

        WireBlockEdges(blocks);

        List<IrSlotDescriptor> parameters = BuildParameterDescriptors(context, method, kind);
        List<IrSlotDescriptor> locals = method.Variables
            .Select(static v => new IrSlotDescriptor(v.Symbol.Name, v.SlotIndex, v.Symbol.Type.GetContractParameterType()))
            .ToList();

        return new IrFunction(
            functionName,
            kind,
            entryOffset,
            hasInitSlot,
            localSlotCount,
            parameterSlotCount,
            entryStackDepth,
            returnsValue,
            returnType,
            blocks,
            parameters,
            locals,
            exported?.Name,
            exported is not null,
            exported?.Safe ?? false)
        {
            SourceMethod = method,
            ReturnValueKind = returnValueKind,
        };
    }

    private static IrFunction BuildSynthesizedFunction(CompilationContext context, CompilationContext.SynthesizedIrMethod synth)
    {
        IReadOnlyList<Instruction> rawInstructions = synth.Instructions;
        int entryOffset = rawInstructions[0].Offset;

        List<IrInstruction> irInstructions = new(rawInstructions.Count);
        HashSet<int> functionOffsets = new(rawInstructions.Count);
        foreach (Instruction raw in rawInstructions)
            functionOffsets.Add(raw.Offset);

        HashSet<int> leaderOffsets = [entryOffset];
        for (int i = 0; i < rawInstructions.Count; i++)
        {
            Instruction raw = rawInstructions[i];
            (int? primaryTarget, int? secondaryTarget) = ResolveTargets(raw);
            (IrCallSignature? callSig, string? interopName) = ResolveCallInfo(context, raw);

            irInstructions.Add(new IrInstruction(
                i,
                raw.Offset,
                raw.OpCode,
                raw.Operand ?? ReadOnlyMemory<byte>.Empty,
                primaryTarget,
                secondaryTarget,
                callSig,
                interopName)
            {
                SourceLocation = raw.Location,
            });

            bool isIntraFunctionBranch = raw.OpCode != OpCode.PUSHA && !IrOpStackEffect.IsDirectCall(raw.OpCode);
            if (isIntraFunctionBranch)
            {
                if (primaryTarget is int t1 && functionOffsets.Contains(t1))
                    leaderOffsets.Add(t1);
                if (secondaryTarget is int t2 && functionOffsets.Contains(t2))
                    leaderOffsets.Add(t2);
            }

            if (IrOpStackEffect.SplitsBasicBlockAfter(raw.OpCode) && i + 1 < rawInstructions.Count)
                leaderOffsets.Add(rawInstructions[i + 1].Offset);
        }

        List<IrBasicBlock> blocks = [];
        List<IrInstruction> currentSlice = [];
        for (int i = 0; i < irInstructions.Count; i++)
        {
            IrInstruction current = irInstructions[i];
            if (i > 0 && leaderOffsets.Contains(current.Offset) && currentSlice.Count > 0)
            {
                blocks.Add(CreateBlock(blocks.Count, currentSlice));
                currentSlice = [];
            }
            currentSlice.Add(current);
        }
        if (currentSlice.Count > 0)
            blocks.Add(CreateBlock(blocks.Count, currentSlice));

        WireBlockEdges(blocks);

        return new IrFunction(
            synth.Name,
            IrFunctionKind.OutlinedHelper,
            entryOffset,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: synth.EntryStackDepth,
            entryStackDepth: synth.EntryStackDepth,
            returnsValue: synth.ReturnsValue,
            returnType: synth.ReturnType,
            blocks)
        {
            ReturnValueKind = synth.ReturnValueKind,
        };
    }

    internal static void WireBlockEdges(IReadOnlyList<IrBasicBlock> blocks)
    {
        Dictionary<int, IrBasicBlock> blockByOffset = blocks.ToDictionary(static b => b.StartOffset);
        for (int b = 0; b < blocks.Count; b++)
        {
            IrBasicBlock block = blocks[b];
            IrInstruction term = block.Terminator;
            OpCode op = term.OpCode;

            if (IrOpStackEffect.IsConditionalBranch(op))
            {
                if (term.BranchTargetOffset is int takenOffset && blockByOffset.TryGetValue(takenOffset, out IrBasicBlock? takenBlock))
                    block.AddEdge(new IrControlFlowEdge(takenBlock.Id, IrEdgeKind.ConditionalTrue));
                if (b + 1 < blocks.Count)
                    block.AddEdge(new IrControlFlowEdge(blocks[b + 1].Id, IrEdgeKind.ConditionalFalse));
            }
            else if (IrOpStackEffect.IsUnconditionalBranch(op) && term.TargetFunction is null)
            {
                if (term.BranchTargetOffset is int jumpOffset && blockByOffset.TryGetValue(jumpOffset, out IrBasicBlock? jumpBlock))
                    block.AddEdge(new IrControlFlowEdge(jumpBlock.Id, IrEdgeKind.UnconditionalBranch));
            }
            else if (IrOpStackEffect.IsTry(op))
            {
                if (b + 1 < blocks.Count)
                    block.AddEdge(new IrControlFlowEdge(blocks[b + 1].Id, IrEdgeKind.FallThrough));
                if (term.BranchTargetOffset is int catchOffset && blockByOffset.TryGetValue(catchOffset, out IrBasicBlock? catchBlock))
                    block.AddEdge(new IrControlFlowEdge(catchBlock.Id, IrEdgeKind.TryCatch));
                if (term.SecondaryBranchTargetOffset is int finallyOffset && blockByOffset.TryGetValue(finallyOffset, out IrBasicBlock? finallyBlock))
                    block.AddEdge(new IrControlFlowEdge(finallyBlock.Id, IrEdgeKind.TryFinally));
            }
            else if (IrOpStackEffect.IsEndTry(op))
            {
                if (term.BranchTargetOffset is int resumeOffset && blockByOffset.TryGetValue(resumeOffset, out IrBasicBlock? resumeBlock))
                    block.AddEdge(new IrControlFlowEdge(resumeBlock.Id, IrEdgeKind.EndTryResume));
            }
            else if (!IrOpStackEffect.TerminatesFallThrough(op) && b + 1 < blocks.Count)
            {
                block.AddEdge(new IrControlFlowEdge(blocks[b + 1].Id, IrEdgeKind.FallThrough));
            }
        }
    }

    private static IrBasicBlock CreateBlock(int id, List<IrInstruction> slice)
    {
        IrInstruction[] copy = slice.ToArray();
        return new IrBasicBlock(id, copy[0].Offset, copy[^1].Offset, copy, isEntryBlock: id == 0);
    }

    private static List<IrSlotDescriptor> BuildParameterDescriptors(CompilationContext context, MethodConvert method, IrFunctionKind kind)
    {
        List<IrSlotDescriptor> list = [];
        byte nextIndex = 0;
        if (kind != IrFunctionKind.AbiForwarder && !IsAllocatingExternCtor(method.Symbol) && context.NeedInstanceConstructor(method.Symbol))
        {
            list.Add(new IrSlotDescriptor("this", nextIndex++, ContractParameterType.Any));
        }
        foreach (IParameterSymbol param in method.Symbol.Parameters)
        {
            list.Add(new IrSlotDescriptor(param.Name, nextIndex++, param.Type.GetContractParameterType()));
        }
        return list;
    }

    private static (int? Primary, int? Secondary) ResolveTargets(Instruction raw)
    {
        if (IrOpStackEffect.IsTry(raw.OpCode))
        {
            int? catchOffset = raw.Target?.Instruction?.Offset;
            int? finallyOffset = raw.Target2?.Instruction?.Offset;
            if (catchOffset is null && finallyOffset is null && raw.Operand is not null)
            {
                if (raw.OpCode == OpCode.TRY && raw.Operand.Length >= 2)
                {
                    sbyte c = (sbyte)raw.Operand[0];
                    sbyte f = (sbyte)raw.Operand[1];
                    catchOffset = c != 0 ? raw.Offset + c : null;
                    finallyOffset = f != 0 ? raw.Offset + f : null;
                }
                else if (raw.OpCode == OpCode.TRY_L && raw.Operand.Length >= 8)
                {
                    int c = BinaryPrimitives.ReadInt32LittleEndian(raw.Operand.AsSpan(0, 4));
                    int f = BinaryPrimitives.ReadInt32LittleEndian(raw.Operand.AsSpan(4, 4));
                    catchOffset = c != 0 ? raw.Offset + c : null;
                    finallyOffset = f != 0 ? raw.Offset + f : null;
                }
            }
            return (catchOffset, finallyOffset);
        }

        if (raw.Target?.Instruction is { } targetIns)
            return (targetIns.Offset, null);

        if (raw.Operand is not null)
        {
            if (IrOpStackEffect.IsConditionalBranch(raw.OpCode) ||
                IrOpStackEffect.IsUnconditionalBranch(raw.OpCode) ||
                IrOpStackEffect.IsDirectCall(raw.OpCode) ||
                IrOpStackEffect.IsEndTry(raw.OpCode) ||
                raw.OpCode == OpCode.PUSHA)
            {
                if (raw.Operand.Length == 1)
                    return (raw.Offset + (sbyte)raw.Operand[0], null);
                if (raw.Operand.Length == 4)
                    return (raw.Offset + BinaryPrimitives.ReadInt32LittleEndian(raw.Operand), null);
            }
        }

        return (null, null);
    }

    private static (IrCallSignature? Signature, string? InteropName) ResolveCallInfo(CompilationContext context, Instruction raw)
    {
        if (raw.OpCode == OpCode.SYSCALL && raw.Operand is { Length: >= 4 })
        {
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(raw.Operand);
            if (ApplicationEngine.Services.TryGetValue(hash, out InteropDescriptor? descriptor))
            {
                Type retType = descriptor.Handler.ReturnType;
                // System.Contract.Call, System.Runtime.LoadScript, System.Iterator.Value, and
                // System.Runtime.CurrentSigners have void C# handlers because they push their
                // runtime return value onto the NeoVM evaluation stack directly.
                bool returnsValue = retType != typeof(void)
                    || hash == ApplicationEngine.System_Contract_Call.Hash
                    || hash == ApplicationEngine.System_Runtime_LoadScript.Hash
                    || hash == ApplicationEngine.System_Iterator_Value.Hash
                    || hash == ApplicationEngine.System_Runtime_CurrentSigners.Hash;
                IrValueKind returnKind = MapClrReturnTypeToValueKind(retType);
                return (new IrCallSignature(descriptor.Parameters.Count, returnsValue, returnKind), descriptor.Name);
            }
            return (null, $"0x{hash:X8}");
        }

        if (raw.OpCode == OpCode.CALLT && raw.Operand is { Length: >= 2 })
        {
            ushort tokenIndex = BinaryPrimitives.ReadUInt16LittleEndian(raw.Operand);
            if (tokenIndex < context.MethodTokens.Count)
            {
                MethodToken token = context.MethodTokens[tokenIndex];
                return (new IrCallSignature(token.ParametersCount, token.HasReturnValue), $"{token.Hash}:{token.Method}");
            }
            return (null, $"token#{tokenIndex}");
        }

        if (raw.OpCode == OpCode.CALLA && raw.IndirectCallSignature is { } indirectSig)
        {
            return (indirectSig, null);
        }

        return (null, null);
    }

    private static IrValueKind MapClrReturnTypeToValueKind(Type clrType)
    {
        if (clrType == typeof(bool))
            return IrValueKind.Boolean;
        if (clrType == typeof(BigInteger) || clrType == typeof(int) || clrType == typeof(long) ||
            clrType == typeof(uint) || clrType == typeof(ulong) || clrType == typeof(byte) ||
            clrType == typeof(sbyte) || clrType == typeof(short) || clrType == typeof(ushort))
            return IrValueKind.Integer;
        // Reference types (byte[], string, UInt160, UInt256, etc.) may return null (StackItem.Null)
        // or Buffer at runtime, so leave them as Unknown to avoid unsound optimization.
        return IrValueKind.Unknown;
    }
}
