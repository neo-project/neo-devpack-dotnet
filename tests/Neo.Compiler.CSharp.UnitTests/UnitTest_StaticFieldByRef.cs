// Copyright (C) 2015-2027 The Neo Project.
//
// UnitTest_StaticFieldByRef.cs file belongs to the neo project and is free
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
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StaticFieldByRef
{
    private const string VirtualSource = """
        using Neo.SmartContract.Framework;

        public static class ExternalHolder
        {
            public static int Value;
        }

        public class BaseWorker
        {
            public virtual void SetRef(ref int x)
            {
                x += 7;
            }

            public virtual void SetOut(out int x)
            {
                x = 31;
            }

            public virtual void AddPair(ref int a, ref int b)
            {
                a += 3;
                b += 5;
            }
        }

        public class DerivedWorker : BaseWorker
        {
            public override void SetRef(ref int x)
            {
                base.SetRef(ref x);
                x += 10;
            }

            public override void SetOut(out int x)
            {
                x = 41;
            }

            public override void AddPair(ref int a, ref int b)
            {
                a += 4;
                b += 6;
            }
        }

        public class AliasingWorker : BaseWorker
        {
            public override void SetRef(ref int x)
            {
                x = 1;
                VirtualStaticFieldContract.Shared = 20;
                x += 2;
            }
        }

        public abstract class AbstractWorker
        {
            public abstract void SetRef(ref int x);
            public abstract void SetOut(out int x);
        }

        public class ConcreteWorker : AbstractWorker
        {
            public override void SetRef(ref int x) => x += 23;
            public override void SetOut(out int x) => x = 53;
        }

        public class VirtualStaticFieldContract : SmartContract
        {
            public static int Shared;
            private static int Second;

            public static int VirtualSingleRef()
            {
                Shared = 2;
                BaseWorker w = new BaseWorker();
                w.SetRef(ref Shared);
                return Shared;
            }

            public static int OverrideSingleRef()
            {
                Shared = 2;
                BaseWorker w = new DerivedWorker();
                w.SetRef(ref Shared);
                return Shared;
            }

            public static int AbstractSingleRef()
            {
                Shared = 5;
                AbstractWorker w = new ConcreteWorker();
                w.SetRef(ref Shared);
                return Shared;
            }

            public static int VirtualSingleOut()
            {
                Shared = 99;
                BaseWorker w = new BaseWorker();
                w.SetOut(out Shared);
                return Shared;
            }

            public static int OverrideSingleOut()
            {
                Shared = 99;
                BaseWorker w = new DerivedWorker();
                w.SetOut(out Shared);
                return Shared;
            }

            public static int AbstractSingleOut()
            {
                Shared = 99;
                AbstractWorker w = new ConcreteWorker();
                w.SetOut(out Shared);
                return Shared;
            }

            public static int VirtualSingleRefDirectAndParamAlias()
            {
                Shared = 0;
                BaseWorker w = new AliasingWorker();
                w.SetRef(ref Shared);
                return Shared;
            }

            public static int VirtualSingleRefLocal()
            {
                int local = 3;
                BaseWorker w = new DerivedWorker();
                w.SetRef(ref local);
                return local;
            }

            public static int VirtualTwoRefStaticFields()
            {
                Shared = 10;
                Second = 20;
                BaseWorker w = new DerivedWorker();
                w.AddPair(ref Shared, ref Second);
                return Shared * 100 + Second;
            }

            public static int VirtualTwoRefSameStaticField()
            {
                Shared = 10;
                BaseWorker w = new DerivedWorker();
                w.AddPair(ref Shared, ref Shared);
                return Shared;
            }

            public static int VirtualConditionalAccessSingleRef()
            {
                Shared = 1;
                BaseWorker? w = new DerivedWorker();
                w?.SetRef(ref Shared);
                return Shared;
            }

            public static int VirtualExternalStaticField()
            {
                ExternalHolder.Value = 4;
                BaseWorker w = new DerivedWorker();
                w.SetRef(ref ExternalHolder.Value);
                return ExternalHolder.Value;
            }
        }
        """;

    private const string DelegateSource = """
        using System.Numerics;
        using Neo.SmartContract.Framework;

        public delegate void RefAction(ref int value);
        public delegate void OutAction(out int value);
        public delegate void TwoRefAction(ref int first, ref int second);
        public delegate int TwoRefFunc(ref int first, ref int second);
        public delegate int OneRefFunc(ref int value);
        public delegate int OneOutFunc(out int value);
        public delegate void BigIntRefAction(ref BigInteger value);
        public delegate void StringRefAction(ref string? value);
        public delegate int TwoCounterRefFunc(ref Counter first, ref Counter second);
        public delegate int OneCounterRefFunc(ref Counter value);
        public delegate void BoxRefAction(Box holder, ref int value);

        public struct Counter
        {
            public int N;
            public void Inc() => N++;
        }

        public static class ExternalBoxedHolder
        {
            public static int Value = 15;
            public static string? Text;
        }

        public class Box
        {
            public int Value;
        }

        public class DelegateStaticFieldContract : SmartContract
        {
            private static int FieldA;
            private static int FieldB;
            private static int InitField = 10;
            private static BigInteger BigField = 5;
            private static string? NullableText;
            private static Counter CounterField = new Counter { N = 3 };
            private static int ForwardOnlyField;
            private static int RefLocalOnlyField;
            private static int RefReassignField;

            private static void Bump(ref int x) => x += 7;
            private static void WriteOut(out int x) => x = 42;
            private static void AddBoth(ref int a, ref int b)
            {
                a += 3;
                b += 5;
            }

            private static void WriteSecond(ref int a, ref int b)
            {
                b = 88;
            }

            private static int SetFirstReadSecond(ref int a, ref int b)
            {
                a = 7;
                return b;
            }

            private static int WriteDirectReadParam(ref int x)
            {
                FieldA = 99;
                return x;
            }

            private static int WriteParamReadDirect(ref int x)
            {
                x = 42;
                return FieldA;
            }

            private static int ReadDirectThenWriteOut(out int x)
            {
                int prev = FieldA;
                x = prev + 5;
                return FieldA;
            }

            private static void WriteBoxAndParam(Box holder, ref int x)
            {
                x = 2;
                holder.Value = 30;
                x += 4;
            }

            private static void DirectAddPair(ref int a, ref int b)
            {
                a += 2;
                b += 3;
            }

            private static int SetFirstCounterReadSecond(ref Counter a, ref Counter b)
            {
                a.N = 7;
                int afterFieldMutate = b.N;
                a = new Counter { N = 42 };
                return afterFieldMutate * 100 + b.N;
            }

            private static int WriteDirectCounterReadParam(ref Counter x)
            {
                CounterField = new Counter { N = 99 };
                return x.N;
            }

            private static int WriteDirectForwardOnly(ref int x)
            {
                ForwardOnlyField = 77;
                return x;
            }

            private static int ForwardToDelegateOnly(ref int x)
            {
                OneRefFunc d = WriteDirectForwardOnly;
                return d(ref x);
            }

            private static int WriteDirectRefLocalOnly(ref int x)
            {
                RefLocalOnlyField = 88;
                return x;
            }

            private static int WriteDirectRefReassign(ref int x)
            {
                RefReassignField = 66;
                return x;
            }

            private static void SetExternalDirectAndParam(ref int x)
            {
                ExternalBoxedHolder.Value += 4;
                x += 6;
            }

            public static int DirectRef()
            {
                FieldA = 5;
                RefAction d = Bump;
                d(ref FieldA);
                return FieldA;
            }

            public static int InvokeRef()
            {
                FieldA = 6;
                RefAction d = Bump;
                d.Invoke(ref FieldA);
                return FieldA;
            }

            public static int ConditionalInvokeRef()
            {
                FieldA = 8;
                RefAction? d = Bump;
                d?.Invoke(ref FieldA);
                return FieldA;
            }

            public static int DirectOut()
            {
                FieldA = 1;
                OutAction d = WriteOut;
                d(out FieldA);
                return FieldA;
            }

            public static int InvokeOut()
            {
                FieldA = 1;
                OutAction d = WriteOut;
                d.Invoke(out FieldA);
                return FieldA;
            }

            public static int LambdaRef()
            {
                FieldA = 9;
                RefAction d = (ref int x) => x += 13;
                d(ref FieldA);
                return FieldA;
            }

            public static int TwoRefDistinct()
            {
                FieldA = 10;
                FieldB = 20;
                TwoRefAction d = AddBoth;
                d(ref FieldA, ref FieldB);
                return FieldA * 100 + FieldB;
            }

            public static int TwoRefSame()
            {
                FieldA = 10;
                TwoRefAction d = WriteSecond;
                d(ref FieldA, ref FieldA);
                return FieldA;
            }

            public static int TwoRefSameSetFirst()
            {
                FieldA = 1;
                TwoRefFunc d = SetFirstReadSecond;
                int ret = d(ref FieldA, ref FieldA);
                return ret * 100 + FieldA;
            }

            public static int TwoRefSameSetFirstInvoke()
            {
                FieldA = 1;
                TwoRefFunc d = SetFirstReadSecond;
                int ret = d.Invoke(ref FieldA, ref FieldA);
                return ret * 100 + FieldA;
            }

            public static int DirectStaticWriteDuringDelegate()
            {
                FieldA = 1;
                OneRefFunc d = WriteDirectReadParam;
                int ret = d(ref FieldA);
                return ret * 1000 + FieldA;
            }

            public static int DirectStaticWriteDuringDelegateInvoke()
            {
                FieldA = 1;
                OneRefFunc d = WriteDirectReadParam;
                int ret = d.Invoke(ref FieldA);
                return ret * 1000 + FieldA;
            }

            public static int ParamWriteReadDirectStaticDuringDelegate()
            {
                FieldA = 1;
                OneRefFunc d = WriteParamReadDirect;
                int ret = d(ref FieldA);
                return ret * 100 + FieldA;
            }

            public static int ParamWriteReadDirectStaticDuringDelegateInvoke()
            {
                FieldA = 1;
                OneRefFunc d = WriteParamReadDirect;
                int ret = d.Invoke(ref FieldA);
                return ret * 100 + FieldA;
            }

            public static int OutParamReadsDirectStaticBeforeWrite()
            {
                FieldA = 10;
                OneOutFunc d = ReadDirectThenWriteOut;
                int ret = d(out FieldA);
                return ret * 100 + FieldA;
            }

            public static int InitializerAndCompoundOps()
            {
                int initial = InitField;
                RefAction d = Bump;
                d(value: ref InitField);
                InitField += 5;
                int pre = ++InitField;
                int post = InitField++;
                int preDec = --InitField;
                int postDec = InitField--;
                return initial * 1000000 + pre * 10000 + post * 100 + (preDec - postDec) * 10 + (InitField - 21);
            }

            public static int CoalesceAndTupleOnBoxedStatic()
            {
                NullableText = null;
                string? first = NullableText ??= "ab";
                string? second = NullableText ??= "cd";
                StringRefAction d = (ref string? s) => s = s + "!";
                d(ref NullableText);

                ExternalBoxedHolder.Text = null;
                ExternalBoxedHolder.Text ??= "xy";
                d(ref ExternalBoxedHolder.Text);

                int a = 1;
                (FieldA, ExternalBoxedHolder.Value) = (3, 4);
                return (first == "ab" && second == "ab" && NullableText == "ab!" && ExternalBoxedHolder.Text == "xy!" ? 100 : 0)
                    + FieldA * 10 + ExternalBoxedHolder.Value + a - 1;
            }

            public static int ExternalHelperBoxedField()
            {
                int initial = ExternalBoxedHolder.Value;
                RefAction d = SetExternalDirectAndParam;
                d(ref ExternalBoxedHolder.Value);
                ExternalBoxedHolder.Value += 2;
                int post = ExternalBoxedHolder.Value++;
                int pre = ++ExternalBoxedHolder.Value;
                return initial * 10000 + post * 100 + pre;
            }

            public static BigInteger BoxedFieldDirectDelegateAndTryParse()
            {
                BigIntRefAction d = (ref BigInteger v) => v += 10;
                d(ref BigField);
                BigInteger afterDelegate = BigField;

                bool ok = BigInteger.TryParse("123", out BigField);
                if (!ok) return -1;
                BigInteger afterTryParse = BigField;

                FieldA = 5;
                DirectAddPair(ref FieldA, ref FieldA);
                bool okInt = int.TryParse("456", out FieldB);
                if (!okInt) return -2;

                return afterDelegate * 10000000 + afterTryParse * 10000 + FieldA * 1000 + FieldB;
            }

            public static int BoxedStructDelegateAliasing()
            {
                int initN = CounterField.N;
                CounterField.Inc();
                Counter copy = CounterField;
                copy.N = 999;

                TwoCounterRefFunc d2 = SetFirstCounterReadSecond;
                int r1 = d2(ref CounterField, ref CounterField);
                int after1 = CounterField.N;

                OneCounterRefFunc d1 = WriteDirectCounterReadParam;
                int r2 = d1(ref CounterField);
                int after2 = CounterField.N;

                return initN * 100000000 + r1 * 100000 + after1 * 1000 + (r2 == 99 && after2 == 99 ? 1 : 0);
            }

            public static int ForwardOnlyStaticFieldThroughParam()
            {
                ForwardOnlyField = 5;
                int ret = ForwardToDelegateOnly(ref ForwardOnlyField);
                return ret * 100 + ForwardOnlyField;
            }

            public static int RefLocalAndReassignToBoxedStatic()
            {
                RefLocalOnlyField = 2;
                ref int r1 = ref RefLocalOnlyField;
                OneRefFunc d1 = WriteDirectRefLocalOnly;
                int ret1 = d1(ref r1);
                r1 += 1;

                int other = 0;
                RefReassignField = 3;
                ref int r2 = ref other;
                r2 = ref RefReassignField;
                OneRefFunc d2 = WriteDirectRefReassign;
                int ret2 = d2(ref r2);
                int after2 = r2;

                return ret1 * 1000000 + RefLocalOnlyField * 10000 + ret2 * 100 + after2;
            }

            public static int RefInstanceField()
            {
                var box = new Box { Value = 5 };
                RefAction d = Bump;
                d(ref box.Value);
                return box.Value;
            }

            public static int OutInstanceField()
            {
                var box = new Box { Value = 5 };
                OutAction d = WriteOut;
                d.Invoke(out box.Value);
                return box.Value;
            }

            public static int RefInstanceFieldDirectAndParamAlias()
            {
                var box = new Box { Value = 1 };
                BoxRefAction d = WriteBoxAndParam;
                d(box, ref box.Value);
                return box.Value;
            }

            private static void ForwardThroughDelegate(ref int x)
            {
                RefAction d = Bump;
                d(ref x);
            }

            public static int ForwardRefParamThroughDelegate()
            {
                int local = 1;
                ForwardThroughDelegate(ref local);

                FieldA = 2;
                ForwardThroughDelegate(ref FieldA);

                var box = new Box { Value = 3 };
                ForwardThroughDelegate(ref box.Value);

                return local * 10000 + FieldA * 100 + box.Value;
            }
        }
        """;

    private const string ExternalOnlyBoxedSource = """
        using Neo.SmartContract.Framework;

        public delegate int TwoRefFunc(ref int a, ref int b);

        public static class StandaloneHelper
        {
            public static int Shared;
        }

        public class ExternalOnlyBoxedContract : SmartContract
        {
            private static int SetFirst(ref int a, ref int b)
            {
                a = 17;
                return b;
            }

            public static int Run()
            {
                StandaloneHelper.Shared = 1;
                TwoRefFunc d = SetFirst;
                int ret = d(ref StandaloneHelper.Shared, ref StandaloneHelper.Shared);
                return ret * 100 + StandaloneHelper.Shared;
            }
        }
        """;

    private const string StaticCtorBoxedSource = """
        using Neo.SmartContract.Framework;

        public delegate int OneRefFunc(ref int x);

        public class StaticCtorBoxedContract : SmartContract
        {
            private static int CtorField;
            private static int Observed;

            static StaticCtorBoxedContract()
            {
                OneRefFunc d = WriteDirect;
                Observed = d(ref CtorField);
            }

            private static int WriteDirect(ref int x)
            {
                CtorField = 55;
                return x;
            }

            public static int GetObserved() => Observed;
        }
        """;

    private const string StaticCtorHelperBoxedSource = """
        using Neo.SmartContract.Framework;

        public delegate int Callback(ref int value);

        public static class Helper
        {
            public static int X;
            public static int Write(ref int value) { return value; }

            public static int Go()
            {
                X = 55;
                Callback d = Write;
                return d(ref X);
            }
        }

        public class Sample : SmartContract
        {
            static int Seen;
            static Sample() { Seen = Helper.Go(); }
            public static int Run() => Seen;
        }
        """;

    private const string StaticCtorTransitiveAndVirtualHelperBoxedSource = """
        using Neo.SmartContract.Framework;

        public delegate int Callback(ref int value);

        public static class TransitiveHelper
        {
            public static int BaseSeed = 50;
            public static int X;
            public static int Write(ref int value) { X += 5; return value; }

            public static int Go()
            {
                X = BaseSeed;
                Callback d = Write;
                return d(ref X);
            }
        }

        public static class StepB
        {
            public static int Run() => TransitiveHelper.Go();
        }

        public static class StepA
        {
            public static int Run() => StepB.Run();
        }

        public static class PropertyHelper
        {
            public static int PropX;
            public static int Read(ref int value) => value;

            public static int Target
            {
                set
                {
                    PropX = value;
                    Callback d = Read;
                    PropX = d(ref PropX) + 1;
                }
            }
        }

        public abstract class VirtualInitBase
        {
            public abstract int Init();
        }

        public class VirtualInitDerived : VirtualInitBase
        {
            public static int VirtualX;
            public static int Read(ref int value) => value;

            public override int Init()
            {
                VirtualX = 77;
                Callback d = Read;
                return d(ref VirtualX);
            }
        }

        public class Sample : SmartContract
        {
            static int TransitiveSeen;
            static int PropSeen;
            static int VirtualSeen;

            static Sample()
            {
                TransitiveSeen = StepA.Run();
                PropertyHelper.Target = 33;
                PropSeen = PropertyHelper.PropX;
                VirtualInitBase v = new VirtualInitDerived();
                VirtualSeen = v.Init();
            }

            public static int Run() => TransitiveSeen * 10000 + PropSeen * 100 + VirtualSeen;
        }
        """;

    private const string StaticFieldInitializerHelperBoxedSource = """
        using Neo.SmartContract.Framework;

        public delegate int Callback(ref int value);

        public static class InitHelper
        {
            public static int X;
            public static int Write(ref int value) { X += 5; return value; }

            public static int Go()
            {
                X = 50;
                Callback d = Write;
                return d(ref X);
            }
        }

        public class Sample : SmartContract
        {
            static int Seen = InitHelper.Go();
            public static int Run() => Seen;
        }
        """;

    private const string ConstructorAndRefLocalForwardSource = """
        using Neo.SmartContract.Framework;

        public delegate int Callback(ref int value);

        public class Worker
        {
            public Worker(ref int value)
            {
                Callback d = CtorAndRefLocalForwardContract.Write;
                CtorAndRefLocalForwardContract.Seen = d(ref value);
            }

            public Worker(ref int value, Callback callback)
            {
                CtorAndRefLocalForwardContract.Seen = callback(ref value);
            }
        }

        public class DerivedWorker : Worker
        {
            public DerivedWorker(ref int value, Callback callback) : base(ref value, callback)
            {
            }

            public DerivedWorker(ref int value, Callback callback, int ignored) : this(ref value, callback)
            {
                _ = ignored;
            }
        }

        public class CtorAndRefLocalForwardContract : SmartContract
        {
            private static int X;
            private static int XImplicit;
            private static int XBaseCtor;
            private static int XThisCtor;
            private static int Y;
            private static int Z;
            private static int W;
            private static int DirectX;
            public static int Seen;

            public static int Write(ref int value) { X = 55; return value; }
            private static int WriteImplicit(ref int value) { XImplicit = 55; return value; }
            private static int WriteBaseCtor(ref int value) { XBaseCtor = 55; return value; }
            private static int WriteThisCtor(ref int value) { XThisCtor = 55; return value; }
            private static int WriteY(ref int value) { Y = 55; return value; }
            private static int WriteZ(ref int value) { Z = 55; return value; }
            private static int WriteW(ref int value) { W = 55; return value; }
            private static int WriteDirectX(ref int value) { DirectX = 55; return value; }

            private static int ForwardThroughRefLocal(ref int arg)
            {
                ref int temp = ref arg;
                Callback d = WriteY;
                return d(ref temp);
            }

            private static int ForwardThroughChainedRefLocal(ref int arg)
            {
                ref int first = ref arg;
                ref int second = ref first;
                Callback d = WriteZ;
                return d(ref second);
            }

            public static int ForwardViaConstructor()
            {
                X = 1;
                Seen = 0;
                var obj = new Worker(ref X);
                _ = obj;
                return Seen;
            }

            public static int ForwardViaImplicitConstructor()
            {
                XImplicit = 1;
                Seen = 0;
                Worker obj = new(ref XImplicit, WriteImplicit);
                _ = obj;
                return Seen;
            }

            public static int ForwardViaBaseConstructorInitializer()
            {
                XBaseCtor = 1;
                Seen = 0;
                var obj = new DerivedWorker(ref XBaseCtor, WriteBaseCtor);
                _ = obj;
                return Seen;
            }

            public static int ForwardViaThisConstructorInitializer()
            {
                XThisCtor = 1;
                Seen = 0;
                var obj = new DerivedWorker(ref XThisCtor, WriteThisCtor, 0);
                _ = obj;
                return Seen;
            }

            public static int ForwardParamViaRefLocal()
            {
                Y = 1;
                return ForwardThroughRefLocal(ref Y);
            }

            public static int ForwardParamViaChainedRefLocal()
            {
                Z = 1;
                return ForwardThroughChainedRefLocal(ref Z);
            }

            public static int ForwardViaRefLocalToDirectStaticField()
            {
                DirectX = 1;
                ref int temp = ref DirectX;
                return WriteDirectX(ref temp);
            }

            public static int ForwardViaOutRefLocalParam()
            {
                W = 1;
                return ForwardOutThroughRefLocal(ref W);
            }

            private static int WriteOutW(out int value) { W = 55; value = 55; return W; }
            private delegate int OutCallback(out int value);

            private static int ForwardOutThroughRefLocal(ref int arg)
            {
                ref int temp = ref arg;
                OutCallback d = WriteOutW;
                return d(out temp);
            }
        }
        """;

    private const string VirtualRecursiveAndForwardSource = """
        using Neo.SmartContract.Framework;

        public delegate void RefDelegate(ref int x);

        public class VirtualHelper
        {
            public virtual void Sum(int n, ref int x)
            {
                if (n > 0)
                {
                    x += n;
                    Sum(n - 1, ref x);
                }
            }

            public virtual void Call(RefDelegate d, ref int x)
            {
                d(ref x);
            }
        }

        public class NonVirtualHelper
        {
            public void Call(RefDelegate d, ref int x)
            {
                d(ref x);
            }
        }

        public class VirtualRecursiveAndForwardContract : SmartContract
        {
            private static int F;
            private static int G;
            private static int H;

            private static void SetG(ref int x) => G = 20;
            private static void SetH(ref int x) => H = 30;

            public static int Recursive()
            {
                F = 1;
                new VirtualHelper().Sum(4, ref F);
                return F;
            }

            public static int Forward()
            {
                G = 1;
                new VirtualHelper().Call(SetG, ref G);
                return G;
            }

            public static int NonVirtualForward()
            {
                H = 1;
                new NonVirtualHelper().Call(SetH, ref H);
                return H;
            }
        }
        """;

    private const string TryParseSource = """
        using System;
        using System.Numerics;
        using Neo.SmartContract.Framework;

        public enum Color
        {
            None = 0,
            Red = 1,
            Green = 2,
            Blue = 3
        }

        public class ParseBox
        {
            public int IntVal;
            public BigInteger BigVal;
            public bool BoolVal;
            public char CharVal;
            public Color EnumVal;
        }

        public class TryParseStaticFieldContract : SmartContract
        {
            private static byte ByteField;
            private static sbyte SByteField;
            private static short ShortField;
            private static ushort UShortField;
            private static int IntField;
            private static uint UIntField;
            private static long LongField;
            private static ulong ULongField;
            private static BigInteger BigField;
            private static bool BoolField;
            private static char CharField;
            private static Color EnumField;
            private static object? EnumObjField;

            public static int ParseIntSuccess()
            {
                IntField = 1;
                bool ok = int.TryParse("42", out IntField);
                return ok ? IntField : -1;
            }

            public static int ParseIntFailure()
            {
                IntField = 99;
                bool ok = int.TryParse("bad", out IntField);
                return ok ? -1 : IntField;
            }

            public static BigInteger ParseNumericTypes()
            {
                ByteField = 1;
                SByteField = 1;
                ShortField = 1;
                UShortField = 1;
                UIntField = 1;
                LongField = 1;
                ULongField = 1;

                bool ok = byte.TryParse("200", out ByteField)
                    && sbyte.TryParse("-50", out SByteField)
                    && short.TryParse("-1234", out ShortField)
                    && ushort.TryParse("50000", out UShortField)
                    && uint.TryParse("100000", out UIntField)
                    && long.TryParse("-200000", out LongField)
                    && ulong.TryParse("300000", out ULongField);

                if (!ok) return -1;
                return (BigInteger)ByteField + SByteField + ShortField + UShortField + UIntField + LongField + ULongField;
            }

            public static BigInteger ParseBigInteger()
            {
                BigField = 1;
                bool ok = BigInteger.TryParse("123456789012345678901234567890", out BigField);
                return ok ? BigField : -1;
            }

            public static int ParseBool()
            {
                BoolField = false;
                bool ok1 = bool.TryParse("true", out BoolField);
                int r1 = ok1 && BoolField ? 1 : 0;

                bool ok2 = bool.TryParse("false", out BoolField);
                int r2 = ok2 && !BoolField ? 2 : 0;

                BoolField = true;
                bool ok3 = bool.TryParse("nope", out BoolField);
                int r3 = !ok3 && !BoolField ? 4 : 0;

                return r1 + r2 + r3;
            }

            public static int ParseChar()
            {
                CharField = 'A';
                bool ok1 = char.TryParse("Z", out CharField);
                int c1 = ok1 ? (int)CharField : -1;

                bool ok2 = char.TryParse("ZZ", out CharField);
                int c2 = !ok2 && CharField == '\0' ? 1 : 0;

                return c1 * 10 + c2;
            }

            public static int ParseEnumGeneric()
            {
                EnumField = Color.None;
                bool ok1 = Enum.TryParse<Color>("Green", out EnumField);
                int v1 = ok1 ? (int)EnumField : -1;

                EnumField = Color.None;
                bool ok2 = Enum.TryParse<Color>("blue", true, out EnumField);
                int v2 = ok2 ? (int)EnumField : -1;

                return v1 * 10 + v2;
            }

            public static int ParseEnumNonGeneric()
            {
                EnumObjField = Color.None;
                bool ok1 = Enum.TryParse(typeof(Color), "Red", out EnumObjField);
                int v1 = ok1 ? (int)(Color)EnumObjField! : -1;

                EnumObjField = Color.None;
                bool ok2 = Enum.TryParse(typeof(Color), "green", true, out EnumObjField);
                int v2 = ok2 ? (int)(Color)EnumObjField! : -1;

                return v1 * 10 + v2;
            }

            public static BigInteger ParseInstanceFields()
            {
                var box = new ParseBox
                {
                    IntVal = 1,
                    BigVal = 1,
                    BoolVal = false,
                    CharVal = 'A',
                    EnumVal = Color.None
                };

                bool ok = int.TryParse("42", out box.IntVal)
                    && BigInteger.TryParse("1000", out box.BigVal)
                    && bool.TryParse("true", out box.BoolVal)
                    && char.TryParse("B", out box.CharVal)
                    && Enum.TryParse<Color>("Blue", out box.EnumVal);

                if (!ok) return -1;
                return box.IntVal + box.BigVal + (box.BoolVal ? 10 : 0) + (int)box.CharVal + (int)box.EnumVal;
            }

            private static bool ParseIntoRef(string s, ref int target)
            {
                return int.TryParse(s, out target);
            }

            public static int ParseThroughRefParam()
            {
                int local = 1;
                IntField = 2;
                var box = new ParseBox { IntVal = 3 };

                bool ok = ParseIntoRef("11", ref local)
                    && ParseIntoRef("22", ref IntField)
                    && ParseIntoRef("33", ref box.IntVal);

                return ok ? local * 10000 + IntField * 100 + box.IntVal : -1;
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void VirtualMethodsWriteBackStaticField(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(VirtualSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<VirtualStaticFieldTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(9), contract.VirtualSingleRef());
        Assert.AreEqual(new BigInteger(19), contract.OverrideSingleRef());
        Assert.AreEqual(new BigInteger(28), contract.AbstractSingleRef());
        Assert.AreEqual(new BigInteger(31), contract.VirtualSingleOut());
        Assert.AreEqual(new BigInteger(41), contract.OverrideSingleOut());
        Assert.AreEqual(new BigInteger(53), contract.AbstractSingleOut());
        Assert.AreEqual(new BigInteger(22), contract.VirtualSingleRefDirectAndParamAlias());
        Assert.AreEqual(new BigInteger(20), contract.VirtualSingleRefLocal());
        Assert.AreEqual(new BigInteger(1426), contract.VirtualTwoRefStaticFields());
        Assert.AreEqual(new BigInteger(20), contract.VirtualTwoRefSameStaticField());
        Assert.AreEqual(new BigInteger(18), contract.VirtualConditionalAccessSingleRef());
        Assert.AreEqual(new BigInteger(21), contract.VirtualExternalStaticField());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DelegatesWriteBackStaticAndInstanceFields(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(DelegateSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<DelegateStaticFieldTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(12), contract.DirectRef());
        Assert.AreEqual(new BigInteger(13), contract.InvokeRef());
        Assert.AreEqual(new BigInteger(15), contract.ConditionalInvokeRef());
        Assert.AreEqual(new BigInteger(42), contract.DirectOut());
        Assert.AreEqual(new BigInteger(42), contract.InvokeOut());
        Assert.AreEqual(new BigInteger(22), contract.LambdaRef());
        Assert.AreEqual(new BigInteger(1325), contract.TwoRefDistinct());
        Assert.AreEqual(new BigInteger(88), contract.TwoRefSame());
        Assert.AreEqual(new BigInteger(707), contract.TwoRefSameSetFirst());
        Assert.AreEqual(new BigInteger(707), contract.TwoRefSameSetFirstInvoke());
        Assert.AreEqual(new BigInteger(99099), contract.DirectStaticWriteDuringDelegate());
        Assert.AreEqual(new BigInteger(99099), contract.DirectStaticWriteDuringDelegateInvoke());
        Assert.AreEqual(new BigInteger(4242), contract.ParamWriteReadDirectStaticDuringDelegate());
        Assert.AreEqual(new BigInteger(4242), contract.ParamWriteReadDirectStaticDuringDelegateInvoke());
        Assert.AreEqual(new BigInteger(1515), contract.OutParamReadsDirectStaticBeforeWrite());
        Assert.AreEqual(new BigInteger(10232301), contract.InitializerAndCompoundOps());
        Assert.AreEqual(new BigInteger(134), contract.CoalesceAndTupleOnBoxedStatic());
        Assert.AreEqual(new BigInteger(152729), contract.ExternalHelperBoxedField());
        Assert.AreEqual(new BigInteger(151230456) + new BigInteger(10) * 1000, contract.BoxedFieldDirectDelegateAndTryParse());
        Assert.AreEqual(new BigInteger(374242001), contract.BoxedStructDelegateAliasing());
        Assert.AreEqual(new BigInteger(7777), contract.ForwardOnlyStaticFieldThroughParam());
        Assert.AreEqual(new BigInteger(88896666), contract.RefLocalAndReassignToBoxedStatic());
        Assert.AreEqual(new BigInteger(12), contract.RefInstanceField());
        Assert.AreEqual(new BigInteger(42), contract.OutInstanceField());
        Assert.AreEqual(new BigInteger(34), contract.RefInstanceFieldDirectAndParamAlias());
        Assert.AreEqual(new BigInteger(80910), contract.ForwardRefParamThroughDelegate());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ExternalHelperOnlyBoxedStaticFieldInitializesBox(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(ExternalOnlyBoxedSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<ExternalOnlyBoxedTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(1717), contract.Run());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void StaticConstructorInitializesBoxedStaticFieldBeforeBody(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(StaticCtorBoxedSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<StaticCtorBoxedTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(55), contract.GetObserved());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConstructorAndRefLocalDelegateForwarding(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(ConstructorAndRefLocalForwardSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<CtorAndRefLocalForwardTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(55), contract.ForwardViaConstructor());
        Assert.AreEqual(new BigInteger(55), contract.ForwardViaImplicitConstructor());
        Assert.AreEqual(new BigInteger(55), contract.ForwardViaBaseConstructorInitializer());
        Assert.AreEqual(new BigInteger(55), contract.ForwardViaThisConstructorInitializer());
        Assert.AreEqual(new BigInteger(55), contract.ForwardParamViaRefLocal());
        Assert.AreEqual(new BigInteger(55), contract.ForwardParamViaChainedRefLocal());
        Assert.AreEqual(new BigInteger(55), contract.ForwardViaRefLocalToDirectStaticField());
        Assert.AreEqual(new BigInteger(55), contract.ForwardViaOutRefLocalParam());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void StaticConstructorHelperBoxedField(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(StaticCtorHelperBoxedSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<ExternalOnlyBoxedTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(55), contract.Run());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void StaticConstructorTransitivePropertyAndVirtualHelperBoxedFields(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(StaticCtorTransitiveAndVirtualHelperBoxedSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<ExternalOnlyBoxedTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(553477), contract.Run());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void StaticFieldInitializerHelperBoxedField(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(StaticFieldInitializerHelperBoxedSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<ExternalOnlyBoxedTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(55), contract.Run());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void VirtualRecursiveAndHelperDelegateForwarding(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(VirtualRecursiveAndForwardSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<VirtualRecursiveAndForwardTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(11), contract.Recursive());
        Assert.AreEqual(new BigInteger(20), contract.Forward());
        Assert.AreEqual(new BigInteger(30), contract.NonVirtualForward());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void TryParseWritesBackStaticAndInstanceFields(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(TryParseSource, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");

        var contract = new TestEngine(true).Deploy<TryParseStaticFieldTestContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(42), contract.ParseIntSuccess());
        Assert.AreEqual(BigInteger.Zero, contract.ParseIntFailure());
        Assert.AreEqual(new BigInteger(200 - 50 - 1234 + 50000 + 100000 - 200000 + 300000), contract.ParseNumericTypes());
        Assert.AreEqual(BigInteger.Parse("123456789012345678901234567890"), contract.ParseBigInteger());
        Assert.AreEqual(new BigInteger(7), contract.ParseBool());
        Assert.AreEqual(new BigInteger((int)'Z' * 10 + 1), contract.ParseChar());
        Assert.AreEqual(new BigInteger(23), contract.ParseEnumGeneric());
        Assert.AreEqual(new BigInteger(12), contract.ParseEnumNonGeneric());
        Assert.AreEqual(new BigInteger(42 + 1000 + 10 + (int)'B' + 3), contract.ParseInstanceFields());
        Assert.AreEqual(new BigInteger(112233), contract.ParseThroughRefParam());
    }

    public abstract class VirtualStaticFieldTestContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("virtualSingleRef")] public abstract BigInteger? VirtualSingleRef();
        [DisplayName("overrideSingleRef")] public abstract BigInteger? OverrideSingleRef();
        [DisplayName("abstractSingleRef")] public abstract BigInteger? AbstractSingleRef();
        [DisplayName("virtualSingleOut")] public abstract BigInteger? VirtualSingleOut();
        [DisplayName("overrideSingleOut")] public abstract BigInteger? OverrideSingleOut();
        [DisplayName("abstractSingleOut")] public abstract BigInteger? AbstractSingleOut();
        [DisplayName("virtualSingleRefDirectAndParamAlias")] public abstract BigInteger? VirtualSingleRefDirectAndParamAlias();
        [DisplayName("virtualSingleRefLocal")] public abstract BigInteger? VirtualSingleRefLocal();
        [DisplayName("virtualTwoRefStaticFields")] public abstract BigInteger? VirtualTwoRefStaticFields();
        [DisplayName("virtualTwoRefSameStaticField")] public abstract BigInteger? VirtualTwoRefSameStaticField();
        [DisplayName("virtualConditionalAccessSingleRef")] public abstract BigInteger? VirtualConditionalAccessSingleRef();
        [DisplayName("virtualExternalStaticField")] public abstract BigInteger? VirtualExternalStaticField();
    }

    public abstract class DelegateStaticFieldTestContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("directRef")] public abstract BigInteger? DirectRef();
        [DisplayName("invokeRef")] public abstract BigInteger? InvokeRef();
        [DisplayName("conditionalInvokeRef")] public abstract BigInteger? ConditionalInvokeRef();
        [DisplayName("directOut")] public abstract BigInteger? DirectOut();
        [DisplayName("invokeOut")] public abstract BigInteger? InvokeOut();
        [DisplayName("lambdaRef")] public abstract BigInteger? LambdaRef();
        [DisplayName("twoRefDistinct")] public abstract BigInteger? TwoRefDistinct();
        [DisplayName("twoRefSame")] public abstract BigInteger? TwoRefSame();
        [DisplayName("twoRefSameSetFirst")] public abstract BigInteger? TwoRefSameSetFirst();
        [DisplayName("twoRefSameSetFirstInvoke")] public abstract BigInteger? TwoRefSameSetFirstInvoke();
        [DisplayName("directStaticWriteDuringDelegate")] public abstract BigInteger? DirectStaticWriteDuringDelegate();
        [DisplayName("directStaticWriteDuringDelegateInvoke")] public abstract BigInteger? DirectStaticWriteDuringDelegateInvoke();
        [DisplayName("paramWriteReadDirectStaticDuringDelegate")] public abstract BigInteger? ParamWriteReadDirectStaticDuringDelegate();
        [DisplayName("paramWriteReadDirectStaticDuringDelegateInvoke")] public abstract BigInteger? ParamWriteReadDirectStaticDuringDelegateInvoke();
        [DisplayName("outParamReadsDirectStaticBeforeWrite")] public abstract BigInteger? OutParamReadsDirectStaticBeforeWrite();
        [DisplayName("initializerAndCompoundOps")] public abstract BigInteger? InitializerAndCompoundOps();
        [DisplayName("coalesceAndTupleOnBoxedStatic")] public abstract BigInteger? CoalesceAndTupleOnBoxedStatic();
        [DisplayName("externalHelperBoxedField")] public abstract BigInteger? ExternalHelperBoxedField();
        [DisplayName("boxedFieldDirectDelegateAndTryParse")] public abstract BigInteger? BoxedFieldDirectDelegateAndTryParse();
        [DisplayName("boxedStructDelegateAliasing")] public abstract BigInteger? BoxedStructDelegateAliasing();
        [DisplayName("forwardOnlyStaticFieldThroughParam")] public abstract BigInteger? ForwardOnlyStaticFieldThroughParam();
        [DisplayName("refLocalAndReassignToBoxedStatic")] public abstract BigInteger? RefLocalAndReassignToBoxedStatic();
        [DisplayName("refInstanceField")] public abstract BigInteger? RefInstanceField();
        [DisplayName("outInstanceField")] public abstract BigInteger? OutInstanceField();
        [DisplayName("refInstanceFieldDirectAndParamAlias")] public abstract BigInteger? RefInstanceFieldDirectAndParamAlias();
        [DisplayName("forwardRefParamThroughDelegate")] public abstract BigInteger? ForwardRefParamThroughDelegate();
    }

    public abstract class TryParseStaticFieldTestContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("parseIntSuccess")] public abstract BigInteger? ParseIntSuccess();
        [DisplayName("parseIntFailure")] public abstract BigInteger? ParseIntFailure();
        [DisplayName("parseNumericTypes")] public abstract BigInteger? ParseNumericTypes();
        [DisplayName("parseBigInteger")] public abstract BigInteger? ParseBigInteger();
        [DisplayName("parseBool")] public abstract BigInteger? ParseBool();
        [DisplayName("parseChar")] public abstract BigInteger? ParseChar();
        [DisplayName("parseEnumGeneric")] public abstract BigInteger? ParseEnumGeneric();
        [DisplayName("parseEnumNonGeneric")] public abstract BigInteger? ParseEnumNonGeneric();
        [DisplayName("parseInstanceFields")] public abstract BigInteger? ParseInstanceFields();
        [DisplayName("parseThroughRefParam")] public abstract BigInteger? ParseThroughRefParam();
    }

    public abstract class ExternalOnlyBoxedTestContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run();
    }

    public abstract class StaticCtorBoxedTestContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("getObserved")] public abstract BigInteger? GetObserved();
    }

    public abstract class CtorAndRefLocalForwardTestContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("forwardViaConstructor")] public abstract BigInteger? ForwardViaConstructor();
        [DisplayName("forwardViaImplicitConstructor")] public abstract BigInteger? ForwardViaImplicitConstructor();
        [DisplayName("forwardViaBaseConstructorInitializer")] public abstract BigInteger? ForwardViaBaseConstructorInitializer();
        [DisplayName("forwardViaThisConstructorInitializer")] public abstract BigInteger? ForwardViaThisConstructorInitializer();
        [DisplayName("forwardParamViaRefLocal")] public abstract BigInteger? ForwardParamViaRefLocal();
        [DisplayName("forwardParamViaChainedRefLocal")] public abstract BigInteger? ForwardParamViaChainedRefLocal();
        [DisplayName("forwardViaRefLocalToDirectStaticField")] public abstract BigInteger? ForwardViaRefLocalToDirectStaticField();
        [DisplayName("forwardViaOutRefLocalParam")] public abstract BigInteger? ForwardViaOutRefLocalParam();
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DelegateAndVirtualMutateStructMemberParenthesizedAndGenericStaticFields(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;

            public delegate void RefIntAction(ref int value);
            public delegate void RefGenericAction<T>(ref T value);

            public struct Pair
            {
                public int X;
            }

            public struct Outer
            {
                public Pair Inner;
            }

            public class BaseMutator
            {
                public virtual void Add(ref int value, int delta) => value += delta;
            }

            public class DerivedMutator : BaseMutator
            {
                public override void Add(ref int value, int delta) => value += delta * 2;
            }

            public static class Holder<T>
            {
                public static T Value;
                public static T InvokeValue;
                public static T CondValue;
            }

            public class Contract : SmartContract
            {
                private static Pair _pair = new() { X = 1 };
                private static Outer _outer = new() { Inner = new() { X = 5 } };
                private static int _a = 10;

                private static void AddOne(ref int value) => value += 1;
                private static void SetInt(ref int value) => value = 77;
                private static void ForwardGeneric<T>(ref T target, RefGenericAction<T> action) => action(ref target);
                private static void ForwardGenericInvoke<T>(ref T target, RefGenericAction<T> action) => action.Invoke(ref target);
                private static void ForwardGenericConditional<T>(ref T target, RefGenericAction<T>? action) => action?.Invoke(ref target);

                public static int Run()
                {
                    RefIntAction del = AddOne;
                    del(ref _pair.X);
                    ref int alias = ref _pair.X;
                    del(ref alias);
                    BaseMutator mutator = new DerivedMutator();
                    mutator.Add(ref _pair.X, 3); // 1 + 1 + 1 + 6 = 9

                    del(ref _outer.Inner.X); // 5 + 1 = 6
                    del(ref (_a)); // 10 + 1 = 11

                    Holder<int>.Value = 5;
                    ForwardGeneric<int>(ref Holder<int>.Value, SetInt); // 77

                    Holder<int>.InvokeValue = 5;
                    ForwardGenericInvoke<int>(ref Holder<int>.InvokeValue, SetInt); // 77
                    del(ref Holder<int>.InvokeValue); // 78

                    Holder<int>.CondValue = 5;
                    ForwardGenericConditional<int>(ref Holder<int>.CondValue, SetInt); // 77

                    return _pair.X * 100000000 + _outer.Inner.X * 10000000 + _a * 100000 + Holder<int>.Value * 1000 + Holder<int>.InvokeValue * 10 + (Holder<int>.CondValue == 77 ? 1 : 0);
                }
            }
            """, options);
        Assert.IsTrue(context.Success, $"{optimization}: {string.Join(System.Environment.NewLine, context.Diagnostics)}");
        var contract = new TestEngine(true).Deploy<GenericByRefEdgeContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(961177781), contract.Run(), $"{optimization}");
    }

    public abstract class GenericByRefEdgeContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run();
    }

    public abstract class VirtualRecursiveAndForwardTestContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("recursive")] public abstract BigInteger? Recursive();
        [DisplayName("forward")] public abstract BigInteger? Forward();
        [DisplayName("nonVirtualForward")] public abstract BigInteger? NonVirtualForward();
    }
}
