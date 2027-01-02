using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Optimizer;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_OptimizedScriptBuilder
{
    [TestMethod]
    public void EnumerateInstructions_PreservesDistinctKeysForRepeatedOperandlessInstructions()
    {
        var script = new Script(new byte[] { (byte)OpCode.NOP, (byte)OpCode.NOP, (byte)OpCode.RET });
        var addresses = script.EnumerateInstructions().ToDictionary(item => item.instruction, item => item.address);

        CollectionAssert.AreEquivalent(new[] { 0, 1 }, addresses.Where(pair => pair.Key.OpCode == OpCode.NOP)
            .Select(pair => pair.Value).ToArray());
    }

    [TestMethod]
    public void BuildScriptWithJumpTargets_RetargetsDeletedEndTryTargetToNextLiveInstruction()
    {
        Neo.VM.Instruction endTry = new Script(new byte[] { (byte)OpCode.ENDTRY_L, 0, 0, 0, 0 }).GetInstruction(0);
        Neo.VM.Instruction deletedTarget = new Script(new byte[] { (byte)OpCode.NOP }).GetInstruction(0);
        Neo.VM.Instruction liveTarget = new Script(new byte[] { (byte)OpCode.RET }).GetInstruction(0);

        OrderedDictionary simplifiedInstructionsToAddress = new()
        {
            { endTry, 0 },
            { liveTarget, endTry.Size }
        };

        Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> jumpSourceToTargets = new()
        {
            [endTry] = deletedTarget
        };

        Dictionary<int, Neo.VM.Instruction> oldAddressToInstruction = new()
        {
            [0] = endTry,
            [endTry.Size] = deletedTarget,
            [endTry.Size + deletedTarget.Size] = liveTarget
        };

        Script script = OptimizedScriptBuilder.BuildScriptWithJumpTargets(
            simplifiedInstructionsToAddress,
            jumpSourceToTargets,
            new Dictionary<Neo.VM.Instruction, (Neo.VM.Instruction, Neo.VM.Instruction)>(),
            oldAddressToInstruction);

        var rebuiltEndTry = script.GetInstruction(0);
        Assert.AreEqual(OpCode.ENDTRY_L, rebuiltEndTry.OpCode);
        Assert.AreEqual(endTry.Size, rebuiltEndTry.TokenI32);
    }

    [TestMethod]
    public void BuildScriptWithJumpTargets_SkipsDeletedInstructionsUntilNextLiveTarget()
    {
        Neo.VM.Instruction endTry = new Script(new byte[] { (byte)OpCode.ENDTRY_L, 0, 0, 0, 0 }).GetInstruction(0);
        Neo.VM.Instruction deletedTarget = new Script(new byte[] { (byte)OpCode.NOP }).GetInstruction(0);
        Neo.VM.Instruction deletedGap = ScriptGraph.CreateInstruction(OpCode.NOP);
        Neo.VM.Instruction liveTarget = new Script(new byte[] { (byte)OpCode.RET }).GetInstruction(0);

        OrderedDictionary simplifiedInstructionsToAddress = new()
        {
            { endTry, 0 },
            { liveTarget, endTry.Size }
        };

        Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> jumpSourceToTargets = new()
        {
            [endTry] = deletedTarget
        };

        Dictionary<int, Neo.VM.Instruction> oldAddressToInstruction = new()
        {
            [0] = endTry,
            [endTry.Size] = deletedTarget,
            [endTry.Size + deletedTarget.Size] = deletedGap,
            [endTry.Size + deletedTarget.Size + deletedGap.Size] = liveTarget
        };

        Script script = OptimizedScriptBuilder.BuildScriptWithJumpTargets(
            simplifiedInstructionsToAddress,
            jumpSourceToTargets,
            new Dictionary<Neo.VM.Instruction, (Neo.VM.Instruction, Neo.VM.Instruction)>(),
            oldAddressToInstruction);

        var rebuiltEndTry = script.GetInstruction(0);
        Assert.AreEqual(OpCode.ENDTRY_L, rebuiltEndTry.OpCode);
        Assert.AreEqual(endTry.Size, rebuiltEndTry.TokenI32);
    }

    [TestMethod]
    public void BuildScriptWithJumpTargets_FallsBackToNextLiveInstructionAfterSourceWhenTargetTailIsDeleted()
    {
        Neo.VM.Instruction endTry = new Script(new byte[] { (byte)OpCode.ENDTRY_L, 0, 0, 0, 0 }).GetInstruction(0);
        Neo.VM.Instruction liveTarget = new Script(new byte[] { (byte)OpCode.RET }).GetInstruction(0);
        Neo.VM.Instruction deletedTarget = new Script(new byte[] { (byte)OpCode.NOP }).GetInstruction(0);

        OrderedDictionary simplifiedInstructionsToAddress = new()
        {
            { endTry, 0 },
            { liveTarget, endTry.Size }
        };

        Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> jumpSourceToTargets = new()
        {
            [endTry] = deletedTarget
        };

        Dictionary<int, Neo.VM.Instruction> oldAddressToInstruction = new()
        {
            [0] = endTry,
            [endTry.Size] = liveTarget,
            [endTry.Size + liveTarget.Size] = deletedTarget
        };

        Script script = OptimizedScriptBuilder.BuildScriptWithJumpTargets(
            simplifiedInstructionsToAddress,
            jumpSourceToTargets,
            new Dictionary<Neo.VM.Instruction, (Neo.VM.Instruction, Neo.VM.Instruction)>(),
            oldAddressToInstruction);

        var rebuiltEndTry = script.GetInstruction(0);
        Assert.AreEqual(OpCode.ENDTRY_L, rebuiltEndTry.OpCode);
        Assert.AreEqual(endTry.Size, rebuiltEndTry.TokenI32);
    }

    [TestMethod]
    public void BuildScriptWithJumpTargets_ThrowsWhenDeletedEndTryTargetCannotBeResolvedWithoutOldMap()
    {
        Neo.VM.Instruction endTry = new Script(new byte[] { (byte)OpCode.ENDTRY_L, 0, 0, 0, 0 }).GetInstruction(0);
        Neo.VM.Instruction deletedTarget = new Script(new byte[] { (byte)OpCode.NOP }).GetInstruction(0);

        OrderedDictionary simplifiedInstructionsToAddress = new()
        {
            { endTry, 0 }
        };

        Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> jumpSourceToTargets = new()
        {
            [endTry] = deletedTarget
        };

        var ex = Assert.ThrowsExactly<BadScriptException>(() => OptimizedScriptBuilder.BuildScriptWithJumpTargets(
            simplifiedInstructionsToAddress,
            jumpSourceToTargets,
            new Dictionary<Neo.VM.Instruction, (Neo.VM.Instruction, Neo.VM.Instruction)>(),
            oldAddressToInstruction: null));

        StringAssert.Contains(ex.Message, "ENDTRY");
        StringAssert.Contains(ex.Message, "deleted");
    }

    [TestMethod]
    public void BuildScriptWithJumpTargets_ThrowsForDeletedTargetOnUnsupportedOpcode()
    {
        Neo.VM.Instruction jump = new Script(new byte[] { (byte)OpCode.JMP_L, 0, 0, 0, 0 }).GetInstruction(0);
        Neo.VM.Instruction deletedTarget = new Script(new byte[] { (byte)OpCode.NOP }).GetInstruction(0);

        OrderedDictionary simplifiedInstructionsToAddress = new()
        {
            { jump, 0 }
        };

        Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> jumpSourceToTargets = new()
        {
            [jump] = deletedTarget
        };

        Dictionary<int, Neo.VM.Instruction> oldAddressToInstruction = new()
        {
            [0] = jump,
            [jump.Size] = deletedTarget
        };

        var ex = Assert.ThrowsExactly<BadScriptException>(() => OptimizedScriptBuilder.BuildScriptWithJumpTargets(
            simplifiedInstructionsToAddress,
            jumpSourceToTargets,
            new Dictionary<Neo.VM.Instruction, (Neo.VM.Instruction, Neo.VM.Instruction)>(),
            oldAddressToInstruction));

        StringAssert.Contains(ex.Message, "JMP_L");
        StringAssert.Contains(ex.Message, "deleted");
    }

    [TestMethod]
    public void BuildScriptWithJumpTargets_ThrowsBadScriptForShortJumpOverflow()
    {
        Neo.VM.Instruction jump = new Script(new byte[] { (byte)OpCode.JMP, 0 }).GetInstruction(0);
        Neo.VM.Instruction target = new Script(new byte[] { (byte)OpCode.RET }).GetInstruction(0);
        var instructions = new OrderedDictionary { { jump, 0 } };
        for (int index = 0; index < 128; index++)
        {
            var filler = ScriptGraph.CreateInstruction(OpCode.NOP);
            instructions.Add(filler, jump.Size + index);
        }
        instructions.Add(target, 130);

        var ex = Assert.ThrowsExactly<BadScriptException>(() => OptimizedScriptBuilder.BuildScriptWithJumpTargets(
            instructions,
            new Dictionary<Neo.VM.Instruction, Neo.VM.Instruction> { [jump] = target },
            new Dictionary<Neo.VM.Instruction, (Neo.VM.Instruction, Neo.VM.Instruction)>()));

        StringAssert.Contains(ex.Message, "JMP");
        StringAssert.Contains(ex.Message, "delta=130");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void BuildScriptWithJumpTargets_ThrowsForShortTryOffsetOverflow(bool overflowCatch)
    {
        Neo.VM.Instruction tryInstruction = new Script(new byte[] { (byte)OpCode.TRY, 0, 0 }).GetInstruction(0);
        Neo.VM.Instruction nearTarget = ScriptGraph.CreateInstruction(OpCode.NOP);
        Neo.VM.Instruction farTarget = new Script(new byte[] { (byte)OpCode.RET }).GetInstruction(0);
        OrderedDictionary instructions = new() { { tryInstruction, 0 }, { nearTarget, tryInstruction.Size } };
        for (int index = 0; index < 127; index++)
            instructions.Add(ScriptGraph.CreateInstruction(OpCode.NOP), tryInstruction.Size + 1 + index);
        instructions.Add(farTarget, 131);

        var targets = overflowCatch ? (farTarget, nearTarget) : (nearTarget, farTarget);
        var ex = Assert.ThrowsExactly<BadScriptException>(() => OptimizedScriptBuilder.BuildScriptWithJumpTargets(
            instructions,
            new Dictionary<Neo.VM.Instruction, Neo.VM.Instruction>(),
            new Dictionary<Neo.VM.Instruction, (Neo.VM.Instruction, Neo.VM.Instruction)> { [tryInstruction] = targets }));

        StringAssert.Contains(ex.Message, "TRY");
        StringAssert.Contains(ex.Message, "131");
    }
}
