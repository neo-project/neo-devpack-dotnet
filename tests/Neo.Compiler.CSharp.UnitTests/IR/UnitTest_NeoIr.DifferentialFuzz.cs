// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.DifferentialFuzz.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.ControlFlow;
using Neo.Compiler.IR;
using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VMArray = Neo.VM.Types.Array;
using VMBuffer = Neo.VM.Types.Buffer;

namespace Neo.Compiler.CSharp.UnitTests.IR;

public partial class UnitTest_NeoIr
{
    [TestMethod]
    public void DifferentialChecksDistinguishFaults()
    {
        byte[] abort = [(byte)OpCode.ABORT];
        byte[] divide = [(byte)OpCode.PUSH1, (byte)OpCode.PUSH0, (byte)OpCode.DIV, (byte)OpCode.RET];
        Assert.ThrowsExactly<AssertFailedException>(() =>
        {
            using var result = AssertScriptsEquivalent(abort, divide, [], [], "different faults");
        });
    }

    [TestMethod]
    public void DifferentialChecksDistinguishPointerTargets()
    {
        byte[] first = [(byte)OpCode.PUSHA, 6, 0, 0, 0, (byte)OpCode.RET,
            (byte)OpCode.PUSH1, (byte)OpCode.RET, (byte)OpCode.PUSH2, (byte)OpCode.RET];
        byte[] second = [.. first];
        second[1] = 8;
        Assert.ThrowsExactly<AssertFailedException>(() =>
        {
            using var result = AssertScriptsEquivalent(first, second, [], [], "different targets");
        });
    }

    [TestMethod]
    public void DifferentialChecksPreserveSharingAndCycles()
    {
        var buffer = new VMBuffer(1);
        VMArray shared = new([buffer, buffer]);
        VMArray separate = new([new VMBuffer(1), new VMBuffer(1)]);
        Assert.IsFalse(DeepStackItemsEqual(shared, separate));
        Assert.IsFalse(DeepStackItemsEqual(separate, shared));
        shared.Add(shared);
        var clone = (VMArray)CloneTestItem(shared);
        Assert.AreNotSame(shared, clone);
        Assert.AreSame(clone[0], clone[1]);
        Assert.AreSame(clone, clone[2]);
        Assert.IsTrue(DeepStackItemsEqual(shared, clone));

        Map first = new() { [(Integer)1] = 42, [(Integer)2] = 42 };
        Map reversed = new() { [(Integer)2] = 42, [(Integer)1] = 42 };
        Assert.IsFalse(DeepStackItemsEqual(first, reversed));
    }

    [TestMethod]
    public void Test_FuzzBytecodeModules()
    {
        int randomSeed = ReadSetting("NEO_IR_FUZZ_SEED", 0x2546_2026);
        int totalModules = ReadSetting("NEO_IR_FUZZ_CASES", 1500);
        Random rng = new(randomSeed);
        Map sampleMap = new();
        sampleMap[(ByteString)"init"] = 1;

        StackItem[] argPool =
        [
            StackItem.Null,
            StackItem.True,
            StackItem.False,
            (Integer)0,
            (Integer)1,
            (Integer)(-1),
            (Integer)5,
            (Integer)(-128),
            (Integer)128,
            (Integer)IrIntRange.NeoVmMin,
            (Integer)IrIntRange.NeoVmMax,
            (ByteString)new byte[] { 0x11, 0x22, 0x33 },
            (ByteString)new byte[33],
            (ByteString)new byte[(int)ExecutionEngineLimits.Default.MaxComparableSize + 1],
            new VMBuffer(new byte[] { 0x44, 0x55, 0x66 }),
            new Struct([42, 99]),
            new VMArray([7, 8, 9]),
            sampleMap,
        ];

        const int vectorsPerModule = 8;
        int totalChanges = 0;

        for (int seed = 0; seed < totalModules; seed++)
        {
            IrModule rawModule = BuildFuzzModule(rng, seed);
            var preDiags = rawModule.VerifyStack();
            if (preDiags.Count != 0)
                Assert.Fail($"Seed {randomSeed}, module {seed} invalid input IR:\n{string.Join(Environment.NewLine, preDiags)}\n{rawModule.Dump()}");

            (IrModule optModule, IrOptimizationReport report) = rawModule.Optimize();
            if (report.RolledBackOnVerificationFailure)
                Assert.Fail($"Seed {randomSeed}, module {seed} unexpectedly rolled back!\n{rawModule.Dump()}");

            var postDiags = optModule.VerifyStack();
            if (postDiags.Count != 0)
                Assert.Fail($"Seed {randomSeed}, module {seed} failed post-opt verify:\n{string.Join(Environment.NewLine, postDiags)}\n{optModule.Dump()}");

            if (report.HasChanges)
                totalChanges++;

            byte[] rawScript = AssembleIrModuleWithBootstrap(rawModule, "run", out int rawStart);
            byte[] optScript = AssembleIrModuleWithBootstrap(optModule, "run", out int optStart);

            for (int vec = 0; vec < vectorsPerModule; vec++)
            {
                StackItem a0 = argPool[(seed % argPool.Length * 7 + vec * 3) % argPool.Length];
                StackItem a1 = argPool[(seed % argPool.Length * 11 + vec * 5 + 1) % argPool.Length];
                // Supplement the original vectors with the full Cartesian product
                // over successive modules, then pass a single mutable object twice.
                if (vec == 6)
                {
                    a0 = argPool[seed % argPool.Length];
                    a1 = argPool[seed / argPool.Length % argPool.Length];
                }
                else if (vec == 7)
                {
                    a0 = a1 = argPool[argPool.Length - 1 - seed % 4];
                }
                VMArray args = new([a0, a1]);
                using var result = AssertScriptsEquivalent(
                    rawScript,
                    optScript,
                    ((VMArray)CloneTestItem(args)).ToArray(),
                    ((VMArray)CloneTestItem(args)).ToArray(),
                    $"Seed={randomSeed}, Module={seed}, Vec={vec}",
                    rawStart,
                    optStart);
            }
        }

        Console.WriteLine($"Seed={randomSeed}, modules={totalModules}, changed={totalChanges}, pairs={(long)vectorsPerModule * totalModules}");
        if (totalModules >= 1500)
            Assert.IsGreaterThan(totalModules / 2, totalChanges, "Expected structured fuzzer to trigger NeoIR optimizations across majority of modules.");

        static int ReadSetting(string name, int fallback)
        {
            if (Environment.GetEnvironmentVariable(name) is not string setting)
                return fallback;
            if (int.TryParse(setting, out int value) && value > 0)
                return value;
            throw new ArgumentException($"{name} must be a positive integer.");
        }
    }

    [TestMethod]
    public void Test_DifferentialPassEdgeCases()
    {
        StackItem[] items = BuildAdversarialStackItems();

        // 1. Price-guided pure-producer CONVERT foldings, leading literal equality, POW 0/1/2, non-negative DIV/MOD by power-of-2,
        //    ROLL 0 / REVERSEN 0/1 / XDROP 0 / NEWARRAY_T 0 / PUSHDATA4->PUSHDATA2, and local-forwarded fresh Buffer elision.
        byte[] payload300 = new byte[300];
        System.Array.Fill(payload300, (byte)0x5C);
        byte[] pd4Operand = new byte[4 + payload300.Length];
        BinaryPrimitives.WriteInt32LittleEndian(pd4Operand.AsSpan(0, 4), payload300.Length);
        payload300.CopyTo(pd4Operand.AsSpan(4));

        int idx = 0;
        IrBasicBlock p0 = new(0, 0, 12,
        [
            new(idx++, 0, OpCode.INITSLOT, new byte[] { 2, 2 }),
            new(idx++, 4, OpCode.LDARG0),
            new(idx++, 8, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 12, OpCode.JMPIFNOT_L, branchTargetOffset: 400),
        ], isEntryBlock: true);

        IrBasicBlock p1 = new(1, 50, 58,
        [
            new(idx++, 50, OpCode.LDARG0),
            new(idx++, 54, OpCode.PUSH0),
            new(idx++, 58, OpCode.JMPLT_L, branchTargetOffset: 400),
        ]);

        IrBasicBlock p2 = new(2, 100, 316,
        [
            new(idx++, 100, OpCode.LDARG0),
            new(idx++, 104, OpCode.PUSH8),
            new(idx++, 108, OpCode.DIV),
            new(idx++, 112, OpCode.LDARG0),
            new(idx++, 116, OpCode.PUSH8),
            new(idx++, 120, OpCode.MOD),
            new(idx++, 124, OpCode.ADD),
            new(idx++, 128, OpCode.LDARG0),
            new(idx++, 132, OpCode.PUSH0),
            new(idx++, 136, OpCode.POW),
            new(idx++, 140, OpCode.ADD),
            new(idx++, 144, OpCode.PUSH3),
            new(idx++, 148, OpCode.PUSH1),
            new(idx++, 152, OpCode.POW),
            new(idx++, 156, OpCode.PUSH2),
            new(idx++, 160, OpCode.POW),
            new(idx++, 164, OpCode.ADD),
            new(idx++, 168, OpCode.PUSHT),
            new(idx++, 172, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(idx++, 176, OpCode.PUSH0),
            new(idx++, 180, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(idx++, 184, OpCode.CAT),
            new(idx++, 188, OpCode.PUSHINT16, new byte[] { 0x03, 0x02 }),
            new(idx++, 192, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(idx++, 196, OpCode.CAT),
            new(idx++, 200, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            new(idx++, 204, OpCode.STLOC0),
            new(idx++, 208, OpCode.LDLOC0),
            new(idx++, 212, OpCode.PUSH1),
            new(idx++, 216, OpCode.LEFT),
            new(idx++, 220, OpCode.SIZE),
            new(idx++, 224, OpCode.ADD),
            new(idx++, 228, OpCode.PUSHT),
            new(idx++, 232, OpCode.LDLOC0),
            new(idx++, 236, OpCode.ASSERTMSG),
            new(idx++, 240, OpCode.PUSHNULL),
            new(idx++, 244, OpCode.LDARG1),
            new(idx++, 248, OpCode.NOTEQUAL),
            new(idx++, 252, OpCode.PUSHT),
            new(idx++, 256, OpCode.NEWARRAY0),
            new(idx++, 260, OpCode.CONVERT, new byte[] { (byte)StackItemType.Boolean }),
            new(idx++, 264, OpCode.EQUAL),
            new(idx++, 268, OpCode.BOOLAND),
            new(idx++, 272, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 276, OpCode.ADD),
            new(idx++, 280, OpCode.PUSH0),
            new(idx++, 282, OpCode.ROLL),
            new(idx++, 284, OpCode.PUSH1),
            new(idx++, 286, OpCode.REVERSEN),
            new(idx++, 288, OpCode.PUSH0),
            new(idx++, 290, OpCode.REVERSEN),
            new(idx++, 292, OpCode.PUSH0),
            new(idx++, 294, OpCode.NEWARRAY_T, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 296, OpCode.PUSH0),
            new(idx++, 298, OpCode.XDROP),
            new(idx++, 300, OpCode.PUSHDATA4, pd4Operand),
            new(idx++, 308, OpCode.SIZE),
            new(idx++, 312, OpCode.ADD),
            new(idx++, 316, OpCode.RET),
        ]);

        IrBasicBlock p3 = new(3, 400, 408,
        [
            new(idx++, 400, OpCode.LDARG1),
            new(idx++, 404, OpCode.ISTYPE, new byte[] { (byte)StackItemType.ByteString }),
            new(idx++, 408, OpCode.JMPIFNOT_L, branchTargetOffset: 500),
        ]);

        IrBasicBlock p4 = new(4, 450, 466,
        [
            new(idx++, 450, OpCode.LDARG1),
            new(idx++, 454, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 458, OpCode.NZ),
            new(idx++, 462, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(idx++, 466, OpCode.RET),
        ]);

        IrBasicBlock p5 = new(5, 500, 508,
        [
            new(idx++, 500, OpCode.PUSHM1),
            new(idx, 508, OpCode.RET),
        ]);

        IrBasicBlock[] pBlocks = [p0, p1, p2, p3, p4, p5];
        IrBuilder.WireBlockEdges(pBlocks);
        IrFunction priceFn = new("PriceEdges", IrFunctionKind.Ordinary, 0, true, 2, 2, 2, true, ContractParameterType.Integer, pBlocks, isExported: true, abiName: "run");

        (IrFunction optPriceFn, IrOptimizationReport priceRep) = IrOptimizer.OptimizeFunction(priceFn);
        Assert.IsFalse(priceRep.RolledBackOnVerificationFailure);
        Assert.IsTrue(priceRep.HasChanges);
        Assert.AreEqual(0, IrStackVerifier.Verify(optPriceFn).Count);

        byte[] rawPriceScript = AssembleIrModule(new IrModule("RawPrice", 0, [priceFn]));
        byte[] optPriceScript = AssembleIrModule(new IrModule("OptPrice", 0, [optPriceFn]));

        foreach (StackItem a in items)
        {
            foreach (StackItem b in new[] { items[0], items[3], items[13], items[15], items[16], items[17] })
            {
                using var result = AssertScriptsEquivalent(rawPriceScript, optPriceScript, [CloneTestItem(a), CloneTestItem(b)], [CloneTestItem(a), CloneTestItem(b)], "PriceEdges");
            }
        }

        // 2. 2-block signed-overflow cold outliner (Case B in IrOutliner.RegionAnalysis) across 3 call sites.
        IrModule twoBlockColdMod = BuildTwoBlockOutlinerModule();
        (IrModule optColdMod, IrOptimizationReport coldRep) = twoBlockColdMod.Optimize();
        Assert.IsFalse(coldRep.RolledBackOnVerificationFailure);
        Assert.AreEqual(0, optColdMod.VerifyStack().Count);
        Assert.IsTrue(optColdMod.Functions.Any(static f => f.Kind == IrFunctionKind.OutlinedHelper));

        byte[] rawColdScript = AssembleIrModuleWithBootstrap(twoBlockColdMod, "run", out int rawColdStart);
        byte[] optColdScript = AssembleIrModuleWithBootstrap(optColdMod, "run", out int optColdStart);
        foreach (BigInteger v in new BigInteger[] { 0, 1, -1, int.MaxValue, (BigInteger)int.MaxValue + 5, (BigInteger)int.MinValue - 9, long.MaxValue })
        {
            using var result = AssertScriptsEquivalent(rawColdScript, optColdScript, [(Integer)v, (Integer)(v * 3)], [(Integer)v, (Integer)(v * 3)], $"TwoBlockOutliner({v})", rawColdStart, optColdStart);
        }
    }

    private static IrModule BuildTwoBlockOutlinerModule()
    {
        int idx = 0;
        byte[] u32Mask = [0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00];
        byte[] i32Max = [0xFF, 0xFF, 0xFF, 0x7F];
        byte[] two32 = [0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00];

        List<IrBasicBlock> blocks = [];
        for (int site = 0; site < 3; site++)
        {
            int baseOff = site * 300;
            int mergeOff = (site + 1) * 300;
            List<IrInstruction> gIns = [];
            if (site == 0)
            {
                gIns.Add(new(idx++, baseOff, OpCode.INITSLOT, new byte[] { 0, 2 }));
                gIns.Add(new(idx++, baseOff + 4, OpCode.LDARG0));
            }
            else
            {
                gIns.Add(new(idx++, baseOff, OpCode.LDARG1));
                gIns.Add(new(idx++, baseOff + 4, OpCode.ADD));
            }
            gIns.Add(new(idx++, baseOff + 8, OpCode.DUP));
            gIns.Add(new(idx++, baseOff + 12, OpCode.SIZE));
            gIns.Add(new(idx++, baseOff + 16, OpCode.PUSH4));
            gIns.Add(new(idx++, baseOff + 20, OpCode.JMPLE_L, branchTargetOffset: mergeOff));
            blocks.Add(new IrBasicBlock(blocks.Count, gIns[0].Offset, gIns[^1].Offset, gIns, isEntryBlock: site == 0));

            IrBasicBlock slow1 = new(blocks.Count, baseOff + 100, baseOff + 128,
            [
                new(idx++, baseOff + 100, OpCode.PUSHINT64, u32Mask),
                new(idx++, baseOff + 112, OpCode.AND),
                new(idx++, baseOff + 116, OpCode.DUP),
                new(idx++, baseOff + 120, OpCode.PUSHINT32, i32Max),
                new(idx++, baseOff + 128, OpCode.JMPLE_L, branchTargetOffset: mergeOff),
            ]);
            blocks.Add(slow1);

            IrBasicBlock slow2 = new(blocks.Count, baseOff + 200, baseOff + 212,
            [
                new(idx++, baseOff + 200, OpCode.PUSHINT64, two32),
                new(idx++, baseOff + 212, OpCode.SUB),
            ]);
            blocks.Add(slow2);
        }

        blocks.Add(new IrBasicBlock(blocks.Count, 900, 900, [new(idx, 900, OpCode.RET)]));
        IrBuilder.WireBlockEdges(blocks);
        IrFunction fn = new("run", IrFunctionKind.Ordinary, 0, true, 0, 2, 2, true, ContractParameterType.Integer, blocks, isExported: true, abiName: "run");
        return new IrModule("TwoBlockColdMod", 0, [fn]);
    }

    internal static byte[] AssembleIrModule(IrModule module)
        => AssembleIrModuleWithBootstrap(module, targetAbiOrName: null, out _);

    internal static byte[] AssembleIrModuleWithBootstrap(IrModule module, string? targetAbiOrName, out int startOffset)
    {
        Dictionary<IrFunction, int> fnOffsets = new(ReferenceEqualityComparer.Instance);
        Dictionary<(IrFunction Fn, int BlockId), int> blockOffsets = [];
        int cursor = 0;

        foreach (IrFunction fn in module.Functions)
        {
            fnOffsets[fn] = cursor;
            for (int b = 0; b < fn.BasicBlocks.Count; b++)
            {
                IrBasicBlock block = fn.BasicBlocks[b];
                blockOffsets[(fn, block.Id)] = cursor;
                foreach (IrControlFlowEdge edge in block.OutgoingEdges)
                {
                    if (edge.Kind is IrEdgeKind.FallThrough or IrEdgeKind.ConditionalFalse)
                    {
                        Assert.IsTrue(b + 1 < fn.BasicBlocks.Count && fn.BasicBlocks[b + 1].Id == edge.TargetBlockId,
                            $"Non-adjacent fallthrough edge in {fn.Name} bb{block.Id} -> bb{edge.TargetBlockId}");
                    }
                }
                foreach (IrInstruction ins in block.Instructions)
                {
                    OpCode op = NormalizeLongForm(ins.OpCode);
                    cursor += GetAssembledSize(op, ins.Operand.Length);
                }
            }
        }

        IrFunction? initFn = module.Functions.FirstOrDefault(static f => f.Kind == IrFunctionKind.StaticInitializer);
        IrFunction targetFn = targetAbiOrName is null
            ? module.Functions[0]
            : module.Functions.First(f => f.AbiName == targetAbiOrName || f.Name == targetAbiOrName);

        bool emitBootstrap = targetAbiOrName is not null && (initFn is not null || fnOffsets[targetFn] != 0);
        int bootstrapOffset = cursor;
        if (emitBootstrap)
            cursor += (initFn is not null ? 5 : 0) + 5;

        byte[] script = new byte[cursor];
        int pos = 0;
        byte[] tmp4 = new byte[4];

        foreach (IrFunction fn in module.Functions)
        {
            foreach (IrBasicBlock block in fn.BasicBlocks)
            {
                for (int i = 0; i < block.Instructions.Count; i++)
                {
                    IrInstruction ins = block.Instructions[i];
                    int insPos = pos;
                    OpCode op = NormalizeLongForm(ins.OpCode);
                    script[pos++] = (byte)op;

                    if (op == OpCode.TRY_L)
                    {
                        int catchDisp = 0;
                        int finallyDisp = 0;
                        foreach (IrControlFlowEdge edge in block.OutgoingEdges)
                        {
                            if (edge.Kind == IrEdgeKind.TryCatch)
                                catchDisp = blockOffsets[(fn, edge.TargetBlockId)] - insPos;
                            else if (edge.Kind == IrEdgeKind.TryFinally)
                                finallyDisp = blockOffsets[(fn, edge.TargetBlockId)] - insPos;
                        }
                        BinaryPrimitives.WriteInt32LittleEndian(script.AsSpan(pos, 4), catchDisp);
                        pos += 4;
                        BinaryPrimitives.WriteInt32LittleEndian(script.AsSpan(pos, 4), finallyDisp);
                        pos += 4;
                        continue;
                    }

                    if (NeedsRelocation(op))
                    {
                        int targetByteOffset;
                        if (ins.TargetFunction is { } callee && fnOffsets.TryGetValue(callee, out int calleeOff))
                        {
                            targetByteOffset = calleeOff;
                        }
                        else
                        {
                            IrControlFlowEdge jumpEdge = block.OutgoingEdges.First(static e =>
                                e.Kind is IrEdgeKind.ConditionalTrue or IrEdgeKind.UnconditionalBranch or IrEdgeKind.EndTryResume);
                            targetByteOffset = blockOffsets[(fn, jumpEdge.TargetBlockId)];
                        }
                        BinaryPrimitives.WriteInt32LittleEndian(tmp4, targetByteOffset - insPos);
                        tmp4.CopyTo(script.AsSpan(pos, 4));
                        pos += 4;
                        continue;
                    }

                    if (!ins.Operand.IsEmpty)
                    {
                        ins.Operand.Span.CopyTo(script.AsSpan(pos, ins.Operand.Length));
                        pos += ins.Operand.Length;
                    }
                }
            }
        }

        if (emitBootstrap)
        {
            startOffset = bootstrapOffset;
            if (initFn is not null)
            {
                int callPos = pos;
                script[pos++] = (byte)OpCode.CALL_L;
                BinaryPrimitives.WriteInt32LittleEndian(script.AsSpan(pos, 4), fnOffsets[initFn] - callPos);
                pos += 4;
            }
            int jmpPos = pos;
            script[pos++] = (byte)OpCode.JMP_L;
            BinaryPrimitives.WriteInt32LittleEndian(script.AsSpan(pos, 4), fnOffsets[targetFn] - jmpPos);
            pos += 4;
        }
        else
        {
            startOffset = fnOffsets[targetFn];
        }

        Assert.AreEqual(script.Length, pos);
        return script;
    }

    private static OpCode NormalizeLongForm(OpCode op)
        => OpCodeTypes.shortInstructions.Contains(op) ? OpCodeTypes.ToLongVersion(op) : op;

    private static bool NeedsRelocation(OpCode longOp) =>
        longOp is OpCode.PUSHA or OpCode.CALL_L or OpCode.JMP_L or OpCode.ENDTRY_L ||
        OpCodeTypes.conditionalJump_L.Contains(longOp);

    private static int GetAssembledSize(OpCode longOp, int operandLen)
    {
        if (longOp == OpCode.TRY_L)
            return 9;
        if (NeedsRelocation(longOp))
            return 5;
        return 1 + operandLen;
    }

    private sealed class BoundedVmEngine : ExecutionEngine
    {
        public int Steps { get; private set; }
        public Exception? LastFault { get; private set; }

        protected override void PreExecuteInstruction(Neo.VM.Instruction instruction)
        {
            if (++Steps > 20_000)
                throw new InvalidOperationException("Step limit exceeded");
            base.PreExecuteInstruction(instruction);
        }

        protected override void OnFault(Exception ex)
        {
            LastFault = ex;
            base.OnFault(ex);
        }
    }

    internal static ExecutionEngine AssertScriptsEquivalent(
        byte[] rawScript,
        byte[] optScript,
        IReadOnlyList<StackItem> rawArgs,
        IReadOnlyList<StackItem> optArgs,
        string label,
        int rawEntry = 0,
        int optEntry = 0)
    {
        using BoundedVmEngine rawEngine = RunBounded(rawScript, rawArgs, rawEntry);
        BoundedVmEngine optEngine = RunBounded(optScript, optArgs, optEntry);

        try
        {
            Assert.IsLessThanOrEqualTo(20_000, rawEngine.Steps, $"{label}: raw exceeded step limit");
            Assert.IsLessThanOrEqualTo(20_000, optEngine.Steps, $"{label}: opt exceeded step limit");
            Assert.AreEqual(rawEngine.State, optEngine.State,
                $"{label}: VMState mismatch (raw={rawEngine.State} [{rawEngine.LastFault?.Message}], opt={optEngine.State} [{optEngine.LastFault?.Message}])");

            Assert.AreEqual(rawEngine.LastFault?.GetType(), optEngine.LastFault?.GetType(),
                $"{label}: fault category mismatch ({rawEngine.LastFault?.Message} vs {optEngine.LastFault?.Message})");

            // Compare the entire graph together. A result can alias a mutable argument
            // or another result, even when the two objects have identical contents.
            StackGraphComparison comparison = new();
            Assert.AreEqual(rawArgs.Count, optArgs.Count);
            for (int i = 0; i < rawArgs.Count; i++)
                Assert.IsTrue(comparison.Matches(rawArgs[i], optArgs[i]), $"{label}: argument {i} changed differently");
            if (rawEngine.State == VMState.HALT)
            {
                Assert.AreEqual(rawEngine.ResultStack.Count, optEngine.ResultStack.Count, $"{label}: ResultStack count mismatch");
                for (int i = 0; i < rawEngine.ResultStack.Count; i++)
                {
                    StackItem rItem = rawEngine.ResultStack.Peek(i);
                    StackItem oItem = optEngine.ResultStack.Peek(i);
                    Assert.IsTrue(
                        comparison.Matches(rItem, oItem),
                        $"{label}: ResultStack[{i}] mismatch: raw={DescribeItem(rItem)}, opt={DescribeItem(oItem)}");
                }
            }

            return optEngine;
        }
        catch
        {
            optEngine.Dispose();
            throw;
        }
    }

    private static BoundedVmEngine RunBounded(byte[] script, IReadOnlyList<StackItem> args, int entryOffset)
    {
        BoundedVmEngine engine = new();
        engine.LoadScript(script, initialPosition: entryOffset);
        for (int i = args.Count - 1; i >= 0; i--)
            engine.CurrentContext!.EvaluationStack.Push(args[i]);

        engine.Execute();
        return engine;
    }

    internal static bool DeepStackItemsEqual(StackItem a, StackItem b)
        => new StackGraphComparison().Matches(a, b);

    private sealed class StackGraphComparison
    {
        private readonly Dictionary<StackItem, StackItem> _forward = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<StackItem> _matched = new(ReferenceEqualityComparer.Instance);

        public bool Matches(StackItem a, StackItem b)
        {
            if (a.Type != b.Type)
                return false;
            if (a is CompoundType or VMBuffer)
            {
                if (_forward.TryGetValue(a, out var mapped))
                    return ReferenceEquals(mapped, b);
                if (!_matched.Add(b))
                    return false;
                _forward.Add(a, b);
            }

            return a.Type switch
            {
                StackItemType.Any => a.IsNull && b.IsNull,
                StackItemType.Boolean => a.GetBoolean() == b.GetBoolean(),
                StackItemType.Integer => a.GetInteger() == b.GetInteger(),
                StackItemType.ByteString or StackItemType.Buffer => a.GetSpan().SequenceEqual(b.GetSpan()),
                StackItemType.Array or StackItemType.Struct => CompareArrays((VMArray)a, (VMArray)b),
                StackItemType.Map => CompareMaps((Map)a, (Map)b),
                StackItemType.Pointer => ComparePointers((Neo.VM.Types.Pointer)a, (Neo.VM.Types.Pointer)b),
                _ => a.Equals(b),
            };
        }

        private static bool ComparePointers(Neo.VM.Types.Pointer a, Neo.VM.Types.Pointer b)
            => a.Position == b.Position && (ReferenceEquals(a.Script, b.Script) ||
                a.Script.AsMemory().Span.SequenceEqual(b.Script.AsMemory().Span));

        private bool CompareArrays(VMArray a, VMArray b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
                if (!Matches(a[i], b[i]))
                    return false;
            return true;
        }

        private bool CompareMaps(Map a, Map b)
        {
            if (a.Count != b.Count)
                return false;
            // KEYS and VALUES expose the map's iteration order.
            using var other = b.AsEnumerable().GetEnumerator();
            foreach (var pair in a)
            {
                if (!other.MoveNext() || !Matches(pair.Key, other.Current.Key) ||
                    !Matches(pair.Value, other.Current.Value))
                    return false;
            }
            return true;
        }
    }

    internal static string DescribeItem(StackItem item)
    {
        if (item.IsNull) return "Null";
        return item.Type switch
        {
            StackItemType.Boolean => $"Boolean({item.GetBoolean()})",
            StackItemType.Integer => $"Integer({item.GetInteger()})",
            StackItemType.ByteString => $"ByteString[{item.GetSpan().Length}]({Convert.ToHexString(item.GetSpan()[..Math.Min(8, item.GetSpan().Length)])})",
            StackItemType.Buffer => $"Buffer[{item.GetSpan().Length}]({Convert.ToHexString(item.GetSpan()[..Math.Min(8, item.GetSpan().Length)])})",
            StackItemType.Struct => $"Struct(count={((Struct)item).Count})",
            StackItemType.Array => $"Array(count={((VMArray)item).Count})",
            _ => item.Type.ToString(),
        };
    }
}
