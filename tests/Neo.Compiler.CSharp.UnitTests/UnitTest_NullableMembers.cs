// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NullableMembers.cs file belongs to the neo project and is free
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
public class UnitTest_NullableMembers
{
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void NullableMembersMatchDotNet(CompilationOptions.OptimizationType optimization)
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;
            using System.Numerics;

            public enum Color { Red, Green = 5, Blue }

            public struct Point { public int X; public int Y; }

            public class Contract : SmartContract
            {
                private static Color? MakeColor(bool has) => has ? Color.Blue : null;

                private static Point? MakePoint(bool has) => has ? new Point { X = 3, Y = 4 } : null;

                private static T OrDefault<T>(T? value) where T : struct => value.GetValueOrDefault();

                [DisplayName("enumHasValue")]
                public static bool EnumHasValue(bool has) => MakeColor(has).HasValue;

                [DisplayName("enumValue")]
                public static int EnumValue(bool has) => (int)MakeColor(has).Value;

                [DisplayName("enumOrDefault")]
                public static int EnumOrDefault(bool has) => (int)MakeColor(has).GetValueOrDefault();

                [DisplayName("enumOrGreen")]
                public static int EnumOrGreen(bool has) => (int)MakeColor(has).GetValueOrDefault(Color.Green);

                [DisplayName("pointHasValue")]
                public static bool PointHasValue(bool has) => MakePoint(has).HasValue;

                [DisplayName("pointValue")]
                public static int PointValue(bool has)
                {
                    Point? point = MakePoint(has);
                    return point.Value.X * 10 + point.Value.Y;
                }

                [DisplayName("pointOrDefault")]
                public static int PointOrDefault(bool has)
                {
                    Point point = MakePoint(has).GetValueOrDefault();
                    return point.X * 10 + point.Y;
                }

                [DisplayName("pointOrSeven")]
                public static int PointOrSeven(bool has) => MakePoint(has).GetValueOrDefault(new Point { X = 7, Y = 8 }).X;

                [DisplayName("pointValueIsCopy")]
                public static int PointValueIsCopy()
                {
                    Point? point = new Point { X = 1 };
                    Point copy = point.Value;
                    copy.X = 9;
                    return point.Value.X * 10 + copy.X;
                }

                [DisplayName("tupleValue")]
                public static int TupleValue(bool has)
                {
                    (int A, int B)? tuple = has ? (1, 2) : null;
                    return tuple.HasValue ? tuple.Value.B : -1;
                }

                [DisplayName("intOrSeven")]
                public static int IntOrSeven(bool has)
                {
                    int? value = has ? 4 : null;
                    return value.GetValueOrDefault(-7);
                }

                [DisplayName("bigIntegerOrSeven")]
                public static BigInteger BigIntegerOrSeven(bool has)
                {
                    BigInteger? value = has ? 4 : null;
                    return value.GetValueOrDefault(-7);
                }

                [DisplayName("boolOrTrue")]
                public static bool BoolOrTrue(bool has)
                {
                    bool? value = has ? false : null;
                    return value.GetValueOrDefault(true);
                }

                [DisplayName("defaultArgumentIsEvaluated")]
                public static int DefaultArgumentIsEvaluated()
                {
                    int calls = 0;
                    int? value = 1;
                    int result = value.GetValueOrDefault(++calls);
                    return result * 10 + calls;
                }

                [DisplayName("genericIntOrDefault")]
                public static int GenericIntOrDefault(bool has) => OrDefault(has ? 4 : (int?)null);

                [DisplayName("genericBoolOrDefault")]
                public static bool GenericBoolOrDefault(bool has) => OrDefault(has ? true : (bool?)null);

                [DisplayName("genericEnumOrDefault")]
                public static int GenericEnumOrDefault(bool has) => (int)OrDefault(MakeColor(has));

                [DisplayName("genericPointOrDefault")]
                public static int GenericPointOrDefault(bool has) => OrDefault(MakePoint(has)).Y;
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<NullableMembersContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.IsTrue(contract.EnumHasValue(true));
        Assert.IsFalse(contract.EnumHasValue(false));
        Assert.AreEqual(6, (int)contract.EnumValue(true)!);
        Assert.ThrowsExactly<TestException>(() => contract.EnumValue(false));
        Assert.AreEqual(6, (int)contract.EnumOrDefault(true)!);
        Assert.AreEqual(0, (int)contract.EnumOrDefault(false)!);
        Assert.AreEqual(6, (int)contract.EnumOrGreen(true)!);
        Assert.AreEqual(5, (int)contract.EnumOrGreen(false)!);

        Assert.IsTrue(contract.PointHasValue(true));
        Assert.IsFalse(contract.PointHasValue(false));
        Assert.AreEqual(34, (int)contract.PointValue(true)!);
        Assert.ThrowsExactly<TestException>(() => contract.PointValue(false));
        Assert.AreEqual(34, (int)contract.PointOrDefault(true)!);
        Assert.AreEqual(0, (int)contract.PointOrDefault(false)!);
        Assert.AreEqual(3, (int)contract.PointOrSeven(true)!);
        Assert.AreEqual(7, (int)contract.PointOrSeven(false)!);
        Assert.AreEqual(19, (int)contract.PointValueIsCopy()!);

        Assert.AreEqual(2, (int)contract.TupleValue(true)!);
        Assert.AreEqual(-1, (int)contract.TupleValue(false)!);

        Assert.AreEqual(4, (int)contract.IntOrSeven(true)!);
        Assert.AreEqual(-7, (int)contract.IntOrSeven(false)!);
        Assert.AreEqual(4, (int)contract.BigIntegerOrSeven(true)!);
        Assert.AreEqual(-7, (int)contract.BigIntegerOrSeven(false)!);
        Assert.IsFalse(contract.BoolOrTrue(true));
        Assert.IsTrue(contract.BoolOrTrue(false));
        Assert.AreEqual(11, (int)contract.DefaultArgumentIsEvaluated()!);

        Assert.AreEqual(4, (int)contract.GenericIntOrDefault(true)!);
        Assert.AreEqual(0, (int?)contract.GenericIntOrDefault(false));
        Assert.IsTrue(contract.GenericBoolOrDefault(true));
        Assert.AreEqual(false, contract.GenericBoolOrDefault(false));
        Assert.AreEqual(6, (int)contract.GenericEnumOrDefault(true)!);
        Assert.AreEqual(0, (int?)contract.GenericEnumOrDefault(false));
        Assert.AreEqual(4, (int)contract.GenericPointOrDefault(true)!);
        Assert.AreEqual(0, (int?)contract.GenericPointOrDefault(false));
    }

    public abstract class NullableMembersContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("enumHasValue")]
        public abstract bool? EnumHasValue(bool? has);

        [DisplayName("enumValue")]
        public abstract BigInteger? EnumValue(bool? has);

        [DisplayName("enumOrDefault")]
        public abstract BigInteger? EnumOrDefault(bool? has);

        [DisplayName("enumOrGreen")]
        public abstract BigInteger? EnumOrGreen(bool? has);

        [DisplayName("pointHasValue")]
        public abstract bool? PointHasValue(bool? has);

        [DisplayName("pointValue")]
        public abstract BigInteger? PointValue(bool? has);

        [DisplayName("pointOrDefault")]
        public abstract BigInteger? PointOrDefault(bool? has);

        [DisplayName("pointOrSeven")]
        public abstract BigInteger? PointOrSeven(bool? has);

        [DisplayName("pointValueIsCopy")]
        public abstract BigInteger? PointValueIsCopy();

        [DisplayName("tupleValue")]
        public abstract BigInteger? TupleValue(bool? has);

        [DisplayName("intOrSeven")]
        public abstract BigInteger? IntOrSeven(bool? has);

        [DisplayName("bigIntegerOrSeven")]
        public abstract BigInteger? BigIntegerOrSeven(bool? has);

        [DisplayName("boolOrTrue")]
        public abstract bool? BoolOrTrue(bool? has);

        [DisplayName("defaultArgumentIsEvaluated")]
        public abstract BigInteger? DefaultArgumentIsEvaluated();

        [DisplayName("genericIntOrDefault")]
        public abstract BigInteger? GenericIntOrDefault(bool? has);

        [DisplayName("genericBoolOrDefault")]
        public abstract bool? GenericBoolOrDefault(bool? has);

        [DisplayName("genericEnumOrDefault")]
        public abstract BigInteger? GenericEnumOrDefault(bool? has);

        [DisplayName("genericPointOrDefault")]
        public abstract BigInteger? GenericPointOrDefault(bool? has);
    }
}
