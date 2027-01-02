// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_SecurityAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.CSharp.UnitTests.Syntax;
using Neo.Compiler.SecurityAnalyzer;
using Neo.Json;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.SmartContract.Testing;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Neo.Compiler.CSharp.UnitTests.SecurityAnalyzer
{
    [TestClass]
    [DoNotParallelize]
    public class SecurityAnalyzerTests
    {
        [TestMethod]
        public void Test_AnalyzeWithPrint_IncludesMissingCheckWitnessWarnings()
        {
            string output = CaptureAnalyzeWithPrintOutput(Contract_MissingCheckWitness.Nef, Contract_MissingCheckWitness.Manifest);
            Assert.IsTrue(output.Contains("[SECURITY]"));
            Assert.IsTrue(output.Contains("unsafeUpdate"));
            Assert.IsTrue(output.Contains("unsafeLocalUpdate"));
            Assert.IsTrue(output.Contains("cannot be updated"));
        }

        [TestMethod]
        public void Test_AnalyzeWithPrint_IncludesUnboundedOperationWarnings()
        {
            var (nef, manifest, _) = TestHelper.CompileClassicFixture("Contract_SecurityAnalyzer/Contract_UnboundedOperation.cs").CreateResults();
            string output = CaptureAnalyzeWithPrintOutput(nef, manifest);
            Assert.IsTrue(output.Contains("[SECURITY]"));
            Assert.IsTrue(output.Contains("Potential unbounded operations"));
            Assert.IsTrue(output.Contains("Backward jumps at instruction addresses:"));
            Assert.IsTrue(output.Contains("\t86"));
        }

        [TestMethod]
        public void Test_ContextCreate_ValidatesArguments()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() =>
                SecurityAnalysisContext.Create(null!, Contract_CheckWitness.Manifest));
            Assert.ThrowsExactly<ArgumentNullException>(() =>
                SecurityAnalysisContext.Create(Contract_CheckWitness.Nef, null!));
            Assert.ThrowsExactly<ArgumentNullException>(() =>
                SecurityAnalysisContext.Create((CompilationContext)null!));
            Assert.ThrowsExactly<ArgumentNullException>(() =>
                Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze((SecurityAnalysisContext)null!));

            const string brokenSource = @"using Neo.SmartContract.Framework;
public class BrokenContract : SmartContract
{
    public static int Bad() => ""not an int"";
}";
            CompilationContext failed = TestHelper.CompileSingleContract(brokenSource);
            Assert.IsFalse(failed.Success);
            Assert.ThrowsExactly<InvalidOperationException>(() => SecurityAnalysisContext.Create(failed));
        }

        [TestMethod]
        public void Test_ContextCreate_FromCompilationContext_PopulatesArtifactsAndDebugInfo()
        {
            const string cleanSource = @"using Neo.SmartContract.Framework;
public class CleanContract : SmartContract
{
    public static int Add(int a, int b) => a + b;
}";
            CompilationContext compiled = TestHelper.CompileSingleContract(cleanSource);
            Assert.IsTrue(compiled.Success, string.Join(Environment.NewLine, compiled.Diagnostics.Select(d => d.ToString())));

            SecurityAnalysisContext context = SecurityAnalysisContext.Create(compiled);
            Assert.IsNotNull(context.Nef);
            Assert.IsNotNull(context.Manifest);
            Assert.IsNotNull(context.DebugInfo);
            Assert.IsFalse(context.IsParsedDebugInfoCreated);

            NeoDebugInfo? parsed1 = context.ParsedDebugInfo;
            NeoDebugInfo? parsed2 = context.ParsedDebugInfo;
            Assert.IsNotNull(parsed1);
            Assert.AreSame(parsed1, parsed2);
            Assert.IsTrue(context.IsParsedDebugInfoCreated);

            SecurityAnalysisReport report = Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze(context);
            Assert.AreSame(context, report.Context);
            Assert.IsFalse(report.HasWarnings);
            Assert.IsFalse(report.CanUpdate);
            Assert.IsFalse(report.CanDestroy);
        }

        [TestMethod]
        public void Test_Context_ParsedDebugInfo_HandlesNullNonObjectAndMalformedJson()
        {
            SecurityAnalysisContext nullCtx = SecurityAnalysisContext.Create(
                Contract_CheckWitness.Nef, Contract_CheckWitness.Manifest, null);
            Assert.IsNull(nullCtx.ParsedDebugInfo);
            Assert.IsTrue(nullCtx.IsParsedDebugInfoCreated);

            SecurityAnalysisContext nonObjectCtx = SecurityAnalysisContext.Create(
                Contract_CheckWitness.Nef, Contract_CheckWitness.Manifest, new JString("not-an-object"));
            Assert.IsNull(nonObjectCtx.ParsedDebugInfo);

            SecurityAnalysisContext malformedCtx = SecurityAnalysisContext.Create(
                Contract_CheckWitness.Nef,
                Contract_CheckWitness.Manifest,
                new JObject { ["methods"] = "invalid" });
            Assert.IsNull(malformedCtx.ParsedDebugInfo);

            JObject validDebugInfo = (JObject)JToken.Parse("""
            {
              "documents": ["Test.cs"],
              "methods": [
                {
                  "range": "0-10",
                  "sequence-points": ["0[0]1:1-1:5"]
                }
              ]
            }
            """)!;
            SecurityAnalysisContext validCtx = SecurityAnalysisContext.Create(
                Contract_CheckWitness.Nef, Contract_CheckWitness.Manifest, validDebugInfo);
            NeoDebugInfo? parsed = validCtx.ParsedDebugInfo;
            Assert.IsNotNull(parsed);
            Assert.AreSame(parsed, validCtx.ParsedDebugInfo);
        }

        [TestMethod]
        public void Test_Context_LazyInitializationAndSharedReuseAcrossAllPasses()
        {
            JObject validDebugInfo = (JObject)JToken.Parse("""
            {
              "documents": ["Reentrancy.cs"],
              "methods": [
                {
                  "range": "0-500",
                  "sequence-points": ["0[0]10:5-10:25"]
                }
              ]
            }
            """)!;
            SecurityAnalysisContext context = SecurityAnalysisContext.Create(
                Contract_Reentrancy.Nef, Contract_Reentrancy.Manifest, validDebugInfo);

            Assert.IsFalse(context.IsInstructionsCreated);
            Assert.IsFalse(context.IsBasicBlocksCreated);
            Assert.IsFalse(context.IsTryCatchFinallyCoverageCreated);
            Assert.IsFalse(context.IsReachableInstructionsCreated);
            Assert.IsFalse(context.IsParsedDebugInfoCreated);

            // Running an instruction-only analyzer does not construct CFG or try-catch coverage.
            _ = CheckWitnessAnalyzer.AnalyzeCheckWitness(context);
            Assert.IsTrue(context.IsInstructionsCreated);
            Assert.IsFalse(context.IsBasicBlocksCreated);
            Assert.IsFalse(context.IsTryCatchFinallyCoverageCreated);
            Assert.IsFalse(context.IsReachableInstructionsCreated);

            var cachedInstructions = context.Instructions;
            var cachedSortedOffsets = context.SortedMethodOffsets;

            // Running the full report initializes CFG, try-catch coverage, and reachable instructions once.
            SecurityAnalysisReport report = Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze(context);
            Assert.IsTrue(context.IsBasicBlocksCreated);
            Assert.IsTrue(context.IsTryCatchFinallyCoverageCreated);
            Assert.IsTrue(context.IsReachableInstructionsCreated);
            Assert.IsFalse(context.IsParsedDebugInfoCreated);

            Assert.AreSame(cachedInstructions, context.Instructions);
            Assert.AreSame(cachedSortedOffsets, context.SortedMethodOffsets);
            Assert.AreSame(context.BasicBlocks, context.TryCatchFinallyCoverage.contractInBasicBlocks);
            var basicBlocks1 = context.BasicBlocks;
            var basicBlocks2 = context.BasicBlocks;
            var tryCoverage1 = context.TryCatchFinallyCoverage;
            var tryCoverage2 = context.TryCatchFinallyCoverage;
            var reachable1 = context.ReachableInstructions;
            var reachable2 = context.ReachableInstructions;
            Assert.AreSame(basicBlocks1, basicBlocks2);
            Assert.AreSame(tryCoverage1, tryCoverage2);
            Assert.AreSame(reachable1, reachable2);

            // Formatting warnings triggers single lazy debug-info parse and reuses it.
            using var writer = new StringWriter();
            report.Print(writer);
            Assert.IsTrue(context.IsParsedDebugInfoCreated);
            Assert.IsNotNull(context.ParsedDebugInfo);
            StringAssert.Contains(writer.ToString(), "Reentrancy.cs:10:5");
        }

        [TestMethod]
        public void Test_Analyze_StructuredReportParityWithIndividualAnalyzers()
        {
            AssertReportMatchesIndividualAnalyzers(Contract_Reentrancy.Nef, Contract_Reentrancy.Manifest);
            AssertReportMatchesIndividualAnalyzers(Contract_WriteInTry.Nef, Contract_WriteInTry.Manifest);
            AssertReportMatchesIndividualAnalyzers(Contract_CheckWitness.Nef, Contract_CheckWitness.Manifest);
            AssertReportMatchesIndividualAnalyzers(Contract_MissingCheckWitness.Nef, Contract_MissingCheckWitness.Manifest);
            AssertReportMatchesIndividualAnalyzers(Contract_UnboundedOperation.Nef, Contract_UnboundedOperation.Manifest);

            const string callbackSource = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

public class CallbackContract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }
}";
            CompilationContext compiledCallback = TestHelper.CompileSingleContract(callbackSource);
            Assert.IsTrue(compiledCallback.Success);
            AssertReportMatchesIndividualAnalyzers(compiledCallback.CreateExecutable(), compiledCallback.CreateManifest());
        }

        [TestMethod]
        public void Test_AnalyzeWithPrint_MatchesReportPrintAndIndividualOutputs()
        {
            (NefFile nef, ContractManifest manifest)[] cases =
            [
                (Contract_Reentrancy.Nef, Contract_Reentrancy.Manifest),
                (Contract_WriteInTry.Nef, Contract_WriteInTry.Manifest),
                (Contract_CheckWitness.Nef, Contract_CheckWitness.Manifest),
                (Contract_MissingCheckWitness.Nef, Contract_MissingCheckWitness.Manifest),
                (Contract_UnboundedOperation.Nef, Contract_UnboundedOperation.Manifest)
            ];

            foreach ((NefFile nef, ContractManifest manifest) in cases)
            {
                string consoleOutput = CaptureAnalyzeWithPrintOutput(nef, manifest);

                SecurityAnalysisReport report = Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze(nef, manifest);
                using var reportWriter = new StringWriter();
                report.Print(reportWriter);

                string expected = BuildExpectedOutputFromIndividualAnalyzers(nef, manifest);
                Assert.AreEqual(expected, consoleOutput);
                Assert.AreEqual(expected, reportWriter.ToString());
            }
        }

        [TestMethod]
        public void Test_Report_UpdateAndDestroyCombined_PrintAndHasWarnings()
        {
            byte[] script =
            [
                (byte)OpCode.CALLT, 0x00, 0x00,
                (byte)OpCode.CALLT, 0x01, 0x00,
                (byte)OpCode.RET
            ];

            MethodToken[] tokens =
            [
                new MethodToken
                {
                    Hash = NativeContract.ContractManagement.Hash,
                    Method = "update",
                    ParametersCount = 3,
                    HasReturnValue = false,
                    CallFlags = CallFlags.WriteStates
                },
                new MethodToken
                {
                    Hash = NativeContract.ContractManagement.Hash,
                    Method = "destroy",
                    ParametersCount = 0,
                    HasReturnValue = false,
                    CallFlags = CallFlags.WriteStates
                }
            ];

            NefFile nef = CreateNefFile(script, tokens);
            ContractManifest manifest = CreateSingleMethodManifest("lifecycle", 0);

            SecurityAnalysisReport report = Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze(nef, manifest);
            Assert.IsTrue(report.CanUpdate);
            Assert.IsTrue(report.CanDestroy);
            Assert.IsTrue(report.HasWarnings);
            CollectionAssert.Contains(report.MissingCheckWitness.unauthenticatedLifecycleMethodNames.ToArray(), "lifecycle");

            using var writer = new StringWriter();
            report.Print(writer);
            string output = writer.ToString();
            StringAssert.Contains(output, "[SECURITY] This contract can be updated.");
            StringAssert.Contains(output, "[SECURITY] This contract can be destroyed.");
            Assert.IsFalse(output.Contains("cannot be updated"));
            Assert.AreEqual(CaptureAnalyzeWithPrintOutput(nef, manifest), output);
        }

        [TestMethod]
        public void Test_UpdateAnalyzer_SharedReachableInstructions_UnreachableAndNopParity()
        {
            // Removing the unreachable prefix would move the method entry to offset zero.
            byte[] unreachableScript =
            [
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.CALLT, 0x00, 0x00,
                (byte)OpCode.CALLT, 0xff, 0xff,
                (byte)OpCode.RET
            ];
            MethodToken[] updateToken =
            [
                new MethodToken
                {
                    Hash = NativeContract.ContractManagement.Hash,
                    Method = "update",
                    ParametersCount = 3,
                    HasReturnValue = false,
                    CallFlags = CallFlags.WriteStates
                }
            ];
            NefFile unreachableNef = CreateNefFile(unreachableScript, updateToken);
            ContractManifest unreachableManifest = CreateSingleMethodManifest("main", 1);
            byte[] originalScriptBytes = ((ReadOnlyMemory<byte>)unreachableNef.Script).ToArray();

            SecurityAnalysisContext unreachableCtx = SecurityAnalysisContext.Create(unreachableNef, unreachableManifest);
            Assert.IsFalse(UpdateAnalyzer.AnalyzeUpdate(unreachableCtx));
            Assert.IsFalse(UpdateAnalyzer.AnalyzeDestroy(unreachableCtx));
            CollectionAssert.AreEqual(originalScriptBytes, ((ReadOnlyMemory<byte>)unreachableNef.Script).ToArray());
            Assert.AreEqual(1, unreachableManifest.Abi.Methods[0].Offset);

            // NOP between PUSHDATA1 "update", PUSHDATA1 hash, and SYSCALL System.Contract.Call is still detected.
            byte[] updateBytes = Encoding.UTF8.GetBytes("update");
            byte[] hashBytes = NativeContract.ContractManagement.Hash.GetSpan().ToArray();
            List<byte> nopSeparatedScript = new();
            nopSeparatedScript.Add((byte)OpCode.PUSHDATA1);
            nopSeparatedScript.Add((byte)updateBytes.Length);
            nopSeparatedScript.AddRange(updateBytes);
            nopSeparatedScript.Add((byte)OpCode.NOP);
            nopSeparatedScript.Add((byte)OpCode.PUSHDATA1);
            nopSeparatedScript.Add((byte)hashBytes.Length);
            nopSeparatedScript.AddRange(hashBytes);
            nopSeparatedScript.Add((byte)OpCode.NOP);
            nopSeparatedScript.Add((byte)OpCode.SYSCALL);
            nopSeparatedScript.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Contract_Call.Hash));
            nopSeparatedScript.Add((byte)OpCode.RET);

            SecurityAnalysisContext nopCtx = SecurityAnalysisContext.Create(
                CreateNefFile(nopSeparatedScript.ToArray(), Array.Empty<MethodToken>()),
                CreateSingleMethodManifest("main", 0));
            Assert.IsTrue(UpdateAnalyzer.AnalyzeUpdate(nopCtx));
            Assert.IsFalse(UpdateAnalyzer.AnalyzeDestroy(nopCtx));
            var nopReachable1 = nopCtx.ReachableInstructions;
            var nopReachable2 = nopCtx.ReachableInstructions;
            Assert.AreSame(nopReachable1, nopReachable2);
        }

        [TestMethod]
        public void Test_HasWarnings_CoversAllIndividualWarningCategories()
        {
            // Recursive call only (UnboundedOperations.recursiveCallAddresses)
            byte[] recursiveScript =
            [
                (byte)OpCode.CALL_L, 0x00, 0x00, 0x00, 0x00,
                (byte)OpCode.RET
            ];
            SecurityAnalysisReport recursiveReport = Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze(
                CreateNefFile(recursiveScript, Array.Empty<MethodToken>()),
                CreateSingleMethodManifest("recurse", 0));
            Assert.IsTrue(recursiveReport.HasWarnings);
            Assert.AreEqual(1, recursiveReport.UnboundedOperations.recursiveCallAddresses.Count);

            // Reentrancy + WriteInTry sharing parsed debug info in a single report
            using ScriptBuilder sb = new();
            sb.Emit(OpCode.TRY, new byte[] { 15, 0 });
            sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
            sb.EmitSysCall(ApplicationEngine.System_Storage_Put);
            sb.Emit(OpCode.ENDTRY, new byte[] { 5 });
            sb.Emit(OpCode.DROP);
            sb.Emit(OpCode.ENDTRY, new byte[] { 2 });
            sb.Emit(OpCode.RET);

            JObject debugInfo = (JObject)JToken.Parse("""
            {
              "documents": ["Combined.cs"],
              "methods": [
                {
                  "range": "0-30",
                  "sequence-points": ["0[0]5:1-5:20"]
                }
              ]
            }
            """)!;
            SecurityAnalysisContext combinedCtx = SecurityAnalysisContext.Create(
                CreateNefFile(sb.ToArray(), Array.Empty<MethodToken>()),
                CreateSingleMethodManifest("combined", 0),
                debugInfo);
            SecurityAnalysisReport combinedReport = Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze(combinedCtx);
            Assert.IsTrue(combinedReport.HasWarnings);
            Assert.IsTrue(combinedReport.ReEntrancy.vulnerabilityPairs.Count > 0);
            Assert.IsTrue(combinedReport.WriteInTry.Vulnerabilities.Count > 0);
            Assert.IsFalse(combinedCtx.IsParsedDebugInfoCreated);

            using var writer = new StringWriter();
            combinedReport.Print(writer);
            Assert.IsTrue(combinedCtx.IsParsedDebugInfoCreated);
            StringAssert.Contains(writer.ToString(), "Combined.cs:5:1");
        }

        private static void AssertReportMatchesIndividualAnalyzers(NefFile nef, ContractManifest manifest)
        {
            SecurityAnalysisReport report = Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.Analyze(nef, manifest);

            var expectedReentrancy = ReEntrancyAnalyzer.AnalyzeSingleContractReEntrancy(nef, manifest);
            var expectedWriteInTry = WriteInTryAnalyzer.AnalyzeWriteInTry(nef, manifest);
            var expectedTokenCallbacks = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(nef, manifest);
            var expectedCheckWitness = CheckWitnessAnalyzer.AnalyzeCheckWitness(nef, manifest);
            var expectedMissingCheckWitness = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(nef, manifest);
            var expectedUnbounded = UnboundedOperationAnalyzer.AnalyzeUnboundedOperations(nef, manifest);
            bool expectedCanUpdate = UpdateAnalyzer.AnalyzeUpdate(nef, manifest);
            bool expectedCanDestroy = UpdateAnalyzer.AnalyzeDestroy(nef, manifest);

            CollectionAssert.AreEquivalent(
                expectedReentrancy.vulnerabilityPairs.Keys.Select(b => b.startAddr).ToArray(),
                report.ReEntrancy.vulnerabilityPairs.Keys.Select(b => b.startAddr).ToArray());
            CollectionAssert.AreEquivalent(
                expectedWriteInTry.Vulnerabilities.Keys.Select(b => b.startAddr).ToArray(),
                report.WriteInTry.Vulnerabilities.Keys.Select(b => b.startAddr).ToArray());
            CollectionAssert.AreEqual(
                expectedTokenCallbacks.vulnerableMethodNames.ToArray(),
                report.TokenCallbacks.vulnerableMethodNames.ToArray());
            CollectionAssert.AreEqual(
                expectedCheckWitness.droppedCheckWitnessResults.ToArray(),
                report.CheckWitness.droppedCheckWitnessResults.ToArray());
            CollectionAssert.AreEqual(
                expectedMissingCheckWitness.vulnerableMethodNames.ToArray(),
                report.MissingCheckWitness.vulnerableMethodNames.ToArray());
            CollectionAssert.AreEqual(
                expectedMissingCheckWitness.unauthenticatedLifecycleMethodNames.ToArray(),
                report.MissingCheckWitness.unauthenticatedLifecycleMethodNames.ToArray());
            CollectionAssert.AreEqual(
                expectedUnbounded.backwardJumpAddresses.ToArray(),
                report.UnboundedOperations.backwardJumpAddresses.ToArray());
            CollectionAssert.AreEqual(
                expectedUnbounded.recursiveCallAddresses.ToArray(),
                report.UnboundedOperations.recursiveCallAddresses.ToArray());
            Assert.AreEqual(expectedCanUpdate, report.CanUpdate);
            Assert.AreEqual(expectedCanDestroy, report.CanDestroy);
            Assert.IsTrue(report.HasWarnings);
        }

        private static string BuildExpectedOutputFromIndividualAnalyzers(NefFile nef, ContractManifest manifest)
        {
            using var writer = new StringWriter();
            string[] warnings =
            [
                ReEntrancyAnalyzer.AnalyzeSingleContractReEntrancy(nef, manifest).GetWarningInfo(print: false),
                WriteInTryAnalyzer.AnalyzeWriteInTry(nef, manifest).GetWarningInfo(print: false),
                TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(nef, manifest).GetWarningInfo(print: false),
                CheckWitnessAnalyzer.AnalyzeCheckWitness(nef, manifest).GetWarningInfo(print: false),
                MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(nef, manifest).GetWarningInfo(print: false),
                UnboundedOperationAnalyzer.AnalyzeUnboundedOperations(nef, manifest).GetWarningInfo(print: false)
            ];
            foreach (string warning in warnings)
            {
                if (!string.IsNullOrEmpty(warning))
                    writer.Write(warning);
            }

            bool canUpdate = UpdateAnalyzer.AnalyzeUpdate(nef, manifest);
            bool canDestroy = UpdateAnalyzer.AnalyzeDestroy(nef, manifest);
            if (canUpdate)
                writer.WriteLine("[SECURITY] This contract can be updated.");
            if (canDestroy)
                writer.WriteLine("[SECURITY] This contract can be destroyed.");
            if (!canUpdate && !canDestroy)
                writer.WriteLine("[SECURITY] This contract cannot be updated or destroyed, or maybe you used abstract code styles to do so.");

            return writer.ToString();
        }

        private static NefFile CreateNefFile(byte[] script, MethodToken[] tokens)
        {
            return new NefFile
            {
                Compiler = "test",
                Source = "test.cs",
                Tokens = tokens,
                Script = script
            };
        }

        private static ContractManifest CreateSingleMethodManifest(string methodName, int offset)
        {
            return new ContractManifest
            {
                Name = "TestContract",
                Groups = Array.Empty<ContractGroup>(),
                SupportedStandards = Array.Empty<string>(),
                Abi = new ContractAbi
                {
                    Methods =
                    [
                        new ContractMethodDescriptor
                        {
                            Name = methodName,
                            Offset = offset,
                            Parameters = Array.Empty<ContractParameterDefinition>(),
                            ReturnType = ContractParameterType.Void,
                            Safe = false
                        }
                    ],
                    Events = Array.Empty<ContractEventDescriptor>()
                },
                Permissions = Array.Empty<ContractPermission>(),
                Trusts = WildcardContainer<ContractPermissionDescriptor>.Create(),
                Extra = null
            };
        }

        private static string CaptureAnalyzeWithPrintOutput(NefFile nef, ContractManifest manifest)
        {
            var stdout = new StringWriter();
            TextWriter originalOut = Console.Out;
            try
            {
                Console.SetOut(stdout);
                Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.AnalyzeWithPrint(nef, manifest, null);
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            return stdout.ToString();
        }
    }
}
