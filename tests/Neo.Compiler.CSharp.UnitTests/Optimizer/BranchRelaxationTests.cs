// Copyright (C) 2015-2026 The Neo Project.
//
// BranchRelaxationTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.Optimizer;
using Neo.Optimizer;
using CompilerInstruction = Neo.Compiler.Instruction;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class BranchRelaxationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void CrossingBranchesCanRequireSimultaneousShortening()
    {
        // Long sources at 0, 5 and 131. No branch fits by shrinking itself.
        byte[] script = [(byte)OpCode.JMPIF_L, 136, 0, 0, 0, (byte)OpCode.JMPIF_L, 131, 0, 0, 0,
            .. Enumerable.Repeat((byte)OpCode.NOP, 121), (byte)OpCode.JMPIF_L, 125, 255, 255, 255,
            (byte)OpCode.RET];
        var graph = Parse(script, 0, 136);
        var (nef, manifest, _) = graph.Emit();
        TestContext.WriteLine($"METRIC Crossing branches {script.Length} -> {nef.Script.Length}");
        Assert.AreEqual(128, nef.Script.Length);
        Assert.AreEqual(127, manifest.Abi.Methods[1].Offset);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        Assert.AreEqual(127, (int)nef.Script.GetInstruction(0).TokenI8);
        Assert.AreEqual(125, (int)nef.Script.GetInstruction(2).TokenI8);
        Assert.AreEqual(-125, (int)nef.Script.GetInstruction(125).TokenI8);
        Assert.AreSequenceEqual(script, Parse(script).Emit(compressJumps: false).Item1.Script.AsMemory().ToArray());

        List<CompilerInstruction> code = [new() { OpCode = OpCode.JMPIF_L }, new() { OpCode = OpCode.JMPIF_L }];
        code.AddRange(Enumerable.Range(0, 121).Select(_ => new CompilerInstruction { OpCode = OpCode.NOP }));
        code.Add(new CompilerInstruction { OpCode = OpCode.JMPIF_L });
        code.Add(new CompilerInstruction { OpCode = OpCode.RET });
        code[0].Target = code[1].Target = new JumpTarget { Instruction = code[^1] };
        code[^2].Target = new JumpTarget { Instruction = code[0] };
        code.RebuildOffsets();
        BasicOptimizer.CompressJumps(code);
        code.RebuildOperands();
        Assert.AreEqual(127, code[^1].Offset);
        Assert.IsTrue(code.Where(i => i.Target is not null).All(i => i.OpCode == OpCode.JMPIF));
        BasicOptimizer.CompressJumps(code);
        Assert.AreEqual(127, code[^1].Offset);
    }

    [TestMethod]
    public void ExhaustiveWidthsAgreeWithSmallestValidLayout()
    {
        var random = new Random(7301);
        const int count = 16;
        const int candidates = 6;
        for (int sample = 0; sample < 2048; sample++)
        {
            var sizes = Enumerable.Range(0, count).Select(_ => random.Next(1, 41)).ToArray();
            var branches = Enumerable.Range(0, count).OrderBy(_ => random.Next()).Take(candidates).Order()
                .Select(i => new BranchRelaxation.Branch(i, random.Next(count),
                    random.Next(3) == 0 ? random.Next(count) : -1)).ToList();

            int[] trial = (int[])sizes.Clone();
            int[] offsets = new int[count + 1];
            int minimum = int.MaxValue;
            for (int mask = 0; mask < 1 << candidates; mask++)
            {
                for (int k = 0; k < candidates; k++)
                {
                    var branch = branches[k];
                    bool wide = (mask & (1 << k)) != 0;
                    trial[branch.Source] = branch.Second < 0 ? (wide ? 5 : 2) : (wide ? 9 : 3);
                }
                minimum = Math.Min(minimum, ValidLength(trial));
            }
            BranchRelaxation.Solve(sizes, branches);
            Assert.AreEqual(minimum, ValidLength(sizes), $"Layout {sample}");

            int ValidLength(int[] widths)
            {
                for (int k = 0; k < count; k++) offsets[k + 1] = offsets[k] + widths[k];
                foreach (var branch in branches)
                {
                    if (widths[branch.Source] > 3) continue;
                    if (offsets[branch.Target] - offsets[branch.Source] is < -128 or > 127 ||
                        (branch.Second >= 0 && offsets[branch.Second] - offsets[branch.Source] is < -128 or > 127))
                        return int.MaxValue;
                }
                return offsets[count];
            }
        }
    }

    [TestMethod]
    public void BothHandlerOffsetsAndSignedBoundariesAreRespected()
    {
        foreach (int padding in new[] { 124, 125 })
        {
            byte[] script = [(byte)OpCode.TRY_L, 9, 0, 0, 0, (byte)(9 + padding), 0, 0, 0,
                .. Enumerable.Repeat((byte)OpCode.NOP, padding), (byte)OpCode.RET];
            var result = Parse(script).Emit().Item1.Script;
            Assert.AreEqual(padding == 124 ? OpCode.TRY : OpCode.TRY_L, result.GetInstruction(0).OpCode);
            Assert.AreEqual(padding == 124 ? 128 : 135, result.Length);
            byte[] encoded = result.AsMemory().ToArray();
            Assert.AreSequenceEqual(encoded, Parse(encoded).Emit().Item1.Script.AsMemory().ToArray());
        }

        foreach (int distance in new[] { 128, 129 })
        {
            byte[] script = [.. Enumerable.Repeat((byte)OpCode.NOP, distance),
                (byte)OpCode.JMP_L, (byte)(256 - distance), 255, 255, 255];
            Assert.AreEqual(distance == 128 ? OpCode.JMP : OpCode.JMP_L,
                Parse(script).Emit().Item1.Script.GetInstruction(distance).OpCode);
        }
    }

    [TestMethod]
    public void ReencodedCallsAndBranchesExecuteTheSamePath()
    {
        byte[] script = [(byte)OpCode.CALL_L, 13, 0, 0, 0, (byte)OpCode.JMPIF_L, 7, 0, 0, 0,
            (byte)OpCode.PUSH0, (byte)OpCode.RET, (byte)OpCode.RET, (byte)OpCode.PUSH1, (byte)OpCode.RET];
        var result = Parse(script).Emit().Item1.Script;
        Assert.AreEqual(OpCode.CALL, result.GetInstruction(0).OpCode);
        Assert.AreEqual(OpCode.JMPIF, result.GetInstruction(2).OpCode);
        foreach (var bytes in new[] { script, result.AsMemory().ToArray() })
        {
            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(bytes, true));
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(0, engine.ResultStack.Count);
        }
    }

    [TestMethod]
    public void AbsentHandlerKeepsItsZeroOffset()
    {
        foreach (bool hasCatch in new[] { true, false })
        {
            var handler = new CompilerInstruction { OpCode = OpCode.RET };
            var entry = new CompilerInstruction
            {
                OpCode = OpCode.TRY_L,
                Target = new JumpTarget { Instruction = hasCatch ? handler : null },
                Target2 = new JumpTarget { Instruction = hasCatch ? null : handler }
            };
            List<CompilerInstruction> code = [entry, handler];
            code.RebuildOffsets();
            BasicOptimizer.CompressJumps(code);
            code.RebuildOperands();
            Assert.AreEqual(OpCode.TRY, entry.OpCode);
            Assert.AreSequenceEqual(hasCatch ? new byte[] { 3, 0 } : new byte[] { 0, 3 }, entry.Operand!);
        }
    }

    [TestMethod]
    public void DisabledCompressionStillWidensInvalidatedDisplacements()
    {
        // Threading the short jump at 3 to offset 133 requires a long
        // encoding. Its growth pushes the catch handler past +127.
        byte[] script = [(byte)OpCode.TRY, 127, 0, (byte)OpCode.JMP, 2,
            (byte)OpCode.JMP_L, 128, 0, 0, 0, .. Enumerable.Repeat((byte)OpCode.NOP, 117),
            (byte)OpCode.DROP, (byte)OpCode.JMP_L, 5, 0, 0, 0, (byte)OpCode.RET];
        var graph = Parse(script, 0, 133);
        Assert.AreSequenceEqual(script, graph.Emit(false).Item1.Script.AsMemory().ToArray());
        graph.NormalizeJumps(false, false);
        var (nef, manifest, _) = graph.Emit(false);
        var output = nef.Script;
        Assert.AreEqual(OpCode.TRY_L, output.GetInstruction(0).OpCode);
        Assert.AreEqual(136, output.GetInstruction(0).TokenI32);
        Assert.AreEqual(OpCode.DROP, output.GetInstruction(136).OpCode);
        Assert.AreEqual(OpCode.JMP_L, output.GetInstruction(9).OpCode);
        Assert.AreEqual(142, 9 + output.GetInstruction(9).TokenI32);
        Assert.AreEqual(142, manifest.Abi.Methods[1].Offset);
        // The original near long jump must remain long when compression is off.
        Assert.AreEqual(OpCode.JMP_L, output.GetInstruction(137).OpCode);
        Assert.AreEqual(5, output.GetInstruction(137).TokenI32);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
        Assert.AreSequenceEqual(output.AsMemory().ToArray(), graph.Emit(false).Item1.Script.AsMemory().ToArray());
    }

    private static ScriptGraph Parse(byte[] script, params int[] entries)
    {
        var nef = new NefFile { Compiler = "test", Source = "test.cs", Tokens = [], Script = script };
        var manifest = new ContractManifest
        {
            Name = "Test",
            Groups = [],
            SupportedStandards = [],
            Permissions = [],
            Trusts = WildcardContainer<ContractPermissionDescriptor>.Create(),
            Abi = new ContractAbi
            {
                Methods = (entries.Length == 0 ? new[] { 0 } : entries).Select(offset =>
                    new ContractMethodDescriptor
                    {
                        Name = $"method{offset}",
                        Offset = offset,
                        Parameters = [],
                        ReturnType = ContractParameterType.Any
                    }).ToArray(),
                Events = []
            }
        };
        return ScriptGraph.Parse(nef, manifest);
    }
}
