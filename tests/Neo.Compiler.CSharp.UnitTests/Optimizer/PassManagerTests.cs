// Copyright (C) 2015-2026 The Neo Project.
//
// PassManagerTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Json;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class PassManagerTests
{
    private static (NefFile Nef, ContractManifest Manifest, JObject Debug) Inputs()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.Basic;
        options.Debug = CompilationOptions.DebugType.Extended;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Contract : SmartContract
            {
                public static BigInteger Increment(BigInteger value) => value + 1;
                public static int Select(bool flag) => flag ? 4 : 9;
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        return context.CreateResults();
    }

    [TestMethod]
    public void AllMatchesCompilerAndPreservesInputs()
    {
        var (nef, manifest, debug) = Inputs();
        byte[] bytes = nef.ToArray();
        var metadata = manifest.ToJson().ToString();
        var symbols = debug.ToString();
        var report = PassManager.OptimizeWithReport(nef, manifest, debug);
        Assert.AreSequenceEqual(bytes, nef.ToArray());
        Assert.AreEqual(metadata, manifest.ToJson().ToString());
        Assert.AreEqual(symbols, debug.ToString());

        var expected = Neo.Optimizer.Optimizer.Optimize(nef, manifest, debug);
        Assert.AreSequenceEqual(expected.Item1.ToArray(), report.Nef.ToArray());
        Assert.AreEqual(expected.Item2.ToJson().ToString(), report.Manifest.ToJson().ToString());
        Assert.AreEqual(expected.Item3!.ToString(), report.DebugInfo!.ToString());
        Assert.AreEqual(report.Nef.Script.Length, report.Measurements[^1].OutputBytes);
        Assert.IsTrue(report.Measurements.All(step => step.Elapsed >= TimeSpan.Zero));
    }

    [TestMethod]
    public void AllSelectionsRunOnceInDependencyOrder()
    {
        var (nef, manifest, _) = Inputs();
        nef.Script = new byte[] { (byte)OpCode.PUSH2, (byte)OpCode.PUSH3, (byte)OpCode.ADD,
            (byte)OpCode.PUSH1, (byte)OpCode.ADD, (byte)OpCode.RET };
        nef.CheckSum = NefFile.ComputeChecksum(nef);
        manifest.Abi.Methods = [manifest.Abi.Methods[0]];
        manifest.Abi.Methods[0].Offset = 0;
        OptimizationPass[] order = [OptimizationPass.Peephole, OptimizationPass.StaticFields,
            OptimizationPass.ConstantFolding, OptimizationPass.ControlFlow];
        for (int mask = 0; mask <= (int)OptimizationPass.All; mask++)
        {
            var requested = (OptimizationPass)mask;
            var report = PassManager.OptimizeWithReport(nef, manifest, passes: requested);
            var expected = mask == 0 ? requested : requested | OptimizationPass.ControlFlow;
            Assert.AreSequenceEqual(order.Where(pass => (expected & pass) != 0).ToArray(),
                report.Measurements.Select(step => step.Pass).ToArray());
            int size = nef.Script.Length;
            foreach (var step in report.Measurements)
            {
                Assert.AreEqual(size, step.InputBytes);
                size = step.OutputBytes;
            }
            Assert.AreEqual(size, report.Nef.Script.Length);
            Assert.AreEqual(NefFile.ComputeChecksum(report.Nef), report.Nef.CheckSum);
            if (mask == 0) Assert.AreSequenceEqual(nef.ToArray(), report.Nef.ToArray());
            if (requested == OptimizationPass.Peephole)
                Assert.AreEqual(OpCode.INC, report.Nef.Script.GetInstruction(3).OpCode);
            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(report.Nef.Script.AsMemory().ToArray(), true));
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(6, (int)engine.ResultStack.Peek().GetInteger());
        }
    }

    [TestMethod]
    public void InvalidPlanAndFailedLayoutLeaveOriginalAssetsIntact()
    {
        var (nef, manifest, debug) = Inputs();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            PassManager.OptimizeWithReport(nef, manifest, passes: (OptimizationPass)16));
        debug["methods"]![0]!["range"] = "invalid";
        var bytes = nef.ToArray();
        var metadata = manifest.ToJson().ToString();
        var symbols = debug.ToString();
        Assert.ThrowsExactly<FormatException>(() => PassManager.OptimizeWithReport(nef, manifest, debug));
        Assert.AreSequenceEqual(bytes, nef.ToArray());
        Assert.AreEqual(metadata, manifest.ToJson().ToString());
        Assert.AreEqual(symbols, debug.ToString());
    }
}
