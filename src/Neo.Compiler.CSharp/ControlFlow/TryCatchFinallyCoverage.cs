// Copyright (C) 2015-2026 The Neo Project.
//
// TryCatchFinallyCoverage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using static Neo.Compiler.ControlFlow.JumpTarget;
using static Neo.Compiler.ControlFlow.OpCodeTypes;
using VmInstruction = Neo.VM.Instruction;

namespace Neo.Compiler.ControlFlow
{
    [DebuggerDisplay($"{nameof(TryCatchFinallySingleCoverage)} {nameof(tryAddr)}={{{nameof(tryAddr)}}}")]
    public class TryCatchFinallySingleCoverage
    {
        public readonly ContractInBasicBlocks contractInBasicBlocks;
        public readonly int tryAddr;
        public readonly int catchAddr;
        public readonly int finallyAddr;
        public readonly BasicBlock tryBlock;
        public readonly BasicBlock? catchBlock;
        public readonly BasicBlock? finallyBlock;
        public HashSet<BasicBlock> tryBlocks { get; protected set; }
        public HashSet<BasicBlock> catchBlocks { get; protected set; }
        public HashSet<BasicBlock> finallyBlocks { get; protected set; }
        // where to go after the try-catch-finally is finished
        public HashSet<BasicBlock> endingBlocks { get; protected set; }
        // other try blocks DIRECTLY included in this try block
        // if there is a nested try in the catch block in this try, the internal try is not included here
        public HashSet<TryCatchFinallySingleCoverage> nestedTrysInTry { get; protected set; }
        public HashSet<TryCatchFinallySingleCoverage> nestedTrysInCatch { get; protected set; }
        public HashSet<TryCatchFinallySingleCoverage> nestedTrysInFinally { get; protected set; }
        public TryCatchFinallySingleCoverage(ContractInBasicBlocks contractInBasicBlocks,
            int tryAddr, int catchAddr, int finallyAddr,
            BasicBlock tryBlock, BasicBlock? catchBlock, BasicBlock? finallyBlock,
            HashSet<BasicBlock> tryBlocks, HashSet<BasicBlock> catchBlocks, HashSet<BasicBlock> finallyBlocks,
            HashSet<BasicBlock> endingBlocks,
            HashSet<TryCatchFinallySingleCoverage> nestedTrysInTry,
            HashSet<TryCatchFinallySingleCoverage> nestedTrysInCatch,
            HashSet<TryCatchFinallySingleCoverage> nestedTrysInFinally)
        {
            this.contractInBasicBlocks = contractInBasicBlocks;
            this.tryAddr = tryAddr;
            this.catchAddr = catchAddr;
            this.finallyAddr = finallyAddr;
            this.tryBlock = tryBlock;
            this.catchBlock = catchBlock;
            this.finallyBlock = finallyBlock;
            this.tryBlocks = tryBlocks;
            this.catchBlocks = catchBlocks;
            this.finallyBlocks = finallyBlocks;
            this.endingBlocks = endingBlocks;
            this.nestedTrysInTry = nestedTrysInTry;
            this.nestedTrysInCatch = nestedTrysInCatch;
            this.nestedTrysInFinally = nestedTrysInFinally;
        }

        public TryCatchFinallySingleCoverage(ContractInBasicBlocks contractInBasicBlocks,
            int tryAddr, int catchAddr, int finallyAddr,
            BasicBlock tryBlock, BasicBlock? catchBlock, BasicBlock? finallyBlock) :
            this(contractInBasicBlocks, tryAddr, catchAddr, finallyAddr, tryBlock, catchBlock, finallyBlock,
                [], [], [], [], [], [], [])
        { }
    }

    public class TryCatchFinallyCoverage
    {
        // Region membership is independent of traversal state. In particular,
        // the same finally can resume different ENDTRY targets or unwind an exception.
        private sealed class TraversalContext
        {
            public readonly HashSet<BasicBlock> VisitedBlocks = new();
            public readonly Dictionary<(BasicBlock tryBlock, BasicBlock? endFinallyBlock, TryType tryType, bool continueAfterFinally), TraversalContext> Children = new();
        }

        private readonly TraversalContext _traversalRoot = new();

        public ContractInBasicBlocks contractInBasicBlocks { get; protected set; }
        // key: start of try block. prevBlock.instructions.Last() is TRY
        public Dictionary<BasicBlock, TryCatchFinallySingleCoverage> allTry { get; protected set; }

        public TryCatchFinallyCoverage(NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
            : this(new ContractInBasicBlocks(nef, manifest, debugInfo)) { }

        public TryCatchFinallyCoverage(ContractInBasicBlocks contractInBasicBlocks)
        {
            this.contractInBasicBlocks = contractInBasicBlocks;
            allTry = new();
            foreach (BasicBlock b in contractInBasicBlocks.sortedBasicBlocks)
            {
                VmInstruction lastI = b.instructions.Last();
                if (lastI.OpCode == OpCode.TRY || lastI.OpCode == OpCode.TRY_L)
                {
                    (int catchAddr, int finallyAddr) = JumpTarget.ComputeTryTarget(b.lastAddr, lastI);
                    BasicBlock? catchBlock = null;
                    if (catchAddr >= 0)
                        contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(catchAddr, out catchBlock);
                    BasicBlock? finallyBlock = null;
                    if (finallyAddr >= 0)
                        contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(finallyAddr, out finallyBlock);
                    allTry.Add(b.nextBlock!, new TryCatchFinallySingleCoverage(contractInBasicBlocks, b.lastAddr, catchAddr, finallyAddr, b, catchBlock, finallyBlock));
                }
            }
            foreach (BasicBlock b in allTry.Keys)
            {
                Stack<(BasicBlock tryBlock, BasicBlock? endFinallyBlock, TryType tryType, bool continueAfterFinally)> tryStack = new();
                tryStack.Push((b, null, TryType.TRY, true));
                CoverSingleTry(b, tryStack);
            }
        }

        private static bool HasCatchableThrowSource(BasicBlock block)
        {
            foreach (VmInstruction instruction in block.instructions)
            {
                if (instruction.OpCode is OpCode.PICKITEM or OpCode.SETITEM or OpCode.CALLT or OpCode.SYSCALL)
                    return true;
            }
            return false;
        }

        private BranchType UnwindThrow(
            Stack<(BasicBlock tryBlock, BasicBlock? endFinallyBlock, TryType tryType, bool continueAfterFinally)> sourceStack)
        {
            var tryStack = InstructionCoverage.CopyStack(sourceStack);
            while (tryStack.Count > 0)
            {
                (BasicBlock prevTryBlock, _, TryType tryStateType, _) = tryStack.Pop();
                if (tryStateType == TryType.TRY)
                {
                    if (allTry[prevTryBlock].catchBlock != null)
                    {
                        tryStack.Push((prevTryBlock, null, TryType.CATCH, true));
                        return CoverSingleTry(allTry[prevTryBlock].catchBlock!, tryStack);
                    }
                    if (allTry[prevTryBlock].finallyBlock != null)
                    {
                        tryStack.Push((prevTryBlock, null, TryType.FINALLY, false));
                        return CoverSingleTry(allTry[prevTryBlock].finallyBlock!, tryStack);
                    }
                }
                else if (tryStateType == TryType.CATCH && allTry[prevTryBlock].finallyBlock != null)
                {
                    tryStack.Push((prevTryBlock, null, TryType.FINALLY, false));
                    return CoverSingleTry(allTry[prevTryBlock].finallyBlock!, tryStack);
                }
            }
            return BranchType.THROW;
        }

        public BranchType CoverSingleTry(BasicBlock currentBlock,
            Stack<(BasicBlock tryBlock, BasicBlock? endFinallyBlock, TryType tryType, bool continueAfterFinally)> tryStack)
        {
            if (tryStack.Count <= 0)
                return BranchType.OK;
            tryStack = InstructionCoverage.CopyStack(tryStack);
            TraversalContext context = _traversalRoot;
            foreach (var frame in tryStack.Reverse())
            {
                if (!context.Children.TryGetValue(frame, out TraversalContext? child))
                    context.Children.Add(frame, child = new());
                context = child;
            }
            (BasicBlock tryBlock, BasicBlock? endFinallyBlock, TryType tryType, bool continueAfterFinally) = tryStack.Peek();
            HashSet<BasicBlock> handledBlocks = tryType switch
            {
                TryType.TRY => allTry[tryBlock].tryBlocks,
                TryType.CATCH => allTry[tryBlock].catchBlocks,
                TryType.FINALLY => allTry[tryBlock].finallyBlocks,
                _ => throw new ArgumentException($"Invalid {nameof(tryType)} {tryType}"),
            };
            while (true)
            {
                if (!context.VisitedBlocks.Add(currentBlock))
                    return currentBlock.branchType;
                handledBlocks.Add(currentBlock);
                if (HasCatchableThrowSource(currentBlock))
                    UnwindThrow(tryStack);
                VmInstruction instruction = currentBlock.instructions.Last();
                if (instruction.OpCode == OpCode.ABORT || instruction.OpCode == OpCode.ABORTMSG)
                    return BranchType.ABORT;
                if (callWithJump.Contains(instruction.OpCode))
                {
                    if (instruction.OpCode == OpCode.CALLA)
                        foreach (int callaTarget in contractInBasicBlocks.coverage.pushaTargets.Keys)
                        {
                            BasicBlock callABlock = contractInBasicBlocks.basicBlocksByStartAddr[callaTarget];
                            CoverSingleTry(callABlock, tryStack);
                            // TODO: if a PUSHA cannot be covered, do not add it as a CALLA target
                        }
                    else
                    {
                        int callTarget = ComputeJumpTarget(currentBlock.lastAddr, instruction);
                        BasicBlock calledBlock = contractInBasicBlocks.basicBlocksByStartAddr[callTarget];
                        CoverSingleTry(calledBlock, tryStack);
                    }
                    if (currentBlock.branchType == BranchType.OK)
                        if (currentBlock.nextBlock != null)
                            // nextBlock can still be null, when we call a method in try that ABORTs
                            return CoverSingleTry(currentBlock.nextBlock!, tryStack);
                    return currentBlock.branchType;
                }
                if (instruction.OpCode == OpCode.RET)
                    return currentBlock.branchType;
                if (tryThrowFinally.Contains(instruction.OpCode))
                {
                    if (instruction.OpCode == OpCode.TRY || instruction.OpCode == OpCode.TRY_L)
                    {
                        HashSet<TryCatchFinallySingleCoverage> handledCoverage = tryType switch
                        {
                            TryType.TRY => allTry[tryBlock].nestedTrysInTry,
                            TryType.CATCH => allTry[tryBlock].nestedTrysInCatch,
                            TryType.FINALLY => allTry[tryBlock].nestedTrysInFinally,
                            _ => throw new ArgumentException($"Invalid {nameof(tryType)} {tryType}"),
                        };
                        BasicBlock nestedTryBlock = currentBlock.nextBlock!;
                        handledCoverage.Add(allTry[nestedTryBlock]);
                        // Recursive calls can enter the same static TRY again. Its
                        // region is already being analyzed; do not grow the context indefinitely.
                        if (tryStack.Any(frame => frame.tryBlock == nestedTryBlock))
                            return currentBlock.branchType;
                        tryStack.Push((nestedTryBlock, null, TryType.TRY, true));
                        return CoverSingleTry(nestedTryBlock, tryStack);
                    }
                    if (instruction.OpCode == OpCode.THROW)
                        return UnwindThrow(tryStack);
                    if (instruction.OpCode == OpCode.ENDTRY || instruction.OpCode == OpCode.ENDTRY_L)
                    {
                        while (tryType == TryType.FINALLY && tryStack.Count > 0)
                        {
                            tryStack.Pop();
                            if (tryStack.Count == 0)
                                break;
                            (tryBlock, endFinallyBlock, tryType, continueAfterFinally) = tryStack.Peek();
                        }
                        if (tryStack.Count == 0)
                            return BranchType.OK;
                        if (tryType != TryType.TRY && tryType != TryType.CATCH)
                            throw new BadScriptException("No try stack on ENDTRY");
                        (BasicBlock endingTryBlock, _, TryType endingTryType, _) = tryStack.Pop();  // pop the ending TRY or CATCH
                        if (endingTryType == TryType.TRY && allTry[endingTryBlock].catchBlock != null)
                        {
                            var catchStack = InstructionCoverage.CopyStack(tryStack);
                            catchStack.Push((endingTryBlock, null, TryType.CATCH, true));
                            CoverSingleTry(allTry[endingTryBlock].catchBlock!, catchStack);
                        }
                        int endPointer = ComputeJumpTarget(currentBlock.lastAddr, instruction);
                        contractInBasicBlocks.basicBlocksByStartAddr.TryGetValue(endPointer, out endFinallyBlock);
                        if (allTry[endingTryBlock].finallyBlock != null)
                        {
                            tryStack.Push(new(endingTryBlock, endFinallyBlock, TryType.FINALLY, true));
                            return CoverSingleTry(allTry[endingTryBlock].finallyBlock!, tryStack);
                        }
                        if (endFinallyBlock == null)
                            return BranchType.OK;
                        allTry[endingTryBlock].endingBlocks.Add(endFinallyBlock);
                        return CoverSingleTry(endFinallyBlock, tryStack);
                    }
                    if (instruction.OpCode == OpCode.ENDFINALLY)
                    {
                        if (tryType != TryType.FINALLY)
                            throw new BadScriptException("No finally stack on ENDFINALLY");
                        tryStack.Pop();  // pop the ending FINALLY
                        if (continueAfterFinally)
                        {
                            if (endFinallyBlock != null)
                            {
                                allTry[tryBlock].endingBlocks.Add(endFinallyBlock);
                                return CoverSingleTry(endFinallyBlock, tryStack);
                            }
                            return BranchType.OK;
                        }
                        return UnwindThrow(tryStack);
                    }
                }
                if (unconditionalJump.Contains(instruction.OpCode))
                {
                    int target = ComputeJumpTarget(currentBlock.lastAddr, instruction);
                    BasicBlock targetBlock = contractInBasicBlocks.basicBlocksByStartAddr[target];
                    return CoverSingleTry(targetBlock, tryStack);
                }
                if (conditionalJump.Contains(instruction.OpCode) || conditionalJump_L.Contains(instruction.OpCode))
                {
                    BranchType noJump = CoverSingleTry(currentBlock.nextBlock!, tryStack);
                    int target = ComputeJumpTarget(currentBlock.lastAddr, instruction);
                    BasicBlock targetBlock = contractInBasicBlocks.basicBlocksByStartAddr[target];
                    BranchType jump = CoverSingleTry(targetBlock, tryStack);
                    if (noJump == BranchType.OK || jump == BranchType.OK)
                        return BranchType.OK;
                    if (noJump == BranchType.ABORT && jump == BranchType.ABORT)
                        return BranchType.ABORT;
                    if (noJump == BranchType.THROW || jump == BranchType.THROW)  // THROW, ABORT => THROW
                        return BranchType.THROW;
                }
                currentBlock = currentBlock.nextBlock!;
            }
        }
    }
}
