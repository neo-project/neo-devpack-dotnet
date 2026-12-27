// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.StackVerifier.cs file belongs to the neo project and is free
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
    public void Test_VerifierRejectsJumpBetweenFinallyHandlers()
    {
        IrBasicBlock outer = new(0, 0, 0, [new(0, 0, OpCode.TRY, secondaryBranchTargetOffset: 9)], isEntryBlock: true);
        IrBasicBlock inner = new(1, 3, 3, [new(1, 3, OpCode.TRY, secondaryBranchTargetOffset: 7)]);
        IrBasicBlock body = new(2, 6, 6, [new(2, 6, OpCode.ABORT)]);
        IrBasicBlock innerFinally = new(3, 7, 7, [new(3, 7, OpCode.JMP, branchTargetOffset: 9)]);
        IrBasicBlock outerFinally = new(4, 9, 9, [new(4, 9, OpCode.ENDFINALLY)]);
        outer.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        outer.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.TryFinally));
        inner.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));
        inner.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.TryFinally));
        innerFinally.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.UnconditionalBranch));
        IrFunction fn = new("CrossHandlerJump", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void,
            [outer, inner, body, innerFinally, outerFinally]);

        Assert.IsTrue(IrStackVerifier.Verify(fn).Any(d => d.Message.Contains("cannot jump or fall into finally", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Test_VerifierThrowingFinally()
    {
        // TRY (no catch, finally=bb2); bb1: ENDTRY -> bb3; bb2 (finally): PUSH1; THROW; bb3 (unreachable): RET (missing return value if reachable!)
        var bb0 = new IrBasicBlock(0, 0, 0,
        [
            new IrInstruction(0, 0, OpCode.TRY, branchTargetOffset: null, secondaryBranchTargetOffset: 5),
        ], isEntryBlock: true);
        var bb1 = new IrBasicBlock(1, 3, 3,
        [
            new IrInstruction(1, 3, OpCode.ENDTRY, branchTargetOffset: 7),
        ]);
        var bb2Finally = new IrBasicBlock(2, 5, 6,
        [
            new IrInstruction(2, 5, OpCode.PUSH1),
            new IrInstruction(3, 6, OpCode.THROW),
        ]);
        var bb3Dead = new IrBasicBlock(3, 7, 7,
        [
            new IrInstruction(4, 7, OpCode.RET),
        ]);

        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        bb0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        bb1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));

        var func = new IrFunction(
            name: "ThrowingFinally()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [bb0, bb1, bb2Finally, bb3Dead]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
    }

    [TestMethod]
    public void Test_VerifierStackUnderflow()
    {
        var block = new IrBasicBlock(
            id: 0,
            startOffset: 0,
            endOffset: 2,
            instructions:
            [
                new IrInstruction(0, 0, OpCode.PUSH1),
                new IrInstruction(1, 1, OpCode.ADD),
                new IrInstruction(2, 2, OpCode.RET),
            ],
            isEntryBlock: true);

        var func = new IrFunction(
            name: "Broken.Underflow()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [block]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.AreEqual(1, diagnostics.Count);
        Assert.AreEqual(OpCode.ADD, diagnostics[0].OpCode);
        StringAssert.Contains(diagnostics[0].Message, "underflow");
    }

    [TestMethod]
    [DataRow(OpCode.PUSHT, OpCode.JMPIF, true)]
    [DataRow(OpCode.PUSHF, OpCode.JMPIF_L, false)]
    [DataRow(OpCode.PUSH0, OpCode.JMPIFNOT, true)]
    [DataRow(OpCode.PUSHM1, OpCode.JMPIFNOT_L, false)]
    [DataRow(OpCode.PUSHNULL, OpCode.JMPIFNOT_L, true)]
    public void Test_VerifierLiteralBranch(OpCode predicate, OpCode branch, bool taken)
    {
        IrBasicBlock[] blocks =
        [
            new(0, 0, 1, [new(0, 0, predicate), new(1, 1, branch, branchTargetOffset: 20)], isEntryBlock: true),
            new(1, 10, 10, [new(2, 10, OpCode.DROP)]),
            new(2, 20, 20, [new(3, 20, OpCode.RET)]),
        ];
        IrBuilder.WireBlockEdges(blocks);
        var function = new IrFunction("LiteralBranch", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, blocks);
        var diagnostics = IrStackVerifier.Verify(function);
        if (taken)
            Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
        else
            Assert.AreEqual(OpCode.DROP, diagnostics.Single().OpCode);
    }

    [TestMethod]
    public void Test_VerifierJoinDepthMismatch()
    {
        var bb0 = new IrBasicBlock(0, 0, 1,
        [
            // DEPTH includes the caller's stack, so both branches are feasible.
            new IrInstruction(0, 0, OpCode.DEPTH),
            new IrInstruction(1, 1, OpCode.JMPIF, branchTargetOffset: 5),
        ], isEntryBlock: true);
        var bb1 = new IrBasicBlock(1, 3, 4,
        [
            new IrInstruction(2, 3, OpCode.PUSH1),
            new IrInstruction(3, 4, OpCode.PUSH2),
        ]);
        var bb2 = new IrBasicBlock(2, 5, 6,
        [
            new IrInstruction(4, 5, OpCode.PUSH1),
            new IrInstruction(5, 6, OpCode.RET),
        ]);

        bb0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.ConditionalTrue));
        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.ConditionalFalse));
        bb1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));

        var func = new IrFunction(
            name: "Broken.JoinMismatch()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: true,
            returnType: ContractParameterType.Integer,
            basicBlocks: [bb0, bb1, bb2]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.IsTrue(diagnostics.Any(static d => d.Message.Contains("Inconsistent stack depth at join block bb2", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, diagnostics));
    }

    [TestMethod]
    public void Test_VerifierSlotAndReturnArity()
    {
        var block = new IrBasicBlock(
            id: 0,
            startOffset: 0,
            endOffset: 7,
            instructions:
            [
                new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 1, 1 }),
                new IrInstruction(1, 3, OpCode.LDLOC2),
                new IrInstruction(2, 4, OpCode.LDARG1),
                new IrInstruction(3, 5, OpCode.LDSFLD1),
                new IrInstruction(4, 6, OpCode.RET),
            ],
            isEntryBlock: true);

        var func = new IrFunction(
            name: "Broken.SlotsAndReturn(Int32)",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: true,
            localSlotCount: 1,
            parameterSlotCount: 1,
            entryStackDepth: 1,
            returnsValue: false,
            returnType: ContractParameterType.Void,
            basicBlocks: [block]);

        var diagnostics = IrStackVerifier.Verify(func, staticSlotCount: 1);
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.LDLOC2 && d.Message.Contains("Local slot index 2", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.LDARG1 && d.Message.Contains("Argument slot index 1", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.LDSFLD1 && d.Message.Contains("Static slot index 1", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(static d => d.OpCode == OpCode.RET && d.Message.Contains("Expected evaluation stack depth 0 at RET, but found 3", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Test_VerifierFinallyStackDelta()
    {
        var bb0 = new IrBasicBlock(0, 0, 0,
        [
            new IrInstruction(0, 0, OpCode.TRY, branchTargetOffset: null, secondaryBranchTargetOffset: 5),
        ], isEntryBlock: true);
        var bb1 = new IrBasicBlock(1, 3, 3,
        [
            new IrInstruction(1, 3, OpCode.ENDTRY, branchTargetOffset: 7),
        ]);
        var bb2Finally = new IrBasicBlock(2, 5, 6,
        [
            new IrInstruction(2, 5, OpCode.PUSH1),
            new IrInstruction(3, 6, OpCode.ENDFINALLY),
        ]);
        var bb3End = new IrBasicBlock(3, 7, 7,
        [
            new IrInstruction(4, 7, OpCode.RET),
        ]);

        bb0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        bb0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        bb1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));

        var func = new IrFunction(
            name: "Broken.LeakyFinally()",
            kind: IrFunctionKind.Ordinary,
            entryOffset: 0,
            hasInitSlot: false,
            localSlotCount: 0,
            parameterSlotCount: 0,
            entryStackDepth: 0,
            returnsValue: false,
            returnType: ContractParameterType.Void,
            basicBlocks: [bb0, bb1, bb2Finally, bb3End]);

        var diagnostics = IrStackVerifier.Verify(func);
        Assert.AreEqual(1, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
        Assert.AreEqual(OpCode.ENDFINALLY, diagnostics[0].OpCode);
        StringAssert.Contains(diagnostics[0].Message, "Expected net evaluation stack delta 0 at ENDFINALLY");
    }

    [TestMethod]
    public void Test_VerifyLanguageFeatures()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.VerifyIr = true;
        options.OptimizeIr = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public class AdvancedIrContract : SmartContract
            {
                private static void SwapAndAccumulate(ref int left, ref int right, out int sum)
                {
                    int tmp = left;
                    left = right;
                    right = tmp;
                    sum = left + right;
                }

                public static int Evaluate(int mode, int seed)
                {
                    int a = seed;
                    int b = seed + 3;
                    SwapAndAccumulate(ref a, ref b, out int total);
                    SwapAndAccumulate(ref a, ref a, out int aliasedTotal);

                    int[,] grid = new int[2, 2];
                    grid[0, 1] = total + aliasedTotal;

                    try
                    {
                        return mode switch
                        {
                            0 => grid[0, 1],
                            1 => checked(a * b),
                            2 => a > b ? a : b,
                            _ => throw new Exception("bad mode"),
                        };
                    }
                    catch (Exception)
                    {
                        try
                        {
                            return -1;
                        }
                        finally
                        {
                            grid[1, 0] = 99;
                        }
                    }
                }
            }
            """, options);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        IrModule module = context.CreateIrModule();
        Assert.IsTrue(module.Functions.Any(static f => f.Kind == IrFunctionKind.ByRefAlias));
        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    public void Test_VerifyFrameworkConstructs(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        options.VerifyIr = true;
        options.OptimizeIr = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;
            using System.Runtime.CompilerServices;

            public record Point(int X, int Y);

            public class RealWorldIrContract : SmartContract
            {
                private static (int, int) MakePair(int a, int b) => (a + 1, b + 2);

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int InlineDiv(int a, int b) => a / b;

                private static int Apply(int value, Func<int, int> fn) => fn(value);

                private static int ApplyWithCapture(int value, int captured) => Apply(value, v => v + captured);

                private static void MutateRefs(ref int a, ref int b, Func<int, int> fn)
                {
                    a = fn.Invoke(a);
                    b = fn?.Invoke(b) ?? b;
                }

                public static object ExerciseAll(UInt160 target, ByteString script, int a, int b)
                {
                    var list = new List<int>();
                    list.Add(a);
                    list.Add(b);
                    var map = new Map<string, int>();
                    map["first"] = list[0];

                    var storageMap = new StorageMap(Storage.CurrentContext, new byte[] { 0x01 });
                    storageMap.Put("k", map["first"]);
                    ByteString? loaded = storageMap.Get("k");

                    var localMap = new LocalStorageMap(new byte[] { 0x02 });
                    localMap.Put("lk", 1);

                    (int left, int right) = MakePair(a, b);
                    Point p = new Point(left, right);
                    Point p2 = p with { X = right };

                    int[] arr = [p2.X, p2.Y, loaded is null ? 0 : 1];
                    Array.Reverse(arr);

                    int d1 = InlineDiv(a, b);
                    int d2 = d1 + (1 + (2 + InlineDiv(a + 1, b + 1)));

                    int x = ApplyWithCapture(arr[0], d2);
                    Func<int, int> inc = static v => v + 1;
                    MutateRefs(ref x, ref x, inc);

                    int result = x;
                    try
                    {
                        result += 1;
                    }
                    finally
                    {
                        result += a / b;
                    }

                    Contract.Call(target, "ping", CallFlags.ReadOnly, new object[] { result });
                    object scriptResult = Runtime.LoadScript(script, CallFlags.ReadOnly, new object[] { result });
                    return scriptResult ?? Contract.Call(target, "echo", CallFlags.ReadOnly, new object[] { result });
                }
            }
            """, options);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        IrModule module = context.CreateIrModule();
        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));

        IrFunction aliasFunc = module.Functions.First(static f => f.Kind == IrFunctionKind.ByRefAlias);
        var aliasCalls = aliasFunc.BasicBlocks.SelectMany(static b => b.Instructions)
            .Where(static i => i.OpCode is OpCode.CALLA or OpCode.CALL or OpCode.CALL_L)
            .ToArray();
        Assert.IsGreaterThanOrEqualTo(1, aliasCalls.Length);
        Assert.IsTrue(aliasCalls.All(static i => i.CallSignature is { ArgumentCount: 1, ReturnsValue: true }));

        string dump = module.Dump();
        Assert.IsFalse(dump.Contains("\r\n", StringComparison.Ordinal), "IrPrinter.Dump should normalize line endings to LF.");
        StringAssert.Contains(dump, "finally -> bb");
    }

    [TestMethod]
    public void Test_VerifyNep17Contract()
    {
        var options = TestHelper.CreateDefaultOptions();
        options.VerifyIr = true;
        options.OptimizeIr = true;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class SampleToken : Nep17Token
            {
                [Safe]
                public override string Symbol => "SMP";
                [Safe]
                public override byte Decimals => 8;

                public static void MintTokens(UInt160 to, BigInteger amount)
                {
                    Nep17Token.Mint(to, amount);
                }
            }
            """, options);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        IrModule module = context.CreateIrModule();
        var diagnostics = module.VerifyStack();
        Assert.AreEqual(0, diagnostics.Count, string.Join(Environment.NewLine, diagnostics));
    }

    [TestMethod]
    public void Test_VerifierDynamicStackEdges()
    {
        // 1. Non-constant ROLL/REVERSEN must wipe stale stack constants (no false-positive PACK underflow).
        var rollPackBlock = new IrBasicBlock(0, 0, 10,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH5),
            new IrInstruction(3, 5, OpCode.LDARG0),
            new IrInstruction(4, 6, OpCode.ROLL),
            new IrInstruction(5, 7, OpCode.PACK),
            new IrInstruction(6, 8, OpCode.RET),
        ], isEntryBlock: true);
        var rollPackFn = new IrFunction("Valid.DynamicRollPack(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Array, [rollPackBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(rollPackFn).Count);

        var revPackBlock = new IrBasicBlock(0, 0, 10,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH5),
            new IrInstruction(3, 5, OpCode.LDARG0),
            new IrInstruction(4, 6, OpCode.REVERSEN),
            new IrInstruction(5, 7, OpCode.PACK),
            new IrInstruction(6, 8, OpCode.RET),
        ], isEntryBlock: true);
        var revPackFn = new IrFunction("Valid.DynamicReverseNPack(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, true, ContractParameterType.Array, [revPackBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(revPackFn).Count);

        // 2. Unbalanced ENDTRY without enclosing TRY reports a diagnostic.
        var badEndTryBlock = new IrBasicBlock(0, 0, 2,
        [
            new IrInstruction(0, 0, OpCode.ENDTRY, branchTargetOffset: 2),
        ], isEntryBlock: true);
        var badEndTryTarget = new IrBasicBlock(1, 2, 2, [new IrInstruction(1, 2, OpCode.RET)]);
        badEndTryBlock.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.EndTryResume));
        var badEndTryFn = new IrFunction("Broken.UnbalancedEndTry()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badEndTryBlock, badEndTryTarget]);
        Assert.IsTrue(IrStackVerifier.Verify(badEndTryFn).Any(static d => d.Message.Contains("empty exception-handler stack", StringComparison.Ordinal)));

        // 3. Proven excess depth under IsLowerBound (AtLeast(2) at void RET expecting 0) reports a diagnostic.
        var excessBlock = new IrBasicBlock(0, 0, 4,
        [
            new IrInstruction(0, 0, OpCode.PUSH1),
            new IrInstruction(1, 1, OpCode.PUSH2),
            new IrInstruction(2, 2, OpCode.UNPACK),
            new IrInstruction(3, 3, OpCode.RET),
        ], isEntryBlock: true);
        var excessFn = new IrFunction("Broken.LowerBoundExcess()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [excessBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(excessFn).Any(static d => d.OpCode == OpCode.RET && d.Message.Contains("at least 2", StringComparison.Ordinal)));

        // 4. Negative count/index on PACK/PACKSTRUCT/PACKMAP/PICK/ROLL/XDROP/REVERSEN
        OpCode[] countOps = [OpCode.PACK, OpCode.PACKSTRUCT, OpCode.PACKMAP, OpCode.PICK, OpCode.ROLL, OpCode.XDROP, OpCode.REVERSEN];
        foreach (OpCode countOp in countOps)
        {
            var negBlock = new IrBasicBlock(0, 0, 2,
            [
                new IrInstruction(0, 0, OpCode.PUSHM1),
                new IrInstruction(1, 1, countOp),
                new IrInstruction(2, 2, OpCode.RET),
            ], isEntryBlock: true);
            var negFunc = new IrFunction($"Broken.Neg_{countOp}()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [negBlock]);
            var negDiags = IrStackVerifier.Verify(negFunc);
            Assert.IsTrue(negDiags.Any(d => d.OpCode == countOp && d.Message.Contains("Invalid", StringComparison.Ordinal)),
                $"Expected invalid count/index diagnostic for {countOp}: {string.Join(Environment.NewLine, negDiags)}");
        }

        // 5. Non-constant ROLL on depth 1 must report underflow (requires at least 2 items)
        var rollBlock = new IrBasicBlock(0, 0, 5,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.LDARG0),
            new IrInstruction(2, 4, OpCode.ROLL),
            new IrInstruction(3, 5, OpCode.RET),
        ], isEntryBlock: true);
        var rollFunc = new IrFunction("Broken.RollUnderflow(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, false, ContractParameterType.Void, [rollBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(rollFunc).Any(static d => d.OpCode == OpCode.ROLL && d.Message.Contains("underflow", StringComparison.Ordinal)));

        // 6. Out-of-range TargetBlockId produces a diagnostic instead of KeyNotFoundException
        var badEdgeBlock = new IrBasicBlock(0, 0, 0, [new IrInstruction(0, 0, OpCode.JMP, branchTargetOffset: 99)], isEntryBlock: true);
        badEdgeBlock.AddEdge(new IrControlFlowEdge(999, IrEdgeKind.UnconditionalBranch));
        var badEdgeFunc = new IrFunction("Broken.MissingTarget()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badEdgeBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(badEdgeFunc).Any(static d => d.Message.Contains("missing block bb999", StringComparison.Ordinal)));

        // 7. Exact stack primitives, dynamic PACK/CALLA lower bounds, duplicate block rejection, wide slots, and NC5002 help link
        var validBlock = new IrBasicBlock(0, 0, 12,
        [
            new IrInstruction(0, 0, OpCode.PUSH1),
            new IrInstruction(1, 1, OpCode.PUSH2),
            new IrInstruction(2, 2, OpCode.PUSH1),
            new IrInstruction(3, 3, OpCode.PICK),
            new IrInstruction(4, 4, OpCode.PUSH1),
            new IrInstruction(5, 5, OpCode.ROLL),
            new IrInstruction(6, 6, OpCode.PUSH2),
            new IrInstruction(7, 7, OpCode.REVERSEN),
            new IrInstruction(8, 8, OpCode.PUSH0),
            new IrInstruction(9, 9, OpCode.XDROP),
            new IrInstruction(10, 10, OpCode.CLEAR),
            new IrInstruction(11, 11, OpCode.RET),
        ], isEntryBlock: true);
        var validFunc = new IrFunction("Valid.StackPrimitives()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [validBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(validFunc).Count);
        StringAssert.Contains(IrPrinter.Print(validFunc), "func @Valid.StackPrimitives()");

        var dynBlock = new IrBasicBlock(0, 0, 8,
        [
            new IrInstruction(0, 0, OpCode.INITSLOT, new byte[] { 0, 1 }),
            new IrInstruction(1, 3, OpCode.PUSH1),
            new IrInstruction(2, 4, OpCode.PUSH2),
            new IrInstruction(3, 5, OpCode.LDARG0),
            new IrInstruction(4, 6, OpCode.PACK),
            new IrInstruction(5, 7, OpCode.CALLA),
            new IrInstruction(6, 8, OpCode.RET),
        ], isEntryBlock: true);
        var dynFunc = new IrFunction("Dynamic.LowerBounds(Int32)", IrFunctionKind.Ordinary, 0, true, 0, 1, 1, false, ContractParameterType.Void, [dynBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(dynFunc).Count);

        var missingSigBlock = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, OpCode.SYSCALL), new IrInstruction(1, 1, OpCode.RET)], isEntryBlock: true);
        var missingSigFunc = new IrFunction("Broken.MissingSig()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [missingSigBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(missingSigFunc).Any(static d => d.Message.Contains("Missing call signature", StringComparison.Ordinal)));

        Assert.ThrowsExactly<ArgumentException>(() => new IrFunction(
            "Broken.DupBlocks()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void,
            [
                new IrBasicBlock(0, 0, 0, [new IrInstruction(0, 0, OpCode.RET)], isEntryBlock: true),
                new IrBasicBlock(0, 1, 1, [new IrInstruction(1, 1, OpCode.RET)]),
            ]));

        var wideSlotBlock = new IrBasicBlock(0, 0, 70,
        [
            new IrInstruction(0, 0, OpCode.INITSSLOT, new byte[] { 8 }),
            new IrInstruction(1, 2, OpCode.INITSLOT, new byte[] { 1, 8 }),
            new IrInstruction(2, 5, OpCode.PUSHINT16, BitConverter.GetBytes((short)12)),
            new IrInstruction(3, 8, OpCode.STARG0),
            new IrInstruction(4, 9, OpCode.LDARG, new byte[] { 7 }),
            new IrInstruction(5, 11, OpCode.STARG, new byte[] { 7 }),
            new IrInstruction(6, 13, OpCode.LDSFLD, new byte[] { 7 }),
            new IrInstruction(7, 15, OpCode.STSFLD, new byte[] { 7 }),
            new IrInstruction(8, 17, OpCode.PUSHINT128, new byte[16]),
            new IrInstruction(9, 34, OpCode.PUSHINT256, new byte[32]),
            new IrInstruction(10, 67, OpCode.PUSH1),
            new IrInstruction(11, 68, OpCode.PACKMAP),
            new IrInstruction(12, 69, OpCode.DROP),
            new IrInstruction(13, 70, OpCode.RET),
        ], isEntryBlock: true);
        var wideSlotFunc = new IrFunction("Valid.WideSlotsAndPackMap()", IrFunctionKind.Ordinary, 0, true, 1, 8, 8, false, ContractParameterType.Void, [wideSlotBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(wideSlotFunc, staticSlotCount: 8).Count);
        StringAssert.Contains(IrPrinter.Print(wideSlotFunc), "static[7]");

        var unknownOpBlock = new IrBasicBlock(0, 0, 1, [new IrInstruction(0, 0, (OpCode)0xFF), new IrInstruction(1, 1, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("Broken.UnknownOp()", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [unknownOpBlock]))
            .Any(static d => d.Message.Contains("Unrecognized NeoVM opcode", StringComparison.Ordinal)));

        StringAssert.EndsWith(CompilationException.GetHelpLinkUri(DiagnosticId.IrVerificationFailed), "docs/diagnostics/catalog.md#nc5002");
    }

    [TestMethod]
    public void Test_VerifyStackBalanceFixes()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;
            using System.Text;

            public class StackBalanceRegressionSample : SmartContract
            {
                private class Holder
                {
                    public int Value;
                    public void EmptyVoid() { }
                }

                [DisplayName("conditionalEmptyVoid")]
                public static int ConditionalEmptyVoid(bool createObj)
                {
                    Holder? holder = createObj ? new Holder { Value = 42 } : null;
                    holder?.EmptyVoid();
                    return holder is null ? -1 : holder.Value;
                }

                [DisplayName("stringBuilderRangeThrow")]
                public static string StringBuilderRangeThrow(string s, int start, int length)
                {
                    try
                    {
                        return new StringBuilder(s, start, length, 16).ToString();
                    }
                    catch
                    {
                        return "caught";
                    }
                }

                [DisplayName("substringConstLenThrow")]
                public static string SubstringConstLenThrow(string s, int start)
                {
                    try
                    {
                        return s.Substring(start, 2);
                    }
                    catch
                    {
                        return "caught";
                    }
                }
            }
            """;

        CompilationOptions options = TestHelper.CreateDefaultOptions();
        options.UseNeoIr = true;

        CompilationContext ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        Assert.AreEqual(0, ctx.CreateIrModule().VerifyStack().Count);

        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true);
        var contract = engine.Deploy<StackBalanceRegressionProxy>(nef, manifest);

        Assert.AreEqual((BigInteger)(-1), contract.ConditionalEmptyVoid(false));
        Assert.AreEqual((BigInteger)42, contract.ConditionalEmptyVoid(true));
        Assert.AreEqual("bc", contract.StringBuilderRangeThrow("abcd", 1, 2));
        Assert.AreEqual("caught", contract.StringBuilderRangeThrow("abcd", -1, 2));
        Assert.AreEqual("caught", contract.StringBuilderRangeThrow("abcd", 1, -2));
        Assert.AreEqual("bc", contract.SubstringConstLenThrow("abcd", 1));
        Assert.AreEqual("caught", contract.SubstringConstLenThrow("abcd", -1));
    }


    [TestMethod]
    public void Test_VerifierSourceLocations()
    {
        Location fakeLoc = Location.Create("FakeContract.cs", new TextSpan(10, 5), new LinePositionSpan(new LinePosition(3, 4), new LinePosition(3, 9)));
        LocationInformation locInfo = new(fakeLoc, null);

        // 1. Exact SourceLocation propagation on stack underflow + fallback to block's first located instruction.
        IrInstruction located = new(0, 0, OpCode.PUSH1) { SourceLocation = locInfo };
        IrInstruction unlocatedRet = new(1, 1, OpCode.RET);
        IrBasicBlock retMismatchBlock = new(0, 0, 1, [located, unlocatedRet], isEntryBlock: true);
        IrFunction retMismatchFn = new("RetMismatch", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [retMismatchBlock]);
        var retDiags = IrStackVerifier.Verify(retMismatchFn);
        Assert.IsNotEmpty(retDiags);
        Assert.AreSame(locInfo, retDiags[0].SourceLocation);

        // 2. Malformed INITSLOT operand.
        IrBasicBlock badInitBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.INITSLOT) { SourceLocation = locInfo }], isEntryBlock: true);
        IrFunction badInitFn = new("BadInit", IrFunctionKind.Ordinary, 0, true, 0, 0, 0, false, ContractParameterType.Void, [badInitBlock]);
        Assert.IsTrue(IrStackVerifier.Verify(badInitFn).Any(static d => d.Message.Contains("Malformed INITSLOT")));

        // 3. Invalid PICK/ROLL/XDROP/REVERSEN/PACK/PACKMAP negative counts.
        foreach (OpCode op in new[] { OpCode.PICK, OpCode.ROLL, OpCode.XDROP, OpCode.REVERSEN, OpCode.PACK, OpCode.PACKMAP })
        {
            IrBasicBlock b = new(0, 0, 1, [new IrInstruction(0, 0, OpCode.PUSHM1), new IrInstruction(1, 1, op)], isEntryBlock: true);
            IrFunction f = new($"Neg_{op}", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [b]);
            Assert.IsNotEmpty(IrStackVerifier.Verify(f), $"Expected diagnostic for negative count on {op}.");
        }

        // 4. Missing call signature on CALL/SYSCALL, ENDTRY with empty handler stack, and unrecognized opcode.
        IrBasicBlock missingSigBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.CALL)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("NoSig", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [missingSigBlock]))
            .Any(static d => d.Message.Contains("Missing call signature")));

        IrBasicBlock badEndTryBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.ENDTRY)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("BadEndTry", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [badEndTryBlock]))
            .Any(static d => d.Message.Contains("empty exception-handler stack")));

        IrBasicBlock unknownOpBlock = new(0, 0, 0, [new IrInstruction(0, 0, (OpCode)0xFF)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("UnknownOp", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [unknownOpBlock]))
            .Any(static d => d.Message.Contains("Unrecognized NeoVM opcode")));

        // 5. Out-of-bounds argument & static slot indices, and missing edge target block.
        IrBasicBlock oobBlock = new(0, 0, 2, [new IrInstruction(0, 0, OpCode.LDARG0), new IrInstruction(1, 1, OpCode.LDSFLD0), new IrInstruction(2, 2, OpCode.RET)], isEntryBlock: true);
        var oobDiags = IrStackVerifier.Verify(new IrFunction("OobSlots", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [oobBlock]), staticSlotCount: 0);
        Assert.IsTrue(oobDiags.Any(static d => d.Message.Contains("Argument slot index")));
        Assert.IsTrue(oobDiags.Any(static d => d.Message.Contains("Static slot index")));

        IrBasicBlock danglingBlock = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.JMP, branchTargetOffset: 99)], isEntryBlock: true);
        danglingBlock.AddEdge(new IrControlFlowEdge(99, IrEdgeKind.UnconditionalBranch));
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("Dangling", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [danglingBlock]))
            .Any(static d => d.Message.Contains("missing block")));

        // 6. Tail-jump depth mismatch.
        IrBasicBlock targetB = new(0, 10, 10, [new IrInstruction(0, 10, OpCode.RET)], isEntryBlock: true);
        IrFunction tailTargetFn = new("Target", IrFunctionKind.Ordinary, 10, false, 0, 1, 1, false, ContractParameterType.Void, [targetB]);
        IrInstruction tailJmp = new(0, 0, OpCode.JMP_L, branchTargetOffset: 10) { TargetFunction = tailTargetFn };
        IrBasicBlock tailCallerB = new(0, 0, 0, [tailJmp], isEntryBlock: true);
        IrFunction tailCallerFn = new("TailCaller", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [tailCallerB]);
        Assert.IsTrue(IrStackVerifier.Verify(new IrModule("TailMod", 0, [tailCallerFn, tailTargetFn]))
            .Any(static d => d.Message.Contains("tail jump")));

        // 7. ENDFINALLY non-zero stack delta.
        IrBasicBlock tryB = new(0, 0, 0, [new IrInstruction(0, 0, OpCode.TRY_L, secondaryBranchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock bodyB = new(1, 10, 10, [new IrInstruction(1, 10, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock finB = new(2, 20, 21, [new IrInstruction(2, 20, OpCode.PUSH1), new IrInstruction(3, 21, OpCode.ENDFINALLY)]);
        IrBasicBlock endB = new(3, 30, 30, [new IrInstruction(4, 30, OpCode.RET)]);
        tryB.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        tryB.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        bodyB.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));
        IrFunction badFinFn = new("BadFinally", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [tryB, bodyB, finB, endB]);
        Assert.IsTrue(IrStackVerifier.Verify(badFinFn).Any(static d => d.Message.Contains("ENDFINALLY")));

        // 8. Exact stack permutations in verifier (OVER, SWAP, TUCK, NIP, ROT, REVERSE3, REVERSE4, PICK, ROLL, XDROP, REVERSEN, INC, DEC, NEGATE, ADD, SUB).
        IrInstruction[] permIns =
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.PUSH2),
            new(2, 2, OpCode.PUSH3),
            new(3, 3, OpCode.PUSH4),
            new(4, 4, OpCode.REVERSE4),
            new(5, 5, OpCode.REVERSE3),
            new(6, 6, OpCode.ROT),
            new(7, 7, OpCode.SWAP),
            new(8, 8, OpCode.OVER),
            new(9, 9, OpCode.NIP),
            new(10, 10, OpCode.TUCK),
            new(11, 11, OpCode.DROP),
            new(12, 12, OpCode.PUSH1),
            new(13, 13, OpCode.PICK),
            new(14, 14, OpCode.PUSH1),
            new(15, 15, OpCode.ROLL),
            new(16, 16, OpCode.PUSH1),
            new(17, 17, OpCode.XDROP),
            new(18, 18, OpCode.PUSH2),
            new(19, 19, OpCode.REVERSEN),
            new(20, 20, OpCode.INC),
            new(21, 21, OpCode.DEC),
            new(22, 22, OpCode.NEGATE),
            new(23, 23, OpCode.ADD),
            new(24, 24, OpCode.SUB),
            new(25, 25, OpCode.ADD),
            new(26, 26, OpCode.RET),
        ];
        IrBasicBlock permBlock = new(0, 0, 26, permIns, isEntryBlock: true);
        IrFunction permFn = new("PermOps", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Integer, [permBlock]);
        Assert.AreEqual(0, IrStackVerifier.Verify(permFn).Count);
        IrFunctionDataFlow permFlow = permFn.AnalyzeDataFlow();
        Assert.IsTrue(permFlow.IsInstructionReachable(permIns[0]));
    }

    [TestMethod]
    public void Test_VerifierInvalidConstructs()
    {
        // 1. Finally restoring to function-entry absolute DEPTH and reaching ENDFINALLY -> rejected.
        IrBasicBlock absB0 = new(0, 0, 5,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 3, OpCode.DEPTH),
            new(2, 4, OpCode.STLOC0),
            new(3, 5, OpCode.TRY_L, branchTargetOffset: null, secondaryBranchTargetOffset: 30),
        ], isEntryBlock: true);
        IrBasicBlock absB1 = new(1, 15, 20, [new(4, 15, OpCode.PUSH1), new(5, 20, OpCode.ENDTRY_L, branchTargetOffset: 60)]);
        IrBasicBlock absFin = new(2, 30, 32, [new(6, 30, OpCode.DEPTH), new(7, 31, OpCode.LDLOC0), new(8, 32, OpCode.JMPLE_L, branchTargetOffset: 50)]);
        IrBasicBlock absDrop = new(3, 40, 41, [new(9, 40, OpCode.DROP), new(10, 41, OpCode.JMP_L, branchTargetOffset: 30)]);
        IrBasicBlock absEndFin = new(4, 50, 50, [new(11, 50, OpCode.ENDFINALLY)]);
        IrBasicBlock absRet = new(5, 60, 60, [new(12, 60, OpCode.RET)]);
        absB0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        absB0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        absB1.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.EndTryResume));
        absFin.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.ConditionalTrue));
        absFin.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.ConditionalFalse));
        absDrop.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.UnconditionalBranch));
        IrFunction absBadFn = new("AbsRestoreEndFinally", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, true, ContractParameterType.Integer,
            [absB0, absB1, absFin, absDrop, absEndFin, absRet]);
        Assert.IsTrue(IrStackVerifier.Verify(absBadFn).Any(static d => d.Message.Contains("absolute stack depth", StringComparison.Ordinal)));

        // Same restore pattern terminating in THROW (used by MethodConvert checked ops) -> accepted.
        IrBasicBlock absThrow = new(4, 50, 51, [new(11, 50, OpCode.PUSH1), new(12, 51, OpCode.THROW)]);
        IrFunction absOkFn = new("AbsRestoreThrow", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, true, ContractParameterType.Integer,
            [absB0, absB1, absFin, absDrop, absThrow, absRet]);
        Assert.AreEqual(0, IrStackVerifier.Verify(absOkFn).Count);

        // 2. Disjoint Exact(0) vs AtLeast(1) join (catch forgot DROP) -> rejected.
        IrBasicBlock dj0 = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, branchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock dj1 = new(1, 10, 10, [new(1, 10, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock djCatch = new(2, 20, 20, [new(2, 20, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock djJoin = new(3, 30, 30, [new(3, 30, OpCode.RET)]);
        dj0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        dj0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryCatch));
        dj1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));
        djCatch.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));
        IrFunction djFn = new("DisjointJoin", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void,
            [dj0, dj1, djCatch, djJoin]);
        Assert.IsTrue(IrStackVerifier.Verify(djFn).Any(static d => d.Message.Contains("incompatible", StringComparison.Ordinal)));

        // 3. INITSLOT 0,0, double INITSLOT, pre-INITSLOT access, tail-jump double INITSLOT.
        IrBasicBlock iz0 = new(0, 0, 1, [new(0, 0, OpCode.INITSLOT, new byte[] { 0, 0 }), new(1, 1, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("InitZero", IrFunctionKind.Ordinary, 0, true, 0, 0, 0, false, ContractParameterType.Void, [iz0]))
            .Any(static d => d.Message.Contains("INITSLOT 0, 0", StringComparison.Ordinal)));

        IrBasicBlock dbl0 = new(0, 0, 6,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 3, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(2, 6, OpCode.RET),
        ], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("DoubleInit", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, [dbl0]))
            .Any(static d => d.Message.Contains("Duplicate INITSLOT", StringComparison.Ordinal)));

        IrBasicBlock pre0 = new(0, 0, 5,
        [
            new(0, 0, OpCode.LDLOC0),
            new(1, 1, OpCode.DROP),
            new(2, 2, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(3, 5, OpCode.RET),
        ], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("PreInitSlot", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, [pre0]))
            .Any(static d => d.Message.Contains("before INITSLOT", StringComparison.Ordinal)));

        IrBasicBlock tTargetB = new(0, 100, 103, [new(0, 100, OpCode.INITSLOT, new byte[] { 1, 0 }), new(1, 103, OpCode.RET)], isEntryBlock: true);
        IrFunction tTargetFn = new("TailTarget", IrFunctionKind.Ordinary, 100, true, 1, 0, 0, false, ContractParameterType.Void, [tTargetB]);
        IrBasicBlock tCallerB = new(0, 0, 3,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 1, 0 }),
            new(1, 3, OpCode.JMP_L, branchTargetOffset: 100) { TargetFunction = tTargetFn },
        ], isEntryBlock: true);
        IrFunction tCallerFn = new("TailCaller", IrFunctionKind.Ordinary, 0, true, 1, 0, 0, false, ContractParameterType.Void, [tCallerB]);
        Assert.IsTrue(IrStackVerifier.Verify(new IrModule("DoubleInitTailMod", 0, [tCallerFn, tTargetFn]))
            .Any(static d => d.Message.Contains("also executes INITSLOT", StringComparison.Ordinal)));

        // 4. INITSSLOT 0, duplicate INITSSLOT, and missing INITSSLOT in rooted module.
        IrBasicBlock ssZero = new(0, 0, 2, [new(0, 0, OpCode.INITSSLOT, new byte[] { 0 }), new(1, 2, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("ZeroSSlot", IrFunctionKind.StaticInitializer, 0, false, 0, 0, 0, false, ContractParameterType.Void, [ssZero]))
            .Any(static d => d.Message.Contains("Invalid INITSSLOT", StringComparison.Ordinal)));

        IrBasicBlock ssDup1 = new(0, 0, 2, [new(0, 0, OpCode.INITSSLOT, new byte[] { 1 }), new(1, 2, OpCode.RET)], isEntryBlock: true);
        IrBasicBlock ssDup2 = new(0, 10, 12, [new(0, 10, OpCode.INITSSLOT, new byte[] { 1 }), new(1, 12, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrModule("DupSSlotMod", 1,
        [
            new IrFunction("Init1", IrFunctionKind.StaticInitializer, 0, false, 0, 0, 0, false, ContractParameterType.Void, [ssDup1]),
            new IrFunction("Init2", IrFunctionKind.StaticInitializer, 10, false, 0, 0, 0, false, ContractParameterType.Void, [ssDup2]),
        ])).Any(static d => d.Message.Contains("Duplicate INITSSLOT", StringComparison.Ordinal)));

        IrBasicBlock noInitSS = new(0, 0, 1, [new(0, 0, OpCode.LDSFLD0), new(1, 1, OpCode.RET)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrModule("NoSSlotMod", 1,
        [
            new IrFunction("ReadStatic", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Any, [noInitSS], isExported: true, abiName: "readStatic"),
        ])).Any(static d => d.Message.Contains("without an INITSSLOT", StringComparison.Ordinal)));

        // 5. TRY 0,0, ENDFINALLY outside finally, RET inside finally, missing terminator, CALL sig mismatch, invalid ISTYPE/CONVERT.
        IrBasicBlock tryEmpty = new(0, 0, 0, [new(0, 0, OpCode.TRY_L)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("EmptyTry", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [tryEmpty]))
            .Any(static d => d.Message.Contains("at least a catch or finally", StringComparison.Ordinal)));

        IrBasicBlock endFinOutside = new(0, 0, 0, [new(0, 0, OpCode.ENDFINALLY)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("EndFinOut", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [endFinOutside]))
            .Any(static d => d.Message.Contains("outside a finally handler", StringComparison.Ordinal)));

        IrBasicBlock retFin0 = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, secondaryBranchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock retFin1 = new(1, 10, 10, [new(1, 10, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock retFin2 = new(2, 20, 20, [new(2, 20, OpCode.RET)]);
        IrBasicBlock retFin3 = new(3, 30, 30, [new(3, 30, OpCode.RET)]);
        retFin0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        retFin0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        retFin1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.EndTryResume));
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("RetInFin", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [retFin0, retFin1, retFin2, retFin3]))
            .Any(static d => d.Message.Contains("RET is not permitted inside a finally handler", StringComparison.Ordinal)));

        IrBasicBlock noTerm = new(0, 0, 0, [new(0, 0, OpCode.NOP)], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("NoTerm", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [noTerm]))
            .Any(static d => d.Message.Contains("without a terminator", StringComparison.Ordinal)));

        IrBasicBlock calleeB = new(0, 50, 51, [new(0, 50, OpCode.PUSH1), new(1, 51, OpCode.RET)], isEntryBlock: true);
        IrFunction calleeFn = new("Callee", IrFunctionKind.Ordinary, 50, false, 0, 0, 0, true, ContractParameterType.Integer, [calleeB]);
        IrBasicBlock mismatchB = new(0, 0, 1,
        [
            new(0, 0, OpCode.CALL_L, branchTargetOffset: 50, callSignature: new IrCallSignature(0, false)) { TargetFunction = calleeFn },
            new(1, 1, OpCode.RET),
        ], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrModule("SigMismatchMod", 0,
            [new IrFunction("Caller", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void, [mismatchB]), calleeFn]))
            .Any(static d => d.Message.Contains("Call signature mismatch", StringComparison.Ordinal)));

        IrBasicBlock badTypeB = new(0, 0, 2,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.ISTYPE, new byte[] { 0xFF }),
            new(2, 2, OpCode.RET),
        ], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("BadIsType", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Boolean, [badTypeB]))
            .Any(static d => d.Message.Contains("Invalid StackItemType", StringComparison.Ordinal)));

        IrBasicBlock badConvB = new(0, 0, 2,
        [
            new(0, 0, OpCode.PUSH1),
            new(1, 1, OpCode.CONVERT, new byte[] { (byte)StackItemType.Any }),
            new(2, 2, OpCode.RET),
        ], isEntryBlock: true);
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("BadConvert", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, true, ContractParameterType.Any, [badConvB]))
            .Any(static d => d.Message.Contains("Invalid StackItemType", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Test_VerifierAndDirectVtable()
    {
        // 1. CONVERT, NOT, NZ, ISTYPE, PICKITEM, WITHIN, MUL/DIV/MOD/AND ranges & relational comparisons.
        IrBasicBlock evalBlock = new(0, 0, 40,
        [
            new(0, 0, OpCode.INITSLOT, new byte[] { 0, 2 }),
            // CONVERT Null -> Null, Any -> Unknown, Boolean -> Integer(0..1), ByteString -> ByteString
            new(1, 3, OpCode.PUSHNULL),
            new(2, 4, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(3, 6, OpCode.DROP),
            new(4, 7, OpCode.LDARG0),
            new(5, 8, OpCode.CONVERT, new byte[] { (byte)StackItemType.Any }),
            new(6, 10, OpCode.DROP),
            new(7, 11, OpCode.PUSHT),
            new(8, 12, OpCode.CONVERT, new byte[] { (byte)StackItemType.Integer }),
            new(9, 14, OpCode.NZ),
            new(10, 15, OpCode.NOT),
            new(11, 16, OpCode.DROP),
            new(12, 17, OpCode.PUSHDATA1, new byte[] { 0x03, 0x41, 0x42, 0x43 }),
            new(13, 22, OpCode.CONVERT, new byte[] { (byte)StackItemType.ByteString }),
            // PICKITEM constant byte folding on "ABC"[1] == 0x42
            new(14, 24, OpCode.PUSH1),
            new(15, 25, OpCode.PICKITEM),
            new(16, 26, OpCode.PUSH5),
            new(17, 27, OpCode.MUL),
            new(18, 28, OpCode.PUSH2),
            new(19, 29, OpCode.DIV),
            new(20, 30, OpCode.PUSH7),
            new(21, 31, OpCode.MOD),
            new(22, 32, OpCode.PUSH15),
            new(23, 33, OpCode.AND),
            // WITHIN constant + non-constant range
            new(24, 34, OpCode.PUSH0),
            new(25, 35, OpCode.PUSH16),
            new(26, 36, OpCode.WITHIN),
            new(27, 37, OpCode.DROP),
            // ISTYPE on Unknown arg with NOT negation
            new(28, 38, OpCode.LDARG0),
            new(29, 39, OpCode.ISTYPE, new byte[] { (byte)StackItemType.Integer }),
            new(30, 41, OpCode.NOT),
            new(31, 42, OpCode.DROP),
            // Non-constant PICKITEM on ByteString -> [0..255]
            new(32, 43, OpCode.PUSHDATA1, new byte[] { 0x02, 0x10, 0x20 }),
            new(33, 47, OpCode.LDARG1),
            new(34, 48, OpCode.PICKITEM),
            new(35, 49, OpCode.PUSH0),
            new(36, 50, OpCode.PUSH16),
            new(37, 51, OpCode.WITHIN),
            new(38, 52, OpCode.DROP),
            // Range ops on signed/unknown values
            new(39, 53, OpCode.PUSHM1),
            new(40, 54, OpCode.PUSH5),
            new(41, 55, OpCode.MOD),
            new(42, 56, OpCode.DROP),
            new(43, 57, OpCode.PUSH1),
            new(44, 58, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction evalFn = new("EvalEdgeCases", IrFunctionKind.Ordinary, 0, true, 0, 2, 0, true, ContractParameterType.Integer, [evalBlock]);
        IrFunctionDataFlow evalFlow = evalFn.AnalyzeDataFlow();
        Assert.AreEqual(true, evalFlow.GetProducedValues(evalBlock.Instructions[26])[0].BoolConstant);
        Assert.AreEqual((BigInteger)0x42, evalFlow.GetProducedValues(evalBlock.Instructions[15])[0].IntConstant);
        Assert.IsTrue(evalFlow.GetProducedValues(evalBlock.Instructions[30])[0].Predicate?.Kind == IrBranchPredicateKind.IsNotType);
        Assert.AreEqual(new IrIntRange(BigInteger.Zero, new BigInteger(255)), evalFlow.GetProducedValues(evalBlock.Instructions[34])[0].IntRange);
        Assert.AreEqual(true, IrDataFlow.TryEvalComparison(OpCode.LT, new IrIntRange(0, 2), new IrIntRange(3, 5)));
        Assert.AreEqual(false, IrDataFlow.TryEvalComparison(OpCode.LT, new IrIntRange(5, 8), new IrIntRange(2, 5)));
        Assert.AreEqual(true, IrDataFlow.TryEvalComparison(OpCode.LE, new IrIntRange(0, 3), new IrIntRange(3, 5)));
        Assert.AreEqual(false, IrDataFlow.TryEvalComparison(OpCode.LE, new IrIntRange(6, 8), new IrIntRange(2, 5)));
        Assert.AreEqual(true, IrDataFlow.TryEvalComparison(OpCode.GT, new IrIntRange(6, 8), new IrIntRange(2, 5)));
        Assert.AreEqual(false, IrDataFlow.TryEvalComparison(OpCode.GT, new IrIntRange(0, 3), new IrIntRange(3, 5)));
        Assert.AreEqual(true, IrDataFlow.TryEvalComparison(OpCode.GE, new IrIntRange(5, 8), new IrIntRange(2, 5)));
        Assert.AreEqual(false, IrDataFlow.TryEvalComparison(OpCode.GE, new IrIntRange(0, 2), new IrIntRange(3, 5)));
        Assert.AreEqual(false, IrDataFlow.TryEvalComparison(OpCode.NUMEQUAL, new IrIntRange(0, 2), new IrIntRange(3, 5)));
        Assert.AreEqual(true, IrDataFlow.TryEvalComparison(OpCode.NUMNOTEQUAL, new IrIntRange(0, 2), new IrIntRange(3, 5)));

        // 2. ENDFINALLY with unclosed inner TRY + non-zero stack delta + direct jump into finally entry.
        IrBasicBlock ut0 = new(0, 0, 0, [new(0, 0, OpCode.TRY_L, secondaryBranchTargetOffset: 10)], isEntryBlock: true);
        IrBasicBlock ut1 = new(1, 5, 5, [new(1, 5, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock utFin = new(2, 10, 10, [new(2, 10, OpCode.TRY_L, secondaryBranchTargetOffset: 20)]);
        IrBasicBlock utInner = new(3, 15, 16, [new(3, 15, OpCode.PUSH1), new(4, 16, OpCode.ENDFINALLY)]);
        IrBasicBlock utInnerFin = new(4, 20, 20, [new(5, 20, OpCode.ENDFINALLY)]);
        IrBasicBlock utExit = new(5, 30, 30, [new(6, 30, OpCode.RET)]);
        ut0.AddEdge(new IrControlFlowEdge(1, IrEdgeKind.FallThrough));
        ut0.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.TryFinally));
        ut1.AddEdge(new IrControlFlowEdge(5, IrEdgeKind.EndTryResume));
        utFin.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.FallThrough));
        utFin.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.TryFinally));
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("UnclosedInnerTry", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void,
            [ut0, ut1, utFin, utInner, utInnerFin, utExit]))
            .Any(static d => d.Message.Contains("unclosed inner TRY", StringComparison.Ordinal)));

        IrBasicBlock djf0 = new(0, 0, 0, [new(0, 0, OpCode.JMP_L, branchTargetOffset: 20)], isEntryBlock: true);
        IrBasicBlock djf1 = new(1, 5, 5, [new(1, 5, OpCode.TRY_L, secondaryBranchTargetOffset: 20)]);
        IrBasicBlock djf2 = new(2, 10, 10, [new(2, 10, OpCode.ENDTRY_L, branchTargetOffset: 30)]);
        IrBasicBlock djfFin = new(3, 20, 20, [new(3, 20, OpCode.ENDFINALLY)]);
        IrBasicBlock djfExit = new(4, 30, 30, [new(4, 30, OpCode.RET)]);
        djf0.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.UnconditionalBranch));
        djf1.AddEdge(new IrControlFlowEdge(2, IrEdgeKind.FallThrough));
        djf1.AddEdge(new IrControlFlowEdge(3, IrEdgeKind.TryFinally));
        djf2.AddEdge(new IrControlFlowEdge(4, IrEdgeKind.EndTryResume));
        Assert.IsTrue(IrStackVerifier.Verify(new IrFunction("JumpToFinally", IrFunctionKind.Ordinary, 0, false, 0, 0, 0, false, ContractParameterType.Void,
            [djf0, djf1, djf2, djfFin, djfExit])).Count > 0);

        // 3. Direct synthetic [LDSFLD0, PUSH0, PICKITEM, CALLA] vtable devirtualization.
        IrBasicBlock targetB = new(0, 50, 51, [new(0, 50, OpCode.PUSH7), new(1, 51, OpCode.RET)], isEntryBlock: true);
        IrFunction targetFn = new("VtableTarget", IrFunctionKind.Ordinary, 50, false, 0, 0, 0, true, ContractParameterType.Integer, [targetB]);
        IrBasicBlock initB = new(0, 0, 10,
        [
            new(0, 0, OpCode.INITSSLOT, new byte[] { 1 }),
            new(1, 2, OpCode.PUSHA, branchTargetOffset: 50) { TargetFunction = targetFn },
            new(2, 7, OpCode.PUSH1),
            new(3, 8, OpCode.PACK),
            new(4, 9, OpCode.STSFLD0),
            new(5, 10, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction initFn = new("_initialize", IrFunctionKind.StaticInitializer, 0, false, 0, 0, 0, false, ContractParameterType.Void, [initB]);
        IrBasicBlock callerB = new(0, 20, 26,
        [
            new(0, 20, OpCode.LDSFLD0),
            new(1, 21, OpCode.PUSH0),
            new(2, 22, OpCode.PICKITEM),
            new(3, 23, OpCode.CALLA, callSignature: new IrCallSignature(0, true)),
            new(4, 24, OpCode.RET),
        ], isEntryBlock: true);
        IrFunction callerFn = new("run", IrFunctionKind.Ordinary, 20, false, 0, 0, 0, true, ContractParameterType.Integer, [callerB], isExported: true, abiName: "run");
        IrModule vMod = new("DirectVtableMod", 1, [initFn, callerFn, targetFn]);
        (IrModule devirtMod, IrOptimizationReport devirtRep) = IrDevirtualizer.Devirtualize(vMod);
        Assert.AreEqual(1, devirtRep.InstructionsEliminated, "Expected direct LDSFLD+PUSH+PICKITEM+CALLA devirtualization.");
        IrFunction devirtCaller = devirtMod.Functions.Single(static f => f.Name == "run");
        Assert.IsTrue(devirtCaller.BasicBlocks[0].Instructions.Any(static i => i.OpCode == OpCode.CALL_L && i.TargetFunction?.Name == "VtableTarget"));
        Assert.AreEqual(0, IrStackVerifier.Verify(devirtMod).Count);
    }

    [TestMethod]
    public void Test_NestedFinallyAndInlinedFinallyDivision()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Runtime.CompilerServices;

            public class NestedFinallyDivisionSample : SmartContract
            {
                public static int M(int x, int y)
                {
                    int r = 0;
                    try { r = 1; }
                    finally
                    {
                        try { try { r = 2; } finally { r = x / y; } }
                        catch { r = 5; }
                    }
                    return r;
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int InlineFinallyDiv(int x, int y)
                {
                    int r = 0;
                    try { }
                    finally { r = x / y; }
                    return r;
                }

                public static int InlineTwice(int x, int y)
                {
                    try
                    {
                        int a = InlineFinallyDiv(x, y);
                        int b = InlineFinallyDiv(x + 2, y);
                        return a + b;
                    }
                    catch
                    {
                        return -1;
                    }
                }

                public static int InlineLoop(int x, int y, int n)
                {
                    int sum = 0;
                    try
                    {
                        for (int i = 0; i < n; i++)
                            sum += InlineFinallyDiv(x + i, y);
                        return sum;
                    }
                    catch
                    {
                        return -2;
                    }
                }

                public static int InlineExpr(int x, int y)
                {
                    try
                    {
                        return 10 + InlineFinallyDiv(x, y) + InlineFinallyDiv(x + 2, y);
                    }
                    catch
                    {
                        return -3;
                    }
                }
            }
            """;

        CompilationOptions.OptimizationType[] modes =
        [
            CompilationOptions.OptimizationType.Basic,
            CompilationOptions.OptimizationType.Basic | CompilationOptions.OptimizationType.NeoIr,
            CompilationOptions.OptimizationType.All | CompilationOptions.OptimizationType.NeoIr,
        ];

        List<(BigInteger? MOk, BigInteger? MZero, BigInteger? TwiceOk, BigInteger? TwiceZero, BigInteger? LoopOk, BigInteger? LoopZero, BigInteger? ExprOk, BigInteger? ExprZero)> results = [];

        foreach (CompilationOptions.OptimizationType mode in modes)
        {
            CompilationOptions options = TestHelper.CreateDefaultOptions();
            options.Optimize = mode;
            CompilationContext ctx = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(ctx.Success, $"Failed for {mode}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");

            if (mode.HasFlag(CompilationOptions.OptimizationType.NeoIr))
            {
                var verifyDiags = ctx.CreateIrModule().VerifyStack();
                Assert.AreEqual(0, verifyDiags.Count, $"Verifier failed for {mode}: {string.Join(Environment.NewLine, verifyDiags)}");
            }

            var (nef, manifest, _) = ctx.CreateResults();
            TestEngine engine = new(true);
            NestedFinallyDivisionProxy contract = engine.Deploy<NestedFinallyDivisionProxy>(nef, manifest);

            BigInteger? mOk = contract.M(7, 2);
            BigInteger? mZero = contract.M(7, 0);
            BigInteger? twiceOk = contract.InlineTwice(7, 2);
            BigInteger? twiceZero = contract.InlineTwice(7, 0);
            BigInteger? loopOk = contract.InlineLoop(7, 2, 3);
            BigInteger? loopZero = contract.InlineLoop(7, 0, 3);
            BigInteger? exprOk = contract.InlineExpr(7, 2);
            BigInteger? exprZero = contract.InlineExpr(7, 0);

            Assert.AreEqual((BigInteger)3, mOk, $"M(7, 2) mismatch for {mode}");
            Assert.AreEqual((BigInteger)5, mZero, $"M(7, 0) mismatch for {mode}");
            Assert.AreEqual((BigInteger)7, twiceOk, $"InlineTwice(7, 2) mismatch for {mode}");
            Assert.AreEqual((BigInteger)(-1), twiceZero, $"InlineTwice(7, 0) mismatch for {mode}");
            Assert.AreEqual((BigInteger)11, loopOk, $"InlineLoop(7, 2, 3) mismatch for {mode}");
            Assert.AreEqual((BigInteger)(-2), loopZero, $"InlineLoop(7, 0, 3) mismatch for {mode}");
            Assert.AreEqual((BigInteger)17, exprOk, $"InlineExpr(7, 2) mismatch for {mode}");
            Assert.AreEqual((BigInteger)(-3), exprZero, $"InlineExpr(7, 0) mismatch for {mode}");

            results.Add((mOk, mZero, twiceOk, twiceZero, loopOk, loopZero, exprOk, exprZero));
        }

        Assert.AreEqual(results[0], results[1]);
        Assert.AreEqual(results[0], results[2]);
    }
}
