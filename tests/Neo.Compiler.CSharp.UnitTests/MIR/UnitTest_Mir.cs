// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_Mir.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Optimizer;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests.MIR;

[TestClass]
public class UnitTest_Mir
{
    public abstract class MathContract : SmartContract.Testing.SmartContract
    {
        protected MathContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("calc")]
        public abstract BigInteger Calc(BigInteger a, BigInteger b);
        [DisplayName("check")]
        public abstract bool Check(BigInteger a, BigInteger b);
        [DisplayName("text")]
        public abstract string Text(string a, string b);
    }

    public abstract class MultiContract : SmartContract.Testing.SmartContract
    {
        protected MultiContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("eval")]
        public abstract BigInteger Eval(BigInteger n);
        [DisplayName("sub")]
        public abstract BigInteger Sub(BigInteger a, BigInteger b);
        [DisplayName("swap")]
        public abstract BigInteger Swap(BigInteger a, BigInteger b, BigInteger n);
    }

    public abstract class EdgeContract : SmartContract.Testing.SmartContract
    {
        protected EdgeContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("castRole")]
        public abstract BigInteger CastRole(BigInteger value);
        [DisplayName("shlByte")]
        public abstract BigInteger ShlByte(BigInteger x, BigInteger n);
        [DisplayName("ushrSByte")]
        public abstract BigInteger UshrSByte(BigInteger x, BigInteger n);
        [DisplayName("cat")]
        public abstract string Cat(string? a, string? b);
        [DisplayName("divUnchk")]
        public abstract BigInteger DivUnchk(BigInteger a, BigInteger b);
        [DisplayName("modUnchk")]
        public abstract BigInteger ModUnchk(BigInteger a, BigInteger b);
        [DisplayName("makeVal")]
        public abstract BigInteger MakeVal();
        [DisplayName("deadDiv")]
        public abstract BigInteger DeadDiv(BigInteger x);
        [DisplayName("selfAdd")]
        public abstract BigInteger SelfAdd(BigInteger x);
        [DisplayName("throwMsg")]
        public abstract BigInteger ThrowMsg();
        [DisplayName("abortMsg")]
        public abstract BigInteger AbortMsg();
    }

    private static (Neo.SmartContract.NefFile nef, Neo.SmartContract.Manifest.ContractManifest manifest, CompilationContext ctx) Compile(
        string source,
        bool useMir,
        CompilationOptions.OptimizationType opt = CompilationOptions.OptimizationType.Basic,
        bool emitDump = false,
        bool isChecked = false,
        CompilationOptions.DebugType debug = CompilationOptions.DebugType.None)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = opt;
        options.UseMir = useMir;
        options.EmitMirDump = emitDump;
        options.Checked = isChecked;
        options.Debug = debug;
        var ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
        var (nef, manifest, _) = ctx.CreateResults();
        return (nef, manifest, ctx);
    }

    private static OpCode[] Opcodes(Neo.SmartContract.NefFile nef) =>
        nef.Script.EnumerateInstructions().Select(static i => i.instruction.OpCode).ToArray();

    [TestMethod]
    public void TestSroaStruct()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public struct Pair
            {
                public BigInteger X;
                public BigInteger Y;
            }

            public class SroaStructSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    Pair p = new Pair { X = a, Y = b };
                    Pair q = p;
                    q.X = q.X + 10;
                    for (BigInteger i = 0; i < 3; i++)
                    {
                        p.X += q.Y;
                        p.Y += i;
                    }
                    return p.X + p.Y + q.X;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false);
        var mirRes = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Calc(");

        OpCode[] ops = Opcodes(mirRes.nef);
        Assert.IsFalse(ops.Contains(OpCode.NEWSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.PACKSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.PICKITEM));
        Assert.IsFalse(ops.Contains(OpCode.SETITEM));
        Assert.AreEqual(0, mirRes.ctx.CreateIrModule().VerifyStack().Count);

        var baseEngine = new TestEngine(true);
        var mirEngine = new TestEngine(true);
        var baseContract = baseEngine.Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = mirEngine.Deploy<MathContract>(mirRes.nef, mirRes.manifest);

        BigInteger baseResult = baseContract.Calc(5, 7);
        long baseGas = baseEngine.FeeConsumed.Value;
        BigInteger actual = mirContract.Calc(5, 7);
        long mirGas = mirEngine.FeeConsumed.Value;

        Assert.AreEqual(new BigInteger(5 + 21 + 7 + 3 + 15), baseResult);
        Assert.AreEqual(baseResult, actual);
        Assert.IsLessThan(baseGas, mirGas, $"Expected MIR SROA GAS ({mirGas}) < non-MIR ({baseGas}).");
    }

    [TestMethod]
    public void TestSroaTuple()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class SroaTupleSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    (BigInteger x, BigInteger y) t = (a, b);
                    var copy = t;
                    if (a > b)
                        copy.x = t.y + 1;
                    else
                        copy.y = t.x + 2;
                    return copy.x * 3 + copy.y;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false);
        var mirRes = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Calc(");
        OpCode[] ops = Opcodes(mirRes.nef);
        Assert.IsFalse(ops.Contains(OpCode.NEWSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.PACKSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.PICKITEM));
        Assert.IsFalse(ops.Contains(OpCode.SETITEM));

        var baseContract = new TestEngine(true).Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        foreach (var (a, b) in new[] { (10, 4), (2, 9), (5, 5) })
            Assert.AreEqual(baseContract.Calc(a, b), mirContract.Calc(a, b));
    }

    [TestMethod]
    public void TestEscapingStruct()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public struct Pair
            {
                public BigInteger X;
                public BigInteger Y;
            }

            public class EscapingSample : SmartContract
            {
                private static Pair Make(BigInteger x, BigInteger y) => new Pair { X = x, Y = y };
                private static BigInteger Sum(Pair p)
                {
                    Pair copy = p;
                    copy.X = 100;
                    return p.X + p.Y + copy.X;
                }
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    Pair p = Make(a, b);
                    return Sum(p) + p.X;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false);
        var mirRes = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Make(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Sum(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Calc(");
        var baseContract = new TestEngine(true).Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(new BigInteger(3 + 4 + 100 + 3), baseContract.Calc(3, 4));
        Assert.AreEqual(baseContract.Calc(3, 4), mirContract.Calc(3, 4));
    }

    [TestMethod]
    public void TestSccpAndDce()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class SccpSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    BigInteger dead = (a + 1) * (b + 2);
                    BigInteger x = 2;
                    BigInteger y = x + 3;
                    BigInteger z = y > 4 ? y * 10 : a / 0;
                    return z + (a - a);
                }
            }
            """;

        var mirRes = Compile(source, useMir: true, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Calc(");
        Assert.IsFalse(dump.Contains("Div", StringComparison.Ordinal), $"Dead branch div/0 should be pruned:\n{dump}");
        Assert.IsFalse(dump.Contains("Mul", StringComparison.Ordinal), $"Dead pure mul should be removed:\n{dump}");

        var mirContract = new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(new BigInteger(50), mirContract.Calc(9, 11));

        // Verify live division by zero is preserved and faults at runtime.
        const string trapSource = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class TrapSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    BigInteger ignored = 1 / b;
                    return a;
                }
            }
            """;
        var trapRes = Compile(trapSource, useMir: true);
        var trapEngine = new TestEngine(true);
        var trapContract = trapEngine.Deploy<MathContract>(trapRes.nef, trapRes.manifest);
        Assert.ThrowsExactly<TestException>(() => trapContract.Calc(7, 0));
    }

    [TestMethod]
    public void TestOverflowAndShifts()
    {
        const string wrapSource = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class WrapSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    int x = unchecked((int)a + (int)b);
                    byte y = unchecked((byte)((int)a + 250));
                    int s = unchecked((int)a << ((int)b + 32));
                    int u = (int)(((int)a) >>> (int)b);
                    return x + y + s + u;
                }
            }
            """;

        var baseRes = Compile(wrapSource, useMir: false);
        var mirRes = Compile(wrapSource, useMir: true, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Calc(");
        var baseContract = new TestEngine(true).Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        foreach (var (a, b) in new BigInteger[] { int.MaxValue, -1, 10, 42 }
            .Zip(new BigInteger[] { 1, 3, 2, 31 }))
        {
            Assert.AreEqual(baseContract.Calc(a, b), mirContract.Calc(a, b));
        }

        const string checkedSource = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class CheckedSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    int x = checked((int)a + (int)b);
                    return x;
                }
            }
            """;
        var chkRes = Compile(checkedSource, useMir: true, isChecked: true);
        var chkContract = new TestEngine(true).Deploy<MathContract>(chkRes.nef, chkRes.manifest);
        Assert.AreEqual(new BigInteger(15), chkContract.Calc(7, 8));
        Assert.ThrowsExactly<TestException>(() => chkContract.Calc(int.MaxValue, 1));
    }

    [TestMethod]
    public void TestControlFlowAndPhiCycle()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class FlowSample : SmartContract
            {
                public static BigInteger Swap(BigInteger a, BigInteger b, BigInteger n)
                {
                    BigInteger i = 0;
                    while (i < n)
                    {
                        BigInteger tmp = a;
                        a = b;
                        b = tmp + 1;
                        i++;
                    }
                    return a * 100 + b;
                }

                public static BigInteger Eval(BigInteger n)
                {
                    BigInteger acc = 0;
                    do
                    {
                        switch ((int)n)
                        {
                            case 1: acc += 10; break;
                            case 2: acc += 20; break;
                            default: acc += 3; break;
                        }
                        n--;
                        if (n == 0) break;
                        if (n == 2) continue;
                        acc += 1;
                    } while (n > 0);
                    return acc;
                }

                public static BigInteger Sub(BigInteger a, BigInteger b)
                {
                    if (a > 0 && b > 0) return a - b;
                    if (a < 0 || b < 0) return a + b;
                    return 0;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false);
        var mirRes = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Swap(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Eval(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Sub(");
        var baseContract = new TestEngine(true).Deploy<MultiContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<MultiContract>(mirRes.nef, mirRes.manifest);

        for (int n = 0; n <= 5; n++)
        {
            Assert.AreEqual(baseContract.Swap(3, 8, n), mirContract.Swap(3, 8, n));
            Assert.AreEqual(baseContract.Eval(n), mirContract.Eval(n));
        }
        Assert.AreEqual(baseContract.Sub(10, 3), mirContract.Sub(10, 3));
        Assert.AreEqual(baseContract.Sub(-2, 5), mirContract.Sub(-2, 5));
        Assert.AreEqual(baseContract.Sub(0, 5), mirContract.Sub(0, 5));
    }

    [TestMethod]
    public void TestDirectCallsAndRecursion()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class CallSample : SmartContract
            {
                private static BigInteger Fib(BigInteger n)
                {
                    if (n <= 1) return n;
                    return Fib(n - 1) + Fib(n - 2);
                }

                public static BigInteger Eval(BigInteger n) => Fib(n);
                public static BigInteger Sub(BigInteger a, BigInteger b) => Diff(a, b);
                private static BigInteger Diff(BigInteger x, BigInteger y) => x * 10 - y;
                public static BigInteger Swap(BigInteger a, BigInteger b, BigInteger n) => Gcd(a, b);
                private static BigInteger Gcd(BigInteger a, BigInteger b) => b == 0 ? a : Gcd(b, a % b);
            }
            """;

        var mirRes = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Fib(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Gcd(");
        var mirContract = new TestEngine(true).Deploy<MultiContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(new BigInteger(55), mirContract.Eval(10));
        Assert.AreEqual(new BigInteger(37), mirContract.Sub(4, 3));
        Assert.AreEqual(new BigInteger(6), mirContract.Swap(54, 24, 0));
    }

    [TestMethod]
    public void TestSlotColoring()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class ColorSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    BigInteger v1 = a + 1;
                    BigInteger r = v1 + b;
                    BigInteger v2 = r + 2;
                    r = v2 * 2;
                    BigInteger v3 = r + 3;
                    r = v3 + a;
                    BigInteger v4 = r + 4;
                    r = v4 - b;
                    BigInteger v5 = r + 5;
                    r = v5 + 1;
                    BigInteger v6 = r + 6;
                    r = v6 + 2;
                    BigInteger v7 = r + 7;
                    r = v7 + 3;
                    BigInteger v8 = r + 8;
                    r = v8 + 4;
                    BigInteger v9 = r + 9;
                    r = v9 + 5;
                    BigInteger v10 = r + 10;
                    r = v10 + 6;
                    BigInteger v11 = r + 11;
                    r = v11 + 7;
                    BigInteger v12 = r + 12;
                    r = v12 + 8;
                    BigInteger v13 = r + 13;
                    r = v13 + 9;
                    BigInteger v14 = r + 14;
                    r = v14 + 10;
                    BigInteger v15 = r + 15;
                    return v15;
                }
            }
            """;

        var mirRes = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Calc(");
        var initSlot = mirRes.nef.Script.EnumerateInstructions()
            .Select(static i => i.instruction)
            .FirstOrDefault(static i => i.OpCode == OpCode.INITSLOT);
        int localCount = initSlot is null ? 0 : initSlot.TokenU8;
        Assert.IsLessThanOrEqualTo(4, localCount, $"Expected <= 4 colored slots, got {localCount}.");

        var baseRes = Compile(source, useMir: false);
        var baseContract = new TestEngine(true).Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(baseContract.Calc(3, 5), mirContract.Calc(3, 5));
    }

    [TestMethod]
    [DoNotParallelize]
    public void TestMirOptionsAndCli()
    {
        string? prev = Environment.GetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable);
        string tempDir = Path.Combine(Path.GetTempPath(), $"mir-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, null);
            CompilationOptions def = new();
            Assert.IsFalse(def.UseMir);

            Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, "1");
            CompilationOptions envOn = new();
            Assert.IsTrue(envOn.UseMir);
            CompilationOptions copy = new() { UseMir = envOn.UseMir };
            Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, "0");
            Assert.IsTrue(copy.UseMir);
            Assert.IsFalse(new CompilationOptions().UseMir);

            string sourcePath = Path.Combine(tempDir, "MirCliSample.cs");
            File.WriteAllText(sourcePath, """
                using Neo.SmartContract.Framework;
                using System.Numerics;

                public class MirCliSample : SmartContract
                {
                    public static BigInteger Add(BigInteger a, BigInteger b) => a + b;
                }
                """);

            Assert.AreEqual(1, Program.Main(["--mir", "--no-mir", "-o", tempDir, sourcePath]));
            string outDir = Path.Combine(tempDir, "out");
            Assert.AreEqual(0, Program.Main(["--mir", "--dump-mir", "-d", "extended", "-o", outDir, sourcePath]));
            string dumpPath = Path.Combine(outDir, "MirCliSample.mir.txt");
            Assert.IsTrue(File.Exists(dumpPath));
            string dump = File.ReadAllText(dumpPath);
            StringAssert.Contains(dump, "fn Add(");
            Assert.IsFalse(dump.Contains('\r'));
        }
        finally
        {
            Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, prev);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void TestEdgeSemantics()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class EdgeSample : SmartContract
            {
                public enum Role : byte { None = 0, User = 1 }
                public struct Wrap
                {
                    public int X;
                    public Wrap(int x) { X = x; }
                    public static implicit operator Wrap(int x) => new Wrap(x + 50);
                }

                [DisplayName("castRole")]
                public static int CastRole(int value) => (int)checked((Role)value);

                [DisplayName("shlByte")]
                public static byte ShlByte(byte x, int n) { checked { x <<= n; } return x; }

                [DisplayName("ushrSByte")]
                public static sbyte UshrSByte(sbyte x, int n) { checked { x >>>= n; } return x; }

                [DisplayName("cat")]
                public static string Cat(string? a, string? b) => a + b;

                [DisplayName("divUnchk")]
                public static int DivUnchk(int a, int b) => unchecked(a / b);

                [DisplayName("modUnchk")]
                public static int ModUnchk(int a, int b) => unchecked(a % b);

                private static Wrap Make() => 7;

                [DisplayName("makeVal")]
                public static int MakeVal() => Make().X;

                [DisplayName("deadDiv")]
                public static int DeadDiv(int x)
                {
                    int ignored = unchecked(x / -1);
                    return 1;
                }

                [DisplayName("selfAdd")]
                public static int SelfAdd(int x)
                {
                    x += x++;
                    return x;
                }

                [DisplayName("throwMsg")]
                public static int ThrowMsg() => throw new System.Exception("boom");

                [DisplayName("abortMsg")]
                public static int AbortMsg()
                {
                    try { throw new Neo.SmartContract.Framework.UncatchableException(); }
                    catch (System.Exception) { return 99; }
                }
            }
            """;

        var mirRes = Compile(source, useMir: true, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn CastRole(");
        StringAssert.Contains(dump, "fn ShlByte(");
        StringAssert.Contains(dump, "fn UshrSByte(");
        StringAssert.Contains(dump, "fn Cat(");
        StringAssert.Contains(dump, "fn DivUnchk(");
        StringAssert.Contains(dump, "fn ModUnchk(");
        StringAssert.Contains(dump, "fn DeadDiv(");
        StringAssert.Contains(dump, "fn SelfAdd(");
        Assert.IsFalse(dump.Contains("fn Make(", StringComparison.Ordinal), $"Expected fallback for user-defined return conversion:\n{dump}");
        Assert.IsFalse(dump.Contains("fn ThrowMsg(", StringComparison.Ordinal), $"Expected fallback for throw:\n{dump}");
        Assert.IsFalse(dump.Contains("fn AbortMsg(", StringComparison.Ordinal), $"Expected fallback for UncatchableException:\n{dump}");

        var contract = new TestEngine(true).Deploy<EdgeContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(BigInteger.One, contract.CastRole(1));
        Assert.ThrowsExactly<TestException>(() => contract.CastRole(300));
        Assert.AreEqual(new BigInteger(2), contract.ShlByte(1, 33));
        Assert.ThrowsExactly<TestException>(() => contract.ShlByte(1, 8));
        Assert.AreEqual(new BigInteger(127), contract.UshrSByte(-1, 25));
        Assert.ThrowsExactly<TestException>(() => contract.UshrSByte(-1, 1));
        Assert.AreEqual("a", contract.Cat("a", null));
        Assert.AreEqual("b", contract.Cat(null, "b"));
        Assert.AreEqual("", contract.Cat(null, null));

        var divEx = Assert.ThrowsExactly<TestException>(() => contract.DivUnchk(int.MinValue, -1));
        Assert.AreEqual("Overflow", ((VMUnhandledException)divEx.InnerException!).ExceptionObject.GetString());
        var modEx = Assert.ThrowsExactly<TestException>(() => contract.ModUnchk(int.MinValue, -1));
        Assert.AreEqual("Overflow", ((VMUnhandledException)modEx.InnerException!).ExceptionObject.GetString());
        Assert.AreEqual(new BigInteger(57), contract.MakeVal());
        Assert.AreEqual(BigInteger.One, contract.DeadDiv(42));
        var deadDivEx = Assert.ThrowsExactly<TestException>(() => contract.DeadDiv(int.MinValue));
        Assert.AreEqual("Overflow", ((VMUnhandledException)deadDivEx.InnerException!).ExceptionObject.GetString());
        Assert.AreEqual(new BigInteger(10), contract.SelfAdd(5));
        var throwEx = Assert.ThrowsExactly<TestException>(() => contract.ThrowMsg());
        Assert.AreEqual("boom", ((VMUnhandledException)throwEx.InnerException!).ExceptionObject.GetString());
        Assert.ThrowsExactly<TestException>(() => contract.AbortMsg());
    }
}
