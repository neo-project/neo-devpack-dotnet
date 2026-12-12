// Copyright (C) 2015-2026 The Neo Project.
//
// ConstantFold.LeafCalls.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.ControlFlow;
using Neo.SmartContract;
using Neo.VM;
using System.Collections.Generic;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer;

public static partial class ConstantFold
{
    // Keep evaluation local and bounded. A call cannot trigger recursive
    // evaluation, and one unsupported instruction cancels the entire fold.
    private const int MaxLeafInstructions = 32;

    private static Dictionary<Instruction, (Instruction Result, int Consumed)> FindLeafCalls(ContractInBasicBlocks contract)
    {
        Dictionary<Instruction, (Instruction, int)> folds = [];
        var coverage = contract.coverage;
        HashSet<Instruction> entries = [];
        foreach (var method in contract.manifest.Abi.Methods)
            if (coverage.addressToInstructions.TryGetValue(method.Offset, out var entry))
                entries.Add(entry);

        // Inspect the original graph before any target is retargeted by
        // ordinary constant folding. This also handles backward calls.
        foreach (var block in contract.sortedBasicBlocks)
        {
            var caller = block.instructions;
            var call = caller[^1];
            if (call.OpCode is not (OpCode.CALL or OpCode.CALL_L) ||
                !coverage.jumpInstructionSourceToTargets.TryGetValue(call, out var target) ||
                !contract.basicBlocksByStartInstruction.TryGetValue(target, out var callee)) continue;
            var body = callee.instructions;
            if (body.Count > MaxLeafInstructions || body[^1].OpCode != OpCode.RET) continue;

            int arguments = 0;
            if (target.OpCode == OpCode.INITSLOT)
            {
                if (target.Operand.Span[0] != 0) continue;
                arguments = target.Operand.Span[1];
                if (arguments == 0 || arguments >= caller.Count) continue;
            }
            int start = caller.Count - arguments - 1;
            int size = call.Size;
            bool safe = true;
            for (int i = start; i < caller.Count; i++)
            {
                var input = caller[i];
                if (i > start && (entries.Contains(input) || coverage.jumpTargetToSources.ContainsKey(input)))
                    safe = false;
                if (input == call) break;
                if (!Scalar(input)) safe = false;
                size += input.Size;
            }
            if (!safe) continue;

            var result = EvaluateLeaf(body, caller, arguments);
            if (result is null || result.Size > size ||
                ApplicationEngine.OpCodePriceTable[(byte)result.OpCode] >= ApplicationEngine.OpCodePriceTable[(byte)call.OpCode])
                continue;
            // A result may be an argument or an instruction shared by
            // multiple call sites. Give each replacement a unique identity.
            folds.Add(caller[start], (CreateInstruction(result.OpCode, result.Operand.Span), arguments + 1));
        }
        return folds;
    }

    private static bool Scalar(Instruction instruction) =>
        NumericPushOpCodes.Contains(instruction.OpCode) || BooleanPushOpCodes.Contains(instruction.OpCode);

    private static Instruction? EvaluateLeaf(List<Instruction> body, List<Instruction> caller, int arguments)
    {
        List<Instruction> stack = [];
        for (int i = arguments == 0 ? 0 : 1; i < body.Count - 1; i++)
        {
            var instruction = body[i];
            if (Scalar(instruction))
                stack.Add(instruction);
            else if (loadArguments.Contains(instruction.OpCode))
            {
                int slot = SlotIndex(instruction);
                if (slot >= arguments) return null;
                // INITSLOT pops argument zero first.
                stack.Add(caller[caller.Count - 2 - slot]);
            }
            else if (stack.Count > 0 && TryFoldUnary(stack[^1], instruction) is { } unary)
                stack[^1] = unary;
            else if (stack.Count >= 2 && TryFoldBinary(stack[^2], stack[^1], instruction) is { } binary)
            {
                stack.RemoveAt(stack.Count - 1);
                stack[^1] = binary;
            }
            else return null;
        }
        return stack.Count == 1 ? stack[0] : null;
    }
}
