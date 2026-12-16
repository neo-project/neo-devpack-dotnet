// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StringBuilder.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_StringBuilder : DebugAndTestBase<Contract_StringBuilder>
    {
        [TestMethod]
        public void TestAppendPrimitiveValues()
        {
            Assert.AreEqual("-1|2|-3|4|-5|6|-7|8|True|False", Contract.AppendPrimitiveValues());
        }

        [TestMethod]
        public void TestAppendEmpty()
        {
            Assert.AreEqual("Neo", Contract.AppendEmpty());
        }

        [TestMethod]
        public void TestAppendConstEmpty()
        {
            Assert.AreEqual("Neo", Contract.AppendConstEmpty());
        }

        [TestMethod]
        public void TestAppendEmptyMultiple()
        {
            Assert.AreEqual("Neo", Contract.AppendEmptyMultiple());
        }

        [TestMethod]
        public void TestAppendEmptyChained()
        {
            Assert.AreEqual("Neo N3", Contract.AppendEmptyChained());
        }

        [TestMethod]
        public void TestAppendEmptyKeepsInstance()
        {
            Assert.AreEqual("Neo!", Contract.AppendEmptyKeepsInstance());
        }

        [TestMethod]
        public void TestAppendEmptyKeepsContent()
        {
            Assert.AreEqual("ab", Contract.AppendEmptyKeepsContent());
        }

        [TestMethod]
        public void TestAppendEmptyNullReceiverFaults()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.AppendEmptyNullReceiver());
        }

        [TestMethod]
        public void TestAppendEmptyEvaluatesReceiverOnce()
        {
            var context = TestHelper.CompileSingleContract("""
                using Neo.SmartContract.Framework;
                using System.Text;

                public class Contract : SmartContract
                {
                    private static int calls;

                    private static StringBuilder? GetReceiver(StringBuilder builder, bool returnNull)
                    {
                        calls++;
                        return returnNull ? null : builder;
                    }

                    public static string Run(bool returnNull)
                    {
                        calls = 0;
                        var builder = new StringBuilder("Neo");
                        var returned = GetReceiver(builder, returnNull)!.Append(value: "");
                        returned.Append("!");
                        return calls + ":" + builder.ToString();
                    }
                }
                """);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var engine = new TestEngine(true);
            var contract = engine.Deploy<ReceiverEvaluationContract>(context.CreateExecutable(), context.CreateManifest());
            Assert.AreEqual("1:Neo!", contract.Run(false));
            Assert.ThrowsExactly<TestException>(() => contract.Run(true));
        }

        public abstract class ReceiverEvaluationContract(SmartContractInitialize initialize)
            : Neo.SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("run")] public abstract string? Run(bool returnNull);
        }

        [TestMethod]
        public void TestAppendRuntimeString()
        {
            Assert.AreEqual("Neo", Contract.AppendRuntimeString(""));
            Assert.AreEqual("Neo N3", Contract.AppendRuntimeString(" N3"));
        }

        [TestMethod]
        public void TestAppendNonEmpty()
        {
            Assert.AreEqual("Neo N3", Contract.AppendNonEmpty());
        }

        private const string ConstructorSource = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;
            using System.Text;

            public class Contract : SmartContract
            {
                private static int capacityCalls;
                private static int evaluatedArguments;

                private static int NextCapacity()
                {
                    capacityCalls++;
                    return 16;
                }

                private static int NextNegativeCapacity() => -1;

                private static string? NextNullValue() => null;

                private static int MarkInt(int marker, int value)
                {
                    evaluatedArguments = evaluatedArguments * 10 + marker;
                    return value;
                }

                private static string MarkString(int marker)
                {
                    evaluatedArguments = evaluatedArguments * 10 + marker;
                    return "abcd";
                }

                public static string Literal() => new StringBuilder("neo").ToString();

                public static string ConstantCapacity() => new StringBuilder("neo", 16).ToString();

                public static string NamedConstantCapacity() => new StringBuilder(capacity: 16, value: "neo").ToString();

                public static string DynamicCapacity(string value, int capacity)
                    => new StringBuilder(value, capacity).ToString();

                public static string Range(string value, int startIndex, int length)
                    => new StringBuilder(value, startIndex, length, 16).ToString();

                [DisplayName("rangeArgumentsEvaluatedOnce")]
                public static string RangeArgumentsEvaluatedOnce()
                {
                    evaluatedArguments = 0;
                    var builder = new StringBuilder(
                        capacity: MarkInt(4, 16),
                        length: MarkInt(3, 2),
                        value: MarkString(1),
                        startIndex: MarkInt(2, 1));
                    return evaluatedArguments + ":" + builder.ToString();
                }

                [DisplayName("capacityArgumentsEvaluatedInSourceOrder")]
                public static string CapacityArgumentsEvaluatedInSourceOrder()
                {
                    evaluatedArguments = 0;
                    var builder = new StringBuilder(
                        capacity: MarkInt(2, 16),
                        value: MarkString(1));
                    return evaluatedArguments + ":" + builder.ToString();
                }

                [DisplayName("nullSingle")]
                public static string NullSingle() => new StringBuilder((string?)null).ToString();

                [DisplayName("dynamicNullValue")]
                public static string DynamicNullValue() => new StringBuilder(NextNullValue(), 16).ToString();

                [DisplayName("rangeNullValue")]
                public static string RangeNullValue() => new StringBuilder((string?)null, 0, 0, 16).ToString();

                [DisplayName("capacityEvaluated")]
                public static string CapacityEvaluated()
                {
                    capacityCalls = 0;
                    var builder = new StringBuilder("abc", NextCapacity());
                    return capacityCalls + ":" + builder.ToString();
                }

                [DisplayName("capacityOnlyEvaluated")]
                public static string CapacityOnlyEvaluated()
                {
                    capacityCalls = 0;
                    var builder = new StringBuilder(NextCapacity());
                    return capacityCalls + ":" + builder.ToString();
                }

                [DisplayName("capacityOnlyNegative")]
                public static string CapacityOnlyNegative() => new StringBuilder(NextNegativeCapacity()).ToString();

                [DisplayName("dynamicNegativeCapacity")]
                public static string DynamicNegativeCapacity() => new StringBuilder("abc", NextNegativeCapacity()).ToString();

                [DisplayName("rangeNegativeCapacity")]
                public static string RangeNegativeCapacity() => new StringBuilder("abc", 0, 1, -1).ToString();

                [DisplayName("rangeNegativeStart")]
                public static string RangeNegativeStart() => new StringBuilder("abc", -1, 0, 16).ToString();

                [DisplayName("rangeNegativeLength")]
                public static string RangeNegativeLength() => new StringBuilder("abc", 0, -1, 16).ToString();

                [DisplayName("rangeAtEnd")]
                public static string RangeAtEnd() => new StringBuilder("abc", 3, 0, 16).ToString();

                [DisplayName("rangePastEnd")]
                public static string RangePastEnd() => new StringBuilder("abc", 4, 0, 16).ToString();

                [DisplayName("rangeCaught")]
                public static string RangeCaught()
                {
                    try
                    {
                        return new StringBuilder("abc", 4, 0, 16).ToString();
                    }
                    catch
                    {
                        return "caught";
                    }
                }

                [DisplayName("mixedValueCapacity")]
                public static string MixedValueCapacity() => new StringBuilder(value: "abc", 16).ToString();

                [DisplayName("mixedRange")]
                public static string MixedRange() => new StringBuilder(value: "hello", 1, 3, 16).ToString();
            }
            """;

        [TestMethod]
        public void TestConstructorCoverageCases()
        {
            var contract = DeployConstructorContract();
            Assert.AreEqual("", contract.NullSingle());
            Assert.AreEqual("", contract.DynamicNullValue());
            Assert.AreEqual("", contract.RangeNullValue());
            Assert.AreEqual("1:abc", contract.CapacityEvaluated());
            Assert.ThrowsExactly<TestException>(() => contract.DynamicNegativeCapacity());
            Assert.ThrowsExactly<TestException>(() => contract.RangeNegativeCapacity());
            Assert.ThrowsExactly<TestException>(() => contract.RangeNegativeStart());
            Assert.ThrowsExactly<TestException>(() => contract.RangeNegativeLength());
            Assert.AreEqual("", contract.RangeAtEnd());
            Assert.ThrowsExactly<TestException>(() => contract.RangePastEnd());
            Assert.AreEqual("caught", contract.RangeCaught());
            Assert.AreEqual("4312:bc", contract.RangeArgumentsEvaluatedOnce());
            Assert.AreEqual("21:abcd", contract.CapacityArgumentsEvaluatedInSourceOrder());
            Assert.AreEqual("abc", contract.MixedValueCapacity());
            Assert.AreEqual("ell", contract.MixedRange());
            Assert.AreEqual("1:", contract.CapacityOnlyEvaluated());
            Assert.ThrowsExactly<TestException>(() => contract.CapacityOnlyNegative());
        }

        [TestMethod]
        public void TestMaxCapacityConstructorIsNotSupported()
        {
            var context = TestHelper.CompileSingleContract("""
                using Neo.SmartContract.Framework;
                using System.Text;

                public class Contract : SmartContract
                {
                    public static string Run() => new StringBuilder(5, 10).ToString();
                }
                """);

            Assert.IsFalse(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));
            Assert.IsTrue(context.Diagnostics.Any(p => p.ToString().Contains("`new StringBuilder(int, int)` is not supported.")));
        }

        private static ConstructorContract DeployConstructorContract()
        {
            var context = CompileConstructorContract();
            var engine = new TestEngine(true);
            return engine.Deploy<ConstructorContract>(context.CreateExecutable(), context.CreateManifest());
        }

        private static CompilationContext CompileConstructorContract()
        {
            var context = TestHelper.CompileSingleContract(ConstructorSource);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));
            return context;
        }

        public abstract class ConstructorContract(SmartContractInitialize initialize)
            : Neo.SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("nullSingle")]
            public abstract string? NullSingle();

            [DisplayName("dynamicNullValue")]
            public abstract string? DynamicNullValue();

            [DisplayName("rangeNullValue")]
            public abstract string? RangeNullValue();

            [DisplayName("capacityEvaluated")]
            public abstract string? CapacityEvaluated();

            [DisplayName("capacityOnlyEvaluated")]
            public abstract string? CapacityOnlyEvaluated();

            [DisplayName("capacityOnlyNegative")]
            public abstract string? CapacityOnlyNegative();

            [DisplayName("dynamicNegativeCapacity")]
            public abstract string? DynamicNegativeCapacity();

            [DisplayName("rangeNegativeCapacity")]
            public abstract string? RangeNegativeCapacity();

            [DisplayName("rangeNegativeStart")]
            public abstract string? RangeNegativeStart();

            [DisplayName("rangeNegativeLength")]
            public abstract string? RangeNegativeLength();

            [DisplayName("rangeAtEnd")]
            public abstract string? RangeAtEnd();

            [DisplayName("rangePastEnd")]
            public abstract string? RangePastEnd();

            [DisplayName("rangeCaught")]
            public abstract string? RangeCaught();

            [DisplayName("rangeArgumentsEvaluatedOnce")]
            public abstract string? RangeArgumentsEvaluatedOnce();

            [DisplayName("capacityArgumentsEvaluatedInSourceOrder")]
            public abstract string? CapacityArgumentsEvaluatedInSourceOrder();

            [DisplayName("mixedValueCapacity")]
            public abstract string? MixedValueCapacity();

            [DisplayName("mixedRange")]
            public abstract string? MixedRange();
        }
    }
}
