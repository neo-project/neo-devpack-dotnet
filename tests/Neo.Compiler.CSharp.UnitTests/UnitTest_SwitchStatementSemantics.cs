using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler;
using Neo.Compiler.CSharp.UnitTests.Syntax;
using Neo.VM;
using System;
using System.IO;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_SwitchStatementSemantics
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Switch_DefaultFirst_EvaluatesCasesBeforeDefaultJump(bool useMir)
    {
        const string source = @"using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main(int x)
    {
        switch (x)
        {
            default:
                return 99;
            case 1:
                return 1;
        }
    }
}";

        var options = TestHelper.CreateDefaultOptions();
        options.UseNeoIr = false;
        options.UseMir = useMir;
        options.EmitMirDump = useMir;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        if (useMir)
        {
            StringAssert.Contains(context.DumpMir(), "fn Main(");
        }
        else
        {
            var methodBlock = ExtractMethodBlock(context.CreateAssembly(), "Contract.Main(int)");
            var instructionLines = methodBlock
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(line => line.Contains(':'))
                .ToArray();

            var stlocIndex = Array.FindIndex(instructionLines, line => line.Contains("STLOC 0", StringComparison.Ordinal));
            Assert.IsTrue(stlocIndex >= 0, "Expected switch method to store governing expression in local slot.");
            Assert.IsTrue(stlocIndex + 1 < instructionLines.Length, "Expected instructions after the switch value storage.");
            StringAssert.Contains(instructionLines[stlocIndex + 1], "LDLOC 0", "Switch should begin case evaluation before emitting default fallback jump.");
        }

        // NeoIR can remove the temporary. Check both the case and the default on the VM.
        context.OptimizeIr();
        var nef = context.CreateExecutable();
        var entry = context.CreateManifest().Abi.GetMethod("main", 1)!.Offset;
        foreach (int value in new[] { 0, 1, 2 })
        {
            using var engine = new ExecutionEngine();
            engine.LoadScript(nef.Script, initialPosition: entry);
            engine.Push(value);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(value == 1 ? 1 : 99, (int)engine.ResultStack.Peek().GetInteger());
        }
    }

    private static string ExtractMethodBlock(string assembly, string methodSignature)
    {
        var normalized = assembly.Replace("\r\n", "\n", StringComparison.Ordinal);
        var marker = $"// {methodSignature}";
        var start = normalized.IndexOf(marker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Method section '{methodSignature}' was not found in generated assembly.\n{assembly}");

        var next = normalized.IndexOf("\n// ", start + marker.Length, StringComparison.Ordinal);
        if (next < 0) next = normalized.Length;

        return normalized[start..next];
    }
}
