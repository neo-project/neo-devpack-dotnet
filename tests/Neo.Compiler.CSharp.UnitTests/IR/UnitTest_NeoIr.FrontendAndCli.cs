// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.FrontendAndCli.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.IR;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests.IR;

[TestClass]
public partial class UnitTest_NeoIr
{
    private const string RichContractSource = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Native;
        using Neo.SmartContract.Framework.Services;
        using System;
        using System.Numerics;

        public abstract class Scorer
        {
            public virtual int Compute(int x) => x + 1;
        }

        public class DoubleScorer : Scorer
        {
            public override int Compute(int x) => x * 2;
        }

        public struct Pair
        {
            public int Left;
            public int Right;
        }

        public class NeoIrSampleContract : SmartContract
        {
            private static int s_factor = 3;
            private int _bias = 5;

            [Safe]
            public static string FormatValidated(int n, UInt160 account)
            {
                if (!Runtime.CheckWitness(account))
                    return "denied";

                int acc = 0;
                for (int i = 1; i <= n; i++)
                {
                    try
                    {
                        if (i == 4)
                            return StdLib.Itoa(acc);
                        acc += (i * s_factor) / i;
                    }
                    catch (Exception)
                    {
                        acc = -1;
                    }
                    finally
                    {
                        if (acc < 0)
                            acc = 0;
                    }
                }

                Pair pair = new Pair { Left = acc, Right = s_factor };
                Func<int, int> bump = static v => v + 10;
                Scorer scorer = new DoubleScorer();
                int total = scorer.Compute(pair.Left + pair.Right) + bump(acc);
                return StdLib.Itoa(total);
            }

            public int AddWithInstanceBias(int x)
            {
                return x + _bias;
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void Test_BuildVerifiedIrModule(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.VerifyIr = true;
        options.OptimizeIr = false;
        var context = TestHelper.CompileSingleContract(RichContractSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        Assert.AreEqual("NeoIrSampleContract", module.ContractName);
        Assert.IsGreaterThan(0, module.StaticSlotCount);
        Assert.IsTrue(module.StaticFields.Any(static f => f.Name.EndsWith(".s_factor", StringComparison.Ordinal)));
        Assert.IsTrue(module.MethodTokens.Any(static t => t.Method == "itoa"));

        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));

        IrFunction formatFunc = module.Functions.Single(static f => f.AbiName == "formatValidated");
        Assert.IsTrue(formatFunc.IsExported);
        Assert.IsTrue(formatFunc.IsSafe);
        Assert.IsTrue(formatFunc.HasInitSlot);
        Assert.AreEqual(2, formatFunc.ParameterSlotCount);
        Assert.IsTrue(formatFunc.BasicBlocks.Any(static b => b.IsCatchHandlerEntry));
        Assert.IsTrue(formatFunc.BasicBlocks.Any(static b => b.IsFinallyHandlerEntry));

        var callaInstructions = formatFunc.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Where(static i => i.OpCode == OpCode.CALLA)
            .ToArray();
        Assert.IsGreaterThanOrEqualTo(2, callaInstructions.Length);
        // Indirect CALLA signatures must not assume the declared Roslyn return type at runtime.
        Assert.IsTrue(callaInstructions.All(static i => i.CallSignature is { ReturnsValue: true, ReturnValueKind: IrValueKind.Unknown }));

        IrFunction forwarder = module.Functions.Single(static f => f.Kind == IrFunctionKind.AbiForwarder && f.AbiName == "addWithInstanceBias");
        Assert.IsFalse(forwarder.HasInitSlot);
        Assert.AreEqual(1, forwarder.EntryStackDepth);
        Assert.IsNotNull(forwarder.BasicBlocks[^1].Terminator.TargetFunction);
        Assert.AreEqual(2, forwarder.BasicBlocks[^1].Terminator.TargetFunction!.EntryStackDepth);

        string dump = module.Dump(includeDataFlow: true);
        StringAssert.Contains(dump, "module NeoIrSampleContract");
        StringAssert.Contains(dump, "abi=formatValidated, safe");
        StringAssert.Contains(dump, "[catch]");
        StringAssert.Contains(dump, "[finally]");
        StringAssert.Contains(dump, "System.Runtime.CheckWitness");
        StringAssert.Contains(dump, "; uses(");
    }


    [TestMethod]
    public void Test_LowererDebugRoundTrip()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Debug = CompilationOptions.DebugType.Extended;
        options.VerifyIr = true;
        var context = TestHelper.CompileSingleContract(RichContractSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule ir = context.CreateIrModule();
        context.ApplyIrModule(ir);

        Assert.AreEqual(0, context.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, debugInfo) = context.CreateResults();
        Assert.IsNotNull(debugInfo["methods"]);

        var engine = new TestEngine(true);
        UInt160 alice = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 };
        engine.Transaction.Signers = [new() { Account = alice, Scopes = WitnessScope.Global }];
        var contract = engine.Deploy<RichSampleProxy>(nef, manifest);

        Assert.AreEqual("43", contract.FormatValidated(3, alice));
        Assert.AreEqual("9", contract.FormatValidated(5, alice));
        Assert.AreEqual(new BigInteger(17), contract.AddWithInstanceBias(12));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    public void Test_PipelineOptimizationLevels(
        CompilationOptions.OptimizationType optLevel,
        bool noInline)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optLevel;
        options.NoInline = noInline;
        options.VerifyIr = true;
        options.OptimizeIr = true;

        var context = TestHelper.CompileSingleContract(RichContractSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        Assert.AreEqual(0, context.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        UInt160 alice = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 };
        engine.Transaction.Signers = [new() { Account = alice, Scopes = WitnessScope.Global }];
        var contract = engine.Deploy<RichSampleProxy>(nef, manifest);

        Assert.AreEqual("43", contract.FormatValidated(3, alice));
        Assert.AreEqual("9", contract.FormatValidated(5, alice));
        Assert.AreEqual(new BigInteger(17), contract.AddWithInstanceBias(12));
    }

    [TestMethod]
    public void Test_CliIrFlags()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"neo-ir-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string sourcePath = Path.Combine(tempDir, "CliIrSample.cs");
            File.WriteAllText(sourcePath, """
                using Neo.SmartContract.Framework;

                public class CliIrSample : SmartContract
                {
                    private static int Unused(int v) => v * 7;
                    public static int AddOne(int x) => x + (0 + 1);
                }
                """);

            int exitCode = Program.Main(["--ir", "--verify-ir", "--optimize-ir", "-o", tempDir, sourcePath]);
            Assert.AreEqual(0, exitCode);

            string irPath = Path.Combine(tempDir, "CliIrSample.ir.txt");
            Assert.IsTrue(File.Exists(irPath), $"Expected IR dump at '{irPath}'.");
            string irText = File.ReadAllText(irPath);
            StringAssert.Contains(irText, "module CliIrSample");
            Assert.IsFalse(irText.Contains("Unused(", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void Test_IteratorAndSigners(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.ComponentModel;

            public class IteratorAndSignersSample : SmartContract
            {
                [DisplayName("seedAndCount")]
                public static int SeedAndCount()
                {
                    Storage.Put(Storage.CurrentContext, "p:a", 10);
                    Storage.Put(Storage.CurrentContext, "p:b", 20);
                    int sum = 0;
                    foreach (object item in Storage.Find(Storage.CurrentContext, "p:", FindOptions.ValuesOnly))
                    {
                        sum += (int)item;
                    }
                    return sum;
                }

                [DisplayName("signerCount")]
                public static int SignerCount()
                {
                    var signers = Runtime.CurrentSigners();
                    return signers is null ? -1 : signers.Length;
                }
            }
            """;

        CompilationOptions options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.VerifyIr = true;
        options.OptimizeIr = true;

        CompilationContext context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        Assert.AreEqual(0, context.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = context.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<IteratorAndSignersProxy>(nef, manifest);
        Assert.AreEqual((BigInteger)30, contract.SeedAndCount());
        Assert.IsTrue(contract.SignerCount() >= 0);
    }


    [TestMethod]
    public void Test_OneClickSwitchAndCompare()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class OneClickSample : SmartContract
            {
                private static int UnusedDead(int v) => v * 13 + 7;
                private static int AddTwo(int x) => x + 2;

                [DisplayName("calc")]
                public static int Calc(int x)
                {
                    int acc = 99;
                    acc = AddTwo(x) + 0;
                    return acc;
                }
            }
            """;

        // 1. One-click C# API toggle via CompilationOptions.UseNeoIr
        CompilationOptions useNeoIrOptions = TestHelper.CreateDefaultOptions();
        useNeoIrOptions.UseNeoIr = true;
        CompilationContext useNeoIrCtx = TestHelper.CompileSingleContract(source, useNeoIrOptions);
        Assert.IsTrue(useNeoIrCtx.Success, string.Join(Environment.NewLine, useNeoIrCtx.Diagnostics));
        Assert.IsTrue(useNeoIrCtx.LastIrOptimizationReport is { HasChanges: true, ScriptBytesBefore: > 0, ScriptBytesAfter: > 0 });
        Assert.IsGreaterThan(0, useNeoIrCtx.LastIrOptimizationReport.Value.ScriptBytesSaved);
        Assert.IsGreaterThan(0.0, useNeoIrCtx.LastIrOptimizationReport.Value.ScriptByteReductionPercent);
        StringAssert.Contains(useNeoIrCtx.LastIrOptimizationReport.Value.FormatMetricsSummary(verified: true), "verified (0 NC5002)");

        // 2. One-click OptimizationType.NeoIr and combinable All | NeoIr flags
        CompilationOptions flagOptions = TestHelper.CreateDefaultOptions();
        flagOptions.Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr;
        CompilationContext flagCtx = TestHelper.CompileSingleContract(source, flagOptions);
        Assert.IsTrue(flagCtx.Success, string.Join(Environment.NewLine, flagCtx.Diagnostics));
        Assert.IsTrue(flagCtx.LastIrOptimizationReport is { HasChanges: true });

        // 3. Environment variable parser coverage (without mutating process env during parallel test runs)
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag("1"));
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag("true"));
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag("YES"));
        Assert.IsTrue(CompilationOptions.ParseBooleanEnvironmentFlag(" on "));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag("0"));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag("false"));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag(""));
        Assert.IsFalse(CompilationOptions.ParseBooleanEnvironmentFlag(null));

        // 4. Side-by-side comparison report (Basic, Basic+NeoIR, All, All+NeoIR) without mutating context
        int bytesBeforeCompare = useNeoIrCtx.CreateExecutable().Script.Length;
        IrComparisonEntry entry = IrComparisonReporter.Compare(useNeoIrCtx);
        Assert.AreEqual(bytesBeforeCompare, useNeoIrCtx.CreateExecutable().Script.Length);
        Assert.IsTrue(entry.VerificationPassed);
        Assert.IsGreaterThan(0, entry.BasicBytesSaved);
        Assert.IsLessThanOrEqualTo(entry.AllBytes, entry.AllNeoIrBytes);

        using StringWriter writer = new();
        IrComparisonSummary compSummary = IrComparisonReporter.Compare([useNeoIrCtx]);
        IrComparisonReporter.Print(compSummary, writer);
        string rendered = writer.ToString();
        StringAssert.Contains(rendered, "NeoIR Comparison Report");
        StringAssert.Contains(rendered, "OneClickSample");
        StringAssert.Contains(rendered, "PASS");
        StringAssert.Contains(rendered, "Summary:");

        // 5. CLI --neoir, --optimize=All,NeoIr, and --compare-ir end-to-end
        string tempDir = Path.Combine(Path.GetTempPath(), $"neo-ir-oneclick-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string sourcePath = Path.Combine(tempDir, "OneClickSample.cs");
            File.WriteAllText(sourcePath, source);

            int exitCode = Program.Main(["--neoir", "--compare-ir", "-o", tempDir, sourcePath]);
            Assert.AreEqual(0, exitCode);
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "OneClickSample.nef")));

            int flagExitCode = Program.Main(["--optimize=All,NeoIr", "-o", tempDir, sourcePath]);
            Assert.AreEqual(0, flagExitCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }


    [TestMethod]
    public void Test_ComparisonReporter()
    {
        // 1. Empty summary formatting.
        using StringWriter emptyOut = new();
        IrComparisonReporter.Print(new IrComparisonSummary([]), emptyOut);
        Assert.IsTrue(emptyOut.ToString().Contains("no compiled contracts"));

        // 2. Synthetic entries exercising long contract-name truncation, FAIL(n), unchanged highlights,
        // matches-classic-All note, static opcode GAS summary, and TOTAL row.
        IrComparisonEntry e1 = new(
            "VeryLongSmartContractNameExceedingThirtySixCharacters",
            BasicBytes: 100, BasicInstructions: 50, BasicTokens: 2,
            BasicNeoIrBytes: 80, BasicNeoIrInstructions: 40, BasicNeoIrTokens: 1,
            AllBytes: 80, AllInstructions: 40, AllTokens: 1,
            AllNeoIrBytes: 80, AllNeoIrInstructions: 40, AllNeoIrTokens: 1,
            VerificationDiagnosticsCount: 1,
            Report: new IrOptimizationReport(1, 0, 0, 0, 0, 0, 2, 1, 0, CallsInlined: 1),
            BasicOpcodeGas: 1000, BasicNeoIrOpcodeGas: 700, AllOpcodeGas: 800, AllNeoIrOpcodeGas: 700);
        IrComparisonEntry e2 = new(
            "UnchangedContract",
            BasicBytes: 20, BasicInstructions: 10, BasicTokens: 0,
            BasicNeoIrBytes: 20, BasicNeoIrInstructions: 10, BasicNeoIrTokens: 0,
            AllBytes: 20, AllInstructions: 10, AllTokens: 0,
            AllNeoIrBytes: 20, AllNeoIrInstructions: 10, AllNeoIrTokens: 0,
            VerificationDiagnosticsCount: 0,
            Report: default,
            BasicOpcodeGas: 200, BasicNeoIrOpcodeGas: 200, AllOpcodeGas: 200, AllNeoIrOpcodeGas: 200);

        IrComparisonSummary syntheticSummary = new([e1, e2]);
        Assert.AreEqual(300L, e1.BasicOpcodeGasSaved);
        Assert.AreEqual(100L, e1.AllOpcodeGasSaved);
        Assert.AreEqual(1200L, syntheticSummary.TotalBasicOpcodeGas);
        Assert.AreEqual(900L, syntheticSummary.TotalBasicNeoIrOpcodeGas);
        Assert.AreEqual(1000L, syntheticSummary.TotalAllOpcodeGas);
        Assert.AreEqual(900L, syntheticSummary.TotalAllNeoIrOpcodeGas);
        Assert.AreEqual(60, syntheticSummary.TotalBasicInstructions);
        Assert.AreEqual(50, syntheticSummary.TotalBasicNeoIrInstructions);
        Assert.AreEqual(50, syntheticSummary.TotalAllInstructions);
        Assert.AreEqual(50, syntheticSummary.TotalAllNeoIrInstructions);

        using StringWriter synthOut = new();
        IrComparisonReporter.Print(syntheticSummary, synthOut);
        string synthText = synthOut.ToString();
        Assert.IsTrue(synthText.Contains("~"));
        Assert.IsTrue(synthText.Contains("FAIL(1)"));
        Assert.IsTrue(synthText.Contains("unchanged"));
        Assert.IsTrue(synthText.Contains("TOTAL"));
        Assert.IsTrue(synthText.Contains("matches classic All size"));
        Assert.IsTrue(synthText.Contains("Static opcode GAS"));

        // 3. Multi-context IrComparisonReporter.Compare(IEnumerable<CompilationContext>) & real static GAS savings.
        CompilationContext c1 = TestHelper.CompileSingleContract(RichContractSource, TestHelper.CreateDefaultOptions());
        Assert.IsTrue(c1.Success, string.Join(Environment.NewLine, c1.Diagnostics));
        IrComparisonSummary realSummary = IrComparisonReporter.Compare([c1]);
        Assert.AreEqual(1, realSummary.Entries.Count);
        Assert.IsGreaterThan(0L, realSummary.TotalBasicOpcodeGas);
        Assert.IsLessThan(realSummary.TotalBasicOpcodeGas, realSummary.TotalBasicNeoIrOpcodeGas);

        // 4. End-to-end CLI invocation with --neoir and --compare-ir on a temporary single-file contract.
        string tempDir = Path.Combine(Path.GetTempPath(), $"neoir_cli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string csPath = Path.Combine(tempDir, "CliDemo.cs");
            string outDir = Path.Combine(tempDir, "out");
            File.WriteAllText(csPath, """
                using Neo.SmartContract.Framework;
                using System.Numerics;

                public class CliDemo : SmartContract
                {
                    private static readonly BigInteger s_k = 5;
                    private static BigInteger Helper(BigInteger x) => x + s_k;
                    public static BigInteger Run(BigInteger a) => Helper(a);
                }
                """);

            int exitCode = Program.Main([csPath, "--neoir", "--compare-ir", "-o", outDir]);
            Assert.AreEqual(0, exitCode);
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "CliDemo.nef")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void Test_ExplicitOptionOverridesEnv()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class EnvOverrideContract : SmartContract
            {
                public static BigInteger Add(BigInteger a, BigInteger b) => a + b;
            }
            """;

        string? previous = Environment.GetEnvironmentVariable(CompilationOptions.UseNeoIrEnvironmentVariable);
        Environment.SetEnvironmentVariable(CompilationOptions.UseNeoIrEnvironmentVariable, "1");
        try
        {
            CompilationOptions unset = new();
            Assert.IsTrue(unset.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(unset.IsNeoIrVerificationEnabled);

            CompilationOptions optOff = TestHelper.CreateDefaultOptions();
            optOff.OptimizeIr = false;
            Assert.IsFalse(optOff.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(optOff.IsNeoIrVerificationEnabled);

            CompilationContext ctxOff = TestHelper.CompileSingleContract(Source, optOff);
            Assert.IsTrue(ctxOff.Success, string.Join(Environment.NewLine, ctxOff.Diagnostics));
            string optTag = ctxOff.CreateResults().manifest.Extra?["nef"]?["optimization"]?.AsString() ?? string.Empty;
            Assert.IsFalse(optTag.Contains("NeoIr", StringComparison.Ordinal),
                $"Explicit OptimizeIr=false must not emit NeoIr optimization tag (got '{optTag}').");

            CompilationOptions useOff = new() { UseNeoIr = false };
            Assert.IsFalse(useOff.IsNeoIrOptimizationEnabled);
            Assert.IsFalse(useOff.IsNeoIrVerificationEnabled);

            var enabled = TestHelper.CompileSingleContract(Source, unset);
            Assert.IsTrue(enabled.Success, string.Join(Environment.NewLine, enabled.Diagnostics));
            Assert.IsNotNull(enabled.LastIrOptimizationReport);
            Environment.SetEnvironmentVariable(CompilationOptions.UseNeoIrEnvironmentVariable, "0");
            StringAssert.Contains(enabled.CreateResults().manifest.Extra!["nef"]!["optimization"]!.AsString(), "NeoIr");

            var disabled = TestHelper.CompileSingleContract(Source, new CompilationOptions());
            Assert.IsTrue(disabled.Success, string.Join(Environment.NewLine, disabled.Diagnostics));
            Assert.IsNull(disabled.LastIrOptimizationReport);
            CompilationOptions disabledOrig = new();
            Assert.IsFalse(disabledOrig.UseNeoIr);
            Assert.IsFalse(disabledOrig.OptimizeIr);
            Assert.IsFalse(disabledOrig.VerifyIr);
            CompilationOptions disabledCopy = new()
            {
                Optimize = disabledOrig.Optimize,
                UseNeoIr = disabledOrig.UseNeoIr,
                OptimizeIr = disabledOrig.OptimizeIr,
                VerifyIr = disabledOrig.VerifyIr
            };
            Environment.SetEnvironmentVariable(CompilationOptions.UseNeoIrEnvironmentVariable, "1");
            Assert.AreEqual("Basic", disabled.CreateResults().manifest.Extra!["nef"]!["optimization"]!.AsString());
            Assert.IsFalse(disabledCopy.UseNeoIr);
            Assert.IsFalse(disabledCopy.IsNeoIrOptimizationEnabled);
            Assert.IsFalse(disabledCopy.IsNeoIrVerificationEnabled);
            var disabledCopyCtx = TestHelper.CompileSingleContract(Source, disabledCopy);
            Assert.IsTrue(disabledCopyCtx.Success, string.Join(Environment.NewLine, disabledCopyCtx.Diagnostics));
            Assert.IsNull(disabledCopyCtx.LastIrOptimizationReport);

            // With env unset, Basic/All enable NeoIR by default while None keeps NeoIR off.
            Environment.SetEnvironmentVariable(CompilationOptions.UseNeoIrEnvironmentVariable, null);
            CompilationOptions defaultBasic = new();
            Assert.IsTrue(defaultBasic.UseNeoIr);
            Assert.IsTrue(defaultBasic.OptimizeIr);
            Assert.IsTrue(defaultBasic.VerifyIr);
            Assert.IsTrue(defaultBasic.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(defaultBasic.IsNeoIrVerificationEnabled);
            CompilationOptions defaultCopy = new()
            {
                Optimize = defaultBasic.Optimize,
                UseNeoIr = defaultBasic.UseNeoIr,
                OptimizeIr = defaultBasic.OptimizeIr,
                VerifyIr = defaultBasic.VerifyIr
            };
            Assert.IsTrue(defaultCopy.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(defaultCopy.IsNeoIrVerificationEnabled);
            var defaultCopyCtx = TestHelper.CompileSingleContract(Source, defaultCopy);
            Assert.IsTrue(defaultCopyCtx.Success, string.Join(Environment.NewLine, defaultCopyCtx.Diagnostics));
            Assert.IsNotNull(defaultCopyCtx.LastIrOptimizationReport);

            CompilationOptions optOffCopy = new()
            {
                Optimize = optOff.Optimize,
                UseNeoIr = optOff.UseNeoIr,
                OptimizeIr = optOff.OptimizeIr,
                VerifyIr = optOff.VerifyIr
            };
            Assert.IsFalse(optOffCopy.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(optOffCopy.IsNeoIrVerificationEnabled);

            CompilationOptions verifyOnly = new() { UseNeoIr = false, VerifyIr = true };
            Assert.IsFalse(verifyOnly.UseNeoIr);
            Assert.IsFalse(verifyOnly.OptimizeIr);
            Assert.IsTrue(verifyOnly.VerifyIr);
            CompilationOptions verifyOnlyCopy = new()
            {
                Optimize = verifyOnly.Optimize,
                UseNeoIr = verifyOnly.UseNeoIr,
                OptimizeIr = verifyOnly.OptimizeIr,
                VerifyIr = verifyOnly.VerifyIr
            };
            Assert.IsFalse(verifyOnlyCopy.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(verifyOnlyCopy.IsNeoIrVerificationEnabled);

            CompilationOptions defaultNone = new() { Optimize = CompilationOptions.OptimizationType.None };
            Assert.IsFalse(defaultNone.UseNeoIr);
            Assert.IsFalse(defaultNone.OptimizeIr);
            Assert.IsFalse(defaultNone.VerifyIr);
            Assert.IsFalse(defaultNone.IsNeoIrOptimizationEnabled);
            Assert.IsFalse(defaultNone.IsNeoIrVerificationEnabled);
            var noneCtx = TestHelper.CompileSingleContract(Source, defaultNone);
            Assert.IsTrue(noneCtx.Success, string.Join(Environment.NewLine, noneCtx.Diagnostics));
            Assert.IsNull(noneCtx.LastIrOptimizationReport);

            CompilationOptions defaultBasicWithDebug = new() { Debug = CompilationOptions.DebugType.Extended };
            var defaultCtx = TestHelper.CompileSingleContract("""
                using Neo.SmartContract.Framework;

                public class DefaultNeoIrDebugContract : SmartContract
                {
                    private static int UnusedHelper(int v) => v + 1;
                    public static int Main(int x) => x + (0 + 1);
                }
                """, defaultBasicWithDebug);
            Assert.IsTrue(defaultCtx.Success, string.Join(Environment.NewLine, defaultCtx.Diagnostics));
            Assert.IsTrue(defaultCtx.LastIrOptimizationReport is { HasChanges: true });
            var debugInfo = defaultCtx.CreateDebugInformation();
            var spV2 = (JObject)((JObject)((JArray)debugInfo["methods"]!)[0]!)["sequence-points-v2"]!;
            Assert.IsTrue(spV2.Properties.Any(p => ((JObject)p.Value!)["optimization"]?.AsString() == "neoir"),
                "Expected sequence-points-v2 entries to report 'neoir' optimization when NeoIR modified the contract.");

            Assert.IsTrue(CompilationOptions.TryParseBooleanEnvironmentFlag("0", out bool falsy0) && !falsy0);
            Assert.IsTrue(CompilationOptions.TryParseBooleanEnvironmentFlag("false", out bool falsyFalse) && !falsyFalse);
            Assert.IsTrue(CompilationOptions.TryParseBooleanEnvironmentFlag("no", out bool falsyNo) && !falsyNo);
            Assert.IsTrue(CompilationOptions.TryParseBooleanEnvironmentFlag("off", out bool falsyOff) && !falsyOff);
            Assert.IsFalse(CompilationOptions.TryParseBooleanEnvironmentFlag("maybe", out _));
            Assert.IsFalse(CompilationOptions.TryParseBooleanEnvironmentFlag("  ", out _));
        }
        finally
        {
            Environment.SetEnvironmentVariable(CompilationOptions.UseNeoIrEnvironmentVariable, previous);
        }
    }

    [TestMethod]
    public void Test_CliNoNeoIrAndStandaloneNefCompatibility()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"neo-ir-default-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string sourcePath = Path.Combine(tempDir, "DefaultCliSample.cs");
            File.WriteAllText(sourcePath, """
                using Neo.SmartContract.Framework;

                public class DefaultCliSample : SmartContract
                {
                    private static int Unused(int v) => v * 7;
                    public static int AddOne(int x) => x + (0 + 1);
                }
                """);

            // 1. Conflicting --neoir and --no-neoir must fail.
            Assert.AreEqual(1, Program.Main(["--neoir", "--no-neoir", "-o", tempDir, sourcePath]));

            // 2. --no-neoir disables NeoIR optimization and verification.
            string noIrOut = Path.Combine(tempDir, "no-ir");
            Assert.AreEqual(0, Program.Main(["--no-neoir", "-o", noIrOut, sourcePath]));
            string noIrManifest = File.ReadAllText(Path.Combine(noIrOut, "DefaultCliSample.manifest.json"));
            Assert.IsFalse(noIrManifest.Contains("NeoIr", StringComparison.Ordinal));

            // 3. Default compilation enables NeoIR automatically.
            string defaultOut = Path.Combine(tempDir, "default-ir");
            Assert.AreEqual(0, Program.Main(["-o", defaultOut, sourcePath]));
            string defaultManifest = File.ReadAllText(Path.Combine(defaultOut, "DefaultCliSample.manifest.json"));
            StringAssert.Contains(defaultManifest, "NeoIr");

            // 4. Standalone .nef optimization must still work without explicit NeoIR flags,
            // while explicit --no-neoir on .nef is rejected.
            string nefPath = Path.Combine(noIrOut, "DefaultCliSample.nef");
            Assert.AreEqual(0, Program.Main([nefPath]));
            Assert.IsTrue(File.Exists(Path.Combine(noIrOut, "DefaultCliSample.optimized.nef")));
            Assert.AreEqual(1, Program.Main(["--no-neoir", nefPath]));

            // 5. Contradictory --no-neoir / --neoir=false with --optimize=NeoIr must fail.
            Assert.AreEqual(1, Program.Main(["--no-neoir", "--optimize=All,NeoIr", "-o", tempDir, sourcePath]));
            Assert.AreEqual(1, Program.Main(["--neoir=false", "--optimize=NeoIr", "-o", tempDir, sourcePath]));

            CompilationOptions conflictOpt = new() { Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr };
            Assert.IsFalse(Program.TryApplyNeoIrCliOptions(conflictOpt, null, true, null, null, out _));
            Assert.IsFalse(Program.TryApplyNeoIrCliOptions(conflictOpt, false, false, null, null, out _));

            // 6. Explicit per-stage overrides win over --neoir and --no-neoir.
            CompilationOptions optOffVerifyOn = new();
            Assert.IsTrue(Program.TryApplyNeoIrCliOptions(optOffVerifyOn, true, false, null, false, out _));
            Assert.IsFalse(optOffVerifyOn.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(optOffVerifyOn.IsNeoIrVerificationEnabled);

            string optOffOut = Path.Combine(tempDir, "opt-off");
            Assert.AreEqual(0, Program.Main(["--neoir", "--optimize-ir=false", "-o", optOffOut, sourcePath]));
            string optOffManifest = File.ReadAllText(Path.Combine(optOffOut, "DefaultCliSample.manifest.json"));
            Assert.IsFalse(optOffManifest.Contains("NeoIr", StringComparison.Ordinal));

            string allNeoIrOptOffOut = Path.Combine(tempDir, "all-neoir-opt-off");
            Assert.AreEqual(0, Program.Main(["--optimize=All,NeoIr", "--optimize-ir=false", "-o", allNeoIrOptOffOut, sourcePath]));
            string allNeoIrOptOffManifest = File.ReadAllText(Path.Combine(allNeoIrOptOffOut, "DefaultCliSample.manifest.json"));
            Assert.IsFalse(allNeoIrOptOffManifest.Contains("NeoIr", StringComparison.Ordinal));
            StringAssert.Contains(allNeoIrOptOffManifest, "\"optimization\":\"All\"");

            string allOptOffOut = Path.Combine(tempDir, "all-opt-off");
            Assert.AreEqual(0, Program.Main(["--optimize=All", "--optimize-ir=false", "-o", allOptOffOut, sourcePath]));
            CollectionAssert.AreEqual(
                File.ReadAllBytes(Path.Combine(allOptOffOut, "DefaultCliSample.nef")),
                File.ReadAllBytes(Path.Combine(allNeoIrOptOffOut, "DefaultCliSample.nef")));

            CompilationOptions optOnVerifyOff = new();
            Assert.IsTrue(Program.TryApplyNeoIrCliOptions(optOnVerifyOff, true, false, false, null, out _));
            Assert.IsTrue(optOnVerifyOff.IsNeoIrOptimizationEnabled);
            Assert.IsFalse(optOnVerifyOff.IsNeoIrVerificationEnabled);

            string verifyOffOut = Path.Combine(tempDir, "verify-off");
            Assert.AreEqual(0, Program.Main(["--neoir", "--verify-ir=false", "-o", verifyOffOut, sourcePath]));
            string verifyOffManifest = File.ReadAllText(Path.Combine(verifyOffOut, "DefaultCliSample.manifest.json"));
            StringAssert.Contains(verifyOffManifest, "NeoIr");

            CompilationOptions noIrVerifyOn = new();
            Assert.IsTrue(Program.TryApplyNeoIrCliOptions(noIrVerifyOn, null, true, true, null, out _));
            Assert.IsFalse(noIrVerifyOn.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(noIrVerifyOn.IsNeoIrVerificationEnabled);

            CompilationOptions noIrOptOn = new();
            Assert.IsTrue(Program.TryApplyNeoIrCliOptions(noIrOptOn, null, true, null, true, out _));
            Assert.IsTrue(noIrOptOn.IsNeoIrOptimizationEnabled);
            Assert.IsFalse(noIrOptOn.IsNeoIrVerificationEnabled);

            // 7. Programmatic precedence: UseNeoIr = false beats Optimize |= NeoIr; per-stage flags beat UseNeoIr.
            CompilationOptions programmaticOff = new()
            {
                UseNeoIr = false,
                Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr
            };
            Assert.IsFalse(programmaticOff.IsNeoIrOptimizationEnabled);
            Assert.IsFalse(programmaticOff.IsNeoIrVerificationEnabled);

            CompilationOptions programmaticOptOff = new() { UseNeoIr = true, OptimizeIr = false };
            Assert.IsFalse(programmaticOptOff.IsNeoIrOptimizationEnabled);
            Assert.IsTrue(programmaticOptOff.IsNeoIrVerificationEnabled);

            CompilationOptions programmaticVerifyOff = new() { UseNeoIr = true, VerifyIr = false };
            Assert.IsTrue(programmaticVerifyOff.IsNeoIrOptimizationEnabled);
            Assert.IsFalse(programmaticVerifyOff.IsNeoIrVerificationEnabled);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void Test_ClearNeoIrFlag()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class ClearNeoIrFlagSample : SmartContract
            {
                public static BigInteger Shift() => (BigInteger)2 << 16;
            }
            """;

        CompilationOptions allOptions = TestHelper.CreateDefaultOptions();
        allOptions.Optimize = CompilationOptions.OptimizationType.All;
        allOptions.OptimizeIr = false;
        CompilationContext allContext = TestHelper.CompileSingleContract(source, allOptions);
        Assert.IsTrue(allContext.Success, string.Join(Environment.NewLine, allContext.Diagnostics));
        Assert.IsNull(allContext.LastIrOptimizationReport);
        var (allNef, allManifest, _) = allContext.CreateResults();

        CompilationOptions neoIrOptOffOptions = TestHelper.CreateDefaultOptions();
        neoIrOptOffOptions.Optimize = CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr;
        neoIrOptOffOptions.OptimizeIr = false;
        CompilationContext neoIrOptOffContext = TestHelper.CompileSingleContract(source, neoIrOptOffOptions);
        Assert.IsTrue(neoIrOptOffContext.Success, string.Join(Environment.NewLine, neoIrOptOffContext.Diagnostics));
        Assert.IsNull(neoIrOptOffContext.LastIrOptimizationReport);
        var (neoIrOptOffNef, neoIrOptOffManifest, _) = neoIrOptOffContext.CreateResults();

        Assert.AreEqual("All", neoIrOptOffManifest.Extra?["nef"]?["optimization"]?.GetString());
        Assert.AreEqual(allManifest.Extra?["nef"]?["optimization"]?.GetString(), neoIrOptOffManifest.Extra?["nef"]?["optimization"]?.GetString());
        CollectionAssert.AreEqual(allNef.Script.AsMemory().ToArray(), neoIrOptOffNef.Script.AsMemory().ToArray());
        Assert.IsFalse(Neo.Optimizer.DumpNef.EnumerateInstructions(neoIrOptOffNef.Script).Any(static i => i.instruction.OpCode == OpCode.SHL));

        CompilationOptions onlyNeoIrOptOffOptions = TestHelper.CreateDefaultOptions();
        onlyNeoIrOptOffOptions.Optimize = CompilationOptions.OptimizationType.NeoIr;
        onlyNeoIrOptOffOptions.OptimizeIr = false;
        CompilationContext onlyNeoIrOptOffContext = TestHelper.CompileSingleContract(source, onlyNeoIrOptOffOptions);
        Assert.IsTrue(onlyNeoIrOptOffContext.Success, string.Join(Environment.NewLine, onlyNeoIrOptOffContext.Diagnostics));
        Assert.IsNull(onlyNeoIrOptOffContext.LastIrOptimizationReport);
        var (_, onlyNeoIrOptOffManifest, _) = onlyNeoIrOptOffContext.CreateResults();
        Assert.IsNull(onlyNeoIrOptOffManifest.Extra?["nef"]);
    }

}
