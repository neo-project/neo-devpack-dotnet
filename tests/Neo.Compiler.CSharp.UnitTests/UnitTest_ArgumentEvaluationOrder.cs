using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Optimizer;
using Neo.SmartContract.Testing;
using Neo.VM;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ArgumentEvaluationOrder
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void IntegralConversionsToBigIntegerAvoidStackSwap(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class Contract : SmartContract
            {
                public static BigInteger Combine(int first, int second) => Two(first, second);
                private static BigInteger Two(BigInteger first, BigInteger second) => first * 10 + second;
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));
        Assert.IsFalse(context.CreateExecutable().Script.EnumerateInstructions()
            .Any(pair => pair.instruction.OpCode == OpCode.SWAP));
        var contract = new TestEngine(true).Deploy<BigIntegerConversionContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(12), contract.Combine(1, 2));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void InstanceReceiverEvaluatesBeforeConversionsAndOperators(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private static Box _current = new Box(1);

                public class Box
                {
                    private readonly int _id;
                    public Box(int id) { _id = id; }
                    public int Take(Amount amount) => _id * 100 + amount.Value;
                }

                public class Amount
                {
                    public int Value;

                    public static implicit operator Amount(int value)
                    {
                        _current = new Box(2);
                        return new Amount { Value = value };
                    }

                    public static Amount operator +(Amount left, Amount right)
                    {
                        _current = new Box(2);
                        return new Amount { Value = left.Value + right.Value };
                    }
                }

                public static int Conversion()
                {
                    _current = new Box(1);
                    return _current.Take(5);
                }

                public static int Operator()
                {
                    _current = new Box(1);
                    Amount amount = new Amount { Value = 3 };
                    return _current.Take(amount + amount);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));
        var contract = new TestEngine(true).Deploy<ReceiverConversionOrderContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(105), contract.Conversion());
        Assert.AreEqual(new BigInteger(106), contract.Operator());
    }

    public abstract class BigIntegerConversionContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("combine")] public abstract BigInteger? Combine(BigInteger first, BigInteger second);
    }

    public abstract class ReceiverConversionOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("conversion")] public abstract BigInteger? Conversion();
        [DisplayName("operator")] public abstract BigInteger? Operator();
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void NoOpConversionsAvoidStackSwap(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;

            public class Contract : SmartContract
            {
                public static void Put() => Storage.Put("key", "value");
                public static void PutVariable(string key, string value) => Storage.Put(key, value);
                public static ByteString? GetVariable(StorageContext context, string key) => Storage.Get(context, key);
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));
        Assert.IsFalse(context.CreateExecutable().Script.EnumerateInstructions()
            .Any(pair => pair.instruction.OpCode == OpCode.SWAP));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void LiteralConversionsWithSideEffectsEvaluateLeftToRight(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int _order;

                public struct Token
                {
                    public static implicit operator Token(int value)
                    {
                        _order = _order * 10 + value;
                        return new Token();
                    }
                }

                [DisplayName("order")]
                public static int Order()
                {
                    _order = 0;
                    Combine(1, 2);
                    return _order;
                }

                private static void Combine(Token first, Token second) { }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));
        var contract = new TestEngine(true).Deploy<LiteralConversionOrderContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(12), contract.Order());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void PropertiesConversionsAndConditionalAccessEvaluateLeftToRight(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int _trace;

                private static int First
                {
                    get { _trace = _trace * 10 + 1; return 2; }
                }

                private static int Second
                {
                    get { _trace = _trace * 10 + 2; return 3; }
                }

                private static string FirstText
                {
                    get { _trace = _trace * 10 + 1; return "first"; }
                }

                private static string SecondText
                {
                    get { _trace = _trace * 10 + 2; return "second"; }
                }

                public struct Token
                {
                    public int Marker;

                    public static implicit operator int(Token token)
                    {
                        _trace = _trace * 10 + token.Marker;
                        return token.Marker;
                    }
                }

                public class Holder
                {
                    private readonly int _marker;

                    public Holder(int marker) { _marker = marker; }

                    public int Value
                    {
                        get { _trace = _trace * 10 + _marker; return _marker; }
                    }
                }

                [DisplayName("bareProperties")]
                public static int BareProperties()
                {
                    _trace = 0;
                    int result = Combine(First, Second);
                    return _trace * 100 + result;
                }

                [DisplayName("qualifiedProperties")]
                public static int QualifiedProperties()
                {
                    _trace = 0;
                    int result = Combine(Contract.First, Contract.Second);
                    return _trace * 100 + result;
                }

                [DisplayName("conversions")]
                public static int Conversions()
                {
                    _trace = 0;
                    Token first = new() { Marker = 1 };
                    Token second = new() { Marker = 2 };
                    int result = Combine(first, second);
                    return _trace * 100 + result;
                }

                [DisplayName("noOpConversionProperties")]
                public static int NoOpConversionProperties()
                {
                    _trace = 0;
                    Consume(FirstText, SecondText);
                    return _trace;
                }

                [DisplayName("conditionalAccess")]
                public static int ConditionalAccess()
                {
                    _trace = 0;
                    Holder first = new(1);
                    Holder second = new(2);
                    int result = CombineNullable(first?.Value, second?.Value);
                    return _trace * 100 + result;
                }

                private static int Combine(int first, int second) => first * 10 + second;
                private static int CombineNullable(int? first, int? second) => first.Value * 10 + second.Value;
                private static void Consume(ByteString first, ByteString second) { }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));
        var contract = new TestEngine(true).Deploy<SideEffectOrderContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(1223), contract.BareProperties());
        Assert.AreEqual(new BigInteger(1223), contract.QualifiedProperties());
        Assert.AreEqual(new BigInteger(1212), contract.Conversions());
        Assert.AreEqual(new BigInteger(12), contract.NoOpConversionProperties());
        Assert.AreEqual(new BigInteger(1212), contract.ConditionalAccess());
    }

    [TestMethod]
    public void UserDefinedOperatorArgumentsEvaluateLeftToRight()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int _order;

                public struct Tag
                {
                    public int Marker;

                    public static Tag operator +(Tag tag, int value)
                    {
                        _order = _order * 10 + value;
                        return tag;
                    }

                    public static Tag operator +(Tag tag)
                    {
                        _order = _order * 10 + tag.Marker;
                        return tag;
                    }

                    public static Tag operator -(Tag tag)
                    {
                        _order = _order * 10 + tag.Marker;
                        return tag;
                    }
                }

                [DisplayName("binaryOperators")]
                public static int BinaryOperators()
                {
                    _order = 0;
                    Tag first = new() { Marker = 1 };
                    Tag second = new() { Marker = 2 };
                    Combine(first + 1, second + 2);
                    return _order;
                }

                [DisplayName("unaryOperators")]
                public static int UnaryOperators()
                {
                    _order = 0;
                    Tag first = new() { Marker = 1 };
                    Tag second = new() { Marker = 2 };
                    Combine(+first, -second);
                    return _order;
                }

                private static void Combine(Tag first, Tag second) { }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));
        var contract = new TestEngine(true).Deploy<OperatorOrderContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(12), contract.BinaryOperators());
        Assert.AreEqual(new BigInteger(12), contract.UnaryOperators());
    }

    [TestMethod]
    public void MethodCallArgumentsEvaluateLeftToRight()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int _counter;

                [DisplayName("positional")]
                public static int Positional()
                {
                    _counter = 0;
                    return Combine(Next(), Next());
                }

                [DisplayName("named")]
                public static int Named()
                {
                    _counter = 0;
                    return Combine(first: Next(), second: Next());
                }

                [DisplayName("namedOutOfOrder")]
                public static int NamedOutOfOrder()
                {
                    _counter = 0;
                    return Combine(second: Next(), first: Next());
                }

                public static int Main()
                {
                    _counter = 0;
                    return Combine(Next(), Next());
                }

                private static int Next()
                {
                    _counter++;
                    return _counter;
                }

                private static int Combine(int first, int second)
                {
                    return first * 10 + second;
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var engine = new TestEngine(true);
        var contract = engine.Deploy<ArgumentOrderContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(12), contract.Positional());
        Assert.AreEqual(new BigInteger(12), contract.Named());
        Assert.AreEqual(new BigInteger(21), contract.NamedOutOfOrder());
    }

    [TestMethod]
    public void ArgumentsAlreadyInEmissionOrderEmitDirectly()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;
            using System.Numerics;

            public class Contract : SmartContract
            {
                private static int _order;
                private static BigInteger _credit;

                public struct Sample
                {
                    public int Value;
                }

                private static int Mark(int marker, int value)
                {
                    _order = _order * 10 + marker;
                    return value;
                }

                private static Sample MarkSample(int marker, int value)
                {
                    _order = _order * 10 + marker;
                    return new Sample { Value = value };
                }

                private static int Combine(int first, int second)
                {
                    return first * 10 + second;
                }

                private static int CombineDefault(int first, int middle = 5, int third = 7)
                {
                    return first * 100 + middle * 10 + third;
                }

                private static int MutateFirst(Sample first, Sample second)
                {
                    first.Value = 99;
                    return first.Value * 100 + second.Value;
                }

                private static BigInteger ReadCredit() => _credit;

                private static BigInteger ClearCredit()
                {
                    _credit = 0;
                    return 0;
                }

                [DisplayName("cdeclReverseNamed")]
                public static int CdeclReverseNamed()
                {
                    _order = 0;
                    return Combine(second: Mark(2, 20), first: Mark(1, 10)) * 100 + _order;
                }

                [DisplayName("cdeclReverseNamedWithDefaults")]
                public static int CdeclReverseNamedWithDefaults()
                {
                    _order = 0;
                    return CombineDefault(third: Mark(3, 30), first: Mark(1, 10)) * 1000 + _order;
                }

                [DisplayName("stdCallSameOrder")]
                public static BigInteger StdCallSameOrder()
                {
                    _credit = 7;
                    return BigInteger.Add(left: ReadCredit(), right: ClearCredit());
                }

                [DisplayName("cdeclReverseNamedStruct")]
                public static int CdeclReverseNamedStruct()
                {
                    _order = 0;
                    var first = new Sample { Value = 10 };
                    var result = MutateFirst(second: MarkSample(2, 20), first: first);
                    return result * 10000 + first.Value * 100 + _order;
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<DirectArgumentOrderContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(12021), contract.CdeclReverseNamed());
        Assert.AreEqual(new BigInteger(1080031), contract.CdeclReverseNamedWithDefaults());
        Assert.AreEqual(new BigInteger(7), contract.StdCallSameOrder());
        Assert.AreEqual(new BigInteger(99201002), contract.CdeclReverseNamedStruct());
    }

    [TestMethod]
    public void MappedStdCallNamedArgumentsEvaluateInSourceOrder()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;
            using System.Numerics;

            public class Contract : SmartContract
            {
                private static BigInteger _credit;
                private static BigInteger _counter;

                [DisplayName("addAfterClear")]
                public static BigInteger AddAfterClear()
                {
                    _credit = 7;
                    return BigInteger.Add(right: ClearCredit(), left: ReadCredit());
                }

                [DisplayName("subtractInSourceOrder")]
                public static BigInteger SubtractInSourceOrder()
                {
                    _counter = 0;
                    return BigInteger.Subtract(right: Next(), left: Next());
                }

                private static BigInteger ClearCredit()
                {
                    _credit = 0;
                    return 0;
                }

                private static BigInteger ReadCredit() => _credit;

                private static BigInteger Next() => ++_counter;
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join("\n", context.Diagnostics));
        var contract = new TestEngine(true).Deploy<MappedStdCallOrderContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(BigInteger.Zero, contract.AddAfterClear());
        Assert.AreEqual(BigInteger.One, contract.SubtractInSourceOrder());
    }

    [TestMethod]
    public void ExpandedParamsArgumentsEvaluateLeftToRight()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int _counter;

                [DisplayName("expandedParams")]
                public static int ExpandedParams()
                {
                    _counter = 0;
                    return Combine(Next(), Next(), Next());
                }

                [DisplayName("namedExpandedParams")]
                public static int NamedExpandedParams()
                {
                    _counter = 0;
                    return Combine(first: Next(), Next(), Next());
                }

                [DisplayName("emptyExpandedParams")]
                public static int EmptyExpandedParams()
                {
                    _counter = 0;
                    return Combine(Next());
                }

                [DisplayName("explicitParamsArray")]
                public static int ExplicitParamsArray()
                {
                    _counter = 0;
                    return CombineOptional(remaining: new[] { Next(), Next() });
                }

                [DisplayName("paramsOnly")]
                public static int ParamsOnly()
                {
                    _counter = 0;
                    return CombineParamsOnly(Next(), Next(), Next());
                }

                private static int Next()
                {
                    _counter++;
                    return _counter;
                }

                private static int Combine(int first, params int[] remaining)
                {
                    return first * 100 +
                        (remaining.Length > 0 ? remaining[0] * 10 : 0) +
                        (remaining.Length > 1 ? remaining[1] : 0);
                }

                private static int CombineOptional(int first = 9, params int[] remaining)
                {
                    return first * 100 + remaining[0] * 10 + remaining[1];
                }

                private static int CombineParamsOnly(params int[] values)
                {
                    return values[0] * 100 + values[1] * 10 + values[2];
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var engine = new TestEngine(true);
        var contract = engine.Deploy<ParamsOrderContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(123), contract.ExpandedParams());
        Assert.AreEqual(new BigInteger(123), contract.NamedExpandedParams());
        Assert.AreEqual(new BigInteger(100), contract.EmptyExpandedParams());
        Assert.AreEqual(new BigInteger(912), contract.ExplicitParamsArray());
        Assert.AreEqual(new BigInteger(123), contract.ParamsOnly());
    }

    [TestMethod]
    public void AssertArgumentsEvaluateLeftToRightWhenConditionIsTrue()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int _counter;

                [DisplayName("assertMessage")]
                public static int AssertMessage()
                {
                    _counter = 0;
                    ExecutionEngine.Assert(Condition(), Message());
                    return _counter;
                }

                private static bool Condition()
                {
                    _counter = _counter * 10 + 1;
                    return true;
                }

                private static string Message()
                {
                    _counter = _counter * 10 + 2;
                    return "message";
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var engine = new TestEngine(true);
        var contract = engine.Deploy<AssertOrderContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(12), contract.AssertMessage());
    }

    [TestMethod]
    public void InstanceReceiverEvaluatesBeforeArguments()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int _counter;

                [DisplayName("receiverBeforeArgument")]
                public static int ReceiverBeforeArgument()
                {
                    _counter = 0;
                    return NextReceiver().Combine(NextArgument());
                }

                private static Recorder NextReceiver()
                {
                    _counter++;
                    return new Recorder(_counter);
                }

                private static int NextArgument()
                {
                    _counter++;
                    return _counter;
                }

                private class Recorder
                {
                    private readonly int _order;

                    public Recorder(int order)
                    {
                        _order = order;
                    }

                    public int Combine(int argument)
                    {
                        return _order * 10 + argument;
                    }
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var engine = new TestEngine(true);
        var contract = engine.Deploy<ReceiverOrderContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(12), contract.ReceiverBeforeArgument());
    }

    [TestMethod]
    public void NamedArgumentBeforeExpandedParamsBindsToCorrectParameter()
    {
        const string source = """
        using Neo.SmartContract.Framework;
        using System.ComponentModel;

        public class Contract : SmartContract
        {
            private static int _counter;

            [DisplayName("namedThenPositional")]
            public static int NamedThenPositional()
            {
                // "a" is named but occupies its correct positional slot (ordinal 0),
                // followed by plain positional arguments for "b" and the params array.
                // Equivalent to calling Combine(1, 2, 3).
                return Combine(a: 1, 2, 3);
            }

            [DisplayName("namedThenPositionalWithSideEffects")]
            public static int NamedThenPositionalWithSideEffects()
            {
                _counter = 0;
                return Combine(a: Next(), Next(), Next());
            }

            [DisplayName("namedThenPositionalFixed")]
            public static int NamedThenPositionalFixed()
            {
                _counter = 0;
                return CombineFixed(a: Next(), Next());
            }

            private static int Next()
            {
                _counter++;
                return _counter;
            }

            private static int Combine(int a, int b, params int[] c)
            {
                // Expected: a=1, b=2, c=[3] => 1*1000 + 2*100 + (c.Length > 0 ? c[0] : 0) = 1203
                return a * 1000 + b * 100 + (c.Length > 0 ? c[0] : 0);
            }

            private static int CombineFixed(int a, int b) => a * 10 + b;
        }
        """;

        var context = TestHelper.CompileSingleContract(source);
        var engine = new TestEngine(true);
        var contract = engine.Deploy<NamedThenPositionalContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(1203), contract.NamedThenPositional());
        Assert.AreEqual(new BigInteger(1203), contract.NamedThenPositionalWithSideEffects());
        Assert.AreEqual(new BigInteger(12), contract.NamedThenPositionalFixed());
    }

    public abstract class NamedThenPositionalContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("namedThenPositional")]
        public abstract BigInteger? NamedThenPositional();

        [DisplayName("namedThenPositionalWithSideEffects")]
        public abstract BigInteger? NamedThenPositionalWithSideEffects();

        [DisplayName("namedThenPositionalFixed")]
        public abstract BigInteger? NamedThenPositionalFixed();
    }

    public abstract class LiteralConversionOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("order")]
        public abstract BigInteger? Order();
    }
    public abstract class SideEffectOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("bareProperties")] public abstract BigInteger? BareProperties();
        [DisplayName("qualifiedProperties")] public abstract BigInteger? QualifiedProperties();
        [DisplayName("conversions")] public abstract BigInteger? Conversions();
        [DisplayName("noOpConversionProperties")] public abstract BigInteger? NoOpConversionProperties();
        [DisplayName("conditionalAccess")] public abstract BigInteger? ConditionalAccess();
    }

    public abstract class OperatorOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("binaryOperators")]
        public abstract BigInteger? BinaryOperators();

        [DisplayName("unaryOperators")]
        public abstract BigInteger? UnaryOperators();
    }

    public abstract class ArgumentOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("positional")]
        public abstract BigInteger? Positional();

        [DisplayName("named")]
        public abstract BigInteger? Named();

        [DisplayName("namedOutOfOrder")]
        public abstract BigInteger? NamedOutOfOrder();
    }

    public abstract class MappedStdCallOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("addAfterClear")]
        public abstract BigInteger? AddAfterClear();

        [DisplayName("subtractInSourceOrder")]
        public abstract BigInteger? SubtractInSourceOrder();
    }

    public abstract class DirectArgumentOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("cdeclReverseNamed")]
        public abstract BigInteger? CdeclReverseNamed();

        [DisplayName("cdeclReverseNamedWithDefaults")]
        public abstract BigInteger? CdeclReverseNamedWithDefaults();

        [DisplayName("stdCallSameOrder")]
        public abstract BigInteger? StdCallSameOrder();

        [DisplayName("cdeclReverseNamedStruct")]
        public abstract BigInteger? CdeclReverseNamedStruct();
    }

    public abstract class ParamsOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("expandedParams")]
        public abstract BigInteger? ExpandedParams();

        [DisplayName("namedExpandedParams")]
        public abstract BigInteger? NamedExpandedParams();

        [DisplayName("emptyExpandedParams")]
        public abstract BigInteger? EmptyExpandedParams();

        [DisplayName("explicitParamsArray")]
        public abstract BigInteger? ExplicitParamsArray();

        [DisplayName("paramsOnly")]
        public abstract BigInteger? ParamsOnly();
    }

    public abstract class AssertOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("assertMessage")]
        public abstract BigInteger? AssertMessage();
    }

    public abstract class ReceiverOrderContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("receiverBeforeArgument")]
        public abstract BigInteger? ReceiverBeforeArgument();
    }
}
