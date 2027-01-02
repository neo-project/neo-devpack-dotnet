using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests.MIR;

[TestClass]
public class EvaluationChecks
{
    public abstract class BoolPair : SmartContract.Testing.SmartContract
    {
        protected BoolPair(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("calc")]
        public abstract BigInteger Calc(bool a, bool b);
    }

    [TestMethod]
    public void BooleanXor()
    {
        const string source = "public static int Calc(bool a, bool b) => (a ^ b) ? 1 : 0;";
        var contract = Load<BoolPair>(source, true);
        Assert.AreEqual(BigInteger.Zero, contract.Calc(false, false));
        Assert.AreEqual(BigInteger.One, contract.Calc(false, true));
        Assert.AreEqual(BigInteger.One, contract.Calc(true, false));
        Assert.AreEqual(BigInteger.Zero, contract.Calc(true, true));
    }

    public abstract class ArrayLength : SmartContract.Testing.SmartContract
    {
        protected ArrayLength(SmartContractInitialize initialize) : base(initialize) { }

        [DisplayName("calc")]
        public abstract BigInteger Calc(object[] a);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public void LoopReadsCurrentLength(bool clear, bool readBeforeLoop)
    {
        string code = $$"""
            [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.CLEARITEMS)]
            public static extern void Clear(byte[] a);

            public static int Calc(byte[] a)
            {
                int i = {{(readBeforeLoop ? "a.Length" : "1")}};
                while (0 < a.Length)
                {
                    {{(clear ? "Clear(a);" : "")}}
                    if (++i == 3) break;
                }
                return i;
            }
            """;
        foreach (bool enabled in new[] { false, true })
        {
            var contract = Load<ArrayLength>(code, enabled);
            Assert.AreEqual(new BigInteger(readBeforeLoop ? 0 : 1), contract.Calc([]));
            Assert.AreEqual(new BigInteger(clear ? 2 : 3), contract.Calc([1]));
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PreserveElementNarrowing(bool check)
    {
        string code = check
            ? "public static int Calc(byte[] a) => checked((short)~a[0]);"
            : "public static int Calc(byte[] a) => unchecked((short)~a[0]);";
        foreach (bool enabled in new[] { false, true })
        {
            var c = Load<ArrayLength>(code, enabled);
            Assert.AreEqual(new BigInteger(-256), c.Calc([255]));
            Assert.AreEqual(new BigInteger(-32768), c.Calc([32767]));
            if (check)
            {
                var ex = Assert.ThrowsExactly<TestException>(() => c.Calc([32768]));
                Assert.AreEqual(new BigInteger(-32769), ((VMUnhandledException)ex.InnerException!).ExceptionObject.GetInteger());
            }
            else
                Assert.AreEqual(new BigInteger(32767), c.Calc([32768]));
        }
    }

    [TestMethod]
    [DataRow("checked")]
    [DataRow("unchecked")]
    [DataRow("loop")]
    public void PreserveMutableNarrowing(string scenario)
    {
        string body = scenario == "loop" ? """
            int i = 0;
            while (Size(unchecked((sbyte)x)) <= 1)
            {
                Append(alias, 7);
                if (++i == 2) break;
            }
            return i;
            """ : $$"""
            int first = Size({{scenario}}((sbyte)x));
            Append(alias, 7);
            return first + Size({{scenario}}((sbyte)x));
            """;
        string code = $$"""
            [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.SIZE)]
            public static extern int Size(int x);
            [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.APPEND)]
            public static extern void Append(int target, int item);
            public static int Calc(int x)
            {
                int alias = x;
                {{body}}
            }
            """;
        foreach (bool enabled in new[] { false, true })
        {
            var c = Load<ArrayLength>(code, enabled);
            Assert.AreEqual(new BigInteger(scenario == "loop" ? 2 : 1), c.Calc([]));
            var ex = Assert.ThrowsExactly<TestException>(() => c.Calc([1]));
            if (scenario == "checked")
            {
                var payload = ((VMUnhandledException)ex.InnerException!).ExceptionObject;
                var items = (Neo.VM.Types.Array)payload;
                Assert.AreEqual(2, items.Count);
                Assert.AreEqual(new BigInteger(7), items[1].GetInteger());
            }
            else
                Assert.IsInstanceOfType<InvalidCastException>(ex.InnerException);
        }
    }

    public abstract class Three : SmartContract.Testing.SmartContract
    {
        protected Three(SmartContractInitialize x) : base(x) { }
        [DisplayName("calc")]
        public abstract BigInteger Calc(byte[] a, byte[] b, BigInteger n);
    }
    public abstract class Two : SmartContract.Testing.SmartContract
    {
        protected Two(SmartContractInitialize x) : base(x) { }
        [DisplayName("calc")]
        public abstract BigInteger Calc(BigInteger n, BigInteger? a);
    }
    private static T Load<T>(string code, bool enabled) where T : SmartContract.Testing.SmartContract
    {
        var o = TestHelper.CreateDefaultOptions();
        o.UseMir = enabled; o.NoInline = true; o.UseNeoIr = false; o.Checked = false;
        o.EmitMirDump = enabled; o.Optimize = CompilationOptions.OptimizationType.Basic;
        var ctx = TestHelper.CompileSingleContract("using Neo.SmartContract.Framework; public class Sample : SmartContract { " + code + " }", o);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        var (nef, manifest, _) = ctx.CreateResults();
        if (enabled) { Console.WriteLine(ctx.DumpMir()); StringAssert.Contains(ctx.DumpMir(), "fn Calc("); }
        return new TestEngine(true).Deploy<T>(nef, manifest);
    }
    private static string Result(Func<BigInteger> call)
    {
        try { return "value=" + call(); }
        catch (TestException x) { return x.InnerException is VMUnhandledException u ? $"THROW={u.ExceptionObject.Type}:{Convert.ToHexString(u.ExceptionObject.GetSpan())}" : x.InnerException?.GetType().Name + " " + x.Message; }
    }
    private static readonly byte[] Big = new byte[(int)ExecutionEngineLimits.Default.MaxComparableSize + 1];
    [TestMethod]
    [DataRow("xor")]
    [DataRow("mulzero")]
    [DataRow("subself")]
    [DataRow("eqself")]
    [DataRow("neself")]
    [DataRow("unuseddiv")]
    [DataRow("unusedmod")]
    [DataRow("direct")]
    [DataRow("directbool")]
    [DataRow("large")]
    [DataRow("call")]
    [DataRow("bool")]
    [DataRow("+")]
    [DataRow("-")]
    [DataRow("*")]
    [DataRow("<<")]
    [DataRow(">>")]
    [DataRow("shiftcount")]
    [DataRow("&")]
    [DataRow("^")]
    [DataRow("|")]
    [DataRow("nested")]
    [DataRow("negative")]
    [DataRow("cast")]
    [DataRow("/")]
    [DataRow("%")]
    public void Order(string scenario)
    {
        string[] Measure(bool enabled)
        {
            if (scenario == "xor")
            {
                var c = Load<UnitTest_Mir.BsCmpContract>("public static int Calc(bool a,bool b){bool first=a^b;bool second=b^a;return first==second?1:0;}", enabled);
                return [Result(() => c.Calc(null!, Big)), Result(() => c.Calc(Big, null!)), Result(() => c.Calc(null!, new byte[1]))];
            }
            if (scenario == "call")
            {
                var c = Load<Three>("public static int Calc(ByteString a,ByteString b,int n){bool first=a==b; bool middle=1/n>0; bool last=!(b==a); return Combine(first,middle,last);} private static int Combine(bool a,bool b,bool c){return (a?1:0)+(b?2:0)+(c?4:0);}", enabled);
                return [Result(() => c.Calc(null!, Big, 0)), Result(() => c.Calc(null!, Big, 1)), Result(() => c.Calc(null!, new byte[1], 0)), Result(() => c.Calc(null!, new byte[1], 1))];
            }
            if (scenario == "bool")
            {
                var c = Load<UnitTest_Mir.BsCmpContract>("public static int Calc(bool a,bool b){bool first=a==b;bool second=b==a;return first==second?1:0;}", enabled);
                return [Result(() => c.Calc(null!, Big)), Result(() => c.Calc(Big, null!)), Result(() => c.Calc(null!, new byte[1]))];
            }
            var expr = scenario switch
            {
                "mulzero" => "a*0",
                "subself" => "a-a",
                "eqself" => "(a==a?1:0)",
                "neself" => "(a!=a?1:0)",
                "nested" => "(a+1)/3",
                "negative" => "-a",
                "cast" => "(short)a",
                _ => "a " + scenario + " 3"
            };
            string code = scenario switch
            {
                "shiftcount" => "public static int Calc(int n,int a){int count=10/n; return a >>> count;}",
                "unuseddiv" => "public static int Calc(int n,int a){for(int i=0;i<n;i++) { int v=a/3; }return 0;}",
                "unusedmod" => "public static int Calc(int n,int a){for(int i=0;i<n;i++) { int v=a%3; }return 0;}",
                "direct" => "public static int Calc(int n,int a){int x=unchecked(a+3); int y=unchecked((short)a); return Combine(x,y);} private static int Combine(int x,int y){return x+y;}",
                "directbool" => "public static int Calc(int n,int a){bool x=unchecked(a+3)>0; bool y=unchecked((short)a)>0; return Combine(x,y);} private static int Combine(bool x,bool y){return (x?1:0)+(y?2:0);}",
                "large" => "public static int Calc(int n,int a){int x=unchecked(a/2);int sum=0;for(int i=0;i<n;i++) sum+=unchecked(x*8);return sum;}",
                _ => "public static int Calc(int n,int a){int sum=0;for(int i=0;i<n;i++) sum+=unchecked(" + expr + ");return sum;}"
            };
            var d = Load<Two>(code, enabled);
            if (scenario == "large") return [Result(() => d.Calc(0, BigInteger.One << 254)), Result(() => d.Calc(1, BigInteger.One << 254)), Result(() => d.Calc(0, 10)), Result(() => d.Calc(1, 10))];
            return [Result(() => d.Calc(0, null)), Result(() => d.Calc(1, null)), Result(() => d.Calc(0, 10)), Result(() => d.Calc(1, 10))];
        }
        var legacy = Measure(false); Console.WriteLine("DEFAULT " + string.Join(" | ", legacy));
        var mir = Measure(true); Console.WriteLine("MIR " + string.Join(" | ", mir));
        CollectionAssert.AreEqual(legacy, mir);
    }

    [TestMethod]
    [DataRow("/", 65536)]
    [DataRow("%", 0)]
    public void PreserveDivisionOverflowGuard(string op, int expected)
    {
        // The two expressions share SSA inputs, but only the int local needs the overflow guard.
        string code = $$"""
            public static int Calc(short x, int y)
            {
                int wide = x;
                return (x {{op}} y) + (wide {{op}} y);
            }
            """;
        foreach (bool enabled in new[] { false, true })
        {
            var c = Load<Two>(code, enabled);
            Assert.AreEqual(new BigInteger(expected), c.Calc(short.MinValue, -1));
            var zero = Assert.ThrowsExactly<TestException>(() => c.Calc(int.MinValue, 0));
            Assert.AreEqual("Divide by zero", ((VMUnhandledException)zero.InnerException!).ExceptionObject.GetString());
            var overflow = Assert.ThrowsExactly<TestException>(() => c.Calc(int.MinValue, -1));
            Assert.AreEqual("Overflow", ((VMUnhandledException)overflow.InnerException!).ExceptionObject.GetString());
        }
    }

    [TestMethod]
    [DataRow("signed")]
    [DataRow("unsigned")]
    [DataRow("inversions")]
    [DataRow("negations")]
    [DataRow("externs")]
    public void PreserveOperandSemantics(string scenario)
    {
        string[] Measure(bool enabled)
        {
            if (scenario == "externs")
            {
                var c = Load<UnitTest_Mir.BsCmpContract>("""
                    [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.SIZE)]
                    public static extern int Size(ByteString value);
                    [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.CONVERT, "21")]
                    public static extern int Number(ByteString value);
                    private static int Combine(int a, int b) => a + b;
                    public static int Calc(ByteString a, ByteString b) => Combine(Size(a), Number(b));
                    """, enabled);
                return [Result(() => c.Calc(null!, new byte[33])), Result(() => c.Calc(null!, new byte[1])),
                    Result(() => c.Calc(new byte[1], new byte[33])), Result(() => c.Calc(new byte[1], new byte[1]))];
            }
            if (scenario == "negations")
            {
                var c = Load<Two>("public static int Calc(bool a, bool b) => (!!a ^ b) ? 1 : 0;", enabled);
                return [Result(() => c.Calc(2, 1)), Result(() => c.Calc(1, 1)), Result(() => c.Calc(0, 1))];
            }
            if (scenario is "signed" or "unsigned")
            {
                var c = Load<Two>(scenario == "signed"
                    ? "public static int Calc(int n, int x) => n / ~x;"
                    : "public static uint Calc(uint n, uint x) => n / ~x;", enabled);
                return [Result(() => c.Calc(1, uint.MaxValue)), Result(() => c.Calc(1, 0)), Result(() => c.Calc(1, -1))];
            }
            var d = Load<Two>("public static int Calc(int n, int x) => n / ~~x;", enabled);
            return [Result(() => d.Calc(1, BigInteger.One << 32)), Result(() => d.Calc(1, 1)), Result(() => d.Calc(1, 0))];
        }

        var expected = Measure(false);
        var actual = Measure(true);
        Console.WriteLine(string.Join(" | ", expected));
        Console.WriteLine(string.Join(" | ", actual));
        CollectionAssert.AreEqual(expected, actual);
    }
    [TestMethod]
    [DataRow("x + 1", int.MaxValue, int.MinValue, 11)]
    [DataRow("x - 1", int.MinValue, int.MaxValue, 9)]
    [DataRow("x * 2", int.MaxValue, -2, 20)]
    [DataRow("-x", int.MinValue, int.MinValue, -10)]
    [DataRow("(byte)x", 300, 44, 10)]
    public void PreserveNarrowingOutsideLoopGuard(string expression, int input, int wrapped, int inside)
    {
        // Only the expression in the loop can use the branch-local proof.
        string code = $$"""
            public static int Calc(int n, int a)
            {
                int x = unchecked(a + 0);
                int sum = 0;
                for (int i = 0; i < n; i++)
                    if (x >= 0 && x <= 10)
                        sum = unchecked(sum + unchecked({{expression}}));
                if (sum != 0) return sum;
                return unchecked({{expression}});
            }
            """;
        foreach (bool enabled in new[] { false, true })
        {
            var c = Load<Two>(code, enabled);
            Assert.AreEqual(new BigInteger(inside), c.Calc(1, 10));
            Assert.AreEqual(new BigInteger(wrapped), c.Calc(0, input));
            Assert.AreEqual(new BigInteger(wrapped), c.Calc(1, input));
        }
    }

    [TestMethod]
    [DataRow("checked")]
    [DataRow("reversed")]
    [DataRow("unchecked")]
    [DataRow("unsigned")]
    public void PreserveNarrowingAfterComparison(string scenario)
    {
        // Equal numeric values can have different byte lengths at the VM boundary.
        string body = scenario switch
        {
            "checked" => "if (y == ~(x & 1)) return checked((sbyte)y); return 0;",
            "reversed" => "if (~(x & 1) != y) return 0; return checked((sbyte)y);",
            "unchecked" => "if (y == ~(x & 1)) return Size(unchecked((sbyte)y)); return 0;",
            _ => "if (y == (x & 1)) return Size(unchecked((byte)y)); return 0;"
        };
        string code = $$"""
            [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.SIZE)]
            public static extern int Size(int x);
            public static int Calc(int x, int y) { {{body}} }
            """;
        string[] Measure(bool enabled)
        {
            var c = Load<UnitTest_Mir.BsCmpContract>(code, enabled);
            byte first = scenario == "unsigned" ? (byte)0 : (byte)0xff;
            byte second = scenario == "unsigned" ? (byte)1 : (byte)0xfe;
            return [Result(() => c.Calc([0], [first])), Result(() => c.Calc([0], [first, first])),
                Result(() => c.Calc([1], [second])), Result(() => c.Calc([1], [second, first])),
                Result(() => c.Calc([0], [second, first]))];
        }
        string[] expected = scenario switch
        {
            "unsigned" => ["value=0", "value=0", "value=1", "value=1", "value=0"],
            "unchecked" => ["value=1", "value=1", "value=1", "value=1", "value=0"],
            _ => ["value=-1", "THROW=ByteString:FFFF", "value=-2", "THROW=ByteString:FEFF", "value=0"]
        };
        var legacy = Measure(false);
        var mir = Measure(true);
        Console.WriteLine("Default: " + string.Join(" | ", legacy));
        Console.WriteLine("MIR: " + string.Join(" | ", mir));
        CollectionAssert.AreEqual(expected, legacy);
        CollectionAssert.AreEqual(legacy, mir);
    }

    [TestMethod]
    [DataRow("representation")]
    [DataRow("division")]
    [DataRow("remainder")]
    [DataRow("negation")]
    [DataRow("negateAdd")]
    [DataRow("negateChecked")]
    [DataRow("unsignedShift")]
    [DataRow("unsignedLongShift")]
    [DataRow("unsignedChecked")]
    [DataRow("unsignedDivisor")]
    [DataRow("negatedMinimum")]
    [DataRow("unreachable")]
    [DataRow("minimum")]
    public void PreserveRuntimeIntegerConversions(string scenario)
    {
        string[] Measure(bool enabled)
        {
            if (scenario == "representation")
            {
                var c = Load<UnitTest_Mir.BsCmpContract>("""
                    [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.SIZE)]
                    public static extern int Size(System.Numerics.BigInteger x);
                    public static int Calc(System.Numerics.BigInteger x, System.Numerics.BigInteger y)
                    {
                        var sum = x + x;
                        return Size(x & x) + Size(sum);
                    }
                    """, enabled);
                return [Result(() => c.Calc([1, 0], [0])), Result(() => c.Calc([1], [0]))];
            }
            if (scenario == "negatedMinimum")
            {
                var c = Load<UnitTest_Mir.BsCmpContract>("""
                    [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.SIZE)]
                    public static extern int Size(int x);
                    public static int Calc(int x, int y)
                    {
                        int v = unchecked(-x);
                        return Size(v & v);
                    }
                    """, enabled);
                return [Result(() => c.Calc([0, 0, 0, 128, 255], [0])),
                    Result(() => c.Calc([0, 0, 0, 128], [0])), Result(() => c.Calc([1, 0], [0]))];
            }
            string source = scenario switch
            {
                "unreachable" => "public static int Calc(int n, int x) { if (x >= -1 && x <= 0) { int d = ~x; if (d > 0) return 10 / d; } return 0; }",
                "negateAdd" => "public static int Calc(int n, int x) => unchecked(-x + 0);",
                "negateChecked" => "public static int Calc(int n, int x) => checked(unchecked(-x) + 0);",
                "unsignedShift" => "public static uint Calc(int n, uint x) => unchecked((x >>> 0) + 0);",
                "unsignedLongShift" => "public static ulong Calc(int n, ulong x) => unchecked((x >>> 0) + 0);",
                "unsignedChecked" => "public static uint Calc(int n, uint x) => checked((x >>> 0) + 0);",
                "unsignedDivisor" => "public static long Calc(int n, uint x) => 10 / ((long)(x >>> 0) + 1);",
                "negation" => "public static int Calc(int n, int x) => unchecked(~(-x) + 0);",
                "division" => "public static int Calc(int n, int x) => unchecked(~(x / 1) + 0);",
                "remainder" => "public static int Calc(int n, int x) => unchecked(~(x % n) + 0);",
                _ => "public static int Calc(int n, int x) { int v = ~x; if (v != -2147483648) { int unused = unchecked(v / -1); } return n; }"
            };
            var d = Load<Two>(source, enabled);
            return [Result(() => d.Calc(BigInteger.One << 35, uint.MaxValue)),
                Result(() => d.Calc(1, (BigInteger.One << 255) - 1)), Result(() => d.Calc(1, int.MaxValue)),
                Result(() => d.Calc(1, 1)), Result(() => d.Calc(1, 0)), Result(() => d.Calc(1, -1)),
                Result(() => d.Calc(1, BigInteger.One << 35)), Result(() => d.Calc(1, BigInteger.One << 65))];
        }

        var expected = Measure(false);
        var actual = Measure(true);
        Console.WriteLine(string.Join(" | ", expected));
        Console.WriteLine(string.Join(" | ", actual));
        CollectionAssert.AreEqual(expected, actual);
    }
}
