using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.ControlFlow;
using Neo.Optimizer;
using Neo.VM;
using System;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_JumpEncoding
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void SmallConditional_UsesShortJumpEncoding_EvenWithoutOptimizations(CompilationOptions.OptimizationType mode, bool useMir)
    {
        const string source = @"using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main(int x)
    {
        if (x > 0)
            return 1;
        return 2;
    }
}";

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = mode;
        options.UseMir = useMir;
        options.EmitMirDump = useMir;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        if (useMir)
            StringAssert.Contains(context.DumpMir(), "fn Main(");

        var opcodes = ((Script)context.CreateExecutable().Script)
            .EnumerateInstructions()
            .Select(tuple => tuple.instruction.OpCode)
            .ToArray();

        // MIR can fuse the comparison into the conditional branch.
        Assert.IsTrue(opcodes.Any(OpCodeTypes.conditionalJump.Contains), "Expected a short conditional branch.");
        Assert.IsFalse(opcodes.Any(OpCodeTypes.conditionalJump_L.Contains), "Unexpected long conditional branch.");
        CollectionAssert.DoesNotContain(opcodes, OpCode.JMP_L);
    }
}
