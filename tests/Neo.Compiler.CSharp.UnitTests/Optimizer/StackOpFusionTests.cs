// Copyright (C) 2015-2026 The Neo Project.
//
// StackOpFusionTests.cs file belongs to the neo project and is free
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
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer
{
    [TestClass]
    public class StackOpFusionTests
    {
        [TestMethod]
        [DataRow(OpCode.SWAP, OpCode.DROP, OpCode.NIP, 2)]
        [DataRow(OpCode.TUCK, OpCode.DROP, OpCode.SWAP, 2)]
        [DataRow(OpCode.SWAP, OpCode.OVER, OpCode.TUCK, 2)]
        [DataRow(OpCode.DUP, OpCode.SWAP, OpCode.DUP, 1)]
        [DataRow(OpCode.OVER, OpCode.REVERSE3, OpCode.OVER, 2)]
        [DataRow(OpCode.TUCK, OpCode.REVERSE3, OpCode.TUCK, 2)]
        [DataRow(OpCode.SWAP, OpCode.TUCK, OpCode.OVER, 2)]
        [DataRow(OpCode.SWAP, OpCode.REVERSE3, OpCode.ROT, 3)]
        public void Fusion_RewritesEquivalentSequence(OpCode first, OpCode second, OpCode expected, int itemCount)
        {
            byte[] prefix = Enumerable.Range(1, itemCount).Select(static value => (byte)((int)OpCode.PUSH0 + value)).ToArray();
            byte[] original = [.. prefix, (byte)first, (byte)second, (byte)OpCode.RET];
            byte[] optimized = Apply(original);
            byte[] expectedScript = [.. prefix, (byte)expected, (byte)OpCode.RET];
            CollectionAssert.AreEqual(expectedScript, optimized);
            Assert.IsLessThan(original.Length, optimized.Length);
            AssertSameBehavior(original, optimized);
        }

        [TestMethod]
        [DataRow(OpCode.SWAP, OpCode.DROP, 2)]
        [DataRow(OpCode.TUCK, OpCode.DROP, 2)]
        [DataRow(OpCode.SWAP, OpCode.OVER, 2)]
        [DataRow(OpCode.SWAP, OpCode.ROT, 3)]
        [DataRow(OpCode.DUP, OpCode.SWAP, 1)]
        [DataRow(OpCode.OVER, OpCode.REVERSE3, 2)]
        [DataRow(OpCode.TUCK, OpCode.REVERSE3, 2)]
        [DataRow(OpCode.SWAP, OpCode.TUCK, 2)]
        [DataRow(OpCode.SWAP, OpCode.REVERSE3, 3)]
        public void Fusion_DoesNotRewriteWhenSecondInstructionIsJumpTarget(OpCode first, OpCode second, int itemCount)
        {
            byte[] prefix = Enumerable.Range(1, itemCount).Select(static value => (byte)((int)OpCode.PUSH0 + value)).ToArray();
            byte[] script = [.. prefix, (byte)OpCode.JMP, 0x03, (byte)first, (byte)second, (byte)OpCode.RET];
            NefFile rewritten = Peephole.Rewrite(CreateNefFile(script), CreateManifest(), PeepholeRule.StackOpFusion);
            CollectionAssert.AreEqual(script, rewritten.Script.AsMemory().ToArray());
        }

        [TestMethod]
        public void Fusion_RewritesTripleRotAsTwoReverses()
        {
            byte[] original = [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.PUSH3, (byte)OpCode.ROT, (byte)OpCode.ROT, (byte)OpCode.ROT, (byte)OpCode.RET];
            byte[] expected = [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.PUSH3, (byte)OpCode.REVERSE3, (byte)OpCode.REVERSE3, (byte)OpCode.RET];
            byte[] optimized = Apply(original);
            CollectionAssert.AreEqual(expected, optimized);
            Assert.IsLessThan(original.Length, optimized.Length);
            AssertSameBehavior(original, optimized);
            CollectionAssert.AreEqual(optimized, Apply(optimized));
        }

        [TestMethod]
        public void Fusion_RewritesFixedDepthInstructionSpecializations()
        {
            (byte[] Immediate, OpCode Operation, OpCode? Expected, int ItemCount)[] cases =
            [
                ([(byte)OpCode.PUSH0], OpCode.PICK, OpCode.DUP, 1),
                ([(byte)OpCode.PUSH1], OpCode.PICK, OpCode.OVER, 2),
                ([(byte)OpCode.PUSHINT8, 0x00], OpCode.PICK, OpCode.DUP, 1),
                ([(byte)OpCode.PUSH1], OpCode.ROLL, OpCode.SWAP, 2),
                ([(byte)OpCode.PUSH2], OpCode.ROLL, OpCode.ROT, 3),
                ([(byte)OpCode.PUSH0], OpCode.XDROP, OpCode.DROP, 1),
                ([(byte)OpCode.PUSH1], OpCode.XDROP, OpCode.NIP, 2),
                ([(byte)OpCode.PUSH0], OpCode.REVERSEN, null, 0),
                ([(byte)OpCode.PUSH2], OpCode.REVERSEN, OpCode.SWAP, 2),
                ([(byte)OpCode.PUSH3], OpCode.REVERSEN, OpCode.REVERSE3, 3),
                ([(byte)OpCode.PUSH4], OpCode.REVERSEN, OpCode.REVERSE4, 4),
                ([(byte)OpCode.PUSHINT16, 0x02, 0x00], OpCode.ROLL, OpCode.ROT, 3),
                ([(byte)OpCode.PUSHINT32, 0x03, 0x00, 0x00, 0x00], OpCode.REVERSEN, OpCode.REVERSE3, 3),
                ([(byte)OpCode.PUSHINT64, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], OpCode.XDROP, OpCode.NIP, 2),
                ([(byte)OpCode.PUSHINT128, .. new byte[16]], OpCode.REVERSEN, null, 0),
                ([(byte)OpCode.PUSHINT256, 0x04, .. new byte[31]], OpCode.REVERSEN, OpCode.REVERSE4, 4),
            ];

            foreach (var (immediate, operation, expected, itemCount) in cases)
            {
                byte[] prefix = Enumerable.Range(1, itemCount).Select(static value => (byte)((int)OpCode.PUSH0 + value)).ToArray();
                byte[] original = [.. prefix, .. immediate, (byte)operation, (byte)OpCode.RET];
                byte[] expectedScript = expected is OpCode expectedOpCode
                    ? [.. prefix, (byte)expectedOpCode, (byte)OpCode.RET]
                    : [.. prefix, (byte)OpCode.RET];
                byte[] optimized = Apply(original);
                CollectionAssert.AreEqual(expectedScript, optimized, operation.ToString());
                Assert.IsLessThan(original.Length, optimized.Length);
                AssertSameBehavior(original, optimized);
            }
        }

        [TestMethod]
        public void ImmediateFusion_DoesNotRewriteWhenOperationIsJumpTarget()
        {
            byte[] script = [(byte)OpCode.PUSH9, (byte)OpCode.PUSH0, (byte)OpCode.JMP, 0x04,
                (byte)OpCode.PUSH1, (byte)OpCode.PUSH0, (byte)OpCode.PICK, (byte)OpCode.RET];
            NefFile rewritten = Peephole.Rewrite(CreateNefFile(script), CreateManifest(), PeepholeRule.StackOpFusion);
            CollectionAssert.AreEqual(script, rewritten.Script.AsMemory().ToArray());
        }

        [TestMethod]
        public void Fusion_EliminatesSwapWithProducerAndSingleStackOperation()
        {
            (byte[] Setup, byte[] Producer)[] producers =
            [
                ([], [(byte)OpCode.PUSHM1]),
                ([], [(byte)OpCode.PUSH1]),
                ([], [(byte)OpCode.PUSHINT16, 0x34, 0x12]),
                ([], [(byte)OpCode.PUSHINT256, 0x01, .. new byte[31]]),
                ([], [(byte)OpCode.PUSHT]),
                ([], [(byte)OpCode.PUSHNULL]),
                ([], [(byte)OpCode.PUSHDATA1, 0x01, 0x2A]),
                ([], [(byte)OpCode.PUSHDATA4, 0x01, 0x00, 0x00, 0x00, 0x2A]),
                ([(byte)OpCode.INITSLOT, 0, 1], [(byte)OpCode.LDARG0]),
                ([(byte)OpCode.INITSLOT, 0, 1], [(byte)OpCode.LDARG, 0]),
                ([(byte)OpCode.INITSLOT, 2, 0], [(byte)OpCode.LDLOC1]),
                ([(byte)OpCode.INITSSLOT, 1], [(byte)OpCode.LDSFLD0]),
            ];

            foreach (var (setup, producer) in producers)
            {
                List<(byte[] Original, byte[] Expected)> cases =
                [
                    (
                        [.. setup, (byte)OpCode.DUP, .. producer, (byte)OpCode.SWAP, (byte)OpCode.RET],
                        [.. setup, .. producer, (byte)OpCode.OVER, (byte)OpCode.RET]
                    ),
                    (
                        [.. setup, (byte)OpCode.SWAP, .. producer, (byte)OpCode.SWAP, (byte)OpCode.RET],
                        [.. setup, .. producer, (byte)OpCode.ROT, (byte)OpCode.RET]
                    ),
                    (
                        [.. setup, .. producer, (byte)OpCode.DUP, (byte)OpCode.SWAP, (byte)OpCode.RET],
                        [.. setup, .. producer, (byte)OpCode.DUP, (byte)OpCode.RET]
                    ),
                ];
                if (producer.Length > 1)
                {
                    // DUP X SWAP and SWAP X SWAP leave X in place. X OVER SWAP
                    // must relocate X, so it remains a graph-level rewrite.
                    byte[] unchanged = [.. setup, .. producer, (byte)OpCode.OVER, (byte)OpCode.SWAP, (byte)OpCode.RET];
                    CollectionAssert.AreEqual(unchanged, Apply(unchanged));
                }
                else
                {
                    cases.Add((
                        [.. setup, .. producer, (byte)OpCode.OVER, (byte)OpCode.SWAP, (byte)OpCode.RET],
                        [.. setup, (byte)OpCode.DUP, .. producer, (byte)OpCode.RET]
                    ));
                }

                foreach (var (original, expected) in cases)
                {
                    byte[] optimized = Apply(original);
                    CollectionAssert.AreEqual(expected, optimized, producer[0].ToString());
                    Assert.IsLessThan(original.Length, optimized.Length);
                    CollectionAssert.AreEqual(optimized, Apply(optimized));
                }
            }
        }

        [TestMethod]
        [DataRow(OpCode.SWAP, OpCode.DROP, OpCode.NIP, 2)]
        [DataRow(OpCode.TUCK, OpCode.DROP, OpCode.SWAP, 2)]
        [DataRow(OpCode.SWAP, OpCode.OVER, OpCode.TUCK, 2)]
        [DataRow(OpCode.SWAP, OpCode.ROT, OpCode.REVERSE3, 3)]
        [DataRow(OpCode.DUP, OpCode.SWAP, OpCode.DUP, 1)]
        [DataRow(OpCode.OVER, OpCode.REVERSE3, OpCode.OVER, 2)]
        [DataRow(OpCode.TUCK, OpCode.REVERSE3, OpCode.TUCK, 2)]
        [DataRow(OpCode.SWAP, OpCode.TUCK, OpCode.OVER, 2)]
        [DataRow(OpCode.SWAP, OpCode.REVERSE3, OpCode.ROT, 3)]
        public void Fusion_IsIdempotent(OpCode first, OpCode second, OpCode expected, int itemCount)
        {
            byte[] prefix = Enumerable.Range(1, itemCount).Select(static value => (byte)((int)OpCode.PUSH0 + value)).ToArray();
            byte[] once = Apply([.. prefix, (byte)first, (byte)second, (byte)OpCode.RET]);
            byte[] twice = Apply(once);
            CollectionAssert.AreEqual(once, twice);
            Assert.Contains(expected, new Script(once).EnumerateInstructions().Select(static item => item.instruction.OpCode).ToArray());
        }

        [TestMethod]
        public void Fusion_IsEnabledByAllOptimizationLevel()
        {
            byte[] original = [(byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.SWAP, (byte)OpCode.DROP, (byte)OpCode.RET];
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(
                CreateNefFile(original), CreateManifest(), null, CompilationOptions.OptimizationType.All);
            CollectionAssert.AreEqual(new[] { OpCode.PUSH1, OpCode.PUSH2, OpCode.NIP, OpCode.RET },
                new Script(nef.Script.AsMemory().ToArray()).EnumerateInstructions().Select(static item => item.instruction.OpCode).ToArray());
        }

        [TestMethod]
        public void Fusion_ProducerWithStackOpIsEnabledByAllOptimizationLevel()
        {
            byte[] original = [(byte)OpCode.PUSH9, (byte)OpCode.DUP, (byte)OpCode.PUSH1, (byte)OpCode.SWAP, (byte)OpCode.RET];
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(CreateNefFile(original), CreateManifest(), null, CompilationOptions.OptimizationType.All);
            CollectionAssert.AreEqual(new[] { OpCode.PUSH9, OpCode.PUSH1, OpCode.OVER, OpCode.RET },
                new Script(nef.Script.AsMemory().ToArray()).EnumerateInstructions().Select(static item => item.instruction.OpCode).ToArray());
        }

        private static byte[] Apply(byte[] script)
        {
            var (nef, _, _) = Strategies.ApplyPeephole(CreateNefFile(script), CreateManifest(), null, PeepholeRule.StackOpFusion);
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
            string[] stack = engine.ResultStack.Select(static item => $"{item.Type}:{item.GetInteger()}").ToArray();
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
