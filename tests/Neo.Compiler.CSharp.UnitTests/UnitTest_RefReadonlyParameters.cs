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
            }

            private class DerivedReader : BaseReader
            {
                public override int Compute(ref readonly Point p) => base.Compute(in p) + p.X * 10;
            }

            private delegate int PointReader(ref readonly Point p);

            private static int s_staticInt = 15;
            private static Point s_staticPoint = new Point(7, 8);
            private int _instanceInt = 9;
            private Point _instancePoint = new Point(3, 4);

            public static int ExportedDouble(ref readonly int value) => value * 2;

            private static int ReadInt(ref readonly int value) => value + 1;
            private static BigInteger ReadBigInt(ref readonly BigInteger value) => value * 3;
            private static string ReadString(ref readonly string text) => text + "!";
            private static int SumPoint(ref readonly Point p) => p.Sum();
            private static int SumPointNamed(ref readonly Point p, int scale = 1) => (p.X + p.Y) * scale;
            private static int ReadOptional(ref readonly int value = 5) => value * 2;
            private static int ReadBox(ref readonly ItemBox box) => box.Value + box.Location.X + box.Location.Y;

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
                return RecursiveRead(3); // (4+4) + (3+3) + (2+2) = 18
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
        Assert.AreEqual(new BigInteger(18), contract.TestRecursiveRefReadonly());
    }

    public abstract class RefReadonlyContractProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("exportedDouble")] public abstract BigInteger? ExportedDouble(BigInteger? value);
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
    }
}
