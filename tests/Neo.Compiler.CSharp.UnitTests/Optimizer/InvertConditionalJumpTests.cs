// Copyright (C) 2015-2026 The Neo Project.
//
// InvertConditionalJumpTests.cs file belongs to the neo project and is free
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
public class InvertConditionalJumpTests
{
    private static readonly Dictionary<OpCode, OpCode> Inverted = new()
    {
        [OpCode.JMPIF] = OpCode.JMPIFNOT,
        [OpCode.JMPIFNOT] = OpCode.JMPIF,
        [OpCode.JMPIF_L] = OpCode.JMPIFNOT_L,
        [OpCode.JMPIFNOT_L] = OpCode.JMPIF_L
    };

    [TestMethod]
    public void InvertsConditionalOverJumpAndPreservesBothPaths()
    {
        foreach ((OpCode conditional, OpCode inverted) in Inverted)
        {
            foreach (bool longJump in new[] { false, true })
            {
                foreach (bool condition in new[] { false, true })
                {
                    byte[] script = ConditionalOverJump(conditional, longJump, condition);
                    var graph = Parse(script);
                    graph.InvertConditionalJumpsOverUnconditionalJumps();

                    var (nef, _, _) = graph.Emit(compressJumps: false);
                    byte[] rewritten = nef.Script.AsMemory().ToArray();
                    CollectionAssert.AreEqual(new[] { condition ? OpCode.PUSHT : OpCode.PUSHF, inverted, OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET }, OpCodes(rewritten));
                    Assert.AreEqual(script.Length - (longJump ? 5 : 2), rewritten.Length);
                    AssertExecutionMatches(script, rewritten);
                    Assert.AreSequenceEqual(rewritten, Rewrite(rewritten));
                }
            }
        }
    }

    [TestMethod]
    public void KeepsJumpThatHasAnExternalBranchTarget()
    {
        // JMP at address 1 targets the JMP at address 6 in the candidate
        // conditional-over-jump pattern. Removing that JMP would require
        // retargeting the first branch.
        byte[] script =
        [
            (byte)OpCode.PUSH1,
            (byte)OpCode.JMP, 5,
            (byte)OpCode.PUSHT,
            (byte)OpCode.JMPIF, 4,
            (byte)OpCode.JMP, 4,
            (byte)OpCode.PUSH3, (byte)OpCode.RET,
            (byte)OpCode.PUSH4, (byte)OpCode.RET
        ];
        Assert.AreSequenceEqual(script, Rewrite(script));
        AssertExecutionMatches(script, script);
    }

    [TestMethod]
    public void KeepsJumpReferencedByPushA()
    {
        // PUSHA at address 1 materializes a Pointer to the JMP at address 8.
        byte[] script =
        [
            (byte)OpCode.PUSHT,
            (byte)OpCode.PUSHA, 7, 0, 0, 0,
            (byte)OpCode.JMPIF, 4,
            (byte)OpCode.JMP, 4,
            (byte)OpCode.PUSH3, (byte)OpCode.RET,
            (byte)OpCode.PUSH4, (byte)OpCode.RET
        ];
        Assert.AreSequenceEqual(script, Rewrite(script));
    }

    [TestMethod]
    public void KeepsJumpThatIsAnAbiMethodEntry()
    {
        byte[] script =
        [
            (byte)OpCode.PUSHT,
            (byte)OpCode.JMPIF, 4,
            (byte)OpCode.JMP, 4,
            (byte)OpCode.PUSH3, (byte)OpCode.RET,
            (byte)OpCode.PUSH4, (byte)OpCode.RET
        ];
        var graph = Parse(script, 0, 2);
        graph.InvertConditionalJumpsOverUnconditionalJumps();
        Assert.AreSequenceEqual(OpCodes(script), graph.Instructions.Select(static i => i.OpCode));
    }

    [TestMethod]
    public void KeepsPatternsInScriptsWithExceptionHandlers()
    {
        // TRY at address 0 protects the PUSHT/JMPIF/JMP sequence. Patching
        // exception-aware control flow needs a separate, scope-aware change.
        byte[] script =
        [
            (byte)OpCode.TRY, 12, 0,
            (byte)OpCode.PUSHT,
            (byte)OpCode.JMPIFNOT, 4,
            (byte)OpCode.JMP, 4,
            (byte)OpCode.PUSH3, (byte)OpCode.RET,
            (byte)OpCode.PUSH4, (byte)OpCode.RET,
            (byte)OpCode.DROP, (byte)OpCode.RET
        ];
        var graph = Parse(script);
        graph.InvertConditionalJumpsOverUnconditionalJumps();
        Assert.AreSequenceEqual(OpCodes(script), graph.Instructions.Select(static i => i.OpCode));
    }

    [TestMethod]
    public void ControlFlowPassRunsTheRewrite()
    {
        byte[] script =
        [
            (byte)OpCode.INITSLOT, 0, 1,
            (byte)OpCode.LDARG0,
            (byte)OpCode.JMPIF, 7,
            (byte)OpCode.JMP_L, 7, 0, 0, 0,
            (byte)OpCode.PUSH3, (byte)OpCode.RET,
            (byte)OpCode.PUSH4, (byte)OpCode.RET
        ];
        var nef = new NefFile { Compiler = "test", Source = "test.cs", Tokens = [], Script = script };
        (nef, _, _) = Strategies.ApplyControlFlow(nef, Manifest(), null);
        CollectionAssert.AreEqual(new[] { OpCode.INITSLOT, OpCode.LDARG0, OpCode.JMPIFNOT, OpCode.PUSH3, OpCode.RET, OpCode.PUSH4, OpCode.RET }, OpCodes(nef.Script.AsMemory().ToArray()));
    }

    [TestMethod]
    public void RelocatesMethodEntriesAfterTheRemovedJump()
    {
        byte[] script = ConditionalOverJump(OpCode.JMPIF, longJump: false, condition: true);
        var graph = Parse(script, 0, 7);
        graph.InvertConditionalJumpsOverUnconditionalJumps();

        var (_, manifest, _) = graph.Emit();
        Assert.AreEqual(0, manifest.Abi.Methods[0].Offset);
        Assert.AreEqual(5, manifest.Abi.Methods[1].Offset);
    }

    [TestMethod]
    public void WidensShortConditionalWhenItsNewTargetExceedsSignedByteRange()
    {
        // The original short JMPIF reaches T. The following JMP_L reaches U
        // beyond the short range. Removing it moves the inverse conditional's
        // target from a displacement of 127 bytes to 128 bytes when 124 NOPs
        // separate T from U, so only that case needs a long conditional.
        foreach ((int gap, OpCode expected) in new[] { (123, OpCode.JMPIFNOT), (124, OpCode.JMPIFNOT_L) })
        {
            List<byte> script =
            [
                (byte)OpCode.PUSHF,
                (byte)OpCode.JMPIF, 7,
                (byte)OpCode.JMP_L, .. BitConverter.GetBytes(7 + gap),
                (byte)OpCode.PUSH3, (byte)OpCode.RET,
                .. Enumerable.Repeat((byte)OpCode.NOP, gap),
                (byte)OpCode.PUSH4, (byte)OpCode.RET
            ];
            var graph = Parse(script.ToArray());
            graph.InvertConditionalJumpsOverUnconditionalJumps();

            var (nef, _, _) = graph.Emit();
            byte[] rewritten = nef.Script.AsMemory().ToArray();
            Assert.AreEqual(expected, OpCodes(rewritten)[1]);
            AssertExecutionMatches(script.ToArray(), rewritten);
        }
    }

    private static byte[] ConditionalOverJump(OpCode conditional, bool longJump, bool condition)
    {
        List<byte> script = [(byte)(condition ? OpCode.PUSHT : OpCode.PUSHF)];
        int conditionalAddress = script.Count;
        int jumpAddress = conditionalAddress + (conditional is OpCode.JMPIF_L or OpCode.JMPIFNOT_L ? 5 : 2);
        int jumpSize = longJump ? 5 : 2;
        int branchTarget = jumpAddress + jumpSize;
        int endTarget = branchTarget + 2;
        script.Add((byte)conditional);
        script.AddRange(Operand(branchTarget - conditionalAddress, conditional is OpCode.JMPIF_L or OpCode.JMPIFNOT_L));
        script.Add((byte)(longJump ? OpCode.JMP_L : OpCode.JMP));
        script.AddRange(Operand(endTarget - jumpAddress, longJump));
        script.AddRange([(byte)OpCode.PUSH3, (byte)OpCode.RET, (byte)OpCode.PUSH4, (byte)OpCode.RET]);
        return script.ToArray();
    }

    private static byte[] Operand(int value, bool longForm) => BitConverter.GetBytes(value)[..(longForm ? sizeof(int) : sizeof(sbyte))];

    private static byte[] Rewrite(byte[] script)
    {
        var graph = Parse(script);
        graph.InvertConditionalJumpsOverUnconditionalJumps();
        return graph.Emit(false).Item1.Script.AsMemory().ToArray();
    }

    private static ScriptGraph Parse(byte[] script, params int[] entries)
    {
        var nef = new NefFile { Compiler = "test", Source = "test.cs", Tokens = [], Script = script };
        ContractManifest manifest = Manifest(entries);
        return ScriptGraph.Parse(nef, manifest);
    }

    private static ContractManifest Manifest(params int[] entries)
    {
        return new ContractManifest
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
    }

    private static OpCode[] OpCodes(byte[] script) =>
        new Script(script, true).EnumerateInstructions().Select(static p => p.instruction.OpCode).ToArray();

    private static void AssertExecutionMatches(byte[] original, byte[] rewritten)
    {
        var expected = Run(original);
        var actual = Run(rewritten);
        Assert.AreEqual(expected.State, actual.State);
        Assert.AreSequenceEqual(expected.Stack, actual.Stack);
    }

    private static (VMState State, string[] Stack) Run(byte[] script)
    {
        using ExecutionEngine engine = new();
        engine.LoadScript(new Script(script, true));
        VMState state = engine.Execute();
        return (state, engine.ResultStack.Select(static item => $"{item.Type}:{item}").ToArray());
    }
}
