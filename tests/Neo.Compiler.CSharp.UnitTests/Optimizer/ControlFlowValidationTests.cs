// Copyright (C) 2015-2026 The Neo Project.
//
// ControlFlowValidationTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.ControlFlow;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using ControlFlowJumpTarget = Neo.Compiler.ControlFlow.JumpTarget;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer
{
    [TestClass]
    public class ControlFlowValidationTests
    {
        [TestMethod]
        public void FindAllJumpAndTrySourceToTargets_ThrowsBadScriptForInvalidJumpTarget()
        {
            var script = new Script(new byte[] { (byte)OpCode.JMP, 0x03, (byte)OpCode.RET });

            var exception = Assert.ThrowsExactly<BadScriptException>(() =>
                ControlFlowJumpTarget.FindAllJumpAndTrySourceToTargets(script));

            StringAssert.Contains(exception.Message, "JMP");
            StringAssert.Contains(exception.Message, "3");
        }

        [TestMethod]
        public void FindAllJumpAndTrySourceToTargets_ThrowsBadScriptForInvalidTryTarget()
        {
            var script = new Script(new byte[] { (byte)OpCode.TRY, 0x02, 0x00, (byte)OpCode.RET });

            var exception = Assert.ThrowsExactly<BadScriptException>(() =>
                ControlFlowJumpTarget.FindAllJumpAndTrySourceToTargets(script));

            StringAssert.Contains(exception.Message, "TRY");
            StringAssert.Contains(exception.Message, "2");
        }

        [TestMethod]
        public void ComputeJumpTarget_ThrowsBadScriptForDynamicCall()
        {
            var instruction = new Script(new byte[] { (byte)OpCode.CALLA }).GetInstruction(0);

            var exception = Assert.ThrowsExactly<BadScriptException>(() =>
                ControlFlowJumpTarget.ComputeJumpTarget(0, instruction));

            StringAssert.Contains(exception.Message, "CALLA");
        }

        [TestMethod]
        public void ComputeJumpTarget_ThrowsBadScriptForNonJumpInstruction()
        {
            var instruction = new Script(new byte[] { (byte)OpCode.NOP }).GetInstruction(0);

            var exception = Assert.ThrowsExactly<BadScriptException>(() =>
                ControlFlowJumpTarget.ComputeJumpTarget(0, instruction));

            StringAssert.Contains(exception.Message, "NOP");
        }

        [TestMethod]
        public void ComputeTryTarget_ThrowsBadScriptForNonTryInstruction()
        {
            var instruction = new Script(new byte[] { (byte)OpCode.RET }).GetInstruction(0);

            var exception = Assert.ThrowsExactly<BadScriptException>(() =>
                ControlFlowJumpTarget.ComputeTryTarget(0, instruction));

            StringAssert.Contains(exception.Message, "RET");
        }

        [TestMethod]
        public void InstructionCoverage_ThrowsBadScriptForTooDeepCallChain()
        {
            var script = new List<byte>();
            for (int i = 0; i <= InstructionCoverage.MaxControlFlowAnalysisDepth; i++)
            {
                script.Add((byte)OpCode.CALL);
                script.Add(0x02);
            }
            script.Add((byte)OpCode.RET);

            var exception = Assert.ThrowsExactly<BadScriptException>(() => new InstructionCoverage(CreateNefFile(script.ToArray()), CreateManifest()));

            StringAssert.Contains(exception.Message, "Control flow analysis depth");
        }

        [TestMethod]
        public void InstructionCoverage_ThrowsBadScriptInsteadOfOverflowingForVeryDeepCallChain()
        {
            const int chainLength = 50_000;
            var script = new List<byte>();
            for (int i = 0; i < chainLength; i++)
            {
                script.Add((byte)OpCode.CALL);
                script.Add(0x02);
            }
            script.Add((byte)OpCode.RET);

            var exception = Assert.ThrowsExactly<BadScriptException>(() => new InstructionCoverage(CreateNefFile(script.ToArray()), CreateManifest()));

            StringAssert.Contains(exception.Message, "Control flow analysis depth");
        }

        [TestMethod]
        public void InstructionCoverage_ThrowsBadScriptInsteadOfOverflowingForVeryDeepConditionalChain()
        {
            const int chainLength = 50_000;
            int returnAddress = chainLength * 5;
            var script = new List<byte>();
            for (int i = 0; i < chainLength; i++)
            {
                int instructionAddress = script.Count;
                script.Add((byte)OpCode.JMPIF_L);
                script.AddRange(BitConverter.GetBytes(returnAddress - instructionAddress));
            }
            script.Add((byte)OpCode.RET);

            var exception = Assert.ThrowsExactly<BadScriptException>(() => new InstructionCoverage(CreateNefFile(script.ToArray()), CreateManifest()));

            StringAssert.Contains(exception.Message, "Control flow analysis depth");
        }

        [TestMethod]
        public void InstructionCoverage_ThrowsBadScriptInsteadOfOverflowingForDeeplyNestedTry()
        {
            int tryCount = InstructionCoverage.MaxControlFlowAnalysisDepth + 1;
            int finallyAddress = tryCount * 9 + 1;
            var script = new List<byte>();
            for (int i = 0; i < tryCount; i++)
            {
                int instructionAddress = script.Count;
                script.Add((byte)OpCode.TRY_L);
                script.AddRange(BitConverter.GetBytes(0));
                script.AddRange(BitConverter.GetBytes(finallyAddress - instructionAddress));
            }
            script.Add((byte)OpCode.RET);
            script.Add((byte)OpCode.ENDFINALLY);

            var exception = Assert.ThrowsExactly<BadScriptException>(() => new InstructionCoverage(CreateNefFile(script.ToArray()), CreateManifest()));

            StringAssert.Contains(exception.Message, "Control flow analysis depth");
        }

        [TestMethod]
        public void InstructionCoverage_AllowsReasonableCallChain()
        {
            byte[] script =
            [
                (byte)OpCode.CALL, 0x02,
                (byte)OpCode.CALL, 0x02,
                (byte)OpCode.RET
            ];

            var coverage = new InstructionCoverage(CreateNefFile(script), CreateManifest());

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[2]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[4]);
        }

        [TestMethod]
        public void InstructionCoverage_AbortRemainsTerminalInsideTry()
        {
            AssertAbortRemainsTerminalInsideTry(OpCode.ABORT);
        }

        [TestMethod]
        public void InstructionCoverage_AbortMsgRemainsTerminalInsideTry()
        {
            AssertAbortRemainsTerminalInsideTry(OpCode.ABORTMSG);
        }

        [TestMethod]
        public void InstructionCoverage_ThrowEntersExceptionHandlers()
        {
            var coverage = CreateTryCatchFinallyCoverage(OpCode.THROW);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[6]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[9]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[11]);
        }

        [TestMethod]
        [DataRow(OpCode.THROW, OpCode.NOP, BranchType.THROW)]
        [DataRow(OpCode.THROW, OpCode.ABORT, BranchType.ABORT)]
        [DataRow(OpCode.ABORT, OpCode.NOP, BranchType.ABORT)]
        public void CatchTerminationPreservesFaultThroughFinally(OpCode catchExit, OpCode finallyExit, BranchType expected)
        {
            byte[] script =
            [
                (byte)OpCode.TRY, 0x06, 0x09,
                (byte)OpCode.PUSH0, (byte)OpCode.THROW, (byte)OpCode.NOP,
                (byte)OpCode.DROP, (byte)OpCode.PUSH1, (byte)catchExit,
                (byte)finallyExit, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(expected, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[11]);
            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var handler = System.Linq.Enumerable.Single(handlers.allTry.Values);
            Assert.IsTrue(handler.catchBlocks.Contains(handler.catchBlock!));
            Assert.AreEqual(catchExit != OpCode.ABORT, handler.finallyBlocks.Contains(handler.finallyBlock!));
            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }

        [TestMethod]
        [DataRow(OpCode.NOP, BranchType.THROW)]
        [DataRow(OpCode.ABORT, BranchType.ABORT)]
        public void ThrowInsideNestedFinallyWithinCatchCoversOuterFinally(OpCode outerFinallyOp, BranchType expected)
        {
            // Outer TRY (catch=6, finally=16):
            //   0: TRY +6, +16
            //   3: PUSH0
            //   4: THROW
            //   5: NOP
            //   6: DROP          (outer catch)
            //   7: TRY 0, +5     (inner try-finally inside outer catch, finally=12)
            //  10: ENDTRY +4     (to 14)
            //  12: PUSH1         (inner finally throws)
            //  13: THROW
            //  14: ENDTRY +4     (to 18)
            //  16: <outerFinallyOp>
            //  17: ENDFINALLY
            //  18: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x06, 0x10,
                (byte)OpCode.PUSH0, (byte)OpCode.THROW, (byte)OpCode.NOP,
                (byte)OpCode.DROP,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.PUSH1, (byte)OpCode.THROW,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)outerFinallyOp, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(expected, coverage.coveredMap[0]);

            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var outerTry = handlers.allTry[handlers.contractInBasicBlocks.basicBlocksByStartAddr[3]];
            Assert.IsNotNull(outerTry.finallyBlock);
            Assert.IsTrue(outerTry.finallyBlocks.Contains(outerTry.finallyBlock!),
                "Outer finally block must be covered when THROW unwinds out of a nested finally inside catch.");

            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }

        [TestMethod]
        public void UncaughtThrowThroughInnerFinallyReachesEnclosingCatch()
        {
            //   0: TRY +13, 0        (catch = 13)
            //   3: TRY 0, +5         (inner try-finally, finally = 8)
            //   6: PUSH0
            //   7: THROW
            //   8: NOP               (inner finally)
            //   9: ENDFINALLY
            //  10: ENDTRY +7         (to 17)
            //  12: NOP
            //  13: DROP              (outer catch)
            //  14: PUSH1
            //  15: ENDTRY +2         (to 17)
            //  17: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x0D, 0x00,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.PUSH0, (byte)OpCode.THROW,
                (byte)OpCode.NOP, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ENDTRY, 0x07,
                (byte)OpCode.NOP,
                (byte)OpCode.DROP, (byte)OpCode.PUSH1, (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var outerTry = handlers.allTry[handlers.contractInBasicBlocks.basicBlocksByStartAddr[3]];
            Assert.IsNotNull(outerTry.catchBlock);
            Assert.IsTrue(outerTry.catchBlocks.Contains(outerTry.catchBlock!),
                "Outer catch block must be covered when an inner try-finally propagates an uncaught exception.");
            Assert.IsTrue(outerTry.endingBlocks.Contains(handlers.contractInBasicBlocks.basicBlocksByStartAddr[17]));

            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(1, engine.ResultStack.Count);
            Assert.AreEqual(System.Numerics.BigInteger.One, engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        [DataRow(OpCode.PUSH0, VMState.FAULT)]
        [DataRow(OpCode.PUSH1, VMState.HALT)]
        public void NormalFinallyContinuationIsCoveredAfterExceptionalVisit(OpCode condition, VMState expected)
        {
            // Visit the throwing path first, then the normal ENDTRY path.
            // Both paths share the finally at 10 and only ENDTRY continues to 12.
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x0A,
                (byte)condition, (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.PUSH0, (byte)OpCode.THROW,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.NOP, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.PUSH1, (byte)OpCode.RET
            ];
            var coverage = new TryCatchFinallyCoverage(CreateNefFile(script), CreateManifest());
            var blocks = coverage.contractInBasicBlocks.basicBlocksByStartAddr;
            var scope = coverage.allTry[blocks[3]];
            Assert.IsTrue(scope.endingBlocks.SetEquals([blocks[12]]));

            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(expected, engine.Execute());
        }

        [TestMethod]
        [DataRow(OpCode.PUSH0, 1)]
        [DataRow(OpCode.PUSH1, 2)]
        public void AllNormalFinallyContinuationsAreCovered(OpCode condition, int expected)
        {
            // A single finally can be entered by ENDTRY instructions with distinct targets.
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x0A,
                (byte)condition, (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.ENDTRY, 0x06,
                (byte)OpCode.ENDTRY, 0x06,
                (byte)OpCode.NOP, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.PUSH1, (byte)OpCode.RET,
                (byte)OpCode.PUSH2, (byte)OpCode.RET
            ];
            var coverage = new TryCatchFinallyCoverage(CreateNefFile(script), CreateManifest());
            var blocks = coverage.contractInBasicBlocks.basicBlocksByStartAddr;
            var scope = coverage.allTry[blocks[3]];
            Assert.IsTrue(scope.endingBlocks.SetEquals([blocks[12], blocks[14]]));

            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(new System.Numerics.BigInteger(expected), engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        [DataRow(OpCode.PUSH0, VMState.FAULT)]
        [DataRow(OpCode.PUSH1, VMState.HALT)]
        public void NestedTryInFinallyPreservesOuterContinuation(OpCode condition, VMState expected)
        {
            // The inner TRY at 10 must be revisited for each enclosing finally context.
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x0A,
                (byte)condition, (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.PUSH0, (byte)OpCode.THROW,
                (byte)OpCode.ENDTRY, 0x0A,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.NOP, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.PUSH1, (byte)OpCode.RET
            ];
            var coverage = new TryCatchFinallyCoverage(CreateNefFile(script), CreateManifest());
            var blocks = coverage.contractInBasicBlocks.basicBlocksByStartAddr;
            var outerScope = coverage.allTry[blocks[3]];
            var innerScope = coverage.allTry[blocks[13]];
            Assert.IsTrue(outerScope.endingBlocks.SetEquals([blocks[18]]));
            Assert.IsTrue(outerScope.nestedTrysInFinally.Contains(innerScope));
            Assert.IsTrue(innerScope.endingBlocks.SetEquals([blocks[17]]));

            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(expected, engine.Execute());
        }

        [TestMethod]
        public void RecursiveCallWithTryDoesNotGrowTraversalContextIndefinitely()
        {
            // The helper at 4 calls itself once, re-entering the same static TRY.
            byte[] script =
            [
                (byte)OpCode.PUSH0, (byte)OpCode.CALL, 0x03, (byte)OpCode.RET,
                (byte)OpCode.TRY, 0x00, 0x0A,
                (byte)OpCode.JMPIF, 0x05,
                (byte)OpCode.PUSH1, (byte)OpCode.CALL, 0xFA,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.NOP, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.RET
            ];
            var coverage = new TryCatchFinallyCoverage(CreateNefFile(script), CreateManifest());
            var blocks = coverage.contractInBasicBlocks.basicBlocksByStartAddr;
            Assert.IsTrue(coverage.allTry[blocks[7]].endingBlocks.Contains(blocks[16]));

            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.HALT, engine.Execute());
        }

        [TestMethod]
        [DataRow(OpCode.NOP, BranchType.THROW)]
        [DataRow(OpCode.ABORT, BranchType.ABORT)]
        public void UncaughtThrowRunsFinallyWithoutReachingContinuation(OpCode finallyExit, BranchType expected)
        {
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.PUSH0, (byte)OpCode.THROW,
                (byte)finallyExit, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(expected, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[7]);
            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var handler = System.Linq.Enumerable.Single(handlers.allTry.Values);
            Assert.AreEqual(0, handler.catchBlocks.Count);
            Assert.IsTrue(handler.finallyBlocks.Contains(handler.finallyBlock!));
            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }

        [TestMethod]
        public void NormalTryFinallyKeepsItsContinuationReachable()
        {
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x06,
                (byte)OpCode.NOP, (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.PUSH1, (byte)OpCode.ENDFINALLY,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[8]);
            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var handler = System.Linq.Enumerable.Single(handlers.allTry.Values);
            Assert.IsTrue(handler.finallyBlocks.Contains(handler.finallyBlock!));
            Assert.IsTrue(handler.endingBlocks.Contains(handlers.contractInBasicBlocks.basicBlocksByStartAddr[8]));
            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(1, engine.ResultStack.Count);
            Assert.AreEqual(System.Numerics.BigInteger.One, engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        [DataRow(OpCode.THROW, OpCode.THROW, BranchType.THROW)]
        [DataRow(OpCode.THROW, OpCode.ABORT, BranchType.THROW)]
        [DataRow(OpCode.ABORT, OpCode.ABORT, BranchType.ABORT)]
        public void ConditionalCatchTerminationHasNoSuccessfulPath(OpCode leftExit, OpCode rightExit, BranchType expected)
        {
            byte[] script =
            [
                (byte)OpCode.TRY, 0x06, 0x00,
                (byte)OpCode.PUSH0, (byte)OpCode.THROW, (byte)OpCode.NOP,
                (byte)OpCode.DROP, (byte)OpCode.PUSH0, (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.PUSH0, (byte)leftExit,
                (byte)OpCode.PUSH1, (byte)rightExit,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(expected, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[14]);
            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var handler = System.Linq.Enumerable.Single(handlers.allTry.Values);
            Assert.IsTrue(handler.catchBlocks.Contains(handlers.contractInBasicBlocks.basicBlocksByStartAddr[10]));
            Assert.IsTrue(handler.catchBlocks.Contains(handlers.contractInBasicBlocks.basicBlocksByStartAddr[12]));
            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ExceptionEntryPointsPreserveHandlerAndAbortSemantics(bool hasHandler)
        {
            var nef = CreateNefFile(CreateTryCatchFinallyScript(OpCode.THROW));
            var manifest = CreateManifest();
            manifest.Abi.Methods[0].Offset = 11;
            var coverage = new InstructionCoverage(nef, manifest);
            var stack = new Stack<TryState>();
            stack.Push(new TryState(-1, -1, TryType.NONE, false));
            if (hasHandler)
                stack.Push(new TryState(6, 9, TryType.TRY, true));

            Assert.AreEqual(hasHandler ? BranchType.OK : BranchType.THROW, coverage.HandleThrow(0, 3, stack));
            Assert.AreEqual(hasHandler ? BranchType.OK : BranchType.UNCOVERED, coverage.coveredMap[6]);
            Assert.AreEqual(hasHandler ? BranchType.OK : BranchType.UNCOVERED, coverage.coveredMap[9]);
            Assert.AreEqual(hasHandler ? 2 : 1, stack.Count, "Analysis must not consume the caller's handler stack.");

            coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(BranchType.ABORT, coverage.HandleAbort(0, 3, stack));
            Assert.AreEqual(hasHandler ? BranchType.OK : BranchType.UNCOVERED, coverage.coveredMap[6]);
            Assert.AreEqual(hasHandler ? 2 : 1, stack.Count);
        }

        private static void AssertAbortRemainsTerminalInsideTry(OpCode abortOpCode)
        {
            var coverage = CreateTryCatchFinallyCoverage(abortOpCode);

            Assert.AreEqual(BranchType.ABORT, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[6]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[9]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[11]);

            var (optimizedNef, optimizedManifest, _) = Strategies.RemoveUnreachable(
                CreateNefFile(CreateTryCatchFinallyScript(abortOpCode)), CreateManifest(), null);
            var optimizedCoverage = new InstructionCoverage(optimizedNef, optimizedManifest);

            Assert.AreEqual(BranchType.ABORT, optimizedCoverage.coveredMap[0]);
        }

        private static InstructionCoverage CreateTryCatchFinallyCoverage(OpCode terminatingOpCode)
            => new(CreateNefFile(CreateTryCatchFinallyScript(terminatingOpCode)), CreateManifest());

        private static byte[] CreateTryCatchFinallyScript(OpCode terminatingOpCode)
        {
            byte[] script =
            [
                (byte)OpCode.TRY, 0x06, 0x09,
                (byte)terminatingOpCode,
                (byte)OpCode.ENDTRY, 0x07,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.RET
            ];

            return script;
        }

        [TestMethod]
        public void SharedFinallyPreservesReachableContinuationAfterAbortContinuation()
        {
            //   0: TRY 0, +10        (finally = 10)
            //   3: PUSH1
            //   4: JMPIF +4          (to 8)
            //   6: ENDTRY +6         (to 12 -> ABORT)
            //   8: ENDTRY +5         (to 13 -> PUSH1; RET)
            //  10: NOP               (finally)
            //  11: ENDFINALLY
            //  12: ABORT
            //  13: PUSH1
            //  14: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x0A,
                (byte)OpCode.PUSH1,
                (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.ENDTRY, 0x06,
                (byte)OpCode.ENDTRY, 0x05,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ABORT,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[10]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[13]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[14]);

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);

            using (ExecutionEngine originalEngine = new())
            {
                originalEngine.LoadScript(new Script(script));
                Assert.AreEqual(VMState.HALT, originalEngine.Execute());
                Assert.AreEqual(1, originalEngine.ResultStack.Count);
                Assert.AreEqual(System.Numerics.BigInteger.One, originalEngine.ResultStack.Pop().GetInteger());
            }

            using (ExecutionEngine optimizedEngine = new())
            {
                optimizedEngine.LoadScript(optimizedNef.Script);
                Assert.AreEqual(VMState.HALT, optimizedEngine.Execute());
                Assert.AreEqual(1, optimizedEngine.ResultStack.Count);
                Assert.AreEqual(System.Numerics.BigInteger.One, optimizedEngine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        [DataRow(OpCode.PUSH0, VMState.FAULT)]
        [DataRow(OpCode.PUSH1, VMState.HALT)]
        public void SharedMultiBlockFinallyPreservesReachableContinuation(OpCode condition, VMState expectedState)
        {
            //   0: TRY 0, +10        (finally = 10)
            //   3: <condition>
            //   4: JMPIF +4          (to 8)
            //   6: ENDTRY +12        (to 18 -> ABORT)
            //   8: ENDTRY +11        (to 19 -> PUSH2; RET)
            //  10: PUSH1             (multi-block finally)
            //  11: JMPIF +4          (to 15)
            //  13: NOP
            //  14: NOP
            //  15: NOP
            //  16: NOP
            //  17: ENDFINALLY
            //  18: ABORT
            //  19: PUSH2
            //  20: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x0A,
                (byte)condition,
                (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.ENDTRY, 0x0C,
                (byte)OpCode.ENDTRY, 0x0B,
                (byte)OpCode.PUSH1,
                (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.NOP,
                (byte)OpCode.NOP,
                (byte)OpCode.NOP,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ABORT,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[10]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[17]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[19]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[20]);
            Assert.IsTrue(coverage.basicBlockJump[15].Contains(18));
            Assert.IsTrue(coverage.basicBlockJump[15].Contains(19));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);

            using ExecutionEngine engine = new();
            engine.LoadScript(optimizedNef.Script);
            Assert.AreEqual(expectedState, engine.Execute());
            if (expectedState == VMState.HALT)
            {
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void SharedEndFinallyKeepsAllContinuations()
        {
            //   0: PUSH1
            //   1: JMPIF +7          (to 8)
            //   3: TRY 0, +10        (finally = 13)
            //   6: ENDTRY +14        (to 20)
            //   8: TRY 0, +8         (finally = 16)
            //  11: ENDTRY +11        (to 22)
            //  13: NOP
            //  14: JMP +10           (to 24)
            //  16: NOP
            //  17: JMP +7            (to 24)
            //  19: NOP
            //  20: PUSH1
            //  21: RET
            //  22: PUSH2
            //  23: RET
            //  24: ENDFINALLY
            byte[] script =
            [
                (byte)OpCode.PUSH1,
                (byte)OpCode.JMPIF, 0x07,
                (byte)OpCode.TRY, 0x00, 0x0A,
                (byte)OpCode.ENDTRY, 0x0E,
                (byte)OpCode.TRY, 0x00, 0x08,
                (byte)OpCode.ENDTRY, 0x0B,
                (byte)OpCode.NOP,
                (byte)OpCode.JMP, 0x0A,
                (byte)OpCode.NOP,
                (byte)OpCode.JMP, 0x07,
                (byte)OpCode.NOP,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET,
                (byte)OpCode.ENDFINALLY
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[20]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[22]);
            Assert.IsTrue(coverage.basicBlockJump.ContainsKey(24));
            Assert.IsTrue(coverage.basicBlockJump[24].Contains(20));
            Assert.IsTrue(coverage.basicBlockJump[24].Contains(22));

            var blocks = new ContractInBasicBlocks(nef, manifest);
            var reachableFromEntry = blocks.BlocksCoveredFromAddr(0);
            Assert.IsTrue(reachableFromEntry.Contains(blocks.basicBlocksByStartAddr[20]));
            Assert.IsTrue(reachableFromEntry.Contains(blocks.basicBlocksByStartAddr[22]));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            using ExecutionEngine engine = new();
            engine.LoadScript(optimizedNef.Script);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(1, engine.ResultStack.Count);
            Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        public void CyclicTryInFinallyTerminatesAndKeepsContinuation()
        {
            //   0: TRY 0, +5          (outer finally = 5)
            //   3: ENDTRY +12         (to 15)
            //   5: TRY 0, +8          (inner finally = 13)
            //   8: PUSH0
            //   9: JMPIF -4           (back to 5)
            //  11: ENDTRY +3          (to 14)
            //  13: ENDFINALLY
            //  14: ENDFINALLY
            //  15: PUSH2
            //  16: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x0C,
                (byte)OpCode.TRY, 0x00, 0x08,
                (byte)OpCode.PUSH0,
                (byte)OpCode.JMPIF, 0xFC,
                (byte)OpCode.ENDTRY, 0x03,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[14]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[15]);
            Assert.IsTrue(coverage.basicBlockJump.ContainsKey(14));
            Assert.IsTrue(coverage.basicBlockJump[14].Contains(15));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            using ExecutionEngine engine = new();
            engine.LoadScript(optimizedNef.Script);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(1, engine.ResultStack.Count);
            Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        public void InnerCatchInFinallyEndingWithRetKeepsOuterContinuation()
        {
            //   0: TRY 0, +5          (outer finally = 5)
            //   3: ENDTRY +15         (to 18)
            //   5: TRY +8, 0          (inner catch = 13)
            //   8: NEWMAP
            //   9: PUSH0
            //  10: PICKITEM           (throws catchable exception to 13)
            //  11: PUSH1
            //  12: RET                (inner try ends with RET, not THROW/CALL)
            //  13: DROP
            //  14: ENDTRY +3          (to 17 -> outer ENDFINALLY)
            //  16: NOP
            //  17: ENDFINALLY
            //  18: PUSH2
            //  19: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x0F,
                (byte)OpCode.TRY, 0x08, 0x00,
                (byte)OpCode.NEWMAP,
                (byte)OpCode.PUSH0,
                (byte)OpCode.PICKITEM,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.DROP,
                (byte)OpCode.ENDTRY, 0x03,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[17]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[18]);
            Assert.IsTrue(coverage.basicBlockJump.ContainsKey(17));
            Assert.IsTrue(coverage.basicBlockJump[17].Contains(18));

            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var blocks = handlers.contractInBasicBlocks.basicBlocksByStartAddr;
            var outerTry = handlers.allTry[blocks[3]];
            var innerTry = handlers.allTry[blocks[8]];
            Assert.IsTrue(innerTry.catchBlocks.Contains(blocks[13]));
            Assert.IsTrue(innerTry.endingBlocks.Contains(blocks[17]));
            Assert.IsTrue(outerTry.finallyBlocks.Contains(blocks[17]));
            Assert.IsTrue(outerTry.endingBlocks.Contains(blocks[18]));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            using ExecutionEngine engine = new();
            engine.LoadScript(optimizedNef.Script);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(1, engine.ResultStack.Count);
            Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        public void CyclicFinallyToOwnTry()
        {
            //   0: TRY 0, +5
            //   3: ENDTRY +12         (to 15)
            //   5: TRY 0, +5          (inner finally = 10)
            //   8: ENDTRY +6          (to 14)
            //  10: PUSH0
            //  11: JMPIF -6           (back to 5)
            //  13: ENDFINALLY
            //  14: ENDFINALLY
            //  15: PUSH2
            //  16: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x0C,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x06,
                (byte)OpCode.PUSH0,
                (byte)OpCode.JMPIF, 0xFA,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var coverage = new InstructionCoverage(nef, manifest);
            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            sw.Stop();

            Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(2), $"Analysis took {sw.Elapsed}");
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[14]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[15]);

            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        [DataRow(16, true)]
        [DataRow(48, false)]
        public void NestedFinallyChain(int depth, bool executeVm)
        {
            const int headerSize = 14;
            int tailBase = depth * headerSize;
            var bytes = new List<byte>(tailBase + depth + 2);
            for (int i = 0; i < depth; i++)
            {
                int tryPos = bytes.Count;
                bytes.Add((byte)OpCode.TRY_L);
                bytes.AddRange(BitConverter.GetBytes(0));
                bytes.AddRange(BitConverter.GetBytes(headerSize));

                int endTryPos = bytes.Count;
                int endTarget = tailBase + (depth - i);
                bytes.Add((byte)OpCode.ENDTRY_L);
                bytes.AddRange(BitConverter.GetBytes(endTarget - endTryPos));
                Assert.AreEqual(tryPos + headerSize, bytes.Count);
            }
            for (int i = 0; i < depth; i++)
                bytes.Add((byte)OpCode.ENDFINALLY);
            bytes.Add((byte)OpCode.PUSH2);
            bytes.Add((byte)OpCode.RET);

            byte[] script = bytes.ToArray();
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var coverage = new InstructionCoverage(nef, manifest);
            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            sw.Stop();

            Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(2), $"Analysis took {sw.Elapsed}");
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[tailBase + depth]);

            if (!executeVm)
                return;

            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        [DataRow(OpCode.PUSH0, VMState.HALT)]
        [DataRow(OpCode.PUSH1, VMState.FAULT)]
        public void ConditionalFinallyReturnPreservesCallerContinuation(OpCode condition, VMState expectedState)
        {
            // RET returns to the caller at 2. Only ENDFINALLY reaches ABORT at 16.
            byte[] script =
            [
                (byte)OpCode.CALL, 0x05,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET,
                (byte)OpCode.TRY, 0x0C, 0x05, // catch at 17, finally at 10
                (byte)OpCode.ENDTRY, 0x08,
                (byte)condition,
                (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ABORT,
                (byte)OpCode.JMP, 0x00 // Unused catch loops without entering the finally.
            ];

            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[5]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[2]);
            Assert.AreEqual(BranchType.ABORT, coverage.coveredMap[16]);
            Assert.IsTrue(coverage.basicBlockJump[15].Contains(16));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(expectedState, engine.Execute());
                if (expectedState == VMState.HALT)
                {
                    Assert.AreEqual(1, engine.ResultStack.Count);
                    Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
                }
            }
        }

        [TestMethod]
        public void NestedFinallyReturnPreservesCallerAcrossAbortingContinuation()
        {
            // The inner finally can return directly or resume the outer finally at 21.
            byte[] script =
            [
                (byte)OpCode.CALL, 0x05,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x0E, // outer continuation at 22
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x08, // inner continuation at 21
                (byte)OpCode.PUSH0,
                (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ABORT
            ];

            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[2]);
            Assert.IsTrue(coverage.basicBlockJump[20].Contains(21));
            Assert.IsTrue(coverage.basicBlockJump[21].Contains(22));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void FinallyRetSkipsEndTryTarget()
        {
            //   0: CALL +5            (to 5)
            //   2: DROP
            //   3: PUSH2
            //   4: RET
            //   5: TRY 0, +5          (finally = 10)
            //   8: ENDTRY +4          (to 12: unreachable ABORT)
            //  10: PUSH1
            //  11: RET
            //  12: ABORT
            byte[] script =
            [
                (byte)OpCode.CALL, 0x05,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.ABORT
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[2]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[12]);

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void CaughtFinallyThrowSkipsEndTryTarget()
        {
            //   0: TRY +11, 0         (outer catch = 11)
            //   3: TRY 0, +5          (inner finally = 8)
            //   6: ENDTRY +4          (to 10: unreachable ABORT)
            //   8: PUSH0
            //   9: THROW
            //  10: ABORT
            //  11: DROP
            //  12: PUSH2
            //  13: ENDTRY +2          (to 15)
            //  15: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x0B, 0x00,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.PUSH0,
                (byte)OpCode.THROW,
                (byte)OpCode.ABORT,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH2,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[11]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[10]);

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        [DataRow(OpCode.RET)]
        [DataRow(OpCode.ABORT)]
        public void TryFaultBeforeTerminalCoversHandlers(OpCode terminal)
        {
            //   0: TRY +12, 0         (outer catch = 12)
            //   3: TRY 0, +7          (inner finally = 10)
            //   6: NEWMAP
            //   7: PUSH0
            //   8: PICKITEM           (throws through inner finally 10 to outer catch 12)
            //   9: <terminal>
            //  10: NOP
            //  11: ENDFINALLY
            //  12: DROP
            //  13: PUSH2
            //  14: ENDTRY +2          (to 16)
            //  16: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x0C, 0x00,
                (byte)OpCode.TRY, 0x00, 0x07,
                (byte)OpCode.NEWMAP,
                (byte)OpCode.PUSH0,
                (byte)OpCode.PICKITEM,
                (byte)terminal,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH2,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var blocks = handlers.contractInBasicBlocks.basicBlocksByStartAddr;
            var outerTry = handlers.allTry[blocks[3]];
            var innerTry = handlers.allTry[blocks[6]];

            Assert.IsTrue(innerTry.finallyBlocks.Contains(blocks[10]));
            Assert.IsTrue(outerTry.catchBlocks.Contains(blocks[12]));
            Assert.IsTrue(outerTry.endingBlocks.Contains(blocks[16]));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void PureTryRetDoesNotCoverDeadHandlers()
        {
            //   0: TRY +5, +8
            //   3: PUSH1
            //   4: RET
            //   5: DROP
            //   6: ENDTRY +4          (to 10)
            //   8: NOP
            //   9: ENDFINALLY
            //  10: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x05, 0x08,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.DROP,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.RET
            ];
            var handlers = new TryCatchFinallyCoverage(CreateNefFile(script), CreateManifest());
            var scope = System.Linq.Enumerable.Single(handlers.allTry.Values);
            Assert.AreEqual(0, scope.catchBlocks.Count);
            Assert.AreEqual(0, scope.finallyBlocks.Count);
            Assert.AreEqual(0, scope.endingBlocks.Count);
        }

        [TestMethod]
        [DataRow(OpCode.PUSH0, 1)]
        [DataRow(OpCode.PUSH1, 2)]
        public void SharedThrowingFinallyPreservesDistinctOuterCatchHandlers(OpCode condition, int expected)
        {
            //   0: <condition>
            //   1: JMPIF +11          (to 12)
            //   3: TRY +21, 0         (first outer catch = 24)
            //   6: TRY 0, +15         (first inner finally = 21)
            //   9: ENDTRY +2          (to 11: unreachable ABORT)
            //  11: ABORT
            //  12: TRY +18, 0         (second outer catch = 30)
            //  15: TRY 0, +6          (second inner finally = 21)
            //  18: ENDTRY +2          (to 20: unreachable ABORT)
            //  20: ABORT
            //  21: PUSH0              (shared throwing finally)
            //  22: THROW
            //  23: ABORT
            //  24: DROP
            //  25: PUSH1
            //  26: ENDTRY +3          (to 29)
            //  28: ABORT
            //  29: RET
            //  30: DROP
            //  31: PUSH2
            //  32: ENDTRY +3          (to 35)
            //  34: ABORT
            //  35: RET
            //  36: ABORT
            byte[] script =
            [
                (byte)condition,
                (byte)OpCode.JMPIF, 0x0B,
                (byte)OpCode.TRY, 0x15, 0x00,
                (byte)OpCode.TRY, 0x00, 0x0F,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.ABORT,
                (byte)OpCode.TRY, 0x12, 0x00,
                (byte)OpCode.TRY, 0x00, 0x06,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.ABORT,
                (byte)OpCode.PUSH0,
                (byte)OpCode.THROW,
                (byte)OpCode.ABORT,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH1,
                (byte)OpCode.ENDTRY, 0x03,
                (byte)OpCode.ABORT,
                (byte)OpCode.RET,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH2,
                (byte)OpCode.ENDTRY, 0x03,
                (byte)OpCode.ABORT,
                (byte)OpCode.RET,
                (byte)OpCode.ABORT
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.THROW, coverage.coveredMap[21]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[24]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[30]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[11]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[20]);

            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var blocks = handlers.contractInBasicBlocks.basicBlocksByStartAddr;
            Assert.IsTrue(handlers.allTry[blocks[6]].catchBlocks.Contains(blocks[24]));
            Assert.IsTrue(handlers.allTry[blocks[15]].catchBlocks.Contains(blocks[30]));
            Assert.IsTrue(handlers.allTry[blocks[9]].finallyBlocks.Contains(blocks[21]));
            Assert.IsTrue(handlers.allTry[blocks[18]].finallyBlocks.Contains(blocks[21]));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(expected), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        [DataRow(OpCode.PUSH0, OpCode.PUSH0, 3)]
        [DataRow(OpCode.PUSH0, OpCode.PUSH1, 1)]
        [DataRow(OpCode.PUSH1, OpCode.PUSH0, 4)]
        [DataRow(OpCode.PUSH1, OpCode.PUSH1, 2)]
        public void SharedConditionalFinallyCoversOuterCatches(
            OpCode outerBranch, OpCode normalFinally, int expected)
        {
            //   0: <outerBranch>
            //   1: JMPIF +14          (to 15)
            //   3: TRY +27, 0         (first outer catch = 30)
            //   6: TRY 0, +18         (first inner finally = 24)
            //   9: ENDTRY +2          (to 11)
            //  11: PUSH1
            //  12: ENDTRY +2          (to 14)
            //  14: RET
            //  15: TRY +20, 0         (second outer catch = 35)
            //  18: TRY 0, +6          (second inner finally = 24)
            //  21: ENDTRY +19         (to 40)
            //  23: ABORT
            //  24: <normalFinally>    (shared conditionally throwing finally)
            //  25: JMPIF +4           (to 29: ENDFINALLY)
            //  27: PUSH0
            //  28: THROW
            //  29: ENDFINALLY
            //  30: DROP
            //  31: PUSH3
            //  32: ENDTRY +2          (to 34)
            //  34: RET
            //  35: DROP
            //  36: PUSH4
            //  37: ENDTRY +2          (to 39)
            //  39: RET
            //  40: PUSH2
            //  41: ENDTRY +2          (to 43)
            //  43: RET
            byte[] script =
            [
                (byte)outerBranch,
                (byte)OpCode.JMPIF, 0x0E,
                (byte)OpCode.TRY, 0x1B, 0x00,
                (byte)OpCode.TRY, 0x00, 0x12,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.PUSH1,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET,
                (byte)OpCode.TRY, 0x14, 0x00,
                (byte)OpCode.TRY, 0x00, 0x06,
                (byte)OpCode.ENDTRY, 0x13,
                (byte)OpCode.ABORT,
                (byte)normalFinally,
                (byte)OpCode.JMPIF, 0x04,
                (byte)OpCode.PUSH0,
                (byte)OpCode.THROW,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH3,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH4,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET,
                (byte)OpCode.PUSH2,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[24]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[11]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[30]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[35]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[40]);

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(expected), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void UncoveredOuterCatchHandledInTryCatchFinallyCoverage()
        {
            //   0: TRY +11, 0         (outer catch = 11, unreachable because inner finally returns)
            //   3: TRY 0, +5          (inner finally = 8)
            //   6: ENDTRY +4          (to 10: unreachable ABORT)
            //   8: PUSH1
            //   9: RET
            //  10: ABORT
            //  11: DROP
            //  12: ENDTRY +2          (to 14)
            //  14: RET
            byte[] script =
            [
                (byte)OpCode.TRY, 0x0B, 0x00,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x04,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.ABORT,
                (byte)OpCode.DROP,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[10]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[11]);

            var handlers = new TryCatchFinallyCoverage(nef, manifest);
            var blocks = handlers.contractInBasicBlocks.basicBlocksByStartAddr;
            var outerTry = handlers.allTry[blocks[3]];
            Assert.IsNull(outerTry.catchBlock);
            Assert.AreEqual(0, outerTry.catchBlocks.Count);

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(System.Numerics.BigInteger.One, engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void InnerTryRetInFinallySkipsOuterEndTryTarget()
        {
            //   0: CALL +5            (to 5)
            //   2: DROP
            //   3: PUSH2
            //   4: RET
            //   5: TRY 0, +5          (outer finally = 10)
            //   8: ENDTRY +13         (to 21: unreachable ABORT)
            //  10: TRY +6, 0          (inner catch = 16)
            //  13: PUSH1
            //  14: RET
            //  15: NOP
            //  16: DROP
            //  17: ENDTRY +3          (to 20: unreachable outer ENDFINALLY)
            //  19: NOP
            //  20: ENDFINALLY
            //  21: ABORT
            byte[] script =
            [
                (byte)OpCode.CALL, 0x05,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH2,
                (byte)OpCode.RET,
                (byte)OpCode.TRY, 0x00, 0x05,
                (byte)OpCode.ENDTRY, 0x0D,
                (byte)OpCode.TRY, 0x06, 0x00,
                (byte)OpCode.PUSH1,
                (byte)OpCode.RET,
                (byte)OpCode.NOP,
                (byte)OpCode.DROP,
                (byte)OpCode.ENDTRY, 0x03,
                (byte)OpCode.NOP,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ABORT
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.AreEqual(BranchType.OK, coverage.coveredMap[0]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[2]);
            Assert.AreEqual(BranchType.OK, coverage.coveredMap[5]);
            Assert.AreEqual(BranchType.UNCOVERED, coverage.coveredMap[21]);

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(2), engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void CyclicFinallyFixedPointConverges()
        {
            // Mutual cycle A(7) -> B(26) -> C(32) -> {A(7), B(26)} where ENDFINALLY at 25
            // is only unlocked after C.CanComplete, B.CanComplete, C.CanFault, and B.CanFault converge.
            byte[] script =
            [
                (byte)OpCode.TRY, 0x00, 0x07,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.PUSH9,
                (byte)OpCode.RET,
                (byte)OpCode.DEPTH,
                (byte)OpCode.JMPIF, 0x10,
                (byte)OpCode.PUSH1,
                (byte)OpCode.TRY, 0x09, 0x00,
                (byte)OpCode.TRY, 0x00, 0x0C,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.RET,
                (byte)OpCode.DROP,
                (byte)OpCode.DROP,
                (byte)OpCode.ENDTRY, 0x03,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.TRY, 0x00, 0x06,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.ENDFINALLY,
                (byte)OpCode.TRY, 0x00, 0xE7,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.DEPTH,
                (byte)OpCode.PUSH2,
                (byte)OpCode.JMPGE, 0x0B,
                (byte)OpCode.PUSH1,
                (byte)OpCode.TRY, 0x00, 0xF0,
                (byte)OpCode.ENDTRY, 0x02,
                (byte)OpCode.DROP,
                (byte)OpCode.PUSH0,
                (byte)OpCode.THROW,
                (byte)OpCode.ENDFINALLY
            ];
            var nef = CreateNefFile(script);
            var manifest = CreateManifest();
            var coverage = new InstructionCoverage(nef, manifest);

            Assert.IsTrue(coverage.basicBlockJump.ContainsKey(24));
            Assert.IsTrue(coverage.basicBlockJump[24].Contains(5));
            Assert.IsTrue(coverage.basicBlockJump.ContainsKey(25));
            Assert.IsTrue(coverage.basicBlockJump[25].Contains(5));

            var (optimizedNef, _, _) = Strategies.RemoveUnreachable(nef, manifest, null);
            foreach (Script candidate in new[] { new Script(script), optimizedNef.Script })
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(candidate);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(1, engine.ResultStack.Count);
                Assert.AreEqual(new System.Numerics.BigInteger(9), engine.ResultStack.Pop().GetInteger());
            }
        }

        private static NefFile CreateNefFile(byte[] script)
        {
            return new NefFile
            {
                Compiler = "test",
                Source = "test.cs",
                Tokens = Array.Empty<MethodToken>(),
                Script = script
            };
        }

        private static ContractManifest CreateManifest()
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
                            Name = "main",
                            Offset = 0,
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
    }
}
