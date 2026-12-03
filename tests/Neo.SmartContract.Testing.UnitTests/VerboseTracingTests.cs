// Copyright (C) 2015-2026 The Neo Project.
//
// VerboseTracingTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications, are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.SmartContract.Testing.UnitTests
{
    [TestClass]
    public class VerboseTracingTests
    {
        public class StorageContract : SmartContract
        {
            protected StorageContract(SmartContractInitialize initialize) : base(initialize) { }
        }

        /// <summary>
        /// Fails the test as soon as anything is written: proves that a disabled tracer
        /// does not touch the output at all.
        /// </summary>
        private sealed class ThrowingWriter : TextWriter
        {
            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
            public override void Write(char value) => throw new InvalidOperationException("Trace output was written while tracing is disabled.");
            public override void Write(string? value) => throw new InvalidOperationException("Trace output was written while tracing is disabled.");
            public override void WriteLine(string? value) => throw new InvalidOperationException("Trace output was written while tracing is disabled.");
        }

        /// <summary>
        /// Start of a trace line: indentation followed by the event name column.
        /// </summary>
        private static string StartOf(TraceEventKind kind, int depth, bool colors = false) =>
            ExecutionTraceFormatter.Indent(depth)
            + (colors ? ExecutionTraceFormatter.ColorOf(kind) : string.Empty)
            + ExecutionTraceFormatter.NameOf(kind).PadRight(ExecutionTraceFormatter.EventWidth)
            + (colors ? ExecutionTraceFormatter.ResetColor : string.Empty);

        /// <summary>
        /// True when the line starts with the given fixed-width event name.
        /// </summary>
        private static bool StartsWithEvent(string line, TraceEventKind kind) =>
            line.TrimStart().StartsWith(ExecutionTraceFormatter.NameOf(kind).PadRight(ExecutionTraceFormatter.EventWidth), StringComparison.Ordinal);

        /// <summary>
        /// Parses the number of an aligned trace column such as "gas=       226".
        /// </summary>
        private static BigInteger FieldOf(string line, string name)
        {
            var start = line.IndexOf(name, StringComparison.Ordinal) + name.Length;
            return BigInteger.Parse(line[start..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], CultureInfo.InvariantCulture);
        }

        [TestMethod]
        public void NoneIsSilentAndBasicTracesResultsLogsAndEvents()
        {
            TestEngine engine = new(true);
            var contract = DeployStorageContract(engine);
            using var output = new StringWriter();
            engine.TraceOutput = output;

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(contract.Hash, "readWrite");
            engine.Execute(script.ToArray());
            Assert.AreEqual(string.Empty, output.ToString());

            engine.Verbose = VerboseLevel.Basic;
            engine.Execute(script.ToArray());
            var trace = output.ToString();

            // Literal expectations pin the column layout (16 characters before the details).
            StringAssert.Contains(trace, "EXECUTION START script=");
            StringAssert.Contains(trace, "EXECUTION END   state=HALT gas=");
            StringAssert.Contains(trace, "LOG             script=");
            StringAssert.Contains(trace, "message=hello");
            StringAssert.Contains(trace, "EVENT           script=");
            StringAssert.Contains(trace, "name=traceEvent state=[]");
            Assert.IsFalse(trace.Contains("CALL"));
            Assert.IsFalse(trace.Contains("STORAGE "));
            Assert.IsFalse(trace.Contains("INSTRUCTION"));
        }

        [TestMethod]
        public void DetailedTracesContractCallsReturnsAndStorageOperations()
        {
            TestEngine engine = new(true);
            var contract = DeployStorageContract(engine);
            using var output = new StringWriter();
            engine.TraceOutput = output;
            engine.Verbose = VerboseLevel.Detailed;

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(contract.Hash, "readWrite");
            var result = engine.Execute(script.ToArray());
            var trace = output.ToString();

            Assert.AreEqual("value", result.GetString());
            StringAssert.Contains(trace, "CALL            depth=1 script=");
            StringAssert.Contains(trace, "  CALL            depth=2 script=");
            StringAssert.Contains(trace, "RETURN          depth=1 script=");
            StringAssert.Contains(trace, StartOf(TraceEventKind.StorageWrite, 2) + "depth=2 script=");
            StringAssert.Contains(trace, "key=0x6B6579 value=0x76616C7565");
            StringAssert.Contains(trace, StartOf(TraceEventKind.StorageRead, 2) + "depth=2 script=");
            StringAssert.Contains(trace, StartOf(TraceEventKind.StorageDelete, 2) + "depth=2 script=");
            Assert.IsFalse(trace.Contains("INSTRUCTION"));
        }

        [TestMethod]
        public void TraceIncludesInstructionGasAndEvaluationStack()
        {
            TestEngine engine = new(true);
            using var output = new StringWriter();
            engine.TraceOutput = output;
            engine.Verbose = VerboseLevel.Trace;

            using var script = new ScriptBuilder();
            script.EmitPush(1);
            script.EmitPush(2);
            script.Emit(OpCode.ADD);
            var result = engine.Execute(script.ToArray());
            var trace = output.ToString();

            Assert.AreEqual(3, result.GetInteger());
            StringAssert.Contains(trace, StartOf(TraceEventKind.Instruction, 1) + "depth=1 offset=   0 opcode=PUSH1        gas=");
            StringAssert.Contains(trace, "depth=1 offset=   2 opcode=ADD          gas=");
            StringAssert.Contains(trace, "delta=");
            StringAssert.Contains(trace, "stack=[2, 1]");
            StringAssert.Contains(trace, StartOf(TraceEventKind.Call, 1) + "depth=1 script=");
            StringAssert.Contains(trace, StartOf(TraceEventKind.ExecutionEnd, 0) + "state=HALT");
        }

        [TestMethod]
        public void InstructionGasDeltaContinuesAcrossContractCalls()
        {
            TestEngine engine = new(true);
            var contract = DeployStorageContract(engine);
            using var output = new StringWriter();
            engine.TraceOutput = output;
            engine.Verbose = VerboseLevel.Trace;

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(contract.Hash, "readWrite");
            engine.Execute(script.ToArray());

            // FeeConsumed keeps growing across CALL/RETURN, so the first traced
            // instruction of every context must report the gas consumed since the
            // previous traced instruction instead of a reset zero delta.
            var lastGas = default(BigInteger?);
            var nonZeroDeltaAfterSwitch = false;
            var afterSwitch = false;
            foreach (var line in output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
            {
                if (StartsWithEvent(line, TraceEventKind.Call) || StartsWithEvent(line, TraceEventKind.Return))
                {
                    afterSwitch = true;
                }
                else if (StartsWithEvent(line, TraceEventKind.Instruction))
                {
                    var gas = FieldOf(line, "gas=");
                    var delta = FieldOf(line, "delta=");
                    var expected = lastGas is { } previous ? gas - previous : 0;
                    Assert.AreEqual(expected, delta, line);
                    if (afterSwitch && delta != 0) nonZeroDeltaAfterSwitch = true;
                    afterSwitch = false;
                    lastGas = gas;
                }
            }

            Assert.IsTrue(nonZeroDeltaAfterSwitch, "The first instruction after a CALL/RETURN reported a zero delta.");
        }

        [TestMethod]
        public void BasicTracesFaultBeforeThrowing()
        {
            TestEngine engine = new(true);
            using var output = new StringWriter();
            engine.TraceOutput = output;
            engine.Verbose = VerboseLevel.Basic;

            using var script = new ScriptBuilder();
            script.EmitPush(1);
            script.EmitPush(0);
            script.Emit(OpCode.DIV);

            Assert.ThrowsExactly<TestException>(() => engine.Execute(script.ToArray()));
            StringAssert.Contains(output.ToString(), "EXECUTION END   state=FAULT gas=");
            StringAssert.Contains(output.ToString(), "error=Attempted to divide by zero.");
        }

        [TestMethod]
        public void TraceLinesAreIndentedByDepthAndAlignedInColumns()
        {
            TestEngine engine = new(true);
            var contract = DeployStorageContract(engine);
            using var output = new StringWriter();
            engine.TraceOutput = output;
            engine.Verbose = VerboseLevel.Trace;

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(contract.Hash, "readWrite");
            engine.Execute(script.ToArray());
            var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

            Assert.AreEqual("EXECUTION START", lines[0][..ExecutionTraceFormatter.EventWidth].TrimEnd());
            foreach (var line in lines.Where(l => l.Contains("depth=")))
            {
                var content = line.TrimStart();
                // Details always start at the same column behind the event name.
                Assert.IsTrue(content.Length > ExecutionTraceFormatter.EventWidth, line);
                Assert.AreEqual(' ', content[ExecutionTraceFormatter.EventWidth - 1], line);

                var depth = int.Parse(content.Split("depth=")[1].Split(' ')[0]);
                Assert.AreEqual(ExecutionTraceFormatter.Indent(depth), line[..(line.Length - content.Length)], line);
            }

            // The entry script is not indented, the contract it calls is indented once.
            Assert.IsTrue(lines.Any(l => l.StartsWith("INSTRUCTION     depth=1", StringComparison.Ordinal)));
            Assert.IsTrue(lines.Any(l => l.StartsWith("  INSTRUCTION     depth=2", StringComparison.Ordinal)));
        }

        [TestMethod]
        public void TraceColorsWrapEventNamesOnly()
        {
            TestEngine engine = new(true);
            var contract = DeployStorageContract(engine);
            using var output = new StringWriter();
            engine.TraceOutput = output;
            engine.Verbose = VerboseLevel.Detailed;
            engine.TraceColors = true;

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(contract.Hash, "readWrite");
            engine.Execute(script.ToArray());
            var trace = output.ToString();

            Assert.IsFalse(ExecutionTraceFormatter.Format(TraceEventKind.Call, 1, "x").Contains('\x1b'));
            StringAssert.Contains(trace, StartOf(TraceEventKind.ExecutionStart, 0, colors: true) + "script=");
            StringAssert.Contains(trace, StartOf(TraceEventKind.Call, 1, colors: true) + "depth=1 script=");
            StringAssert.Contains(trace, StartOf(TraceEventKind.StorageWrite, 2, colors: true) + "depth=2 script=");
            StringAssert.Contains(trace, StartOf(TraceEventKind.Return, 1, colors: true) + "depth=1 script=");

            // The color ends right after the name; the details are plain text.
            var lastLine = trace.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)[^1];
            Assert.IsTrue(lastLine.StartsWith(StartOf(TraceEventKind.ExecutionEnd, 0, colors: true) + "state=HALT gas=", StringComparison.Ordinal), lastLine);
            Assert.AreEqual(2, lastLine.Split("\x1b").Length - 1, lastLine);
        }

        [TestMethod]
        public void DisabledTracingNeverTouchesTraceOutput()
        {
            TestEngine engine = new(true)
            {
                TraceOutput = new ThrowingWriter(),
                Verbose = VerboseLevel.None,
                TraceColors = true
            };
            var contract = DeployStorageContract(engine);

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(contract.Hash, "readWrite");

            // Neither the deployment above nor this execution may write anything.
            Assert.AreEqual("value", engine.Execute(script.ToArray()).GetString());
        }

        private static StorageContract DeployStorageContract(TestEngine engine)
        {
            using var script = new ScriptBuilder();
            script.Emit(OpCode.INITSLOT, new byte[] { 1, 0 });
            script.EmitPush("hello");
            script.EmitSysCall(ApplicationEngine.System_Runtime_Log);
            script.EmitPush(0);
            script.Emit(OpCode.PACK);
            script.EmitPush("traceEvent");
            script.EmitSysCall(ApplicationEngine.System_Runtime_Notify);
            script.EmitPush("value");
            script.EmitPush("key");
            script.EmitSysCall(ApplicationEngine.System_Storage_GetContext);
            script.EmitSysCall(ApplicationEngine.System_Storage_Put);
            script.EmitPush("key");
            script.EmitSysCall(ApplicationEngine.System_Storage_GetContext);
            script.EmitSysCall(ApplicationEngine.System_Storage_Get);
            script.Emit(OpCode.STLOC0);
            script.EmitPush("key");
            script.EmitSysCall(ApplicationEngine.System_Storage_GetContext);
            script.EmitSysCall(ApplicationEngine.System_Storage_Delete);
            script.Emit(OpCode.LDLOC0);
            script.Emit(OpCode.RET);

            var nef = new NefFile
            {
                Compiler = "test",
                Source = string.Empty,
                Script = script.ToArray(),
                Tokens = []
            };
            nef.CheckSum = NefFile.ComputeChecksum(nef);
            var manifest = new ContractManifest
            {
                Name = "StorageContract",
                Groups = [],
                SupportedStandards = [],
                Abi = new ContractAbi
                {
                    Methods =
                    [
                        new ContractMethodDescriptor
                        {
                            Name = "readWrite",
                            Offset = 0,
                            ReturnType = ContractParameterType.ByteArray,
                            Parameters = [],
                            Safe = false
                        }
                    ],
                    Events =
                    [
                        new ContractEventDescriptor
                        {
                            Name = "traceEvent",
                            Parameters = []
                        }
                    ]
                },
                Permissions = [ContractPermission.DefaultPermission],
                Trusts = WildcardContainer<ContractPermissionDescriptor>.Create(),
                Extra = null
            };

            return engine.Deploy<StorageContract>(nef, manifest);
        }
    }
}
