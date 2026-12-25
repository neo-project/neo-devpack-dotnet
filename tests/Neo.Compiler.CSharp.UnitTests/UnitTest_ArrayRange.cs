// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ArrayRange.cs file belongs to the neo project and is free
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
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using VMArray = Neo.VM.Types.Array;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ArrayRange
{
    private const string ContractSource = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Services;
        using System;
        using System.ComponentModel;

        public struct Point
        {
            public int X;
            public int Y;
        }

        public struct Segment
        {
            public Point Start;
            public Point End;
        }

        public class Item
        {
            public int Value;
        }

        public class Contract : SmartContract
        {
            [DisplayName("sliceIntsMiddle")]
            [Safe]
            public static int[] SliceIntsMiddle(int[] values) => values[1..3];

            [DisplayName("sliceIntsPrefix")]
            public static int[] SliceIntsPrefix(int[] values) => values[..2];

            [DisplayName("sliceIntsSuffix")]
            public static int[] SliceIntsSuffix(int[] values) => values[2..];

            [DisplayName("sliceIntsFull")]
            public static int[] SliceIntsFull(int[] values) => values[..];

            [DisplayName("sliceIntsFromEndSuffix")]
            public static int[] SliceIntsFromEndSuffix(int[] values) => values[^2..];

            [DisplayName("sliceIntsFromEndPrefix")]
            public static int[] SliceIntsFromEndPrefix(int[] values) => values[..^1];

            [DisplayName("sliceIntsMixed")]
            public static int[] SliceIntsMixed(int[] values) => values[1..^1];

            [DisplayName("sliceIntsBothFromEnd")]
            public static int[] SliceIntsBothFromEnd(int[] values) => values[^3..^1];

            [DisplayName("sliceIntsEmpty")]
            public static int[] SliceIntsEmpty(int[] values) => values[2..2];

            [DisplayName("sliceEmptyArray")]
            public static int[] SliceEmptyArray()
            {
                int[] empty = new int[0];
                return empty[..];
            }

            [DisplayName("sliceEmptyArrayZeroZero")]
            public static int[] SliceEmptyArrayZeroZero()
            {
                int[] empty = new int[0];
                return empty[0..0];
            }

            [DisplayName("sliceIntsRuntime")]
            public static int[] SliceIntsRuntime(int[] values, int start, int end) => values[start..end];

            [DisplayName("sliceIntsRuntimeFromEnd")]
            public static int[] SliceIntsRuntimeFromEnd(int[] values, int fromStart, int fromEnd) => values[fromStart..^fromEnd];

            [DisplayName("sliceIntsRuntimeStartOnly")]
            public static int[] SliceIntsRuntimeStartOnly(int[] values, int start) => values[start..];

            [DisplayName("sliceIntsRuntimeEndOnly")]
            public static int[] SliceIntsRuntimeEndOnly(int[] values, int end) => values[..end];

            [DisplayName("sliceIntsRuntimeFromEndStartOnly")]
            public static int[] SliceIntsRuntimeFromEndStartOnly(int[] values, int fromEnd) => values[^fromEnd..];

            [DisplayName("sliceIntsRuntimeFromEndEndOnly")]
            public static int[] SliceIntsRuntimeFromEndEndOnly(int[] values, int fromEnd) => values[..^fromEnd];

            [DisplayName("sliceStrings")]
            public static string[] SliceStrings(string[] values) => values[..^1];

            [DisplayName("sliceBools")]
            public static bool[] SliceBools(bool[] values) => values[1..^1];

            [DisplayName("fullSliceIsIndependentCopy")]
            public static int FullSliceIsIndependentCopy()
            {
                int[] original = { 10, 20, 30 };
                int[] copy = original[..];
                copy[0] = 999;
                return original[0] * 1000 + copy[0];
            }

            [DisplayName("structSliceValueSemantics")]
            public static int StructSliceValueSemantics()
            {
                Point[] original =
                {
                    new Point { X = 1, Y = 2 },
                    new Point { X = 3, Y = 4 },
                    new Point { X = 5, Y = 6 }
                };
                Point[] slice = original[1..];
                slice[0].X = 99;
                slice[1].Y = 88;
                return original[1].X * 1000 + original[2].Y * 100 + slice[0].X;
            }

            [DisplayName("nestedStructSliceValueSemantics")]
            public static int NestedStructSliceValueSemantics()
            {
                Segment[] original =
                {
                    new Segment { Start = new Point { X = 1, Y = 2 }, End = new Point { X = 3, Y = 4 } },
                    new Segment { Start = new Point { X = 5, Y = 6 }, End = new Point { X = 7, Y = 8 } }
                };
                Segment[] slice = original[1..2];
                slice[0].Start.X = 77;
                return original[1].Start.X * 100 + slice[0].Start.X;
            }

            [DisplayName("nullableStructSliceValueSemantics")]
            public static int NullableStructSliceValueSemantics()
            {
                Point?[] original =
                {
                    null,
                    new Point { X = 11, Y = 22 },
                    null
                };
                Point?[] slice = original[0..2];
                if (slice[0] is not null) return -1;
                Point copy = slice[1]!.Value;
                copy.X = 55;
                slice[1] = copy;
                return original[1]!.Value.X * 100 + slice[1]!.Value.X;
            }

            [DisplayName("referenceClassSliceSemantics")]
            public static int ReferenceClassSliceSemantics()
            {
                Item[] original =
                {
                    new Item { Value = 10 },
                    new Item { Value = 20 },
                    new Item { Value = 30 }
                };
                Item[] slice = original[1..3];
                // Mutating object through slice is visible in original
                slice[0].Value = 42;
                // Reassigning slice slot does not affect original
                slice[1] = new Item { Value = 99 };
                return original[1].Value * 10000 + original[2].Value * 100 + slice[1].Value;
            }

            [DisplayName("jaggedArraySlice")]
            public static int JaggedArraySlice()
            {
                int[][] original =
                {
                    new[] { 1, 2 },
                    new[] { 3, 4, 5 },
                    new[] { 6, 7, 8, 9 }
                };
                int[][] slice = original[1..3];
                int[] innerSlice = slice[1][1..^1];
                // Mutating inner array element is visible through original
                slice[0][0] = 33;
                // Reassigning outer slice slot does not mutate original
                slice[1] = new[] { 99 };
                return original[1][0] * 10000 + original[2][0] * 1000 + innerSlice[0] * 10 + innerSlice[1];
            }

            [DisplayName("genericArraySlice")]
            public static int GenericArraySlice()
            {
                int[] intSlice = GenericSlice(new[] { 10, 20, 30, 40 });
                byte[] byteSlice = GenericSlice(new byte[] { 1, 2, 3, 4 });
                Point[] pts = { new Point { X = 1, Y = 2 }, new Point { X = 3, Y = 4 }, new Point { X = 5, Y = 6 } };
                Point[] ptSlice = GenericSlice(pts);
                ptSlice[0].X = 77;
                return intSlice[0] * 1000 + byteSlice[0] * 100 + pts[1].X * 10 + byteSlice.Length;
            }

            private static T[] GenericSlice<T>(T[] values) => values[1..3];

            [DisplayName("conditionalArraySlice")]
            public static int ConditionalArraySlice(bool isNull)
            {
                int[]? values = isNull ? null : new[] { 10, 20, 30, 40 };
                int[]? slice = values?[GetStart()..GetEnd()];
                return slice is null ? -1 : slice[0] * 100 + slice[1];
            }

            [DisplayName("evaluationOrder")]
            public static int EvaluationOrder()
            {
                int[] slice = GetReceiver()[GetStart()..GetEnd()];
                return slice.Length;
            }

            [DisplayName("evaluationOrderFromEnd")]
            public static int EvaluationOrderFromEnd()
            {
                int[] slice = GetReceiver()[^GetStart()..GetEnd()];
                return slice.Length;
            }

            [DisplayName("nullReceiverEvaluatesEndpoints")]
            public static void NullReceiverEvaluatesEndpoints()
            {
                int[]? receiver = null;
                _ = receiver![^GetStart()..GetEnd()];
            }

            [DisplayName("negativeStartSkipsEnd")]
            public static void NegativeStartSkipsEnd()
            {
                _ = GetReceiver()[GetNegative()..GetEnd()];
            }

            [DisplayName("negativeFromEndStopsAfterEnd")]
            public static void NegativeFromEndStopsAfterEnd()
            {
                _ = GetReceiver()[GetStart()..^GetNegative()];
            }

            [DisplayName("conditionalAndSwitchEndpoints")]
            public static int ConditionalAndSwitchEndpoints(bool flag, int mode)
            {
                int[] values = { 10, 20, 30, 40, 50 };
                int[] a = values[1..(flag ? ^1 : 3)];
                int[] b = values[(mode switch { 0 => ^2, _ => 1 })..^1];
                return a.Length * 100 + a[0] + b.Length;
            }

            [DisplayName("tryCatchBounds")]
            public static int TryCatchBounds(int[] values, int start, int end)
            {
                try
                {
                    return 100 + values[start..end].Length;
                }
                catch
                {
                    return -1;
                }
            }

            [DisplayName("tryCatchFromEndStart")]
            public static int TryCatchFromEndStart(int[] values, int fromEnd)
            {
                try
                {
                    return values[^fromEnd..].Length;
                }
                catch
                {
                    return -1;
                }
            }

            [DisplayName("tryCatchFromEndEnd")]
            public static int TryCatchFromEndEnd(int[] values, int fromEnd)
            {
                try
                {
                    return values[..^fromEnd].Length;
                }
                catch
                {
                    return -1;
                }
            }

            [DisplayName("tryCatchNullReceiver")]
            public static int TryCatchNullReceiver()
            {
                int[]? values = null;
                try
                {
                    return values![..].Length;
                }
                catch
                {
                    return -99;
                }
            }

            [DisplayName("nestedRangeInEndpoint")]
            public static int NestedRangeInEndpoint()
            {
                int[] indices = { 0, 1, 3, 4 };
                int[] values = { 10, 20, 30, 40, 50 };
                int[] slice = values[indices[1..3][0]..indices[1..3][1]];
                return slice[0] * 100 + slice[1];
            }

            [DisplayName("parenthesizedIntRange")]
            public static int ParenthesizedIntRange(int[] values) => values[(1..3)][0] * 100 + values[((1..3))][1];

            [DisplayName("parenthesizedByteRange")]
            public static byte[] ParenthesizedByteRange(byte[] values) => values[(1..^1)];

            [DisplayName("parenthesizedStringRange")]
            public static string ParenthesizedStringRange(string value) => value[(1..^1)];

            [DisplayName("parenthesizedConstantStringRange")]
            public static string ParenthesizedConstantStringRange() => "abcdef"[(1..4)];

            [DisplayName("parenthesizedConditionalRange")]
            public static int ParenthesizedConditionalRange(bool isNull)
            {
                int[]? values = isNull ? null : new[] { 10, 20, 30, 40 };
                int[]? slice = values?[(1..3)];
                return slice is null ? -1 : slice[0] * 100 + slice[1];
            }

            private static int[] GetReceiver()
            {
                Runtime.Log("receiver");
                return new[] { 10, 20, 30, 40, 50 };
            }

            private static int GetStart()
            {
                Runtime.Log("start");
                return 1;
            }

            private static int GetEnd()
            {
                Runtime.Log("end");
                return 4;
            }

            private static int GetNegative()
            {
                Runtime.Log("negative");
                return -1;
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ArrayRangeSlicing_ExecutesCorrectlyAcrossOptimizationLevels(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(ContractSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ArrayRangeContract>(context.CreateExecutable(), context.CreateManifest());
        var logs = new Queue<string>();
        contract.OnRuntimeLog += (_, log) => logs.Enqueue(log);

        var ints = new object[] { 10, 20, 30, 40, 50 };

        // All range forms on int[]
        CollectionAssert.AreEqual(new BigInteger[] { 20, 30 }, ToInts(contract.SliceIntsMiddle(ints)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 10, 20 }, ToInts(contract.SliceIntsPrefix(ints)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 30, 40, 50 }, ToInts(contract.SliceIntsSuffix(ints)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 10, 20, 30, 40, 50 }, ToInts(contract.SliceIntsFull(ints)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 40, 50 }, ToInts(contract.SliceIntsFromEndSuffix(ints)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 10, 20, 30, 40 }, ToInts(contract.SliceIntsFromEndPrefix(ints)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 20, 30, 40 }, ToInts(contract.SliceIntsMixed(ints)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 30, 40 }, ToInts(contract.SliceIntsBothFromEnd(ints)), optimization.ToString());
        CollectionAssert.AreEqual(Array.Empty<BigInteger>(), ToInts(contract.SliceIntsEmpty(ints)), optimization.ToString());
        CollectionAssert.AreEqual(Array.Empty<BigInteger>(), ToInts(contract.SliceEmptyArray()), optimization.ToString());
        CollectionAssert.AreEqual(Array.Empty<BigInteger>(), ToInts(contract.SliceEmptyArrayZeroZero()), optimization.ToString());

        // Runtime start/end variables
        CollectionAssert.AreEqual(new BigInteger[] { 20, 30, 40 }, ToInts(contract.SliceIntsRuntime(ints, 1, 4)), optimization.ToString());
        CollectionAssert.AreEqual(Array.Empty<BigInteger>(), ToInts(contract.SliceIntsRuntime(ints, 5, 5)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 20, 30 }, ToInts(contract.SliceIntsRuntimeFromEnd(ints, 1, 2)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 40, 50 }, ToInts(contract.SliceIntsRuntimeStartOnly(ints, 3)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 10, 20, 30 }, ToInts(contract.SliceIntsRuntimeEndOnly(ints, 3)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 30, 40, 50 }, ToInts(contract.SliceIntsRuntimeFromEndStartOnly(ints, 3)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 10, 20 }, ToInts(contract.SliceIntsRuntimeFromEndEndOnly(ints, 3)), optimization.ToString());
        CollectionAssert.AreEqual(Array.Empty<BigInteger>(), ToInts(contract.SliceIntsRuntimeFromEndStartOnly(ints, 0)), optimization.ToString());
        CollectionAssert.AreEqual(new BigInteger[] { 10, 20, 30, 40, 50 }, ToInts(contract.SliceIntsRuntimeFromEndEndOnly(ints, 0)), optimization.ToString());

        // string[] and bool[]
        CollectionAssert.AreEqual(
            new[] { "a", "b", "c" },
            ToStrings(contract.SliceStrings(new object[] { "a", "b", "c", "d" })),
            optimization.ToString());
        CollectionAssert.AreEqual(
            new[] { true, false },
            ToBools(contract.SliceBools(new object[] { false, true, false, true })),
            optimization.ToString());

        // Full copy independence, struct value semantics, nested struct, nullable struct, reference class, jagged, generic
        Assert.AreEqual(new BigInteger(10999), contract.FullSliceIsIndependentCopy(), optimization.ToString());
        Assert.AreEqual(new BigInteger(3699), contract.StructSliceValueSemantics(), optimization.ToString());
        Assert.AreEqual(new BigInteger(577), contract.NestedStructSliceValueSemantics(), optimization.ToString());
        Assert.AreEqual(new BigInteger(1155), contract.NullableStructSliceValueSemantics(), optimization.ToString());
        Assert.AreEqual(new BigInteger(423099), contract.ReferenceClassSliceSemantics(), optimization.ToString());
        Assert.AreEqual(new BigInteger(336078), contract.JaggedArraySlice(), optimization.ToString());
        Assert.AreEqual(new BigInteger(20232), contract.GenericArraySlice(), optimization.ToString());
        Assert.AreEqual(new BigInteger(2030), contract.NestedRangeInEndpoint(), optimization.ToString());

        // Parenthesized ranges
        Assert.AreEqual(new BigInteger(2030), contract.ParenthesizedIntRange(ints), optimization.ToString());
        CollectionAssert.AreEqual(new byte[] { 2, 3 }, contract.ParenthesizedByteRange(new byte[] { 1, 2, 3, 4 }), optimization.ToString());
        Assert.AreEqual("bcd", contract.ParenthesizedStringRange("abcde"), optimization.ToString());
        Assert.AreEqual("bcd", contract.ParenthesizedConstantStringRange(), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.ParenthesizedConditionalRange(true), optimization.ToString());
        Assert.AreEqual(new BigInteger(2030), contract.ParenthesizedConditionalRange(false), optimization.ToString());

        // Conditional/switch endpoints
        Assert.AreEqual(new BigInteger(321), contract.ConditionalAndSwitchEndpoints(true, 0), optimization.ToString());
        Assert.AreEqual(new BigInteger(223), contract.ConditionalAndSwitchEndpoints(false, 1), optimization.ToString());

        // Null-conditional range access
        logs.Clear();
        Assert.AreEqual(new BigInteger(-1), contract.ConditionalArraySlice(true), optimization.ToString());
        Assert.AreEqual(0, logs.Count, optimization.ToString());
        Assert.AreEqual(new BigInteger(2030), contract.ConditionalArraySlice(false), optimization.ToString());
        AssertLogs(logs, optimization, "start", "end");

        // Evaluation order
        logs.Clear();
        Assert.AreEqual(new BigInteger(3), contract.EvaluationOrder(), optimization.ToString());
        AssertLogs(logs, optimization, "receiver", "start", "end");

        logs.Clear();
        Assert.AreEqual(new BigInteger(0), contract.EvaluationOrderFromEnd(), optimization.ToString());
        AssertLogs(logs, optimization, "receiver", "start", "end");

        logs.Clear();
        Assert.ThrowsExactly<TestException>(() => contract.NullReceiverEvaluatesEndpoints(), optimization.ToString());
        AssertLogs(logs, optimization, "start", "end");

        logs.Clear();
        Assert.ThrowsExactly<TestException>(() => contract.NegativeStartSkipsEnd(), optimization.ToString());
        AssertLogs(logs, optimization, "receiver", "negative");

        logs.Clear();
        Assert.ThrowsExactly<TestException>(() => contract.NegativeFromEndStopsAfterEnd(), optimization.ToString());
        AssertLogs(logs, optimization, "receiver", "start", "negative");

        // Out-of-bounds and null receiver caught by try/catch
        Assert.AreEqual(new BigInteger(102), contract.TryCatchBounds(ints, 1, 3), optimization.ToString());
        Assert.AreEqual(new BigInteger(100), contract.TryCatchBounds(ints, 5, 5), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchBounds(ints, -1, 2), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchBounds(ints, 0, -1), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchBounds(ints, 3, 2), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchBounds(ints, 0, 6), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchBounds(ints, 6, 7), optimization.ToString());
        Assert.AreEqual(new BigInteger(2), contract.TryCatchFromEndStart(ints, 2), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchFromEndStart(ints, 6), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchFromEndStart(ints, -1), optimization.ToString());
        Assert.AreEqual(new BigInteger(3), contract.TryCatchFromEndEnd(ints, 2), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchFromEndEnd(ints, 6), optimization.ToString());
        Assert.AreEqual(new BigInteger(-1), contract.TryCatchFromEndEnd(ints, -1), optimization.ToString());
        Assert.AreEqual(new BigInteger(-99), contract.TryCatchNullReceiver(), optimization.ToString());
    }

    private static BigInteger[] ToInts(VMArray? array)
    {
        Assert.IsNotNull(array);
        return array.Select(item => item.GetInteger()).ToArray();
    }

    private static string[] ToStrings(VMArray? array)
    {
        Assert.IsNotNull(array);
        return array.Select(item => item.GetString()!).ToArray();
    }

    private static bool[] ToBools(VMArray? array)
    {
        Assert.IsNotNull(array);
        return array.Select(item => item.GetBoolean()).ToArray();
    }

    private static void AssertLogs(Queue<string> logs, CompilationOptions.OptimizationType optimization, params string[] expected)
    {
        Assert.AreEqual(expected.Length, logs.Count, $"{optimization}: log count mismatch");
        foreach (string item in expected)
            Assert.AreEqual(item, logs.Dequeue(), optimization.ToString());
    }

    public abstract class ArrayRangeContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sliceIntsMiddle")]
        public abstract VMArray? SliceIntsMiddle(object[] values);

        [DisplayName("sliceIntsPrefix")]
        public abstract VMArray? SliceIntsPrefix(object[] values);

        [DisplayName("sliceIntsSuffix")]
        public abstract VMArray? SliceIntsSuffix(object[] values);

        [DisplayName("sliceIntsFull")]
        public abstract VMArray? SliceIntsFull(object[] values);

        [DisplayName("sliceIntsFromEndSuffix")]
        public abstract VMArray? SliceIntsFromEndSuffix(object[] values);

        [DisplayName("sliceIntsFromEndPrefix")]
        public abstract VMArray? SliceIntsFromEndPrefix(object[] values);

        [DisplayName("sliceIntsMixed")]
        public abstract VMArray? SliceIntsMixed(object[] values);

        [DisplayName("sliceIntsBothFromEnd")]
        public abstract VMArray? SliceIntsBothFromEnd(object[] values);

        [DisplayName("sliceIntsEmpty")]
        public abstract VMArray? SliceIntsEmpty(object[] values);

        [DisplayName("sliceEmptyArray")]
        public abstract VMArray? SliceEmptyArray();

        [DisplayName("sliceEmptyArrayZeroZero")]
        public abstract VMArray? SliceEmptyArrayZeroZero();

        [DisplayName("sliceIntsRuntime")]
        public abstract VMArray? SliceIntsRuntime(object[] values, BigInteger start, BigInteger end);

        [DisplayName("sliceIntsRuntimeFromEnd")]
        public abstract VMArray? SliceIntsRuntimeFromEnd(object[] values, BigInteger fromStart, BigInteger fromEnd);

        [DisplayName("sliceIntsRuntimeStartOnly")]
        public abstract VMArray? SliceIntsRuntimeStartOnly(object[] values, BigInteger start);

        [DisplayName("sliceIntsRuntimeEndOnly")]
        public abstract VMArray? SliceIntsRuntimeEndOnly(object[] values, BigInteger end);

        [DisplayName("sliceIntsRuntimeFromEndStartOnly")]
        public abstract VMArray? SliceIntsRuntimeFromEndStartOnly(object[] values, BigInteger fromEnd);

        [DisplayName("sliceIntsRuntimeFromEndEndOnly")]
        public abstract VMArray? SliceIntsRuntimeFromEndEndOnly(object[] values, BigInteger fromEnd);

        [DisplayName("sliceStrings")]
        public abstract VMArray? SliceStrings(object[] values);

        [DisplayName("sliceBools")]
        public abstract VMArray? SliceBools(object[] values);

        [DisplayName("fullSliceIsIndependentCopy")]
        public abstract BigInteger? FullSliceIsIndependentCopy();

        [DisplayName("structSliceValueSemantics")]
        public abstract BigInteger? StructSliceValueSemantics();

        [DisplayName("nestedStructSliceValueSemantics")]
        public abstract BigInteger? NestedStructSliceValueSemantics();

        [DisplayName("nullableStructSliceValueSemantics")]
        public abstract BigInteger? NullableStructSliceValueSemantics();

        [DisplayName("referenceClassSliceSemantics")]
        public abstract BigInteger? ReferenceClassSliceSemantics();

        [DisplayName("jaggedArraySlice")]
        public abstract BigInteger? JaggedArraySlice();

        [DisplayName("genericArraySlice")]
        public abstract BigInteger? GenericArraySlice();

        [DisplayName("conditionalArraySlice")]
        public abstract BigInteger? ConditionalArraySlice(bool isNull);

        [DisplayName("evaluationOrder")]
        public abstract BigInteger? EvaluationOrder();

        [DisplayName("evaluationOrderFromEnd")]
        public abstract BigInteger? EvaluationOrderFromEnd();

        [DisplayName("nullReceiverEvaluatesEndpoints")]
        public abstract void NullReceiverEvaluatesEndpoints();

        [DisplayName("negativeStartSkipsEnd")]
        public abstract void NegativeStartSkipsEnd();

        [DisplayName("negativeFromEndStopsAfterEnd")]
        public abstract void NegativeFromEndStopsAfterEnd();

        [DisplayName("conditionalAndSwitchEndpoints")]
        public abstract BigInteger? ConditionalAndSwitchEndpoints(bool flag, BigInteger mode);

        [DisplayName("tryCatchBounds")]
        public abstract BigInteger? TryCatchBounds(object[] values, BigInteger start, BigInteger end);

        [DisplayName("tryCatchFromEndStart")]
        public abstract BigInteger? TryCatchFromEndStart(object[] values, BigInteger fromEnd);

        [DisplayName("tryCatchFromEndEnd")]
        public abstract BigInteger? TryCatchFromEndEnd(object[] values, BigInteger fromEnd);

        [DisplayName("tryCatchNullReceiver")]
        public abstract BigInteger? TryCatchNullReceiver();

        [DisplayName("nestedRangeInEndpoint")]
        public abstract BigInteger? NestedRangeInEndpoint();

        [DisplayName("parenthesizedIntRange")]
        public abstract BigInteger? ParenthesizedIntRange(object[] values);

        [DisplayName("parenthesizedByteRange")]
        public abstract byte[]? ParenthesizedByteRange(byte[] values);

        [DisplayName("parenthesizedStringRange")]
        public abstract string? ParenthesizedStringRange(string value);

        [DisplayName("parenthesizedConstantStringRange")]
        public abstract string? ParenthesizedConstantStringRange();

        [DisplayName("parenthesizedConditionalRange")]
        public abstract BigInteger? ParenthesizedConditionalRange(bool isNull);
    }
}
