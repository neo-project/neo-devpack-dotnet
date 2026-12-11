// Copyright (C) 2015-2026 The Neo Project.
//
// OracleCallbacks.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying LICENSE file in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications, are permitted.

using Neo.Compiler.ControlFlow;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Text;

using static Neo.Compiler.ControlFlow.OpCodeTypes;

namespace Neo.Compiler.SecurityAnalyzer
{
    /// <summary>
    /// Finds the callbacks a contract registers with the Oracle service. Their names are
    /// chosen by the contract, so they are read from the Oracle requests it makes.
    /// </summary>
    internal static class OracleCallbacks
    {
        /// <summary>
        /// The names passed as constants to the Oracle request calls of the contract.
        /// A computed name cannot be read.
        /// </summary>
        public static HashSet<string> GetConstantCallbackNames(
            NefFile nef, (int addr, VM.Instruction instruction)[] instructions)
        {
            HashSet<string> names = new();
            for (int i = 0; i < instructions.Length; i++)
            {
                VM.Instruction instruction = instructions[i].instruction;
                if (instruction.OpCode != OpCode.CALLT || instruction.TokenU16 >= nef.Tokens.Length)
                    continue;

                MethodToken token = nef.Tokens[instruction.TokenU16];
                if (token.Hash != NativeContract.Oracle.Hash
                    || token.Method != "request")
                    continue;

                if (GetCallbackConstant(instructions, i) is { } name)
                    names.Add(name);
            }
            return names;
        }

        /// <summary>
        /// The string constant the Oracle request at <paramref name="index"/> takes as its
        /// callback argument, or null when the argument is computed or not a string constant.
        /// </summary>
        private static string? GetCallbackConstant(
            (int addr, VM.Instruction instruction)[] instructions, int index)
        {
            // The arguments are pushed in reverse order, so the callback is the third value
            // below the top of the stack.
            int valuesAbove = 2;
            for (int i = index - 1; i >= 0 && valuesAbove > 0; i--)
            {
                if (!IsPlainPush(instructions[i].instruction.OpCode))
                    return null;
                valuesAbove--;
            }

            if (valuesAbove > 0)
                return null;
            VM.Instruction callback = instructions[index - 3].instruction;
            return callback.OpCode is OpCode.PUSHDATA1 or OpCode.PUSHDATA2 or OpCode.PUSHDATA4
                ? Encoding.UTF8.GetString(callback.Operand.Span)
                : null;
        }

        /// <summary>Whether the instruction pushes one value and consumes none.</summary>
        private static bool IsPlainPush(OpCode opCode) =>
            pushConst.Contains(opCode)
            || loadArguments.Contains(opCode)
            || loadLocalVariables.Contains(opCode)
            || loadStaticFields.Contains(opCode)
            || opCode is OpCode.NEWARRAY0 or OpCode.NEWSTRUCT0;
    }
}
