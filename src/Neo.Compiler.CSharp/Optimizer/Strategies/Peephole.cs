// Copyright (C) 2015-2026 The Neo Project.
//
// NopBufferPeephole.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using static Neo.Compiler.ControlFlow.JumpTarget;
using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Optimizer
{
    /// <summary>
    /// Applies local peephole rewrites without moving any instruction.
    /// Bytes freed by a shorter replacement are filled with NOP and removed
    /// together with unreachable code by the final compaction pass.
    /// </summary>
    internal static class Peephole
    {
        public static NefFile Rewrite(NefFile nef, ContractManifest manifest, PeepholeRule rules)
        {
            if (rules == PeepholeRule.None) return nef;

            Script parsedScript = nef.Script;
            var instructions = parsedScript.EnumerateInstructions().ToList();
            var addressByInstruction = instructions.ToDictionary(static item => item.instruction, static item => item.address);
            var (jumpTargets, tryTargets, incomingTargets) = FindAllJumpAndTrySourceToTargets(instructions);

            HashSet<int> starts = [0];
            foreach (Instruction target in jumpTargets.Values)
                starts.Add(addressByInstruction[target]);
            foreach ((Instruction target1, Instruction target2) in tryTargets.Values)
            {
                starts.Add(addressByInstruction[target1]);
                starts.Add(addressByInstruction[target2]);
            }
            foreach (ContractMethodDescriptor method in manifest.Abi.Methods)
                starts.Add(method.Offset);

            List<List<Instruction>> blocks = [];
            List<Instruction> current = [];
            foreach ((int address, Instruction instruction) in instructions)
            {
                if (current.Count > 0 && (starts.Contains(address) || allowedBasicBlockEnds.Contains(current[^1].OpCode)))
                {
                    blocks.Add(current);
                    current = [];
                }
                current.Add(instruction);
                if (allowedBasicBlockEnds.Contains(instruction.OpCode))
                {
                    blocks.Add(current);
                    current = [];
                }
            }

            if (current.Count > 0)
                blocks.Add(current);

            byte[] output = nef.Script.AsMemory().ToArray();
            foreach (List<Instruction> block in blocks)
            {
                int blockAddress = instructions.First(item => item.instruction == block[0]).address;
                RewriteBlock(block, blockAddress, output, rules);
            }

            nef.Script = output;
            nef.CheckSum = NefFile.ComputeChecksum(nef);
            return nef;
        }

        private static void RewriteBlock(List<Instruction> block, int startAddress, byte[] output, PeepholeRule rules)
        {
            int[] addresses = new int[block.Count];
            var opcodes = block.Select(static instruction => instruction.OpCode).ToArray();
            int address = startAddress;
            for (int index = 0; index < block.Count; index++)
            {
                addresses[index] = address;
                address += block[index].Size;
            }

            for (int index = 0; index < block.Count; index++)
            {
                Instruction current = block[index];
                void SetOpcode(int targetIndex, OpCode opcode)
                {
                    ReplaceOpcode(output, addresses[targetIndex], opcode);
                    opcodes[targetIndex] = opcode;
                }

                // <push>, DROP -> NOP, NOP
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.RemovePushDrop)
                    && push.Contains(current.OpCode) && opcodes[index + 1] == OpCode.DROP)
                {
                    SetOpcode(index, OpCode.NOP);
                    NopRemainder(output, addresses[index], current.Size - 1);
                    SetOpcode(index + 1, OpCode.NOP);
                    index++;
                    continue;
                }

                // ROT, ROT, ROT -> REVERSE3, REVERSE3, NOP
                if (index + 2 < block.Count && rules.HasFlag(PeepholeRule.StackOpFusion)
                    && opcodes[index] == OpCode.ROT && opcodes[index + 1] == OpCode.ROT && opcodes[index + 2] == OpCode.ROT)
                {
                    SetOpcode(index, OpCode.REVERSE3);
                    SetOpcode(index + 1, OpCode.REVERSE3);
                    SetOpcode(index + 2, OpCode.NOP);
                    index += 2;
                    continue;
                }

                // SWAP, DROP     -> NIP, NOP
                // TUCK, DROP     -> SWAP, NOP
                // SWAP, OVER     -> TUCK, NOP
                // SWAP, ROT      -> REVERSE3, NOP
                // DUP, SWAP      -> DUP, NOP
                // OVER, REVERSE3 -> OVER, NOP
                // TUCK, REVERSE3 -> TUCK, NOP
                // SWAP, TUCK     -> OVER, NOP
                // SWAP, REVERSE3 -> ROT, NOP
                // ROT, REVERSE3  -> SWAP, NOP  // If the compiler has a special bug, these two sequences aren't strictly equal.
                // PUSHn, PICK -> fixed-depth stack op or NOP
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.StackOpFusion)
                    && TryGetStackOpFusionReplacement(current, opcodes[index + 1], out OpCode? fusedOpcode))
                {
                    SetOpcode(index, fusedOpcode ?? OpCode.NOP);
                    NopRemainder(output, addresses[index], current.Size - 1);
                    SetOpcode(index + 1, OpCode.NOP);
                    index++;
                    continue;
                }

                // PUSH0|PUSHINT(0), NUMEQUAL, NOT -> NZ, NOP, NOP
                if (index + 2 < block.Count && rules.HasFlag(PeepholeRule.FoldNotInEqual)
                    && IsIntegerPush(current, 0) && opcodes[index + 1] == OpCode.NUMEQUAL && opcodes[index + 2] == OpCode.NOT)
                {
                    SetOpcode(index, OpCode.NZ);
                    NopRemainder(output, addresses[index], current.Size - 1);
                    SetOpcode(index + 1, OpCode.NOP);
                    SetOpcode(index + 2, OpCode.NOP);
                    index += 2;
                    continue;
                }

                // PUSHNULL, NOTEQUAL, NOT -> ISNULL, NOP, NOP
                if (index + 2 < block.Count && rules.HasFlag(PeepholeRule.FoldNotInEqual)
                    && opcodes[index] == OpCode.PUSHNULL && opcodes[index + 1] == OpCode.NOTEQUAL && opcodes[index + 2] == OpCode.NOT)
                {
                    SetOpcode(index, OpCode.ISNULL);
                    SetOpcode(index + 1, OpCode.NOP);
                    SetOpcode(index + 2, OpCode.NOP);
                    index += 2;
                    continue;
                }

                // DUP, <side-effect/store>, DROP -> NOP, <side-effect/store>, NOP
                if (index + 2 < block.Count && rules.HasFlag(PeepholeRule.RemoveDupDrop)
                 && opcodes[index] == OpCode.DUP && IsDupDropMiddle(opcodes[index + 1]) && opcodes[index + 2] == OpCode.DROP)
                {
                    SetOpcode(index, OpCode.NOP);
                    SetOpcode(index + 2, OpCode.NOP);
                    index += 2;
                    continue;
                }

                // PUSH1|PUSHINT(1), ADD -> INC, NOP
                // PUSH1|PUSHINT(1), SUB -> DEC, NOP
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.UseIncDec)
                    && IsIntegerPush(current, 1) && opcodes[index + 1] is OpCode.ADD or OpCode.SUB)
                {
                    SetOpcode(index, opcodes[index + 1] == OpCode.ADD ? OpCode.INC : OpCode.DEC);
                    NopRemainder(output, addresses[index], current.Size - 1);
                    SetOpcode(index + 1, OpCode.NOP);
                    index++;
                    continue;
                }

                // PUSH0|PUSHINT(0), PACK       -> NEWARRAY0, NOP
                // PUSH0|PUSHINT(0), NEWARRAY   -> NEWARRAY0, NOP
                // PUSH0|PUSHINT(0), PACKSTRUCT -> NEWSTRUCT0, NOP
                // PUSH0|PUSHINT(0), NEWSTRUCT  -> NEWSTRUCT0, NOP
                // PUSH0|PUSHINT(0), PACKMAP    -> NEWMAP, NOP
                // The second instruction cannot be a jump target here: targets start a new basic block.
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.UseEmptyCollectionOpcodes)
                    && IsIntegerPush(current, 0) && GetEmptyCollectionReplacement(opcodes[index + 1]) is OpCode replacement)
                {
                    SetOpcode(index, replacement);
                    NopRemainder(output, addresses[index], current.Size - 1);
                    SetOpcode(index + 1, OpCode.NOP);
                    index++;
                    continue;
                }

                // PUSHNULL, EQUAL    -> ISNULL, NOP
                // PUSHNULL, NOTEQUAL -> ISNULL, NOT
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.UseIsNull)
                    && opcodes[index] == OpCode.PUSHNULL && opcodes[index + 1] is OpCode.EQUAL or OpCode.NOTEQUAL)
                {
                    SetOpcode(index, OpCode.ISNULL);
                    SetOpcode(index + 1, opcodes[index + 1] == OpCode.NOTEQUAL ? OpCode.NOT : OpCode.NOP);
                    continue;
                }

                // PUSH0|PUSHINT(0), NUMEQUAL    -> NZ, NOT
                // PUSH0|PUSHINT(0), NUMNOTEQUAL -> NZ, NOP
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.UseNz)
                    && IsIntegerPush(current, 0) && opcodes[index + 1] is OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL)
                {
                    OpCode comparison = opcodes[index + 1];
                    SetOpcode(index, OpCode.NZ);
                    NopRemainder(output, addresses[index], current.Size - 1);
                    SetOpcode(index + 1, comparison == OpCode.NUMEQUAL ? OpCode.NOT : OpCode.NOP);
                    continue;
                }

                // EQUAL, NOT      -> NOTEQUAL, NOP
                // NOTEQUAL, NOT   -> EQUAL, NOP
                // NUMEQUAL, NOT   -> NUMNOTEQUAL, NOP
                // NUMNOTEQUAL, NOT -> NUMEQUAL, NOP
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.FoldNotInEqual)
                    && opcodes[index + 1] == OpCode.NOT && opcodes[index] is OpCode.EQUAL or OpCode.NOTEQUAL or OpCode.NUMEQUAL or OpCode.NUMNOTEQUAL)
                {
                    SetOpcode(index, opcodes[index] switch
                    {
                        OpCode.EQUAL => OpCode.NOTEQUAL,
                        OpCode.NOTEQUAL => OpCode.EQUAL,
                        OpCode.NUMEQUAL => OpCode.NUMNOTEQUAL,
                        OpCode.NUMNOTEQUAL => OpCode.NUMEQUAL,
                        _ => throw new BadScriptException($"Unexpected equality opcode {opcodes[index]}"),
                    });
                    SetOpcode(index + 1, OpCode.NOP);
                    index++;
                    continue;
                }

                // NOT, JMPIF      -> NOP, JMPIFNOT
                // NOT, JMPIFNOT   -> NOP, JMPIF
                // NOT, JMPIF_L    -> NOP, JMPIFNOT_L
                // NOT, JMPIFNOT_L -> NOP, JMPIF_L
                if (index + 1 < block.Count && rules.HasFlag(PeepholeRule.FoldNotInJmp)
                    && opcodes[index] == OpCode.NOT && opcodes[index + 1] is OpCode.JMPIF or OpCode.JMPIFNOT or OpCode.JMPIF_L or OpCode.JMPIFNOT_L)
                {
                    SetOpcode(index, OpCode.NOP);
                    SetOpcode(index + 1, opcodes[index + 1] switch
                    {
                        OpCode.JMPIF => OpCode.JMPIFNOT,
                        OpCode.JMPIFNOT => OpCode.JMPIF,
                        OpCode.JMPIF_L => OpCode.JMPIFNOT_L,
                        OpCode.JMPIFNOT_L => OpCode.JMPIF_L,
                        _ => throw new BadScriptException($"Unexpected conditional jump {opcodes[index + 1]}"),
                    });
                    index++;
                }
            }

            if (rules.HasFlag(PeepholeRule.RemoveDeadLocalStores) && block[0].OpCode == OpCode.INITSLOT)
                RemoveDeadLocalStores(block, addresses, output);
        }

        private static void RemoveDeadLocalStores(List<Instruction> block, int[] addresses, byte[] output)
        {
            int locals = block[0].Operand.Span[0];
            int arguments = block[0].Operand.Span[1];
            if (locals == 0) return;

            // Successors may read any slot. Only a return discards the frame.
            Span<bool> live = stackalloc bool[locals];
            live.Fill(block[^1].OpCode != OpCode.RET);
            for (int i = block.Count - 1; i > 0; i--)
            {
                Instruction instruction = block[i];
                if (loadLocalVariables.Contains(instruction.OpCode))
                {
                    int source = SlotIndex(instruction);
                    if (source < locals) live[source] = true;
                    else live.Fill(true);
                    continue;
                }
                if (!storeLocalVariables.Contains(instruction.OpCode))
                {
                    // A fault exposes the current locals to the debugger. Do not
                    // propagate a later overwrite back through a possible fault.
                    if (instruction.OpCode is not (OpCode.RET or OpCode.NOP) && !CanDiscard(instruction))
                        live.Fill(true);
                    continue;
                }

                int slot = SlotIndex(instruction);
                if (slot >= locals || !CanDiscard(block[i - 1]))
                {
                    live.Fill(true);
                    continue;
                }
                if (!live[slot])
                {
                    // Leave the original offsets intact until graph compaction.
                    output.AsSpan(addresses[i - 1], block[i - 1].Size + instruction.Size).Fill((byte)OpCode.NOP);
                    i--; // A removed load does not make its source live.
                }
                live[slot] = false;
            }

            bool CanDiscard(Instruction producer)
            {
                OpCode code = producer.OpCode;
                return pushConstInt.Contains(code) || pushInt.Contains(code) || pushBool.Contains(code)
                    || code == OpCode.PUSHNULL
                    || (loadLocalVariables.Contains(code) && SlotIndex(producer) < locals)
                    || (loadArguments.Contains(code) && SlotIndex(producer) < arguments);
            }
        }

        private static void ReplaceOpcode(byte[] script, int address, OpCode opcode)
        {
            script[address] = (byte)opcode;
        }

        /// <summary>
        /// Fills bytes freed by a shorter replacement with NOP. The final
        /// compaction pass removes these placeholders and rebuilds jump offsets.
        /// </summary>
        private static void NopRemainder(byte[] script, int address, int count)
        {
            for (int index = 1; index <= count; index++)
                script[address + index] = (byte)OpCode.NOP;
        }

        private static OpCode? GetEmptyCollectionReplacement(OpCode second) => second switch
        {
            OpCode.PACK => OpCode.NEWARRAY0,
            OpCode.NEWARRAY => OpCode.NEWARRAY0,
            OpCode.PACKSTRUCT => OpCode.NEWSTRUCT0,
            OpCode.NEWSTRUCT => OpCode.NEWSTRUCT0,
            OpCode.PACKMAP => OpCode.NEWMAP,
            _ => null
        };

        private static bool TryGetStackOpFusionReplacement(Instruction first, OpCode second, out OpCode? replacement)
        {
            replacement = (first.OpCode, second) switch
            {
                (OpCode.SWAP, OpCode.DROP) => OpCode.NIP,
                (OpCode.TUCK, OpCode.DROP) => OpCode.SWAP,
                (OpCode.SWAP, OpCode.OVER) => OpCode.TUCK,
                (OpCode.SWAP, OpCode.ROT) => OpCode.REVERSE3,
                (OpCode.DUP, OpCode.SWAP) => OpCode.DUP,
                (OpCode.OVER, OpCode.REVERSE3) => OpCode.OVER,
                (OpCode.TUCK, OpCode.REVERSE3) => OpCode.TUCK,
                (OpCode.SWAP, OpCode.TUCK) => OpCode.OVER,
                (OpCode.SWAP, OpCode.REVERSE3) => OpCode.ROT,
                _ => null
            };
            if (replacement is not null) return true;

            if (!TryGetIntegerPushValue(first, out BigInteger value) || value < 0 || value > 4) return false;

            int immediate = (int)value;
            switch (second)
            {
                case OpCode.PICK:
                    replacement = immediate switch
                    {
                        0 => OpCode.DUP,
                        1 => OpCode.OVER,
                        _ => null
                    };
                    return replacement is not null;
                case OpCode.ROLL:
                    switch (immediate)
                    {
                        case 1: replacement = OpCode.SWAP; return true;
                        case 2: replacement = OpCode.ROT; return true;
                        default: return false;
                    }
                case OpCode.XDROP:
                    switch (immediate)
                    {
                        case 0: replacement = OpCode.DROP; return true;
                        case 1: replacement = OpCode.NIP; return true;
                        default: return false;
                    }
                case OpCode.REVERSEN:
                    switch (immediate)
                    {
                        case 0: replacement = null; return true;
                        case 2: replacement = OpCode.SWAP; return true;
                        case 3: replacement = OpCode.REVERSE3; return true;
                        case 4: replacement = OpCode.REVERSE4; return true;
                        default: return false;
                    }
                default:
                    return false;
            }
        }

        private static bool TryGetIntegerPushValue(Instruction instruction, out BigInteger value)
        {
            if (instruction.OpCode == OpCode.PUSHM1)
            {
                value = -1;
                return true;
            }
            if (instruction.OpCode is >= OpCode.PUSH0 and <= OpCode.PUSH16)
            {
                value = (int)instruction.OpCode - (int)OpCode.PUSH0;
                return true;
            }
            if (pushInt.Contains(instruction.OpCode))
            {
                value = new BigInteger(instruction.Operand.Span);
                return true;
            }

            value = default;
            return false;
        }

        private static bool IsIntegerPush(Instruction instruction, int value)
        {
            return TryGetIntegerPushValue(instruction, out BigInteger actual) && actual == value;
        }

        private static bool IsDupDropMiddle(OpCode opcode)
        {
            return storeArguments.Contains(opcode)
                || storeStaticFields.Contains(opcode)
                || storeLocalVariables.Contains(opcode)
                || opcode is OpCode.REVERSEITEMS or OpCode.CLEARITEMS or OpCode.DUP or OpCode.DROP or OpCode.ABORTMSG;
        }
    }
}
