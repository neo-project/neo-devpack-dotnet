// Copyright (C) 2015-2026 The Neo Project.
//
// ComparisonJumpFusionTests.cs file belongs to the neo project and is free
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
    public class ComparisonJumpFusionTests
    {
        [TestMethod]
        [DataRow(OpCode.NUMEQUAL, OpCode.JMPIF, OpCode.JMPEQ)]
        [DataRow(OpCode.NUMEQUAL, OpCode.JMPIFNOT, OpCode.JMPNE)]
        [DataRow(OpCode.NUMNOTEQUAL, OpCode.JMPIF, OpCode.JMPNE)]
        [DataRow(OpCode.NUMNOTEQUAL, OpCode.JMPIFNOT, OpCode.JMPEQ)]
        [DataRow(OpCode.NUMEQUAL, OpCode.JMPIF_L, OpCode.JMPEQ)]
        [DataRow(OpCode.NUMEQUAL, OpCode.JMPIFNOT_L, OpCode.JMPNE)]
        [DataRow(OpCode.NUMNOTEQUAL, OpCode.JMPIF_L, OpCode.JMPNE)]
        [DataRow(OpCode.NUMNOTEQUAL, OpCode.JMPIFNOT_L, OpCode.JMPEQ)]
        public void Fusion_RewritesNumericEqualityBeforeConditionalJump(OpCode comparison, OpCode jump, OpCode expectedJump)
        {
            foreach (byte right in new[] { (byte)OpCode.PUSH1, (byte)OpCode.PUSH2 })
            {
                byte[] original = CreateBranchScript(comparison, jump, (byte)OpCode.PUSH1, right);
                byte[] optimized = Apply(original);
                CollectionAssert.AreEqual(new[] { OpCode.PUSH1, (OpCode)right, expectedJump, OpCode.PUSH9, OpCode.RET, OpCode.PUSH10, OpCode.RET }, GetOpCodes(optimized));
                int expectedSavings = jump is OpCode.JMPIF_L or OpCode.JMPIFNOT_L ? 4 : 1;
                Assert.AreEqual(expectedSavings, original.Length - optimized.Length);
            }
        }

        [TestMethod]
        [DataRow(OpCode.NUMEQUAL, OpCode.JMPIF_L, OpCode.JMPEQ_L)]
        [DataRow(OpCode.NUMEQUAL, OpCode.JMPIFNOT_L, OpCode.JMPNE_L)]
        [DataRow(OpCode.NUMNOTEQUAL, OpCode.JMPIF_L, OpCode.JMPNE_L)]
        [DataRow(OpCode.NUMNOTEQUAL, OpCode.JMPIFNOT_L, OpCode.JMPEQ_L)]
        public void Fusion_MapsLongComparisonJumpsBeforeCompaction(OpCode comparison, OpCode jump, OpCode expectedJump)
        {
            byte[] script = CreateBranchScript(comparison, jump, (byte)OpCode.PUSH1, (byte)OpCode.PUSH2);
            NefFile rewritten = Peephole.Rewrite(CreateNefFile(script), CreateManifest(), PeepholeRule.FuseNumericComparisonJump);
            CollectionAssert.AreEqual(
                new[] { OpCode.PUSH1, OpCode.PUSH2, OpCode.NOP, expectedJump, OpCode.PUSH9, OpCode.RET, OpCode.PUSH10, OpCode.RET },
                GetOpCodes(rewritten.Script.AsMemory().ToArray()));
            Assert.AreEqual(script.Length, rewritten.Script.Length);
        }


        [TestMethod]
        public void Fusion_RemapsBackwardJumpTarget()
        {
            byte[] original =
            [
                (byte)OpCode.JMP, 4,
                (byte)OpCode.PUSH9, (byte)OpCode.RET,
                (byte)OpCode.PUSH1, (byte)OpCode.PUSH1,
                (byte)OpCode.NUMEQUAL,
                (byte)OpCode.JMPIF, unchecked((byte)-5),
                (byte)OpCode.PUSH10, (byte)OpCode.RET,
            ];
            byte[] expected =
            [
                (byte)OpCode.JMP, 4,
                (byte)OpCode.PUSH9, (byte)OpCode.RET,
                (byte)OpCode.PUSH1, (byte)OpCode.PUSH1,
                (byte)OpCode.JMPEQ, unchecked((byte)-4),
                (byte)OpCode.PUSH10, (byte)OpCode.RET,
            ];
            byte[] optimized = Apply(original);
            CollectionAssert.AreEqual(expected, optimized);
        }


        [TestMethod]
        public void Fusion_IsEnabledByAllOptimizationLevel()
        {
            byte[] original = CreateBranchScript(OpCode.NUMEQUAL, OpCode.JMPIF, (byte)OpCode.PUSH1, (byte)OpCode.PUSH1);
            var (nef, _, _) = Neo.Optimizer.Optimizer.Optimize(
                CreateNefFile(original), CreateManifest(), null, CompilationOptions.OptimizationType.All);
            CollectionAssert.AreEqual(
                new[] { OpCode.PUSH1, OpCode.PUSH1, OpCode.JMPEQ, OpCode.PUSH9, OpCode.RET, OpCode.PUSH10, OpCode.RET },
                GetOpCodes(nef.Script.AsMemory().ToArray()));
        }

        private static byte[] Apply(byte[] script)
        {
            var (nef, _, _) = Strategies.ApplyPeephole(CreateNefFile(script), CreateManifest(), null, PeepholeRule.FuseNumericComparisonJump);
            return nef.Script.AsMemory().ToArray();
        }

        private static byte[] CreateBranchScript(OpCode comparison, OpCode jump, byte left, byte right)
        {
            List<byte> script = [left, right, (byte)comparison, (byte)jump];
            if (jump is OpCode.JMPIF_L or OpCode.JMPIFNOT_L)
                script.AddRange([7, 0, 0, 0]);
            else
                script.Add(4);
            script.AddRange([(byte)OpCode.PUSH9, (byte)OpCode.RET, (byte)OpCode.PUSH10, (byte)OpCode.RET]);
            return [.. script];
        }

        private static OpCode[] GetOpCodes(byte[] script)
        {
            return new Script(script).EnumerateInstructions().Select(static item => item.instruction.OpCode).ToArray();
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
