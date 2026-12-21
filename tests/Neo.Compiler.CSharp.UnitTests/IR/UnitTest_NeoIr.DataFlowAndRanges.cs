// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.DataFlowAndRanges.cs file belongs to the neo project and is free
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

public partial class UnitTest_NeoIr
{
    [TestMethod]
    public void DataFlowReconstructsStackSsaTypesDefUseAndBlockPhis()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;

            public class DataFlowContract : SmartContract
            {
                public static int SelectValue(bool flag, int x, UInt160 account)
                {
                    bool authorized = Runtime.CheckWitness(account);
                    int picked = (flag && authorized) ? (x + 1) : (x * 2);
                    return picked + 5;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        IrFunction fn = module.Functions.Single(static f => f.AbiName == "selectValue");
        IrFunctionDataFlow flow = fn.AnalyzeDataFlow();

        // CheckWitness syscall produces a Boolean SSA value consumed by subsequent instructions.
        IrInstruction witnessCall = fn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.InteropMethodName == "System.Runtime.CheckWitness");
        var witnessProduced = flow.GetProducedValues(witnessCall);
        Assert.AreEqual(1, witnessProduced.Count);
        Assert.AreEqual(IrValueKind.Boolean, witnessProduced[0].Kind);
        Assert.IsGreaterThanOrEqualTo(1, flow.GetUses(witnessProduced[0].Id).Count);

        // Ternary expression joins two Integer branches onto a block-entry stack phi.
        bool hasIntegerJoinPhi = fn.BasicBlocks.Any(b =>
            flow.GetBlockPhis(b.Id).Any(static phi => phi.Value.Kind == IrValueKind.Integer));
        Assert.IsTrue(hasIntegerJoinPhi, fn.BasicBlocks.Aggregate("", (acc, b) => acc + IrPrinter.Print(fn, includeDataFlow: true)));
    }

    [TestMethod]
    public void CallGraphTracksReachabilityAddressTakenTargetsAndRecursion()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public class CallGraphContract : SmartContract
            {
                private static int Factorial(int n) => n <= 1 ? 1 : n * Factorial(n - 1);
                private static int DeadPrivateHelper(int x) => x * 99;

                private static int ScaleInGeneric<T>(int x)
                {
                    Func<int, int> genericLambda = static v => (int)v * 3 + default(int);
                    return genericLambda(x);
                }

                public static int Compute(int n)
                {
                    Func<int, int> staticDoubler = static v => v * 2;
                    return Factorial(n) + staticDoubler(n) + ScaleInGeneric<int>(n);
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        IrCallGraph graph = module.BuildCallGraph();

        IrFunction computeFn = module.Functions.Single(static f => f.AbiName == "compute");
        IrFunction factorialFn = module.Functions.Single(static f => f.Name.Contains(".Factorial(", StringComparison.Ordinal));
        IrFunction deadFn = module.Functions.Single(static f => f.Name.Contains(".DeadPrivateHelper(", StringComparison.Ordinal));
        IrFunction[] contextualLambdas = module.Functions.Where(static f => f.Kind == IrFunctionKind.ContextualLambda).ToArray();
        IrFunction[] reachableAddressTakenFns = module.Functions.Where(f => graph.IsAddressTaken(f) && graph.IsReachable(f)).ToArray();

        Assert.IsTrue(graph.IsReachable(computeFn));
        Assert.IsTrue(graph.IsReachable(factorialFn));
        Assert.IsTrue(graph.IsRecursive(factorialFn));
        Assert.IsFalse(graph.IsRecursive(computeFn));

        Assert.AreEqual(2, reachableAddressTakenFns.Length);
        Assert.IsTrue(contextualLambdas.Any(f => graph.IsAddressTaken(f) && graph.IsReachable(f)));
        Assert.IsTrue(reachableAddressTakenFns.Any(static f => f.Kind == IrFunctionKind.Ordinary));

        Assert.IsFalse(graph.IsReachable(deadFn));
        CollectionAssert.Contains(graph.UnreachableFunctions.ToArray(), deadFn);
    }


    [TestMethod]
    public void DataFlowAssignsUniquePhiIdsConvergesOnSequentialDiamondsAndGuardsOverflow()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public class DiamondContract : SmartContract
            {
                public static int Chain(bool a, bool b, int x)
                {
                    int r = a ? (x + 1) : (x + 2);
                    if (a) r += 1; else r += 2;
                    if (b) r += 3; else r += 4;
                    if (a) r += 5; else r += 6;
                    if (b) r += 7; else r += 8;
                    if (a) r += 9; else r += 10;
                    if (b) r += 11; else r += 12;
                    if (a) r += 13; else r += 14;
                    if (b) r += 15; else r += 16;
                    if (a) r += 17; else r += 18;
                    if (b) r += 19; else r += 20;
                    return r;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrFunction fn = context.CreateIrModule().Functions.Single(static f => f.AbiName == "chain");
        IrFunctionDataFlow flow = fn.AnalyzeDataFlow();

        HashSet<int> phiIds = [];
        foreach (IrBasicBlock block in fn.BasicBlocks)
        {
            var phis = flow.GetBlockPhis(block.Id);
            if (block.PredecessorBlockIds.Count <= 1)
                Assert.AreEqual(0, phis.Count, $"Single-predecessor block bb{block.Id} must not receive spurious phis.");
            foreach (IrBlockStackPhi phi in phis)
                Assert.IsTrue(phiIds.Add(phi.Value.Id), $"Duplicate phi value id %v{phi.Value.Id}.");
        }
        Assert.IsGreaterThanOrEqualTo(1, phiIds.Count);

        foreach (IrBasicBlock block in fn.BasicBlocks)
        {
            foreach (IrInstruction ins in block.Instructions)
            {
                foreach (IrStackValue produced in flow.GetProducedValues(ins))
                {
                    if (produced.DefiningInstructionIndex == ins.Index)
                        Assert.IsFalse(phiIds.Contains(produced.Id), $"Instruction value %v{produced.Id} collided with a phi value id.");
                }
            }
        }

        // 32-byte NeoVM integer overflow must not propagate a 33-byte constant in IrDataFlow.
        BigInteger maxNeoInt = (BigInteger.One << 255) - 1;
        byte[] maxBytes = new byte[32];
        maxNeoInt.TryWriteBytes(maxBytes, out _, isUnsigned: false, isBigEndian: false);
        var overflowBlock = new IrBasicBlock(0, 0, 35,
        [
            new IrInstruction(0, 0, OpCode.PUSHINT256, maxBytes),
            new IrInstruction(1, 33, OpCode.INC),
            new IrInstruction(2, 34, OpCode.RET),
        ], isEntryBlock: true);
        var overflowFn = new IrFunction("Overflow()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [overflowBlock]);
        IrFunctionDataFlow overflowFlow = overflowFn.AnalyzeDataFlow();
        var incProduced = overflowFlow.GetProducedValues(overflowBlock.Instructions[1]);
        Assert.AreEqual(1, incProduced.Count);
        Assert.IsNull(incProduced[0].IntConstant, "Overflowing 32-byte INC must not fold to a 33-byte constant.");
    }

    [TestMethod]
    public void CallGraphDetectsIndirectRecursionThroughVirtualAndDelegateCalls()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public class VirtualBase
            {
                public virtual int Walk(int n) => n <= 0 ? 0 : Walk(n - 1);
            }

            public class IndirectRecContract : SmartContract
            {
                private static Func<int, int> s_rec = RecDelegate;
                private static int RecDelegate(int n) => n <= 0 ? 0 : s_rec(n - 1);

                public static int Entry(int n)
                {
                    VirtualBase b = new VirtualBase();
                    return b.Walk(n) + s_rec(n);
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        IrCallGraph graph = module.BuildCallGraph();
        IrFunction walkFn = module.Functions.Single(static f => f.Name.Contains("VirtualBase.Walk(", StringComparison.Ordinal));
        IrFunction recDelegateFn = module.Functions.Single(static f => f.Name.Contains(".RecDelegate(", StringComparison.Ordinal));

        Assert.IsTrue(graph.IsRecursive(walkFn), "Virtual self-recursion via CALLA should be reported as recursive.");
        Assert.IsTrue(graph.IsRecursive(recDelegateFn), "Delegate self-recursion via CALLA should be reported as recursive.");
        CollectionAssert.Contains(graph.CallersOf(walkFn).ToArray(), walkFn);
        CollectionAssert.Contains(graph.CallersOf(recDelegateFn).ToArray(), recDelegateFn);
    }

    [TestMethod]
    public void FromRoslynTypeDistinguishesMetadataStructsReadOnlySpanAndNativeInts()
    {
        const string Source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Native;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;

            public struct LocalPair
            {
                public int A;
                public int B;
            }

            [ContractPermission(Permission.Any, "declaredOnly")]
            public class MetadataStructAndTokenContract : SmartContract
            {
                private static int s_base = 10;

                private static ContractManifest EmptyManifest() => default;
                private static ReadOnlySpan<byte> LongSpan() => "012345678901234567890123456789012"u8;
                private static nint NativeSigned(int x) => (nint)(x + s_base);
                private static nuint NativeUnsigned(uint x) => (nuint)x;
                private static LocalPair MakePair(int x) => new LocalPair { A = x, B = x + 1 };

                // Dead helper calling ContractManagement.Destroy: token and derived permission must be pruned by --optimize-ir.
                private static void DeadDestroy() => ContractManagement.Destroy();

                public static bool CheckDefaultMetadataStructIsNull()
                {
                    object boxed = EmptyManifest();
                    return boxed is null;
                }

                public static int CheckNativeIntAndLocalStruct(int x)
                {
                    nint s = NativeSigned(x);
                    nuint u = NativeUnsigned((uint)x);
                    LocalPair p = MakePair((int)s);
                    ReadOnlySpan<byte> span = LongSpan();
                    return p.A + p.B + (int)u + span.Length;
                }

                public static BigInteger LiveBalance(UInt160 account) => GAS.BalanceOf(account);
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        options.NoInline = true;
        options.VerifyIr = true;
        options.OptimizeIr = true;

        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        IrModule module = context.CreateIrModule();
        Assert.AreEqual(0, module.VerifyStack().Count);

        // Verify sound ReturnValueKind classification: IrBuilder leaves direct calls as Unknown until
        // IrInterproceduralSummary proves the return kind from bytecode.
        IrFunction checkStructFn = module.Functions.Single(static f => f.AbiName == "checkNativeIntAndLocalStruct");
        Assert.AreEqual(IrValueKind.Unknown, checkStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".NativeSigned(", StringComparison.Ordinal) == true)
            .CallSignature!.Value.ReturnValueKind);
        Assert.AreEqual(IrValueKind.Unknown, checkStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".LongSpan(", StringComparison.Ordinal) == true)
            .CallSignature!.Value.ReturnValueKind);

        IrFunction preCheckManifestFn = module.Functions.Single(static f => f.AbiName == "checkDefaultMetadataStructIsNull");
        IrInstruction preCallEmptyManifest = preCheckManifestFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".EmptyManifest(", StringComparison.Ordinal) == true);
        Assert.AreEqual(IrValueKind.Unknown, preCallEmptyManifest.CallSignature!.Value.ReturnValueKind);
        IrFunctionDataFlow preManifestFlow = preCheckManifestFn.AnalyzeDataFlow();
        Assert.AreEqual(IrValueKind.Unknown, preManifestFlow.GetProducedValues(preCallEmptyManifest)[0].Kind,
            "Framework struct return must remain Unknown before bytecode summary so ISNULL cannot assume Struct from Roslyn metadata.");

        (IrModule summarizedModule, _) = IrInterproceduralSummary.ComputeInterproceduralSummaries(module);
        IrFunction sumCheckStructFn = summarizedModule.Functions.Single(static f => f.AbiName == "checkNativeIntAndLocalStruct");
        IrInstruction callNativeSigned = sumCheckStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".NativeSigned(", StringComparison.Ordinal) == true);
        IrInstruction callNativeUnsigned = sumCheckStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".NativeUnsigned(", StringComparison.Ordinal) == true);
        IrInstruction callLongSpan = sumCheckStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".LongSpan(", StringComparison.Ordinal) == true);
        IrInstruction callMakePair = sumCheckStructFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".MakePair(", StringComparison.Ordinal) == true);

        Assert.AreEqual(IrValueKind.Integer, callNativeSigned.CallSignature!.Value.ReturnValueKind);
        Assert.AreEqual(IrValueKind.Integer, callNativeUnsigned.CallSignature!.Value.ReturnValueKind);
        // LongSpan() pushes a 33-byte UTF-8 ByteString literal, so bytecode summary infers ByteString
        // rather than Struct (preserving >32-byte JMPIF fault semantics).
        Assert.AreEqual(IrValueKind.ByteString, callLongSpan.CallSignature!.Value.ReturnValueKind);
        Assert.AreEqual(IrValueKind.Struct, callMakePair.CallSignature!.Value.ReturnValueKind);

        IrFunction checkManifestFn = summarizedModule.Functions.Single(static f => f.AbiName == "checkDefaultMetadataStructIsNull");
        IrInstruction callEmptyManifest = checkManifestFn.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Single(static i => i.TargetFunction?.Name.Contains(".EmptyManifest(", StringComparison.Ordinal) == true);
        // CreateDefaultStruct emits PACKSTRUCT for default(ContractManifest), so bytecode summary soundly infers Struct.
        Assert.AreEqual(IrValueKind.Struct, callEmptyManifest.CallSignature!.Value.ReturnValueKind);
        IrFunctionDataFlow manifestFlow = checkManifestFn.AnalyzeDataFlow();
        Assert.AreEqual(IrValueKind.Struct, manifestFlow.GetProducedValues(callEmptyManifest)[0].Kind);

        // Standalone OptimizeFunction on a static-field-reading function must preserve optimizations without static-slot false rollback.
        IrFunction nativeSignedFn = module.Functions.Single(static f => f.Name.Contains(".NativeSigned(", StringComparison.Ordinal));
        (IrFunction standaloneOpt, _) = IrOptimizer.OptimizeFunction(nativeSignedFn);
        Assert.AreEqual(0, IrStackVerifier.Verify(standaloneOpt, module.StaticSlotCount).Count);

        // DeadDestroy's ContractManagement.destroy token and derived permission must be removed,
        // while GAS.balanceOf token and declared [ContractPermission] remain intact.
        var (nef, manifest, _) = context.CreateResults();
        Assert.IsFalse(nef.Tokens.Any(static t => t.Method == "destroy"), "Dead helper MethodToken should be pruned under --optimize-ir.");
        Assert.IsTrue(nef.Tokens.Any(static t => t.Method == "balanceOf"), "Live helper MethodToken must remain after compaction.");
        Assert.IsFalse(manifest.Permissions.Any(static p => p.Methods.Contains("destroy")), "Derived permission for pruned token should be removed.");
        Assert.IsTrue(manifest.Permissions.Any(static p => p.Methods.Contains("declaredOnly")), "Declared [ContractPermission] must be preserved.");
        Assert.IsTrue(manifest.Permissions.Any(static p => p.Methods.Contains("balanceOf")), "Live token permission must be preserved.");

        var engine = new TestEngine(true);
        var contract = engine.Deploy<MetadataStructProxy>(nef, manifest);
        Assert.IsNotNull(contract.CheckDefaultMetadataStructIsNull());
        // s = 3 + 10 = 13, u = 3, p = (13, 14), span.Length = 33 -> 13 + 14 + 3 + 33 = 63
        Assert.AreEqual(new BigInteger(63), contract.CheckNativeIntAndLocalStruct(3));
    }

    [TestMethod]
    public void IrTypesOpStackEffectDataFlowVerifierAndOptimizerBroadCoverage()
    {
        // 1. IrValueKindExtensions & IrStackValue helpers
        foreach (ContractParameterType cpt in new[]
        {
            ContractParameterType.Boolean, ContractParameterType.Integer, ContractParameterType.ByteArray,
            ContractParameterType.String, ContractParameterType.Hash160, ContractParameterType.Hash256,
            ContractParameterType.PublicKey, ContractParameterType.Signature, ContractParameterType.Array,
            ContractParameterType.Map, ContractParameterType.InteropInterface, ContractParameterType.Any
        })
        {
            _ = IrValueKindExtensions.FromContractParameterType(cpt);
        }
        foreach (StackItemType sit in new[]
        {
            StackItemType.Boolean, StackItemType.Integer, StackItemType.ByteString, StackItemType.Buffer,
            StackItemType.Array, StackItemType.Struct, StackItemType.Map, StackItemType.Pointer,
            StackItemType.InteropInterface, StackItemType.Any
        })
        {
            _ = IrValueKindExtensions.FromStackItemType(sit);
        }
        Assert.AreEqual(IrValueKind.Unknown, IrValueKindExtensions.FromRoslynType(null));
        Assert.IsTrue(new IrStackValue(1, IrValueKind.Null).TryGetTruthiness(out bool nullTruth) && !nullTruth);
        Assert.IsTrue(new IrStackValue(2, IrValueKind.Integer, IntConstant: 7).TryGetTruthiness(out bool intTruth) && intTruth);
        Assert.IsTrue(new IrStackValue(3, IrValueKind.Boolean, BoolConstant: true).TryGetTruthiness(out bool boolTruth) && boolTruth);
        Assert.IsFalse(new IrStackValue(4, IrValueKind.Unknown).TryGetTruthiness(out _));
        StringAssert.Contains(new IrStackValue(5, IrValueKind.Boolean, BoolConstant: false).ToString(), "(false)");
        StringAssert.Contains(new IrStackValue(6, IrValueKind.Integer, IntConstant: 42).ToString(), "(42)");

        // 2. IrOpStackEffect push integer widths, branch inversions, and slot encodings
        BigInteger[] sampleInts =
        [
            -1, 0, 5, 16, 100, -100, 1000, -1000, 100_000, -100_000,
            1L << 40, -(1L << 40), BigInteger.One << 100, -(BigInteger.One << 100),
            BigInteger.One << 200, -(BigInteger.One << 200)
        ];
        foreach (BigInteger sample in sampleInts)
        {
            Assert.IsTrue(IrOpStackEffect.TryEncodePushInteger(sample, out OpCode pushOp, out ReadOnlyMemory<byte> operand));
            Assert.IsTrue(IrOpStackEffect.TryDecodePushInteger(pushOp, operand.Span, out BigInteger decoded));
            Assert.AreEqual(sample, decoded);
        }
        Assert.IsFalse(IrOpStackEffect.TryEncodePushInteger(BigInteger.One << 260, out _, out _));

        foreach (OpCode branchOp in new[]
        {
            OpCode.JMPIF, OpCode.JMPIF_L, OpCode.JMPIFNOT, OpCode.JMPIFNOT_L,
            OpCode.JMPEQ, OpCode.JMPEQ_L, OpCode.JMPNE, OpCode.JMPNE_L,
            OpCode.JMPGT, OpCode.JMPGT_L, OpCode.JMPGE, OpCode.JMPGE_L,
            OpCode.JMPLT, OpCode.JMPLT_L, OpCode.JMPLE, OpCode.JMPLE_L
        })
        {
            Assert.IsTrue(IrOpStackEffect.TryInvertConditionalBranch(branchOp, out OpCode inv));
            Assert.IsTrue(IrOpStackEffect.TryInvertConditionalBranch(inv, out OpCode back));
            Assert.AreEqual(branchOp, back);
        }
        Assert.IsFalse(IrOpStackEffect.TryInvertConditionalBranch(OpCode.JMP, out _));

        foreach (IrSlotKind kind in new[] { IrSlotKind.Local, IrSlotKind.Argument, IrSlotKind.Static })
        {
            foreach (bool isStore in new[] { false, true })
            {
                foreach (byte slot in new byte[] { 0, 6, 9 })
                {
                    (OpCode slotOp, ReadOnlyMemory<byte> slotOperand) = IrOpStackEffect.EncodeSlotAccess(kind, isStore, slot);
                    Assert.IsTrue(IrOpStackEffect.TryDecodeSlotAccess(slotOp, slotOperand.Span, out var dk, out bool ds, out int di));
                    Assert.AreEqual(kind, dk);
                    Assert.AreEqual(isStore, ds);
                    Assert.AreEqual(slot, di);
                }
            }
        }
        foreach (OpCode staticOp in new[] { OpCode.MEMCPY, OpCode.SETITEM, OpCode.SUBSTR, OpCode.REVERSEITEMS, OpCode.CLEAR })
            Assert.IsTrue(IrOpStackEffect.TryGetStaticEffect(staticOp, out _));

        // 3. IrDataFlow full stack permutation, arithmetic, comparison, buffer, and dynamic clear coverage
        var dfBlock = new IrBasicBlock(0, 0, 80,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 2, 0 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH2),
            new IrInstruction(3, 5, OpCode.PUSH3),
            new IrInstruction(4, 6, OpCode.PUSH4),
            new IrInstruction(5, 7, OpCode.OVER),
            new IrInstruction(6, 8, OpCode.SWAP),
            new IrInstruction(7, 9, OpCode.TUCK),
            new IrInstruction(8, 10, OpCode.NIP),
            new IrInstruction(9, 11, OpCode.ROT),
            new IrInstruction(10, 12, OpCode.REVERSE3),
            new IrInstruction(11, 13, OpCode.REVERSE4),
            new IrInstruction(12, 14, OpCode.PUSH0),
            new IrInstruction(13, 15, OpCode.PICK),
            new IrInstruction(14, 16, OpCode.INC),
            new IrInstruction(15, 17, OpCode.DEC),
            new IrInstruction(16, 18, OpCode.NEGATE),
            new IrInstruction(17, 19, OpCode.ABS),
            new IrInstruction(18, 20, OpCode.SIGN),
            new IrInstruction(19, 21, OpCode.INVERT),
            new IrInstruction(20, 22, OpCode.PUSH5),
            new IrInstruction(21, 23, OpCode.SUB),
            new IrInstruction(22, 24, OpCode.PUSH2),
            new IrInstruction(23, 25, OpCode.MUL),
            new IrInstruction(24, 26, OpCode.PUSH3),
            new IrInstruction(25, 27, OpCode.AND),
            new IrInstruction(26, 28, OpCode.PUSH1),
            new IrInstruction(27, 29, OpCode.OR),
            new IrInstruction(28, 30, OpCode.PUSH1),
            new IrInstruction(29, 31, OpCode.XOR),
            new IrInstruction(30, 32, OpCode.NZ),
            new IrInstruction(31, 33, OpCode.NOT),
            new IrInstruction(32, 34, OpCode.PUSHT),
            new IrInstruction(33, 35, OpCode.BOOLAND),
            new IrInstruction(34, 36, OpCode.PUSHF),
            new IrInstruction(35, 37, OpCode.BOOLOR),
            new IrInstruction(36, 38, OpCode.DROP),
            new IrInstruction(37, 39, OpCode.PUSH1),
            new IrInstruction(38, 40, OpCode.NEWBUFFER),
            new IrInstruction(39, 41, OpCode.PUSH1),
            new IrInstruction(40, 42, OpCode.NEWBUFFER),
            new IrInstruction(41, 43, OpCode.CAT),
            new IrInstruction(42, 44, OpCode.ISNULL),
            new IrInstruction(43, 45, OpCode.DROP),
            new IrInstruction(44, 46, OpCode.NEWSTRUCT0),
            new IrInstruction(45, 47, OpCode.NEWMAP),
            new IrInstruction(46, 48, OpCode.NEWARRAY0),
            new IrInstruction(47, 49, OpCode.PUSHNULL),
            new IrInstruction(48, 50, OpCode.ISNULL),
            new IrInstruction(49, 51, OpCode.CLEAR),
            new IrInstruction(50, 52, OpCode.RET),
        ], isEntryBlock: true);
        var dfFunc = new IrFunction("Coverage.DataFlow()", IrFunctionKind.Ordinary, 0, true, 2, 0, 0, false, ContractParameterType.Void, [dfBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(dfFunc).Count);
        IrFunctionDataFlow df = dfFunc.AnalyzeDataFlow();
        Assert.IsTrue(df.GetProducedValues(dfBlock.Instructions[48])[0].BoolConstant == true);
        Assert.IsTrue(df.GetProducedValues(dfBlock.Instructions[42])[0].BoolConstant == false);

        // 4. IrOptimizer peephole & CFG coverage: SWAP;SWAP, DUP;DROP, OVER;DROP, STLOC;LDLOC, unary/binary folding,
        //    identical-target proven-Boolean JMPIF & proven-Integer JMPLT, trampoline threading, all-NOP block, hot slot >= 7.
        var optB0 = new IrBasicBlock(0, 0, 50,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 8, 0 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH2),
            new IrInstruction(3, 5, OpCode.SWAP),
            new IrInstruction(4, 6, OpCode.SWAP),
            new IrInstruction(5, 7, OpCode.DUP),
            new IrInstruction(6, 8, OpCode.DROP),
            new IrInstruction(7, 9, OpCode.OVER),
            new IrInstruction(8, 10, OpCode.DROP),
            new IrInstruction(9, 11, OpCode.SUB),
            new IrInstruction(10, 12, OpCode.ABS),
            new IrInstruction(11, 13, OpCode.NEGATE),
            new IrInstruction(12, 14, OpCode.SIGN),
            new IrInstruction(13, 15, OpCode.INVERT),
            new IrInstruction(14, 16, OpCode.INC),
            new IrInstruction(15, 17, OpCode.DEC),
            new IrInstruction(16, 18, OpCode.NZ),
            new IrInstruction(17, 19, OpCode.NOT),
            new IrInstruction(18, 20, OpCode.STLOC, new byte[] { 7 }),
            new IrInstruction(19, 22, OpCode.LDLOC, new byte[] { 7 }),
            new IrInstruction(20, 24, OpCode.LDLOC, new byte[] { 7 }),
            new IrInstruction(21, 26, OpCode.DROP),
            new IrInstruction(22, 27, OpCode.JMPIF, branchTargetOffset: 30),
        ], isEntryBlock: true);
        var optB1 = new IrBasicBlock(1, 30, 31,
        [
            new IrInstruction(23, 30, OpCode.NOP),
            new IrInstruction(24, 31, OpCode.NOP),
        ]);
        var optB2 = new IrBasicBlock(2, 32, 34,
        [
            new IrInstruction(25, 32, OpCode.PUSH1),
            new IrInstruction(26, 33, OpCode.PUSH2),
            new IrInstruction(27, 34, OpCode.JMPLT, branchTargetOffset: 40),
        ]);
        var optB3Tramp = new IrBasicBlock(3, 36, 36, [new IrInstruction(28, 36, OpCode.JMP, branchTargetOffset: 40)]);
        var optB4End = new IrBasicBlock(4, 40, 41, [new IrInstruction(29, 40, OpCode.LDLOC, new byte[] { 7 }), new IrInstruction(30, 42, OpCode.RET)]);
        optB0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalTrue));
        optB0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        optB1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));
        optB2.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.ConditionalTrue));
        optB2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalFalse));
        optB3Tramp.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.UnconditionalBranch));

        var optFunc = new IrFunction("Coverage.Optimizer()", IrFunctionKind.Ordinary, 0, true, 8, 0, 0, true, ContractParameterType.Boolean, [optB0, optB1, optB2, optB3Tramp, optB4End]);
        Assert.AreEqual(0, IrStackVerifier.Verify(optFunc).Count);
        (IrFunction optResult, IrOptimizationReport optReport) = IrOptimizer.OptimizeFunction(optFunc);
        Assert.IsTrue(optReport.HasChanges);
        Assert.IsLessThan(8, optResult.LocalSlotCount);
        Assert.AreEqual(0, IrStackVerifier.Verify(optResult).Count);

        // 5. IrStackVerifier permutation/arithmetic underflows & ActiveFinallyIds mismatch
        foreach (OpCode uOp in new[] { OpCode.TUCK, OpCode.NIP, OpCode.ROT, OpCode.REVERSE3, OpCode.REVERSE4, OpCode.INC, OpCode.DEC, OpCode.NEGATE, OpCode.ADD, OpCode.SUB, OpCode.PICK })
        {
            var ub = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, uOp), new IrInstruction(1, 1, OpCode.RET)], isEntryBlock: true);
            var uf = new IrFunction($"Broken.U_{uOp}()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [ub]);
            Assert.IsTrue(IrStackVerifier.Verify(uf).Any(d => d.OpCode == uOp && d.Message.Contains("underflow", StringComparison.Ordinal)));
        }

        // ActiveFinallyIds mismatch at join block
        var fJoin0 = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, OpCode.PUSHT), new IrInstruction(1, 1, OpCode.JMPIF, branchTargetOffset: 5)], isEntryBlock: true);
        var fJoin1 = new IrBasicBlock(1, 3, 3, [new IrInstruction(2, 3, OpCode.TRY, branchTargetOffset: null, secondaryBranchTargetOffset: 9)]);
        var fJoin2 = new IrBasicBlock(2, 5, 5, [new IrInstruction(3, 5, OpCode.RET)]);
        var fJoinFin = new IrBasicBlock(3, 9, 9, [new IrInstruction(4, 9, OpCode.ENDFINALLY)]);
        fJoin0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        fJoin0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        fJoin1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));
        fJoin1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.TryFinally));
        var fJoinFunc = new IrFunction("Broken.FinallyStackJoin()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [fJoin0, fJoin1, fJoin2, fJoinFin]);
        Assert.IsTrue(IrStackVerifier.Verify(fJoinFunc).Any(static d => d.Message.Contains("Inconsistent active exception-handler stack", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void DataFlowDepthNonConstantTypedBranchFusionAndIsTypeFolding()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;

            public class DepthAndFusionSample : SmartContract
            {
                private static int HelperWithTryCatch(bool shouldThrow)
                {
                    int acc = 0;
                    try
                    {
                        acc = 11;
                        if (shouldThrow)
                            throw new Exception("boom");
                    }
                    catch
                    {
                        acc = 29;
                    }
                    return acc;
                }

                // Evaluates 100 + HelperWithTryCatch(...) so the caller stack is non-empty when DEPTH runs.
                [DisplayName("nestedTrySum")]
                public static int NestedTrySum(bool shouldThrow)
                {
                    return 100 + HelperWithTryCatch(shouldThrow);
                }

                // Nullable comparison must NOT fuse LT+JMPIF into JMPLT because Null < 1 is false, not FAULT.
                [DisplayName("nullableLessThan")]
                public static bool NullableLessThan(int? x)
                {
                    return x < 10;
                }

                // Proven integer loop/branch comparison CAN fuse LT+JMPIF into JMPLT safely.
                [DisplayName("sumTo")]
                public static int SumTo(int n)
                {
                    int total = 0;
                    for (int i = 0; i < n; i++)
                    {
                        total += i;
                    }
                    return total;
                }
            }
            """;

        CompilationOptions options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.Basic;
        options.OptimizeIr = true;
        options.VerifyIr = true;

        CompilationContext ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        Assert.AreEqual(0, ctx.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<DepthAndFusionProxy>(nef, manifest);

        Assert.AreEqual((BigInteger)111, contract.NestedTrySum(false));
        Assert.AreEqual((BigInteger)129, contract.NestedTrySum(true));
        Assert.AreEqual(false, contract.NullableLessThan(null));
        Assert.AreEqual(true, contract.NullableLessThan(5));
        Assert.AreEqual(false, contract.NullableLessThan(15));
        Assert.AreEqual((BigInteger)10, contract.SumTo(5));

        // Synthetic IR check: ISTYPE folding, typed LT+JMPIF fusion, PUSHNULL+EQUAL, PUSH0+PACK,
        // DIV/MOD/MIN/MAX folding, DUP+STLOC+DROP, SWAP pure-push reorder, and JMP->RET.
        IrBasicBlock entry = new(0, 0, 100, [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new IrInstruction(1, 3, OpCode.PUSH10),
            new IrInstruction(2, 4, OpCode.PUSH3),
            new IrInstruction(3, 5, OpCode.DIV),             // 3
            new IrInstruction(4, 6, OpCode.PUSH2),
            new IrInstruction(5, 7, OpCode.MOD),             // 1
            new IrInstruction(6, 8, OpCode.PUSH5),
            new IrInstruction(7, 9, OpCode.MAX),             // 5
            new IrInstruction(8, 10, OpCode.PUSH4),
            new IrInstruction(9, 11, OpCode.MIN),            // 4
            new IrInstruction(10, 12, OpCode.DUP),
            new IrInstruction(11, 13, OpCode.STLOC0),
            new IrInstruction(12, 14, OpCode.DROP),          // DUP; STLOC0; DROP -> STLOC0
            new IrInstruction(13, 15, OpCode.LDLOC0),        // materialized as PUSH4 -> STLOC0 dead!
            new IrInstruction(14, 16, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }), // folds to PUSHT
            new IrInstruction(15, 18, OpCode.JMPIF_L, branchTargetOffset: 200),
        ], isEntryBlock: true);
        IrBasicBlock deadBlock = new(1, 150, 152, [
            new IrInstruction(16, 150, OpCode.PUSH0),
            new IrInstruction(17, 151, OpCode.JMP_L, branchTargetOffset: 300),
        ]);
        IrBasicBlock liveBlock = new(2, 200, 205, [
            new IrInstruction(18, 200, OpCode.PUSH0),
            new IrInstruction(19, 201, OpCode.PACK),         // -> NEWARRAY0
            new IrInstruction(20, 202, OpCode.PUSHNULL),
            new IrInstruction(21, 203, OpCode.EQUAL),        // -> ISNULL -> PUSHF
            new IrInstruction(22, 204, OpCode.JMP_L, branchTargetOffset: 300), // -> RET
        ]);
        IrBasicBlock retBlock = new(3, 300, 300, [
            new IrInstruction(23, 300, OpCode.RET),
        ]);
        IrBuilder.WireBlockEdges([entry, deadBlock, liveBlock, retBlock]);

        IrFunction synthFn = new(
            "Synthetic.DataFlowFolds()",
            IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: true,
            localSlotCount: 1,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Boolean,
            basicBlocks: [entry, deadBlock, liveBlock, retBlock]);

        (IrFunction optSynth, IrOptimizationReport synthReport) = IrOptimizer.OptimizeFunction(synthFn);
        Assert.IsTrue(synthReport.HasChanges);
        Assert.AreEqual(0, IrStackVerifier.Verify(optSynth).Count);
        Assert.AreEqual(1, optSynth.BasicBlocks.Count);
        CollectionAssert.AreEqual(
            new[] { OpCode.PUSHF, OpCode.RET },
            optSynth.BasicBlocks[0].Instructions.Select(static i => i.OpCode).ToArray());

        // Verify DEPTH does NOT carry an IntConstant in IrDataFlow.
        IrBasicBlock depthBlock = new(0, 0, 2, [
            new IrInstruction(0, 0, OpCode.DEPTH),
            new IrInstruction(1, 1, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction depthFn = new("DepthCheck()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [depthBlock]);
        IrStackValue depthProduced = depthFn.AnalyzeDataFlow().GetProducedValues(depthBlock.Instructions[0])[0];
        Assert.AreEqual(IrValueKind.Integer, depthProduced.Kind);
        Assert.IsNull(depthProduced.IntConstant);
    }

    [TestMethod]
    public void IntegerRangeAnalysisAndWraparoundEliminationPreserveOverflowSemantics()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class RangeSample : SmartContract
            {
                public static BigInteger SumBoundedLoop()
                {
                    BigInteger total = 0;
                    for (int i = 0; i < 10; i++)
                        total += i;
                    return total;
                }

                public static int SumArrayLengthLoop(int[] items)
                {
                    int acc = 0;
                    for (int i = 0; i < items.Length; i++)
                        acc += items[i] & 0xFF;
                    return acc;
                }

                public static int MaskedArithmetic(int a, int b)
                {
                    int lo = a & 0xFF;
                    int hi = b & 0xFF;
                    int combined = (lo | hi) ^ (lo & 0x0F);
                    int mod = a % 10;
                    int div = lo / 3;
                    int shifted = (lo << 2) + (hi >> 1);
                    int minmax = Math.Min(lo, hi) + Math.Max(lo, hi);
                    int absSign = Math.Abs(mod) + Math.Sign(mod) + ~lo;
                    return combined + mod + div + shifted + minmax + absSign;
                }

                public static int UncheckedExternalIncrement(int x)
                {
                    return unchecked(x + 1);
                }

                public static int GuardedIncrement(int x)
                {
                    if (x < int.MaxValue && x >= 0)
                        return unchecked(x + 1);
                    return -1;
                }

                public static int BranchNarrowingNullAndRanges(object obj, bool flag, int n)
                {
                    int res = 0;
                    if (obj != null)
                    {
                        if (obj == null)
                            res += 1000;
                        else
                            res += 1;
                    }
                    else
                    {
                        if (obj == null)
                            res += 2;
                    }

                    if (flag)
                    {
                        if (flag)
                            res += 10;
                    }
                    else
                    {
                        if (!flag)
                            res += 20;
                    }

                    if (n >= 0 && n <= 5)
                    {
                        if (n <= 10 && 10 > n)
                            res += n + 100;
                    }
                    if (n == 5)
                    {
                        if (n != 5)
                            res += 9999;
                        res += 50;
                    }
                    if (n != 0 && n >= 0 && n <= 1)
                    {
                        res += 7;
                    }
                    return res;
                }

                public static BigInteger DynamicLoopWidening(BigInteger limit)
                {
                    BigInteger sum = 0;
                    for (BigInteger i = 0; i < limit; i++)
                        sum += i;
                    return sum;
                }

                public static BigInteger SqrtAndBoolConvert(int x, bool b)
                {
                    BigInteger v = x & 0xFF;
                    BigInteger r = v.Sqrt();
                    BigInteger bc = b ? 1 : 0;
                    return r + bc;
                }
            }
            """;

        CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
        CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
        Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
        var (baseNef, _, _) = baseCtx.CreateResults();

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));

        IrModule irModule = irCtx.CreateIrModule();
        Assert.AreEqual(0, irModule.VerifyStack().Count);

        // Verify the bounded loop no longer carries any 32-bit wraparound mask (0xFFFFFFFF).
        IrFunction boundedLoop = irModule.Functions.Single(static f => f.AbiName == "sumBoundedLoop");
        bool hasWraparoundMask = boundedLoop.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Any(static ins => IrOpStackEffect.TryDecodePushInteger(ins.OpCode, ins.Operand.Span, out BigInteger c) && c == 0xFFFFFFFF);
        Assert.IsFalse(hasWraparoundMask, "Bounded loop should eliminate its redundant 32-bit wraparound guard.");

        // Verify the unconstrained external increment KEEPS its wraparound guard (either inline 0xFFFFFFFF
        // or via an outlined cold helper) so int.MaxValue wraps soundly to int.MinValue.
        IrFunction extInc = irModule.Functions.Single(static f => f.AbiName == "uncheckedExternalIncrement");
        bool extHasInlineMask = extInc.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Any(static ins => IrOpStackEffect.TryDecodePushInteger(ins.OpCode, ins.Operand.Span, out BigInteger c) && c == 0xFFFFFFFF);
        bool extCallsColdWrap = extInc.BasicBlocks
            .SelectMany(static b => b.Instructions)
            .Any(static ins => IrOpStackEffect.IsDirectCall(ins.OpCode) && ins.TargetFunction is { Kind: IrFunctionKind.OutlinedHelper });
        Assert.IsTrue(extHasInlineMask || extCallsColdWrap, "Unconstrained external int increment must preserve its 32-bit wraparound guard.");

        var (optNef, optManifest, _) = irCtx.CreateResults();
        Assert.IsLessThan(baseNef.Script.Length, optNef.Script.Length);

        var engine = new TestEngine(true);
        var contract = engine.Deploy<RangeSampleProxy>(optNef, optManifest);

        Assert.AreEqual((BigInteger)45, contract.SumBoundedLoop());
        Assert.AreEqual((BigInteger)(1 + 2 + 255), contract.SumArrayLengthLoop([1, 2, -1]));
        Assert.AreEqual((BigInteger)int.MinValue, contract.UncheckedExternalIncrement(int.MaxValue));
        Assert.AreEqual((BigInteger)42, contract.UncheckedExternalIncrement(41));
        Assert.AreEqual((BigInteger)11, contract.GuardedIncrement(10));
        Assert.AreEqual((BigInteger)(-1), contract.GuardedIncrement(int.MaxValue));
        Assert.AreEqual((BigInteger)(-1), contract.GuardedIncrement(-5));
        Assert.AreEqual((BigInteger)(1 + 10 + 105 + 50), contract.BranchNarrowingNullAndRanges("x", true, 5));
        Assert.AreEqual((BigInteger)(2 + 20 + 101 + 7), contract.BranchNarrowingNullAndRanges(null, false, 1));
        Assert.AreEqual((BigInteger)(1 + 20), contract.BranchNarrowingNullAndRanges("x", false, -3));
        Assert.AreEqual((BigInteger)45, contract.DynamicLoopWidening(10));
        Assert.AreEqual((BigInteger)5, contract.SqrtAndBoolConvert(16, true));
        Assert.AreEqual((BigInteger)3, contract.SqrtAndBoolConvert(9, false));

        int expectedMasked = ExpectedMasked(200, 123);
        Assert.AreEqual((BigInteger)expectedMasked, contract.MaskedArithmetic(200, 123));
        int expectedNegMasked = ExpectedMasked(-77, 45);
        Assert.AreEqual((BigInteger)expectedNegMasked, contract.MaskedArithmetic(-77, 45));

        static int ExpectedMasked(int a, int b)
        {
            int lo = a & 0xFF;
            int hi = b & 0xFF;
            int combined = (lo | hi) ^ (lo & 0x0F);
            int mod = a % 10;
            int div = lo / 3;
            int shifted = (lo << 2) + (hi >> 1);
            int minmax = Math.Min(lo, hi) + Math.Max(lo, hi);
            int absSign = Math.Abs(mod) + Math.Sign(mod) + ~lo;
            return combined + mod + div + shifted + minmax + absSign;
        }
    }

    [TestMethod]
    public void ConvertNullSinglePredMultiEdgeIstypePickitemWithinAndRollReverseNSoundness()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class DataFlowAuditContract : SmartContract
            {
                private readonly BigInteger _bias = 7;

                public static bool IsNullAfterStringCast(object? x)
                {
                    string? s = (string?)x;
                    return s == null;
                }

                public static bool MissingStorageReadIsNull()
                {
                    byte[]? data = (byte[]?)Storage.Get(Storage.CurrentContext, "absent-key");
                    return data == null;
                }

                public static BigInteger EmptyIfTakenEqualsFallthrough(BigInteger x)
                {
                    if (x != 5) { }
                    return x;
                }

                public static BigInteger DynamicCastAndByteIndex(object v, byte[] bytes)
                {
                    BigInteger n = (BigInteger)v;
                    int b0 = bytes[0];
                    return n + unchecked(b0 + 1);
                }

                private BigInteger InstanceRollHelper(BigInteger a, BigInteger b) => a * 10 + b + _bias;

                private static BigInteger FiveArgHelper(BigInteger a, BigInteger b, BigInteger c, BigInteger d, BigInteger e)
                    => a + b + c + d + e;

                public BigInteger CallRollAndReverseN(BigInteger x)
                    => InstanceRollHelper(x, 3) + FiveArgHelper(1, 2, 3, 4, x);
            }
            """;

        CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
        irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
        irOpts.UseNeoIr = true;
        CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
        Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
        Assert.AreEqual(0, irCtx.CreateIrModule().VerifyStack().Count);

        var (optNef, optManifest, _) = irCtx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<DataFlowAuditProxy>(optNef, optManifest);

        Assert.IsTrue(contract.IsNullAfterStringCast(null));
        Assert.IsFalse(contract.IsNullAfterStringCast("hello"));
        Assert.IsTrue(contract.MissingStorageReadIsNull());
        Assert.AreEqual((BigInteger)5, contract.EmptyIfTakenEqualsFallthrough(5));
        Assert.AreEqual((BigInteger)9, contract.EmptyIfTakenEqualsFallthrough(9));
        Assert.AreEqual((BigInteger)42 + 256, contract.DynamicCastAndByteIndex(42, [255]));
        Assert.AreEqual((BigInteger)(4 * 10 + 3 + 7 + (1 + 2 + 3 + 4 + 4)), contract.CallRollAndReverseN(4));

        // Synthetic IR check for WITHIN constant folding and HasPhiUse on diamond stack phi.
        IrBasicBlock wBlock = new(0, 0, 4,
        [
            new(0, 0, OpCode.PUSH5),
            new(1, 1, OpCode.PUSH3),
            new(2, 2, OpCode.PUSH8),
            new(3, 3, OpCode.WITHIN),
            new(4, 4, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction wFn = new("WithinConst", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Boolean, [wBlock]);
        IrFunctionDataFlow wFlow = wFn.AnalyzeDataFlow();
        Assert.IsTrue(wFlow.GetProducedValues(wBlock.Instructions[3])[0].BoolConstant);

        IrBasicBlock p0 = new(0, 0, 1, [new(0, 0, OpCode.LDARG0), new(1, 1, OpCode.JMPIF, branchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock p1 = new(1, 10, 11, [new(2, 10, OpCode.PUSH1), new(3, 11, OpCode.JMP, branchTargetOffset: 30)]);
        IrBasicBlock p2 = new(2, 20, 20, [new(4, 20, OpCode.PUSH2)]);
        IrBasicBlock p3 = new(3, 30, 30, [new(5, 30, OpCode.RET)]);
        p0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        p0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        p1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.UnconditionalBranch));
        p2.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.FallThrough));
        IrFunction phiFn = new("PhiUse", IrFunctionKind.Ordinary, 0, false, 0, 1, 1, true, ContractParameterType.Integer, [p0, p1, p2, p3]);
        IrFunctionDataFlow phiFlow = phiFn.AnalyzeDataFlow();
        int v1 = phiFlow.GetProducedValues(p1.Instructions[0])[0].Id;
        int v2 = phiFlow.GetProducedValues(p2.Instructions[0])[0].Id;
        Assert.IsTrue(phiFlow.HasPhiUse(v1));
        Assert.IsTrue(phiFlow.HasPhiUse(v2));
        Assert.AreEqual(2, phiFlow.GetBlockPhis(3)[0].IncomingValueIds.Count);
    }
}
