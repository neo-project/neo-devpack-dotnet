// Copyright (C) 2015-2026 The Neo Project.
//
// SecurityAnalysisContext.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Compiler.ControlFlow;
using Neo.Json;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.SecurityAnalyzer
{
    /// <summary>
    /// Shared parsed analysis state reused across all <see cref="SecurityAnalyzer"/> passes
    /// to avoid redundant script disassembly, control-flow graph construction, and debug-info parsing.
    /// </summary>
    public sealed class SecurityAnalysisContext
    {
        private readonly Lazy<NeoDebugInfo?> _parsedDebugInfo;
        private readonly Lazy<(int addr, VM.Instruction instruction)[]> _instructions;
        private readonly Lazy<(HashSet<int> Offsets, int[] SortedOffsets)> _methodOffsets;
        private readonly Lazy<Dictionary<int, int>> _instructionIndexByAddress;
        private readonly Lazy<ContractInBasicBlocks> _basicBlocks;
        private readonly Lazy<TryCatchFinallyCoverage> _tryCatchFinallyCoverage;
        private readonly Lazy<(int addr, VM.Instruction instruction)[]> _reachableInstructions;
        private readonly Lazy<HashSet<string>> _oracleCallbackNames;

        private SecurityAnalysisContext(NefFile nef, ContractManifest manifest, JToken? debugInfo)
        {
            Nef = nef;
            Manifest = manifest;
            DebugInfo = debugInfo;

            _parsedDebugInfo = new Lazy<NeoDebugInfo?>(() => TryParseDebugInfo(DebugInfo));
            _instructions = new Lazy<(int addr, VM.Instruction instruction)[]>(
                () => ((Script)Nef.Script).EnumerateInstructions().ToArray());
            _methodOffsets = new Lazy<(HashSet<int> Offsets, int[] SortedOffsets)>(ComputeMethodOffsets);
            _instructionIndexByAddress = new Lazy<Dictionary<int, int>>(BuildInstructionIndex);
            _basicBlocks = new Lazy<ContractInBasicBlocks>(() => new ContractInBasicBlocks(Nef, Manifest, DebugInfo));
            _tryCatchFinallyCoverage = new Lazy<TryCatchFinallyCoverage>(() => new TryCatchFinallyCoverage(BasicBlocks));
            _reachableInstructions = new Lazy<(int addr, VM.Instruction instruction)[]>(ComputeReachableInstructions);
            _oracleCallbackNames = new Lazy<HashSet<string>>(
                () => OracleCallbacks.GetConstantCallbackNames(Nef, Instructions));
        }

        public NefFile Nef { get; }
        public ContractManifest Manifest { get; }
        public JToken? DebugInfo { get; }

        public ContractInBasicBlocks BasicBlocks => _basicBlocks.Value;
        public TryCatchFinallyCoverage TryCatchFinallyCoverage => _tryCatchFinallyCoverage.Value;

        internal NeoDebugInfo? ParsedDebugInfo => _parsedDebugInfo.Value;
        internal (int addr, VM.Instruction instruction)[] Instructions => _instructions.Value;
        internal HashSet<int> MethodStartOffsets => _methodOffsets.Value.Offsets;
        internal int[] SortedMethodOffsets => _methodOffsets.Value.SortedOffsets;
        internal Dictionary<int, int> InstructionIndexByAddress => _instructionIndexByAddress.Value;
        internal (int addr, VM.Instruction instruction)[] ReachableInstructions => _reachableInstructions.Value;
        internal HashSet<string> OracleCallbackNames => _oracleCallbackNames.Value;

        internal bool IsParsedDebugInfoCreated => _parsedDebugInfo.IsValueCreated;
        internal bool IsInstructionsCreated => _instructions.IsValueCreated;
        internal bool IsBasicBlocksCreated => _basicBlocks.IsValueCreated;
        internal bool IsTryCatchFinallyCoverageCreated => _tryCatchFinallyCoverage.IsValueCreated;
        internal bool IsReachableInstructionsCreated => _reachableInstructions.IsValueCreated;

        public static SecurityAnalysisContext Create(
            NefFile nef,
            ContractManifest manifest,
            JToken? debugInfo = null)
        {
            ArgumentNullException.ThrowIfNull(nef);
            ArgumentNullException.ThrowIfNull(manifest);
            return new SecurityAnalysisContext(nef, manifest, debugInfo);
        }

        public static SecurityAnalysisContext Create(CompilationContext compilationContext, string folder = "")
        {
            ArgumentNullException.ThrowIfNull(compilationContext);
            if (!compilationContext.Success)
                throw new InvalidOperationException("Cannot create a SecurityAnalysisContext from a failed CompilationContext.");

            (NefFile nef, ContractManifest manifest, JObject debugInfo) = compilationContext.CreateResults(folder);
            return new SecurityAnalysisContext(nef, manifest, debugInfo);
        }

        internal static NeoDebugInfo? TryParseDebugInfo(JToken? debugInfo)
        {
            if (debugInfo is not JObject jObj)
                return null;

            try
            {
                return NeoDebugInfo.FromDebugInfoJson(jObj);
            }
            catch
            {
                // Fallback to address-only warnings if debug info parsing fails
                return null;
            }
        }

        private (HashSet<int> Offsets, int[] SortedOffsets) ComputeMethodOffsets()
        {
            HashSet<int> methodStartOffsets = Manifest.Abi.Methods.Select(m => m.Offset).ToHashSet();
            foreach ((int addr, VM.Instruction instruction) in Instructions)
            {
                if (instruction.OpCode is not (OpCode.CALL or OpCode.CALL_L))
                    continue;

                int target = ControlFlow.JumpTarget.ComputeJumpTarget(addr, instruction);
                if (target >= 0)
                    methodStartOffsets.Add(target);
            }

            int[] sortedOffsets = methodStartOffsets.OrderBy(o => o).ToArray();
            return (methodStartOffsets, sortedOffsets);
        }

        private Dictionary<int, int> BuildInstructionIndex()
        {
            (int addr, VM.Instruction instruction)[] instructions = Instructions;
            Dictionary<int, int> indexByAddress = new(instructions.Length);
            for (int i = 0; i < instructions.Length; i++)
                indexByAddress.Add(instructions[i].addr, i);
            return indexByAddress;
        }

        private (int addr, VM.Instruction instruction)[] ComputeReachableInstructions()
        {
            Dictionary<int, BranchType> coveredMap = BasicBlocks.coverage.coveredMap;
            (int addr, VM.Instruction instruction)[] instructions = Instructions;
            List<(int addr, VM.Instruction instruction)> reachable = new(instructions.Length);
            foreach ((int addr, VM.Instruction instruction) item in instructions)
            {
                if (item.instruction.OpCode != OpCode.NOP
                    && coveredMap.TryGetValue(item.addr, out BranchType branchType)
                    && branchType != BranchType.UNCOVERED)
                {
                    reachable.Add(item);
                }
            }

            return reachable.ToArray();
        }
    }
}
