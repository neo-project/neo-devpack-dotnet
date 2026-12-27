// Copyright (C) 2015-2026 The Neo Project.
//
// UpdateAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using System;

namespace Neo.Compiler.SecurityAnalyzer
{
    public static class UpdateAnalyzer
    {
        /// <summary>
        /// This method checks whether it is possible to update the contract.
        /// </summary>
        /// <param name="nef">Nef file</param>
        /// <param name="manifest">Manifest</param>
        /// <param name="debugInfo">Debug information</param>
        /// <returns>whether it is possible to update the contract. May be wrong.</returns>
        public static bool AnalyzeUpdate
            (NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
            => AnalyzeUpdate(SecurityAnalysisContext.Create(nef, manifest, debugInfo));

        public static bool AnalyzeDestroy
            (NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
            => AnalyzeDestroy(SecurityAnalysisContext.Create(nef, manifest, debugInfo));

        internal static bool AnalyzeUpdate(SecurityAnalysisContext context)
            => AnalyzeContractManagementMethod(context, "update");

        internal static bool AnalyzeDestroy(SecurityAnalysisContext context)
            => AnalyzeContractManagementMethod(context, "destroy");

        private static bool AnalyzeContractManagementMethod(
            SecurityAnalysisContext context,
            string methodName)
        {
            NefFile nef = context.Nef;
            (int addr, VM.Instruction instruction)[] instructions = context.ReachableInstructions;
            byte[] methodBytes = System.Text.Encoding.UTF8.GetBytes(methodName);
            for (int i = 0; i < instructions.Length; ++i)
            {
                VM.Instruction instruction = instructions[i].instruction;
                if (instruction.OpCode == OpCode.CALLT)
                {
                    uint tokenId = instruction.TokenU16;
                    if (tokenId >= nef.Tokens.Length)
                        throw new BadScriptException($"Invalid CALLT token {tokenId} at address {instructions[i].addr}");
                    MethodToken token = nef.Tokens[tokenId];
                    if (token.Hash == NativeContract.ContractManagement.Hash && token.Method == methodName && ((token.CallFlags & CallFlags.WriteStates) != 0))
                        return true;
                }
                if (i + 2 >= instructions.Length)
                    continue;  // Do not break or return. There can be a CALLT following.
                VM.Instruction instruction1 = instructions[i + 1].instruction;
                VM.Instruction instruction2 = instructions[i + 2].instruction;
                if (instruction.OpCode == OpCode.PUSHDATA1
                 && instruction.Operand.Span.SequenceEqual(methodBytes)
                 && instruction1.OpCode == OpCode.PUSHDATA1 && instruction1.Operand.Span.SequenceEqual(NativeContract.ContractManagement.Hash.GetSpan())
                 && instruction2.OpCode == OpCode.SYSCALL && instruction2.TokenU32 == ApplicationEngine.System_Contract_Call.Hash)
                    return true;
            }
            return false;
        }
    }

    [Obsolete("Use UpdateAnalyzer instead.")]
    public static class UpdateAnalzyer
    {
        public static bool AnalyzeUpdate(NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
            => UpdateAnalyzer.AnalyzeUpdate(nef, manifest, debugInfo);
    }
}
