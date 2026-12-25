// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.Proxies.cs file belongs to the neo project and is free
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

    public abstract class ExtremeSoundnessProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("readInstanceValue")]
        public abstract BigInteger? ReadInstanceValue();

        [DisplayName("readStaticB")]
        public abstract BigInteger? ReadStaticB();

        [DisplayName("checkMapCountAcrossSetItem")]
        public abstract BigInteger? CheckMapCountAcrossSetItem();

        [DisplayName("checkStructEqualityAcrossMutation")]
        public abstract BigInteger? CheckStructEqualityAcrossMutation();

        [DisplayName("checkReversedVtable")]
        public abstract BigInteger? CheckReversedVtable();
    }

    public abstract class GvnLicmProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("copyAndCse")]
        public abstract BigInteger? CopyAndCse(BigInteger a, BigInteger b);

        [DisplayName("repeatedLoopInvariantSize")]
        public abstract BigInteger? RepeatedLoopInvariantSize(object[] items);
    }

    public abstract class SlotColorProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sequentialScopes")]
        public abstract BigInteger? SequentialScopes(BigInteger x);
    }

    public abstract class DevirtInlineProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("runAll")]
        public abstract BigInteger? RunAll(BigInteger n);
    }

    public abstract class TailMergeProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("validateAndCompute")]
        public abstract BigInteger? ValidateAndCompute(BigInteger code, BigInteger x);
    }

    public abstract class OutlineAndHotStaticProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("multiWrap")]
        public abstract BigInteger? MultiWrap(BigInteger a, BigInteger b, BigInteger c);

        [DisplayName("touchHotStatic")]
        public abstract BigInteger? TouchHotStatic(BigInteger delta);
    }

    public abstract class RangeSampleProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sumBoundedLoop")]
        public abstract BigInteger? SumBoundedLoop();

        [DisplayName("sumArrayLengthLoop")]
        public abstract BigInteger? SumArrayLengthLoop(object[] items);

        [DisplayName("maskedArithmetic")]
        public abstract BigInteger? MaskedArithmetic(BigInteger a, BigInteger b);

        [DisplayName("uncheckedExternalIncrement")]
        public abstract BigInteger? UncheckedExternalIncrement(BigInteger x);

        [DisplayName("guardedIncrement")]
        public abstract BigInteger? GuardedIncrement(BigInteger x);

        [DisplayName("branchNarrowingNullAndRanges")]
        public abstract BigInteger? BranchNarrowingNullAndRanges(object? obj, bool flag, BigInteger n);

        [DisplayName("dynamicLoopWidening")]
        public abstract BigInteger? DynamicLoopWidening(BigInteger limit);

        [DisplayName("sqrtAndBoolConvert")]
        public abstract BigInteger? SqrtAndBoolConvert(BigInteger x, bool b);
    }

    public abstract class FoldAndReduceProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("foldEqualBytes")]
        public abstract bool? FoldEqualBytes();

        [DisplayName("foldNotEqualBytes")]
        public abstract bool? FoldNotEqualBytes();

        [DisplayName("foldByteLength")]
        public abstract BigInteger? FoldByteLength();

        [DisplayName("foldShifts")]
        public abstract BigInteger? FoldShifts();

        [DisplayName("shiftOverflowFaults")]
        public abstract BigInteger? ShiftOverflowFaults();

        [DisplayName("shiftNegativeFaults")]
        public abstract BigInteger? ShiftNegativeFaults();

        [DisplayName("strengthReduceUntyped")]
        public abstract BigInteger? StrengthReduceUntyped(BigInteger x);
    }

    public abstract class NoReturnProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("callAbortWithDeadTail")]
        public abstract BigInteger? CallAbortWithDeadTail(bool trigger);

        [DisplayName("catchAlwaysThrow")]
        public abstract BigInteger? CatchAlwaysThrow();

        [DisplayName("multiReturnSwitch")]
        public abstract BigInteger? MultiReturnSwitch(BigInteger x);
    }

    public abstract class PureStaticConstProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("multiply")]
        public abstract BigInteger? Multiply(BigInteger x);

        [DisplayName("getTag")]
        public abstract string? GetTag();
    }

    public abstract class MixedStaticProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("bumpTwice")]
        public abstract BigInteger? BumpTwice();

        [DisplayName("bump")]
        public abstract BigInteger? Bump();

        [DisplayName("bigA")]
        public abstract string? BigA();

        [DisplayName("bigB")]
        public abstract string? BigB();

        [DisplayName("mutateArray")]
        public abstract BigInteger? MutateArray(BigInteger v);
    }

    public abstract class StackBalanceRegressionProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("conditionalEmptyVoid")]
        public abstract BigInteger? ConditionalEmptyVoid(bool createObj);

        [DisplayName("stringBuilderRangeThrow")]
        public abstract string? StringBuilderRangeThrow(string s, BigInteger start, BigInteger length);

        [DisplayName("substringConstLenThrow")]
        public abstract string? SubstringConstLenThrow(string s, BigInteger start);
    }

    public abstract class IteratorAndSignersProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("seedAndCount")]
        public abstract BigInteger? SeedAndCount();

        [DisplayName("signerCount")]
        public abstract BigInteger? SignerCount();
    }

    public abstract class LeafInlineProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("compute")]
        public abstract BigInteger? Compute(BigInteger a, BigInteger b);
    }

    public abstract class IpaProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("runIpa")]
        public abstract BigInteger? RunIpa(BigInteger input);
    }

    public abstract class DepthAndFusionProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("nestedTrySum")]
        public abstract BigInteger? NestedTrySum(bool shouldThrow);

        [DisplayName("nullableLessThan")]
        public abstract bool? NullableLessThan(BigInteger? x);

        [DisplayName("sumTo")]
        public abstract BigInteger? SumTo(BigInteger n);
    }

    public abstract class DeadStoreProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("overwrittenInit")]
        public abstract BigInteger? OverwrittenInit(bool flag, BigInteger a, BigInteger b);

        [DisplayName("visibleInCatch")]
        public abstract BigInteger? VisibleInCatch(bool shouldThrow);
    }

    public abstract class MetadataStructProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("checkDefaultMetadataStructIsNull")]
        public abstract bool? CheckDefaultMetadataStructIsNull();

        [DisplayName("checkNativeIntAndLocalStruct")]
        public abstract BigInteger? CheckNativeIntAndLocalStruct(BigInteger x);
    }

    public abstract class SoundnessProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("checkByteArrayConvert")]
        public abstract bool? CheckByteArrayConvert();

        [DisplayName("checkFinallyClobber")]
        public abstract BigInteger? CheckFinallyClobber(bool earlyReturn);

        [DisplayName("checkTryCatchArgClobber")]
        public abstract BigInteger? CheckTryCatchArgClobber(object v);

        [DisplayName("checkStorageGetNull")]
        public abstract bool? CheckStorageGetNull();
    }

    public abstract class OptimizableProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("runPipeline")]
        public abstract BigInteger? RunPipeline(BigInteger x, bool flag);

        [DisplayName("runInstance")]
        public abstract BigInteger? RunInstance(BigInteger x);
    }

    public abstract class RichSampleProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("formatValidated")]
        public abstract string? FormatValidated(BigInteger n, UInt160 account);

        [DisplayName("addWithInstanceBias")]
        public abstract BigInteger? AddWithInstanceBias(BigInteger x);
    }

    public abstract class DataFlowAuditProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("isNullAfterStringCast")]
        public abstract bool? IsNullAfterStringCast(object? x);

        [DisplayName("missingStorageReadIsNull")]
        public abstract bool? MissingStorageReadIsNull();

        [DisplayName("emptyIfTakenEqualsFallthrough")]
        public abstract BigInteger? EmptyIfTakenEqualsFallthrough(BigInteger x);

        [DisplayName("dynamicCastAndByteIndex")]
        public abstract BigInteger? DynamicCastAndByteIndex(object v, byte[] bytes);

        [DisplayName("callRollAndReverseN")]
        public abstract BigInteger? CallRollAndReverseN(BigInteger x);
    }

    public abstract class AdvancedAuditProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("runCombined")]
        public abstract BigInteger? RunCombined(BigInteger code, BigInteger x);
    }

    public abstract class NestedFinallyDivisionProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("m")]
        public abstract BigInteger? M(BigInteger x, BigInteger y);

        [DisplayName("inlineTwice")]
        public abstract BigInteger? InlineTwice(BigInteger x, BigInteger y);

        [DisplayName("inlineLoop")]
        public abstract BigInteger? InlineLoop(BigInteger x, BigInteger y, BigInteger n);

        [DisplayName("inlineExpr")]
        public abstract BigInteger? InlineExpr(BigInteger x, BigInteger y);
    }

    public abstract class LoopHashProxy(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("hash")]
        public abstract BigInteger? ComputeHash(BigInteger n);
    }
}
