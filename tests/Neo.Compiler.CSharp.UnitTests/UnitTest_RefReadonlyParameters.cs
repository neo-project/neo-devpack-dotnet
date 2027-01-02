// Copyright (C) 2015-2027 The Neo Project.
//
// UnitTest_RefReadonlyParameters.cs file belongs to the neo project and is free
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
public class UnitTest_RefReadonlyParameters
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.Numerics;

        public class RefReadonlyContract : SmartContract
        {
            public readonly struct Point
            {
                public readonly int X;
                public readonly int Y;

                public Point(int x, int y)
                {
                    X = x;
                    Y = y;
                }

                public int Sum() => X + Y;
            }

            public struct MutableCounter
            {
                public int Value;

                public int Increment()
                {
                    Value++;
                    return Value;
                }

                public int NextValue
                {
                    get
                    {
                        Value++;
                        return Value;
                    }
                }

                public readonly int Peek() => Value;
            }

            public struct NestedCounter
            {
                public MutableCounter Inner;
                public int Tag;
            }

            public class CounterHolder
            {
                public MutableCounter Counter;
            }

            public struct StructWithHolder
            {
                public CounterHolder Holder;
            }

            private class IntBox
            {
                public int Value;
            }

            private class ItemBox
            {
                public int Value;
                public Point Location;

                public ItemBox(ref readonly Point location, ref readonly int value)
                {
                    Location = location;
                    Value = value;
                }
            }

            private class BaseReader
            {
                public virtual int Compute(ref readonly Point p) => p.X + p.Y;
                public virtual int ReadAfterStatic(ref readonly int x)
                {
                    s_aliasVal = 88;
                    return x;
                }
            }

            private class DerivedReader : BaseReader
            {
                public override int Compute(ref readonly Point p) => base.Compute(in p) + p.X * 10;
                public int ComputeWithBaseRValue(ref readonly Point p) => base.Compute(new Point(1, 2)) + p.X * 10;
                public override int ReadAfterStatic(ref readonly int x)
                {
                    s_aliasVal = 77;
                    return x + 1;
                }
            }

            private delegate int PointReader(ref readonly Point p);

            private static int s_staticInt = 15;
            private static int s_aliasVal = 1;
            private static int s_orderLog = 0;
            private static int[] s_items = new int[] { 10, 20 };
            private static Point s_staticPoint = new Point(7, 8);
            private int _instanceInt = 9;
            private Point _instancePoint = new Point(3, 4);

            public static int ExportedDouble(ref readonly int value) => value * 2;

            public static int ExportedMixed(int a, ref readonly int b, in int c, int d)
                => a * 1000 + b * 100 + c * 10 + d;

            public int ExportedInstanceMixed(int a, ref readonly int b, in int c)
                => _instanceInt * 1000 + a * 100 + b * 10 + c;

            private static int ReadInt(ref readonly int value) => value + 1;
            private static int ReadInInt(in int value) => value + 1;
            private static BigInteger ReadBigInt(ref readonly BigInteger value) => value * 3;
            private static string ReadString(ref readonly string text) => text + "!";
            private static int SumPoint(ref readonly Point p) => p.Sum();
            private static int SumPointNamed(ref readonly Point p, int scale = 1) => (p.X + p.Y) * scale;
            private static int ReadOptional(ref readonly int value = 5) => value * 2;
            private static int SumWithOptional(int a, ref readonly int b = 7, in Point p = default) => a + b + p.X + p.Y;
            private static int SumWithParams(in int scale, params int[] values)
            {
                int sum = 0;
                for (int i = 0; i < values.Length; i++)
                    sum += values[i];
                return sum * scale;
            }
            private static int ReadBox(ref readonly ItemBox box) => box.Value + box.Location.X + box.Location.Y;

            private static int ReadAfterStaticWrite(ref readonly int x)
            {
                s_aliasVal = 99;
                return x;
            }

            private static int ReadAfterStaticWriteIn(in int x)
            {
                s_aliasVal = 66;
                return x;
            }

            private static int WriteFirstReadSecond(ref int a, ref readonly int b)
            {
                a = 99;
                return b;
            }

            private static int ReadFirstWriteSecond(ref readonly int a, ref int b)
            {
                b = 99;
                return a;
            }

            private static int OutFirstReadSecond(out int a, ref readonly int b)
            {
                int before = b;
                a = 99;
                return before * 100 + b;
            }

            private static int WriteByteReadInt(ref byte a, in int b)
            {
                a = 99;
                return b;
            }

            private static int WriteStructReadSecond(ref MutableCounter a, ref readonly MutableCounter b)
            {
                a.Value = 99;
                return b.Value;
            }

            private static int ReassignStructReadSecond(ref MutableCounter a, ref readonly MutableCounter b)
            {
                a = new MutableCounter { Value = 77 };
                return b.Value;
            }

            private static int MutateClassStructField(ref readonly CounterHolder holder)
            {
                int first = holder.Counter.Increment();
                int second = holder.Counter.NextValue;
                return first * 100 + second * 10 + holder.Counter.Peek();
            }

            private static int MutateStructWithClassHolder(ref readonly StructWithHolder wrapper)
            {
                return wrapper.Holder.Counter.Increment();
            }

            private static int ForwardReadInstanceField(IntBox box, ref readonly int x)
            {
                return MutateBoxAndRead(box, in x);
            }

            private static int MutateBoxAndRead(IntBox box, ref readonly int x)
            {
                box.Value = 55;
                return x;
            }

            private static int MutateIntArrayAndRead(int[] items, ref readonly int x)
            {
                items[0] = 99;
                return x;
            }

            private static int MutateIntArrayAndReadIn(int[] items, in int x)
            {
                items[0] = 99;
                return x;
            }

            private static int ForwardIntArrayElement(int[] items, in int x)
                => MutateIntArrayAndReadIn(items, in x);

            private static int MutateStaticIntArrayAndRead(ref readonly int x)
            {
                s_items[0] = 88;
                return x;
            }

            private static int MutateByteArrayAndRead(byte[] items, ref readonly byte x)
            {
                items[0] = 99;
                return x;
            }

            private static int MutateByteArrayAndReadIn(byte[] items, in byte x)
            {
                items[0] = 99;
                return x;
            }

            private static int MutateByteArrayAndReadWidened(byte[] items, in int x)
            {
                items[0] = 99;
                return x;
            }

            private static int MutateStructArrayFieldAndRead(MutableCounter[] items, in MutableCounter c)
            {
                items[0].Value = 99;
                return c.Value;
            }

            private static int ReplaceStructArrayElementAndRead(MutableCounter[] items, ref readonly MutableCounter c)
            {
                items[0] = new MutableCounter { Value = 77 };
                return c.Value;
            }

            private static int DefensiveCopyStructArrayElement(MutableCounter[] items, in MutableCounter c)
            {
                int first = c.Increment();
                return first * 10 + items[0].Value;
            }

            private static string MutateStringArrayAndRead(string[] items, in string s)
            {
                items[0] = "after";
                return s;
            }

            private static int ReadIntElementWithSideEffect(in int x, int dummy) => x + dummy * 0;

            private static int MutateArrayAndIndex(ref int[] items, ref int idx)
            {
                items[0] = 42;
                idx = 1;
                items = new int[] { 999, 888 };
                return 0;
            }

            private static int IgnoreInElement(in int x, int dummy) => dummy;
            private static int IgnoreSingleInElement(in int x) => 7;

            private static int RecurseInForwardAndRValue(in int a, in int b, int depth)
            {
                if (depth == 0)
                {
                    s_aliasVal = 9;
                    return a * 10 + b;
                }
                int inner = RecurseInForwardAndRValue(in a, b + 1, depth - 1);
                return inner * 100 + a * 10 + b;
            }

            private static int RecurseInForwardAndLocal(in int a, in int b, int depth)
            {
                if (depth == 0)
                {
                    s_aliasVal = 8;
                    return a * 10 + b;
                }
                int other = b + 2;
                int inner = RecurseInForwardAndLocal(in a, in other, depth - 1);
                return inner * 100 + a * 10 + b;
            }

            private static int RecurseRefForwardAndInRValue(ref int a, in int b, int depth)
            {
                if (depth == 0)
                {
                    a += 5;
                    return b;
                }
                int inner = RecurseRefForwardAndInRValue(ref a, b + 1, depth - 1);
                return inner * 10 + b;
            }

            private static int RecurseRefForwardAndRefLocal(ref int a, ref int b, int depth)
            {
                if (depth == 0)
                {
                    a += 4;
                    b += 2;
                    return b;
                }
                int local = b + 1;
                int inner = RecurseRefForwardAndRefLocal(ref a, ref local, depth - 1);
                return inner * 100 + local * 10 + b;
            }

            private static int RecurseInWithArrayElement(int[] items, in int a, in int b, int depth)
            {
                if (depth == 0)
                {
                    items[0] = 7;
                    return a * 10 + b;
                }
                int inner = RecurseInWithArrayElement(items, in a, b + 1, depth - 1);
                return inner * 100 + a * 10 + b;
            }

            private static int CombineIn(in int a, in int b) => a * 10 + b;

            private static int LogStep(int step)
            {
                s_orderLog = s_orderLog * 10 + step;
                return step;
            }

            private static int RecursiveRefReadonlyParam(ref readonly int x)
            {
                if (x <= 0) return 0;
                int inner = RecursiveRefReadonlyParam(x - 1);
                return x + inner;
            }

            private static int ForwardToRefReadonly(ref readonly Point p) => SumPoint(in p);
            private static int ForwardToIn(ref readonly Point p) => ReadInPoint(in p);
            private static int ReadInPoint(in Point p) => p.X * 10 + p.Y;

            private static int ForwardMutableRef(ref int value)
            {
                int before = ReadInt(ref value);
                value += 5;
                int after = ReadInt(in value);
                return before * 100 + after;
            }

            private static T Echo<T>(ref readonly T value) => value;

            private static int CallMutatingStructTwice(ref readonly MutableCounter counter)
            {
                int first = counter.Increment();
                int second = counter.NextValue;
                return first * 100 + second * 10 + counter.Peek();
            }

            private static int CallNestedMutatingStructTwice(ref readonly NestedCounter nested)
            {
                int first = nested.Inner.Increment();
                int second = nested.Inner.Increment();
                return first * 1000 + second * 100 + nested.Inner.Peek() * 10 + nested.Tag;
            }

            private static int RecursiveRead(int n)
            {
                if (n <= 0) return 0;
                int before = ReadInt(ref n);
                int inner = RecursiveRead(n - 1);
                int after = ReadInt(ref n);
                return before + after + inner;
            }

            public static int TestPrimitivesAndCallForms()
            {
                int local = 10;
                int[] arr = new int[] { 20, 30 };

                int r1 = ReadInt(ref local);          // 11
                int r2 = ReadInt(in local);           // 11
                int r3 = ReadInt(local);              // 11
                int r4 = ReadInt(41);                 // 42
                int r5 = ReadInt(ref s_staticInt);    // 16
                int r6 = ReadInt(ref arr[0]);         // 21
                int r7 = ReadInt(in arr[1]);          // 31
                int r8 = ReadOptional();              // 10
                int r9 = ExportedDouble(ref local);   // 20

                return r1 + r2 + r3 + r4 + r5 + r6 + r7 + r8 + r9;
            }

            public static BigInteger TestBigInteger()
            {
                BigInteger value = 1000000000000000000;
                return ReadBigInt(ref value) + ReadBigInt(in value);
            }

            public static string TestString()
            {
                string greeting = "neo";
                return ReadString(ref greeting) + ReadString(in greeting);
            }

            public static int TestStructsAndForwarding()
            {
                Point local = new Point(2, 5);
                Point[] points = new Point[] { new Point(10, 20) };

                int a = SumPoint(ref local);                          // 7
                int b = SumPoint(in local);                           // 7
                int c = SumPoint(local);                              // 7
                int d = SumPoint(new Point(4, 6));                    // 10
                int e = SumPoint(ref s_staticPoint);                  // 15
                int f = SumPoint(ref points[0]);                      // 30
                int g = SumPointNamed(scale: 2, p: ref local);        // 14
                int h = ForwardToRefReadonly(ref local);              // 7
                int i = ForwardToIn(ref local);                       // 25

                return a + b + c + d + e + f + g + h + i;
            }

            public static int TestStructDefensiveCopy()
            {
                MutableCounter counter = new MutableCounter { Value = 1 };
                int direct = CallMutatingStructTwice(ref counter);    // 221

                NestedCounter nested = new NestedCounter
                {
                    Inner = new MutableCounter { Value = 2 },
                    Tag = 7
                };
                int nestedResult = CallNestedMutatingStructTwice(in nested); // 3327

                return direct * 100000 + counter.Value * 10000 + nestedResult + nested.Inner.Value;
            }

            public static int TestClassAndConstructor()
            {
                Point p = new Point(3, 5);
                int v = 100;
                ItemBox box = new ItemBox(ref p, in v);
                return ReadBox(ref box);
            }

            public int TestInstanceFields()
            {
                return ReadInt(ref _instanceInt) + SumPoint(ref _instancePoint);
            }

            public static int TestVirtualAndOverride()
            {
                Point p = new Point(4, 5);
                BaseReader baseReader = new BaseReader();
                BaseReader derivedReader = new DerivedReader();
                return baseReader.Compute(ref p) * 100 + derivedReader.Compute(in p);
            }

            public static int TestGenericAndLocalAndDelegate()
            {
                int n = 7;
                Point p = new Point(6, 8);
                int gInt = Echo(ref n);                 // 7
                Point gPoint = Echo(in p);              // (6, 8)

                static int LocalSum(ref readonly Point pt) => pt.X * 2 + pt.Y;
                int localResult = LocalSum(ref p);      // 20

                PointReader methodGroup = SumPoint;
                PointReader lambda = (ref readonly pt) => pt.X + pt.Y * 2;
                int delResult = methodGroup(ref p) + lambda(in p); // 14 + 22 = 36

                return gInt + gPoint.X + gPoint.Y + localResult + delResult;
            }

            public static int TestForwardMutableRef()
            {
                int value = 10;
                int result = ForwardMutableRef(ref value); // 1116
                return result * 100 + value;               // 111615
            }

            public static int TestRecursiveRefReadonly()
            {
                int v = 4;
                return RecursiveRead(3) * 100 + RecursiveRefReadonlyParam(in v); // 18 * 100 + 10 = 1810
            }

            public static int TestClassStructMutation()
            {
                CounterHolder holder = new CounterHolder
                {
                    Counter = new MutableCounter { Value = 1 }
                };
                int direct = MutateClassStructField(ref holder); // 233, holder.Counter.Value == 3

                StructWithHolder wrapper = new StructWithHolder { Holder = holder };
                int nested = MutateStructWithClassHolder(in wrapper); // 4, holder.Counter.Value == 4

                return direct * 100 + nested * 10 + holder.Counter.Value; // 23344
            }

            public static int TestStaticFieldAliasing()
            {
                s_aliasVal = 1;
                int r1 = ReadAfterStaticWrite(ref s_aliasVal);    // 99
                s_aliasVal = 2;
                int r2 = ReadAfterStaticWrite(in s_aliasVal);     // 99
                s_aliasVal = 3;
                int r3 = ReadAfterStaticWrite(s_aliasVal);        // 99
                s_aliasVal = 4;
                int r4 = ReadAfterStaticWriteIn(in s_aliasVal);   // 66
                s_aliasVal = 5;
                int r5 = ReadAfterStaticWriteIn(s_aliasVal);      // 66
                const int ConstVal = 7;
                int r6 = ReadAfterStaticWrite(ConstVal);          // 7
                return r1 + r2 + r3 + r4 + r5 + r6;               // 436
            }

            public static int TestSameVariableAliasing()
            {
                int v1 = 1;
                int r1 = WriteFirstReadSecond(ref v1, ref v1);    // 99, v1 == 99
                int v2 = 2;
                int r2 = WriteFirstReadSecond(ref v2, in v2);     // 99, v2 == 99
                int v3 = 3;
                int r3 = WriteFirstReadSecond(ref v3, v3);        // 99, v3 == 99

                int v4 = 4;
                int r4 = ReadFirstWriteSecond(ref v4, ref v4);    // 99, v4 == 99
                int v5 = 5;
                int r5 = ReadFirstWriteSecond(in v5, ref v5);     // 99, v5 == 99
                int v6 = 6;
                int r6 = ReadFirstWriteSecond(v6, ref v6);        // 99, v6 == 99

                int x = 10;
                int y = 20;
                int r7 = WriteFirstReadSecond(ref x, in y);       // 20, x == 99, y == 20

                int v8 = 7;
                int r8 = OutFirstReadSecond(out v8, ref v8);      // 799, v8 == 99

                byte b = 1;
                int r9 = WriteByteReadInt(ref b, b);              // 1 (temp conversion), b == 99

                return (r1 == 99 && v1 == 99 ? 1 : 0)
                    + (r2 == 99 && v2 == 99 ? 2 : 0)
                    + (r3 == 99 && v3 == 99 ? 4 : 0)
                    + (r4 == 99 && v4 == 99 ? 8 : 0)
                    + (r5 == 99 && v5 == 99 ? 16 : 0)
                    + (r6 == 99 && v6 == 99 ? 32 : 0)
                    + (r7 == 20 && x == 99 && y == 20 ? 64 : 0)
                    + (r8 == 799 && v8 == 99 ? 128 : 0)
                    + (r9 == 1 && b == 99 ? 256 : 0);             // 511
            }

            public static int TestStructAndInstanceAliasing()
            {
                MutableCounter c1 = new MutableCounter { Value = 1 };
                int r1 = WriteStructReadSecond(ref c1, ref c1);   // 99, c1.Value == 99

                MutableCounter c2 = new MutableCounter { Value = 2 };
                int r2 = WriteStructReadSecond(ref c2, c2);       // 99, c2.Value == 99

                MutableCounter c3 = new MutableCounter { Value = 3 };
                int r3 = ReassignStructReadSecond(ref c3, c3);    // 77, c3.Value == 77

                IntBox box = new IntBox { Value = 1 };
                int r4 = WriteFirstReadSecond(ref box.Value, box.Value); // 99, box.Value == 99

                IntBox box2 = new IntBox { Value = 11 };
                int r5 = ForwardReadInstanceField(box2, in box2.Value);  // 55, box2.Value == 55

                s_aliasVal = 1;
                int r6 = WriteFirstReadSecond(ref s_aliasVal, s_aliasVal); // 99, s_aliasVal == 99

                return (r1 == 99 && c1.Value == 99 ? 1 : 0)
                    + (r2 == 99 && c2.Value == 99 ? 2 : 0)
                    + (r3 == 77 && c3.Value == 77 ? 4 : 0)
                    + (r4 == 99 && box.Value == 99 ? 8 : 0)
                    + (r5 == 55 && box2.Value == 55 ? 16 : 0)
                    + (r6 == 99 && s_aliasVal == 99 ? 32 : 0);    // 63
            }

            public int TestNestedAndEdgeCases()
            {
                // Nested call where inner sets instance binding and outer passes rvalue
                int nested = ReadInt(ReadInt(ref _instanceInt));  // 9 -> 10 -> 11

                // Evaluation order for multiple rvalue in arguments
                s_orderLog = 0;
                int eval = CombineIn(LogStep(1), LogStep(2));     // 12, s_orderLog == 12

                // Multi-parameter optional default and params
                int opt = SumWithOptional(3);                     // 10
                int prms = SumWithParams(3, 1, 2, 4);             // 21

                // Virtual aliasing with static field and base rvalue preservation
                BaseReader bReader = new BaseReader();
                BaseReader dReader = new DerivedReader();
                s_aliasVal = 5;
                int v1 = bReader.ReadAfterStatic(s_aliasVal);     // 88
                s_aliasVal = 6;
                int v2 = dReader.ReadAfterStatic(in s_aliasVal);  // 78
                Point pt = new Point(4, 5);
                int v3 = ((DerivedReader)dReader).ComputeWithBaseRValue(in pt); // 3 + 40 = 43

                // Delegate invoked with instance field then local
                PointReader del = SumPoint;
                int d1 = del(ref _instancePoint);                 // 7
                int d2 = del(ref pt);                             // 9

                // Generic rvalue and instance field
                int g1 = Echo(123);                               // 123
                Point g2 = Echo(new Point(4, 5));                 // 9
                int g3 = Echo(ref _instanceInt);                  // 9

                // Metadata static field as rvalue and parenthesized lvalue
                int emptyLen = ReadString(string.Empty).Length;   // 1
                int paren = ReadInInt(in (_instanceInt));         // 10

                // Internal calls to exported methods
                int expStatic = ExportedMixed(1, 2, 3, 4);        // 1234
                int expInst = ExportedInstanceMixed(1, ref _instanceInt, 2); // 9192

                return (nested == 11 ? 1 : 0)
                    + (eval == 12 && s_orderLog == 12 ? 2 : 0)
                    + (opt == 10 && prms == 21 ? 4 : 0)
                    + (v1 == 88 && v2 == 78 && v3 == 43 ? 8 : 0)
                    + (d1 == 7 && d2 == 9 ? 16 : 0)
                    + (g1 == 123 && g2.X + g2.Y == 9 && g3 == 9 ? 32 : 0)
                    + (emptyLen == 1 && paren == 10 ? 64 : 0)
                    + (expStatic == 1234 && expInst == 9192 ? 128 : 0); // 255
            }

            public static int TestArrayElementAliasing()
            {
                int[] ints1 = new int[] { 1, 2 };
                int r1 = MutateIntArrayAndReadIn(ints1, in ints1[0]);           // 99

                int[] ints2 = new int[] { 1, 2 };
                int r2 = MutateIntArrayAndRead(ints2, ref ints2[0]);            // 99

                int[] ints3 = new int[] { 1, 2 };
                int r3 = MutateIntArrayAndRead(ints3, ints3[0]);                // 99

                int[] ints4 = new int[] { 1, 2 };
                int r4 = MutateIntArrayAndReadIn(ints4, in (ints4[0]));         // 99

                int[] ints5 = new int[] { 1, 2 };
                int r5 = ForwardIntArrayElement(ints5, in ints5[0]);            // 99

                s_items = new int[] { 10, 20 };
                int r6 = MutateStaticIntArrayAndRead(in s_items[0]);            // 88

                byte[] bytes1 = new byte[] { 5, 6 };
                int r7 = MutateByteArrayAndReadIn(bytes1, in bytes1[0]);        // 99

                byte[] bytes2 = new byte[] { 5, 6 };
                int r8 = MutateByteArrayAndRead(bytes2, ref bytes2[0]);         // 99

                byte[] bytes3 = new byte[] { 5, 6 };
                int r9 = MutateByteArrayAndReadWidened(bytes3, bytes3[0]);      // 5 (temp copy)

                MutableCounter[] counters1 = new MutableCounter[] { new MutableCounter { Value = 1 } };
                int r10 = MutateStructArrayFieldAndRead(counters1, in counters1[0]); // 99

                MutableCounter[] counters2 = new MutableCounter[] { new MutableCounter { Value = 1 } };
                int r11 = ReplaceStructArrayElementAndRead(counters2, ref counters2[0]); // 77

                MutableCounter[] counters3 = new MutableCounter[] { new MutableCounter { Value = 1 } };
                int r12 = DefensiveCopyStructArrayElement(counters3, in counters3[0]); // 21

                string[] strings = new string[] { "before" };
                string r13 = MutateStringArrayAndRead(strings, in strings[0]);  // "after"

                int[] evalArr = new int[] { 10, 20 };
                int idx = 0;
                int r14 = ReadIntElementWithSideEffect(in evalArr[idx], MutateArrayAndIndex(ref evalArr, ref idx)); // 42

                int[,] matrix = new int[,] { { 3, 4 }, { 5, 6 } };
                int r15 = ReadInInt(in matrix[1, 0]);                           // 6

                string[] items = { "before" };
                string r16 = MutateStringArrayAndRead(items, in items[0]!);     // "after"

                s_items = new int[] { 10, 20 };
                int r17 = MutateStaticIntArrayAndRead(in (s_items[0]!));        // 88

                return (r1 == 99 ? 1 : 0)
                    + (r2 == 99 ? 2 : 0)
                    + (r3 == 99 ? 4 : 0)
                    + (r4 == 99 ? 8 : 0)
                    + (r5 == 99 ? 16 : 0)
                    + (r6 == 88 ? 32 : 0)
                    + (r7 == 99 ? 64 : 0)
                    + (r8 == 99 ? 128 : 0)
                    + (r9 == 5 && bytes3[0] == 99 ? 256 : 0)
                    + (r10 == 99 ? 512 : 0)
                    + (r11 == 77 ? 1024 : 0)
                    + (r12 == 21 ? 2048 : 0)
                    + (r13 == "after" ? 4096 : 0)
                    + (r14 == 42 && idx == 1 && evalArr[0] == 999 ? 8192 : 0)
                    + (r15 == 6 ? 16384 : 0)
                    + (r16 == "after" ? 32768 : 0)
                    + (r17 == 88 ? 65536 : 0);                                  // 131071
            }

            public static int TestArrayElementBoundsProbe(bool singleParam, bool nullArray)
            {
                int[] items = nullArray ? null! : new int[] { 10, 20 };
                return singleParam ? IgnoreSingleInElement(in items[5]) : IgnoreInElement(in items[5], 1);
            }

            public static int TestRecursiveMixedByRef()
            {
                // Forward in a (static field), pass b + 1 for in b (depth 2: b=1 -> 2 -> 3)
                // depth 0: s_aliasVal=9, returns 93
                // depth 1: returns 9392
                // depth 2: returns 939291
                s_aliasVal = 1;
                int r1 = RecurseInForwardAndRValue(in s_aliasVal, 1, 2);        // 939291

                // Forward in a (static field), pass in local for in b (depth 2: b=1 -> 3 -> 5)
                // depth 0: s_aliasVal=8, returns 85
                // depth 1: returns 8583
                // depth 2: returns 858381
                s_aliasVal = 1;
                int r2 = RecurseInForwardAndLocal(in s_aliasVal, 1, 2);         // 858381

                // Forward ref a, pass b + 1 for in b with distinct x, y (x=1, y=2, depth=2)
                // depth 0: a=6, returns 4
                // depth 1: returns 43
                // depth 2: returns 432, x==6, y==2
                int x1 = 1;
                int y1 = 2;
                int r3 = RecurseRefForwardAndInRValue(ref x1, in y1, 2);        // 432

                // Forward ref a, pass b + 1 for in b with ALIASED (ref x, in x) (x=1, depth=2)
                // depth 0: a=6, b is temp 3 -> returns 3
                // depth 1: b is temp 2 -> returns 32
                // depth 2: b aliases a (which is now 6!) -> returns 326, x==6
                int x2 = 1;
                int r4 = RecurseRefForwardAndInRValue(ref x2, in x2, 2);        // 326

                // Forward ref a, pass b + 1 for in b with ALIASED static field (s_aliasVal=1, depth=2)
                // depth 0: s_aliasVal=6, b is temp 3 -> returns 3
                // depth 1: b is temp 2 -> returns 32
                // depth 2: b aliases s_aliasVal (6) -> returns 326, s_aliasVal==6
                s_aliasVal = 1;
                int r5 = RecurseRefForwardAndInRValue(ref s_aliasVal, in s_aliasVal, 2); // 326

                // Forward ref a, pass ref local for ref b with ALIASED (ref x, ref x) (x=1, depth=1)
                // depth 1: local = b + 1 = 2; calls depth 0 with (ref a, ref local)
                // depth 0: a += 4 (x=5), local += 2 (local=4), returns 4
                // depth 1: inner=4, local=4, b aliases a (x=5) -> 4*100 + 4*10 + 5 = 445, x==5
                int x3 = 1;
                int r6 = RecurseRefForwardAndRefLocal(ref x3, ref x3, 1);       // 445

                // Forward in a (array element), pass b + 1 for in b (depth 2: b=1 -> 2 -> 3)
                // depth 0: items[0]=7, returns 73
                // depth 1: returns 7372
                // depth 2: returns 737271
                int[] arr = new int[] { 1 };
                int r7 = RecurseInWithArrayElement(arr, in arr[0], 1, 2);       // 737271

                return (r1 == 939291 && s_aliasVal == 6 ? 1 : 0)
                    + (r2 == 858381 ? 2 : 0)
                    + (r3 == 432 && x1 == 6 && y1 == 2 ? 4 : 0)
                    + (r4 == 326 && x2 == 6 ? 8 : 0)
                    + (r5 == 326 ? 16 : 0)
                    + (r6 == 445 && x3 == 5 ? 32 : 0)
                    + (r7 == 737271 && arr[0] == 7 ? 64 : 0);                   // 127
            }
        }
        """;

    private const string FromEndAndIndirectRecursionSource = """
        using Neo.SmartContract.Framework;
        using System;

        public class RefReadonlyRegressionContract : SmartContract
        {
            public struct MutableCounter
            {
                public int Value;

                public int Increment()
                {
                    Value++;
                    return Value;
                }
            }

            private class IntBox
            {
                public int Value;
            }

            private delegate int IndirectIntOp(in int x, int n);

            private static int s_aliasVal = 1;
            private static int[] s_items = new int[] { 10, 20 };
            private static int[,] s_matrix = new int[,] { { 1, 2 }, { 3, 4 } };
            private static int s_indexTrace = 0;

            private static int MutateIntArrayAndReadIn(int[] items, in int x)
            {
                items[0] = 99;
                return x;
            }

            private static int MutateStaticIntArrayAndRead(ref readonly int x)
            {
                s_items[0] = 88;
                return x;
            }

            private static int MutateAtIndexAndReadIn(int[] items, int idx, in int x)
            {
                items[idx] = 42;
                return x;
            }

            private static int MutateLastByteAndReadIn(byte[] items, in byte x)
            {
                items[items.Length - 1] = 88;
                return x;
            }

            private static int MutateLastStructFieldAndRead(MutableCounter[] items, in MutableCounter c)
            {
                items[items.Length - 1].Value = 99;
                return c.Value;
            }

            private static int ReplaceLastStructAndRead(MutableCounter[] items, ref readonly MutableCounter c)
            {
                items[items.Length - 1] = new MutableCounter { Value = 77 };
                return c.Value;
            }

            private static int DefensiveCopyLastStruct(MutableCounter[] items, in MutableCounter c)
            {
                int first = c.Increment();
                return first * 10 + items[items.Length - 1].Value;
            }

            private static int ReadIntElementWithSideEffect(in int x, int dummy) => x + dummy * 0;

            private static int MutateArrayAndFromEnd(ref int[] items, ref int distance)
            {
                items[2] = 55;
                distance = 2;
                items = new int[] { 999, 888, 777 };
                return 0;
            }

            private static int IgnoreInElement(in int x, int dummy) => dummy;
            private static int IgnoreSingleInElement(in int x) => 7;

            private static int MutateMatrixAndReadIn(int[,] matrix, in int x)
            {
                matrix[1, 0] = 99;
                return x;
            }

            private static int MutateMatrixAndReadRefReadonly(int[,] matrix, ref readonly int x)
            {
                matrix[1, 0] = 77;
                return x;
            }

            private static int MutateStaticMatrixAndRead(ref readonly int x)
            {
                s_matrix[1, 0] = 88;
                return x;
            }

            private static int MutateCubeAndReadIn(int[,,] cube, in int x)
            {
                cube[1, 0, 2] = 66;
                return x;
            }

            private static int MutateByteMatrixAndReadIn(byte[,] bytes, in byte x)
            {
                bytes[1, 0] = 55;
                return x;
            }

            private static string MutateStringMatrixAndReadIn(string[,] grid, in string x)
            {
                grid[1, 0] = "after";
                return x;
            }

            private static int MutateStructMatrixFieldAndRead(MutableCounter[,] counters, in MutableCounter c)
            {
                counters[1, 0].Value = 99;
                return c.Value;
            }

            private static int ReplaceStructMatrixAndRead(MutableCounter[,] counters, ref readonly MutableCounter c)
            {
                counters[1, 0] = new MutableCounter { Value = 77 };
                return c.Value;
            }

            private static int DefensiveCopyStructMatrix(MutableCounter[,] counters, in MutableCounter c)
            {
                int first = c.Increment();
                return first * 10 + counters[1, 0].Value;
            }

            private static int TraceIndex(int value, int digit)
            {
                s_indexTrace = s_indexTrace * 10 + digit;
                return value;
            }

            private static int MutateMatrixAndIndices(ref int[,] matrix, ref int row, ref int col)
            {
                s_indexTrace = s_indexTrace * 10 + 3;
                matrix[1, 0] = 55;
                row = 0;
                col = 1;
                matrix = new int[,] { { 999, 888 }, { 777, 666 } };
                return 0;
            }

            private static int RecurseInWithMatrixElement(int[,] matrix, in int a, in int b, int depth)
            {
                if (depth == 0)
                {
                    matrix[1, 0] = 7;
                    return a * 10 + b;
                }
                int inner = RecurseInWithMatrixElement(matrix, in a, b + 1, depth - 1);
                return inner * 100 + a * 10 + b;
            }

            private static int IndirectA(in int x, int n)
            {
                if (n == 0) return x;
                IndirectB(n - 1);
                return x;
            }

            private static int IndirectB(int n) => IndirectA(42, n);

            private static int ThreeWayA(in int x, int n)
            {
                if (n == 0) return x;
                int inner = ThreeWayB(n - 1);
                return inner * 100 + x;
            }

            private static int ThreeWayB(int n) => ThreeWayC(n);
            private static int ThreeWayC(int n) => ThreeWayA(42, n);

            private static int IndirectStaticAliasA(in int x, int n)
            {
                if (n == 0) return x * 100 + s_aliasVal;
                int inner = IndirectStaticAliasB(n - 1);
                return inner * 100 + x;
            }

            private static int IndirectStaticAliasB(int n)
            {
                s_aliasVal = 99;
                return IndirectStaticAliasA(42, n);
            }

            private static int IndirectStaticMutateInInnerA(in int x, int n)
            {
                if (n == 0)
                {
                    s_aliasVal = 88;
                    return x;
                }
                int inner = IndirectStaticMutateInInnerB(n - 1);
                return inner * 100 + x;
            }

            private static int IndirectStaticMutateInInnerB(int n) => IndirectStaticMutateInInnerA(42, n);

            private static int IndirectLocalCallerA(in int x, int n)
            {
                if (n == 0) return x;
                int inner = IndirectLocalCallerB(n - 1);
                return inner * 100 + x;
            }

            private static int IndirectLocalCallerB(int n)
            {
                int localB = 42;
                int r = IndirectLocalCallerA(in localB, n);
                return r * 100 + localB;
            }

            private static int IndirectAliasedLocalA(in int x, ref int y, int n)
            {
                if (n == 0)
                {
                    y = 99;
                    return x;
                }
                int inner = IndirectAliasedLocalB(n - 1);
                return inner * 100 + x;
            }

            private static int IndirectAliasedLocalB(int n)
            {
                int localB = 42;
                int r = IndirectAliasedLocalA(in localB, ref localB, n);
                return r * 100 + localB;
            }

            private static int DelegateIndirectA(in int x, int n)
            {
                if (n == 0) return x;
                IndirectIntOp d = DelegateIndirectA;
                int inner = DelegateIndirectB(d, n - 1);
                return inner * 100 + x;
            }

            private static int DelegateIndirectB(IndirectIntOp d, int n) => d(42, n);

            private static int DelegateInvokeIndirectA(in int x, int n)
            {
                if (n == 0) return x;
                IndirectIntOp d = DelegateInvokeIndirectA;
                int inner = DelegateInvokeIndirectB(d, n - 1);
                return inner * 100 + x;
            }

            private static int DelegateInvokeIndirectB(IndirectIntOp d, int n) => d.Invoke(42, n);

            private static int DelegateEntryToDirectA(in int x, int n)
            {
                if (n == 0) return x;
                int inner = DelegateEntryToDirectB(n - 1);
                return inner * 100 + x;
            }

            private static int DelegateEntryToDirectB(int n) => DelegateEntryToDirectA(42, n);

            private static int GenericCrossTypeA<T>(in T x, int n)
            {
                if (n == 0) return 1;
                int inner = GenericCrossTypeA<string>("hi", 0);
                return inner * 10 + (x is int v ? v : 0);
            }

            private static int NestedArgBindingCheck(in int x, int y) => x * 100 + y;

            public static int TestFromEndArrayElementAliasing()
            {
                // Exact single-element ^1 case
                int[] single = new int[] { 1 };
                int r1 = MutateAtIndexAndReadIn(single, 0, in single[^1]);      // 42

                // Multi-element ^1
                int[] multi = new int[] { 10, 20, 30 };
                int r2 = MutateAtIndexAndReadIn(multi, 2, in multi[^1]);        // 42

                // Runtime distance ^n
                int[] dyn = new int[] { 10, 20, 30 };
                int dist = 2;
                int r3 = MutateAtIndexAndReadIn(dyn, 1, in dyn[^dist]);         // 42

                // Single-parameter call (ProcessByRefArrayElement without CaptureByRefArgument)
                s_items = new int[] { 10, 20 };
                int r4 = MutateStaticIntArrayAndRead(in s_items[^2]);           // 88

                // Index variable from start
                int[] idxArr = new int[] { 1, 2 };
                Index startIdx = 0;
                int r5 = MutateIntArrayAndReadIn(idxArr, in idxArr[startIdx]);  // 99

                // Conditional Index expression (both branches)
                int[] condArr1 = new int[] { 1, 2 };
                bool useFromEnd = true;
                int r6 = MutateAtIndexAndReadIn(condArr1, 1, in condArr1[useFromEnd ? ^1 : 0]); // 42
                int[] condArr2 = new int[] { 1, 2 };
                useFromEnd = false;
                int r7 = MutateAtIndexAndReadIn(condArr2, 0, in condArr2[useFromEnd ? ^1 : 0]); // 42

                // byte[] with ^1
                byte[] bytes = new byte[] { 5, 6 };
                int r8 = MutateLastByteAndReadIn(bytes, in bytes[^1]);          // 88

                // struct[] with ^1 (field mutation, element replacement, defensive copy)
                MutableCounter[] counters1 = new MutableCounter[]
                {
                    new MutableCounter { Value = 1 },
                    new MutableCounter { Value = 2 }
                };
                int r9 = MutateLastStructFieldAndRead(counters1, in counters1[^1]); // 99

                MutableCounter[] counters2 = new MutableCounter[]
                {
                    new MutableCounter { Value = 1 },
                    new MutableCounter { Value = 2 }
                };
                int r10 = ReplaceLastStructAndRead(counters2, ref counters2[^1]); // 77

                MutableCounter[] counters3 = new MutableCounter[]
                {
                    new MutableCounter { Value = 1 },
                    new MutableCounter { Value = 2 }
                };
                int r11 = DefensiveCopyLastStruct(counters3, in counters3[^1]); // 32

                // Evaluation order when a later argument mutates items and distance
                int[] evalArr = new int[] { 10, 20, 30 };
                int evalDist = 1;
                int r12 = ReadIntElementWithSideEffect(in evalArr[^evalDist], MutateArrayAndFromEnd(ref evalArr, ref evalDist)); // 55

                return (r1 == 42 ? 1 : 0)
                    + (r2 == 42 ? 2 : 0)
                    + (r3 == 42 ? 4 : 0)
                    + (r4 == 88 ? 8 : 0)
                    + (r5 == 99 ? 16 : 0)
                    + (r6 == 42 ? 32 : 0)
                    + (r7 == 42 ? 64 : 0)
                    + (r8 == 88 ? 128 : 0)
                    + (r9 == 99 ? 256 : 0)
                    + (r10 == 77 ? 512 : 0)
                    + (r11 == 32 && counters3[1].Value == 2 ? 1024 : 0)
                    + (r12 == 55 && evalDist == 2 && evalArr[0] == 999 ? 2048 : 0); // 4095
            }

            public static int TestFromEndArrayBoundsProbe(bool singleParam, bool nullArray, int distance)
            {
                int[] items = nullArray ? null! : new int[] { 10, 20 };
                return singleParam ? IgnoreSingleInElement(in items[^distance]) : IgnoreInElement(in items[^distance], 1);
            }

            public static int TestMultidimensionalArrayElementAliasing()
            {
                // 2D int[,] with `in`
                int[,] m1 = new int[,] { { 1, 2 }, { 3, 4 } };
                int r1 = MutateMatrixAndReadIn(m1, in m1[1, 0]);                                // 99

                // 2D int[,] with `ref readonly` (both `ref` and implicit call forms)
                int[,] m2 = new int[,] { { 1, 2 }, { 3, 4 } };
                int r2 = MutateMatrixAndReadRefReadonly(m2, ref m2[1, 0]);                      // 77
                int[,] m3 = new int[,] { { 1, 2 }, { 3, 4 } };
                int r3 = MutateMatrixAndReadRefReadonly(m3, m3[1, 0]);                          // 77

                // Single-parameter call (ProcessByRefArrayElement without CaptureByRefArgument)
                s_matrix = new int[,] { { 1, 2 }, { 3, 4 } };
                int r4 = MutateStaticMatrixAndRead(in s_matrix[1, 0]);                          // 88

                // 3D int[,,]
                int[,,] cube = new int[,,]
                {
                    { { 1, 2, 3 }, { 4, 5, 6 } },
                    { { 7, 8, 9 }, { 10, 11, 12 } }
                };
                int r5 = MutateCubeAndReadIn(cube, in cube[1, 0, 2]);                           // 66

                // 2D byte[,] (both initializer and allocated NEWBUFFER forms)
                byte[,] b1 = new byte[,] { { 1, 2 }, { 3, 4 } };
                int r6 = MutateByteMatrixAndReadIn(b1, in b1[1, 0]);                            // 55
                byte[,] b2 = new byte[2, 2];
                b2[1, 0] = 9;
                int r7 = MutateByteMatrixAndReadIn(b2, in b2[1, 0]);                            // 55

                // 2D string[,]
                string[,] grid = new string[,] { { "a", "b" }, { "before", "d" } };
                string s8 = MutateStringMatrixAndReadIn(grid, in grid[1, 0]);                   // "after"

                // 2D struct[,] (field mutation, replacement, defensive copy)
                MutableCounter[,] c1 = new MutableCounter[,]
                {
                    { new MutableCounter { Value = 1 }, new MutableCounter { Value = 2 } },
                    { new MutableCounter { Value = 3 }, new MutableCounter { Value = 4 } }
                };
                int r9 = MutateStructMatrixFieldAndRead(c1, in c1[1, 0]);                       // 99

                MutableCounter[,] c2 = new MutableCounter[,]
                {
                    { new MutableCounter { Value = 1 }, new MutableCounter { Value = 2 } },
                    { new MutableCounter { Value = 3 }, new MutableCounter { Value = 4 } }
                };
                int r10 = ReplaceStructMatrixAndRead(c2, ref c2[1, 0]);                         // 77

                MutableCounter[,] c3 = new MutableCounter[,]
                {
                    { new MutableCounter { Value = 1 }, new MutableCounter { Value = 2 } },
                    { new MutableCounter { Value = 3 }, new MutableCounter { Value = 4 } }
                };
                int r11 = DefensiveCopyStructMatrix(c3, in c3[1, 0]);                           // 43 (4 * 10 + 3)

                // Evaluation order & once-only evaluation of indices when a later argument mutates matrix and indices
                s_indexTrace = 0;
                int[,] evalMatrix = new int[,] { { 10, 20 }, { 30, 40 } };
                int row = 1;
                int col = 0;
                int r12 = ReadIntElementWithSideEffect(
                    in evalMatrix[TraceIndex(row, 1), TraceIndex(col, 2)],
                    MutateMatrixAndIndices(ref evalMatrix, ref row, ref col));                  // 55, trace 123

                // Recursive forwarding of multidimensional array element
                int[,] recMatrix = new int[,] { { 1, 2 }, { 3, 4 } };
                int r13 = RecurseInWithMatrixElement(recMatrix, in recMatrix[1, 0], 1, 2);      // 737271

                return (r1 == 99 ? 1 : 0)
                    + (r2 == 77 ? 2 : 0)
                    + (r3 == 77 ? 4 : 0)
                    + (r4 == 88 ? 8 : 0)
                    + (r5 == 66 ? 16 : 0)
                    + (r6 == 55 ? 32 : 0)
                    + (r7 == 55 ? 64 : 0)
                    + (s8 == "after" ? 128 : 0)
                    + (r9 == 99 ? 256 : 0)
                    + (r10 == 77 ? 512 : 0)
                    + (r11 == 43 && c3[1, 0].Value == 3 ? 1024 : 0)
                    + (r12 == 55 && s_indexTrace == 123 && row == 0 && col == 1 && evalMatrix[0, 0] == 999 ? 2048 : 0)
                    + (r13 == 737271 && recMatrix[1, 0] == 7 ? 4096 : 0);                       // 8191
            }

            public static int TestMultidimensionalArrayBoundsProbe(bool singleParam, bool nullArray, int row, int col)
            {
                int[,] matrix = nullArray ? null! : new int[,] { { 1, 2 }, { 3, 4 } };
                return singleParam ? IgnoreSingleInElement(in matrix[row, col]) : IgnoreInElement(in matrix[row, col], 1);
            }

            public static int TestIndirectRecursionByRef()
            {
                // Exact A -> B -> A
                int r1 = IndirectA(7, 1);                                       // 7

                // 3-way A -> B -> C -> A
                int r2 = ThreeWayA(7, 1);                                       // 4207

                // Indirect recursion with static field alias where B mutates s_aliasVal = 99 and calls A(42, 0)
                s_aliasVal = 7;
                int r3 = IndirectStaticAliasA(in s_aliasVal, 1);                // 429999
                int s3 = s_aliasVal;

                // Indirect recursion with static field alias where inner A(42, 0) mutates s_aliasVal = 88
                s_aliasVal = 7;
                int r4 = IndirectStaticMutateInInnerA(in s_aliasVal, 1);        // 4288
                int s4 = s_aliasVal;

                // Indirect recursion where B passes its own local in localB to A(in localB, 0)
                int r5 = IndirectLocalCallerA(7, 1);                            // 424207

                // Indirect recursion where B passes aliased (in localB, ref localB) while outer A has static alias
                s_aliasVal = 13;
                int dummy = 1;
                int r6 = IndirectAliasedLocalA(in s_aliasVal, ref dummy, 1);    // 999913
                int s6 = s_aliasVal;

                // Indirect recursion through delegate (direct call -> B -> d(42, 0))
                int r7 = DelegateIndirectA(7, 1);                               // 4207

                // Indirect recursion starting from delegate (d(7, 1) -> B -> d(42, 0))
                IndirectIntOp d1 = DelegateIndirectA;
                int r8 = d1(7, 1);                                              // 4207

                // Indirect recursion through delegate.Invoke (direct call -> B -> d.Invoke(42, 0))
                int r9 = DelegateInvokeIndirectA(7, 1);                         // 4207

                // Indirect recursion starting from delegate calling direct method (d(7, 1) -> B -> A(42, 0))
                IndirectIntOp d2 = DelegateEntryToDirectA;
                int r10 = d2(7, 1);                                             // 4207

                // Generic cross-type recursion A<int> -> A<string>
                int r11 = GenericCrossTypeA(7, 1);                              // 17

                // Nested call in argument where inner binds instance field and outer passes local
                int local = 12;
                IntBox box = new IntBox { Value = 34 };
                int r12 = NestedArgBindingCheck(in local, NestedArgBindingCheck(in box.Value, 5)); // 12 * 100 + 3405 = 4605

                return (r1 == 7 ? 1 : 0)
                    + (r2 == 4207 ? 2 : 0)
                    + (r3 == 429999 && s3 == 99 ? 4 : 0)
                    + (r4 == 4288 && s4 == 88 ? 8 : 0)
                    + (r5 == 424207 ? 16 : 0)
                    + (r6 == 999913 && s6 == 13 ? 32 : 0)
                    + (r7 == 4207 ? 64 : 0)
                    + (r8 == 4207 ? 128 : 0)
                    + (r9 == 4207 ? 256 : 0)
                    + (r10 == 4207 ? 512 : 0)
                    + (r11 == 17 ? 1024 : 0)
                    + (r12 == 4605 ? 2048 : 0);                                 // 4095
            }
        }
        """;

    private const string RefLocalsAndStructFieldPathsSource = """
        using Neo.SmartContract.Framework;
        using System;

        public class RefLocalsAndStructFieldPathsContract : SmartContract
        {
            public struct S
            {
                public int V;
                public int W;
            }

            public readonly struct ReadOnlyS
            {
                public readonly int V;
                public ReadOnlyS(int v)
                {
                    V = v;
                }
            }

            public struct Outer
            {
                public S Inner;
                public int Tag;
            }

            public class IntBox
            {
                public int Value;
            }

            public class StructBox
            {
                public S Value;
                public Outer Outer;
            }

            private static int s_staticInt = 1;
            private static S s_staticS = new S { V = 1, W = 2 };
            private static Outer s_staticOuter = new Outer { Inner = new S { V = 1, W = 2 }, Tag = 3 };
            private S _instanceS = new S { V = 1, W = 2 };

            private static int ReadArrayIn(int[] a, in int x)
            {
                a[0] = 42;
                return x;
            }

            private static int ReadArrayRefReadonly(int[] a, ref readonly int x)
            {
                a[0] = 43;
                return x;
            }

            private static int ReadArrayAtIn(int[] a, int idx, in int x)
            {
                a[idx] = 44;
                return x;
            }

            private static int ReadMatrixIn(int[,] m, in int x)
            {
                m[1, 0] = 45;
                return x;
            }

            private static int ReadMatrixRefReadonly(int[,] m, ref readonly int x)
            {
                m[1, 0] = 46;
                return x;
            }

            private static int ReadBoxIn(IntBox box, in int x)
            {
                box.Value = 47;
                return x;
            }

            private static int ReadBoxRefReadonly(IntBox box, ref readonly int x)
            {
                box.Value = 48;
                return x;
            }

            private static int WriteRefReadIn(ref int a, in int b)
            {
                a = 49;
                return b;
            }

            private static int ReadAfterStaticIn(in int x)
            {
                s_staticInt = 50;
                return x;
            }

            private static int ReadAfterStaticRefReadonly(ref readonly int x)
            {
                s_staticInt = 51;
                return x;
            }

            private static int ReplaceStructReadIn(ref S s, in int x)
            {
                s = new S { V = 42, W = 84 };
                return x;
            }

            private static int ReplaceStructReadRefReadonly(ref S s, ref readonly int x)
            {
                s = new S { V = 43, W = 86 };
                return x;
            }

            private static int ReadInThenReplaceStruct(in int x, ref S s)
            {
                s = new S { V = 44, W = 88 };
                return x;
            }

            private static int OutStructReadIn(out S s, in int x)
            {
                int before = x;
                s = new S { V = 45, W = 90 };
                return before * 100 + x;
            }

            private static int ReplaceReadOnlyStructReadIn(ref ReadOnlyS s, in int x)
            {
                s = new ReadOnlyS(46);
                return x;
            }

            private static int ReplaceStructArrayReadIn(S[] ss, in int x)
            {
                ss[0] = new S { V = 42, W = 84 };
                return x;
            }

            private static int ReplaceStructArrayReadRefReadonly(S[] ss, ref readonly int x)
            {
                ss[0] = new S { V = 43, W = 86 };
                return x;
            }

            private static int ReplaceStructArrayLastReadIn(S[] ss, in int x)
            {
                ss[^1] = new S { V = 44, W = 88 };
                return x;
            }

            private static int ReplaceStructGridReadIn(S[,] grid, in int x)
            {
                grid[1, 0] = new S { V = 45, W = 90 };
                return x;
            }

            private static int ReplaceStructGridReadRefReadonly(S[,] grid, ref readonly int x)
            {
                grid[1, 0] = new S { V = 46, W = 92 };
                return x;
            }

            private static int ReplaceBoxStructReadIn(StructBox box, in int x)
            {
                box.Value = new S { V = 42, W = 84 };
                return x;
            }

            private static int ReplaceBoxStructReadRefReadonly(StructBox box, ref readonly int x)
            {
                box.Value = new S { V = 43, W = 86 };
                return x;
            }

            private static int ReplaceBoxOuterReadIn(StructBox box, in int x)
            {
                box.Outer = new Outer { Inner = new S { V = 52, W = 1 }, Tag = 9 };
                return x;
            }

            private static int ReplaceBoxOuterInnerReadIn(StructBox box, in int x)
            {
                box.Outer.Inner = new S { V = 53, W = 2 };
                return x;
            }

            private static int ReplaceBoxOuterReadRefReadonly(StructBox box, ref readonly int x)
            {
                box.Outer = new Outer { Inner = new S { V = 54, W = 3 }, Tag = 9 };
                return x;
            }

            private static int ReplaceOuterReadIn(ref Outer o, in int x)
            {
                o = new Outer { Inner = new S { V = 55, W = 4 }, Tag = 9 };
                return x;
            }

            private static int ReplaceOuterInnerReadIn(ref Outer o, in int x)
            {
                o.Inner = new S { V = 56, W = 5 };
                return x;
            }

            private static int ReplaceOuterReadRefReadonly(ref Outer o, ref readonly int x)
            {
                o = new Outer { Inner = new S { V = 57, W = 6 }, Tag = 9 };
                return x;
            }

            private static int ReplaceStaticStructReadIn(in int x)
            {
                s_staticS = new S { V = 61, W = 1 };
                return x;
            }

            private static int ReplaceStaticStructReadRefReadonly(ref readonly int x)
            {
                s_staticS = new S { V = 62, W = 2 };
                return x;
            }

            private static int ReplaceStaticOuterReadIn(in int x)
            {
                s_staticOuter = new Outer { Inner = new S { V = 63, W = 3 }, Tag = 8 };
                return x;
            }

            private static int ReplaceStaticOuterInnerReadIn(in int x)
            {
                s_staticOuter.Inner = new S { V = 64, W = 4 };
                return x;
            }

            private int ReplaceInstanceStructReadIn(in int x)
            {
                _instanceS = new S { V = 65, W = 5 };
                return x;
            }

            private static int ForwardStructRef(ref S s)
                => ReplaceStructReadIn(ref s, in s.V);

            private static int InvokeAndReadIn(Action action, in int x)
            {
                action();
                return x;
            }

            private static int ReadWithSideEffect(in int x, int dummy) => x + dummy * 0;

            private static int MutateStructArrayAndIndex(ref S[] ss, ref int idx)
            {
                ss[0] = new S { V = 71, W = 0 };
                idx = 1;
                ss = new S[] { new S { V = 999 }, new S { V = 888 } };
                return 0;
            }

            private static int MutateBoxAndReplaceBox(ref StructBox box)
            {
                box.Value = new S { V = 72, W = 0 };
                box = new StructBox { Value = new S { V = 999 } };
                return 0;
            }

            private static S MakeStruct(int v) => new S { V = v, W = v + 1 };
            private static int ReadOnlyValue(in int x) => x;

            public static int TestRefLocalForwarding()
            {
                // 1D array element through ref local (`in` and `ref readonly`)
                int[] a1 = new int[] { 1 };
                ref int v1 = ref a1[0];
                int r1 = ReadArrayIn(a1, in v1);                                // 42

                int[] a2 = new int[] { 1 };
                ref int v2 = ref a2[0];
                int r2 = ReadArrayRefReadonly(a2, in v2);                       // 43
                int r3 = ReadArrayRefReadonly(a2, ref v2);                      // 43

                // From-end array element through ref local
                int[] a3 = new int[] { 10, 20 };
                ref int v3 = ref a3[^1];
                int r4 = ReadArrayAtIn(a3, 1, in v3);                           // 44

                // Multidimensional array element through ref local (`in` and `ref readonly`)
                int[,] m1 = new int[,] { { 1, 2 }, { 3, 4 } };
                ref int vm1 = ref m1[1, 0];
                int r5 = ReadMatrixIn(m1, in vm1);                              // 45

                int[,] m2 = new int[,] { { 1, 2 }, { 3, 4 } };
                ref int vm2 = ref m2[1, 0];
                int r6 = ReadMatrixRefReadonly(m2, ref vm2);                    // 46

                // Class instance field through ref local (`in` and `ref readonly`)
                IntBox b1 = new IntBox { Value = 1 };
                ref int vb1 = ref b1.Value;
                int r7 = ReadBoxIn(b1, in vb1);                                 // 47

                IntBox b2 = new IntBox { Value = 1 };
                ref int vb2 = ref b2.Value;
                int r8 = ReadBoxRefReadonly(b2, in vb2);                        // 48

                // Chained ref locals (array element & class field)
                int[] ac = new int[] { 1 };
                ref int c1 = ref ac[0];
                ref int c2 = ref c1;
                int r9 = ReadArrayIn(ac, in c2);                                // 42

                IntBox bc = new IntBox { Value = 1 };
                ref int bc1 = ref bc.Value;
                ref int bc2 = ref bc1;
                int r10 = ReadBoxRefReadonly(bc, in bc2);                       // 48

                // Local variable & static field through ref local
                int local = 1;
                ref int vl = ref local;
                int r11 = WriteRefReadIn(ref local, in vl);                     // 49, local == 49

                int local2 = 1;
                ref int vl2 = ref local2;
                int r12 = WriteRefReadIn(ref vl2, in local2);                   // 49, local2 == 49

                s_staticInt = 1;
                ref int vs = ref s_staticInt;
                int r13 = ReadAfterStaticIn(in vs);                             // 50
                s_staticInt = 2;
                int r14 = ReadAfterStaticRefReadonly(ref vs);                   // 51

                return (r1 == 42 ? 1 : 0)
                    + (r2 == 43 && r3 == 43 ? 2 : 0)
                    + (r4 == 44 ? 4 : 0)
                    + (r5 == 45 ? 8 : 0)
                    + (r6 == 46 ? 16 : 0)
                    + (r7 == 47 ? 32 : 0)
                    + (r8 == 48 ? 64 : 0)
                    + (r9 == 42 ? 128 : 0)
                    + (r10 == 48 ? 256 : 0)
                    + (r11 == 49 && local == 49 && vl == 49 ? 512 : 0)
                    + (r12 == 49 && local2 == 49 && vl2 == 49 ? 1024 : 0)
                    + (r13 == 50 && r14 == 51 ? 2048 : 0);                      // 4095
            }

            public static int TestStructFieldReplacement()
            {
                // Local struct replaced via ref (`in` and `ref readonly`, both param orders, out, readonly struct)
                S s1 = new S { V = 1, W = 2 };
                int r1 = ReplaceStructReadIn(ref s1, in s1.V);                  // 42

                S s2 = new S { V = 1, W = 2 };
                int r2 = ReplaceStructReadRefReadonly(ref s2, ref s2.V);        // 43
                S s3 = new S { V = 1, W = 2 };
                int r3 = ReplaceStructReadRefReadonly(ref s3, s3.W);            // 86

                S s4 = new S { V = 1, W = 2 };
                int r4 = ReadInThenReplaceStruct(in s4.V, ref s4);              // 44

                S s5 = new S { V = 7, W = 2 };
                int r5 = OutStructReadIn(out s5, in s5.V);                      // 745

                ReadOnlyS rs1 = new ReadOnlyS(1);
                int r6 = ReplaceReadOnlyStructReadIn(ref rs1, in rs1.V);        // 46

                // Array of structs (`ss[0].V`, `ss[^1].V`, `grid[1, 0].V`) for `in` and `ref readonly`
                S[] ss1 = new S[] { new S { V = 1 } };
                int r7 = ReplaceStructArrayReadIn(ss1, in ss1[0].V);            // 42

                S[] ss2 = new S[] { new S { V = 1 } };
                int r8 = ReplaceStructArrayReadRefReadonly(ss2, ref ss2[0].V);  // 43

                S[] ss3 = new S[] { new S { V = 1 }, new S { V = 2 } };
                int r9 = ReplaceStructArrayLastReadIn(ss3, in ss3[^1].V);       // 44

                S[,] grid1 = new S[,] { { new S { V = 1 }, new S { V = 2 } }, { new S { V = 3 }, new S { V = 4 } } };
                int r10 = ReplaceStructGridReadIn(grid1, in grid1[1, 0].V);     // 45

                S[,] grid2 = new S[,] { { new S { V = 1 }, new S { V = 2 } }, { new S { V = 3 }, new S { V = 4 } } };
                int r11 = ReplaceStructGridReadRefReadonly(grid2, in grid2[1, 0].V); // 46

                // Class field holding struct (`box.Value.V`) for `in` and `ref readonly`
                StructBox box1 = new StructBox { Value = new S { V = 1 } };
                int r12 = ReplaceBoxStructReadIn(box1, in box1.Value.V);        // 42

                StructBox box2 = new StructBox { Value = new S { V = 1 } };
                int r13 = ReplaceBoxStructReadRefReadonly(box2, ref box2.Value.V); // 43

                // Nested structs (`box.Outer.Inner.V` and `o.Inner.V`)
                StructBox box3 = new StructBox { Outer = new Outer { Inner = new S { V = 1 } } };
                int r14 = ReplaceBoxOuterReadIn(box3, in box3.Outer.Inner.V);   // 52
                int r15 = ReplaceBoxOuterInnerReadIn(box3, in box3.Outer.Inner.V); // 53
                int r16 = ReplaceBoxOuterReadRefReadonly(box3, ref box3.Outer.Inner.V); // 54

                Outer o1 = new Outer { Inner = new S { V = 1 } };
                int r17 = ReplaceOuterReadIn(ref o1, in o1.Inner.V);            // 55
                int r18 = ReplaceOuterInnerReadIn(ref o1, in o1.Inner.V);       // 56
                int r19 = ReplaceOuterReadRefReadonly(ref o1, ref o1.Inner.V);  // 57

                // Static struct & nested static struct
                s_staticS = new S { V = 1 };
                int r20 = ReplaceStaticStructReadIn(in s_staticS.V);            // 61
                s_staticS = new S { V = 1 };
                int r21 = ReplaceStaticStructReadRefReadonly(ref s_staticS.V);  // 62
                s_staticOuter = new Outer { Inner = new S { V = 1 } };
                int r22 = ReplaceStaticOuterReadIn(in s_staticOuter.Inner.V);   // 63
                int r23 = ReplaceStaticOuterInnerReadIn(in s_staticOuter.Inner.V); // 64

                return (r1 == 42 && s1.V == 42 ? 1 : 0)
                    + (r2 == 43 && s2.V == 43 && r3 == 86 && s3.W == 86 ? 2 : 0)
                    + (r4 == 44 && s4.V == 44 ? 4 : 0)
                    + (r5 == 745 && s5.V == 45 ? 8 : 0)
                    + (r6 == 46 && rs1.V == 46 ? 16 : 0)
                    + (r7 == 42 ? 32 : 0)
                    + (r8 == 43 ? 64 : 0)
                    + (r9 == 44 ? 128 : 0)
                    + (r10 == 45 ? 256 : 0)
                    + (r11 == 46 ? 512 : 0)
                    + (r12 == 42 ? 1024 : 0)
                    + (r13 == 43 ? 2048 : 0)
                    + (r14 == 52 && r15 == 53 && r16 == 54 ? 4096 : 0)
                    + (r17 == 55 && r18 == 56 && r19 == 57 && o1.Inner.V == 57 ? 8192 : 0)
                    + (r20 == 61 && r21 == 62 && r22 == 63 && r23 == 64 ? 16384 : 0); // 32767
            }

            public int TestRefLocalToStructFieldAndForwarding()
            {
                // ref local to local struct field
                S s1 = new S { V = 1 };
                ref int vs1 = ref s1.V;
                int r1 = ReplaceStructReadIn(ref s1, in vs1);                   // 42

                S s2 = new S { V = 1 };
                ref int vs2 = ref s2.V;
                int r2 = ReplaceStructReadRefReadonly(ref s2, ref vs2);         // 43

                // ref local to array struct field & ref local to array struct element
                S[] ss1 = new S[] { new S { V = 1 } };
                ref int vss1 = ref ss1[0].V;
                int r3 = ReplaceStructArrayReadIn(ss1, in vss1);                // 42

                S[] ss2 = new S[] { new S { V = 1 } };
                ref S rss2 = ref ss2[0];
                int r4 = ReplaceStructArrayReadRefReadonly(ss2, in rss2.V);     // 43

                // ref local to class struct field & nested struct field
                StructBox box1 = new StructBox { Value = new S { V = 1 }, Outer = new Outer { Inner = new S { V = 1 } } };
                ref int vbox1 = ref box1.Value.V;
                int r5 = ReplaceBoxStructReadIn(box1, in vbox1);                // 42
                ref int vouter1 = ref box1.Outer.Inner.V;
                int r6 = ReplaceBoxOuterReadIn(box1, in vouter1);               // 52

                // Contract instance struct field
                _instanceS = new S { V = 1 };
                int r7 = ReplaceInstanceStructReadIn(in _instanceS.V);          // 65

                // Forwarding ref S parameter (rooted at local, box.Value, and outer.Inner)
                S fLocal = new S { V = 1 };
                int r8 = ForwardStructRef(ref fLocal);                          // 42, fLocal.V == 42

                StructBox fBox = new StructBox { Value = new S { V = 1 } };
                int r9 = ForwardStructRef(ref fBox.Value);                      // 42, fBox.Value.V == 42

                Outer fOuter = new Outer { Inner = new S { V = 1 } };
                int r10 = ForwardStructRef(ref fOuter.Inner);                   // 42, fOuter.Inner.V == 42

                // Lambda-captured struct replaced by lambda during call
                S capS = new S { V = 1 };
                int r11 = InvokeAndReadIn(() => capS = new S { V = 70 }, in capS.V); // 70

                // Evaluation order: capture original array/index and box before later argument replaces them
                S[] evalArr = new S[] { new S { V = 10 }, new S { V = 20 } };
                int evalIdx = 0;
                int r12 = ReadWithSideEffect(in evalArr[evalIdx].V, MutateStructArrayAndIndex(ref evalArr, ref evalIdx)); // 71

                StructBox evalBox = new StructBox { Value = new S { V = 10 } };
                int r13 = ReadWithSideEffect(in evalBox.Value.V, MutateBoxAndReplaceBox(ref evalBox)); // 72

                // Rvalue struct field expression
                int r14 = ReadOnlyValue(MakeStruct(73).V);                      // 73

                return (r1 == 42 && s1.V == 42 && vs1 == 42 ? 1 : 0)
                    + (r2 == 43 && s2.V == 43 && vs2 == 43 ? 2 : 0)
                    + (r3 == 42 ? 4 : 0)
                    + (r4 == 43 ? 8 : 0)
                    + (r5 == 42 && r6 == 52 ? 16 : 0)
                    + (r7 == 65 ? 32 : 0)
                    + (r8 == 42 && fLocal.V == 42 ? 64 : 0)
                    + (r9 == 42 && fBox.Value.V == 42 ? 128 : 0)
                    + (r10 == 42 && fOuter.Inner.V == 42 ? 256 : 0)
                    + (r11 == 70 && capS.V == 70 ? 512 : 0)
                    + (r12 == 71 && evalIdx == 1 && evalArr[0].V == 999 ? 1024 : 0)
                    + (r13 == 72 && evalBox.Value.V == 999 ? 2048 : 0)
                    + (r14 == 73 ? 4096 : 0);                                   // 8191
            }
        }
        """;

    private const string EdgeCasesSource = """
        using Neo.SmartContract.Framework;
        using System;

        public static class RefReadonlyEdgeExtensions
        {
            public static int ExtReadIn(this RefReadonlyEdgeCasesContract.S self, in int delta) => self.V + delta;
            public static int ExtNestedCall(this RefReadonlyEdgeCasesContract.S self, in int delta) => RefReadonlyEdgeCasesContract.ReadIn(in delta) + self.V;
        }

        public class RefReadonlyEdgeCasesContract : SmartContract
        {
            public struct S
            {
                public int V;
                public int W;

                public static explicit operator int(in S s) => s.V * 10 + s.W;

                private int MutateThisV()
                {
                    V = 14;
                    return 1;
                }

                public int SelfRefAndCalls()
                {
                    V = 5;
                    ref int rv = ref this.V;
                    rv = 11;
                    int a = ReadIn(in this.V);
                    int b = ReadTwoIn(in this.V, MutateThisV());
                    WriteOut(out this.V);
                    int c = this.V;
                    WriteOutWithArg(out this.V, 23);
                    int d = this.V;
                    int e = ReadStructIn(in this);
                    return (a == 11 ? 1 : 0)
                        + (b == 141 ? 2 : 0)
                        + (c == 19 ? 4 : 0)
                        + (d == 23 ? 8 : 0)
                        + (e == 23 ? 16 : 0);
                }
            }

            public struct Outer
            {
                public S Inner;

                private int MutateInnerV()
                {
                    Inner.V = 24;
                    return 2;
                }

                public int SelfNestedRefAndCalls()
                {
                    Inner = new S { V = 1 };
                    ref int rv = ref this.Inner.V;
                    rv = 21;
                    int a = ReadIn(in this.Inner.V);
                    int b = ReadTwoIn(in this.Inner.V, MutateInnerV());
                    WriteOut(out this.Inner.V);
                    int c = this.Inner.V;
                    WriteOutWithArg(out this.Inner.V, 27);
                    int d = this.Inner.V;
                    return (a == 21 ? 1 : 0)
                        + (b == 242 ? 2 : 0)
                        + (c == 19 ? 4 : 0)
                        + (d == 27 ? 8 : 0);
                }
            }

            public class IntBox
            {
                public int Value;
            }

            public class StructBox
            {
                public S Value;
                public Outer Outer;
            }

            public class IndexerBox
            {
                private readonly int[] _items = new int[] { 101, 202 };
                public int this[int i] => _items[i];
            }

            public static int s_qualifiedStatic;
            public static S s_qualifiedStaticS;
            private S _instS;

            public static int ReadIn(in int v) => v;
            public static int ReadTwoIn(in int v, int second) => v * 10 + second;
            public static int ReadFreshLambdaIn(in int v) => v + 5;
            public static int ReadStructIn(in S s) => s.V;
            public static int ReadCharIn(in char c) => c;
            public static int ReadByteArraySumIn(in byte[] arr) => arr[0] + arr[1];
            public static void WriteOut(out int v) { v = 19; }
            public static void WriteOutWithArg(out int v, int value) { v = value; }
            public static int WriteRefReadIn(ref int target, in int alias) { target = 49; return alias; }
            public static int ReplaceStructReadIn(ref S target, in int field) { target = new S { V = 42, W = 7 }; return field; }
            public static int ReplaceOuterReadIn(ref Outer target, in int field) { target = new Outer { Inner = new S { V = 55 } }; return field; }

            private static int ForwardRefLocalToParam(ref int p)
            {
                ref int a = ref p;
                ref int b = ref a;
                int r1 = ReadIn(in b);
                int r2 = WriteRefReadIn(ref a, in b);
                return r1 * 100 + r2;
            }

            private static int ValueStructParamField(S s) => ReplaceStructReadIn(ref s, in s.V);

            private static int ForwardOuterRef(ref Outer o) => ReplaceOuterReadIn(ref o, in o.Inner.V);

            private static int SumWithDefaultInAndParams(int first, in int opt = 7, params int[] rest)
            {
                int total = first + opt;
                for (int i = 0; i < rest.Length; i++)
                    total += rest[i];
                return total;
            }

            private static int SideEffectValue(ref int counter)
            {
                counter += 10;
                return counter;
            }

            private static int GenericCrossTypeRec<T>(int depth, in T value)
            {
                if (depth == 0)
                    return value is int iv ? iv : 5;
                return GenericCrossTypeRec<int>(0, 99) + (value is string ? 1 : 0);
            }

            public static int TestStructThisAndRefBindingPaths()
            {
                S s = new S();
                int r1 = s.SelfRefAndCalls();

                Outer o = new Outer();
                int r2 = o.SelfNestedRefAndCalls();

                Outer o2 = new Outer { Inner = new S { V = 5 } };
                ref S rInner = ref o2.Inner;
                ref int rV = ref rInner.V;
                rV = 33;
                int r3 = o2.Inner.V;
                int r4 = ReplaceOuterReadIn(ref o2, in rInner.V);

                int local = 1;
                ref int vl = ref local;
                int r5 = WriteRefReadIn(ref local, in vl);
                vl = 77;

                int pVal = 3;
                int r6 = ForwardRefLocalToParam(ref pVal);

                S vp = new S { V = 9 };
                int r7 = ValueStructParamField(vp);

                Outer fLocal = new Outer { Inner = new S { V = 1 } };
                int r8 = ForwardOuterRef(ref fLocal);

                StructBox fBox = new StructBox { Outer = new Outer { Inner = new S { V = 1 } } };
                int r9 = ForwardOuterRef(ref fBox.Outer);

                int cap = 10;
                Func<int> fn = () =>
                {
                    ref int rc = ref cap;
                    rc = 25;
                    return rc;
                };
                int r10 = fn();
                int r11 = ReadFreshLambdaIn(in cap);

                return (r1 == 31 && s.V == 23 ? 1 : 0)
                    + (r2 == 15 && o.Inner.V == 27 ? 2 : 0)
                    + (r3 == 33 && r4 == 55 && o2.Inner.V == 55 ? 4 : 0)
                    + (r5 == 49 && local == 77 ? 8 : 0)
                    + (r6 == 349 && pVal == 49 ? 16 : 0)
                    + (r7 == 42 && vp.V == 9 ? 32 : 0)
                    + (r8 == 55 && fLocal.Inner.V == 55 ? 64 : 0)
                    + (r9 == 55 && fBox.Outer.Inner.V == 55 ? 128 : 0)
                    + (r10 == 25 && cap == 25 && r11 == 30 ? 256 : 0);
            }

            public int TestMemberAccessAndNonAddressableAndOperators()
            {
                RefReadonlyEdgeCasesContract.s_qualifiedStatic = 13;
                int r1 = ReadIn(in RefReadonlyEdgeCasesContract.s_qualifiedStatic);

                RefReadonlyEdgeCasesContract.s_qualifiedStaticS = new S { V = 17 };
                int r2 = ReadIn(in RefReadonlyEdgeCasesContract.s_qualifiedStaticS.V);

                StructBox sb = new StructBox { Value = new S { V = 29 } };
                int r3 = ReadIn(in sb.Value.V);
                WriteOut(out sb.Value.V);
                int r4 = sb.Value.V;

                _instS = new S { V = 31 };
                int r5 = ReadIn(in _instS.V);
                WriteOut(out _instS.V);
                int r6 = _instS.V;

                IntBox ib = new IntBox { Value = 1 };
                ref int rib = ref ib.Value;
                WriteOut(out rib);

                int[] arr = new int[] { 1 };
                ref int rarr = ref arr[0];
                WriteOut(out rarr);

                IndexerBox idxBox = new IndexerBox();
                int r7 = ReadIn(idxBox[1]);

                string str = "AB";
                int r8 = ReadCharIn(str[1]);

                byte[] sliceArr = new byte[] { 10, 20, 30, 40 };
                int r9 = ReadByteArraySumIn(sliceArr[1..3]);
                int r10 = ReadByteArraySumIn(sliceArr[..2]);

                S opA = new S { V = 4, W = 5 };
                int opVal = (int)opA;

                int extDelta = 8;
                int r11 = opA.ExtReadIn(in extDelta) + opA.ExtNestedCall(in extDelta);

                int side = 0;
                int r12 = SumWithDefaultInAndParams(SideEffectValue(ref side), rest: new int[] { 10, 20 });

                int r13 = GenericCrossTypeRec<string>(1, "hi");

                return (r1 == 13 && r2 == 17 ? 1 : 0)
                    + (r3 == 29 && r4 == 19 ? 2 : 0)
                    + (r5 == 31 && r6 == 19 ? 4 : 0)
                    + (ib.Value == 19 && arr[0] == 19 ? 8 : 0)
                    + (r7 == 202 && r8 == 66 ? 16 : 0)
                    + (r9 == 50 && r10 == 30 ? 32 : 0)
                    + (opVal == 45 ? 64 : 0)
                    + (r11 == 24 && r12 == 47 && r13 == 100 ? 128 : 0);
            }
        }
        """;

    private const string SmallRecursiveShadowSource = """
        using Neo.SmartContract.Framework;

        public class SmallRecursiveShadowContract : SmartContract
        {
            private static int s_x;
            private static int s_y;

            private static int HelperAdd(int x) => x + 1;

            private static int ShiftRecurse(int depth, ref int a, ref int b, in int c)
            {
                int h = HelperAdd(depth);
                if (depth == 0)
                {
                    a += 10;
                    b += 100;
                    return a + b + c + h;
                }
                int next = a + 1;
                return ShiftRecurse(depth - 1, ref next, ref a, c + 1) + next + h;
            }

            public static int TestSwappedRecursiveByRef()
            {
                s_x = 1;
                s_y = 2;
                int r1 = ShiftRecurse(1, ref s_x, ref s_y, in s_x);
                int sx1 = s_x;
                int sy1 = s_y;

                int localA = 5;
                s_x = 2;
                int r2 = ShiftRecurse(1, ref localA, ref s_x, in s_x);

                return (r1 == 130 && sx1 == 101 && sy1 == 2 ? 1 : 0)
                    + (r2 == 143 && localA == 105 && s_x == 2 ? 2 : 0);
            }
        }
        """;

    private const string RefIndexerUnsupportedSource = """
        using Neo.SmartContract.Framework;

        public class RefIndexerUnsupportedContract : SmartContract
        {
            private sealed class RefIndexerBox
            {
                private readonly int[] _items = new int[] { 1 };
                public ref int this[int i] => ref _items[i];
            }

            public static int Run()
            {
                RefIndexerBox box = new RefIndexerBox();
                ref int r = ref box[0];
                return r;
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void RefReadonlyParameters_ExecuteCorrectly(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;

        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()))}");

        var engine = new TestEngine(true);
        engine.Fee = 200_00000000;
        var contract = engine.Deploy<RefReadonlyContractProxy>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(42), contract.ExportedDouble(21));
        Assert.AreEqual(new BigInteger(1234), contract.ExportedMixed(1, 2, 3, 4));
        Assert.AreEqual(new BigInteger(9234), contract.ExportedInstanceMixed(2, 3, 4));
        Assert.AreEqual(new BigInteger(173), contract.TestPrimitivesAndCallForms());
        Assert.AreEqual(new BigInteger(6000000000000000000), contract.TestBigInteger());
        Assert.AreEqual("neo!neo!", contract.TestString());
        Assert.AreEqual(new BigInteger(122), contract.TestStructsAndForwarding());
        Assert.AreEqual(new BigInteger(22113329), contract.TestStructDefensiveCopy());
        Assert.AreEqual(new BigInteger(108), contract.TestClassAndConstructor());
        Assert.AreEqual(new BigInteger(17), contract.TestInstanceFields());
        Assert.AreEqual(new BigInteger(949), contract.TestVirtualAndOverride());
        Assert.AreEqual(new BigInteger(77), contract.TestGenericAndLocalAndDelegate());
        Assert.AreEqual(new BigInteger(111615), contract.TestForwardMutableRef());
        Assert.AreEqual(new BigInteger(1810), contract.TestRecursiveRefReadonly());
        Assert.AreEqual(new BigInteger(23344), contract.TestClassStructMutation());
        Assert.AreEqual(new BigInteger(436), contract.TestStaticFieldAliasing());
        Assert.AreEqual(new BigInteger(511), contract.TestSameVariableAliasing());
        Assert.AreEqual(new BigInteger(63), contract.TestStructAndInstanceAliasing());
        Assert.AreEqual(new BigInteger(255), contract.TestNestedAndEdgeCases());
        Assert.AreEqual(new BigInteger(131071), contract.TestArrayElementAliasing());
        Assert.AreEqual(new BigInteger(127), contract.TestRecursiveMixedByRef());

        Assert.ThrowsExactly<TestException>(() => contract.TestArrayElementBoundsProbe(true, false));
        Assert.ThrowsExactly<TestException>(() => contract.TestArrayElementBoundsProbe(false, false));
        Assert.ThrowsExactly<TestException>(() => contract.TestArrayElementBoundsProbe(true, true));
        Assert.ThrowsExactly<TestException>(() => contract.TestArrayElementBoundsProbe(false, true));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void RefReadonlyFromEndAndIndirectRecursion_ExecuteCorrectly(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;

        var context = TestHelper.CompileSingleContract(FromEndAndIndirectRecursionSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()))}");

        var engine = new TestEngine(true);
        engine.Fee = 200_00000000;
        var contract = engine.Deploy<RefReadonlyRegressionContractProxy>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(4095), contract.TestFromEndArrayElementAliasing());
        Assert.AreEqual(new BigInteger(8191), contract.TestMultidimensionalArrayElementAliasing());
        Assert.AreEqual(new BigInteger(4095), contract.TestIndirectRecursionByRef());

        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(true, false, 0));
        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(false, false, 0));
        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(true, false, 5));
        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(false, false, 5));
        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(true, false, -1));
        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(false, false, -1));
        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(true, true, 1));
        Assert.ThrowsExactly<TestException>(() => contract.TestFromEndArrayBoundsProbe(false, true, 1));

        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(true, false, 2, 0));
        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(false, false, 2, 0));
        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(true, false, 0, 2));
        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(false, false, 0, 2));
        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(true, false, -1, 0));
        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(false, false, 0, -1));
        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(true, true, 0, 0));
        Assert.ThrowsExactly<TestException>(() => contract.TestMultidimensionalArrayBoundsProbe(false, true, 0, 0));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void RefReadonlyRefLocalsAndStructFieldPaths_ExecuteCorrectly(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;

        var context = TestHelper.CompileSingleContract(RefLocalsAndStructFieldPathsSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()))}");

        var engine = new TestEngine(true);
        engine.Fee = 200_00000000;
        var contract = engine.Deploy<RefLocalsAndStructFieldPathsContractProxy>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(4095), contract.TestRefLocalForwarding());
        Assert.AreEqual(new BigInteger(32767), contract.TestStructFieldReplacement());
        Assert.AreEqual(new BigInteger(8191), contract.TestRefLocalToStructFieldAndForwarding());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void RefReadonlyEdgeCases_ExecuteCorrectly(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;

        var context = TestHelper.CompileSingleContract(EdgeCasesSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()))}");

        var engine = new TestEngine(true);
        engine.Fee = 200_00000000;
        var contract = engine.Deploy<RefReadonlyEdgeCasesContractProxy>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(511), contract.TestStructThisAndRefBindingPaths());
        Assert.AreEqual(new BigInteger(255), contract.TestMemberAccessAndNonAddressableAndOperators());

        var shadowContext = TestHelper.CompileSingleContract(SmallRecursiveShadowSource, options);
        Assert.IsTrue(shadowContext.Success, $"{optimization}: {string.Join(Environment.NewLine, shadowContext.Diagnostics.Select(d => d.ToString()))}");

        var shadowEngine = new TestEngine(true);
        shadowEngine.Fee = 200_00000000;
        var shadowContract = shadowEngine.Deploy<SmallRecursiveShadowContractProxy>(shadowContext.CreateExecutable(), shadowContext.CreateManifest());

        Assert.AreEqual(new BigInteger(3), shadowContract.TestSwappedRecursiveByRef());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void RecursiveByRefParameterSwaps_PreserveAllValues(CompilationOptions.OptimizationType optimization)
    {
        const string swapSource = """
            using Neo.SmartContract.Framework;

            public class RecursiveSwapContract : SmartContract
            {
                private sealed class IntBox
                {
                    public int Value;
                }

                private static int ReadIn(in int a, in int b, int n)
                {
                    if (n == 0) return a * 10 + b;
                    return ReadIn(in b, in a, n - 1);
                }

                private static int ReadRefReadonly(ref readonly int a, ref readonly int b, int n)
                {
                    if (n == 0) return a * 10 + b;
                    return ReadRefReadonly(in b, in a, n - 1);
                }

                private static int ReadInBeforeAndAfter(in int a, in int b, int n)
                {
                    if (n == 0) return a * 10 + b;
                    int inner = ReadInBeforeAndAfter(in b, in a, n - 1);
                    return inner * 100 + a * 10 + b;
                }

                private static int ReadRefReadonlyBeforeAndAfter(ref readonly int a, ref readonly int b, int n)
                {
                    if (n == 0) return a * 10 + b;
                    int inner = ReadRefReadonlyBeforeAndAfter(in b, in a, n - 1);
                    return inner * 100 + a * 10 + b;
                }

                private static int RotateIn(in int a, in int b, in int c, int n)
                {
                    if (n == 0) return a * 100 + b * 10 + c;
                    return RotateIn(in b, in c, in a, n - 1);
                }

                private static int RotateRefReadonly(ref readonly int a, ref readonly int b, ref readonly int c, int n)
                {
                    if (n == 0) return a * 100 + b * 10 + c;
                    return RotateRefReadonly(in b, in c, in a, n - 1);
                }

                private static int PingIn(in int a, in int b, int n)
                    => n == 0 ? a * 10 + b : PongIn(in b, in a, n - 1);

                private static int PongIn(in int x, in int y, int n)
                    => n == 0 ? x * 10 + y : PingIn(in y, in x, n - 1);

                private static int PingRefReadonly(ref readonly int a, ref readonly int b, int n)
                    => n == 0 ? a * 10 + b : PongRefReadonly(in b, in a, n - 1);

                private static int PongRefReadonly(ref readonly int x, ref readonly int y, int n)
                    => n == 0 ? x * 10 + y : PingRefReadonly(in y, in x, n - 1);

                private static int ReadBoxes(IntBox box1, IntBox box2, in int a, in int b, int n)
                {
                    if (n == 0)
                    {
                        box1.Value = 7;
                        box2.Value = 8;
                        return a * 10 + b;
                    }
                    return ReadBoxes(box1, box2, in b, in a, n - 1);
                }

                private static int ReadArrayElements(int[] items, ref readonly int a, ref readonly int b, int n)
                {
                    if (n == 0)
                    {
                        items[0] = 7;
                        items[1] = 8;
                        return a * 10 + b;
                    }
                    return ReadArrayElements(items, in b, in a, n - 1);
                }

                private static int SwapRef(ref int a, ref int b, int n)
                {
                    if (n == 0)
                    {
                        a += 10;
                        b += 20;
                        return a * 100 + b;
                    }
                    ref int ra = ref a;
                    ref int rb = ref b;
                    return SwapRef(ref rb, ref ra, n - 1);
                }

                private static int SwapInWithParams(in int a, in int b, int n, params int[] extra)
                {
                    if (n == 0)
                    {
                        int sum = 0;
                        for (int i = 0; i < extra.Length; i++)
                            sum += extra[i];
                        return a * 100 + b * 10 + sum;
                    }
                    return SwapInWithParams(in b, in a, n - 1, extra);
                }

                public static int GetInSwap() => ReadIn(1, 2, 1);
                public static int GetRefReadonlySwap() => ReadRefReadonly(1, 2, 1);

                public static int TestAllSwaps()
                {
                    int inDepth2 = ReadIn(1, 2, 2);
                    int inDepth3 = ReadIn(1, 2, 3);
                    int rrDepth2 = ReadRefReadonly(1, 2, 2);
                    int rrDepth3 = ReadRefReadonly(1, 2, 3);
                    int inRestore = ReadInBeforeAndAfter(1, 2, 1);
                    int rrRestore = ReadRefReadonlyBeforeAndAfter(1, 2, 1);

                    int rotIn1 = RotateIn(1, 2, 3, 1);
                    int rotIn2 = RotateIn(1, 2, 3, 2);
                    int rotIn3 = RotateIn(1, 2, 3, 3);
                    int rotRr1 = RotateRefReadonly(1, 2, 3, 1);
                    int rotRr2 = RotateRefReadonly(1, 2, 3, 2);

                    int mutualIn1 = PingIn(1, 2, 1);
                    int mutualIn2 = PingIn(1, 2, 2);
                    int mutualRr1 = PingRefReadonly(1, 2, 1);

                    IntBox b1 = new IntBox { Value = 1 };
                    IntBox b2 = new IntBox { Value = 2 };
                    int boxSwap = ReadBoxes(b1, b2, in b1.Value, in b2.Value, 1);

                    int[] arr = new int[] { 1, 2 };
                    int arrSwap = ReadArrayElements(arr, in arr[0], in arr[1], 1);

                    int x1 = 1, y1 = 2;
                    int refSwap1 = SwapRef(ref x1, ref y1, 1);
                    int x2 = 1, y2 = 2;
                    int refSwap2 = SwapRef(ref x2, ref y2, 2);

                    int paramsSwap = SwapInWithParams(1, 2, 1, 3, 4);

                    int same = 5;
                    int aliasSwap = ReadIn(in same, in same, 1);

                    return (inDepth2 == 12 && inDepth3 == 21 ? 1 : 0)
                        + (rrDepth2 == 12 && rrDepth3 == 21 ? 2 : 0)
                        + (inRestore == 2112 && rrRestore == 2112 ? 4 : 0)
                        + (rotIn1 == 231 && rotIn2 == 312 && rotIn3 == 123 ? 8 : 0)
                        + (rotRr1 == 231 && rotRr2 == 312 ? 16 : 0)
                        + (mutualIn1 == 21 && mutualIn2 == 12 && mutualRr1 == 21 ? 32 : 0)
                        + (boxSwap == 87 && arrSwap == 87 ? 64 : 0)
                        + (refSwap1 == 1221 && x1 == 21 && y1 == 12 ? 128 : 0)
                        + (refSwap2 == 1122 && x2 == 11 && y2 == 22 ? 256 : 0)
                        + (paramsSwap == 217 && aliasSwap == 55 ? 512 : 0);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;

        var context = TestHelper.CompileSingleContract(swapSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString()))}");

        var engine = new TestEngine(true);
        engine.Fee = 200_00000000;
        var contract = engine.Deploy<RecursiveSwapContractProxy>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(21), contract.GetInSwap());
        Assert.AreEqual(new BigInteger(21), contract.GetRefReadonlySwap());
        Assert.AreEqual(new BigInteger(1023), contract.TestAllSwaps());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, "in", 1)]
    [DataRow(CompilationOptions.OptimizationType.None, "in", 2)]
    [DataRow(CompilationOptions.OptimizationType.None, "ref readonly", 1)]
    [DataRow(CompilationOptions.OptimizationType.None, "ref readonly", 2)]
    [DataRow(CompilationOptions.OptimizationType.Basic, "in", 1)]
    [DataRow(CompilationOptions.OptimizationType.Basic, "in", 2)]
    [DataRow(CompilationOptions.OptimizationType.Basic, "ref readonly", 1)]
    [DataRow(CompilationOptions.OptimizationType.Basic, "ref readonly", 2)]
    [DataRow(CompilationOptions.OptimizationType.All, "in", 1)]
    [DataRow(CompilationOptions.OptimizationType.All, "in", 2)]
    [DataRow(CompilationOptions.OptimizationType.All, "ref readonly", 1)]
    [DataRow(CompilationOptions.OptimizationType.All, "ref readonly", 2)]
    public void RecursiveMutableAndReadonlyByRefSelfAliasing_PreservesWriteback(
        CompilationOptions.OptimizationType optimization, string modifier, int depth)
    {
        string src = $$"""
            using Neo.SmartContract.Framework;
            public class Contract : SmartContract
            {
                private static int R(ref int a, {{modifier}} int b, int n)
                {
                    if (n == 0) { a += 10; return a; }
                    return R(ref a, in a, n - 1);
                }
                public static int Get()
                {
                    int x = 1, y = 2;
                    int z = R(ref x, in y, {{depth}});
                    return x * 100 + z;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}/{modifier}/{depth}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<RecursiveAliasSingleGetProxy>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(1111, actual);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void RecursiveByRefAliasingVariants_PreserveWritebackAndReadonlyRestore(
        CompilationOptions.OptimizationType optimization)
    {
        const string src = """
            using Neo.SmartContract.Framework;

            public class RecursiveAliasVariantsContract : SmartContract
            {
                private struct Pair
                {
                    public int X;
                    public int Y;
                }

                private sealed class IntBox
                {
                    public int Value;
                }

                // ref first, in second; reads b after recursion
                private static int RefThenIn(ref int a, in int b, int n)
                {
                    if (n == 0) { a += 10; return a; }
                    int inner = RefThenIn(ref a, in a, n - 1);
                    return inner * 100 + b;
                }

                // in first, ref second (reversed parameter order); reads b after recursion
                private static int InThenRef(in int b, ref int a, int n)
                {
                    if (n == 0) { a += 10; return a; }
                    int inner = InThenRef(in a, ref a, n - 1);
                    return inner * 100 + b;
                }

                // ref readonly first, ref second
                private static int RefReadonlyThenRef(ref readonly int b, ref int a, int n)
                {
                    if (n == 0) { a += 10; return a; }
                    int inner = RefReadonlyThenRef(in a, ref a, n - 1);
                    return inner * 100 + b;
                }

                // ref + ref self-aliasing
                private static int RefAndRefAlias(ref int a, ref int b, int n)
                {
                    if (n == 0) { a += 10; b += 5; return a; }
                    int inner = RefAndRefAlias(ref a, ref a, n - 1);
                    return inner * 100 + b;
                }

                // out + in self-aliasing
                private static int OutAndInAlias(out int a, in int b, int n)
                {
                    if (n == 0) { a = b + 10; return a; }
                    a = 5;
                    int inner = OutAndInAlias(out a, in a, n - 1);
                    return inner * 100 + b;
                }

                // Indirect recursion with ref + in self-aliasing
                private static int IndirectA(ref int a, in int b, int n)
                {
                    if (n == 0) { a += 10; return a; }
                    int inner = IndirectB(ref a, in a, n - 1);
                    return inner * 100 + b;
                }

                private static int IndirectB(ref int x, in int y, int n)
                {
                    if (n == 0) { x += 10; return x; }
                    int inner = IndirectA(ref x, in x, n - 1);
                    return inner * 100 + y;
                }

                // Ref local forwarding into self-aliased recursive call
                private static int RefLocalSelfAlias(ref int a, in int b, int n)
                {
                    if (n == 0) { a += 10; return a; }
                    ref int ra = ref a;
                    int inner = RefLocalSelfAlias(ref ra, in ra, n - 1);
                    return inner * 100 + b;
                }

                // Struct local self-aliasing
                private static int StructSelfAlias(ref Pair a, in Pair b, int n)
                {
                    if (n == 0) { a.X += 10; return a.X; }
                    int inner = StructSelfAlias(ref a, in a, n - 1);
                    return inner * 100 + b.X;
                }

                public static int Get()
                {
                    // 1. RefThenIn depth 2: x=1, y=2 -> inner=11 -> depth1=1111 -> depth2=111102, x=11, y=2
                    int x1 = 1, y1 = 2;
                    int r1 = RefThenIn(ref x1, in y1, 2);

                    // 2. InThenRef depth 2: x=1, y=2 -> 111102, x=11, y=2
                    int x2 = 1, y2 = 2;
                    int r2 = InThenRef(in y2, ref x2, 2);

                    // 3. RefReadonlyThenRef depth 3: x=1, y=2 -> depth0=11 -> d1=1111 -> d2=111111 -> d3=11111102, x=11, y=2
                    int x3 = 1, y3 = 2;
                    int r3 = RefReadonlyThenRef(in y3, ref x3, 3);

                    // 4. RefAndRefAlias depth 2: x=1, y=2 -> depth0: a+=10, b+=5 -> x=16 -> d1=1616 -> d2=161602, x=16, y=2
                    int x4 = 1, y4 = 2;
                    int r4 = RefAndRefAlias(ref x4, ref y4, 2);

                    // 5. OutAndInAlias depth 1: y=2 -> d1 sets a=5 -> d0 sets a=15 -> d1 returns 1502, x=15, y=2
                    int y5 = 2;
                    int r5 = OutAndInAlias(out int x5, in y5, 1);

                    // 6. IndirectA depth 2: x=1, y=2 -> 111102, x=11, y=2
                    int x6 = 1, y6 = 2;
                    int r6 = IndirectA(ref x6, in y6, 2);

                    // 7. RefLocalSelfAlias depth 2: x=1, y=2 -> 111102, x=11, y=2
                    int x7 = 1, y7 = 2;
                    int r7 = RefLocalSelfAlias(ref x7, in y7, 2);

                    // 8. Struct local self-aliasing depth 2: p.X=1, q.X=2 -> 111102, p.X=11, q.X=2
                    Pair p8 = new Pair { X = 1, Y = 9 };
                    Pair q8 = new Pair { X = 2, Y = 8 };
                    int r8 = StructSelfAlias(ref p8, in q8, 2);

                    // 9. Struct field aliasing: p.X and p.Y passed to RefThenIn depth 2 -> 111102, p.X=11, p.Y=2
                    Pair p9 = new Pair { X = 1, Y = 2 };
                    int r9 = RefThenIn(ref p9.X, in p9.Y, 2);

                    // 10. Instance field aliasing: box1.Value and box2.Value depth 2 -> 111102, box1=11, box2=2
                    IntBox bx = new IntBox { Value = 1 };
                    IntBox by = new IntBox { Value = 2 };
                    int r10 = RefThenIn(ref bx.Value, in by.Value, 2);

                    return (r1 == 111102 && x1 == 11 && y1 == 2 ? 1 : 0)
                        + (r2 == 111102 && x2 == 11 && y2 == 2 ? 2 : 0)
                        + (r3 == 11111102 && x3 == 11 && y3 == 2 ? 4 : 0)
                        + (r4 == 161602 && x4 == 16 && y4 == 2 ? 8 : 0)
                        + (r5 == 1502 && x5 == 15 && y5 == 2 ? 16 : 0)
                        + (r6 == 111102 && x6 == 11 && y6 == 2 ? 32 : 0)
                        + (r7 == 111102 && x7 == 11 && y7 == 2 ? 64 : 0)
                        + (r8 == 111102 && p8.X == 11 && p8.Y == 9 && q8.X == 2 ? 128 : 0)
                        + (r9 == 111102 && p9.X == 11 && p9.Y == 2 ? 256 : 0)
                        + (r10 == 111102 && bx.Value == 11 && by.Value == 2 ? 512 : 0);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<RecursiveAliasSingleGetProxy>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(1023, actual);
    }

    public static System.Collections.Generic.IEnumerable<object[]> AliasCases()
    {
        foreach (var optimization in new[] { CompilationOptions.OptimizationType.None,
                     CompilationOptions.OptimizationType.Basic, CompilationOptions.OptimizationType.All })
            foreach (var modifier in new[] { "in", "ref readonly" })
            {
                yield return new object[] { optimization, modifier, "Local", 42 };
                yield return new object[] { optimization, modifier, "Field", 42 };
                yield return new object[] { optimization, modifier, "Swap", 27 };
            }
    }

    [TestMethod]
    [DynamicData(nameof(AliasCases))]
    public void ReadonlyAliasesSurviveForwardingAndRecursion(
        CompilationOptions.OptimizationType optimization, string modifier, string scenario, int expected)
    {
        var source = $$"""
            using Neo.SmartContract.Framework;

            public class AliasContract : SmartContract
            {
                public struct S { public int V; }
                private static int X;

                private static int Read(ref int a, {{modifier}} int b)
                {
                    a = 42;
                    return b;
                }

                private static int Forward(ref int a, {{modifier}} int b) => Read(ref a, in b);

                private static int Local()
                {
                    int x = 1;
                    return Forward(ref x, in x);
                }

                private static int Replace(ref S s, {{modifier}} int x)
                {
                    s = new S { V = 42 };
                    return x;
                }

                private static int ForwardField(ref S s, {{modifier}} int x) => Replace(ref s, in x);

                private static int Field()
                {
                    S s = new S { V = 1 };
                    return ForwardField(ref s, in s.V);
                }

                private static int Recurse({{modifier}} int a, {{modifier}} int b, int n)
                {
                    if (n > 0) return Recurse(in b, in a, n - 1);
                    X = 7;
                    return a * 10 + b;
                }

                private static int Swap()
                {
                    X = 1;
                    int y = 2;
                    return Recurse(in X, in y, 1);
                }

                public static int Get() => {{scenario}}();
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<AliasProxy>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(expected), contract.Get());
    }

    public static System.Collections.Generic.IEnumerable<object[]> RecursiveSwapWritebackCases()
    {
        foreach (var optimization in new[] { CompilationOptions.OptimizationType.None,
                     CompilationOptions.OptimizationType.Basic, CompilationOptions.OptimizationType.All })
            foreach (var modifier in new[] { "in", "ref readonly" })
                foreach (var forwarded in new[] { "a", "b" })
                    foreach (var depth in new[] { 1, 2, 3 })
                        yield return new object[] { optimization, modifier, forwarded, depth };
    }

    [TestMethod]
    [DynamicData(nameof(RecursiveSwapWritebackCases))]
    public void RecursiveSwapWithReadonlyAlias_PreservesWritableWritebacks(
        CompilationOptions.OptimizationType optimization, string modifier, string forwarded, int depth)
    {
        int expectedDistinctX = depth % 2 == 0 ? 10 : 20;
        int expectedDistinctY = depth % 2 == 0 ? 20 : 10;

        string src = $$"""
            using Neo.SmartContract.Framework;

            public class RecursiveSwapWritebackContract : SmartContract
            {
                private static void R(ref int a, ref int b, {{modifier}} int c, int n)
                {
                    if (n == 0) { a = 10; b = a; return; }
                    R(ref b, ref a, in {{forwarded}}, n - 1);
                }

                private static int RDistinct(ref int a, ref int b, {{modifier}} int c, int n)
                {
                    if (n == 0) { a = 10; b = 20; return c; }
                    int inner = RDistinct(ref b, ref a, in {{forwarded}}, n - 1);
                    return inner * 100 + c;
                }

                public static int Get()
                {
                    int x = 1, y = 2, z = 3;
                    R(ref x, ref y, in z, {{depth}});
                    return x == 10 && y == 10 && z == 3 ? x * 100 + y : -1;
                }

                public static int GetDistinct()
                {
                    int x = 1, y = 2, z = 3;
                    int r = RDistinct(ref x, ref y, in z, {{depth}});
                    return x == {{expectedDistinctX}} && y == {{expectedDistinctY}} && z == 3 && (r % 100) == 3
                        ? x * 100 + y
                        : -1;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}/{modifier}/{forwarded}/{depth}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var proxy = engine.Deploy<RecursiveSwapWritebackProxy>(nef, manifest);
        Assert.AreEqual<BigInteger?>(1010, proxy.Get());
        Assert.AreEqual<BigInteger?>(expectedDistinctX * 100 + expectedDistinctY, proxy.GetDistinct());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ReadonlyAliasForwardingChainsAndStaticFieldSwaps_ExecuteCorrectly(
        CompilationOptions.OptimizationType optimization)
    {
        const string src = """
            using Neo.SmartContract.Framework;
            using System;

            public class AliasForwardingAndSwapContract : SmartContract
            {
                public struct Inner { public int V; }
                public struct Outer { public Inner Inner; public int Tag; }

                private static int s_x;
                private static Inner s_struct;

                private static int Read(ref int a, ref readonly int b) { a = 42; return b; }
                private static int F3(ref int a, in int b) => Read(ref a, in b);
                private static int F2(ref int a, ref readonly int b) => F3(ref a, in b);
                private static int F1(ref int a, in int b) => F2(ref a, in b);

                private static int ReadReversed(in int b, ref int a) { a = 55; return b; }
                private static int ForwardReversed(ref int a, in int b) => ReadReversed(in b, ref a);

                private static int ReadOut(out int a, in int b) { int before = b; a = 66; return before * 100 + b; }
                private static int ForwardOut(out int a, in int b) => ReadOut(out a, in b);

                private static int ReadBothRef(ref int a, ref int b) { a = 77; return b; }
                private static int ForwardBothRef(ref int a, ref int b) => ReadBothRef(ref a, ref b);

                private static int ReplaceInner(ref Inner s, ref readonly int x) { s = new Inner { V = 88 }; return x; }
                private static int ForwardInner2(ref Inner s, in int x) => ReplaceInner(ref s, in x);
                private static int ForwardInner1(ref Inner s, ref readonly int x) => ForwardInner2(ref s, in x);

                private static int ReplaceOuter(ref Outer o, in int x) { o = new Outer { Inner = new Inner { V = 99 }, Tag = 5 }; return x; }
                private static int ForwardOuter(ref Outer o, ref readonly int x) => ReplaceOuter(ref o, in x);

                private static int ReadStaticOne(in int a) { s_x = 9; return a; }
                private static int ForwardStaticOne(ref readonly int a) => ReadStaticOne(in a);

                private static int ReadStaticStructField(in int x) { s_struct = new Inner { V = 33 }; return x; }
                private static int ForwardStaticStructField(ref readonly int x) => ReadStaticStructField(in x);

                private static int SwapStaticDepth(in int a, ref readonly int b, int n)
                {
                    if (n > 0)
                    {
                        s_x += 1;
                        int inner = SwapStaticDepth(in b, in a, n - 1);
                        return inner * 100 + a * 10 + b;
                    }
                    s_x = 7;
                    return a * 10 + b;
                }

                private static void SwapStaticRef(ref int a, ref int b, int n)
                {
                    if (n == 0)
                    {
                        s_x += 10;
                        a += 1;
                        b += 2;
                        return;
                    }
                    SwapStaticRef(ref b, ref a, n - 1);
                }

                private static int PingStatic(in int a, in int b, int n)
                {
                    if (n == 0) { s_x = 7; return a * 10 + b; }
                    return PongStatic(in b, in a, n - 1);
                }

                private static int PongStatic(ref readonly int x, ref readonly int y, int n)
                {
                    if (n == 0) { s_x = 7; return x * 10 + y; }
                    return PingStatic(in y, in x, n - 1);
                }

                private static int ReadCaptured(in int a, Action mutate)
                {
                    mutate();
                    return a;
                }

                private static int ForwardCaptured(ref readonly int a, Action mutate) => ReadCaptured(in a, mutate);

                public static int Get()
                {
                    // 1. 3-hop local forwarding
                    int x1 = 1;
                    int r1 = F1(ref x1, in x1);

                    // 2. Reversed parameter order forwarding
                    int x2 = 2;
                    int r2 = ForwardReversed(ref x2, in x2);

                    // 3. out + in forwarding
                    int x3 = 3;
                    int r3 = ForwardOut(out x3, in x3);

                    // 4. ref + ref forwarding
                    int x4 = 4;
                    int r4 = ForwardBothRef(ref x4, ref x4);

                    // 5. 2-hop struct field forwarding
                    Inner s5 = new Inner { V = 5 };
                    int r5 = ForwardInner1(ref s5, in s5.V);

                    // 6. Nested struct field forwarding
                    Outer o6 = new Outer { Inner = new Inner { V = 6 }, Tag = 1 };
                    int r6 = ForwardOuter(ref o6, in o6.Inner.V);

                    // 7. Single-param static field & static struct field forwarding
                    s_x = 1;
                    int r7a = ForwardStaticOne(in s_x);
                    int sx7 = s_x;
                    s_struct = new Inner { V = 1 };
                    int r7b = ForwardStaticStructField(in s_struct.V);

                    // 8. Static field recursive swap at depths 0, 1, 2, 3 (checking post-recursion reads & final s_x)
                    s_x = 1; int y8 = 2; int d0 = SwapStaticDepth(in s_x, in y8, 0); int sx0 = s_x;
                    s_x = 1; int d1 = SwapStaticDepth(in s_x, in y8, 1); int sx1 = s_x;
                    s_x = 1; int d2 = SwapStaticDepth(in s_x, in y8, 2); int sx2 = s_x;
                    s_x = 1; int d3 = SwapStaticDepth(in s_x, in y8, 3); int sx3 = s_x;

                    // 9. Static field mutable ref swap at depths 1 and 2 + self-aliased ref swap
                    s_x = 1; int y9a = 2; SwapStaticRef(ref s_x, ref y9a, 1); int rx1 = s_x; int ry1 = y9a;
                    s_x = 1; int y9b = 2; SwapStaticRef(ref s_x, ref y9b, 2); int rx2 = s_x; int ry2 = y9b;
                    s_x = 1; SwapStaticRef(ref s_x, ref s_x, 1); int rself = s_x;

                    // 10. Mutual recursion static field swap
                    s_x = 1; int y10 = 2; int m1 = PingStatic(in s_x, in y10, 1);
                    s_x = 1; int m2 = PingStatic(in s_x, in y10, 2);

                    // 11. Lambda-captured local forwarded through helper
                    int cap = 10;
                    int r11 = ForwardCaptured(in cap, () => cap = 61);

                    return (r1 == 42 && x1 == 42 ? 1 : 0)
                        + (r2 == 55 && x2 == 55 ? 2 : 0)
                        + (r3 == 366 && x3 == 66 ? 4 : 0)
                        + (r4 == 77 && x4 == 77 ? 8 : 0)
                        + (r5 == 88 && s5.V == 88 ? 16 : 0)
                        + (r6 == 99 && o6.Inner.V == 99 && o6.Tag == 5 ? 32 : 0)
                        + (r7a == 9 && sx7 == 9 && r7b == 33 && s_struct.V == 33 ? 64 : 0)
                        + (d0 == 72 && sx0 == 7 && d1 == 2772 && sx1 == 7 && d2 == 722772 && sx2 == 7 && d3 == 27722772 && sx3 == 7 ? 128 : 0)
                        + (rx1 == 13 && ry1 == 3 && rx2 == 12 && ry2 == 4 && rself == 14 ? 256 : 0)
                        + (m1 == 27 && m2 == 72 ? 512 : 0)
                        + (r11 == 61 && cap == 61 ? 1024 : 0);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var ctx = TestHelper.CompileSingleContract(src, options);
        Assert.IsTrue(ctx.Success, $"{optimization}: {string.Join(Environment.NewLine, ctx.Diagnostics)}");
        var (nef, manifest, _) = ctx.CreateResults();
        var engine = new TestEngine(true) { Fee = 200_00000000 };
        var actual = engine.Deploy<RecursiveAliasSingleGetProxy>(nef, manifest).Get();
        Assert.AreEqual<BigInteger?>(2047, actual);
    }

    [TestMethod]
    public void RefIndexerBinding_ReportsUnsupportedSyntax()
    {
        var options = TestHelper.CreateDefaultOptions();
        var context = TestHelper.CompileSingleContract(RefIndexerUnsupportedSource, options);
        Assert.IsFalse(context.Success);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.SyntaxNotSupported));
    }

    public abstract class RefReadonlyContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("exportedDouble")] public abstract BigInteger? ExportedDouble(BigInteger? value);
        [DisplayName("exportedMixed")] public abstract BigInteger? ExportedMixed(BigInteger? a, BigInteger? b, BigInteger? c, BigInteger? d);
        [DisplayName("exportedInstanceMixed")] public abstract BigInteger? ExportedInstanceMixed(BigInteger? a, BigInteger? b, BigInteger? c);
        [DisplayName("testPrimitivesAndCallForms")] public abstract BigInteger? TestPrimitivesAndCallForms();
        [DisplayName("testBigInteger")] public abstract BigInteger? TestBigInteger();
        [DisplayName("testString")] public abstract string? TestString();
        [DisplayName("testStructsAndForwarding")] public abstract BigInteger? TestStructsAndForwarding();
        [DisplayName("testStructDefensiveCopy")] public abstract BigInteger? TestStructDefensiveCopy();
        [DisplayName("testClassAndConstructor")] public abstract BigInteger? TestClassAndConstructor();
        [DisplayName("testInstanceFields")] public abstract BigInteger? TestInstanceFields();
        [DisplayName("testVirtualAndOverride")] public abstract BigInteger? TestVirtualAndOverride();
        [DisplayName("testGenericAndLocalAndDelegate")] public abstract BigInteger? TestGenericAndLocalAndDelegate();
        [DisplayName("testForwardMutableRef")] public abstract BigInteger? TestForwardMutableRef();
        [DisplayName("testRecursiveRefReadonly")] public abstract BigInteger? TestRecursiveRefReadonly();
        [DisplayName("testClassStructMutation")] public abstract BigInteger? TestClassStructMutation();
        [DisplayName("testStaticFieldAliasing")] public abstract BigInteger? TestStaticFieldAliasing();
        [DisplayName("testSameVariableAliasing")] public abstract BigInteger? TestSameVariableAliasing();
        [DisplayName("testStructAndInstanceAliasing")] public abstract BigInteger? TestStructAndInstanceAliasing();
        [DisplayName("testNestedAndEdgeCases")] public abstract BigInteger? TestNestedAndEdgeCases();
        [DisplayName("testArrayElementAliasing")] public abstract BigInteger? TestArrayElementAliasing();
        [DisplayName("testArrayElementBoundsProbe")] public abstract BigInteger? TestArrayElementBoundsProbe(bool singleParam, bool nullArray);
        [DisplayName("testRecursiveMixedByRef")] public abstract BigInteger? TestRecursiveMixedByRef();
    }

    public abstract class RefReadonlyRegressionContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("testFromEndArrayElementAliasing")] public abstract BigInteger? TestFromEndArrayElementAliasing();
        [DisplayName("testFromEndArrayBoundsProbe")] public abstract BigInteger? TestFromEndArrayBoundsProbe(bool singleParam, bool nullArray, BigInteger distance);
        [DisplayName("testMultidimensionalArrayElementAliasing")] public abstract BigInteger? TestMultidimensionalArrayElementAliasing();
        [DisplayName("testMultidimensionalArrayBoundsProbe")] public abstract BigInteger? TestMultidimensionalArrayBoundsProbe(bool singleParam, bool nullArray, BigInteger row, BigInteger col);
        [DisplayName("testIndirectRecursionByRef")] public abstract BigInteger? TestIndirectRecursionByRef();
    }

    public abstract class RefLocalsAndStructFieldPathsContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("testRefLocalForwarding")] public abstract BigInteger? TestRefLocalForwarding();
        [DisplayName("testStructFieldReplacement")] public abstract BigInteger? TestStructFieldReplacement();
        [DisplayName("testRefLocalToStructFieldAndForwarding")] public abstract BigInteger? TestRefLocalToStructFieldAndForwarding();
    }

    public abstract class RefReadonlyEdgeCasesContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("testStructThisAndRefBindingPaths")] public abstract BigInteger? TestStructThisAndRefBindingPaths();
        [DisplayName("testMemberAccessAndNonAddressableAndOperators")] public abstract BigInteger? TestMemberAccessAndNonAddressableAndOperators();
    }

    public abstract class SmallRecursiveShadowContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("testSwappedRecursiveByRef")] public abstract BigInteger? TestSwappedRecursiveByRef();
    }

    public abstract class RecursiveSwapContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("getInSwap")] public abstract BigInteger? GetInSwap();
        [DisplayName("getRefReadonlySwap")] public abstract BigInteger? GetRefReadonlySwap();
        [DisplayName("testAllSwaps")] public abstract BigInteger? TestAllSwaps();
    }

    public abstract class RecursiveAliasSingleGetProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")] public abstract BigInteger? Get();
    }

    public abstract class AliasProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")] public abstract BigInteger? Get();
    }

    public abstract class RecursiveSwapWritebackProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")] public abstract BigInteger? Get();
        [DisplayName("getDistinct")] public abstract BigInteger? GetDistinct();
    }
}
