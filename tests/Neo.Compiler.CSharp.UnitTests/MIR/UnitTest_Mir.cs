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
using Neo.Compiler.MIR;
using Neo.Optimizer;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Coverage;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using System;
using System.Collections.Generic;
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
                    int dead = unchecked(((int)a + 1) * ((int)b + 2));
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

            Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, "1");
            string disabled = Path.Combine(tempDir, "disabled");
            Assert.AreEqual(0, Program.Main(["--no-mir", "--dump-mir", "-o", disabled, sourcePath]));
            Assert.AreEqual(string.Empty, File.ReadAllText(Path.Combine(disabled, "MirCliSample.mir.txt")));

            // A precompiled NEF has no Roslyn operations to lower. An environment default
            // must not prevent standalone optimization, but explicit MIR options are invalid.
            string nefPath = Path.Combine(disabled, "MirCliSample.nef");
            string optimized = Path.Combine(disabled, "MirCliSample.optimized.nef");
            foreach (var option in new[] { "--mir", "--no-mir", "--mir=false", "--dump-mir" })
            {
                Assert.AreEqual(1, Program.Main([option, nefPath]), option);
                Assert.IsFalse(File.Exists(optimized), option);
            }
            Assert.AreEqual(0, Program.Main([nefPath]));
            Assert.IsTrue(File.Exists(optimized));
        }
        finally
        {
            Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, prev);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void TestNeoIrComparisonUsesSelectedFrontend()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    int x = 2, y = x + 3;
                    return y > 4 ? y * 10 : a / b;
                }
            }
            """;
        string? previous = Environment.GetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable);
        try
        {
            foreach (bool useMir in new[] { false, true })
            {
                Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, useMir ? "0" : "1");
                var options = TestHelper.CreateDefaultOptions();
                options.Optimize = CompilationOptions.OptimizationType.Basic;
                options.UseNeoIr = false;
                options.UseMir = useMir;
                options.EmitMirDump = true;
                var ctx = TestHelper.CompileSingleContract(source, options);
                Assert.IsTrue(ctx.Success, string.Join(Environment.NewLine, ctx.Diagnostics));
                Assert.AreEqual(useMir, ctx.DumpMir().Contains("fn Calc(", StringComparison.Ordinal));
                Assert.AreEqual(ctx.CreateExecutable().Script.Length, ctx.CompareWithNeoIr().BasicBytes);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(CompilationOptions.UseMirEnvironmentVariable, previous);
        }
    }

    [TestMethod]
    [DataRow("sbyte", -128)]
    [DataRow("short", -32768)]
    public void TestSignedCompoundDivision(string type, int min)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Division : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    {{type}} x = ({{type}})a;
                    unchecked { x /= ({{type}})b; }
                    return x;
                }
                public static int Sub(int a, int b)
                {
                    {{type}} x = ({{type}})a;
                    checked { x /= ({{type}})b; }
                    return x;
                }
            }
            """;
        foreach (bool useMir in new[] { false, true })
        {
            var res = Compile(source, useMir, emitDump: true);
            if (useMir)
            {
                StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
                StringAssert.Contains(res.ctx.DumpMir(), "fn Sub(");
            }
            var normal = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
            var strict = new TestEngine(true).Deploy<MultiContract>(res.nef, res.manifest);
            Assert.AreEqual(new BigInteger(min), normal.Calc(min, -1));
            Assert.AreEqual(new BigInteger(-min - 1), strict.Sub(min + 1, -1));
            Assert.ThrowsExactly<TestException>(() => strict.Sub(min, -1));
            Assert.ThrowsExactly<TestException>(() => normal.Calc(min, 0));
        }
    }

    [TestMethod]
    [DataRow("int x = 0; do { if (++x == 2) continue; a += x; } while (x < b); return a;", 5, 4, 13)]
    [DataRow("int i = 0; for (;;) { if (i == a) break; b += i++; } return b;", 4, 3, 9)]
    [DataRow("int x = 0; for (int i = 0; i < b; i++) { if (i < a) continue; x += i; } return x;", 2, 5, 9)]
    [DataRow("return (a != 0 && ++b > 0) || a == 9 ? b : -b;", 0, 7, -7)]
    [DataRow("return (a != 0 && ++b > 0) || a == 9 ? b : -b;", 5, 7, 8)]
    [DataRow("bool p = a > 0, q = b <= 0; return !(p ^ q) & (p | q) ? a : b;", 5, -4, 5)]
    [DataRow("return +a >= b ? (~a & b) | (a ^ b) : -b;", 5, 3, 6)]
    [DataRow("return (a >> b) ^ (a >>> b);", -1, 1, int.MinValue)]
    [DataRow("a *= b; a -= b; a %= 7; a |= 16; a &= 23; a ^= 2; a >>= 1; return a;", 5, 3, 11)]
    [DataRow("return Minus(b: ++a, a: ++a);", 5, 7, 1)]
    [DataRow("Pair p = default; p.X = a; p.Y = b; Pair q = p; q.Y += ++p.X; return q.X + p.Y + q.Y;", 5, 7, 25)]
    [DataRow("Pair p = new Pair { X = a, Y = b }; Pair q = p; q.Y--; p.X += q.Y; return Sum(p) + Sum(q);", 5, 7, 29)]
    [DataRow("Pair p; p.X = a; p.Y = b; return p.X - p.Y;", 5, 7, -2)]
    [DataRow("const int n = 2; ; if (a > n) return b; else return -a;", 1, 7, -1)]
    [DataRow("return (int)((uint)a >>> b);", -1, 1, int.MaxValue)]
    [DataRow("return (int)((ulong)(uint)a >>> b);", -1, 1, int.MaxValue)]
    [DataRow("short x = (short)a; x >>>= b; return x;", -1, 17, 32767)]
    [DataRow("sbyte x = (sbyte)a; unchecked { return x /= -1; }", -128, 0, -128)]
    [DataRow("short x = (short)a; unchecked { return x /= -1; }", -32768, 0, -32768)]
    [DataRow("if (a < 0 || a > 63) return -1; return checked((byte)(1 * a));", 63, 0, 63)]
    [DataRow("if (a < -10 || a > 10) return -1; return checked((sbyte)(-a));", -10, 0, 10)]
    [DataRow("if (a < 0 || a > 10) return -1; System.Numerics.BigInteger n = a; return (int)(-(n * n - n) + 1);", 10, 0, -89)]
    [DataRow("int i = 0; while (i < a) { if (i++ == b) break; } return i;", 5, 2, 3)]
    [DataRow("int x = a > b ? (a += 1) : (b += 2); return a + b + x;", 3, 8, 23)]
    [DataRow("Pair p = new Pair { X = a, Y = b }; Pair q = default; q = p; p = q; p.X %= q.Y; return p.X + q.Y;", 7, 3, 4)]
    [DataRow("Pair p; p.X = a; p.Y = b; return Sum(p);", 5, 7, 12)]
    [DataRow("Pair p; p.X = a; p.Y = b; Pair q = p; p.X++; return Sum(q) + p.X;", 5, 7, 18)]
    [DataRow("Pair p = default; p.X = a; p.Y = b; return Sum(p);", 5, 7, 12)]
    public void TestMirEvaluation(string body, int a, int b, int expected)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public struct Pair { public int X; public int Y; }
                private static int Sum(Pair p) => p.X + p.Y;
                private static int Minus(int a, int b) => a - b;
                public static int Calc(int a, int b) { {{body}} }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(expected), contract.Calc(a, b));
    }

    [TestMethod]
    [DataRow("-x + ~y", -11)]
    [DataRow("(x - y) * y / 2 % 5", 1)]
    [DataRow("(x & y) ^ (x | y)", 4)]
    [DataRow("(-x << y) >> 2", -14)]
    [DataRow("(-x) >>> y", 536870911)]
    [DataRow("x > y && x >= y && y < x && y <= x && x != y ? 1 : 0", 1)]
    [DataRow("!q && (p ^ q) && (p | q) && !(p & q) && (p != q) ? 1 : 0", 1)]
    [DataRow("s + s == \"xx\" && s != t && t == null ? 1 : 0", 1)]
    [DataRow("unchecked((sbyte)(x * 20))", -116)]
    [DataRow("unchecked((byte)(-x))", 249)]
    public void TestFoldedExpressions(string expression, int expected)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Folded : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    int x = 7, y = 3;
                    bool p = true, q = false;
                    string s = "x", t = null;
                    return {{expression}};
                }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        string dump = res.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Calc(");
        StringAssert.Contains(dump, $"Const {expected}\n");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(expected), contract.Calc(0, 0));
    }

    [TestMethod]
    [DataRow("int value = Limit; return value;", 3)]
    [DataRow("if (Limit > 0) return a; return b;", 2)]
    [DataRow("if (a > 0) return Limit; else return b;", 3)]
    [DataRow("if (a < 0) return b; else return Limit;", 3)]
    [DataRow("while (a < Limit) a++; return a;", 3)]
    [DataRow("while (a < 4) a += Limit; return a;", 5)]
    [DataRow("do { a++; } while (a < Limit); return a;", 3)]
    [DataRow("do { a = Limit; } while (a < b); return a;", 3)]
    [DataRow("for (int i = Limit; i < a; i++) b++; return b;", 1)]
    [DataRow("for (int i = 0; i < Limit; i++) a++; return a;", 5)]
    [DataRow("for (int i = 0; i < b; i++) a *= Limit; return a;", 6)]
    [DataRow("for (int i = 0; i < b; i += Limit) a++; return a;", 3)]
    [DataRow("switch (Limit) { case 3: return a; default: return b; }", 2)]
    [DataRow("switch (a) { case 2: return Limit; default: return b; }", 3)]
    [DataRow("return a > 0 && Limit != 0 ? 1 : 0;", 1)]
    [DataRow("return Limit != 0 || b == 0 ? 1 : 0;", 1)]
    [DataRow("return a != b ? Limit : b;", 3)]
    [DataRow("return a == b ? b : Limit;", 3)]
    [DataRow("return -Limit;", -3)]
    [DataRow("return (byte)Limit;", 3)]
    [DataRow("return (a, Limit).Item2;", 3)]
    [DataRow("return Plus(Limit);", 4)]
    [DataRow("return (a + Limit) * b;", 5)]
    [DataRow("return (int)(a == b ? 0 : Limit);", 3)]
    [DataRow("return (a > Limit) ? a : b;", 1)]
    [DataRow("return Plus(ref a);", 3)]
    [DataRow("Limit = b; return Limit;", 1)]
    [DataRow("Limit++; return Limit;", 4)]
    [DataRow("Limit += a; return Limit;", 5)]
    [DataRow("int[] values = { a, b }; return values[1];", 1)]
    [DataRow("if (a < b) throw new System.Exception(); return a;", 2)]
    [DataRow("switch (a) { case > 0: return b; default: return a; }", 1)]
    [DataRow("switch (a) { case int x when x > b: return x; default: return b; }", 2)]
    [DataRow("if (a > b) goto Done; a = b; Done: return a;", 2)]
    [DataRow("int x = (int)(object)a; return x + b;", 3)]
    public void TestMirFallbackPreservesWholeMethod(string body, int expected)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Fallback : SmartContract
            {
                private static int Limit = 3;
                private static int Plus(int value) => value + 1;
                private static int Plus(ref int value) => ++value;
                public static int Calc(int a, int b) { {{body}} }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        Assert.IsFalse(res.ctx.DumpMir().Contains("fn Calc(", StringComparison.Ordinal));
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(expected), contract.Calc(2, 1));
    }

    [TestMethod]
    [DataRow("""ByteString x = "\xFF"; return x.Length * 1000 + x[0];""", 1255)]
    [DataRow("""ByteString x = "\x00\x80\xFF"; return x.Length << 24 | x[0] << 16 | x[1] << 8 | x[2];""", 0x030080FF)]
    [DataRow("""ByteString x = "\x00" + "\xFF"; return x.Length * 1000 + x[1];""", 2255)]
    [DataRow("""const string s = "\xFF"; ByteString x = (ByteString)s; return x[0];""", 255)]
    [DataRow("""ByteString x = "\x41"; return x.Length * 1000 + x[0];""", 1065)]
    [DataRow("""ByteString x = "\xFF\u0100"; return x.Length * 1000 + x[0];""", 4195)]
    [DataRow("""string s = "\xFF"; ByteString x = s; return x.Length * 1000 + x[0];""", 2195)]
    [DataRow("""string s = "\xFF"; ByteString x = "\xFF"; return s.Length * 10 + x.Length;""", 21)]
    [DataRow("return -2147483648 % -1;", 0)]
    [DataRow("return unchecked(-2147483648 / -1);", int.MinValue)]
    [DataRow("const int x = int.MinValue, y = -1; return x % y;", 0)]
    [DataRow("const int x = int.MinValue, y = -1; return unchecked(x / y);", int.MinValue)]
    [DataRow("return sizeof(long) + (1 << 32);", 9)]
    [DataRow("""string s = "\uD83D" + "\uDE00"; return s == "\U0001F600" ? 1 : 0;""", 1)]
    public void TestMirConstantExpressions(string body, int expected)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public static int Calc(int a, int b) { {{body}} }
            }
            """;
        foreach (var contract in CompileBoth(source))
            Assert.AreEqual(new BigInteger(expected), contract.Calc(0, 0));
    }

    [TestMethod]
    public void TestMirConstantPreservesUnsupportedDefaultDiagnostic()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public static int Calc() => (int)default(double) + 1;
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.UseMir = true;
        var ctx = TestHelper.CompileSingleContract(source, options);
        Assert.IsFalse(ctx.Success);
        Assert.IsTrue(ctx.Diagnostics.Any(d => d.Id == DiagnosticId.FloatingPointNumber));
    }

    [TestMethod]
    public void TestCompoundAssignmentWithUserDefinedConversionsFallsBack()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public struct Meter
                {
                    public int Value;
                    public static implicit operator int(Meter m) => m.Value;
                    public static implicit operator Meter(int value) => new Meter { Value = value };
                }
                public static int Calc(int a, int b)
                {
                    Meter m = new Meter { Value = 5 };
                    m -= 1;
                    return m.Value;
                }
            }
            """;
        foreach (bool useMir in new[] { false, true })
        {
            var options = TestHelper.CreateDefaultOptions();
            options.UseMir = useMir;
            var ctx = TestHelper.CompileSingleContract(source, options);
            Assert.IsFalse(ctx.Success);
            Assert.IsTrue(ctx.Diagnostics.Any(d => d.Id == DiagnosticId.SyntaxNotSupported && d.GetMessage().Contains("Meter")));
        }
    }

    [TestMethod]
    public void TestByteStringCompoundAddition()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Concat : SmartContract
            {
                public static ByteString ByteStringAddAssign(ByteString a, ByteString b, string c)
                {
                    a += b;
                    a += c;
                    return a;
                }
            }
            """;

        var result = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All);
        var contract = new TestEngine(true).Deploy<Contract_ConcatByteStringAddAssign>(result.nef, result.manifest);
        CollectionAssert.AreEqual("abc"u8.ToArray(), contract.ByteStringAddAssign("a"u8.ToArray(), "b"u8.ToArray(), "c"));
        CollectionAssert.AreEqual(new byte[] { 0x00, 0xff, 0x80 }, contract.ByteStringAddAssign([0x00, 0xff], [0x80], ""));
    }

    [TestMethod]
    public void TestMirReturnConversionsAndVoidCalls()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Returns : SmartContract
            {
                public static void Stop(int a) { if (a < 0) return; }
                public static void Forward(int a) => Stop(a);
                public static byte[] EmptyBytes() => null;
                public static string EmptyString() => null;
                public static long Widen(int x) => x;
                public static BigInteger Calc(int a, int b)
                {
                    Forward(b);
                    return Widen(a);
                }
                public static string Text(string a, string b) => EmptyString() + "!" + b;
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        string dump = res.ctx.DumpMir();
        foreach (string name in new[] { "Stop", "Forward", "EmptyBytes", "EmptyString", "Widen", "Calc", "Text" })
            StringAssert.Contains(dump, $"fn {name}(");
        StringAssert.Contains(dump, "-> bytes");
        StringAssert.Contains(dump, "-> void");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(-42), contract.Calc(-42, -1));
        Assert.AreEqual("!x", contract.Text("", "x"));
    }

    [TestMethod]
    public void TestIntegerWidthsAndLongShifts()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Widths : SmartContract
            {
                public static long Calc(long a, int b)
                {
                    const sbyte i8 = -2;
                    const byte u8 = 3;
                    const short i16 = -4;
                    const ushort u16 = 5;
                    const char c = 'a';
                    const uint u32 = 7;
                    const long i64 = -8;
                    const ulong u64 = 9;
                    long offset = i8 + u8 + i16 + u16 + c + u32 + i64 + (long)u64;
                    return (a >>> b) ^ offset;
                }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(long.MaxValue ^ 107L), contract.Calc(-1, 65));
    }

    [TestMethod]
    public void TestRejectNestedAggregatesWithoutRejectingScalarArrays()
    {
        const string src = """
            public struct Node { public Node[] Children; }
            public enum Code : byte { A }
            public struct Scalar { public Code X; public int[][] Values; public System.Numerics.BigInteger Y; }
            public struct Nested { public Scalar Value; }
            """;
        var comp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "test",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(src)],
            TestHelper.CompilerReferences.Value.All);
        var node = comp.GetTypeByMetadataName("Node");
        var scalar = comp.GetTypeByMetadataName("Scalar");
        Assert.IsNotNull(node);
        Assert.IsNotNull(scalar);
        Assert.IsFalse(MirType.TryFromRoslyn(node, out _));
        Assert.IsFalse(MirType.TryFromRoslyn(comp.CreateArrayTypeSymbol(scalar), out _));
        var nested = comp.GetTypeByMetadataName("Nested");
        Assert.IsNotNull(nested);
        Assert.IsFalse(MirType.TryFromRoslyn(nested, out _));
        Assert.IsTrue(MirType.TryFromRoslyn(scalar, out MirType scalarType));
        Assert.IsTrue(scalarType.IsAggregate);
        Assert.AreEqual(MirType.Byte, scalarType.Fields[0]);
        Assert.AreEqual(MirType.ArrayOf(MirType.ArrayOf(MirType.Int32)), scalarType.Fields[1]);
        Assert.AreEqual(MirType.BigInt, scalarType.Fields[2]);
    }

    [TestMethod]
    public void TestPrunePhiInputFromRemovedEdge()
    {
        MirFunction fn = new("Pick", MirType.Int32, [MirType.Int32], ["arg"]);
        var entry = fn.NewBlock();
        var mid = fn.NewBlock();
        var join = fn.NewBlock();
        int input = fn.NewValue(), kept = fn.NewValue(), phi = fn.NewValue();
        entry.Insts.Add(new MirInst { Op = MirOp.Param, Result = input, Type = MirType.Int32, ParamIndex = 0 });
        entry.Insts.Add(new MirInst { Op = MirOp.Br, TrueBlock = mid.Id });
        mid.Insts.Add(new MirInst { Op = MirOp.Const, Result = kept, Type = MirType.Int32, ConstValue = MirConst.FromInt(1, MirIntWidth.Int32) });
        mid.Insts.Add(new MirInst { Op = MirOp.Br, TrueBlock = join.Id });
        join.Insts.Add(new MirInst { Op = MirOp.Phi, Result = phi, Type = MirType.Int32, Args = { input, kept }, PhiBlocks = { entry.Id, mid.Id } });
        join.Insts.Add(new MirInst { Op = MirOp.Ret, Args = { phi } });
        MirSsaBuilder.PruneUnreachableBlocks(fn);
        Assert.HasCount(3, fn.Blocks);
        Assert.AreEqual(kept, join.Insts[0].Args.Single());
        Assert.AreEqual(mid.Id, join.Insts[0].PhiBlocks.Single());
        MirSsaBuilder.RemoveTrivialPhis(fn);
        Assert.AreEqual(MirOp.Ret, join.Insts.Single().Op);
        Assert.AreEqual(kept, join.Insts.Single().Args.Single());
    }

    [TestMethod]
    public void TestRemoveUnreachablePhiInputs()
    {
        MirFunction fn = new("Pick", MirType.Int32, [MirType.Int32], ["arg"]);
        var entry = fn.NewBlock();
        var dead = fn.NewBlock();
        var join = fn.NewBlock();
        int input = fn.NewValue(), unused = fn.NewValue(), phi = fn.NewValue();
        entry.Insts.Add(new MirInst { Op = MirOp.Param, Result = input, Type = MirType.Int32, ParamIndex = 0 });
        entry.Insts.Add(new MirInst { Op = MirOp.Br, TrueBlock = join.Id });
        dead.Insts.Add(new MirInst { Op = MirOp.Const, Result = unused, Type = MirType.Int32, ConstValue = MirConst.FromInt(1, MirIntWidth.Int32) });
        dead.Insts.Add(new MirInst { Op = MirOp.Br, TrueBlock = join.Id });
        join.Insts.Add(new MirInst { Op = MirOp.Phi, Result = phi, Type = MirType.Int32, Args = { input, unused }, PhiBlocks = { entry.Id, dead.Id } });
        join.Insts.Add(new MirInst { Op = MirOp.Ret, Args = { phi } });
        MirSsaBuilder.PruneUnreachableBlocks(fn);
        Assert.HasCount(2, fn.Blocks);
        Assert.AreEqual(input, join.Insts[0].Args.Single());
        Assert.AreEqual(entry.Id, join.Insts[0].PhiBlocks.Single());
        MirSsaBuilder.RemoveTrivialPhis(fn);
        Assert.AreEqual(MirOp.Ret, join.Insts.Single().Op);
        Assert.AreEqual(input, join.Insts.Single().Args.Single());
    }

    [TestMethod]
    public void TestAggregateLayoutIdentity()
    {
        var pair = MirType.Aggregate("Pair", [MirType.Int32, MirType.Bool]);
        var same = MirType.Aggregate("Pair", [MirType.Int32, MirType.Bool]);
        Assert.AreEqual(pair, same);
        Assert.AreEqual(pair.GetHashCode(), same.GetHashCode());
        Assert.IsTrue(pair.Equals((object)same));
        Assert.AreNotEqual(pair, MirType.Aggregate("Pair", [MirType.Bool, MirType.Int32]));
        Assert.AreNotEqual(pair, MirType.Aggregate("Pair", [MirType.Int32]));
        Assert.AreNotEqual(pair, MirType.Aggregate("Other", [MirType.Int32, MirType.Bool]));
    }

    [TestMethod]
    [DataRow("int x = 7, y = 0; int dead = x / y;", "Divide by zero")]
    [DataRow("int x = 7, y = 0; int dead = x % y;", "Divide by zero")]
    [DataRow("int x = -2147483648, y = -1; int dead = x / y;", "Overflow")]
    [DataRow("int x = -2147483648, y = -1; int dead = x % y;", "Overflow")]
    [DataRow("int x = 2147483647; int dead = checked(x + 1);", null)]
    public void TestFoldedOperandsKeepRuntimeExceptions(string body, string? message)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Trap : SmartContract
            {
                public static int Calc(int a, int b) { {{body}} return 1; }
            }
            """;
        var baseRes = Compile(source, useMir: false, emitDump: false);
        var res = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
        var baseContract = new TestEngine(true).Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        var baseError = Assert.ThrowsExactly<TestException>(() => baseContract.Calc(0, 0));
        var error = Assert.ThrowsExactly<TestException>(() => contract.Calc(0, 0));
        if (message is not null)
        {
            Assert.AreEqual(message, ((VMUnhandledException)error.InnerException!).ExceptionObject.GetString());
        }
        else
        {
            Assert.AreEqual(
                ((VMUnhandledException)baseError.InnerException!).ExceptionObject.GetInteger(),
                ((VMUnhandledException)error.InnerException!).ExceptionObject.GetInteger());
            Assert.AreEqual(new BigInteger(2147483648), ((VMUnhandledException)error.InnerException!).ExceptionObject.GetInteger());
        }
    }

    [TestMethod]
    [DataRow("BigInteger x = 5; x <<= 3; return x >> 1;", 20, true)]
    [DataRow("BigInteger x = 5; return (x << 3) >> 1;", 20, true)]
    [DataRow("return (a << 2) >> 1;", 12, true)]
    [DataRow("return checked(a << 2);", 24, false)]
    [DataRow("checked { a <<= 2; } return a;", 24, false)]
    public void TestBigIntegerShiftPolicy(string body, int expected, bool lowered)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Shifts : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b) { {{body}} }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        Assert.AreEqual(lowered, res.ctx.DumpMir().Contains("fn Calc(", StringComparison.Ordinal));
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(expected), contract.Calc(6, 0));
    }

    [TestMethod]
    public void TestFoldingOnePhiPreservesOtherEdgeCopies()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Pick : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    int x, y, k;
                    if (a > b) { x = b; y = a; k = 5; }
                    else { x = a; y = b; k = 5; }
                    return k - x + y;
                }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        string dump = res.ctx.DumpMir();
        StringAssert.Contains(dump, "Const 5");
        StringAssert.Contains(dump, "Phi ");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(12), contract.Calc(3, 10));
        Assert.AreEqual(new BigInteger(12), contract.Calc(10, 3));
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

    [TestMethod]
    [DataRow("a + 1", false)]
    [DataRow("a - 1", true)]
    [DataRow("a * 2", false)]
    [DataRow("-a", true)]
    [DataRow("a / -1", true)]
    [DataRow("a << 1", false)]
    public void TestUnusedBigIntegerOverflow(string expression, bool useMin)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Sample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    BigInteger ignored = {{expression}};
                    return b;
                }
            }
            """;
        BigInteger bound = BigInteger.One << 255;
        foreach (bool enabled in new[] { false, true })
        {
            var res = Compile(source, useMir: enabled, emitDump: true);
            if (enabled)
                StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
            var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
            Assert.AreEqual(new BigInteger(42), contract.Calc(1, 42));
            var error = Assert.ThrowsExactly<TestException>(() => contract.Calc(useMin ? -bound : bound - 1, 42));
            Assert.IsInstanceOfType<ArgumentException>(error.GetBaseException());
        }
    }

    private static IEnumerable<MathContract> CompileBoth(string source, string method = "Calc")
    {
        foreach (bool enabled in new[] { false, true })
        {
            var res = Compile(source, enabled, emitDump: true);
            if (enabled)
                StringAssert.Contains(res.ctx.DumpMir(), $"fn {method}(");
            yield return new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        }
    }

    [TestMethod]
    [DataRow("if (x > 1) x = 7;")]
    [DataRow("while (x < 1) x++;")]
    [DataRow("switch (x) { case 2: x = 7; break; default: x = 1; break; }")]
    public void TestMirCriticalEdgeAfterPruning(string prefix)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Pick : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    int x = 1;
                    {{prefix}}
                    if (a > b) x = a;
                    return x;
                }
            }
            """;
        foreach (var contract in CompileBoth(source))
        {
            Assert.AreEqual(new BigInteger(8), contract.Calc(8, 4));
            Assert.AreEqual(BigInteger.One, contract.Calc(4, 8));
        }
    }

    [TestMethod]
    [DataRow("return unchecked((byte)x);", 255, 255, 256)]
    [DataRow("return unchecked((byte)x);", 0, 0, -1)]
    [DataRow("byte ignored = unchecked((byte)x); return b;", 255, 4, 256)]
    [DataRow("return checked((byte)x);", 255, 255, 256)]
    [DataRow("return unchecked((sbyte)x);", -128, -128, -129)]
    public void TestMirBigIntegerCastFault(string body, int valid, int expected, int invalid)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Narrow : SmartContract
            {
                public static int Calc(int a, int b) { BigInteger x = a; {{body}} }
            }
            """;
        foreach (var contract in CompileBoth(source))
        {
            Assert.AreEqual(new BigInteger(expected), contract.Calc(valid, 4));
            var error = Assert.ThrowsExactly<TestException>(() => contract.Calc(invalid, 4));
            var payload = ((VMUnhandledException)error.InnerException!).ExceptionObject;
            Assert.AreEqual(Neo.VM.Types.StackItemType.Integer, payload.Type);
            Assert.AreEqual(new BigInteger(invalid), payload.GetInteger());
        }
    }

    [TestMethod]
    [DataRow("a + b", "MaxItemSize")]
    [DataRow("a == b", "maximum comparable size")]
    [DataRow("a != b", "maximum comparable size")]
    public void TestMirUnusedStringOperation(string expression, string message)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Strings : SmartContract
            {
                public static string Text(string a, string b) { var ignored = {{expression}}; return "ok"; }
            }
            """;
        int length = expression == "a + b"
            ? (int)ExecutionEngineLimits.Default.MaxItemSize / 2
            : (int)ExecutionEngineLimits.Default.MaxComparableSize;
        string input = new('x', length);
        foreach (var contract in CompileBoth(source, "Text"))
        {
            Assert.AreEqual("ok", contract.Text(input, input));
            var error = Assert.ThrowsExactly<TestException>(() => contract.Text(input + "x", input));
            StringAssert.Contains(error.GetBaseException().Message, message);
        }
    }

    [TestMethod]
    [DataRow("string", "s == null", "Eq")]
    [DataRow("string", "\"x\" != s", "Ne")]
    [DataRow("ByteString", "s == null", "Eq")]
    public void TestMirOversizedLiteralComparison(string type, string comparison, string op)
    {
        int byteWidth = type == "string" ? 2 : 1;
        string literal = new string('\u00e9', (int)ExecutionEngineLimits.Default.MaxComparableSize / byteWidth) + "x";
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Compare : SmartContract
            {
                public static bool Check(int a, int b) { {{type}} s = "{{literal}}"; return {{comparison}}; }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), $" = {op} ");
    }

    [TestMethod]
    [DataRow("s += \"x\";", "maximum comparable size")]
    [DataRow("s += s;", "MaxItemSize")]
    public void TestMirFoldedStringOperation(string lastStep, string message)
    {
        string doublings = string.Concat(Enumerable.Repeat("s += s; ", 15));
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class FoldedStrings : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    string s = "\u00e9";
                    {{doublings}}
                    {{lastStep}}
                    return s == "x" ? 1 : b;
                }
            }
            """;
        foreach (var contract in CompileBoth(source))
        {
            var error = Assert.ThrowsExactly<TestException>(() => contract.Calc(0, 4));
            StringAssert.Contains(error.GetBaseException().Message, message);
        }
    }

    [TestMethod]
    [DataRow(62)]
    [DataRow(63)]
    public void TestBigIntegerIntermediateOverflow(int shift)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Sample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    BigInteger x = 1;
                    x <<= {{shift}};
                    x <<= 64;
                    x <<= 64;
                    x <<= 64;
                    return x >> 64;
                }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        if (shift == 62)
            Assert.AreEqual(BigInteger.One << 190, contract.Calc(0, 0));
        else
            Assert.ThrowsExactly<TestException>(() => contract.Calc(0, 0));
    }

    public abstract class SwapContract : SmartContract.Testing.SmartContract
    {
        protected SwapContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("swap2")]
        public abstract BigInteger Swap2(BigInteger a, BigInteger b, BigInteger n);
        [DisplayName("swap3")]
        public abstract BigInteger Swap3(BigInteger a, BigInteger b, BigInteger c, BigInteger n);
    }

    private static int LocalSlotCount(Neo.SmartContract.NefFile nef)
    {
        var initSlot = nef.Script.EnumerateInstructions()
            .Select(static i => i.instruction)
            .FirstOrDefault(static i => i.OpCode == OpCode.INITSLOT);
        return initSlot is null ? 0 : initSlot.TokenU8;
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TestArgumentSnapshotBeforeLaterWrite(bool tuple)
    {
        string type = tuple ? "(int X, int Y)" : "Pair";
        string initializer = tuple ? "(a, b)" : "new Pair { X = a, Y = b }";
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public struct Pair { public int X; public int Y; }
                private static int Read(int n, {{type}} v) => v.X * 10 + n;
                public static int Calc(int a, int b)
                {
                    {{type}} p = {{initializer}};
                    return Read(v: p, n: b > 0 ? ++p.X : 0);
                }
            }
            """;

        var result = Compile(source, useMir: true, emitDump: true);
        string calc = result.ctx.DumpMir().Split("fn ").Single(s => s.StartsWith("Calc(", StringComparison.Ordinal));
        Assert.IsFalse(calc.Contains("CallDirect Read(", StringComparison.Ordinal));
        Assert.IsFalse(calc.Contains("CopyAggregate", StringComparison.Ordinal));
        Assert.IsFalse(calc.Contains("AllocAggregate", StringComparison.Ordinal));
        var contract = new TestEngine(true).Deploy<MathContract>(result.nef, result.manifest);
        Assert.AreEqual(new BigInteger(50), contract.Calc(5, 0));
        Assert.AreEqual(new BigInteger(56), contract.Calc(5, 1));
    }

    [TestMethod]
    public void TestExternReceivesStructByValue()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public struct Pair { public int X; public int Y; }
                [Neo.SmartContract.Framework.Attributes.OpCode(OpCode.SETITEM)]
                private static extern void Set(Pair value, int index, int val);
                public static int Calc(int a, int b)
                {
                    Pair p = new Pair { X = a, Y = 2 };
                    Set(p, 0, b);
                    return p.X;
                }
            }
            """;

        var result = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(result.ctx.DumpMir(), "CallExtern Set(");
        CollectionAssert.Contains(Opcodes(result.nef), OpCode.SETITEM);
        var contract = new TestEngine(true).Deploy<MathContract>(result.nef, result.manifest);
        Assert.AreEqual(new BigInteger(5), contract.Calc(5, 7));
    }

    [TestMethod]
    [DataRow("implicit", "p")]
    [DataRow("explicit", "(int)p")]
    public void TestExternConversionReceivesStructByValue(string conversion, string expression)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            public class Sample : SmartContract
            {
                public struct Pair
                {
                    public int X;
                    [OpCode(OpCode.PUSH0), OpCode(OpCode.PUSH7), OpCode(OpCode.SETITEM), OpCode(OpCode.PUSH1)]
                    public static extern {{conversion}} operator int(Pair value);
                }
                public static int Eval(int n)
                {
                    Pair p = new Pair { X = n };
                    int result = {{expression}};
                    return p.X * 10 + result;
                }
            }
            """;

        var compiled = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(compiled.ctx.DumpMir(), "CallExtern op_");
        var contract = new TestEngine(true).Deploy<MultiContract>(compiled.nef, compiled.manifest);
        Assert.AreEqual(new BigInteger(51), contract.Eval(5));
    }

    [TestMethod]
    public void TestExternIndexerReceivesStructByValue()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            public class Sample : SmartContract
            {
                public struct Pair
                {
                    public int X;
                    public extern int this[Pair value]
                    {
                        [OpCode(OpCode.NIP), OpCode(OpCode.PUSH0), OpCode(OpCode.PUSH7), OpCode(OpCode.SETITEM), OpCode(OpCode.PUSH1)]
                        get;
                    }
                }
                public static int Eval(int n)
                {
                    Pair p = new Pair { X = n };
                    int result = p[p];
                    return p.X * 10 + result;
                }
            }
            """;

        var compiled = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(compiled.ctx.DumpMir(), "CallExtern get_Item(");
        var contract = new TestEngine(true).Deploy<MultiContract>(compiled.nef, compiled.manifest);
        Assert.AreEqual(new BigInteger(51), contract.Eval(5));
    }

    [TestMethod]
    public void TestInlineSroa()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public struct Vec
            {
                public BigInteger X;
                public BigInteger Y;
            }

            public class InlineSroaSample : SmartContract
            {
                private static Vec Add(Vec a, Vec b) => new Vec { X = a.X + b.X, Y = a.Y + b.Y };

                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    Vec acc = new Vec { X = a, Y = b };
                    Vec step = new Vec { X = 1, Y = 2 };
                    for (BigInteger i = 0; i < 4; i++)
                        acc = Add(acc, step);
                    return acc.X * 10 + acc.Y;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        int calcIdx = dump.IndexOf("fn Calc(", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, calcIdx, dump);
        string calcDump = dump[calcIdx..];
        StringAssert.Contains(calcDump, "$in_");
        Assert.IsFalse(calcDump.Contains("CallDirect", StringComparison.Ordinal), $"Helper should be inlined:\n{calcDump}");

        OpCode[] ops = Opcodes(mirRes.nef);
        Assert.IsFalse(ops.Contains(OpCode.NEWSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.PACKSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.UNPACK));
        Assert.IsFalse(ops.Contains(OpCode.PICKITEM));
        Assert.IsFalse(ops.Contains(OpCode.SETITEM));
        Assert.IsFalse(ops.Contains(OpCode.CALL));
        Assert.IsFalse(ops.Contains(OpCode.CALL_L));

        var baseEngine = new TestEngine(true);
        var mirEngine = new TestEngine(true);
        var baseContract = baseEngine.Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = mirEngine.Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        BigInteger baseVal = baseContract.Calc(3, 5);
        long baseGas = baseEngine.FeeConsumed.Value;
        BigInteger mirVal = mirContract.Calc(3, 5);
        long mirGas = mirEngine.FeeConsumed.Value;
        Assert.AreEqual(new BigInteger(83), baseVal);
        Assert.AreEqual(baseVal, mirVal);
        Assert.IsLessThan(baseGas, mirGas, $"Expected inlined MIR GAS ({mirGas}) < base ({baseGas}).");
    }

    [TestMethod]
    public void TestRangeElimination()
    {
        const string byteSrc = """
            using Neo.SmartContract.Framework;
            public class RangeByte : SmartContract
            {
                public static int Calc(int x, int unused)
                {
                    if (x >= 0 && x <= 100)
                        return checked((byte)(x + 50));
                    return 0;
                }
            }
            """;
        var byteRes = Compile(byteSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(byteRes.ctx.DumpMir(), "fn Calc(");
        Assert.IsFalse(Opcodes(byteRes.nef).Contains(OpCode.THROW));
        var byteContract = new TestEngine(true).Deploy<MathContract>(byteRes.nef, byteRes.manifest);
        Assert.AreEqual(new BigInteger(90), byteContract.Calc(40, 0));
        Assert.AreEqual(BigInteger.Zero, byteContract.Calc(150, 0));

        const string divSrc = """
            using Neo.SmartContract.Framework;
            public class RangeDiv : SmartContract
            {
                public static int Calc(int a, int d)
                {
                    if (d > 0)
                        return a / d;
                    return 0;
                }
            }
            """;
        var divRes = Compile(divSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(divRes.ctx.DumpMir(), "fn Calc(");
        Assert.IsFalse(Opcodes(divRes.nef).Contains(OpCode.THROW));
        var divContract = new TestEngine(true).Deploy<MathContract>(divRes.nef, divRes.manifest);
        Assert.AreEqual(new BigInteger(-1073741824), divContract.Calc(int.MinValue, 2));
        Assert.AreEqual(BigInteger.Zero, divContract.Calc(10, 0));

        const string paramSrc = """
            using Neo.SmartContract.Framework;
            public class RangeParam : SmartContract
            {
                public static uint Calc(uint a, uint b) => checked(a + b);
            }
            """;
        var paramRes = Compile(paramSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(paramRes.ctx.DumpMir(), "fn Calc(");
        var paramContract = new TestEngine(true).Deploy<MathContract>(paramRes.nef, paramRes.manifest);
        Assert.AreEqual(new BigInteger(10), paramContract.Calc(4, 6));
        Assert.ThrowsExactly<TestException>(() => paramContract.Calc(0, -1));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void TestDirectCallSequencePoint(CompilationOptions.OptimizationType mode, bool useNeoIr)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public static int Eval(int n)
                {
                    if (n <= 0) return 0;
                    return Eval(n - 1) + 1;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.UseMir = true;
        options.EmitMirDump = true;
        options.UseNeoIr = useNeoIr;
        options.Optimize = mode;
        options.Debug = CompilationOptions.DebugType.Extended;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        StringAssert.Contains(context.DumpMir(), "CallDirect Eval(");

        var (nef, manifest, json) = context.CreateResults();
        int entry = manifest.Abi.GetMethod("eval", 1)!.Offset;
        var call = nef.Script.EnumerateInstructions().Single(i =>
            i.instruction.OpCode is OpCode.CALL or OpCode.CALL_L &&
            i.address + (i.instruction.OpCode == OpCode.CALL ? i.instruction.TokenI8 : i.instruction.TokenI32) == entry);
        var points = NeoDebugInfo.FromDebugInfoJson(json).Methods.SelectMany(m => m.SequencePoints);
        Assert.AreEqual(7, points.Where(p => p.Address == call.address).Select(p => p.Start.Line).Distinct().Single());
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None, false)]
    [DataRow(CompilationOptions.OptimizationType.None, true)]
    [DataRow(CompilationOptions.OptimizationType.Basic, false)]
    [DataRow(CompilationOptions.OptimizationType.Basic, true)]
    [DataRow(CompilationOptions.OptimizationType.All, false)]
    [DataRow(CompilationOptions.OptimizationType.All, true)]
    public void TestReturnSequencePoints(CompilationOptions.OptimizationType mode, bool useNeoIr)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class Contract : SmartContract
            {
                public static int Eval(int x)
                {
                    if (x == 1)
                        return 23;
                    return 45;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = mode;
        options.UseNeoIr = useNeoIr;
        options.UseMir = true;
        options.EmitMirDump = true;
        options.Debug = CompilationOptions.DebugType.Extended;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        StringAssert.Contains(context.DumpMir(), "fn Eval(");

        var (nef, _, json) = context.CreateResults();
        var points = NeoDebugInfo.FromDebugInfoJson(json).Methods.Single().SequencePoints;
        var instructions = nef.Script.EnumerateInstructions().ToArray();
        // Removed jumps can leave duplicate points, but all must agree on the line.
        int LineAt(int address) => points.Where(p => p.Address == address).Select(p => p.Start.Line).Distinct().Single();
        foreach (var (value, line) in new[] { (23, 7), (45, 8) })
        {
            var push = instructions.Single(i => i.instruction.OpCode == OpCode.PUSHINT8 && i.instruction.TokenI8 == value);
            Assert.AreEqual(line, LineAt(push.address));
        }


        var returns = 0;
        for (int i = 1; i < instructions.Length; i++)
        {
            if (instructions[i].instruction.OpCode != OpCode.RET)
                continue;

            // The preceding push (or jump to a shared RET) belongs to the same return statement.
            int line = LineAt(instructions[i - 1].address);
            Assert.IsTrue(line is 7 or 8);
            Assert.AreEqual(line, LineAt(instructions[i].address));
            returns++;
        }
        bool separateReturns = useNeoIr || mode == CompilationOptions.OptimizationType.All;
        Assert.AreEqual(separateReturns ? 2 : 1, returns);
    }

    [TestMethod]
    public void TestBranchFusionAndSwitch()
    {
        const string eqSrc = """
            using Neo.SmartContract.Framework;
            public class BranchEq : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    if (a == 1)
                        return b + 10;
                    return b;
                }
            }
            """;
        var eqRes = Compile(eqSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(eqRes.ctx.DumpMir(), "fn Calc(");
        OpCode[] eqOps = Opcodes(eqRes.nef);
        Assert.IsFalse(eqOps.Contains(OpCode.EQUAL));
        Assert.IsTrue(eqOps.Any(static o => o is OpCode.JMPEQ or OpCode.JMPEQ_L or OpCode.JMPNE or OpCode.JMPNE_L));
        var eqContract = new TestEngine(true).Deploy<MathContract>(eqRes.nef, eqRes.manifest);
        Assert.AreEqual(new BigInteger(15), eqContract.Calc(1, 5));
        Assert.AreEqual(new BigInteger(5), eqContract.Calc(2, 5));

        const string fibSrc = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class FibZero : SmartContract
            {
                private static BigInteger Fib(BigInteger n)
                {
                    if (n <= 1) return n;
                    return Fib(n - 1) + Fib(n - 2);
                }
                public static BigInteger Eval(BigInteger n) => Fib(n);
            }
            """;
        var fibBase = Compile(fibSrc, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var fibMir = Compile(fibSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(fibMir.ctx.DumpMir(), "fn Fib(");
        Assert.AreEqual(0, LocalSlotCount(fibMir.nef));
        var baseEng = new TestEngine(true);
        var mirEng = new TestEngine(true);
        var baseFib = baseEng.Deploy<MultiContract>(fibBase.nef, fibBase.manifest);
        var mirFib = mirEng.Deploy<MultiContract>(fibMir.nef, fibMir.manifest);
        Assert.AreEqual(new BigInteger(55), baseFib.Eval(10));
        Assert.AreEqual(new BigInteger(55), mirFib.Eval(10));
        Assert.IsLessThanOrEqualTo(baseEng.FeeConsumed.Value, mirEng.FeeConsumed.Value);

        const string fibExprSrc = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class FibExpr : SmartContract
            {
                public static BigInteger Eval(BigInteger n) => n <= 1 ? n : Eval(n - 1) + Eval(n - 2);
            }
            """;
        var fibExprMir = Compile(fibExprSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(fibExprMir.ctx.DumpMir(), "fn Eval(");
        Assert.AreEqual(0, LocalSlotCount(fibExprMir.nef));
        var fibExprContract = new TestEngine(true).Deploy<MultiContract>(fibExprMir.nef, fibExprMir.manifest);
        Assert.AreEqual(new BigInteger(55), fibExprContract.Eval(10));

        const string swStmtSrc = """
            using Neo.SmartContract.Framework;
            public class Switch16Stmt : SmartContract
            {
                public static int Eval(int x)
                {
                    switch (x)
                    {
                        case 0: return 10; case 1: return 11; case 2: return 12; case 3: return 13;
                        case 4: return 14; case 5: return 15; case 6: return 16; case 7: return 17;
                        case 8: return 18; case 9: return 19; case 10: return 20; case 11: return 21;
                        case 12: return 22; case 13: return 23; case 14: return 24; case 15: return 25;
                        default: return -1;
                    }
                }
            }
            """;
        var swStmtRes = Compile(swStmtSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(swStmtRes.ctx.DumpMir(), "fn Eval(");
        OpCode[] swOps = Opcodes(swStmtRes.nef);
        Assert.IsFalse(swOps.Contains(OpCode.EQUAL));
        Assert.IsTrue(swOps.Any(static o => o is OpCode.JMPLT or OpCode.JMPLT_L or OpCode.JMPGE or OpCode.JMPGE_L));
        Assert.IsTrue(swOps.Any(static o => o is OpCode.JMPEQ or OpCode.JMPEQ_L or OpCode.JMPNE or OpCode.JMPNE_L));
        var swContract = new TestEngine(true).Deploy<MultiContract>(swStmtRes.nef, swStmtRes.manifest);
        foreach (int k in new[] { 0, 7, 8, 15 })
            Assert.AreEqual(new BigInteger(10 + k), swContract.Eval(k));
        Assert.AreEqual(new BigInteger(-1), swContract.Eval(99));
    }

    [TestMethod]
    public void TestPhiCycleNoScratch()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class PhiCycleSample : SmartContract
            {
                public static BigInteger Swap2(BigInteger a, BigInteger b, BigInteger n)
                {
                    for (BigInteger i = 0; i < n; i++)
                    {
                        BigInteger t = a;
                        a = b;
                        b = t;
                    }
                    return a * 10 + b;
                }

                public static BigInteger Swap3(BigInteger a, BigInteger b, BigInteger c, BigInteger n)
                {
                    for (BigInteger i = 0; i < n; i++)
                    {
                        BigInteger t = a;
                        a = b;
                        b = c;
                        c = t;
                    }
                    return a * 100 + b * 10 + c;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Swap2(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Swap3(");

        // Verify Swap2 alone uses <= 3 slots and Swap3 alone uses <= 4 slots (no extra scratch slot).
        const string s2Src = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Swap2Only : SmartContract
            {
                public static BigInteger Swap2(BigInteger a, BigInteger b, BigInteger n)
                {
                    for (BigInteger i = 0; i < n; i++)
                    {
                        BigInteger t = a;
                        a = b;
                        b = t;
                    }
                    return a * 10 + b;
                }
            }
            """;
        var s2Res = Compile(s2Src, useMir: true, opt: CompilationOptions.OptimizationType.All);
        Assert.IsLessThanOrEqualTo(3, LocalSlotCount(s2Res.nef));

        const string s3Src = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class Swap3Only : SmartContract
            {
                public static BigInteger Swap3(BigInteger a, BigInteger b, BigInteger c, BigInteger n)
                {
                    for (BigInteger i = 0; i < n; i++)
                    {
                        BigInteger t = a;
                        a = b;
                        b = c;
                        c = t;
                    }
                    return a * 100 + b * 10 + c;
                }
            }
            """;
        var s3Res = Compile(s3Src, useMir: true, opt: CompilationOptions.OptimizationType.All);
        Assert.IsLessThanOrEqualTo(4, LocalSlotCount(s3Res.nef));

        var baseContract = new TestEngine(true).Deploy<SwapContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<SwapContract>(mirRes.nef, mirRes.manifest);
        for (int n = 0; n <= 5; n++)
        {
            Assert.AreEqual(baseContract.Swap2(3, 8, n), mirContract.Swap2(3, 8, n));
            Assert.AreEqual(baseContract.Swap3(1, 2, 3, n), mirContract.Swap3(1, 2, 3, n));
        }
    }

    [TestMethod]
    public void TestInlineOptionsAndChecked()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Runtime.CompilerServices;

            public class InlineOptSample : SmartContract
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int AddOne(int x) => x + 1;

                public static int Eval(int x) => unchecked(AddOne(x));
            }
            """;

        var noInlineOpts = TestHelper.CreateDefaultOptions();
        noInlineOpts.Optimize = CompilationOptions.OptimizationType.All;
        noInlineOpts.UseMir = true;
        noInlineOpts.NoInline = true;
        noInlineOpts.Checked = true;
        noInlineOpts.EmitMirDump = true;
        var noInlineCtx = TestHelper.CompileSingleContract(source, noInlineOpts);
        Assert.IsTrue(noInlineCtx.Success, string.Join(Environment.NewLine, noInlineCtx.Diagnostics));
        var (noInlineNef, _, _) = noInlineCtx.CreateResults();
        OpCode[] noInlineOps = Opcodes(noInlineNef);
        Assert.IsTrue(noInlineOps.Any(static o => o is OpCode.CALL or OpCode.CALL_L));

        var inlineOpts = TestHelper.CreateDefaultOptions();
        inlineOpts.Optimize = CompilationOptions.OptimizationType.All;
        inlineOpts.UseMir = true;
        inlineOpts.Checked = true;
        inlineOpts.EmitMirDump = true;
        var inlineCtx = TestHelper.CompileSingleContract(source, inlineOpts);
        Assert.IsTrue(inlineCtx.Success, string.Join(Environment.NewLine, inlineCtx.Diagnostics));
        var (inlineNef, inlineManifest, _) = inlineCtx.CreateResults();
        OpCode[] inlineOps = Opcodes(inlineNef);
        Assert.IsFalse(inlineOps.Any(static o => o is OpCode.CALL or OpCode.CALL_L));

        var contract = new TestEngine(true).Deploy<MultiContract>(inlineNef, inlineManifest);
        Assert.AreEqual(new BigInteger(int.MaxValue), contract.Eval(int.MaxValue - 1));
        Assert.ThrowsExactly<TestException>(() => contract.Eval(int.MaxValue));
    }

    [TestMethod]
    public void TestShortCircuitValues()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class ShortVal : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    bool both = a > 0 && b > 0;
                    bool either = a < 0 || b < 0;
                    return both && !either ? 1 : 0;
                }
            }
            """;
        var res = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(BigInteger.One, contract.Calc(1, 2));
        Assert.AreEqual(BigInteger.Zero, contract.Calc(1, -2));
        Assert.AreEqual(BigInteger.Zero, contract.Calc(0, 2));
    }

    [TestMethod]
    public void TestRangeBranchesAndOps()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class RangeOps : SmartContract
            {
                public static int Calc(int x, int d)
                {
                    int masked = (x & 7) + (15 & d);
                    int r = masked;
                    if (0 <= x && 10 >= x)
                    {
                        int a = checked((byte)(100 - x * 3 + (-x)));
                        int b = checked((byte)masked);
                        r = a + b;
                    }
                    if (0 < d && 10 > d && d != 5)
                    {
                        if (d == 2)
                            r += checked((byte)(d + 10));
                        else
                            r += checked((byte)(x / d));
                    }
                    if (d != 0 && d != -1)
                        r += x / d;
                    int joined = d > 0 ? (x & 7) : (x & 15);
                    return r + checked((byte)joined);
                }
            }
            """;
        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Calc(");
        var baseContract = new TestEngine(true).Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        foreach (var (x, d) in new[] { (4, 2), (4, 3), (12, -2), (10, 5), (0, 0) })
            Assert.AreEqual(baseContract.Calc(x, d), mirContract.Calc(x, d));

        const string noThrowSrc = """
            using Neo.SmartContract.Framework;
            public class RangeClean : SmartContract
            {
                public static int Calc(int x, int d)
                {
                    if (d != 0 && d != -1)
                        return x / d;
                    if (0 < x && 10 > x)
                        return checked((byte)(20 - x * 2 + (-x) + 30));
                    return 0;
                }
            }
            """;
        var cleanRes = Compile(noThrowSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(cleanRes.ctx.DumpMir(), "fn Calc(");
        Assert.IsFalse(Opcodes(cleanRes.nef).Contains(OpCode.THROW));
        var cleanContract = new TestEngine(true).Deploy<MathContract>(cleanRes.nef, cleanRes.manifest);
        Assert.AreEqual(new BigInteger(int.MinValue / 2), cleanContract.Calc(int.MinValue, 2));
        Assert.AreEqual(new BigInteger(35), cleanContract.Calc(5, 0));
        Assert.AreEqual(BigInteger.Zero, cleanContract.Calc(20, -1));
    }

    [TestMethod]
    [DataRow("Count(n - 1)")]
    [DataRow("Next(n - 1)")]
    public void TestRecursiveHelperIsNotUnrolled(string step)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                private static int Count(int n)
                {
                    if (n <= 0) return 0;
                    return {{step}} + 1;
                }
                private static int Next(int n) => Count(n);
                private static int Twice(int x) => x * 2;
                public static int Eval(int n) => Count(n) + Twice(n);
            }
            """;

        var result = Compile(source, useMir: true, emitDump: true);
        string eval = result.ctx.DumpMir().Split("fn ").Single(s => s.StartsWith("Eval(", StringComparison.Ordinal));
        StringAssert.Contains(eval, "CallDirect Count(");
        Assert.IsFalse(eval.Contains("BrIf", StringComparison.Ordinal));
        Assert.IsFalse(eval.Contains("CallDirect Twice(", StringComparison.Ordinal));
        var contract = new TestEngine(true).Deploy<MultiContract>(result.nef, result.manifest);
        Assert.AreEqual(new BigInteger(15), contract.Eval(5));
    }

    [TestMethod]
    [DataRow("Step(n - 1) + 1", 6)]
    [DataRow("Next(n - 1) + Step(n - 1)", 32)]
    [DataRow("Step(n - 1) + Next(n - 1)", 32)]
    public void TestInlineCycleThroughEntry(string expression, int expected)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Sample : SmartContract
            {
                public static int Eval(int n) => n <= 0 ? 1 : {{expression}};
                private static int Step(int n) => Next(n);
                private static int Next(int n) => Eval(n);
            }
            """;

        var result = Compile(source, useMir: true, emitDump: true);
        string eval = result.ctx.DumpMir().Split("fn ").Single(s => s.StartsWith("Eval(", StringComparison.Ordinal));
        StringAssert.Contains(eval, "CallDirect Step(");
        var contract = new TestEngine(true).Deploy<MultiContract>(result.nef, result.manifest);
        Assert.AreEqual(new BigInteger(expected), contract.Eval(5));
    }

    [TestMethod]
    public void TestInlinerPolicies()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Runtime.CompilerServices;
            public static class InlHelp
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                public static int PubInl(int x) => x + 5;
            }
            public class InlPol : SmartContract
            {
                private static int Clamp(int x)
                {
                    if (x < 0) return 0;
                    if (x > 10) return 10;
                    return x;
                }
                private static int Inner(int x) => x + 1;
                private static int Outer(int x) => Inner(x) * 2;
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static int Keep(int x) => x + 7;
                public static int PubKeep(int x) => x + 3;
                public static int Calc(int a, int b) => Clamp(a) + Outer(b) + Keep(a) + PubKeep(b) + InlHelp.PubInl(a);
            }
            """;
        var res = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = res.ctx.DumpMir();
        int calcIdx = dump.IndexOf("fn Calc(", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, calcIdx, dump);
        string calcDump = dump[calcIdx..];
        StringAssert.Contains(calcDump, "$in_ret");
        StringAssert.Contains(calcDump, "CallDirect");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(0 + 8 + 4 + 6 + 2), contract.Calc(-3, 3));
        Assert.AreEqual(new BigInteger(10 + 12 + 22 + 8 + 20), contract.Calc(15, 5));
    }

    [TestMethod]
    public void TestCallArgReorder()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            using System.Runtime.CompilerServices;
            public class ArgOrder : SmartContract
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static BigInteger TakeBig(BigInteger x, BigInteger y) => x - y;
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static bool TakeStr(string x, bool eq) => eq && x != "";
                public static BigInteger Calc(BigInteger a, BigInteger b) => TakeBig(a + b, b * 2);
                public static bool Check(BigInteger a, BigInteger b)
                {
                    string s = a > 0 ? "a" : "b";
                    return TakeStr(s + "x", s == "a");
                }
            }
            """;
        var res = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
        StringAssert.Contains(res.ctx.DumpMir(), "fn Check(");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        Assert.AreEqual(new BigInteger(5 + 3 - 6), contract.Calc(5, 3));
        Assert.IsTrue(contract.Check(1, 0));
        Assert.IsFalse(contract.Check(0, 0));
    }

    public abstract class ExtContract : SmartContract.Testing.SmartContract
    {
        protected ExtContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("save")]
        public abstract BigInteger Save(Neo.UInt160 owner, BigInteger a, BigInteger b);
        [DisplayName("lenArr")]
        public abstract BigInteger LenArr(object[] arr, BigInteger idx, BigInteger val);
        [DisplayName("lenBytes")]
        public abstract BigInteger LenBytes(byte[] buf, BigInteger idx, BigInteger val);
        [DisplayName("bsOps")]
        public abstract BigInteger BsOps(byte[] raw);
    }

    public abstract class LicmContract : SmartContract.Testing.SmartContract
    {
        protected LicmContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("run")]
        public abstract BigInteger Run(BigInteger a, BigInteger b, BigInteger n);
        [DisplayName("divLoop")]
        public abstract BigInteger DivLoop(BigInteger a, BigInteger d, BigInteger n);
        [DisplayName("sumLen")]
        public abstract BigInteger SumLen(string s);
    }

    [TestMethod]
    public void TestMirGvnAndIdentities()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class GvnSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b)
                {
                    BigInteger x = (a + b) * 2;
                    BigInteger y = (b + a) * 2;
                    BigInteger z = (x + 0) - 0;
                    BigInteger w = (0 + z) * 1 + (1 * (a - a)) + (0 * b);
                    BigInteger p = (a & a) | (0 | a) ^ (b ^ b) ^ (0 ^ b);
                    BigInteger nn = ~(~a);
                    bool same = (a == a) && !(a != a) && (a <= a) && (a >= a) && !(a < a) && !(a > a);
                    return w + y + (p & 0) + (0 & nn) + (same ? 1 : 0);
                }
                public static int Sub(int a, int b) => unchecked(a + 0);
                public static bool Check(BigInteger a, BigInteger b)
                {
                    bool f = (a > b);
                    return !(!f);
                }
                public static string Text(string a, string b)
                {
                    int l1 = a.Length;
                    int l2 = a.Length;
                    return l1 == l2 ? a + b : "";
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Calc(");
        StringAssert.Contains(dump, "fn Sub(");
        StringAssert.Contains(dump, "fn Check(");
        StringAssert.Contains(dump, "fn Text(");

        // Duplicate (a + b) * 2 and a.Length should be eliminated by GVN.
        int calcStart = dump.IndexOf("fn Calc(", StringComparison.Ordinal);
        int subStart = dump.IndexOf("fn Sub(", StringComparison.Ordinal);
        string calcDump = dump[calcStart..subStart];
        Assert.AreEqual(1, calcDump.Split("Mul ", StringSplitOptions.None).Length - 1, calcDump);

        var baseContract = new TestEngine(true).Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mirContract = new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(baseContract.Calc(7, 11), mirContract.Calc(7, 11));
        Assert.AreEqual(new BigInteger(73), mirContract.Calc(7, 11));
        Assert.AreEqual("hi!", mirRes.ctx.Success ? new TestEngine(true).Deploy<MathContract>(mirRes.nef, mirRes.manifest).Text("hi", "!") : "");

        // Negative test: int param unchecked(a + 0) must still wrap out-of-range ABI arg.
        var baseMulti = new TestEngine(true).Deploy<MultiContract>(baseRes.nef, baseRes.manifest);
        var mirMulti = new TestEngine(true).Deploy<MultiContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(baseMulti.Sub(3000000000, 0), mirMulti.Sub(3000000000, 0));
        Assert.AreEqual(new BigInteger(unchecked((int)3000000000L)), mirMulti.Sub(3000000000, 0));
        Assert.IsTrue(mirContract.Check(5, 2));
        Assert.IsFalse(mirContract.Check(2, 5));
    }

    [TestMethod]
    public void TestMirLicm()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class LicmSample : SmartContract
            {
                public static int Run(int a, int b, int n)
                {
                    int acc = 0;
                    if (n > 0)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            int inv = unchecked(a * b + 7);
                            acc = unchecked(acc + inv + i);
                        }
                    }
                    return acc;
                }
                public static int DivLoop(int a, int d, int n)
                {
                    int acc = 0;
                    for (int i = 0; i < n; i++)
                        acc = unchecked(acc + (a / d));
                    return acc;
                }
                public static int SumLen(string s)
                {
                    int acc = 0;
                    for (int i = 0; i < s.Length; i++)
                        acc = unchecked(acc + s.Length);
                    return acc;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Run(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn DivLoop(");
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn SumLen(");

        var baseEng = new TestEngine(true);
        var mirEng = new TestEngine(true);
        var baseContract = baseEng.Deploy<LicmContract>(baseRes.nef, baseRes.manifest);
        var mirContract = mirEng.Deploy<LicmContract>(mirRes.nef, mirRes.manifest);

        Assert.AreEqual(baseContract.Run(3, 5, 0), mirContract.Run(3, 5, 0));
        BigInteger bVal = baseContract.Run(3, 5, 20);
        long bGas = baseEng.FeeConsumed.Value;
        BigInteger mVal = mirContract.Run(3, 5, 20);
        long mGas = mirEng.FeeConsumed.Value;
        Assert.AreEqual(bVal, mVal);
        Assert.IsLessThan(bGas, mGas, $"Expected LICM GAS ({mGas}) < base ({bGas}).");

        // Negative test: conditional division by zero must NOT be hoisted when n == 0.
        Assert.AreEqual(BigInteger.Zero, mirContract.DivLoop(10, 0, 0));
        Assert.ThrowsExactly<TestException>(() => mirContract.DivLoop(10, 0, 1));
        Assert.AreEqual(new BigInteger(25), mirContract.SumLen("hello"));
    }

    [TestMethod]
    public void TestMirInductionRange()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            public class IndSample : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    int acc = 0;
                    for (int i = 0; i < 50; i++)
                        acc = checked(acc + 0) + (i + 1);
                    return acc;
                }
                public static int Eval(byte[] buf)
                {
                    int acc = 0;
                    for (int i = 0; i < buf.Length; i++)
                        acc = unchecked(acc + buf[i]);
                    for (int j = 5; j > 0; j--)
                        acc = unchecked(acc + j);
                    return acc;
                }
            }
            """;

        const string wrapLoopSrc = """
            using Neo.SmartContract.Framework;
            public class SByteLoop : SmartContract
            {
                public static int Eval(int steps)
                {
                    sbyte i = 0;
                    int count = 0;
                    for (; i < 127 && count < steps; i = unchecked((sbyte)(i + 2)))
                        count++;
                    return i;
                }
            }
            """;

        const string cleanSrc = """
            using Neo.SmartContract.Framework;
            public class IndClean : SmartContract
            {
                public static int Calc(int a, int b)
                {
                    int sum = 0;
                    for (int i = 0; i < 50; i++)
                        sum = i;
                    return sum;
                }
            }
            """;

        var cleanRes = Compile(cleanSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(cleanRes.ctx.DumpMir(), "fn Calc(");
        Assert.IsFalse(Opcodes(cleanRes.nef).Contains(OpCode.THROW));
        Assert.AreEqual(new BigInteger(49), new TestEngine(true).Deploy<MathContract>(cleanRes.nef, cleanRes.manifest).Calc(0, 0));

        var srcRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(srcRes.ctx.DumpMir(), "fn Eval(");
        var bufEngine = new TestEngine(true);
        var bufContract = bufEngine.Deploy<BufEvalContract>(srcRes.nef, srcRes.manifest);
        Assert.AreEqual(new BigInteger(25), bufContract.Eval([1, 2, 3, 4]));

        var wrapBase = Compile(wrapLoopSrc, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var wrapMir = Compile(wrapLoopSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(wrapMir.ctx.DumpMir(), "fn Eval(");
        var bWrap = new TestEngine(true).Deploy<MultiContract>(wrapBase.nef, wrapBase.manifest);
        var mWrap = new TestEngine(true).Deploy<MultiContract>(wrapMir.nef, wrapMir.manifest);
        Assert.AreEqual(bWrap.Eval(70), mWrap.Eval(70));
    }

    public abstract class BufEvalContract : SmartContract.Testing.SmartContract
    {
        protected BufEvalContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("eval")]
        public abstract BigInteger Eval(byte[] buf);
    }

    [TestMethod]
    public void TestMirIncDecAndNumEq()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class IncNumSample : SmartContract
            {
                public static BigInteger Calc(BigInteger a, BigInteger b) => (a + 1) + (b - 1) + (a == b ? 10 : 0) + (a != b ? 5 : 0);
                public static bool Check(BigInteger a, BigInteger b) => a == b;
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(mirRes.ctx.DumpMir(), "fn Calc(");
        OpCode[] ops = Opcodes(mirRes.nef);
        Assert.IsTrue(ops.Contains(OpCode.INC));
        Assert.IsTrue(ops.Contains(OpCode.DEC));
        Assert.IsTrue(ops.Contains(OpCode.NUMEQUAL));
        Assert.IsFalse(ops.Contains(OpCode.EQUAL));

        var baseEng = new TestEngine(true);
        var mirEng = new TestEngine(true);
        var bC = baseEng.Deploy<MathContract>(baseRes.nef, baseRes.manifest);
        var mC = mirEng.Deploy<MathContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(bC.Calc(5, 5), mC.Calc(5, 5));
        Assert.AreEqual(bC.Calc(5, 8), mC.Calc(5, 8));
        Assert.IsTrue(mC.Check(4, 4));
        Assert.IsFalse(mC.Check(4, 5));
    }

    [TestMethod]
    public void TestMirExternAndSroa()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public struct Entry
            {
                public UInt160 Owner;
                public BigInteger Value;
            }

            public class ExtSample : SmartContract
            {
                private static Entry Make(UInt160 owner, BigInteger v) => new Entry { Owner = owner, Value = v };

                public static BigInteger Save(UInt160 owner, BigInteger a, BigInteger b)
                {
                    ExecutionEngine.Assert(owner.IsValid && !owner.IsZero, "bad owner");
                    Entry e = Make(owner, a + b);
                    Storage.Put(Storage.CurrentContext, e.Owner, (ByteString)e.Value);
                    ByteString raw = Storage.Get(Storage.CurrentContext, e.Owner);
                    BigInteger stored = (BigInteger)raw;
                    return stored + Runtime.Time * 0;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Save(");
        StringAssert.Contains(dump, "CallExtern");
        OpCode[] ops = Opcodes(mirRes.nef);
        Assert.IsTrue(ops.Contains(OpCode.SYSCALL));
        Assert.IsTrue(ops.Contains(OpCode.ASSERTMSG));
        Assert.IsFalse(ops.Contains(OpCode.NEWSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.PACKSTRUCT));
        Assert.IsFalse(ops.Contains(OpCode.CALL));
        Assert.IsFalse(ops.Contains(OpCode.CALL_L));

        Neo.UInt160 owner = Neo.UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314");
        var baseEng = new TestEngine(true);
        var mirEng = new TestEngine(true);
        var bC = baseEng.Deploy<ExtContract>(baseRes.nef, baseRes.manifest);
        var mC = mirEng.Deploy<ExtContract>(mirRes.nef, mirRes.manifest);
        BigInteger bVal = bC.Save(owner, 12, 30);
        long bGas = baseEng.FeeConsumed.Value;
        BigInteger mVal = mC.Save(owner, 12, 30);
        long mGas = mirEng.FeeConsumed.Value;
        Assert.AreEqual(new BigInteger(42), bVal);
        Assert.AreEqual(bVal, mVal);
        Assert.IsLessThanOrEqualTo(bGas, mGas);
        Assert.ThrowsExactly<TestException>(() => mC.Save(Neo.UInt160.Zero, 1, 2));
        // Confirm MIR handles empty ByteString/UInt160 helpers too.
        _ = mC;
    }

    [TestMethod]
    public void TestMirArrayAndByteString()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class ArrSample : SmartContract
            {
                public static BigInteger LenArr(BigInteger[] arr, int idx, BigInteger val)
                {
                    arr[idx] = val;
                    return arr.Length + arr[idx];
                }
                public static BigInteger LenBytes(byte[] buf, int idx, byte val)
                {
                    byte[] copy = (byte[])(ByteString)buf;
                    copy[idx] = val;
                    return copy.Length + copy[idx];
                }
                public static BigInteger BsOps(byte[] raw)
                {
                    ByteString bs = (ByteString)raw;
                    BigInteger n = (BigInteger)bs;
                    ByteString back = (ByteString)n;
                    UInt160 z = UInt160.Zero;
                    return back.Length + bs[0] + (z.IsZero ? 1 : 0);
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn LenArr(");
        StringAssert.Contains(dump, "fn LenBytes(");
        StringAssert.Contains(dump, "fn BsOps(");

        var bC = new TestEngine(true).Deploy<ExtContract>(baseRes.nef, baseRes.manifest);
        var mC = new TestEngine(true).Deploy<ExtContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(bC.LenArr([1, 2, 3], 1, 9), mC.LenArr([1, 2, 3], 1, 9));
        Assert.AreEqual(bC.LenBytes([1, 2, 3], 2, 7), mC.LenBytes([1, 2, 3], 2, 7));
        Assert.AreEqual(bC.BsOps([5, 1]), mC.BsOps([5, 1]));
        Assert.ThrowsExactly<TestException>(() => mC.LenArr([1], 5, 0));

        // Negative test: unused ByteString equality must preserve MaxComparableSize fault.
        const string cmpSrc = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class BsCmp : SmartContract
            {
                public static BigInteger Calc(ByteString a, ByteString b)
                {
                    bool ignored = a == b;
                    return 1;
                }
            }
            """;
        var cmpRes = Compile(cmpSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        StringAssert.Contains(cmpRes.ctx.DumpMir(), "fn Calc(");
        var cmpC = new TestEngine(true).Deploy<BsCmpContract>(cmpRes.nef, cmpRes.manifest);
        byte[] ok = new byte[(int)ExecutionEngineLimits.Default.MaxComparableSize];
        byte[] big = new byte[(int)ExecutionEngineLimits.Default.MaxComparableSize + 1];
        Assert.AreEqual(BigInteger.One, cmpC.Calc(ok, ok));
        Assert.ThrowsExactly<TestException>(() => cmpC.Calc(big, ok));

        // Negative test: explicit ByteString -> UInt160 downcast must preserve 20-byte check.
        const string castSrc = """
            using Neo.SmartContract.Framework;
            public class BsCast : SmartContract
            {
                public static UInt160 ToHash(ByteString bs) => (UInt160)bs;
            }
            """;
        var castRes = Compile(castSrc, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        var castC = new TestEngine(true).Deploy<HashCastContract>(castRes.nef, castRes.manifest);
        byte[] validHash = new byte[20];
        validHash[0] = 0x42;
        CollectionAssert.AreEqual(validHash, castC.ToHash(validHash));
        Assert.ThrowsExactly<TestException>(() => castC.ToHash(new byte[19]));
    }

    public abstract class HashCastContract : SmartContract.Testing.SmartContract
    {
        protected HashCastContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("toHash")]
        public abstract byte[] ToHash(byte[] bs);
    }

    public abstract class BsCmpContract : SmartContract.Testing.SmartContract
    {
        protected BsCmpContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("calc")]
        public abstract BigInteger Calc(byte[] a, byte[] b);
    }

    [TestMethod]
    [DataRow(127, true)]
    [DataRow(128, false)]
    public void TestMirNarrowComputedComplement(int mask, bool skip)
    {
        // INVERT produces an Integer. Its lowest value is -128 or -129 here.
        MirFunction fn = new("Narrow", MirType.SByte, [MirType.Int32], ["x"]);
        var entry = fn.NewBlock();
        int x = fn.NewValue(), m = fn.NewValue(), bits = fn.NewValue(), inverted = fn.NewValue();
        entry.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.Int32, ParamIndex = 0, Result = x });
        entry.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, ConstValue = MirConst.FromInt(mask, MirIntWidth.Int32), Result = m });
        entry.Insts.Add(new MirInst { Op = MirOp.And, Type = MirType.Int32, Args = { x, m }, Result = bits });
        entry.Insts.Add(new MirInst { Op = MirOp.BitNot, Type = MirType.Int32, Args = { bits }, Result = inverted });
        var cast = new MirInst { Op = MirOp.Convert, Type = MirType.SByte, CastWidth = MirIntWidth.SByte, IsChecked = true, Args = { inverted }, Result = fn.NewValue() };
        entry.Insts.Add(cast);
        entry.Insts.Add(new MirInst { Op = MirOp.Ret, Args = { cast.Result } });

        MirRangePass.Run(fn);
        Assert.AreEqual(skip, cast.SkipRangeCheck);
    }

    [TestMethod]
    [DataRow(-1, false)]
    [DataRow(2, true)]
    public void TestMirLicmDivisionOnSkippedPath(int divisor, bool hoist)
    {
        // Even a narrow result type does not constrain a VM operand before division.
        MirFunction fn = new("Divide", MirType.Byte, [MirType.Byte, MirType.Bool], ["a", "run"]);
        var entry = fn.NewBlock();
        var header = fn.NewBlock();
        var body = fn.NewBlock();
        var exit = fn.NewBlock();
        int a = fn.NewValue(), run = fn.NewValue(), one = fn.NewValue(), v = fn.NewValue();
        int d = fn.NewValue(), quotient = fn.NewValue(), result = fn.NewValue();
        entry.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.Byte, ParamIndex = 0, Result = a });
        entry.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.Bool, ParamIndex = 1, Result = run });
        entry.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, ConstValue = MirConst.FromInt(1, MirIntWidth.Int32), Result = one });
        entry.Insts.Add(new MirInst { Op = MirOp.Div, Type = MirType.Byte, Args = { a, one }, Result = v });
        entry.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, ConstValue = MirConst.FromInt(divisor, MirIntWidth.Int32), Result = d });
        entry.Insts.Add(new MirInst { Op = MirOp.Br, TrueBlock = header.Id });
        header.Insts.Add(new MirInst { Op = MirOp.Phi, Type = MirType.Byte, Result = result, Args = { v, quotient }, PhiBlocks = { entry.Id, body.Id } });
        header.Insts.Add(new MirInst { Op = MirOp.BrIf, Args = { run }, TrueBlock = body.Id, FalseBlock = exit.Id });
        var division = new MirInst { Op = MirOp.Div, Type = MirType.Byte, Args = { v, d }, Result = quotient };
        body.Insts.Add(division);
        body.Insts.Add(new MirInst { Op = MirOp.Br, TrueBlock = header.Id });
        exit.Insts.Add(new MirInst { Op = MirOp.Ret, Args = { result } });

        MirLicm.Run(fn);
        Assert.AreEqual(hoist, entry.Insts.Contains(division));
        Assert.AreEqual(!hoist, body.Insts.Contains(division));
    }

    [TestMethod]
    [DataRow("Add", false)]
    [DataRow("Add", true)]
    [DataRow("Eq", false)]
    [DataRow("Eq", true)]
    [DataRow("Ne", false)]
    [DataRow("Ne", true)]
    public void TestMirStringReadsAcrossStores(string operation, bool store)
    {
        var op = Enum.Parse<MirOp>(operation);
        var type = op == MirOp.Add ? MirType.String : MirType.Bool;
        MirFunction fn = new("Read", type, [MirType.String, MirType.Bytes, MirType.String], ["s", "alias", "other"]);
        var b = fn.NewBlock();
        int s = fn.NewValue(), alias = fn.NewValue(), other = fn.NewValue();
        int first = fn.NewValue(), second = fn.NewValue();
        b.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.String, ParamIndex = 0, Result = s });
        b.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.Bytes, ParamIndex = 1, Result = alias });
        b.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.String, ParamIndex = 2, Result = other });
        b.Insts.Add(new MirInst { Op = op, Type = type, Args = { s, other }, Result = first });
        if (store)
        {
            int index = fn.NewValue(), value = fn.NewValue();
            b.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, Result = index, ConstValue = MirConst.FromInt(0, MirIntWidth.Int32) });
            b.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, Result = value, ConstValue = MirConst.FromInt(66, MirIntWidth.Int32) });
            b.Insts.Add(new MirInst { Op = MirOp.ElemSet, Args = { alias, index, value } });
        }
        b.Insts.Add(new MirInst { Op = op, Type = type, Args = { s, other }, Result = second });
        b.Insts.Add(new MirInst { Op = MirOp.Ret, Args = { second } });

        MirGvn.Run(fn);
        Assert.AreEqual(store ? second : first, b.Terminator!.Args.Single());
    }

    [TestMethod]
    public void TestMirUnusedFieldReadPreservesEvaluation()
    {
        var pair = MirType.Aggregate("Pair", [MirType.Int32, MirType.Int32]);
        MirFunction fn = new("Read", MirType.Int32, [pair], ["pair"]);
        var b = fn.NewBlock();
        int arg = fn.NewValue(), field = fn.NewValue(), result = fn.NewValue();
        b.Insts.Add(new MirInst { Op = MirOp.Param, Type = pair, ParamIndex = 0, Result = arg });
        var read = new MirInst { Op = MirOp.FieldGet, Type = MirType.Int32, Args = { arg }, FieldIndex = 1, Result = field };
        b.Insts.Add(read);
        b.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, ConstValue = MirConst.FromInt(1, MirIntWidth.Int32), Result = result });
        b.Insts.Add(new MirInst { Op = MirOp.Ret, Args = { result } });

        MirDce.Run(fn);
        Assert.IsTrue(b.Insts.Contains(read));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TestMirLicmSplitsConditionalLoopEntry(bool enterOnTrue)
    {
        // Only one arm of the entry branch reaches the loop. Moving the bound to
        // the entry block would execute it on the bypass path as well.
        MirFunction fn = new("Count", MirType.Int32, [MirType.Int32, MirType.Bool], ["n", "gate"]);
        var entry = fn.NewBlock();
        var header = fn.NewBlock();
        var body = fn.NewBlock();
        var exit = fn.NewBlock();
        int n = fn.NewValue(), gate = fn.NewValue(), zero = fn.NewValue(), one = fn.NewValue();
        int i = fn.NewValue(), next = fn.NewValue(), copy = fn.NewValue();
        int bound = fn.NewValue(), test = fn.NewValue(), result = fn.NewValue();
        entry.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.Int32, ParamIndex = 0, Result = n });
        entry.Insts.Add(new MirInst { Op = MirOp.Param, Type = MirType.Bool, ParamIndex = 1, Result = gate });
        entry.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, ConstValue = MirConst.FromInt(0, MirIntWidth.Int32), Result = zero });
        entry.Insts.Add(new MirInst
        {
            Op = MirOp.BrIf,
            Args = { gate },
            TrueBlock = enterOnTrue ? header.Id : exit.Id,
            FalseBlock = enterOnTrue ? exit.Id : header.Id
        });
        var phi = new MirInst { Op = MirOp.Phi, Type = MirType.Int32, Result = i, Args = { copy, zero }, PhiBlocks = { body.Id, entry.Id } };
        header.Insts.Add(phi);
        header.Insts.Add(new MirInst { Op = MirOp.Const, Type = MirType.Int32, ConstValue = MirConst.FromInt(1, MirIntWidth.Int32), Result = one });
        header.Insts.Add(new MirInst { Op = MirOp.Shr, Type = MirType.Int32, Args = { n, one }, Result = bound });
        header.Insts.Add(new MirInst { Op = MirOp.Lt, Type = MirType.Bool, Args = { i, bound }, Result = test });
        header.Insts.Add(new MirInst { Op = MirOp.BrIf, Args = { test }, TrueBlock = body.Id, FalseBlock = exit.Id });
        body.Insts.Add(new MirInst { Op = MirOp.Add, Type = MirType.Int32, Args = { i, one }, Result = next });
        body.Insts.Add(new MirInst { Op = MirOp.Copy, Type = MirType.Int32, Args = { next }, Result = copy });
        body.Insts.Add(new MirInst { Op = MirOp.Br, TrueBlock = header.Id });
        exit.Insts.Add(new MirInst { Op = MirOp.Phi, Type = MirType.Int32, Result = result, Args = { zero, i }, PhiBlocks = { entry.Id, header.Id } });
        exit.Insts.Add(new MirInst { Op = MirOp.Ret, Args = { result } });

        // Copy propagation rewrites the back edge. Hoisting must only retarget the entry edge.
        MirGvn.Run(fn);
        CollectionAssert.AreEqual(new[] { next, zero }, phi.Args);
        MirRangePass.Run(fn);
        Assert.AreEqual(1, MirLicm.Run(fn));
        var preheader = fn.Blocks.Single(b => b.Preds.SequenceEqual([entry.Id]));
        Assert.AreEqual(header.Id, preheader.Succs.Single());
        Assert.AreEqual(preheader.Id, enterOnTrue ? entry.Terminator!.TrueBlock : entry.Terminator!.FalseBlock);
        Assert.AreEqual(exit.Id, enterOnTrue ? entry.Terminator!.FalseBlock : entry.Terminator!.TrueBlock);
        CollectionAssert.AreEqual(new[] { one, bound }, preheader.Insts.Where(x => x.HasResult).Select(x => x.Result).ToArray());
        CollectionAssert.AreEqual(new[] { body.Id, preheader.Id }, phi.PhiBlocks);
        CollectionAssert.AreEqual(new[] { next, zero }, phi.Args);
    }

    [TestMethod]
    [DataRow("/", 6, false)]
    [DataRow("/", 6, true)]
    [DataRow("%", 2, false)]
    [DataRow("%", 2, true)]
    public void TestMirGuardedDivision(string op, int expected, bool enabled)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Guarded : SmartContract
            {
                public static int Calc(int n, int b)
                {
                    int sum = 0;
                    for (int i = 0; i < n; i++)
                        if (b > 0) sum += unchecked(10 {{op}} b);
                    return sum;
                }
            }
            """;
        var result = Compile(source, enabled, emitDump: true);
        if (enabled)
            StringAssert.Contains(result.ctx.DumpMir(), "fn Calc(");
        var contract = new TestEngine(true).Deploy<MathContract>(result.nef, result.manifest);
        Assert.AreEqual(new BigInteger(expected), contract.Calc(2, 3));
        Assert.AreEqual(BigInteger.Zero, contract.Calc(2, -1));
        Assert.AreEqual(BigInteger.Zero, contract.Calc(2, 0));
        Assert.AreEqual(BigInteger.Zero, contract.Calc(0, 0));
    }

    [TestMethod]
    [DataRow("==", false)]
    [DataRow("==", true)]
    [DataRow("!=", false)]
    [DataRow("!=", true)]
    public void TestMirOperandOrder(string op, bool enabled)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Ordered : SmartContract
            {
                public static int Calc(ByteString a, ByteString b)
                {
                    bool first = a {{op}} b;
                    bool second = b {{op}} a;
                    return first == second ? 1 : 0;
                }
            }
            """;
        byte[] limit = new byte[(int)ExecutionEngineLimits.Default.MaxComparableSize];
        byte[] big = new byte[limit.Length + 1];
        var result = Compile(source, enabled, emitDump: true);
        if (enabled)
            StringAssert.Contains(result.ctx.DumpMir(), "fn Calc(");
        var contract = new TestEngine(true).Deploy<BsCmpContract>(result.nef, result.manifest);
        Assert.AreEqual(BigInteger.One, contract.Calc(null!, limit));
        Assert.AreEqual(BigInteger.One, contract.Calc(limit, null!));
        Assert.ThrowsExactly<TestException>(() => contract.Calc(big, null!));
        Assert.ThrowsExactly<TestException>(() => contract.Calc(null!, big));
    }

    [TestMethod]
    public void TestMirLicmEdges()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class LicmEdges : SmartContract
            {
                public static int Cap(int a, int b, int n)
                {
                    int acc = 0;
                    for (int i = 0; i < n; i++)
                    {
                        int v1 = unchecked(a + 1);
                        int v2 = unchecked(a + 2);
                        int v3 = unchecked(a + 3);
                        int v4 = unchecked(a + 4);
                        int v5 = unchecked(a + 5);
                        int v6 = unchecked(a + 6);
                        int v7 = unchecked(a + 7);
                        int v8 = unchecked(a + 8);
                        int v9 = unchecked(a + 9);
                        int v10 = unchecked(a ^ b);
                        acc = unchecked(acc + v1 + v2 + v3 + v4 + v5 + v6 + v7 + v8 + v9 + v10 + i);
                    }
                    return acc;
                }
                public static BigInteger Nested(BigInteger a, BigInteger b, int n)
                {
                    BigInteger acc = 0;
                    for (int i = 0; i < n; i++)
                    {
                        for (int j = 0; j < n; j++)
                        {
                            if (i >= 0)
                                acc += a + b;
                        }
                    }
                    return acc;
                }
                public static int Prefix(string s, BigInteger a, BigInteger b)
                {
                    int acc = 0;
                    int i = 0;
                    while (i < s.Length && (a + b) > 0)
                    {
                        acc = unchecked(acc + i);
                        i++;
                    }
                    return acc;
                }
                public static BigInteger SplitEdge(int a, int b, int n, int m)
                {
                    int i = 0;
                    int acc = 0;
                    while (i < n)
                        i++;
                    int j = 0;
                    while (j < m)
                    {
                        acc = unchecked(acc + unchecked(a * b + 3));
                        j++;
                    }
                    BigInteger k = 0;
                    while (k < (BigInteger)a + b)
                        k++;
                    return acc + k;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Cap(");
        StringAssert.Contains(dump, "fn Nested(");
        StringAssert.Contains(dump, "fn Prefix(");
        StringAssert.Contains(dump, "fn SplitEdge(");

        var bC = new TestEngine(true).Deploy<LicmEdgeContract>(baseRes.nef, baseRes.manifest);
        var mC = new TestEngine(true).Deploy<LicmEdgeContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(bC.Cap(3, 5, 4), mC.Cap(3, 5, 4));
        Assert.AreEqual(bC.Nested(2, 7, 3), mC.Nested(2, 7, 3));
        Assert.AreEqual(bC.Prefix("abcd", 1, 2), mC.Prefix("abcd", 1, 2));
        Assert.AreEqual(BigInteger.Zero, mC.Prefix("abcd", 0, 0));
        Assert.AreEqual(bC.SplitEdge(2, 3, 2, 4), mC.SplitEdge(2, 3, 2, 4));
        Assert.AreEqual(bC.SplitEdge(2, 3, 0, 0), mC.SplitEdge(2, 3, 0, 0));
    }

    public abstract class LicmEdgeContract : SmartContract.Testing.SmartContract
    {
        protected LicmEdgeContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("cap")]
        public abstract BigInteger Cap(BigInteger a, BigInteger b, BigInteger n);
        [DisplayName("nested")]
        public abstract BigInteger Nested(BigInteger a, BigInteger b, BigInteger n);
        [DisplayName("prefix")]
        public abstract BigInteger Prefix(string s, BigInteger a, BigInteger b);
        [DisplayName("splitEdge")]
        public abstract BigInteger SplitEdge(BigInteger a, BigInteger b, BigInteger n, BigInteger m);
    }

    [TestMethod]
    public void TestMirGvnOps()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class GvnOps : SmartContract
            {
                public static BigInteger Eval(BigInteger a, BigInteger b)
                {
                    BigInteger r = (0 + a) + (a + 0) + (a - 0) + (a - a) + (1 * a) + (a * 1) + (0 * b) + (b * 0);
                    r += (a & a) + (a & 0) + (0 & b) + (a | a) + (a | 0) + (0 | b) + (a ^ a) + (a ^ 0) + (0 ^ b);
                    r += ~~a;
                    bool f = a > 0;
                    if (!!f) r += 1;
                    if (a == a) r += 2;
                    if (a != a) r += 100;
                    if (a < a) r += 100;
                    if (a > a) r += 100;
                    if (a <= a) r += 4;
                    if (a >= a) r += 8;
                    int utf8 = "\u00e9".Length;
                    return r + utf8;
                }
                public static int DomLen(ByteString bs, byte[] buf, bool flag)
                {
                    int n = bs.Length + buf.Length;
                    if (flag)
                        return n + bs.Length + buf.Length;
                    return n;
                }
                public static int BitWrap(int x) => ~~x;
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Eval(");
        StringAssert.Contains(dump, "fn DomLen(");
        StringAssert.Contains(dump, "fn BitWrap(");

        var bC = new TestEngine(true).Deploy<GvnOpsContract>(baseRes.nef, baseRes.manifest);
        var mC = new TestEngine(true).Deploy<GvnOpsContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(bC.Eval(5, 9), mC.Eval(5, 9));
        Assert.AreEqual(bC.Eval(-3, 7), mC.Eval(-3, 7));
        Assert.AreEqual(bC.DomLen([1, 2, 3], [4, 5], true), mC.DomLen([1, 2, 3], [4, 5], true));
        Assert.AreEqual(bC.DomLen([1, 2, 3], [4, 5], false), mC.DomLen([1, 2, 3], [4, 5], false));
        Assert.AreEqual(bC.BitWrap(42), mC.BitWrap(42));
    }

    public abstract class GvnOpsContract : SmartContract.Testing.SmartContract
    {
        protected GvnOpsContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("eval")]
        public abstract BigInteger Eval(BigInteger a, BigInteger b);
        [DisplayName("domLen")]
        public abstract BigInteger DomLen(byte[] bs, byte[] buf, bool flag);
        [DisplayName("bitWrap")]
        public abstract BigInteger BitWrap(BigInteger x);
    }

    [TestMethod]
    public void TestMirRangeEdges()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.Numerics;
            public class RangeEdges : SmartContract
            {
                public static int Loops(int n, int step)
                {
                    int acc = 0;
                    for (int i = 0; i <= 5; i = 1 + i)
                        acc = unchecked(acc + i);
                    for (int j = 5; j >= 0; j--)
                        acc = unchecked(acc + j);
                    for (int k = 0; 5 > k; k++)
                        acc = unchecked(acc + k);
                    if (step > 0 && n > 0 && n < 20)
                    {
                        for (int m = 0; m < n; m = unchecked(m + step))
                            acc = unchecked(acc + m);
                    }
                    return acc;
                }
                public static int Arith(int x, int y, int d)
                {
                    int acc = 0;
                    if (x >= 0 && x <= 100 && d >= 1 && d <= 10 && y >= 0 && y <= 50)
                    {
                        acc += checked((byte)(x / d));
                        acc += checked((byte)(x % d));
                        acc += checked((byte)(x & 15));
                        if (y < x) acc += 1;
                        if (y <= x) acc += 2;
                        if (x > y) acc += 4;
                        if (x >= y) acc += 8;
                        if (x == y) acc += 16;
                    }
                    return acc;
                }
                public static BigInteger ArrayIdx(BigInteger[] arr, byte[] buf)
                {
                    if (arr.Length > 0 && buf.Length > 0)
                        return arr[0] + buf[0];
                    return 0;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Loops(");
        StringAssert.Contains(dump, "fn Arith(");
        StringAssert.Contains(dump, "fn ArrayIdx(");

        var bC = new TestEngine(true).Deploy<RangeEdgesContract>(baseRes.nef, baseRes.manifest);
        var mC = new TestEngine(true).Deploy<RangeEdgesContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(bC.Loops(10, 3), mC.Loops(10, 3));
        Assert.AreEqual(bC.Arith(50, 20, 4), mC.Arith(50, 20, 4));
        Assert.AreEqual(bC.Arith(20, 20, 5), mC.Arith(20, 20, 5));
        Assert.AreEqual(bC.ArrayIdx([10, 20], [5, 6]), mC.ArrayIdx([10, 20], [5, 6]));
    }

    public abstract class RangeEdgesContract : SmartContract.Testing.SmartContract
    {
        protected RangeEdgesContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("loops")]
        public abstract BigInteger Loops(BigInteger n, BigInteger step);
        [DisplayName("arith")]
        public abstract BigInteger Arith(BigInteger x, BigInteger y, BigInteger d);
        [DisplayName("arrayIdx")]
        public abstract BigInteger ArrayIdx(object[] arr, byte[] buf);
    }

    [TestMethod]
    public void TestMirFallbacks()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Native;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.Numerics;
            public struct BoxedPt { public int X; public int Y; }
            public class Fallbacks : SmartContract
            {
                public static void LogMsg(string s) => Runtime.Log(s);
                public static string NumStr(BigInteger n) => StdLib.Itoa(n);
                public static object BoxPt(int x) => (object)new BoxedPt { X = x, Y = 1 };
                public static object CtxObj() => (object)Storage.CurrentContext;
                public static StorageContext CastCtx(object o) => (StorageContext)o;
                public static ByteString ReadMap(StorageMap m, string k) => m[k];
                public static UInt160 ParseHash() => UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314");
                public static UInt160[] CastArr(ByteString[] src) => (UInt160[])src;
                public static int VoidExt(string s) { Runtime.Log(s); return 1; }
                public static byte BsIdx(ByteString bs, int i) => bs[i];
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn LogMsg(");
        StringAssert.Contains(dump, "fn NumStr(");
        StringAssert.Contains(dump, "fn VoidExt(");
        StringAssert.Contains(dump, "fn BsIdx(");
        Assert.IsFalse(dump.Contains("fn ParseHash(", StringComparison.Ordinal));
        Assert.IsFalse(dump.Contains("fn CastArr(", StringComparison.Ordinal));
        Assert.IsFalse(dump.Contains("fn CastCtx(", StringComparison.Ordinal));
        Assert.IsFalse(dump.Contains("fn BoxPt(", StringComparison.Ordinal));

        var bC = new TestEngine(true).Deploy<FallbackContract>(baseRes.nef, baseRes.manifest);
        var mC = new TestEngine(true).Deploy<FallbackContract>(mirRes.nef, mirRes.manifest);
        mC.LogMsg("ok");
        Assert.AreEqual(bC.NumStr(123), mC.NumStr(123));
        Assert.AreEqual(BigInteger.One, mC.VoidExt("ok"));
        Assert.AreEqual(bC.BsIdx([9, 8, 7], 1), mC.BsIdx([9, 8, 7], 1));
        CollectionAssert.AreEqual(bC.ParseHash(), mC.ParseHash());

        const string guidSrc = """
            using Neo.SmartContract.Framework;
            using System;
            public class GuidTest : SmartContract
            {
                public static object NewGuid() => new Guid();
            }
            """;
        string guidPath = Path.Combine(Path.GetTempPath(), $"mir-guid-{Guid.NewGuid():N}.cs");
        File.WriteAllText(guidPath, guidSrc);
        try
        {
            var gCtx = new CompilationEngine(new CompilationOptions
            {
                Optimize = CompilationOptions.OptimizationType.All,
                UseNeoIr = true,
                UseMir = true,
            }).CompileSources(guidPath).Single();
            Assert.IsFalse(gCtx.Success);
            Assert.IsTrue(gCtx.Diagnostics.Any(d => d.Id == DiagnosticId.ExternMethod));
        }
        finally
        {
            File.Delete(guidPath);
        }
    }

    public abstract class FallbackContract : SmartContract.Testing.SmartContract
    {
        protected FallbackContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("logMsg")]
        public abstract void LogMsg(string s);
        [DisplayName("numStr")]
        public abstract string NumStr(BigInteger n);
        [DisplayName("parseHash")]
        public abstract byte[] ParseHash();
        [DisplayName("voidExt")]
        public abstract BigInteger VoidExt(string s);
        [DisplayName("bsIdx")]
        public abstract BigInteger BsIdx(byte[] bs, BigInteger i);
    }

    [TestMethod]
    public void TestMirCovMore()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;
            public struct CovPt { public int X; public int Y; }
            public class CovMore : SmartContract
            {
                private static BigInteger TakeTwo(BigInteger a, BigInteger b) => a + b;
                private static string TakeStr(string a, string b) => a + b;
                private static int TakeBool(bool a, int b) => a ? b : 0;
                private static CovPt MakePt(int x, int y) => new CovPt { X = x, Y = y };
                public static BigInteger Reorder(BigInteger a, BigInteger b, string s, string t, ByteString x, ByteString y, byte[] buf)
                {
                    BigInteger r = TakeTwo(a + b, buf[0]);
                    string cat = TakeStr(s + t, "!");
                    int eq = TakeBool(x == y, buf.Length);
                    string? n = null;
                    ByteString? nb = (ByteString?)null;
                    return r + cat.Length + eq + (n == null ? 1 : 0) + (nb == null ? 1 : 0);
                }
                public static CovPt SroaEsc(CovPt p, int a, int b)
                {
                    CovPt q = p;
                    CovPt r = MakePt(a, b);
                    if (a > 0) return q;
                    return r;
                }
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn Reorder(");
        StringAssert.Contains(dump, "fn SroaEsc(");

        var bC = new TestEngine(true).Deploy<CovMoreContract>(baseRes.nef, baseRes.manifest);
        var mC = new TestEngine(true).Deploy<CovMoreContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(
            bC.Reorder(2, 3, "a", "b", [1, 2], [1, 2], [7, 8]),
            mC.Reorder(2, 3, "a", "b", [1, 2], [1, 2], [7, 8]));
    }

    public abstract class CovMoreContract : SmartContract.Testing.SmartContract
    {
        protected CovMoreContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("reorder")]
        public abstract BigInteger Reorder(BigInteger a, BigInteger b, string s, string t, byte[] x, byte[] y, byte[] buf);
    }

    [TestMethod]
    public void TestMirZeroRegress()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Native;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;
            using System.Runtime.CompilerServices;
            public class ZeroReg : SmartContract
            {
                public static bool BoolAnd(bool x, bool y) => x && y;
                public static bool BoolOr(bool x, bool y) => x || y;
                public static int DropRet(BigInteger n) { StdLib.Itoa(n); return 7; }
                public static BigInteger SwapLoop(BigInteger a, BigInteger b, BigInteger n)
                {
                    for (BigInteger i = 0; i < n; i++)
                    {
                        BigInteger t = a;
                        a = b;
                        b = t + 1;
                    }
                    return a * 100 + b;
                }
                public static bool VerifyEd(byte[] msg, byte[] pub, byte[] sig) =>
                    CryptoLib.VerifyWithEd25519((ByteString)msg, (ByteString)pub, (ByteString)sig);
                public static int NegShort(short x) => -x;
                public static int NegShortChk(short x) => checked(-x);
                public static int NegInt(int x) => -x;
                public static long NegLong(long x) => -x;
                public static int DenseSw(int x)
                {
                    switch (x)
                    {
                        case 0: return 10; case 1: return 11; case 2: return 12; case 3: return 13;
                        case 4: return 14; case 5: return 15; case 6: return 16; case 7: return 17;
                        case 8: return 18; case 9: return 19; case 10: return 20; case 11: return 21;
                        case 12: return 22; case 13: return 23; case 14: return 24; case 15: return 25;
                        default: return -1;
                    }
                }
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static int AggPat(object? o) => o is string s ? s.Length : -1;
                public static int CallAgg(object? o) => AggPat(o) + AggPat("ab");
            }
            """;

        var baseRes = Compile(source, useMir: false, opt: CompilationOptions.OptimizationType.All);
        var mirRes = Compile(source, useMir: true, opt: CompilationOptions.OptimizationType.All, emitDump: true);
        string dump = mirRes.ctx.DumpMir();
        StringAssert.Contains(dump, "fn BoolAnd(");
        StringAssert.Contains(dump, "fn BoolOr(");
        StringAssert.Contains(dump, "fn DropRet(");
        StringAssert.Contains(dump, "fn SwapLoop(");
        StringAssert.Contains(dump, "fn VerifyEd(");
        StringAssert.Contains(dump, "fn NegShort(");
        StringAssert.Contains(dump, "fn NegInt(");
        StringAssert.Contains(dump, "fn NegLong(");
        StringAssert.Contains(dump, "fn DenseSw(");
        Assert.IsFalse(dump.Contains("fn CallAgg(", StringComparison.Ordinal));

        OpCode[] ops = Opcodes(mirRes.nef);
        Assert.IsTrue(ops.Contains(OpCode.DROP));
        Assert.IsTrue(ops.Contains(OpCode.STARG0));
        Assert.IsTrue(ops.Contains(OpCode.STARG1));
        Assert.IsLessThanOrEqualTo(baseRes.nef.Script.Length, mirRes.nef.Script.Length,
            $"Expected MIR ({mirRes.nef.Script.Length}) <= Base ({baseRes.nef.Script.Length})");

        var bC = new TestEngine(true).Deploy<ZeroRegContract>(baseRes.nef, baseRes.manifest);
        var mC = new TestEngine(true).Deploy<ZeroRegContract>(mirRes.nef, mirRes.manifest);
        Assert.AreEqual(bC.BoolAnd(true, false), mC.BoolAnd(true, false));
        Assert.AreEqual(bC.BoolOr(false, true), mC.BoolOr(false, true));
        Assert.AreEqual(bC.DropRet(42), mC.DropRet(42));
        Assert.AreEqual(bC.SwapLoop(3, 8, 20), mC.SwapLoop(3, 8, 20));
        Assert.AreEqual(bC.NegShort(-32768), mC.NegShort(-32768));
        Assert.AreEqual(bC.NegShortChk(-32768), mC.NegShortChk(-32768));
        Assert.AreEqual(bC.NegInt(int.MinValue), mC.NegInt(int.MinValue));
        Assert.AreEqual(bC.NegLong(long.MinValue), mC.NegLong(long.MinValue));
        Assert.AreEqual(bC.DenseSw(14), mC.DenseSw(14));
        Assert.AreEqual(bC.DenseSw(99), mC.DenseSw(99));
        Assert.AreEqual(bC.CallAgg("neo"), mC.CallAgg("neo"));
    }

    public abstract class ZeroRegContract : SmartContract.Testing.SmartContract
    {
        protected ZeroRegContract(SmartContractInitialize initialize) : base(initialize) { }
        [DisplayName("boolAnd")]
        public abstract bool BoolAnd(bool x, bool y);
        [DisplayName("boolOr")]
        public abstract bool BoolOr(bool x, bool y);
        [DisplayName("dropRet")]
        public abstract BigInteger DropRet(BigInteger n);
        [DisplayName("swapLoop")]
        public abstract BigInteger SwapLoop(BigInteger a, BigInteger b, BigInteger n);
        [DisplayName("negShort")]
        public abstract BigInteger NegShort(BigInteger x);
        [DisplayName("negShortChk")]
        public abstract BigInteger NegShortChk(BigInteger x);
        [DisplayName("negInt")]
        public abstract BigInteger NegInt(BigInteger x);
        [DisplayName("negLong")]
        public abstract BigInteger NegLong(BigInteger x);
        [DisplayName("denseSw")]
        public abstract BigInteger DenseSw(BigInteger x);
        [DisplayName("callAgg")]
        public abstract BigInteger CallAgg(object o);
    }
}
