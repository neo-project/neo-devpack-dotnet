// Copyright (C) 2015-2026 The Neo Project.
//
// ProducerSwapTests.cs file belongs to the neo project and is free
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
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer
{
    [TestClass]
    public class ProducerSwapTests
    {
        [TestMethod]
        public void Canonicalization_ReordersConstantEncodings()
        {
            byte[][] producers =
            [
                [(byte)OpCode.PUSHINT8, 0x2A],
                [(byte)OpCode.PUSHINT16, 0x34, 0x12],
                [(byte)OpCode.PUSHINT32, 0x78, 0x56, 0x34, 0x12],
                [(byte)OpCode.PUSHINT64, 0xEF, 0xCD, 0xAB, 0x89, 0x67, 0x45, 0x23, 0x01],
                [(byte)OpCode.PUSHINT128, 0x01, .. new byte[15]],
                [(byte)OpCode.PUSHINT256, 0x01, .. new byte[31]],
                [(byte)OpCode.PUSHT],
                [(byte)OpCode.PUSHF],
                [(byte)OpCode.PUSHNULL],
                [(byte)OpCode.PUSHDATA1, 0x01, 0x2A],
                [(byte)OpCode.PUSHDATA2, 0x01, 0x00, 0x2A],
                [(byte)OpCode.PUSHDATA4, 0x01, 0x00, 0x00, 0x00, 0x2A],
                [(byte)OpCode.PUSHM1],
                [(byte)OpCode.PUSH0],
                [(byte)OpCode.PUSH16]
            ];

            for (int index = 0; index < producers.Length; index++)
            {
                byte[] first = producers[index];
                byte[] second = producers[(index + 1) % producers.Length];
                byte[] original = [.. first, .. second, (byte)OpCode.SWAP, (byte)OpCode.RET];
                byte[] expected = [.. second, .. first, (byte)OpCode.RET];
                byte[] optimized = CanonicalizeGraph(original);
                CollectionAssert.AreEqual(expected, optimized);
                Assert.IsLessThan(original.Length, optimized.Length);
                AssertSameBehavior(original, optimized);
                CollectionAssert.AreEqual(optimized, CanonicalizeGraph(optimized));
            }
        }

        [TestMethod]
        public void Canonicalization_ReordersAllSlotLoadFamilies()
        {
            byte[] setup =
            [
                (byte)OpCode.INITSSLOT, 2,
                (byte)OpCode.PUSH5, (byte)OpCode.STSFLD0,
                (byte)OpCode.PUSH9, (byte)OpCode.STSFLD1,
                (byte)OpCode.PUSH3, (byte)OpCode.PUSH7, (byte)OpCode.INITSLOT, 2, 2,
                (byte)OpCode.PUSH11, (byte)OpCode.STLOC0,
                (byte)OpCode.PUSH13, (byte)OpCode.STLOC1
            ];
            byte[] original = [.. setup,
                (byte)OpCode.LDARG0, (byte)OpCode.LDLOC1, (byte)OpCode.SWAP,
                (byte)OpCode.LDLOC0, (byte)OpCode.LDSFLD1, (byte)OpCode.SWAP,
                (byte)OpCode.LDSFLD0, (byte)OpCode.PUSH1, (byte)OpCode.SWAP,
                (byte)OpCode.LDARG, 0, (byte)OpCode.LDLOC, 1, (byte)OpCode.SWAP,
                (byte)OpCode.RET];
            byte[] expected = [.. setup,
                (byte)OpCode.LDLOC1, (byte)OpCode.LDARG0,
                (byte)OpCode.LDSFLD1, (byte)OpCode.LDLOC0,
                (byte)OpCode.PUSH1, (byte)OpCode.LDSFLD0,
                (byte)OpCode.LDLOC, 1, (byte)OpCode.LDARG, 0,
                (byte)OpCode.RET];
            byte[] optimized = CanonicalizeGraph(original);
            CollectionAssert.AreEqual(expected, optimized);
            Assert.IsLessThan(original.Length, optimized.Length);
            AssertSameBehavior(original, optimized);
        }

        [TestMethod]
        public void Canonicalization_ReordersProducersBeforeReverse3AndReverse4()
        {
            byte[] original =
            [
                (byte)OpCode.PUSHDATA1, 0x01, 0x2A,
                (byte)OpCode.PUSHINT16, 0x34, 0x12,
                (byte)OpCode.PUSH7,
                (byte)OpCode.REVERSE3,
                (byte)OpCode.LDARG0,
                (byte)OpCode.LDLOC1,
                (byte)OpCode.LDSFLD0,
                (byte)OpCode.PUSH0,
                (byte)OpCode.REVERSE4,
                (byte)OpCode.RET
            ];
            byte[] expected =
            [
                (byte)OpCode.PUSH7,
                (byte)OpCode.PUSHINT16, 0x34, 0x12,
                (byte)OpCode.PUSHDATA1, 0x01, 0x2A,
                (byte)OpCode.PUSH0,
                (byte)OpCode.LDSFLD0,
                (byte)OpCode.LDLOC1,
                (byte)OpCode.LDARG0,
                (byte)OpCode.RET
            ];
            byte[] optimized = CanonicalizeGraph(original);
            CollectionAssert.AreEqual(expected, optimized);
            Assert.IsLessThan(original.Length, optimized.Length);
            CollectionAssert.AreEqual(optimized, CanonicalizeGraph(optimized));
        }

        [TestMethod]
        public void Canonicalization_CoversDisjointReverseRunsInOnePass()
        {
            byte[] original =
            [
                (byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.PUSH3, (byte)OpCode.REVERSE3,
                (byte)OpCode.PUSH4, (byte)OpCode.PUSH5, (byte)OpCode.PUSH6, (byte)OpCode.PUSH7, (byte)OpCode.REVERSE4, (byte)OpCode.RET
            ];
            byte[] expected =
            [
                (byte)OpCode.PUSH3, (byte)OpCode.PUSH2, (byte)OpCode.PUSH1,
                (byte)OpCode.PUSH7, (byte)OpCode.PUSH6, (byte)OpCode.PUSH5, (byte)OpCode.PUSH4, (byte)OpCode.RET
            ];
            byte[] optimized = CanonicalizeGraph(original);
            CollectionAssert.AreEqual(expected, optimized);
            AssertSameBehavior(original, optimized);
        }

        [TestMethod]
        public void Canonicalization_ReordersProducersBeforeConstantReverseN()
        {
            byte[] original =
            [
                (byte)OpCode.PUSHINT8, 0x01,
                (byte)OpCode.PUSHINT16, 0x34, 0x12,
                (byte)OpCode.PUSHINT32, 0x78, 0x56, 0x34, 0x12,
                (byte)OpCode.PUSHINT64, 0xEF, 0xCD, 0xAB, 0x89, 0x67, 0x45, 0x23, 0x01,
                (byte)OpCode.PUSH7,
                (byte)OpCode.PUSHINT8, 0x05,
                (byte)OpCode.REVERSEN,
                (byte)OpCode.RET
            ];
            byte[] expected =
            [
                (byte)OpCode.PUSH7,
                (byte)OpCode.PUSHINT64, 0xEF, 0xCD, 0xAB, 0x89, 0x67, 0x45, 0x23, 0x01,
                (byte)OpCode.PUSHINT32, 0x78, 0x56, 0x34, 0x12,
                (byte)OpCode.PUSHINT16, 0x34, 0x12,
                (byte)OpCode.PUSHINT8, 0x01,
                (byte)OpCode.RET
            ];
            byte[] optimized = CanonicalizeGraph(original);
            CollectionAssert.AreEqual(expected, optimized);
            Assert.IsLessThan(original.Length, optimized.Length);
            CollectionAssert.AreEqual(optimized, CanonicalizeGraph(optimized));
            AssertSameBehavior(original, optimized);
        }

        [TestMethod]
        public void Canonicalization_SkipsZeroAndHandlesOneItemReverseN()
        {
            (byte[] Original, byte[] Expected)[] cases =
            [
                (
                    [(byte)OpCode.PUSH0, (byte)OpCode.REVERSEN, (byte)OpCode.RET],
                    [(byte)OpCode.PUSH0, (byte)OpCode.REVERSEN, (byte)OpCode.RET]
                ),
                ([(byte)OpCode.PUSH7, (byte)OpCode.PUSH1, (byte)OpCode.REVERSEN, (byte)OpCode.RET], [(byte)OpCode.PUSH7, (byte)OpCode.RET]),
                (
                    [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.PUSHINT32, 0x02, 0x00, 0x00, 0x00, (byte)OpCode.REVERSEN, (byte)OpCode.RET],
                    [(byte)OpCode.PUSH2, (byte)OpCode.PUSH1, (byte)OpCode.RET]
                )
            ];
            foreach (var (original, expected) in cases)
            {
                byte[] optimized = CanonicalizeGraph(original);
                CollectionAssert.AreEqual(expected, optimized);
                AssertSameBehavior(original, optimized);
                CollectionAssert.AreEqual(optimized, CanonicalizeGraph(optimized));
            }
        }

        [TestMethod]
        public void Canonicalization_PreservesImplicitHaltAfterTrailingConstantReverseN()
        {
            byte[] empty = [(byte)OpCode.PUSH0, (byte)OpCode.REVERSEN];
            var emptyGraph = ScriptGraph.Parse(CreateNefFile(empty), CreateManifest());
            CollectionAssert.AreEqual(new[] { OpCode.PUSH0, OpCode.REVERSEN, OpCode.RET }, emptyGraph.Instructions.Select(static i => i.OpCode).ToArray());
            byte[] optimizedEmpty = CanonicalizeGraph(empty);
            CollectionAssert.AreEqual(new byte[] { (byte)OpCode.PUSH0, (byte)OpCode.REVERSEN, (byte)OpCode.RET }, optimizedEmpty);
            AssertSameBehavior(empty, optimizedEmpty);

            byte[] targeted = [(byte)OpCode.PUSH1, (byte)OpCode.DEPTH, (byte)OpCode.JMPIF, 3, (byte)OpCode.ABORT, (byte)OpCode.PUSH0, (byte)OpCode.REVERSEN];
            byte[] optimizedTargeted = CanonicalizeGraph(targeted);
            CollectionAssert.AreEqual(
                new byte[]
                {
                    (byte)OpCode.PUSH1, (byte)OpCode.DEPTH, (byte)OpCode.JMPIF, 3, (byte)OpCode.ABORT,
                    (byte)OpCode.PUSH0, (byte)OpCode.REVERSEN, (byte)OpCode.RET
                }, optimizedTargeted);
            AssertSameBehavior(targeted, optimizedTargeted);
        }

        [TestMethod]
        public void Canonicalization_RequiresConstantAndEnoughProducersForReverseN()
        {
            byte[][] unchangedStable =
            [
                [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.DUP, (byte)OpCode.REVERSEN, (byte)OpCode.RET],
                [(byte)OpCode.PUSH1, (byte)OpCode.DUP, (byte)OpCode.PUSH2, (byte)OpCode.REVERSEN, (byte)OpCode.RET]
            ];
            foreach (byte[] script in unchangedStable)
            {
                CollectionAssert.AreEqual(script, CanonicalizeGraph(script));
                AssertSameBehavior(script, script);
            }

            byte[][] unchangedFaulting =
            [
                [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.PUSH3, (byte)OpCode.REVERSEN, (byte)OpCode.RET],
                [(byte)OpCode.PUSH1, (byte)OpCode.PUSHM1, (byte)OpCode.REVERSEN, (byte)OpCode.RET],
                [(byte)OpCode.PUSH1, (byte)OpCode.PUSHINT32, 0x00, 0x00, 0x00, 0x01, (byte)OpCode.REVERSEN, (byte)OpCode.RET]
            ];
            foreach (byte[] script in unchangedFaulting)
            {
                CollectionAssert.AreEqual(script, CanonicalizeGraph(script));
                Assert.AreEqual(VMState.FAULT, Run(script).State);
            }
        }

        [TestMethod]
        public void Canonicalization_PreservesVariableEncodingAndJumpTargets()
        {
            byte[] variableSize = [(byte)OpCode.PUSHDATA1, 0x01, 0x2A, (byte)OpCode.PUSH7, (byte)OpCode.SWAP, (byte)OpCode.RET];
            byte[] optimized = CanonicalizeGraph(variableSize);
            byte[] expected = [(byte)OpCode.PUSH7, (byte)OpCode.PUSHDATA1, 0x01, 0x2A, (byte)OpCode.RET];
            CollectionAssert.AreEqual(expected, optimized);
            AssertSameBehavior(variableSize, optimized);

            byte[] targetFirst = [(byte)OpCode.JMP, 2, (byte)OpCode.PUSH0, (byte)OpCode.PUSH1, (byte)OpCode.SWAP, (byte)OpCode.RET];
            byte[] retargeted = CanonicalizeGraph(targetFirst);
            CollectionAssert.AreEqual(new byte[] { (byte)OpCode.JMP, 2, (byte)OpCode.PUSH1, (byte)OpCode.PUSH0, (byte)OpCode.RET }, retargeted);
            AssertSameBehavior(targetFirst, retargeted);
        }

        [TestMethod]
        public void Canonicalization_DoesNotCrossBasicBlockBoundaries()
        {
            byte[][] scripts =
            {
                [(byte)OpCode.JMP, 3, (byte)OpCode.PUSH0, (byte)OpCode.PUSH1, (byte)OpCode.SWAP, (byte)OpCode.RET],
                [(byte)OpCode.JMP, 4, (byte)OpCode.PUSH0, (byte)OpCode.PUSH1, (byte)OpCode.SWAP, (byte)OpCode.RET]
            };
            foreach (byte[] script in scripts)
            {
                CollectionAssert.AreEqual(script, CanonicalizeGraph(script));
            }
        }

        [TestMethod]
        public void Canonicalization_IgnoresNonProducers()
        {
            byte[][] cases =
            [
                [(byte)OpCode.PUSHA, 7, 0, 0, 0, (byte)OpCode.PUSH0, (byte)OpCode.SWAP, (byte)OpCode.RET],
                [(byte)OpCode.PUSH0, (byte)OpCode.PUSHA, 6, 0, 0, 0, (byte)OpCode.SWAP, (byte)OpCode.RET],
                [(byte)OpCode.DEPTH, (byte)OpCode.PUSH0, (byte)OpCode.SWAP, (byte)OpCode.RET],
                [(byte)OpCode.DUP, (byte)OpCode.PUSH0, (byte)OpCode.SWAP, (byte)OpCode.RET],
                [(byte)OpCode.OVER, (byte)OpCode.PUSH0, (byte)OpCode.SWAP, (byte)OpCode.RET],
                [(byte)OpCode.PUSH0, (byte)OpCode.NEWARRAY0, (byte)OpCode.SWAP, (byte)OpCode.RET],
                [(byte)OpCode.NEWARRAY0, (byte)OpCode.PUSH0, (byte)OpCode.SWAP, (byte)OpCode.RET]
            ];
            foreach (byte[] script in cases)
            {
                CollectionAssert.AreEqual(script, CanonicalizeGraph(script));
            }
        }

        [TestMethod]
        public void Pipeline_ConsumesSwapProducedByEarlierPasses()
        {
            byte[] original = [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.TUCK, (byte)OpCode.DROP, (byte)OpCode.RET];
            byte[] optimized = Optimize(original);
            CollectionAssert.AreEqual(new byte[] { (byte)OpCode.PUSH2, (byte)OpCode.PUSH1, (byte)OpCode.RET }, optimized);
            AssertSameBehavior(original, optimized);
            CollectionAssert.AreEqual(optimized, Optimize(optimized));
        }

        [TestMethod]
        public void Pipeline_IsEnabledByAllOptimizationLevel()
        {
            byte[] original = [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.SWAP, (byte)OpCode.RET];
            byte[] optimized = Optimize(original);
            CollectionAssert.AreEqual(new byte[] { (byte)OpCode.PUSH2, (byte)OpCode.PUSH1, (byte)OpCode.RET }, optimized);
            AssertSameBehavior(original, optimized);
        }

        private static byte[] CanonicalizeGraph(byte[] script)
        {
            var graph = ScriptGraph.Parse(CreateNefFile(script), CreateManifest());
            graph.ReorderStackIndependentProducers();
            return graph.Emit().Item1.Script.AsMemory().ToArray();
        }

        private static byte[] Optimize(byte[] script)
        {
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(
                CreateNefFile(script), CreateManifest(), null, CompilationOptions.OptimizationType.All);
            return nef.Script.AsMemory().ToArray();
        }

        private static void AssertSameBehavior(byte[] original, byte[] optimized)
        {
            var expected = Run(original);
            var actual = Run(optimized);
            Assert.AreEqual(VMState.HALT, expected.State);
            Assert.AreEqual(VMState.HALT, actual.State);
            CollectionAssert.AreEqual(expected.Stack, actual.Stack);
        }

        private static (VMState State, string[] Stack) Run(byte[] script)
        {
            using ExecutionEngine engine = new();
            engine.LoadScript(new Script(script));
            VMState state = engine.Execute();
            string[] stack = engine.ResultStack.Select(static item =>
                item.IsNull ? "Null" : $"{item.Type}:{Convert.ToHexString(item.GetSpan().ToArray())}").ToArray();
            return (state, stack);
        }

        private static NefFile CreateNefFile(byte[] script) => new() { Compiler = "test", Source = "test.cs", Tokens = [], Script = script };

        private static ContractManifest CreateManifest() => new()
        {
            Name = "TestContract",
            Groups = [],
            SupportedStandards = [],
            Abi = new ContractAbi { Methods = [new() { Name = "main", Parameters = [], ReturnType = ContractParameterType.Any }], Events = [] },
            Permissions = [],
            Trusts = WildcardContainer<ContractPermissionDescriptor>.Create()
        };
    }
}
