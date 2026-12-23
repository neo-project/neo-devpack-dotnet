// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_UnsignedRightShift.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_UnsignedRightShift
{
    private const string Source = """
        using Neo.SmartContract.Framework;

        public class Holder
        {
            public int Value;
        }

        public struct Bits
        {
            public int Raw;
            public Bits(int raw) { Raw = raw; }
            public static Bits operator >>>(Bits value, int count) => new Bits(value.Raw >>> count);
        }

        public struct ImplicitInt
        {
            public int Value;
            public ImplicitInt(int value) { Value = value; }
            public static implicit operator int(ImplicitInt value) => value.Value;
        }

        public struct ImplicitNullableInt
        {
            public bool HasValue;
            public int Value;
            public ImplicitNullableInt(bool hasValue, int value) { HasValue = hasValue; Value = value; }
            public static implicit operator int?(ImplicitNullableInt value) => value.HasValue ? value.Value : null;
        }

        public class Contract : SmartContract
        {
            public static int IntShift(int x, int count) => x >>> count;
            public static int IntConstOne(int x) => x >>> 1;
            public static int IntConstZero(int x) => x >>> 0;
            public static int IntCompoundChecked(int x, int count) { checked { x >>>= count; } return x; }

            public static long LongShift(long x, int count) => x >>> count;
            public static long LongCompound(long x, int count) { x >>>= count; return x; }

            public static uint UIntShift(uint x, int count) => x >>> count;
            public static ulong ULongShift(ulong x, int count) => x >>> count;

            public static int SByteBinary(sbyte x, int count) => x >>> count;
            public static sbyte SByteCompoundChecked(sbyte x, int count) { checked { x >>>= count; } return x; }
            public static sbyte SByteCompoundUnchecked(sbyte x, int count) { unchecked { x >>>= count; } return x; }

            public static short ShortCompoundChecked(short x, int count) { checked { x >>>= count; } return x; }
            public static byte ByteCompoundChecked(byte x, int count) { checked { x >>>= count; } return x; }

            public static int? LiftedInt(int? x, int? count) => x >>> count;
            public static short? LiftedShortCompoundChecked(short? x, int? count) { checked { x >>>= count; } return x; }

            public static int? NullConditionalCompound(bool present, int initial, int count)
            {
                Holder? holder = present ? new Holder { Value = initial } : null;
                holder?.Value >>>= count;
                return holder?.Value;
            }

            public static int UserDefinedShift(int raw, int count)
            {
                Bits bits = new(raw);
                bits >>>= count;
                return bits.Raw;
            }

            public static int ImplicitConvertedShift(int raw, int count)
            {
                ImplicitInt wrapped = new(raw);
                return wrapped >>> count;
            }

            public static int? RightNullUnsignedShift(int x) => x >>> null;
            public static int? RightNullRightShift(int x) => x >> null;
            public static int? RightNullLeftShift(int x) => x << null;
            public static int? LeftNullUnsignedShift(int count) => ((int?)null) >>> count;
            public static int? LeftDefaultUnsignedShift(int count) => default(int?) >>> count;
            public static int? RightParenNullUnsignedShift(int x) => x >>> (null);
            public static long? LongRightNullUnsignedShift(long x) => x >>> null;
            public static uint? UIntRightNullUnsignedShift(uint x) => x >>> null;

            public static int? ImplicitNullableLeftShift(bool hasValue, int value, int count)
            {
                ImplicitNullableInt wrapped = new(hasValue, value);
                return wrapped >>> count;
            }

            public static int? ImplicitNullableRightShift(int x, bool hasValue, int count)
            {
                ImplicitNullableInt wrapped = new(hasValue, count);
                return x >>> wrapped;
            }

            public static int? ImplicitNullableParenLeftShift(bool hasValue, int value, int count)
            {
                ImplicitNullableInt wrapped = new(hasValue, value);
                return (wrapped) >>> count;
            }

            public static int? ImplicitNullableParenRightShift(int x, bool hasValue, int count)
            {
                ImplicitNullableInt wrapped = new(hasValue, count);
                return x >>> (wrapped);
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void UnsignedRightShiftMatchesClrSemantics(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<UnsignedShiftContract>(context.CreateExecutable(), context.CreateManifest());

        int[] intValues = [0, 1, -1, -8, int.MinValue, int.MaxValue];
        int[] intCounts = [0, 1, 7, 31, 32, 33, -1];
        foreach (int x in intValues)
        {
            Assert.AreEqual((BigInteger)(x >>> 1), contract.IntConstOne(x));
            Assert.AreEqual((BigInteger)(x >>> 0), contract.IntConstZero(x));
            foreach (int count in intCounts)
            {
                int expected = x >>> count;
                Assert.AreEqual((BigInteger)expected, contract.IntShift(x, count));
                int compound = x;
                checked { compound >>>= count; }
                Assert.AreEqual((BigInteger)compound, contract.IntCompoundChecked(x, count));
            }
        }

        long[] longValues = [0L, 1L, -1L, -16L, long.MinValue, long.MaxValue];
        int[] longCounts = [0, 1, 31, 32, 63, 64, 65, -1];
        foreach (long x in longValues)
        {
            foreach (int count in longCounts)
            {
                Assert.AreEqual((BigInteger)(x >>> count), contract.LongShift(x, count));
                long compound = x;
                compound >>>= count;
                Assert.AreEqual((BigInteger)compound, contract.LongCompound(x, count));
            }
        }

        Assert.AreEqual((BigInteger)(uint.MaxValue >>> 33), contract.UIntShift(uint.MaxValue, 33));
        Assert.AreEqual((BigInteger)(ulong.MaxValue >>> 65), contract.ULongShift(ulong.MaxValue, 65));

        sbyte negByte = -1;
        Assert.AreEqual((BigInteger)(negByte >>> 1), contract.SByteBinary(negByte, 1));
        Assert.AreEqual((BigInteger)(negByte >>> 0), contract.SByteBinary(negByte, 0));
        Assert.AreEqual((BigInteger)(-1), contract.SByteCompoundChecked(-1, 0));
        Assert.AreEqual((BigInteger)(-1), contract.SByteCompoundChecked(-1, 32));
        Assert.AreEqual((BigInteger)127, contract.SByteCompoundChecked(-1, 25));
        Assert.AreEqual((BigInteger)(-1), contract.SByteCompoundUnchecked(-1, 1));
        Assert.ThrowsExactly<TestException>(() => contract.SByteCompoundChecked(-1, 1));
        Assert.ThrowsExactly<TestException>(() => contract.ShortCompoundChecked(-1, 1));
        Assert.AreEqual((BigInteger)127, contract.ByteCompoundChecked(255, 1));

        Assert.AreEqual((BigInteger)int.MaxValue, contract.LiftedInt(-1, 33));
        Assert.AreEqual((BigInteger)(-1), contract.LiftedInt(-1, 32));
        Assert.IsNull(contract.LiftedInt(null, 1));
        Assert.IsNull(contract.LiftedInt(-1, null));

        Assert.AreEqual((BigInteger)32767, contract.LiftedShortCompoundChecked(-1, 17));
        Assert.IsNull(contract.LiftedShortCompoundChecked(null, 1));
        Assert.IsNull(contract.LiftedShortCompoundChecked(-1, null));
        Assert.ThrowsExactly<TestException>(() => contract.LiftedShortCompoundChecked(-1, 1));

        Assert.AreEqual((BigInteger)int.MaxValue, contract.NullConditionalCompound(true, -1, 1));
        Assert.IsNull(contract.NullConditionalCompound(false, -1, 1));
        Assert.AreEqual((BigInteger)int.MaxValue, contract.UserDefinedShift(-1, 1));
        Assert.AreEqual((BigInteger)int.MaxValue, contract.ImplicitConvertedShift(-1, 1));
        Assert.AreEqual((BigInteger)(-1), contract.ImplicitConvertedShift(-1, 0));

        Assert.IsNull(contract.RightNullUnsignedShift(-1));
        Assert.IsNull(contract.RightNullRightShift(-1));
        Assert.IsNull(contract.RightNullLeftShift(1));
        Assert.IsNull(contract.LeftNullUnsignedShift(1));
        Assert.IsNull(contract.LeftDefaultUnsignedShift(1));
        Assert.IsNull(contract.RightParenNullUnsignedShift(-1));
        Assert.IsNull(contract.LongRightNullUnsignedShift(-1));
        Assert.IsNull(contract.UIntRightNullUnsignedShift(uint.MaxValue));

        Assert.IsNull(contract.ImplicitNullableLeftShift(false, -1, 1));
        Assert.AreEqual((BigInteger)int.MaxValue, contract.ImplicitNullableLeftShift(true, -1, 1));
        Assert.AreEqual((BigInteger)(-1), contract.ImplicitNullableLeftShift(true, -1, 0));
        Assert.IsNull(contract.ImplicitNullableRightShift(-1, false, 1));
        Assert.AreEqual((BigInteger)int.MaxValue, contract.ImplicitNullableRightShift(-1, true, 1));
        Assert.IsNull(contract.ImplicitNullableParenLeftShift(false, -1, 1));
        Assert.AreEqual((BigInteger)int.MaxValue, contract.ImplicitNullableParenLeftShift(true, -1, 1));
        Assert.IsNull(contract.ImplicitNullableParenRightShift(-1, false, 1));
        Assert.AreEqual((BigInteger)int.MaxValue, contract.ImplicitNullableParenRightShift(-1, true, 1));
    }

    [TestMethod]
    public void BigIntegerUnsignedRightShiftReportsSyntaxNotSupported()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class Contract : SmartContract
            {
                public static BigInteger Shift(BigInteger x, int count) => x >>> count;
            }
            """);

        Assert.IsFalse(context.Success);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.SyntaxNotSupported),
            string.Join(Environment.NewLine, context.Diagnostics));
    }

    public abstract class UnsignedShiftContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("intShift")] public abstract BigInteger? IntShift(BigInteger x, BigInteger count);
        [DisplayName("intConstOne")] public abstract BigInteger? IntConstOne(BigInteger x);
        [DisplayName("intConstZero")] public abstract BigInteger? IntConstZero(BigInteger x);
        [DisplayName("intCompoundChecked")] public abstract BigInteger? IntCompoundChecked(BigInteger x, BigInteger count);
        [DisplayName("longShift")] public abstract BigInteger? LongShift(BigInteger x, BigInteger count);
        [DisplayName("longCompound")] public abstract BigInteger? LongCompound(BigInteger x, BigInteger count);
        [DisplayName("uIntShift")] public abstract BigInteger? UIntShift(BigInteger x, BigInteger count);
        [DisplayName("uLongShift")] public abstract BigInteger? ULongShift(BigInteger x, BigInteger count);
        [DisplayName("sByteBinary")] public abstract BigInteger? SByteBinary(BigInteger x, BigInteger count);
        [DisplayName("sByteCompoundChecked")] public abstract BigInteger? SByteCompoundChecked(BigInteger x, BigInteger count);
        [DisplayName("sByteCompoundUnchecked")] public abstract BigInteger? SByteCompoundUnchecked(BigInteger x, BigInteger count);
        [DisplayName("shortCompoundChecked")] public abstract BigInteger? ShortCompoundChecked(BigInteger x, BigInteger count);
        [DisplayName("byteCompoundChecked")] public abstract BigInteger? ByteCompoundChecked(BigInteger x, BigInteger count);
        [DisplayName("liftedInt")] public abstract BigInteger? LiftedInt(BigInteger? x, BigInteger? count);
        [DisplayName("liftedShortCompoundChecked")] public abstract BigInteger? LiftedShortCompoundChecked(BigInteger? x, BigInteger? count);
        [DisplayName("nullConditionalCompound")] public abstract BigInteger? NullConditionalCompound(bool present, BigInteger initial, BigInteger count);
        [DisplayName("userDefinedShift")] public abstract BigInteger? UserDefinedShift(BigInteger raw, BigInteger count);
        [DisplayName("implicitConvertedShift")] public abstract BigInteger? ImplicitConvertedShift(BigInteger raw, BigInteger count);
        [DisplayName("rightNullUnsignedShift")] public abstract BigInteger? RightNullUnsignedShift(BigInteger x);
        [DisplayName("rightNullRightShift")] public abstract BigInteger? RightNullRightShift(BigInteger x);
        [DisplayName("rightNullLeftShift")] public abstract BigInteger? RightNullLeftShift(BigInteger x);
        [DisplayName("leftNullUnsignedShift")] public abstract BigInteger? LeftNullUnsignedShift(BigInteger count);
        [DisplayName("leftDefaultUnsignedShift")] public abstract BigInteger? LeftDefaultUnsignedShift(BigInteger count);
        [DisplayName("rightParenNullUnsignedShift")] public abstract BigInteger? RightParenNullUnsignedShift(BigInteger x);
        [DisplayName("longRightNullUnsignedShift")] public abstract BigInteger? LongRightNullUnsignedShift(BigInteger x);
        [DisplayName("uIntRightNullUnsignedShift")] public abstract BigInteger? UIntRightNullUnsignedShift(BigInteger x);
        [DisplayName("implicitNullableLeftShift")] public abstract BigInteger? ImplicitNullableLeftShift(bool hasValue, BigInteger value, BigInteger count);
        [DisplayName("implicitNullableRightShift")] public abstract BigInteger? ImplicitNullableRightShift(BigInteger x, bool hasValue, BigInteger count);
        [DisplayName("implicitNullableParenLeftShift")] public abstract BigInteger? ImplicitNullableParenLeftShift(bool hasValue, BigInteger value, BigInteger count);
        [DisplayName("implicitNullableParenRightShift")] public abstract BigInteger? ImplicitNullableParenRightShift(BigInteger x, bool hasValue, BigInteger count);
    }
}
