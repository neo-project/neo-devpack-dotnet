// Copyright (C) 2015-2026 The Neo Project.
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
        using Neo.SmartContract.Framework;

        public delegate void RefAction(ref int value);
        public delegate void OutAction(out int value);
        public delegate void TwoRefAction(ref int first, ref int second);
        public delegate void BoxRefAction(Box holder, ref int value);

        public class Box
        {
            public int Value;
        }

        public class DelegateStaticFieldContract : SmartContract
        {
            private static int FieldA;
            private static int FieldB;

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

            private static void WriteBoxAndParam(Box holder, ref int x)
            {
                x = 2;
                holder.Value = 30;
                x += 4;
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
        Assert.AreEqual(new BigInteger(12), contract.RefInstanceField());
        Assert.AreEqual(new BigInteger(42), contract.OutInstanceField());
        Assert.AreEqual(new BigInteger(34), contract.RefInstanceFieldDirectAndParamAlias());
        Assert.AreEqual(new BigInteger(80910), contract.ForwardRefParamThroughDelegate());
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
}
