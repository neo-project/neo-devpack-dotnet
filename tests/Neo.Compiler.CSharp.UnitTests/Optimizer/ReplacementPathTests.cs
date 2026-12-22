// Copyright (C) 2015-2026 The Neo Project.
//
// ReplacementPathTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class ReplacementPathTests
{
    public TestContext TestContext { get; set; } = null!;

    private static byte[] Chain(int count) => Enumerable.Repeat(new byte[] { (byte)OpCode.JMP, 2 }, count)
        .SelectMany(pair => pair).ToArray();

    [TestMethod]
    public void RemovingAdjacentJumpsScalesWithInputLength()
    {
        long Measure(int count)
        {
            var graph = Parse([.. Chain(count), .. Bytes(OpCode.PUSH7, OpCode.RET)]);
            long start = GC.GetAllocatedBytesForCurrentThread();
            graph.RemoveJumpsToNextInstruction();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            var output = graph.Emit().Item1.Script.AsMemory().ToArray();
            Assert.AreSequenceEqual(Bytes(OpCode.PUSH7, OpCode.RET), output);
            TestContext.WriteLine($"METRIC Chain {count} allocated {allocated} bytes");
            return allocated;
        }

        Measure(16);
        long small = Measure(256);
        long large = Measure(1024);
        // Four times the input should not allocate a fresh visited set for
        // every suffix of the same path. Allow room for collection growth.
        Assert.IsTrue(large < small * 8, $"Allocated {large} bytes vs {small} bytes");
    }

    [TestMethod]
    public void BranchesAndAbiOffsetsFollowTheSameDeletedSuffix()
    {
        byte[] script = [(byte)OpCode.PUSHT, (byte)OpCode.JMPIF, 10, .. Chain(12),
            .. Bytes(OpCode.PUSH7, OpCode.RET)];
        var graph = Parse(script, 0, 3, 17);
        graph.RemoveJumpsToNextInstruction();
        var (nef, manifest, _) = graph.Emit();
        var output = nef.Script.AsMemory().ToArray();
        byte[] expected = [(byte)OpCode.PUSHT, (byte)OpCode.JMPIF, 2, .. Bytes(OpCode.PUSH7, OpCode.RET)];
        Assert.AreSequenceEqual(expected, output);
        Assert.AreSequenceEqual(new[] { 0, 3, 3 }, manifest.Abi.Methods.Select(m => m.Offset).ToArray());
        Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
        Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
    }

    [TestMethod]
    public void ExceptionTargetsAndPointersResolveToLiveInstructions()
    {
        byte[] script = [(byte)OpCode.TRY, 7, 15, .. Chain(4), (byte)OpCode.DROP,
            (byte)OpCode.ENDTRY, 8, (byte)OpCode.NOP, .. Chain(2), (byte)OpCode.ENDFINALLY, (byte)OpCode.RET];
        var graph = Parse(script);
        graph.RemoveJumpsToNextInstruction();
        var output = graph.Emit().Item1.Script.AsMemory().ToArray();
        byte[] expected = [(byte)OpCode.TRY, 3, 7, (byte)OpCode.DROP, (byte)OpCode.ENDTRY, 4,
            (byte)OpCode.NOP, (byte)OpCode.ENDFINALLY, (byte)OpCode.RET];
        Assert.AreSequenceEqual(expected, output);

        byte[] pointer = [(byte)OpCode.PUSHA, 10, 0, 0, 0, (byte)OpCode.DROP,
            .. Chain(8), .. Bytes(OpCode.PUSH1, OpCode.RET)];
        graph = Parse(pointer);
        graph.RemoveJumpsToNextInstruction();
        output = graph.Emit().Item1.Script.AsMemory().ToArray();
        Assert.AreEqual(6, BitConverter.ToInt32(output, 1));
        Assert.AreSequenceEqual(Run(pointer).Stack, Run(output).Stack);
    }

    [TestMethod]
    public void IndependentPathsKeepDistinctDestinationsAcrossPasses()
    {
        foreach (var condition in new[] { OpCode.PUSHT, OpCode.PUSHF })
        {
            byte[] script = [(byte)condition, (byte)OpCode.JMPIF, 12, .. Chain(4),
                .. Bytes(OpCode.PUSH1, OpCode.RET), .. Chain(6), .. Bytes(OpCode.PUSH2, OpCode.RET)];
            var graph = Parse(script);
            graph.RemoveJumpsToNextInstruction();
            graph.ApplyConstantConditionalJumps();
            graph.RemoveUnreachable();
            var output = graph.Emit().Item1.Script.AsMemory().ToArray();
            Assert.AreSequenceEqual(Run(script).Stack, Run(output).Stack);
            Assert.AreSequenceEqual(new[] { condition == OpCode.PUSHT ? "Integer:2" : "Integer:1" }, Run(output).Stack);
        }
    }

    [TestMethod]
    public void OnlyPathsEndingAtLiveInstructionsAreCompressed()
    {
        var code = Parse([.. Chain(4), (byte)OpCode.RET]).Instructions;
        var (a, b, c, d, end) = (code[0], code[1], code[2], code[3], code[4]);
        HashSet<Neo.VM.Instruction> live = [end];
        Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> map = new()
        {
            [a] = b,
            [b] = c,
            [c] = d,
            [end] = a
        };
        Assert.AreSame(end, ScriptGraph.ResolveReplacement(end, live, map));
        Assert.AreSame(d, ScriptGraph.ResolveReplacement(d, live, map));
        Assert.AreSame(d, ScriptGraph.ResolveReplacement(a, live, map));
        Assert.AreSame(b, map[a]);
        Assert.AreSame(c, map[b]);

        map[d] = end;
        Assert.AreSame(end, ScriptGraph.ResolveReplacement(a, live, map));
        foreach (var start in new[] { a, b, c, d })
        {
            Assert.AreSame(end, map[start]);
            Assert.AreSame(end, ScriptGraph.ResolveReplacement(start, live, map));
        }
        Assert.AreSame(a, map[end]);
    }

    [TestMethod]
    public void CyclesKeepTheFirstRepeatedInstructionForEachEntry()
    {
        var code = Parse([.. Chain(4), (byte)OpCode.RET]).Instructions;
        var (a, b, c, d) = (code[0], code[1], code[2], code[3]);
        Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> map = new()
        {
            [a] = b,
            [b] = c,
            [c] = b,
            [d] = d
        };
        Assert.AreSame(b, ScriptGraph.ResolveReplacement(a, [], map));
        Assert.AreSame(b, ScriptGraph.ResolveReplacement(b, [], map));
        Assert.AreSame(c, ScriptGraph.ResolveReplacement(c, [], map));
        Assert.AreSame(d, ScriptGraph.ResolveReplacement(d, [], map));
        Assert.AreSame(b, map[a]);
        Assert.AreSame(c, map[b]);
        Assert.AreSame(b, map[c]);
        Assert.AreSame(d, map[d]);
    }

    [TestMethod]
    public void ThreadingSharedJumpSuffixesScalesWithInputLength()
    {
        long Measure(int count)
        {
            var graph = Parse([.. Chain(count), .. Bytes(OpCode.PUSH7, OpCode.RET)]);
            long start = GC.GetAllocatedBytesForCurrentThread();
            graph.NormalizeJumps(false, false);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            var output = graph.Emit().Item1.Script.AsMemory().ToArray();
            var emitted = new Script(output, true);
            int offset = 0;
            for (int i = 0; i < count; i++)
            {
                var jump = emitted.GetInstruction(offset);
                int delta = jump.OpCode == OpCode.JMP_L ? jump.TokenI32 : jump.TokenI8;
                Assert.AreEqual(output.Length - 2, offset + delta);
                offset += jump.Size;
            }
            Assert.AreSequenceEqual(new[] { "Integer:7" }, Run(output).Stack);
            TestContext.WriteLine($"METRIC Thread {count} allocated {allocated} bytes");
            return allocated;
        }

        Measure(16);
        long small = Measure(256);
        long large = Measure(1024);
        Assert.IsTrue(large < small * 8, $"Allocated {large} bytes vs {small} bytes");
    }

    [TestMethod]
    [Timeout(5000)]
    public void ThreadingPreservesCyclesAndTheirIncomingEdges()
    {
        // A three-node cycle has no terminal instruction. Redirecting each
        // edge to the previous node would reverse it on every iteration.
        byte[] script = [(byte)OpCode.PUSHA, 10, 0, 0, 0, (byte)OpCode.DROP,
            (byte)OpCode.PUSHT, (byte)OpCode.JMPIF, 5, (byte)OpCode.RET,
            .. Chain(3), (byte)OpCode.JMP, 252, (byte)OpCode.JMP, 0, (byte)OpCode.RET];
        var graph = Parse(script);
        graph.NormalizeJumps(false, false);
        Assert.AreSequenceEqual(script, graph.Emit().Item1.Script.AsMemory().ToArray());
        graph.NormalizeJumps(false, false);
        Assert.AreSequenceEqual(script, graph.Emit().Item1.Script.AsMemory().ToArray());
    }

    [TestMethod]
    public void BackwardEdgesReuseAnAlreadyResolvedSuffix()
    {
        byte[] script = [.. Chain(2), .. Bytes(OpCode.PUSH7, OpCode.RET),
            (byte)OpCode.JMP, 252, (byte)OpCode.JMP, 254, (byte)OpCode.RET];
        var graph = Parse(script);
        graph.NormalizeJumps(false, false);
        byte[] expected = [(byte)OpCode.JMP, 4, (byte)OpCode.JMP, 2, .. Bytes(OpCode.PUSH7, OpCode.RET),
            (byte)OpCode.JMP, 254, (byte)OpCode.JMP, 252, (byte)OpCode.RET];
        Assert.AreSequenceEqual(expected, graph.Emit().Item1.Script.AsMemory().ToArray());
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

    private static (VMState State, string[] Stack) Run(byte[] script)
    {
        using ExecutionEngine engine = new();
        engine.LoadScript(new Script(script, true));
        var state = engine.Execute();
        return (state, engine.ResultStack.Select(item => item.Type + ":" + item.GetInteger()).ToArray());
    }

    private static byte[] Bytes(params OpCode[] ops) => ops.Select(op => (byte)op).ToArray();
}
