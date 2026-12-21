// Copyright (C) 2015-2026 The Neo Project.
//
// IrPrinter.cs file belongs to the neo project and is free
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
using System.Linq;
using System.Text;

namespace Neo.Compiler.IR;

/// <summary>
/// Produces a deterministic textual dump of an <see cref="IrModule"/> and its <see cref="IrFunction"/> CFGs,
/// optionally annotated with Stack-SSA value definitions, consumed inputs, and inferred NeoVM value types.
/// </summary>
public static class IrPrinter
{
    public static string Print(IrModule module, bool includeDataFlow = false)
    {
        ArgumentNullException.ThrowIfNull(module);

        StringBuilder sb = new();
        sb.Append("module ").Append(module.ContractName)
            .Append(" [sslot=").Append(module.StaticSlotCount)
            .Append(", tokens=").Append(module.MethodTokens.Count)
            .Append(", funcs=").Append(module.Functions.Count)
            .Append("]\n");

        foreach (IrSlotDescriptor field in module.StaticFields)
        {
            sb.Append("  sfield[").Append(field.Index).Append("] ")
                .Append(field.Name).Append(" : ").Append(field.ParameterType).Append('\n');
        }

        for (int i = 0; i < module.Functions.Count; i++)
        {
            sb.Append('\n');
            PrintFunction(sb, module.Functions[i], includeDataFlow);
        }

        return sb.ToString();
    }

    public static string Print(IrFunction function, bool includeDataFlow = false)
    {
        ArgumentNullException.ThrowIfNull(function);
        StringBuilder sb = new();
        PrintFunction(sb, function, includeDataFlow);
        return sb.ToString();
    }

    private static void PrintFunction(StringBuilder sb, IrFunction function, bool includeDataFlow)
    {
        IrFunctionDataFlow? flow = includeDataFlow ? function.AnalyzeDataFlow() : null;

        sb.Append("func @").Append(function.Name).Append('(');
        sb.Append(string.Join(", ", function.Parameters.Select(static p => $"{p.Name}:{p.ParameterType}@arg{p.Index}")));
        sb.Append(") -> ").Append(function.ReturnType);
        sb.Append(" [kind=").Append(function.Kind);
        if (function.IsExported)
        {
            sb.Append(", abi=").Append(function.AbiName);
            if (function.IsSafe)
                sb.Append(", safe");
        }
        sb.Append(", entry=0x").Append(function.EntryOffset.ToString("X4"));
        sb.Append(", locals=").Append(function.LocalSlotCount);
        sb.Append(", params=").Append(function.ParameterSlotCount);
        if (!function.HasInitSlot && function.EntryStackDepth > 0)
            sb.Append(", entryDepth=").Append(function.EntryStackDepth);
        sb.Append("] {\n");

        foreach (IrBasicBlock block in function.BasicBlocks)
        {
            sb.Append("  bb").Append(block.Id)
                .Append(" (0x").Append(block.StartOffset.ToString("X4"))
                .Append("..0x").Append(block.EndOffset.ToString("X4")).Append(')');

            if (block.IsEntryBlock)
                sb.Append(" [entry]");
            if (block.IsCatchHandlerEntry)
                sb.Append(" [catch]");
            if (block.IsFinallyHandlerEntry)
                sb.Append(" [finally]");

            if (flow is not null)
            {
                var phis = flow.GetBlockPhis(block.Id);
                if (phis.Count > 0)
                {
                    sb.Append(" phis=(")
                        .Append(string.Join(", ", phis.Select(static p => $"s{p.StackDepthIndex}={p.Value}")))
                        .Append(')');
                }
            }

            if (block.PredecessorBlockIds.Count > 0)
            {
                sb.Append(" preds=[")
                    .Append(string.Join(", ", block.PredecessorBlockIds.Select(static id => $"bb{id}")))
                    .Append(']');
            }

            if (block.OutgoingEdges.Count > 0)
            {
                sb.Append(" -> [")
                    .Append(string.Join(", ", block.OutgoingEdges.Select(static e => $"bb{e.TargetBlockId}:{e.Kind}")))
                    .Append(']');
            }

            sb.Append(":\n");

            foreach (IrInstruction instruction in block.Instructions)
            {
                sb.Append("    0x").Append(instruction.Offset.ToString("X4")).Append(": ");

                if (flow is not null)
                {
                    var produced = flow.GetProducedValues(instruction);
                    if (produced.Count > 0)
                    {
                        sb.Append(string.Join(", ", produced.Select(static v => v.ToString()))).Append(" = ");
                    }
                }

                sb.Append(instruction.OpCode);
                FormatInstructionAnnotation(sb, function, instruction);

                if (flow is not null)
                {
                    var consumed = flow.GetConsumedValues(instruction);
                    if (consumed.Count > 0)
                    {
                        sb.Append("  ; uses(")
                            .Append(string.Join(", ", consumed.Select(static v => $"%v{v.Id}")))
                            .Append(')');
                    }
                }

                sb.Append('\n');
            }
        }

        sb.Append("}\n");
    }

    private static void FormatInstructionAnnotation(StringBuilder sb, IrFunction function, IrInstruction instruction)
    {
        if (instruction.OpCode == OpCode.INITSLOT && instruction.Operand.Length >= 2)
        {
            ReadOnlySpan<byte> span = instruction.Operand.Span;
            sb.Append(" locals=").Append(span[0]).Append(", params=").Append(span[1]);
            return;
        }

        if (instruction.OpCode == OpCode.INITSSLOT && instruction.Operand.Length >= 1)
        {
            sb.Append(" count=").Append(instruction.Operand.Span[0]);
            return;
        }

        if (instruction.OpCode is OpCode.CONVERT or OpCode.ISTYPE or OpCode.NEWARRAY_T && instruction.Operand.Length >= 1)
        {
            sb.Append(' ').Append((StackItemType)instruction.Operand.Span[0]);
            return;
        }

        if (IrOpStackEffect.TryDecodePushInteger(instruction.OpCode, instruction.Operand.Span, out var intVal) &&
            instruction.OpCode is >= OpCode.PUSHINT8 and <= OpCode.PUSHINT256)
        {
            sb.Append(' ').Append(intVal);
            return;
        }

        if (IrOpStackEffect.TryDecodeSlotAccess(instruction.OpCode, instruction.Operand.Span, out var kind, out _, out int slotIndex) &&
            instruction.OpCode is OpCode.LDLOC or OpCode.STLOC or OpCode.LDARG or OpCode.STARG or OpCode.LDSFLD or OpCode.STSFLD)
        {
            sb.Append(' ').Append(kind.ToString().ToLowerInvariant()).Append('[').Append(slotIndex).Append(']');
            return;
        }

        if (instruction.InteropMethodName is not null)
        {
            sb.Append(' ').Append(instruction.InteropMethodName);
        }

        if (instruction.TargetFunction is not null)
        {
            sb.Append(" @").Append(instruction.TargetFunction.Name);
        }
        else if (instruction.BranchTargetOffset is not null || instruction.SecondaryBranchTargetOffset is not null)
        {
            if (instruction.BranchTargetOffset is int targetOffset)
            {
                if (function.BlocksByStartOffset.TryGetValue(targetOffset, out IrBasicBlock? targetBlock))
                    sb.Append(" -> bb").Append(targetBlock.Id);
                else
                    sb.Append(" -> 0x").Append(targetOffset.ToString("X4"));
            }

            if (instruction.SecondaryBranchTargetOffset is int finallyOffset)
            {
                sb.Append(instruction.BranchTargetOffset is not null ? ", finally -> " : " finally -> ");
                if (function.BlocksByStartOffset.TryGetValue(finallyOffset, out IrBasicBlock? finallyBlock))
                    sb.Append("bb").Append(finallyBlock.Id);
                else
                    sb.Append("0x").Append(finallyOffset.ToString("X4"));
            }
        }

        if (instruction.CallSignature is { } sig && instruction.OpCode == OpCode.CALLA)
        {
            sb.Append(" [args=").Append(sig.ArgumentCount)
                .Append(", ret=").Append(sig.ReturnsValue ? "1" : "0").Append(']');
        }
    }
}
