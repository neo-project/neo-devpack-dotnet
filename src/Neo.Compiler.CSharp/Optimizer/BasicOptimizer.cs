// Copyright (C) 2015-2026 The Neo Project.
//
// BasicOptimizer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System.Collections.Generic;

namespace Neo.Compiler.Optimizer
{
    static class BasicOptimizer
    {
        public static void RemoveNops(List<Instruction> instructions)
        {
            Dictionary<Instruction, List<JumpTarget>> incomingTargets = CollectIncomingTargets(instructions);
            List<Instruction> retained = new(instructions.Count);
            Instruction? nextRetained = null;

            for (int i = instructions.Count - 1; i >= 0; i--)
            {
                Instruction instruction = instructions[i];

                bool keepInstruction = instruction.OpCode != OpCode.NOP
                    || nextRetained is null && incomingTargets.ContainsKey(instruction);

                if (keepInstruction)
                {
                    retained.Add(instruction);
                    nextRetained = instruction;
                    continue;
                }

                if (!incomingTargets.TryGetValue(instruction, out List<JumpTarget>? targets)) continue;
                foreach (JumpTarget target in targets)
                    target.Instruction = nextRetained;
            }

            retained.Reverse();
            instructions.Clear();
            instructions.AddRange(retained);
        }

        public static void CompressJumps(IReadOnlyList<Instruction> instructions)
        {
            if (instructions.Count == 0)
                return;

            Dictionary<Instruction, int> indexByInstruction = new(instructions.Count);
            int[] sizes = new int[instructions.Count];
            for (int i = 0; i < instructions.Count; i++)
            {
                indexByInstruction[instructions[i]] = i;
                sizes[i] = instructions[i].Size;
            }

            List<BranchRelaxation.Branch> branches = new();
            for (int i = 0; i < instructions.Count; i++)
            {
                Instruction instruction = instructions[i];
                OpCode opcode = instruction.OpCode;
                if (instruction.Target is null) continue;
                if (opcode == OpCode.TRY_L)
                {
                    // RebuildOperands encodes a missing handler as offset zero.
                    if (instruction.Target2 is not null &&
                        indexByInstruction.TryGetValue(instruction.Target.Instruction ?? instruction, out int first) &&
                        indexByInstruction.TryGetValue(instruction.Target2.Instruction ?? instruction, out int second))
                        branches.Add(new(i, first, second));
                }
                else if ((opcode == OpCode.ENDTRY_L ||
                    (opcode >= OpCode.JMP && opcode <= OpCode.CALL_L && (opcode - OpCode.JMP) % 2 != 0)) &&
                    instruction.Target.Instruction is Instruction target && indexByInstruction.TryGetValue(target, out int index))
                    branches.Add(new(i, index));
            }

            BranchRelaxation.Solve(sizes, branches);
            bool changed = false;
            foreach (var branch in branches)
            {
                if (sizes[branch.Source] != branch.ShortSize) continue;
                instructions[branch.Source].OpCode--;
                changed = true;
            }
            if (changed) instructions.RebuildOffsets();
        }

        private static Dictionary<Instruction, List<JumpTarget>> CollectIncomingTargets(IReadOnlyList<Instruction> instructions)
        {
            Dictionary<Instruction, List<JumpTarget>> incomingTargets = new();
            foreach (Instruction instruction in instructions)
            {
                AddIncomingTarget(instruction.Target);
                AddIncomingTarget(instruction.Target2);
            }

            return incomingTargets;

            void AddIncomingTarget(JumpTarget? target)
            {
                if (target?.Instruction is null) return;
                if (!incomingTargets.TryGetValue(target.Instruction, out List<JumpTarget>? targets))
                {
                    targets = new List<JumpTarget>();
                    incomingTargets[target.Instruction] = targets;
                }

                targets.Add(target);
            }
        }
    }
}
