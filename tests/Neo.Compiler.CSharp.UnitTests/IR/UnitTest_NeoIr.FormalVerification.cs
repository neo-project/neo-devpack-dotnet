// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.FormalVerification.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.IR;
using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VMArray = Neo.VM.Types.Array;
using VMBuffer = Neo.VM.Types.Buffer;

namespace Neo.Compiler.CSharp.UnitTests.IR;

public partial class UnitTest_NeoIr
{
    private static readonly BigInteger[] FormalBoundaryIntegers =
    [
        IrIntRange.NeoVmMin,
        IrIntRange.NeoVmMin + 1,
        -(BigInteger.One << 248) - 1,
        -(BigInteger.One << 248),
        -(BigInteger.One << 248) + 1,
        -(BigInteger.One << 128),
        -(BigInteger.One << 64),
        (BigInteger)long.MinValue - 1,
        long.MinValue,
        (BigInteger)int.MinValue - 1,
        int.MinValue,
        short.MinValue - 1,
        short.MinValue,
        -257,
        -256,
        -255,
        -129,
        -128,
        -127,
        -17,
        -16,
        -2,
        -1,
        0,
        1,
        2,
        15,
        16,
        17,
        127,
        128,
        129,
        255,
        256,
        257,
        short.MaxValue,
        short.MaxValue + 1,
        int.MaxValue,
        (BigInteger)int.MaxValue + 1,
        long.MaxValue,
        (BigInteger)long.MaxValue + 1,
        BigInteger.One << 64,
        BigInteger.One << 128,
        (BigInteger.One << 248) - 1,
        BigInteger.One << 248,
        IrIntRange.NeoVmMax - 1,
        IrIntRange.NeoVmMax,
    ];

    [TestMethod]
    public void Test_FormalIntRangeLattice()
    {
        Random rng = new(0x4E454F49);

        // 1. Verify FromMaxByteSize(0..33) exactness and tightness against Neo.VM.ExecutionEngine SIZE.
        for (int bytes = 0; bytes <= 33; bytes++)
        {
            IrIntRange? maybeRange = IrIntRange.FromMaxByteSize(bytes);
            Assert.IsTrue(maybeRange.HasValue);
            IrIntRange maxRange = maybeRange.Value;
            Assert.IsTrue(maxRange.Min <= maxRange.Max);
            Assert.IsTrue(maxRange.Min >= IrIntRange.NeoVmMin);
            Assert.IsTrue(maxRange.Max <= IrIntRange.NeoVmMax);

            Assert.IsLessThanOrEqualTo(bytes, EvalVmIntegerSize(maxRange.Min), $"Min bound exceeded {bytes} bytes.");
            Assert.IsLessThanOrEqualTo(bytes, EvalVmIntegerSize(maxRange.Max), $"Max bound exceeded {bytes} bytes.");

            if (bytes < 32)
            {
                Assert.AreEqual(bytes + 1, EvalVmIntegerSize(maxRange.Min - 1));
                Assert.AreEqual(bytes + 1, EvalVmIntegerSize(maxRange.Max + 1));
            }
            else
            {
                Assert.AreEqual(IrIntRange.Full, maxRange);
            }
        }
        Assert.IsNull(IrIntRange.FromMaxByteSize(-1));

        // 2. Verify Join, WidenJoin, Intersect, and ToByteSizeRange across boundary & random intervals.
        List<IrIntRange> intervals = [];
        for (int i = 0; i < FormalBoundaryIntegers.Length; i++)
        {
            BigInteger a = FormalBoundaryIntegers[i];
            intervals.Add(IrIntRange.Exact(a));
            if (i + 1 < FormalBoundaryIntegers.Length)
                intervals.Add(new IrIntRange(a, FormalBoundaryIntegers[i + 1]));
        }
        for (int k = 0; k < 400; k++)
        {
            BigInteger x = PickRandomBoundaryOrUniform(rng);
            BigInteger y = PickRandomBoundaryOrUniform(rng);
            intervals.Add(x <= y ? new IrIntRange(x, y) : new IrIntRange(y, x));
        }

        foreach (IrIntRange r in intervals)
        {
            IrIntRange sizeRange = r.ToByteSizeRange();
            Assert.IsTrue(sizeRange.Min >= BigInteger.Zero && sizeRange.Max <= 32);

            foreach (BigInteger witness in SampleWitnesses(r, rng))
            {
                Assert.IsTrue(InRange(r, witness));
                int actualSize = EvalVmIntegerSize(witness);
                Assert.IsTrue(
                    InRange(sizeRange, actualSize),
                    $"Galois violation on {r}.ToByteSizeRange()={sizeRange}: witness {witness} has NeoVM SIZE={actualSize}.");
            }
        }

        for (int trial = 0; trial < 2500; trial++)
        {
            IrIntRange a = intervals[rng.Next(intervals.Count)];
            IrIntRange b = intervals[rng.Next(intervals.Count)];

            IrIntRange joined = a.Join(b);
            IrIntRange reverseJoined = b.Join(a);
            Assert.AreEqual(joined, reverseJoined);
            Assert.IsTrue(InRange(joined, a.Min) && InRange(joined, a.Max));
            Assert.IsTrue(InRange(joined, b.Min) && InRange(joined, b.Max));

            IrIntRange widened = a.WidenJoin(b);
            Assert.IsTrue(widened.Min <= joined.Min && widened.Max >= joined.Max);
            Assert.IsTrue(widened.Min >= IrIntRange.NeoVmMin && widened.Max <= IrIntRange.NeoVmMax);

            IrIntRange? inter = a.Intersect(b);
            Assert.AreEqual(inter, b.Intersect(a));
            foreach (BigInteger w in SampleWitnesses(a, rng))
            {
                bool inBoth = InRange(b, w);
                Assert.AreEqual(inBoth, inter.HasValue && InRange(inter.Value, w));
            }
        }
    }

    [TestMethod]
    public void Test_FormalUnaryAndBinaryTransfers()
    {
        OpCode[] unaryOps =
        [
            OpCode.INC, OpCode.DEC, OpCode.NEGATE, OpCode.ABS, OpCode.SIGN,
            OpCode.INVERT, OpCode.NOT, OpCode.NZ, OpCode.SQRT, OpCode.SIZE, OpCode.ISNULL,
        ];

        StackItemType[] typeTargets =
        [
            StackItemType.Boolean, StackItemType.Integer, StackItemType.ByteString,
            StackItemType.Buffer, StackItemType.Array, StackItemType.Struct, StackItemType.Map,
            StackItemType.Pointer, StackItemType.InteropInterface,
        ];

        StackItem[] adversarialItems = BuildAdversarialStackItems();

        // 1. Unary opcodes: differential check unoptimized vs OptimizeFunction across all adversarial StackItems.
        foreach (OpCode op in unaryOps)
        {
            IrFunction rawFn = BuildSingleOpFunction(op, ReadOnlyMemory<byte>.Empty, arity: 1);
            (IrFunction optFn, IrOptimizationReport rep) = IrOptimizer.OptimizeFunction(rawFn);
            Assert.IsFalse(rep.RolledBackOnVerificationFailure, $"Rollback on unary {op}");
            Assert.AreEqual(0, IrStackVerifier.Verify(optFn).Count);

            byte[] rawScript = AssembleIrModule(new IrModule("UnaryRaw", 0, [rawFn]));
            byte[] optScript = AssembleIrModule(new IrModule("UnaryOpt", 0, [optFn]));

            foreach (StackItem item in adversarialItems)
            {
                using var result = AssertScriptsEquivalent(rawScript, optScript, [CloneTestItem(item)], [CloneTestItem(item)], $"Unary {op}");
            }
        }

        foreach (StackItemType targetType in typeTargets)
        {
            byte[] opnd = [(byte)targetType];
            foreach (OpCode op in new[] { OpCode.ISTYPE, OpCode.CONVERT })
            {
                IrFunction rawFn = BuildSingleOpFunction(op, opnd, arity: 1);
                (IrFunction optFn, IrOptimizationReport rep) = IrOptimizer.OptimizeFunction(rawFn);
                Assert.IsFalse(rep.RolledBackOnVerificationFailure);
                Assert.AreEqual(0, IrStackVerifier.Verify(optFn).Count);

                byte[] rawScript = AssembleIrModule(new IrModule("TypeRaw", 0, [rawFn]));
                byte[] optScript = AssembleIrModule(new IrModule("TypeOpt", 0, [optFn]));

                foreach (StackItem item in adversarialItems)
                {
                    using var result = AssertScriptsEquivalent(rawScript, optScript, [CloneTestItem(item)], [CloneTestItem(item)], $"{op} {targetType}");
                }
            }
        }

        // 2. Binary opcodes: differential verification across mixed StackItem types.
        OpCode[] binaryOps =
        [
            OpCode.ADD, OpCode.SUB, OpCode.MUL, OpCode.DIV, OpCode.MOD,
            OpCode.SHL, OpCode.SHR, OpCode.AND, OpCode.OR, OpCode.XOR,
            OpCode.MIN, OpCode.MAX, OpCode.BOOLAND, OpCode.BOOLOR,
            OpCode.EQUAL, OpCode.NOTEQUAL, OpCode.NUMEQUAL, OpCode.NUMNOTEQUAL,
            OpCode.LT, OpCode.LE, OpCode.GT, OpCode.GE,
            OpCode.CAT, OpCode.LEFT, OpCode.RIGHT, OpCode.PICKITEM,
        ];

        StackItem[] compactPairs = adversarialItems.Take(16).ToArray();
        foreach (OpCode op in binaryOps)
        {
            IrFunction rawFn = BuildSingleOpFunction(op, ReadOnlyMemory<byte>.Empty, arity: 2);
            (IrFunction optFn, IrOptimizationReport rep) = IrOptimizer.OptimizeFunction(rawFn);
            Assert.IsFalse(rep.RolledBackOnVerificationFailure, $"Rollback on binary {op}");
            Assert.AreEqual(0, IrStackVerifier.Verify(optFn).Count);

            byte[] rawScript = AssembleIrModule(new IrModule("BinRaw", 0, [rawFn]));
            byte[] optScript = AssembleIrModule(new IrModule("BinOpt", 0, [optFn]));

            foreach (StackItem a in compactPairs)
            {
                foreach (StackItem b in compactPairs)
                {
                    using var result = AssertScriptsEquivalent(
                        rawScript,
                        optScript,
                        [CloneTestItem(a), CloneTestItem(b)],
                        [CloneTestItem(a), CloneTestItem(b)],
                        $"Binary {op}");
                }
            }
        }

        // 3. Galois soundness of IrDataFlow abstract range transfer across narrowed intervals.
        (BigInteger Lo, BigInteger Hi)[] rangeSeeds =
        [
            (IrIntRange.NeoVmMin, IrIntRange.NeoVmMin + 2),
            (-256, -1),
            (-5, 7),
            (0, 0),
            (0, 15),
            (1, 255),
            (0, 256),
            (IrIntRange.NeoVmMax - 2, IrIntRange.NeoVmMax),
        ];

        OpCode[] rangeBinaryOps =
        [
            OpCode.ADD, OpCode.SUB, OpCode.MUL, OpCode.DIV, OpCode.MOD,
            OpCode.AND, OpCode.OR, OpCode.XOR, OpCode.MIN, OpCode.MAX,
            OpCode.SHL, OpCode.SHR,
            OpCode.LT, OpCode.LE, OpCode.GT, OpCode.GE, OpCode.NUMEQUAL, OpCode.NUMNOTEQUAL, OpCode.EQUAL, OpCode.NOTEQUAL,
        ];

        foreach (OpCode op in rangeBinaryOps)
        {
            foreach (var r1 in rangeSeeds)
            {
                foreach (var r2 in rangeSeeds)
                {
                    IrFunction guardedFn = BuildRangeGuardedBinaryFunction(op, r1.Lo, r1.Hi, r2.Lo, r2.Hi, out IrInstruction targetIns);
                    IrFunctionDataFlow flow = guardedFn.AnalyzeDataFlow();
                    IReadOnlyList<IrStackValue> produced = flow.GetProducedValues(targetIns);
                    Assert.AreEqual(1, produced.Count);
                    IrStackValue absOut = produced[0];

                    (IrFunction optFn, IrOptimizationReport rep) = IrOptimizer.OptimizeFunction(guardedFn);
                    Assert.IsFalse(rep.RolledBackOnVerificationFailure);
                    Assert.AreEqual(0, IrStackVerifier.Verify(optFn).Count);

                    byte[] rawScript = AssembleIrModule(new IrModule("RangeRaw", 0, [guardedFn]));
                    byte[] optScript = AssembleIrModule(new IrModule("RangeOpt", 0, [optFn]));

                    List<BigInteger> w1s = [r1.Lo, r1.Hi, (r1.Lo + r1.Hi) / 2];
                    if (r1.Lo <= 0 && r1.Hi >= 0) w1s.Add(0);
                    if (r1.Lo <= -1 && r1.Hi >= -1) w1s.Add(-1);

                    List<BigInteger> w2s = [r2.Lo, r2.Hi, (r2.Lo + r2.Hi) / 2];
                    if (r2.Lo <= 0 && r2.Hi >= 0) w2s.Add(0);
                    if (r2.Lo <= -1 && r2.Hi >= -1) w2s.Add(-1);

                    foreach (BigInteger x in w1s.Distinct())
                    {
                        foreach (BigInteger y in w2s.Distinct())
                        {
                            using ExecutionEngine eng = AssertScriptsEquivalent(
                                rawScript,
                                optScript,
                                [x, y],
                                [x, y],
                                $"RangeGuarded {op} [{r1.Lo}..{r1.Hi}] x [{r2.Lo}..{r2.Hi}] on ({x}, {y})");

                            if (eng.State == VMState.HALT)
                            {
                                StackItem top = eng.ResultStack.Peek();
                                AssertAbstractValueSound(absOut, top, $"{op}({x}, {y}) in [{r1.Lo}..{r1.Hi}]x[{r2.Lo}..{r2.Hi}]");
                            }
                        }
                    }
                }
            }
        }
    }

    [TestMethod]
    public void Test_FormalBranchNarrowing()
    {
        StackItem[] items = BuildAdversarialStackItems();

        // 1. SIZE-bound branch narrowing across all 6 relational branch opcodes.
        OpCode[] relJumps = [OpCode.JMPEQ_L, OpCode.JMPNE_L, OpCode.JMPLT_L, OpCode.JMPLE_L, OpCode.JMPGT_L, OpCode.JMPGE_L];
        foreach (OpCode jmp in relJumps)
        {
            foreach (int k in new[] { 0, 1, 2, 4, 32 })
            {
                IrFunction fn = BuildSizeNarrowingFunction(jmp, k);
                (IrFunction optFn, IrOptimizationReport rep) = IrOptimizer.OptimizeFunction(fn);
                Assert.IsFalse(rep.RolledBackOnVerificationFailure);
                Assert.AreEqual(0, IrStackVerifier.Verify(optFn).Count);

                byte[] rawScript = AssembleIrModule(new IrModule("SizeNarrowRaw", 0, [fn]));
                byte[] optScript = AssembleIrModule(new IrModule("SizeNarrowOpt", 0, [optFn]));

                foreach (StackItem item in items)
                {
                    using var result = AssertScriptsEquivalent(rawScript, optScript, [CloneTestItem(item)], [CloneTestItem(item)], $"SizeNarrow {jmp} k={k}");
                }
            }
        }

        // 2. ISTYPE + ISNULL + slot overwrite generation-invalidation narrowing.
        foreach (StackItemType checkType in new[] { StackItemType.Integer, StackItemType.Boolean, StackItemType.ByteString, StackItemType.Struct, StackItemType.Buffer })
        {
            IrFunction fn = BuildTypeAndNullNarrowingFunction(checkType);
            (IrFunction optFn, IrOptimizationReport rep) = IrOptimizer.OptimizeFunction(fn);
            Assert.IsFalse(rep.RolledBackOnVerificationFailure);
            Assert.AreEqual(0, IrStackVerifier.Verify(optFn).Count);

            byte[] rawScript = AssembleIrModule(new IrModule("TypeNarrowRaw", 0, [fn]));
            byte[] optScript = AssembleIrModule(new IrModule("TypeNarrowOpt", 0, [optFn]));

            foreach (StackItem item in items)
            {
                using var result = AssertScriptsEquivalent(rawScript, optScript, [CloneTestItem(item)], [CloneTestItem(item)], $"TypeNarrow {checkType}");
            }
        }

        // 3. Formal verification of Roslyn-to-NeoVM IrValueKind mapping soundness (IrTypes.FromRoslynType).
        VerifyRoslynTypeMapping();

        // 4. Formal negative soundness matrix for IrStackVerifier & IrOptimizer rollback safety.
        VerifyVerifierRejections();
    }

    private static void VerifyVerifierRejections()
    {
        static IrFunction MakeSingleBlockFn(
            IReadOnlyList<IrInstruction> ins,
            bool hasInitSlot = false,
            int locals = 0,
            int parms = 0,
            int entryDepth = 0,
            bool returnsVal = false)
        {
            IrBasicBlock b = new(0, 0, Math.Max(0, ins.Count - 1) * 4, ins, isEntryBlock: true);
            return new IrFunction("NegCheck", IrFunctionKind.Ordinary, 0, hasInitSlot, locals, parms, entryDepth, returnsVal,
                returnsVal ? ContractParameterType.Integer : ContractParameterType.Void, [b], isExported: true, abiName: "neg");
        }

        // Verify rollback protection on both IrOptimizer.Optimize(IrModule) and IrOptimizer.OptimizeFunction(IrFunction)
        IrFunction brokenUnderflow = MakeSingleBlockFn([new(0, 0, OpCode.NOP), new(1, 2, OpCode.ADD), new(2, 4, OpCode.RET)], returnsVal: true);
        (IrFunction rolledFn, IrOptimizationReport fnRep) = IrOptimizer.OptimizeFunction(brokenUnderflow);
        Assert.IsTrue(fnRep.RolledBackOnVerificationFailure);
        Assert.IsFalse(fnRep.HasChanges);
        Assert.AreEqual(3, rolledFn.BasicBlocks[0].Instructions.Count);
        StringAssert.Contains(fnRep.FormatSummary(), "rolled back");
        Assert.AreEqual("rolled back on verification failure", fnRep.FormatMetricsSummary());
        Assert.AreEqual("rolled back on verification failure, verified (0 NC5002)", fnRep.FormatMetricsSummary(verified: true));

        IrModule brokenMod = new("BrokenMod", 0, [brokenUnderflow]);
        (IrModule rolledMod, IrOptimizationReport modRep) = brokenMod.Optimize();
        Assert.IsTrue(modRep.RolledBackOnVerificationFailure);
        Assert.AreEqual(1, rolledMod.Functions.Count);
        Assert.AreEqual("rolled back on verification failure", modRep.FormatMetricsSummary());

        IrOptimizationReport measuredRolledBack = modRep with
        {
            ScriptBytesBefore = 100,
            ScriptBytesAfter = 100,
            InstructionsBefore = 12,
            InstructionsAfter = 12,
        };
        Assert.AreEqual(
            "100 -> 100 bytes (0 B, 0.0%), 12 -> 12 instrs (0) | rolled back on verification failure",
            measuredRolledBack.FormatMetricsSummary());
        Assert.AreEqual(
            "100 -> 100 bytes (0 B, 0.0%), 12 -> 12 instrs (0), verified (0 NC5002) | rolled back on verification failure",
            measuredRolledBack.FormatMetricsSummary(verified: true));

        IrOptimizationReport emptyRep = default;
        Assert.AreEqual("no changes", emptyRep.FormatSummary());
        Assert.AreEqual("no changes, verified (0 NC5002)", emptyRep.FormatMetricsSummary(verified: true));
        Assert.AreEqual(0.0, emptyRep.ScriptByteReductionPercent);

        // Negative cases that IrStackVerifier MUST reject with >= 1 diagnostic:
        IrFunction[] invalidFunctions =
        [
            // 1. ENDFINALLY outside finally handler
            MakeSingleBlockFn([new(0, 0, OpCode.ENDFINALLY)]),
            // 2. Malformed INITSLOT operand length
            MakeSingleBlockFn([new(0, 0, OpCode.INITSLOT, new byte[] { 1 }), new(1, 4, OpCode.RET)], hasInitSlot: true, locals: 1),
            // 3. INITSLOT 0, 0
            MakeSingleBlockFn([new(0, 0, OpCode.INITSLOT, new byte[] { 0, 0 }), new(1, 4, OpCode.RET)], hasInitSlot: true),
            // 4. Duplicate INITSLOT
            MakeSingleBlockFn(
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
                new(1, 4, OpCode.INITSLOT, new byte[] { 1, 0 }),
                new(2, 8, OpCode.RET),
            ], hasInitSlot: true, locals: 1),
            // 5. Malformed LDLOC operand length (0 bytes instead of 1)
            MakeSingleBlockFn(
            [
                new(0, 0, OpCode.INITSLOT, new byte[] { 8, 0 }),
                new(1, 4, OpCode.LDLOC),
                new(2, 8, OpCode.DROP),
                new(3, 12, OpCode.RET),
            ], hasInitSlot: true, locals: 8),
            // 6. Slot accessed before INITSLOT
            MakeSingleBlockFn(
            [
                new(0, 0, OpCode.LDLOC0),
                new(1, 4, OpCode.DROP),
                new(2, 8, OpCode.INITSLOT, new byte[] { 1, 0 }),
                new(3, 12, OpCode.RET),
            ], hasInitSlot: true, locals: 1),
            // 7. Invalid StackItemType on CONVERT (Any is forbidden target for CONVERT)
            MakeSingleBlockFn(
            [
                new(0, 0, OpCode.PUSH1),
                new(1, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.Any }),
                new(2, 8, OpCode.DROP),
                new(3, 12, OpCode.RET),
            ]),
            // 8. Malformed PUSHINT32 operand length & malformed PUSHDATA1 length
            MakeSingleBlockFn([new(0, 0, OpCode.PUSHINT32, new byte[] { 1, 2 }), new(1, 4, OpCode.DROP), new(2, 8, OpCode.RET)]),
            MakeSingleBlockFn([new(0, 0, OpCode.PUSHDATA1, new byte[] { 5, 1, 2 }), new(1, 4, OpCode.DROP), new(2, 8, OpCode.RET)]),
            // 9. Negative / out-of-bounds constant index on PICK, ROLL, XDROP, REVERSEN, PACK, PACKMAP
            MakeSingleBlockFn([new(0, 0, OpCode.PUSH1), new(1, 4, OpCode.PUSHM1), new(2, 8, OpCode.PICK), new(3, 12, OpCode.RET)], returnsVal: true),
            MakeSingleBlockFn([new(0, 0, OpCode.PUSH1), new(1, 4, OpCode.PUSH2), new(2, 8, OpCode.ROLL), new(3, 12, OpCode.RET)], returnsVal: true),
            MakeSingleBlockFn([new(0, 0, OpCode.PUSH1), new(1, 4, OpCode.PUSH2), new(2, 8, OpCode.XDROP), new(3, 12, OpCode.RET)]),
            MakeSingleBlockFn([new(0, 0, OpCode.PUSH1), new(1, 4, OpCode.PUSH3), new(2, 8, OpCode.REVERSEN), new(3, 12, OpCode.RET)], returnsVal: true),
            MakeSingleBlockFn([new(0, 0, OpCode.PUSHM1), new(1, 4, OpCode.PACK), new(2, 8, OpCode.RET)], returnsVal: true),
            MakeSingleBlockFn([new(0, 0, OpCode.PUSHM1), new(1, 4, OpCode.PACKMAP), new(2, 8, OpCode.RET)], returnsVal: true),
            // 10. CALL / SYSCALL missing CallSignature
            MakeSingleBlockFn([new(0, 0, OpCode.CALL, new byte[] { 0 }), new(1, 4, OpCode.RET)]),
            MakeSingleBlockFn([new(0, 0, OpCode.SYSCALL, new byte[] { 1, 2, 3, 4 }), new(1, 4, OpCode.RET)]),
            // 11. TRY with neither catch nor finally, ENDTRY with empty handler stack, and interior block terminators
            MakeSingleBlockFn([new(0, 0, OpCode.TRY, new byte[] { 0, 0 })]),
            MakeSingleBlockFn([new(0, 0, OpCode.ENDTRY, new byte[] { 0 })]),
            MakeSingleBlockFn([new(0, 0, OpCode.TRY, new byte[] { 0, 0 }), new(1, 4, OpCode.RET)]),
            MakeSingleBlockFn([new(0, 0, OpCode.PUSH1), new(1, 2, OpCode.PUSH2), new(2, 4, OpCode.RET), new(3, 6, OpCode.DROP), new(4, 8, OpCode.RET)], returnsVal: true),
        ];

        foreach (IrFunction bad in invalidFunctions)
        {
            IReadOnlyList<IrVerificationDiagnostic> diags = IrStackVerifier.Verify(bad);
            Assert.IsGreaterThan(0, diags.Count, $"Expected verifier failure for:\n{IrPrinter.Print(bad)}");
        }

        // 12. RET inside a finally handler & direct jump into finally handler entry MUST be rejected!
        IrBasicBlock t0 = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, secondaryBranchTargetOffset: 100)], isEntryBlock: true);
        IrBasicBlock t1 = new(1, 20, 20, [new(1, 20, OpCode.JMP_L, branchTargetOffset: 100)]);
        IrBasicBlock t2Finally = new(2, 100, 104, [new(2, 100, OpCode.RET)]);
        t0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        t0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        t1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.UnconditionalBranch));
        IrFunction badFinallyFn = new("BadFinally", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [t0, t1, t2Finally]);
        var badFinallyDiags = IrStackVerifier.Verify(badFinallyFn);
        Assert.IsTrue(badFinallyDiags.Any(static d => d.Message.Contains("RET is not permitted inside a finally", StringComparison.Ordinal)));
        Assert.IsTrue(badFinallyDiags.Any(static d => d.Message.Contains("cannot jump or fall into finally", StringComparison.Ordinal)));

        VerifyTailJumpAndStandaloneStaticVerify();
    }

    private static void VerifyTailJumpAndStandaloneStaticVerify()
    {
        // 1. Exported single-function verification and OptimizeFunction with static slot access must succeed without rollback.
        IrBasicBlock staticExpBlock = new(0, 0, 12,
        [
            new(0, 0, OpCode.NOP),
            new(1, 4, OpCode.LDSFLD0),
            new(2, 8, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction staticExpFn = new("GetStatic", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [staticExpBlock], isExported: true, abiName: "get");
        Assert.AreEqual(0, IrStackVerifier.Verify(staticExpFn, staticSlotCount: 1).Count);
        (IrFunction optStaticExp, IrOptimizationReport staticExpRep) = IrOptimizer.OptimizeFunction(staticExpFn);
        Assert.IsFalse(staticExpRep.RolledBackOnVerificationFailure);
        Assert.AreEqual(2, optStaticExp.BasicBlocks[0].Instructions.Count);

        // 2. Cross-function tail-jump whose original BranchTargetOffset (16) collides with a rebuilt synthetic block offset (0 + 2*8 = 16).
        IrBasicBlock noOpB = new(0, 100, 104, [new(0, 100, OpCode.NOP), new(1, 104, OpCode.RET)], isEntryBlock: true);
        IrFunction noOpLeaf = new("NoOpLeaf", IrFunctionKind.Ordinary, 100, false, 0, 0, 0, false, ContractParameterType.Void, [noOpB]);

        IrBasicBlock tailCalleeB = new(0, 16, 28,
        [
            new(0, 16, OpCode.DROP),
            new(1, 20, OpCode.PUSHDATA1, new byte[] { 1, 0x2A }),
            new(2, 24, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction tailCallee = new("TailCallee", IrFunctionKind.Ordinary, 16, false, 0, 1, 1, true, ContractParameterType.Any, [tailCalleeB]);

        IrInstruction callNoOp = new(0, 0, OpCode.CALL_L, branchTargetOffset: 100, callSignature: new IrCallSignature(0, false)) { TargetFunction = noOpLeaf };
        IrBasicBlock d0 = new(0, 0, 4, [callNoOp, new(1, 2, OpCode.DUP), new(2, 4, OpCode.JMPIF_L, branchTargetOffset: 7)], isEntryBlock: true);
        IrBasicBlock d1 = new(1, 6, 6, [new(3, 6, OpCode.RET)]);
        IrBasicBlock d2 = new(2, 7, 7, [new(4, 7, OpCode.JMP_L, branchTargetOffset: 16) { TargetFunction = tailCallee }]);
        d0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        d0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        IrFunction dispatcher = new("Dispatcher", IrFunctionKind.Ordinary, 0, false, 0, 1, 1, true, ContractParameterType.Any, [d0, d1, d2]);

        IrInstruction callDisp = new(1, 36, OpCode.CALL_L, branchTargetOffset: 0, callSignature: new IrCallSignature(1, true)) { TargetFunction = dispatcher };
        IrBasicBlock callerB = new(0, 32, 48,
        [
            new(0, 32, OpCode.PUSH1),
            callDisp,
            new(2, 44, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(3, 48, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction callerFn = new("run", IrFunctionKind.Ordinary, 32, false, 0, 0, 0, true, ContractParameterType.Integer, [callerB], isExported: true, abiName: "run");

        IrModule tailMod = new("TailCollisionMod", 0, [dispatcher, tailCallee, callerFn, noOpLeaf]);
        Assert.AreEqual(0, tailMod.VerifyStack().Count);
        (IrModule optTailMod, IrOptimizationReport tailRep) = tailMod.Optimize();
        Assert.IsFalse(tailRep.RolledBackOnVerificationFailure);
        Assert.AreEqual(0, optTailMod.VerifyStack().Count);

        byte[] rawTailScript = AssembleIrModuleWithBootstrap(tailMod, "run", out int rawTailStart);
        byte[] optTailScript = AssembleIrModuleWithBootstrap(optTailMod, "run", out int optTailStart);
        using ExecutionEngine tailEng = AssertScriptsEquivalent(rawTailScript, optTailScript, [], [], "TailOffsetCollision", rawTailStart, optTailStart);
        Assert.AreEqual(VMState.HALT, tailEng.State);
        Assert.AreEqual((BigInteger)42, tailEng.ResultStack.Peek().GetInteger());

        // 3. TryCatch pre-TRY stack pop (valid) & overwritten SavedDepth slot inside try body (must reject stale restore loop).
        IrBasicBlock tc0 = new(0, 0, 8, [new(0, 0, OpCode.PUSH1), new(1, 4, OpCode.PUSH2), new(2, 8, OpCode.TRY_L, branchTargetOffset: 100)], isEntryBlock: true);
        IrBasicBlock tc1 = new(1, 20, 32, [new(3, 20, OpCode.DROP), new(4, 24, OpCode.DROP), new(5, 28, OpCode.PUSH1), new(6, 32, OpCode.THROW)]);
        IrBasicBlock tc2 = new(2, 100, 108, [new(7, 100, OpCode.DROP), new(8, 108, OpCode.ENDTRY_L, branchTargetOffset: 200)]) { IsCatchHandlerEntry = true };
        IrBasicBlock tc3 = new(3, 200, 200, [new(9, 200, OpCode.RET)]);
        IrBasicBlock[] tcBlocks = [tc0, tc1, tc2, tc3];
        IrBuilder.WireBlockEdges(tcBlocks);
        IrFunction validPopInTry = new("ValidPopInTry", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, tcBlocks);
        Assert.AreEqual(0, IrStackVerifier.Verify(validPopInTry).Count);

        IrBasicBlock ow0 = new(0, 0, 12,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 4, OpCode.DEPTH),
            new(2, 8, OpCode.STLOC0),
            new(3, 12, OpCode.TRY_L, branchTargetOffset: 100),
        ], isEntryBlock: true);
        IrBasicBlock ow1 = new(1, 30, 42,
        [
            new(4, 30, OpCode.PUSH9),
            new(5, 34, OpCode.STLOC0), // overwrites saved-depth slot inside try!
            new(6, 38, OpCode.PUSH1),
            new(7, 42, OpCode.THROW),
        ]);
        IrBasicBlock ow2 = new(2, 100, 104, [new(8, 100, OpCode.PUSH1), new(9, 104, OpCode.PUSH2)]) { IsCatchHandlerEntry = true };
        IrBasicBlock ow3 = new(3, 110, 118, [new(10, 110, OpCode.DEPTH), new(11, 114, OpCode.LDLOC0), new(12, 118, OpCode.JMPLE_L, branchTargetOffset: 200)]);
        IrBasicBlock ow4 = new(4, 130, 134, [new(13, 130, OpCode.DROP), new(14, 134, OpCode.JMP_L, branchTargetOffset: 110)]);
        IrBasicBlock ow5 = new(5, 200, 204, [new(15, 200, OpCode.ENDTRY_L, branchTargetOffset: 300)]);
        IrBasicBlock ow6 = new(6, 300, 300, [new(16, 300, OpCode.RET)]);
        IrBasicBlock[] owBlocks = [ow0, ow1, ow2, ow3, ow4, ow5, ow6];
        IrBuilder.WireBlockEdges(owBlocks);
        IrFunction staleCatchDepth = new("StaleCatchDepth", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, owBlocks);
        Assert.IsGreaterThan(0, IrStackVerifier.Verify(staleCatchDepth).Count);

        VerifySavedDepthFloorAndCatchBounds();
    }

    private static void VerifySavedDepthFloorAndCatchBounds()
    {
        // 1. SavedDepth invalidated when stack drops below D before a restore loop:
        //    [PUSH 99, DEPTH, STLOC0, DROP, NEWARRAY0, UNPACK, DROP] -> restore loop -> [PUSH0, ROLL, RET] must still FAULT on NeoVM!
        IrBasicBlock sd0 = new(0, 0, 24,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 4, OpCode.PUSHINT8, new byte[] { 99 }),
            new(2, 8, OpCode.DEPTH),
            new(3, 12, OpCode.STLOC0),
            new(4, 16, OpCode.DROP),
            new(5, 20, OpCode.NEWARRAY0),
            new(6, 22, OpCode.UNPACK),
            new(7, 24, OpCode.DROP),
        ], isEntryBlock: true);
        IrBasicBlock sd1 = new(1, 50, 58, [new(8, 50, OpCode.DEPTH), new(9, 54, OpCode.LDLOC0), new(10, 58, OpCode.JMPLE_L, branchTargetOffset: 100)]);
        IrBasicBlock sd2 = new(2, 70, 74, [new(11, 70, OpCode.DROP), new(12, 74, OpCode.JMP_L, branchTargetOffset: 50)]);
        IrBasicBlock sd3 = new(3, 100, 108, [new(13, 100, OpCode.PUSH0), new(14, 104, OpCode.ROLL), new(15, 108, OpCode.RET)]);
        IrBasicBlock[] sdBlocks = [sd0, sd1, sd2, sd3];
        IrBuilder.WireBlockEdges(sdBlocks);
        IrFunction sdFn = new("SavedDepthPopped", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, true, ContractParameterType.Integer, sdBlocks, isExported: true, abiName: "run");
        (IrFunction optSdFn, IrOptimizationReport sdRep) = IrOptimizer.OptimizeFunction(sdFn);
        Assert.IsFalse(sdRep.RolledBackOnVerificationFailure);
        byte[] rawSdScript = AssembleIrModule(new IrModule("RawSd", 0, [sdFn]));
        byte[] optSdScript = AssembleIrModule(new IrModule("OptSd", 0, [optSdFn]));
        using ExecutionEngine sdEng = AssertScriptsEquivalent(rawSdScript, optSdScript, [], [], "SavedDepthPoppedRollFault");
        Assert.AreEqual(VMState.FAULT, sdEng.State);

        // 2. TryCatch where try pops pre-TRY items below savedDepth (D=3 -> 0) before THROW: restore loop in catch cannot fabricate Exact(3).
        IrBasicBlock cp0 = new(0, 0, 24,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 4, OpCode.PUSH1),
            new(2, 8, OpCode.PUSH2),
            new(3, 12, OpCode.PUSH3),
            new(4, 16, OpCode.DEPTH),
            new(5, 20, OpCode.STLOC0),
            new(6, 24, OpCode.TRY_L, branchTargetOffset: 100),
        ], isEntryBlock: true);
        IrBasicBlock cp1 = new(1, 40, 56,
        [
            new(7, 40, OpCode.DROP),
            new(8, 44, OpCode.DROP),
            new(9, 48, OpCode.DROP),
            new(10, 52, OpCode.PUSH1),
            new(11, 56, OpCode.THROW),
        ]);
        IrBasicBlock cp2 = new(2, 100, 108, [new(12, 100, OpCode.DEPTH), new(13, 104, OpCode.LDLOC0), new(14, 108, OpCode.JMPLE_L, branchTargetOffset: 200)]) { IsCatchHandlerEntry = true };
        IrBasicBlock cp3 = new(3, 120, 124, [new(15, 120, OpCode.DROP), new(16, 124, OpCode.JMP_L, branchTargetOffset: 100)]);
        IrBasicBlock cp4 = new(4, 200, 212, [new(17, 200, OpCode.DROP), new(18, 204, OpCode.DROP), new(19, 208, OpCode.DROP), new(20, 212, OpCode.ENDTRY_L, branchTargetOffset: 300)]);
        IrBasicBlock cp5 = new(5, 300, 300, [new(21, 300, OpCode.RET)]);
        IrBasicBlock[] cpBlocks = [cp0, cp1, cp2, cp3, cp4, cp5];
        IrBuilder.WireBlockEdges(cpBlocks);
        Assert.IsGreaterThan(0, IrStackVerifier.Verify(new IrFunction("CatchPoppedBelowSaved", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, cpBlocks)).Count);

        // 3. Catch handler stack underflow ([DROP, ADD, DROP]) and under-filled value RET ([DROP, ENDTRY -> value RET]) must be rejected.
        IrBasicBlock cu0 = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, branchTargetOffset: 100)], isEntryBlock: true);
        IrBasicBlock cu1 = new(1, 20, 24, [new(1, 20, OpCode.PUSH1), new(2, 24, OpCode.THROW)]);
        IrBasicBlock cu2 = new(2, 100, 112, [new(3, 100, OpCode.DROP), new(4, 104, OpCode.ADD), new(5, 108, OpCode.DROP), new(6, 112, OpCode.ENDTRY_L, branchTargetOffset: 200)]) { IsCatchHandlerEntry = true };
        IrBasicBlock cu3 = new(3, 200, 200, [new(7, 200, OpCode.RET)]);
        IrBasicBlock[] cuBlocks = [cu0, cu1, cu2, cu3];
        IrBuilder.WireBlockEdges(cuBlocks);
        Assert.IsGreaterThan(0, IrStackVerifier.Verify(new IrFunction("CatchUnderflow", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, cuBlocks)).Count);

        IrBasicBlock ur2 = new(2, 100, 108, [new(3, 100, OpCode.DROP), new(4, 108, OpCode.ENDTRY_L, branchTargetOffset: 200)]) { IsCatchHandlerEntry = true };
        IrBasicBlock[] urBlocks = [new(0, 0, 0, [new(0, 0, OpCode.TRY_L, branchTargetOffset: 100)], isEntryBlock: true), new(1, 20, 24, [new(1, 20, OpCode.PUSH1), new(2, 24, OpCode.THROW)]), ur2, new(3, 200, 200, [new(5, 200, OpCode.RET)])];
        IrBuilder.WireBlockEdges(urBlocks);
        Assert.IsGreaterThan(0, IrStackVerifier.Verify(new IrFunction("UnderfilledCatchRet", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, urBlocks)).Count);

        // 4. ExtractEntrySavedDepths must reject non-zero entry depth snapshot (D=3) dropped before TRY/FINALLY.
        IrBasicBlock ef0 = new(0, 0, 36,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 4, OpCode.PUSH1),
            new(2, 8, OpCode.PUSH2),
            new(3, 12, OpCode.PUSH3),
            new(4, 16, OpCode.DEPTH),
            new(5, 20, OpCode.STLOC0),
            new(6, 24, OpCode.DROP),
            new(7, 28, OpCode.DROP),
            new(8, 32, OpCode.DROP),
            new(9, 36, OpCode.TRY_L, secondaryBranchTargetOffset: 100),
        ], isEntryBlock: true);
        IrBasicBlock ef1 = new(1, 50, 50, [new(10, 50, OpCode.ENDTRY_L, branchTargetOffset: 300)]);
        IrBasicBlock ef2 = new(2, 100, 104, [new(11, 100, OpCode.PUSH1), new(12, 104, OpCode.JMPIF_L, branchTargetOffset: 150)]) { IsFinallyHandlerEntry = true };
        IrBasicBlock ef2b = new(3, 120, 120, [new(13, 120, OpCode.ENDFINALLY)]);
        IrBasicBlock ef3 = new(4, 150, 158, [new(14, 150, OpCode.DEPTH), new(15, 154, OpCode.LDLOC0), new(16, 158, OpCode.JMPLE_L, branchTargetOffset: 200)]);
        IrBasicBlock ef4 = new(5, 170, 174, [new(17, 170, OpCode.DROP), new(18, 174, OpCode.JMP_L, branchTargetOffset: 150)]);
        IrBasicBlock ef5 = new(6, 200, 208, [new(19, 200, OpCode.ADD), new(20, 204, OpCode.ADD), new(21, 208, OpCode.THROW)]);
        IrBasicBlock ef6 = new(7, 300, 300, [new(22, 300, OpCode.RET)]);
        IrBasicBlock[] efBlocks = [ef0, ef1, ef2, ef2b, ef3, ef4, ef5, ef6];
        IrBuilder.WireBlockEdges(efBlocks);
        Assert.IsGreaterThan(0, IrStackVerifier.Verify(new IrFunction("NonZeroEntrySavedFinally", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, efBlocks)).Count);
    }

    private static void VerifyRoslynTypeMapping()
    {
        Assert.AreEqual(IrValueKind.Unknown, IrValueKindExtensions.FromRoslynType(null));
        Assert.AreEqual(IrValueKind.Unknown, IrValueKindExtensions.FromStackItemType(StackItemType.Any));
        Assert.AreEqual(IrValueKind.Pointer, IrValueKindExtensions.FromStackItemType(StackItemType.Pointer));
        Assert.AreEqual(IrValueKind.InteropInterface, IrValueKindExtensions.FromStackItemType(StackItemType.InteropInterface));

        SyntaxTree tree = CSharpSyntaxTree.ParseText("""
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;
            public enum SampleEnum : byte { A = 1 }
            public struct UserStruct { public int X; }
            public class Holder
            {
                public bool FBool;
                public sbyte FSByte;
                public byte FByte;
                public short FInt16;
                public ushort FUInt16;
                public int FInt32;
                public uint FUInt32;
                public long FInt64;
                public ulong FUInt64;
                public nint FNInt;
                public nuint FNUInt;
                public char FChar;
                public SampleEnum FEnum;
                public BigInteger FBig;
                public (int, int) FTuple;
                public UserStruct FStruct;
                public ContractManifest FManifest;
                public int? FNullable;
                public byte[] FBytes;
                public string FStr;
                public ReadOnlySpan<byte> FSpan => default;
            }
            """);

        CSharpCompilation comp = CSharpCompilation.Create(
            "TypeMappingCheck",
            [tree],
            TestHelper.CompilerReferences.Value.All);

        INamedTypeSymbol holder = comp.GetTypeByMetadataName("Holder")!;
        IrValueKind KindOf(string member) =>
            IrValueKindExtensions.FromRoslynType(holder.GetMembers(member).First() switch
            {
                IFieldSymbol f => f.Type,
                IPropertySymbol p => p.Type,
                _ => null,
            });

        Assert.AreEqual(IrValueKind.Boolean, KindOf("FBool"));
        foreach (string intField in new[] { "FSByte", "FByte", "FInt16", "FUInt16", "FInt32", "FUInt32", "FInt64", "FUInt64", "FNInt", "FNUInt", "FChar", "FEnum", "FBig" })
            Assert.AreEqual(IrValueKind.Integer, KindOf(intField), intField);

        Assert.AreEqual(IrValueKind.Struct, KindOf("FTuple"));
        Assert.AreEqual(IrValueKind.Struct, KindOf("FStruct"));
        // Framework metadata structs, Nullable<T>, reference types, byte[], and BCL ref structs MUST map to Unknown!
        Assert.AreEqual(IrValueKind.Unknown, KindOf("FManifest"));
        Assert.AreEqual(IrValueKind.Unknown, KindOf("FNullable"));
        Assert.AreEqual(IrValueKind.Unknown, KindOf("FBytes"));
        Assert.AreEqual(IrValueKind.Unknown, KindOf("FStr"));
        Assert.AreEqual(IrValueKind.Unknown, KindOf("FSpan"));
    }

    private static int EvalVmIntegerSize(BigInteger value)
    {
        using ScriptBuilder sb = new();
        sb.EmitPush(value);
        sb.Emit(OpCode.SIZE);
        using ExecutionEngine engine = new();
        engine.LoadScript(sb.ToArray());
        Assert.AreEqual(VMState.HALT, engine.Execute());
        return (int)engine.ResultStack.Pop().GetInteger();
    }

    private static BigInteger PickRandomBoundaryOrUniform(Random rng)
    {
        if (rng.Next(2) == 0)
            return FormalBoundaryIntegers[rng.Next(FormalBoundaryIntegers.Length)];

        int byteLen = rng.Next(1, 33);
        byte[] buf = new byte[byteLen];
        rng.NextBytes(buf);
        if (byteLen == 32)
            buf[31] &= 0x7F;
        BigInteger val = new(buf, isUnsigned: false, isBigEndian: false);
        return rng.Next(2) == 0 ? val : BigInteger.Max(IrIntRange.NeoVmMin, -val);
    }

    private static bool InRange(IrIntRange r, BigInteger value)
        => value >= r.Min && value <= r.Max;

    private static IEnumerable<BigInteger> SampleWitnesses(IrIntRange r, Random rng)
    {
        yield return r.Min;
        yield return r.Max;
        BigInteger mid = (r.Min + r.Max) >> 1;
        if (InRange(r, mid))
            yield return mid;
        foreach (BigInteger b in new BigInteger[] { -256, -129, -128, -1, 0, 1, 127, 128, 255, 256 })
        {
            if (InRange(r, b))
                yield return b;
        }
        if (r.Max > r.Min)
        {
            BigInteger span = r.Max - r.Min;
            if (span <= 1000)
                yield return r.Min + rng.Next((int)span + 1);
        }
    }

    internal static StackItem[] BuildAdversarialStackItems()
    {
        byte[] bytes33Zeros = new byte[33];
        byte[] bytes33NonZero = new byte[33];
        bytes33NonZero[32] = 1;
        byte[] bytes1025 = new byte[(int)ExecutionEngineLimits.Default.MaxComparableSize + 1];
        bytes1025[0] = 0xAB;

        Map map = new();
        map[(ByteString)"k"] = 7;

        return
        [
            StackItem.Null,
            StackItem.True,
            StackItem.False,
            (Integer)BigInteger.Zero,
            (Integer)BigInteger.One,
            (Integer)BigInteger.MinusOne,
            (Integer)127,
            (Integer)128,
            (Integer)(-128),
            (Integer)256,
            (Integer)IrIntRange.NeoVmMax,
            (Integer)IrIntRange.NeoVmMin,
            ByteString.Empty,
            (ByteString)new byte[] { 0x00 },
            (ByteString)new byte[] { 0x01, 0x02 },
            (ByteString)bytes33Zeros,
            (ByteString)bytes33NonZero,
            (ByteString)bytes1025,
            new VMBuffer(new byte[] { 0x01, 0x02 }),
            new VMBuffer(bytes33NonZero),
            new VMArray([1, 2]),
            new Struct([1, 2]),
            map,
            new Neo.VM.Types.Pointer(new Script(new byte[] { (byte)OpCode.RET }), 0),
            new InteropInterface(new object()),
        ];
    }

    internal static StackItem CloneTestItem(StackItem item)
    {
        // VM DeepCopy turns a Buffer into a ByteString. Preserve the runtime type
        // and shared references, including cycles, for differential execution.
        Dictionary<StackItem, StackItem> copies = new(ReferenceEqualityComparer.Instance);
        return Copy(item);

        StackItem Copy(StackItem value)
        {
            if (copies.TryGetValue(value, out var existing))
                return existing;
            if (value is VMBuffer buffer)
                return copies[value] = new VMBuffer(buffer.InnerBuffer.Span);
            if (value is VMArray array)
            {
                VMArray result = value is Struct ? new Struct() : new VMArray();
                copies.Add(value, result);
                foreach (var child in array)
                    result.Add(Copy(child));
                return result;
            }
            if (value is Map map)
            {
                Map result = new();
                copies.Add(value, result);
                foreach (var pair in map)
                    result[pair.Key] = Copy(pair.Value);
                return result;
            }
            return value;
        }
    }

    private static void AssertAbstractValueSound(IrStackValue absVal, StackItem actual, string context)
    {
        if (absVal.Kind == IrValueKind.Null)
        {
            Assert.IsTrue(actual.IsNull, $"Expected Null for {context}, got {actual.Type}");
            return;
        }

        if (absVal.Kind != IrValueKind.Unknown)
        {
            Assert.IsFalse(actual.IsNull, $"Expected non-null {absVal.Kind} for {context}, got Null");
            Assert.AreEqual(absVal.Kind, IrValueKindExtensions.FromStackItemType(actual.Type), $"Kind mismatch for {context}");
        }

        if (absVal.IsKnownNonNull)
            Assert.IsFalse(actual.IsNull, $"KnownNonNull violated for {context}");

        if (absVal.BoolConstant is bool expectedBool)
            Assert.AreEqual(expectedBool, actual.GetBoolean(), $"BoolConstant mismatch for {context}");

        if (absVal.IntConstant is BigInteger expectedInt)
            Assert.AreEqual(expectedInt, actual.GetInteger(), $"IntConstant mismatch for {context}");

        if (absVal.EffectiveIntRange is IrIntRange expectedRange && absVal.Kind == IrValueKind.Integer)
        {
            BigInteger actualInt = actual.GetInteger();
            Assert.IsTrue(InRange(expectedRange, actualInt), $"Range {expectedRange} violated by {actualInt} for {context}");
        }

        if (absVal.ByteStringConstant is IrByteStringConstant expectedBs)
            Assert.IsTrue(actual.GetSpan().SequenceEqual(expectedBs.Bytes.Span), $"ByteStringConstant mismatch for {context}");
    }

    private static IrFunction BuildSingleOpFunction(OpCode op, ReadOnlyMemory<byte> operand, int arity)
    {
        List<IrInstruction> ins =
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, (byte)arity }),
        ];
        int idx = 1;
        int off = 3;
        for (int a = 0; a < arity; a++)
        {
            (OpCode ldOp, ReadOnlyMemory<byte> ldOpnd) = IrOpStackEffect.EncodeSlotAccess(IrSlotKind.Argument, isStore: false, (byte)a);
            ins.Add(new IrInstruction(idx++, off, ldOp, ldOpnd));
            off += 1 + ldOpnd.Length;
        }
        ins.Add(new IrInstruction(idx++, off, op, operand));
        off += 1 + operand.Length;
        ins.Add(new IrInstruction(idx, off, OpCode.RET));

        IrBasicBlock bb0 = new(0, 0, off, ins, isEntryBlock: true);
        return new IrFunction($"Single_{op}", IrFunctionKind.Ordinary, 0, true, 0, arity, arity, true, ContractParameterType.Any, [bb0], isExported: true, abiName: "run");
    }

    private static IrFunction BuildRangeGuardedBinaryFunction(
        OpCode op,
        BigInteger lo1,
        BigInteger hi1,
        BigInteger lo2,
        BigInteger hi2,
        out IrInstruction targetIns)
    {
        int idx = 0;
        IrInstruction PushConst(int offset, BigInteger v)
        {
            Assert.IsTrue(IrOpStackEffect.TryEncodePushInteger(v, out OpCode pop, out ReadOnlyMemory<byte> popnd));
            return new IrInstruction(idx++, offset, pop, popnd);
        }

        IrBasicBlock bb0 = new(0, 0, 16,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            new(idx++, 8, OpCode.LDARG0),
            new(idx++, 12, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 16, OpCode.JMPIFNOT_L, branchTargetOffset: 700),
        ], isEntryBlock: true);

        IrBasicBlock bb1 = new(1, 100, 116,
        [
            new(idx++, 100, OpCode.LDARG1),
            new(idx++, 108, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 116, OpCode.JMPIFNOT_L, branchTargetOffset: 700),
        ]);

        IrBasicBlock bb2 = new(2, 200, 216,
        [
            new(idx++, 200, OpCode.LDARG0),
            PushConst(208, lo1),
            new(idx++, 216, OpCode.JMPLT_L, branchTargetOffset: 700),
        ]);

        IrBasicBlock bb3 = new(3, 300, 316,
        [
            new(idx++, 300, OpCode.LDARG0),
            PushConst(308, hi1),
            new(idx++, 316, OpCode.JMPGT_L, branchTargetOffset: 700),
        ]);

        IrBasicBlock bb4 = new(4, 400, 416,
        [
            new(idx++, 400, OpCode.LDARG1),
            PushConst(408, lo2),
            new(idx++, 416, OpCode.JMPLT_L, branchTargetOffset: 700),
        ]);

        IrBasicBlock bb5 = new(5, 500, 516,
        [
            new(idx++, 500, OpCode.LDARG1),
            PushConst(508, hi2),
            new(idx++, 516, OpCode.JMPGT_L, branchTargetOffset: 700),
        ]);

        targetIns = new IrInstruction(idx + 2, 616, op);
        IrBasicBlock bb6 = new(6, 600, 624,
        [
            new(idx++, 600, OpCode.LDARG0),
            new(idx++, 608, OpCode.LDARG1),
            targetIns,
            new(idx + 1, 624, OpCode.RET),
        ]);
        idx += 2;

        IrBasicBlock bb7 = new(7, 700, 700,
        [
            new(idx, 700, OpCode.ABORT),
        ]);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3, bb4, bb5, bb6, bb7];
        IrBuilder.WireBlockEdges(blocks);
        return new IrFunction($"Guarded_{op}", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Any, blocks, isExported: true, abiName: "run");
    }

    private static IrFunction BuildSizeNarrowingFunction(OpCode relJmp, int sizeBound)
    {
        int idx = 0;
        Assert.IsTrue(IrOpStackEffect.TryEncodePushInteger(sizeBound, out OpCode pushK, out ReadOnlyMemory<byte> pushKOpnd));

        IrBasicBlock bb0 = new(0, 0, 24,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new(idx++, 8, OpCode.LDARG0),
            new(idx++, 16, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 24, OpCode.JMPIFNOT_L, branchTargetOffset: 300),
        ], isEntryBlock: true);

        IrBasicBlock bb1 = new(1, 100, 124,
        [
            new(idx++, 100, OpCode.LDARG0),
            new(idx++, 108, OpCode.SIZE),
            new(idx++, 116, pushK, pushKOpnd),
            new(idx++, 124, relJmp, branchTargetOffset: 200),
        ]);

        IrBasicBlock bb2 = new(2, 150, 174,
        [
            new(idx++, 150, OpCode.LDARG0),
            new(idx++, 158, OpCode.PUSHINT8, new byte[] { 127 }),
            new(idx++, 166, OpCode.GT),
            new(idx++, 174, OpCode.RET),
        ]);

        IrBasicBlock bb3 = new(3, 200, 256,
        [
            new(idx++, 200, OpCode.LDARG0),
            new(idx++, 208, OpCode.PUSHINT8, new byte[] { 127 }),
            new(idx++, 216, OpCode.LE),
            new(idx++, 224, OpCode.LDARG0),
            new(idx++, 232, OpCode.PUSH0),
            new(idx++, 240, OpCode.NUMEQUAL),
            new(idx++, 248, OpCode.BOOLOR),
            new(idx++, 256, OpCode.RET),
        ]);

        IrBasicBlock bb4 = new(4, 300, 308,
        [
            new(idx++, 300, OpCode.PUSHF),
            new(idx, 308, OpCode.RET),
        ]);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3, bb4];
        IrBuilder.WireBlockEdges(blocks);
        return new IrFunction($"SizeNarrow_{relJmp}_{sizeBound}", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Boolean, blocks, isExported: true, abiName: "run");
    }

    private static IrFunction BuildTypeAndNullNarrowingFunction(StackItemType checkType)
    {
        int idx = 0;
        IrBasicBlock bb0 = new(0, 0, 24,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 1, 1 }),
            new(idx++, 8, OpCode.LDARG0),
            new(idx++, 16, OpCode.ISNULL),
            new(idx++, 24, OpCode.JMPIF_L, branchTargetOffset: 300),
        ], isEntryBlock: true);

        IrBasicBlock bb1 = new(1, 100, 124,
        [
            new(idx++, 100, OpCode.LDARG0),
            new(idx++, 108, OpCode.ISTYPE, new byte[] { (byte)checkType }),
            new(idx++, 116, OpCode.NOT),
            new(idx++, 124, OpCode.JMPIF_L, branchTargetOffset: 220),
        ]);

        IrBasicBlock bb2 = new(2, 150, 210,
        [
            new(idx++, 150, OpCode.LDARG0),
            new(idx++, 158, OpCode.ISNULL),
            new(idx++, 166, OpCode.LDARG0),
            new(idx++, 174, OpCode.ISTYPE, new byte[] { (byte)checkType }),
            new(idx++, 182, OpCode.BOOLOR),
            new(idx++, 190, OpCode.PUSHNULL),
            new(idx++, 194, OpCode.STARG0),
            new(idx++, 198, OpCode.LDARG0),
            new(idx++, 202, OpCode.ISNULL),
            new(idx++, 206, OpCode.BOOLAND),
            new(idx++, 210, OpCode.RET),
        ]);

        IrBasicBlock bb3 = new(3, 220, 236,
        [
            new(idx++, 220, OpCode.LDARG0),
            new(idx++, 228, OpCode.ISNULL),
            new(idx++, 236, OpCode.RET),
        ]);

        IrBasicBlock bb4 = new(4, 300, 324,
        [
            new(idx++, 300, OpCode.LDARG0),
            new(idx++, 308, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 316, OpCode.ISNULL),
            new(idx, 324, OpCode.RET),
        ]);

        IrBasicBlock[] blocks = [bb0, bb1, bb2, bb3, bb4];
        IrBuilder.WireBlockEdges(blocks);
        return new IrFunction($"TypeNullNarrow_{checkType}", IrFunctionKind.Ordinary, 0, true, 1, 1, 1, true, ContractParameterType.Boolean, blocks, isExported: true, abiName: "run");
    }
}
