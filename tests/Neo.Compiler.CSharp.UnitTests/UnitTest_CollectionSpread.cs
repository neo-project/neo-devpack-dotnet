// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_CollectionSpread.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_CollectionSpread
{
    private const string SpreadContractSource = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using System;
        using System.ComponentModel;

        public class SpreadContract : SmartContract
        {
            private static int _trace;

            public struct Point
            {
                public int X;
                public int Y;
            }

            public struct Segment
            {
                public Point Start;
            }

            public struct MyByte
            {
                public byte V;
                public static implicit operator byte(MyByte x) => (byte)(x.V + 10);
            }

            public struct MyInt
            {
                public int V;
                public static implicit operator int(MyInt x) => x.V + 10;
            }

            public class MyNullableByte
            {
                public byte V;
                public static implicit operator byte(MyNullableByte? x) => x is null ? (byte)42 : (byte)(x.V + 1);
            }

            public struct TracingInt
            {
                public int V;
                public static implicit operator int(TracingInt x)
                {
                    _trace = _trace * 10 + x.V;
                    return x.V + 10;
                }
            }

            public struct SpanLen
            {
                public int Length;
                public static implicit operator SpanLen(ReadOnlySpan<byte> s) => new SpanLen { Length = s.Length };
            }

            public struct TracingByte
            {
                public byte V;
                public static implicit operator byte(TracingByte x)
                {
                    _trace = _trace * 10 + x.V;
                    return x.V;
                }
            }

            private static byte MutateByteArray(byte[] a)
            {
                a[0] = 0xFF;
                return 3;
            }

            private static byte MutateByteList(List<byte> list)
            {
                list[0] = 0xFF;
                list.Add(0xEE);
                return 3;
            }

            private static byte MutateMyBytes(MyByte[] src)
            {
                src[0].V = 99;
                return 7;
            }

            private static int OptionalIntSpanLength(ReadOnlySpan<int> span = default) => span.Length;

            private static T[] GenericMerge<T>(T[] a, T[] b) => [..a, ..b];

            private static T[] GenericSpreadThroughSpan<T>(T[]? source, T prefix, T suffix)
            {
                ReadOnlySpan<T> span = source;
                return [prefix, ..span, suffix];
            }

            private static int SpanRoundTripHelper(int[] a)
            {
                ReadOnlySpan<int> span = [..a, 5];
                int[] expanded = [..span, 6];
                int sum = 0;
                foreach (int v in expanded)
                    sum = sum * 10 + v;
                return sum;
            }

            private static byte NextByte(int tag, byte value)
            {
                _trace = _trace * 10 + tag;
                return value;
            }

            private static byte[] NextBytes(int tag, byte first, byte second)
            {
                _trace = _trace * 10 + tag;
                return [first, second];
            }

            private static int NextInt(int tag, int value)
            {
                _trace = _trace * 10 + tag;
                return value;
            }

            private static int[] NextInts(int tag, int first, int second)
            {
                _trace = _trace * 10 + tag;
                return [first, second];
            }

            private static byte[]? GetNullBytes(int tag)
            {
                _trace = _trace * 10 + tag;
                return null;
            }

            private static int[]? GetNullInts(int tag)
            {
                _trace = _trace * 10 + tag;
                return null;
            }

            private static int Combine(int[] values, int extra) => values.Length + extra;

            [DisplayName("byteCloneAndMutate")]
            public static byte[] ByteCloneAndMutate(byte[] a)
            {
                byte[] copy = [..a];
                copy[0] = 0xFF;
                return [..copy, ..a];
            }

            [DisplayName("byteMixed")]
            public static byte[] ByteMixed(byte prefix, byte[] a, byte suffix, byte[] b)
            {
                return [0x01, prefix, ..a, 0x02, ..b, suffix];
            }

            [DisplayName("byteStorageKey")]
            public static byte[] ByteStorageKey(byte prefix, UInt160 account, ByteString tokenId)
            {
                return [prefix, ..(byte[])account, ..(byte[])tokenId];
            }

            [DisplayName("byteEmptySpreads")]
            public static byte[] ByteEmptySpreads()
            {
                byte[] empty = [];
                byte[] single = [..empty, 0x05, ..empty];
                byte[] onlyEmpty = [..empty];
                return [..onlyEmpty, ..single, ..onlyEmpty];
            }

            [DisplayName("byteSpanAndListSpreads")]
            public static byte[] ByteSpanAndListSpreads(byte[] a)
            {
                List<byte> list = [0xAA, 0xBB];
                List<byte> emptyList = [];
                ReadOnlySpan<byte> span = [0x01, ..a, .."neo"u8];
                return [..emptyList, ..span, ..ReadOnlySpan<byte>.Empty, ..list, 0xFF];
            }

            [DisplayName("byteNestedAndGeneric")]
            public static byte[] ByteNestedAndGeneric(byte[] a, byte[] b)
            {
                byte[] nested = [..(byte[])[0x10, ..a], ..(byte[])[..b, 0x20]];
                return GenericMerge<byte>(nested, [0x30]);
            }

            [DisplayName("byteEvalOrder")]
            public static int ByteEvalOrder()
            {
                _trace = 0;
                byte[] result = [NextByte(1, 0x01), ..NextBytes(2, 0x02, 0x03), NextByte(3, 0x04), ..NextBytes(4, 0x05, 0x06)];
                return _trace * 100 + result.Length * 10 + result[5];
            }

            [DisplayName("byteNullSpreadCaught")]
            public static int ByteNullSpreadCaught()
            {
                _trace = 0;
                try
                {
                    byte[] result = [NextByte(1, 0x01), ..GetNullBytes(2)!, NextByte(3, 0x02)];
                    return result.Length;
                }
                catch (Exception)
                {
                    return _trace * 10 + 9;
                }
            }

            [DisplayName("intSpread")]
            public static int[] IntSpread(int[] a, int[] b)
            {
                int[] empty = [];
                int[] merged = [..empty, ..a, 99, ..b, ..empty];
                return [..merged];
            }

            [DisplayName("intEmptyOnly")]
            public static int[] IntEmptyOnly()
            {
                int[] empty = [];
                return [..empty];
            }

            [DisplayName("stringSpread")]
            public static string[] StringSpread(string[] a, string[] b)
            {
                return [..a, "mid", ..b];
            }

            [DisplayName("hashSpread")]
            public static UInt160[] HashSpread(UInt160[] a, UInt160 extra)
            {
                return [..a, extra];
            }

            [DisplayName("listSpread")]
            public static int[] ListSpread(int[] a, int[] b)
            {
                List<int> listA = [..a, 50];
                List<int> listB = [60, ..b];
                List<int> combined = [..listA, ..listB];
                return [..combined];
            }

            [DisplayName("byteListTarget")]
            public static int ByteListTarget(byte[] a)
            {
                List<byte> list = [0x01, ..a, 0x02];
                int total = 0;
                foreach (byte b in list)
                    total = total * 100 + b;
                return total;
            }

            [DisplayName("spanIntSpread")]
            public static int SpanIntSpread(int[] a) => SpanRoundTripHelper(a);

            [DisplayName("structSpreadIsolation")]
            public static int StructSpreadIsolation()
            {
                Point p1 = new Point { X = 1, Y = 2 };
                Point p2 = new Point { X = 3, Y = 4 };
                Point extra = new Point { X = 5, Y = 6 };
                Point[] pts = [p1, p2];
                Point[] all = [..pts, extra];
                all[0].X = 99;
                all[2].X = 88;

                Segment[] segs = [new Segment { Start = new Point { X = 7, Y = 8 } }];
                Segment[] segCopy = [..segs];
                segCopy[0].Start.X = 77;

                Point[] genericMerged = GenericMerge<Point>(pts, [extra]);
                genericMerged[0].X = 66;

                return pts[0].X * 1000 + extra.X * 100 + segs[0].Start.X * 10 + all[1].X;
            }

            [DisplayName("nullableStructSpread")]
            public static int NullableStructSpread()
            {
                Point?[] source = [new Point { X = 4, Y = 1 }, null];
                Point? extra = new Point { X = 9, Y = 2 };
                Point?[] merged = [..source, null, extra];

                Point first = merged[0]!.Value;
                first.X = 55;
                merged[0] = first;

                int nullCount = (merged[1] is null ? 1 : 0) + (merged[2] is null ? 1 : 0);
                return source[0]!.Value.X * 1000 + merged[0]!.Value.X * 10 + nullCount + (merged[3]!.Value.X == 9 ? 0 : 10000);
            }

            [DisplayName("intEvalOrder")]
            public static int IntEvalOrder()
            {
                _trace = 0;
                int[] values = [NextInt(1, 10), ..NextInts(2, 20, 30), NextInt(3, 40), ..NextInts(4, 50, 60)];
                return _trace * 100 + values.Length * 10 + (values[5] / 10);
            }

            [DisplayName("intNullSpreadCaught")]
            public static int IntNullSpreadCaught()
            {
                _trace = 0;
                int firstResult;
                try
                {
                    firstResult = Combine([NextInt(1, 10), ..GetNullInts(2)!, NextInt(3, 20)], NextInt(4, 1));
                }
                catch (Exception)
                {
                    firstResult = _trace * 10 + 7;
                }

                _trace = 0;
                int secondResult;
                try
                {
                    List<int>? nullList = null;
                    secondResult = Combine([..nullList!], NextInt(5, 1));
                }
                catch (Exception)
                {
                    secondResult = _trace == 0 ? 8 : 0;
                }

                return firstResult * 10 + secondResult;
            }

            [DisplayName("nestedAndJagged")]
            public static int[] NestedAndJagged(int[] a, int[] b)
            {
                int[] flat = [..(int[])[1, 2], 3, ..(int[])[4, 5]];
                int[] deep = [..(int[])[0, ..a], 99, ..(int[])[..b, 100]];
                int[][] jagged = [[..flat], [..deep]];
                return [..jagged[0], ..jagged[1]];
            }

            [Safe]
            [DisplayName("safeSpread")]
            public static byte[] SafeSpread(byte[] a, byte[] b) => [0xAA, ..a, ..b];

            [DisplayName("byteMutationAfterSpread")]
            public static byte[] ByteMutationAfterSpread()
            {
                byte[] a = [1, 2];
                return [..a, MutateByteArray(a)];
            }

            [DisplayName("byteMutationBetweenSpreads")]
            public static byte[] ByteMutationBetweenSpreads()
            {
                byte[] a = [1, 2];
                return [..a, MutateByteArray(a), ..a];
            }

            [DisplayName("byteListMutationAfterSpread")]
            public static byte[] ByteListMutationAfterSpread()
            {
                List<byte> list = [1, 2];
                return [..list, MutateByteList(list)];
            }

            [DisplayName("byteSpanMutationAfterSpread")]
            public static byte[] ByteSpanMutationAfterSpread()
            {
                byte[] a = [1, 2];
                Span<byte> s = a;
                byte[] r1 = [..s, MutateByteArray(a)];

                byte[] b = [4, 5];
                ReadOnlySpan<byte> ros = b;
                byte[] r2 = [..ros, MutateByteArray(b)];

                return [..r1, ..r2];
            }

            [DisplayName("byteImplicitConversionSpread")]
            public static byte[] ByteImplicitConversionSpread()
            {
                MyByte[] src = [new MyByte { V = 5 }, new MyByte { V = 6 }];
                byte[] onlySpread = [..src];
                byte[] scalarAndSpread = [new MyByte { V = 1 }, ..src, (MyNullableByte?)null];
                byte[] scalarOnly = [new MyByte { V = 2 }, (MyNullableByte?)null];
                byte[] mutatedAfterSpread = [..src, MutateMyBytes(src)];

                _trace = 0;
                TracingByte[] tracing = [new TracingByte { V = 1 }, new TracingByte { V = 2 }];
                byte[] traceBytes = [..tracing, (byte)_trace];

                return [..onlySpread, ..scalarAndSpread, ..scalarOnly, ..mutatedAfterSpread, ..traceBytes];
            }

            [DisplayName("intAndListImplicitConversionSpread")]
            public static int[] IntAndListImplicitConversionSpread()
            {
                MyInt[] src = [new MyInt { V = 5 }, new MyInt { V = 7 }];
                int[] arr = [..src, new MyInt { V = 1 }];
                List<int> list = [..src, 99];
                MyInt?[] nullableSrc = [new MyInt { V = 3 }, null];
                int?[] nullableDst = [..nullableSrc];
                return [..arr, ..list, nullableDst[0]!.Value, nullableDst[1] is null ? 1 : 0];
            }

            [DisplayName("defaultSpans")]
            public static int[] DefaultSpans()
            {
                ReadOnlySpan<byte> rosByte = default;
                Span<byte> spanByte = default;
                ReadOnlySpan<int> rosInt = default;
                Span<int> spanInt = default;

                byte[] b1 = [..default(ReadOnlySpan<byte>)];
                byte[] b2 = [..default(Span<byte>)];
                byte[] b3 = [0x01, ..default(ReadOnlySpan<byte>), ..default(Span<byte>), 0x02];
                int[] i1 = [..default(ReadOnlySpan<int>)];
                int[] i2 = [..default(Span<int>)];
                int[] i3 = [10, ..default(ReadOnlySpan<int>), ..default(Span<int>), 20];

                return [
                    default(ReadOnlySpan<byte>).Length,
                    default(Span<byte>).Length,
                    default(ReadOnlySpan<int>).Length,
                    default(Span<int>).Length,
                    rosByte.IsEmpty && spanByte.IsEmpty && rosInt.IsEmpty && spanInt.IsEmpty ? 1 : 0,
                    OptionalIntSpanLength(),
                    b1.Length,
                    b2.Length,
                    b3.Length,
                    b3[0],
                    b3[1],
                    i1.Length,
                    i2.Length,
                    i3.Length,
                    i3[0],
                    i3[1]
                ];
            }

            [DisplayName("spanOfByteCollectionExpressions")]
            public static byte[] SpanOfByteCollectionExpressions(byte[] input)
            {
                Span<byte> span = [..input];
                ReadOnlySpan<byte> ro = span;
                byte[] r1 = [0, ..ro, 9];

                Span<byte> s = [1, 2, 3];
                ReadOnlySpan<byte> ro2 = s;
                byte[] r2 = [..ro2];

                Span<byte> sDyn = [input[0], 7];
                byte[] r3 = [..sDyn];

                ReadOnlySpan<byte> roCast = (ReadOnlySpan<byte>)span;
                byte[] r4 = [..roCast];

                return [..r1, ..r2, ..r3, ..r4];
            }

            [DisplayName("nullArrayToSpanByteConversions")]
            public static byte[] NullArrayToSpanByteConversions()
            {
                byte[]? source = null;
                ReadOnlySpan<byte> ros = source;
                byte[] b1 = [1, ..ros, 2];

                Span<byte> sp = source;
                byte[] b2 = [1, ..sp, 2];

                ReadOnlySpan<byte> fromCastNull = (byte[]?)null;
                byte[] b3 = [3, ..fromCastNull, 4];

                ReadOnlySpan<byte> fromNullLiteral = (null);
                byte[] b4 = [5, ..fromNullLiteral, 6];

                ReadOnlySpan<byte> explicitNull = (ReadOnlySpan<byte>)null;
                ReadOnlySpan<byte> explicitNullArr = (ReadOnlySpan<byte>)source;
                byte[] b5 = [7, ..explicitNull, ..explicitNullArr, 8];

                byte[]? nonNullSource = [4, 5];
                ReadOnlySpan<byte> nonNullRos = nonNullSource;
                byte[] b6 = [1, ..nonNullRos, 2];

                Span<byte> nonNullSp = nonNullSource;
                byte[] b7 = [1, ..nonNullSp, 2];

                byte[] b8 = GenericSpreadThroughSpan<byte>(null, 9, 10);

                byte flags = (byte)(
                    (ros.Length == 0 && ros.IsEmpty ? 1 : 0) +
                    (sp.Length == 0 && sp.IsEmpty ? 2 : 0) +
                    (fromCastNull.Length == 0 && fromNullLiteral.IsEmpty ? 4 : 0) +
                    (explicitNull.IsEmpty && explicitNullArr.Length == 0 ? 8 : 0));

                return [flags, ..b1, ..b2, ..b3, ..b4, ..b5, ..b6, ..b7, ..b8];
            }

            [DisplayName("nullArrayToSpanIntConversions")]
            public static int[] NullArrayToSpanIntConversions()
            {
                int[]? intSource = null;
                ReadOnlySpan<int> intRos = intSource;
                int[] i1 = [1, ..intRos, 2];

                Span<int> intSp = intSource;
                int[] i2 = [1, ..intSp, 2];

                int[]? nonNullInts = [4, 5];
                ReadOnlySpan<int> nonNullIntRos = nonNullInts;
                int[] i3 = [1, ..nonNullIntRos, 2];

                int[] i4 = GenericSpreadThroughSpan<int>(null, 11, 12);

                int flags =
                    (intRos.Length == 0 && intRos.IsEmpty ? 1 : 0) +
                    (intSp.Length == 0 && intSp.IsEmpty ? 2 : 0);

                return [flags, ..i1, ..i2, ..i3, ..i4];
            }

            [DisplayName("charArrayToSpanSpread")]
            public static int[] CharArrayToSpanSpread()
            {
                char[]? nullChars = null;
                ReadOnlySpan<char> fromNull = nullChars;
                char[] a1 = ['a', ..fromNull, 'b'];

                ReadOnlySpan<char> explicitFromNull = (ReadOnlySpan<char>)nullChars;
                char[] a2 = ['a', ..explicitFromNull, 'b'];

                char[] source = ['x', 'é', '中'];
                ReadOnlySpan<char> roSpan = source;
                char[] a3 = ['a', ..roSpan, 'b'];

                Span<char> mutSpan = source;
                char[] a4 = [..mutSpan];

                ReadOnlySpan<char> explicitRo = (ReadOnlySpan<char>)source;
                char[] a5 = [..explicitRo];

                return [
                    a1.Length,
                    a2.Length,
                    a3.Length,
                    a3[0],
                    a3[1],
                    a3[2],
                    a3[3],
                    a3[4],
                    a4.Length,
                    a4[1],
                    a4[2],
                    a5.Length,
                    a5[2],
                    fromNull.IsEmpty && explicitFromNull.Length == 0 ? 1 : 0
                ];
            }

            [DisplayName("spanToArrayIsolation")]
            public static byte[] SpanToArrayIsolation()
            {
                byte[] input = [1];
                Span<byte> span = [..input];
                ReadOnlySpan<byte> ro = span;
                byte[] copy = ro.ToArray();
                copy[0] = 42;
                byte[] fromRo = [..ro];

                byte[] spanCopy = span.ToArray();
                spanCopy[0] = 77;
                byte[] fromSpan = [..span];

                ReadOnlySpan<byte> utf8 = "ab"u8;
                byte[] utf8Copy = utf8.ToArray();
                utf8Copy[0] = (byte)'z';
                byte[] fromUtf8 = [..utf8];

                byte[] emptyCopy = ReadOnlySpan<byte>.Empty.ToArray();
                byte[] emptySpanCopy = Span<byte>.Empty.ToArray();

                return [
                    fromRo[0],
                    fromSpan[0],
                    copy[0],
                    spanCopy[0],
                    fromUtf8[0],
                    fromUtf8[1],
                    utf8Copy[0],
                    (byte)emptyCopy.Length,
                    (byte)emptySpanCopy.Length
                ];
            }

            [DisplayName("tupleImplicitConversionSpread")]
            public static int[] TupleImplicitConversionSpread()
            {
                _trace = 0;
                (TracingInt, int)[] a = [(new TracingInt { V = 1 }, 3)];
                (int, int)[] b = [..a];
                int basicSum = b[0].Item1 + b[0].Item2;
                int basicTrace = _trace;

                _trace = 0;
                ((TracingInt, int), TracingInt)[] nestedSrc = [((new TracingInt { V = 2 }, 5), new TracingInt { V = 4 })];
                ((int, int), int)[] nestedDst = [..nestedSrc];
                int nestedSum = nestedDst[0].Item1.Item1 + nestedDst[0].Item1.Item2 + nestedDst[0].Item2;
                int nestedTrace = _trace;

                _trace = 0;
                (TracingInt, int)?[] nullableSrc = [(new TracingInt { V = 3 }, 7), null];
                (int, int)?[] nullableDst = [..nullableSrc];
                int nullableSum = nullableDst[0]!.Value.Item1 + nullableDst[0]!.Value.Item2;
                int nullableNullFlag = nullableDst[1] is null ? 1 : 0;
                int nullableTrace = _trace;

                (MyInt, int)[] nonNullToNullableSrc = [(new MyInt { V = 6 }, 2)];
                (int, int)?[] nonNullToNullableDst = [..nonNullToNullableSrc];
                int nonNullToNullableSum = nonNullToNullableDst[0]!.Value.Item1 + nonNullToNullableDst[0]!.Value.Item2;

                (MyInt?, int)[] liftedFieldSrc = [(new MyInt { V = 5 }, 1), (null, 8)];
                (int?, int)[] liftedFieldDst = [..liftedFieldSrc];
                int liftedFieldSum = liftedFieldDst[0].Item1!.Value + liftedFieldDst[0].Item2 + liftedFieldDst[1].Item2;
                int liftedFieldNullFlag = liftedFieldDst[1].Item1 is null ? 1 : 0;

                (MyInt, Point)[] structFieldSrc = [(new MyInt { V = 2 }, new Point { X = 9, Y = 1 })];
                (int, Point)[] structFieldDst = [..structFieldSrc];
                structFieldDst[0].Item2.X = 77;
                int structIsolation = structFieldSrc[0].Item2.X * 100 + structFieldDst[0].Item1;

                (int, int)[] wideningSrc = [(4, 5)];
                (long, long)[] wideningDst = [..wideningSrc];
                long wideningSum = wideningDst[0].Item1 + wideningDst[0].Item2;

                byte[][] spanPreSrc = [null!, [1, 2, 3]];
                SpanLen[] spanPreDst = [..spanPreSrc];

                return [
                    basicSum,
                    basicTrace,
                    nestedSum,
                    nestedTrace,
                    nullableSum,
                    nullableNullFlag,
                    nullableTrace,
                    nonNullToNullableSum,
                    liftedFieldSum,
                    liftedFieldNullFlag,
                    structIsolation,
                    (int)wideningSum,
                    spanPreDst[0].Length,
                    spanPreDst[1].Length
                ];
            }
        }
        """;

    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void CollectionSpread_AllScenariosWorkAcrossOptimizations(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(SpreadContractSource, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<SpreadContract>(context.CreateExecutable(), context.CreateManifest());

        // byte[] spreads
        CollectionAssert.AreEqual(new byte[] { 0xFF, 0x20, 0x10, 0x20 }, contract.ByteCloneAndMutate([0x10, 0x20]));
        CollectionAssert.AreEqual(
            new byte[] { 0x01, 0xAA, 0x10, 0x11, 0x02, 0x20, 0x21, 0xBB },
            contract.ByteMixed(0xAA, [0x10, 0x11], 0xBB, [0x20, 0x21]));

        var account = UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314");
        byte[] tokenId = [0xDE, 0xAD];
        byte[] expectedKey = [0x55, .. account.GetSpan().ToArray(), .. tokenId];
        CollectionAssert.AreEqual(expectedKey, contract.ByteStorageKey(0x55, account, tokenId));

        CollectionAssert.AreEqual(new byte[] { 0x05 }, contract.ByteEmptySpreads());
        CollectionAssert.AreEqual(
            new byte[] { 0x01, 0x09, (byte)'n', (byte)'e', (byte)'o', 0xAA, 0xBB, 0xFF },
            contract.ByteSpanAndListSpreads([0x09]));
        CollectionAssert.AreEqual(
            new byte[] { 0x10, 0x01, 0x02, 0x20, 0x30 },
            contract.ByteNestedAndGeneric([0x01], [0x02]));
        Assert.AreEqual(new BigInteger(123466), contract.ByteEvalOrder());
        Assert.AreEqual(new BigInteger(129), contract.ByteNullSpreadCaught());

        // int[], string[], UInt160[], List<T>, ReadOnlySpan<T> spreads
        CollectionAssert.AreEqual(
            new BigInteger[] { 1, 2, 99, 3, 4 },
            contract.IntSpread([1, 2], [3, 4])!.Cast<BigInteger>().ToArray());
        Assert.AreEqual(0, contract.IntEmptyOnly()!.Count);

        CollectionAssert.AreEqual(
            new[] { "a", "b", "mid", "c" },
            contract.StringSpread(["a", "b"], ["c"])!.Cast<VM.Types.ByteString>().Select(p => p.GetString()).ToArray());

        var extraHash = UInt160.Parse("0x1111111111111111111111111111111111111111");
        var hashes = contract.HashSpread([account], extraHash)!.Cast<VM.Types.ByteString>().Select(p => p.GetSpan().ToArray()).ToArray();
        Assert.AreEqual(2, hashes.Length);
        CollectionAssert.AreEqual(account.GetSpan().ToArray(), hashes[0]);
        CollectionAssert.AreEqual(extraHash.GetSpan().ToArray(), hashes[1]);

        CollectionAssert.AreEqual(
            new BigInteger[] { 1, 50, 60, 2, 3 },
            contract.ListSpread([1], [2, 3])!.Cast<BigInteger>().ToArray());
        Assert.AreEqual(new BigInteger(1050602), contract.ByteListTarget([5, 6]));
        Assert.AreEqual(new BigInteger(1256), contract.SpanIntSpread([1, 2]));

        // Struct & nullable struct value-copy isolation
        Assert.AreEqual(new BigInteger(1573), contract.StructSpreadIsolation());
        Assert.AreEqual(new BigInteger(4552), contract.NullableStructSpread());

        // Evaluation order, null catch, nested/jagged, and [Safe]
        Assert.AreEqual(new BigInteger(123466), contract.IntEvalOrder());
        Assert.AreEqual(new BigInteger(1278), contract.IntNullSpreadCaught());
        CollectionAssert.AreEqual(
            new BigInteger[] { 1, 2, 3, 4, 5, 0, 7, 99, 8, 100 },
            contract.NestedAndJagged([7], [8])!.Cast<BigInteger>().ToArray());
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0x01, 0x02 }, contract.SafeSpread([0x01], [0x02]));

        // Mutation-after-spread snapshot semantics for byte[], List<byte>, Span<byte>, ReadOnlySpan<byte>
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, contract.ByteMutationAfterSpread());
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 255, 2 }, contract.ByteMutationBetweenSpreads());
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, contract.ByteListMutationAfterSpread());
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4, 5, 3 }, contract.ByteSpanMutationAfterSpread());

        // User-defined implicit element conversions in spread and scalar positions
        CollectionAssert.AreEqual(
            new byte[] { 15, 16, 11, 15, 16, 42, 12, 42, 15, 16, 7, 1, 2, 12 },
            contract.ByteImplicitConversionSpread());
        CollectionAssert.AreEqual(
            new BigInteger[] { 15, 17, 11, 15, 17, 99, 13, 1 },
            contract.IntAndListImplicitConversionSpread()!.Cast<BigInteger>().ToArray());

        // Default Span<T> / ReadOnlySpan<T> standalone and spread
        CollectionAssert.AreEqual(
            new BigInteger[] { 0, 0, 0, 0, 1, 0, 0, 0, 2, 1, 2, 0, 0, 2, 10, 20 },
            contract.DefaultSpans()!.Cast<BigInteger>().ToArray());

        // Span<byte> collection expressions (spread and non-spread) converted to ReadOnlySpan<byte> and spread
        CollectionAssert.AreEqual(
            new byte[] { 0, 4, 5, 9, 1, 2, 3, 4, 7, 4, 5 },
            contract.SpanOfByteCollectionExpressions([4, 5]));

        // Null and non-null array / null literal conversions to Span<T> / ReadOnlySpan<T>
        CollectionAssert.AreEqual(
            new byte[] { 15, 1, 2, 1, 2, 3, 4, 5, 6, 7, 8, 1, 4, 5, 2, 1, 4, 5, 2, 9, 10 },
            contract.NullArrayToSpanByteConversions());
        CollectionAssert.AreEqual(
            new BigInteger[] { 3, 1, 2, 1, 2, 1, 4, 5, 2, 11, 12 },
            contract.NullArrayToSpanIntConversions()!.Cast<BigInteger>().ToArray());

        // char[] -> ReadOnlySpan<char> / Span<char> conversions (including non-ASCII chars) and spread
        CollectionAssert.AreEqual(
            new BigInteger[] { 2, 2, 5, 'a', 'x', 'é', '中', 'b', 3, 'é', '中', 3, '中', 1 },
            contract.CharArrayToSpanSpread()!.Cast<BigInteger>().ToArray());

        // ReadOnlySpan<byte>.ToArray() and Span<byte>.ToArray() always allocate a fresh Buffer copy
        CollectionAssert.AreEqual(
            new byte[] { 1, 1, 42, 77, (byte)'a', (byte)'b', (byte)'z', 0, 0 },
            contract.SpanToArrayIsolation());

        // Tuple element-wise implicit conversions (basic, nested, nullable, lifted field, struct isolation, widening, span pre-conversion)
        CollectionAssert.AreEqual(
            new BigInteger[] { 14, 1, 31, 24, 20, 1, 3, 18, 24, 1, 912, 9, 0, 3 },
            contract.TupleImplicitConversionSpread()!.Cast<BigInteger>().ToArray());
    }

    [TestMethod]
    public void CollectionSpread_UnsupportedOperandOrTarget_FailsCompilation()
    {
        const string unsupportedOperandSource = """
            using Neo.SmartContract.Framework;
            using System.Collections;
            using System.Collections.Generic;

            public class BadOperandContract : SmartContract
            {
                public class CustomSeq : IEnumerable<int>
                {
                    public IEnumerator<int> GetEnumerator() => null!;
                    IEnumerator IEnumerable.GetEnumerator() => null!;
                }

                public static int[] SpreadCustom(CustomSeq seq) => [..seq];
            }
            """;

        var operandContext = TestHelper.CompileSingleContract(unsupportedOperandSource);
        Assert.IsFalse(operandContext.Success);
        StringAssert.Contains(
            string.Join(Environment.NewLine, operandContext.Diagnostics.Select(p => p.ToString())),
            "Collection spread operand of type");

        const string unsupportedStringSpreadSource = """
            using Neo.SmartContract.Framework;

            public class BadStringSpreadContract : SmartContract
            {
                public static char[] SpreadString(string text) => [..text];
            }
            """;

        var stringContext = TestHelper.CompileSingleContract(unsupportedStringSpreadSource);
        Assert.IsFalse(stringContext.Success);
        Assert.IsTrue(stringContext.Diagnostics.Any(p => p.Id == DiagnosticId.SyntaxNotSupported));
        StringAssert.Contains(
            string.Join(Environment.NewLine, stringContext.Diagnostics.Select(p => p.ToString())),
            "Collection spread operand of type");

        const string implicitStringToCharSpanSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class BadImplicitStringSpanContract : SmartContract
            {
                public static char[] SpreadStringViaSpan()
                {
                    string text = "é";
                    ReadOnlySpan<char> chars = text;
                    return ['a', ..chars, 'b'];
                }
            }
            """;

        var implicitStringSpanContext = TestHelper.CompileSingleContract(implicitStringToCharSpanSource);
        Assert.IsFalse(implicitStringSpanContext.Success);
        Assert.IsTrue(implicitStringSpanContext.Diagnostics.Any(p => p.Id == DiagnosticId.SyntaxNotSupported));

        const string implicitLiteralStringToCharSpanSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class BadLiteralStringSpanContract : SmartContract
            {
                public static int LiteralLength()
                {
                    ReadOnlySpan<char> chars = "é";
                    return chars.Length;
                }
            }
            """;

        var literalStringSpanContext = TestHelper.CompileSingleContract(implicitLiteralStringToCharSpanSource);
        Assert.IsFalse(literalStringSpanContext.Success);
        Assert.IsTrue(literalStringSpanContext.Diagnostics.Any(p => p.Id == DiagnosticId.SyntaxNotSupported));

        const string explicitStringToCharSpanSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class BadExplicitStringSpanContract : SmartContract
            {
                public static int CastLength(string text)
                {
                    ReadOnlySpan<char> chars = (ReadOnlySpan<char>)text;
                    return chars.Length;
                }
            }
            """;

        var explicitStringSpanContext = TestHelper.CompileSingleContract(explicitStringToCharSpanSource);
        Assert.IsFalse(explicitStringSpanContext.Success);
        Assert.IsTrue(explicitStringSpanContext.Diagnostics.Any(p => p.Id == DiagnosticId.SyntaxNotSupported));

        const string nullableStringToCharSpanSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class BadNullableStringSpanContract : SmartContract
            {
                public static int NullTextLength()
                {
                    string? text = null;
                    ReadOnlySpan<char> chars = text;
                    return chars.Length;
                }
            }
            """;

        var nullableStringSpanContext = TestHelper.CompileSingleContract(nullableStringToCharSpanSource);
        Assert.IsFalse(nullableStringSpanContext.Success);
        Assert.IsTrue(nullableStringSpanContext.Diagnostics.Any(p => p.Id == DiagnosticId.SyntaxNotSupported));

        const string unsupportedTargetSource = """
            using Neo.SmartContract.Framework;
            using System.Collections;
            using System.Collections.Generic;

            public class BadTargetContract : SmartContract
            {
                public class CustomCollection : IEnumerable<int>
                {
                    public void Add(int item) { }
                    public IEnumerator<int> GetEnumerator() => null!;
                    IEnumerator IEnumerable.GetEnumerator() => null!;
                }

                public static CustomCollection SpreadIntoCustom(int[] values) => [..values];
            }
            """;

        var targetContext = TestHelper.CompileSingleContract(unsupportedTargetSource);
        Assert.IsFalse(targetContext.Success);
        StringAssert.Contains(
            string.Join(Environment.NewLine, targetContext.Diagnostics.Select(p => p.ToString())),
            "Collection expression with spread elements is not supported for target type");

        const string unsupportedExternalConversionSource = """
            using Neo.SmartContract.Framework;

            public class BadExternalConversionContract : SmartContract
            {
                public static UInt160[] SpreadStringsToHash(string[] values) => [.. values];
            }
            """;

        var conversionContext = TestHelper.CompileSingleContract(unsupportedExternalConversionSource);
        Assert.IsFalse(conversionContext.Success);
        StringAssert.Contains(
            string.Join(Environment.NewLine, conversionContext.Diagnostics.Select(p => p.ToString())),
            "Collection spread element conversion");

        const string unsupportedTupleElementConversionSource = """
            using Neo.SmartContract.Framework;

            public class BadTupleConversionContract : SmartContract
            {
                public static (UInt160, int)[] SpreadTupleWithExternalConversion((string, int)[] values) => [.. values];
            }
            """;

        var tupleConversionContext = TestHelper.CompileSingleContract(unsupportedTupleElementConversionSource);
        Assert.IsFalse(tupleConversionContext.Success);
        Assert.IsTrue(tupleConversionContext.Diagnostics.Any(p => p.Id == DiagnosticId.SyntaxNotSupported));
        StringAssert.Contains(
            string.Join(Environment.NewLine, tupleConversionContext.Diagnostics.Select(p => p.ToString())),
            "Collection spread element conversion");

        const string unsupportedStringSpanPreConversionSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class BadStringSpanPreConversionContract : SmartContract
            {
                public struct CharSpanLen
                {
                    public int Len;
                    public static implicit operator CharSpanLen(ReadOnlySpan<char> s) => new CharSpanLen { Len = s.Length };
                }

                public static CharSpanLen[] SpreadStrings(string[] values) => [.. values];
            }
            """;

        var stringSpanPreContext = TestHelper.CompileSingleContract(unsupportedStringSpanPreConversionSource);
        Assert.IsFalse(stringSpanPreContext.Success);
        Assert.IsTrue(stringSpanPreContext.Diagnostics.Any(p => p.Id == DiagnosticId.SyntaxNotSupported));

        const string builtInBigIntegerConversionSource = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class BigIntegerSpreadContract : SmartContract
            {
                public static BigInteger SumFromInts(int[] values)
                {
                    BigInteger[] widened = [.. values, 10];
                    return widened[0] + widened[1] + widened[2];
                }
            }
            """;

        var bigIntContext = TestHelper.CompileSingleContract(builtInBigIntegerConversionSource);
        Assert.IsTrue(bigIntContext.Success, string.Join(Environment.NewLine, bigIntContext.Diagnostics.Select(p => p.ToString())));
        var bigIntEngine = new TestEngine(true);
        var bigIntContract = bigIntEngine.Deploy<BigIntegerSpreadProxy>(bigIntContext.CreateExecutable(), bigIntContext.CreateManifest());
        Assert.AreEqual(new BigInteger(17), bigIntContract.SumFromInts([new BigInteger(3), new BigInteger(4)]));
    }

    public abstract class BigIntegerSpreadProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sumFromInts")]
        public abstract BigInteger? SumFromInts(IList<object> values);
    }

    public abstract class SpreadContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("byteCloneAndMutate")]
        public abstract byte[]? ByteCloneAndMutate(byte[] a);

        [DisplayName("byteMixed")]
        public abstract byte[]? ByteMixed(BigInteger prefix, byte[] a, BigInteger suffix, byte[] b);

        [DisplayName("byteStorageKey")]
        public abstract byte[]? ByteStorageKey(BigInteger prefix, UInt160 account, byte[] tokenId);

        [DisplayName("byteEmptySpreads")]
        public abstract byte[]? ByteEmptySpreads();

        [DisplayName("byteSpanAndListSpreads")]
        public abstract byte[]? ByteSpanAndListSpreads(byte[] a);

        [DisplayName("byteNestedAndGeneric")]
        public abstract byte[]? ByteNestedAndGeneric(byte[] a, byte[] b);

        [DisplayName("byteEvalOrder")]
        public abstract BigInteger? ByteEvalOrder();

        [DisplayName("byteNullSpreadCaught")]
        public abstract BigInteger? ByteNullSpreadCaught();

        [DisplayName("intSpread")]
        public abstract IList<object>? IntSpread(IList<object> a, IList<object> b);

        [DisplayName("intEmptyOnly")]
        public abstract IList<object>? IntEmptyOnly();

        [DisplayName("stringSpread")]
        public abstract IList<object>? StringSpread(IList<object> a, IList<object> b);

        [DisplayName("hashSpread")]
        public abstract IList<object>? HashSpread(IList<object> a, UInt160 extra);

        [DisplayName("listSpread")]
        public abstract IList<object>? ListSpread(IList<object> a, IList<object> b);

        [DisplayName("byteListTarget")]
        public abstract BigInteger? ByteListTarget(byte[] a);

        [DisplayName("spanIntSpread")]
        public abstract BigInteger? SpanIntSpread(IList<object> a);

        [DisplayName("structSpreadIsolation")]
        public abstract BigInteger? StructSpreadIsolation();

        [DisplayName("nullableStructSpread")]
        public abstract BigInteger? NullableStructSpread();

        [DisplayName("intEvalOrder")]
        public abstract BigInteger? IntEvalOrder();

        [DisplayName("intNullSpreadCaught")]
        public abstract BigInteger? IntNullSpreadCaught();

        [DisplayName("nestedAndJagged")]
        public abstract IList<object>? NestedAndJagged(IList<object> a, IList<object> b);

        [DisplayName("safeSpread")]
        public abstract byte[]? SafeSpread(byte[] a, byte[] b);

        [DisplayName("byteMutationAfterSpread")]
        public abstract byte[]? ByteMutationAfterSpread();

        [DisplayName("byteMutationBetweenSpreads")]
        public abstract byte[]? ByteMutationBetweenSpreads();

        [DisplayName("byteListMutationAfterSpread")]
        public abstract byte[]? ByteListMutationAfterSpread();

        [DisplayName("byteSpanMutationAfterSpread")]
        public abstract byte[]? ByteSpanMutationAfterSpread();

        [DisplayName("byteImplicitConversionSpread")]
        public abstract byte[]? ByteImplicitConversionSpread();

        [DisplayName("intAndListImplicitConversionSpread")]
        public abstract IList<object>? IntAndListImplicitConversionSpread();

        [DisplayName("defaultSpans")]
        public abstract IList<object>? DefaultSpans();

        [DisplayName("spanOfByteCollectionExpressions")]
        public abstract byte[]? SpanOfByteCollectionExpressions(byte[] input);

        [DisplayName("nullArrayToSpanByteConversions")]
        public abstract byte[]? NullArrayToSpanByteConversions();

        [DisplayName("nullArrayToSpanIntConversions")]
        public abstract IList<object>? NullArrayToSpanIntConversions();

        [DisplayName("charArrayToSpanSpread")]
        public abstract IList<object>? CharArrayToSpanSpread();

        [DisplayName("spanToArrayIsolation")]
        public abstract byte[]? SpanToArrayIsolation();

        [DisplayName("tupleImplicitConversionSpread")]
        public abstract IList<object>? TupleImplicitConversionSpread();
    }
}
