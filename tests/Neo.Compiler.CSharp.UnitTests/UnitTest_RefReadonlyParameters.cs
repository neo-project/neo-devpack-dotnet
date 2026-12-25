// Copyright (C) 2015-2026 The Neo Project.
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
    }
}
