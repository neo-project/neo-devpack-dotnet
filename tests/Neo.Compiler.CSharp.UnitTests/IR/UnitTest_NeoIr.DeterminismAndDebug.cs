// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.DeterminismAndDebug.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.IR;
using Neo.Json;
using Neo.Optimizer;
using System;
using System.IO;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.IR;

[TestClass]
public class UnitTest_NeoIr_DeterminismAndDebug
{
    [TestMethod]
    public void TestSourceSpans()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class SpanSample : SmartContract
            {
                private static int LeafAdd(int x) => x + 7;

                private static int MultiBlock(int x)
                {
                    if (x > 10)
                        return x * 2;
                    return x + 3;
                }

                public static int GuardA(int x)
                {
                    if (x < 0)
                        throw new Exception("neg");
                    return LeafAdd(x);
                }

                public static int GuardB(int x)
                {
                    if (x < 0)
                        throw new Exception("neg");
                    return MultiBlock(x);
                }

                public static int Dispatch(int x)
                {
                    Func<int, int> fn = LeafAdd;
                    return fn(x);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.All;
        options.Debug = CompilationOptions.DebugType.Extended;
        var ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        Assert.IsNotNull(ctx.LastIrOptimizationReport);

        var (nef, _, debugInfo) = ctx.CreateResults();
        var validOffsets = nef.Script.EnumerateInstructions().Select(static i => i.address).ToHashSet();
        var methods = (JArray)debugInfo["methods"]!;
        Assert.IsGreaterThan(0, methods.Count);

        bool sawSequencePoints = false;
        foreach (JToken? methodToken in methods)
        {
            var method = (JObject)methodToken!;
            var sp = (JArray)method["sequence-points"]!;
            if (sp.Count == 0)
                continue;
            sawSequencePoints = true;
            int prevOffset = -1;
            foreach (JToken? entry in sp)
            {
                string text = entry!.AsString();
                int bracket = text.IndexOf('[');
                Assert.IsGreaterThan(0, bracket, $"Malformed sequence point: {text}");
                int offset = int.Parse(text[..bracket]);
                Assert.IsTrue(validOffsets.Contains(offset), $"Sequence point offset {offset} is not an instruction boundary.");
                Assert.IsGreaterThanOrEqualTo(prevOffset, offset, $"Non-monotonic sequence point offset in {method["name"]?.AsString()}.");
                prevOffset = offset;
            }
        }
        Assert.IsTrue(sawSequencePoints, "Expected debug sequence points after NeoIR optimization.");
    }

    [TestMethod]
    public void TestOutlinedHelperSpans()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class OutlineSample : SmartContract
            {
                public static int A(int x, int y) => unchecked(x + y);
                public static int B(int x, int y) => unchecked(x + y);
                public static int C(int x, int y) => unchecked(x + y);
                public static int D(int x, int y) => unchecked(x + y);
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.All;
        options.Debug = CompilationOptions.DebugType.Extended;
        var ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));

        var helpers = ctx.CreateIrModule().Functions
            .Where(static f => f.Kind == IrFunctionKind.OutlinedHelper)
            .ToArray();
        Assert.IsGreaterThan(0, helpers.Length, "Expected IrOutliner to synthesize at least one helper.");
        foreach (var helper in helpers)
        {
            var insts = helper.BasicBlocks.SelectMany(static b => b.Instructions).ToArray();
            Assert.IsGreaterThan(0, insts.Length);
            Assert.IsTrue(insts.All(static i => i.SourceLocation is not null),
                $"Expected all instructions (including RET) in {helper.Name} to preserve SourceLocation.");
            Assert.IsTrue(insts.Any(static i => i.OpCode == Neo.VM.OpCode.RET && i.SourceLocation is not null));
        }
    }

    [TestMethod]
    public void TestDeterministicOutput()
    {
        const string partA = """
            using Neo.SmartContract.Framework;

            public partial class DetContract : SmartContract
            {
                private static readonly int BaseOffset = 5;
                public static int Alpha(int x) => Beta(x + BaseOffset);
            }
            """;

        const string partB = """
            public partial class DetContract
            {
                private static int Beta(int y) => y * 3 + 1;
                public static int Gamma(int z) => Alpha(z) - 2;
            }
            """;

        string tempDir = Path.Combine(Path.GetTempPath(), $"neoir-det-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string fileA = Path.Combine(tempDir, "PartA.cs");
            string fileB = Path.Combine(tempDir, "PartB.cs");
            File.WriteAllText(fileA, partA);
            File.WriteAllText(fileB, partB);

            var (nef1, manifest1, dump1) = CompileFiles(fileA, fileB);
            var (nef2, manifest2, dump2) = CompileFiles(fileB, fileA);

            CollectionAssert.AreEqual(nef1.Script.AsMemory().ToArray(), nef2.Script.AsMemory().ToArray());
            Assert.AreEqual(nef1.Tokens.Length, nef2.Tokens.Length);
            Assert.AreEqual(manifest1.ToJson().ToString(false), manifest2.ToJson().ToString(false));
            Assert.AreEqual(dump1, dump2);
            Assert.IsFalse(dump1.Contains('\r'), "IrPrinter output must use LF line endings only.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }

        static (Neo.SmartContract.NefFile, Neo.SmartContract.Manifest.ContractManifest, string) CompileFiles(params string[] files)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = CompilationOptions.OptimizationType.All;
            var engine = new CompilationEngine(options);
            var contexts = engine.CompileSources(files);
            var ctx = contexts.Single(static c => c.Success);
            var (nef, manifest, _) = ctx.CreateResults();
            string dump = ctx.CreateIrModule().Dump(includeDataFlow: true);
            return (nef, manifest, dump);
        }
    }

    [TestMethod]
    public void TestPostNeoIrPermissions()
    {
        const string source = """
            using Neo.SmartContract.Framework.Attributes;

            [Contract("0xb6ae1662a8228ed73e372b0d0ea11716445a4281")]
            public class ExtProxy
            {
                public static extern int Live();
                public static extern void Dead();
            }

            [ContractPermission("0xb6ae1662a8228ed73e372b0d0ea11716445a4281", "declared")]
            public class PermSample : Neo.SmartContract.Framework.SmartContract
            {
                public static int Call() => ExtProxy.Live();
                private static void Unused() => ExtProxy.Dead();
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.All;
        var ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        Assert.IsNotNull(ctx.LastIrOptimizationReport);

        var (nef, manifest, _) = ctx.CreateResults();
        Assert.IsTrue(nef.Tokens.Any(static t => t.Method == "live"));
        Assert.IsFalse(nef.Tokens.Any(static t => t.Method == "dead"));
        string perms = manifest.ToJson()["permissions"]!.ToString(false);
        StringAssert.Contains(perms, "live");
        StringAssert.Contains(perms, "declared");
        Assert.IsFalse(perms.Contains("dead", StringComparison.Ordinal));
    }
}
