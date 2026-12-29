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
    [DataRow("int x = 2147483647; int dead = checked(x + 1);", "Overflow")]
    public void TestFoldedOperandsKeepRuntimeExceptions(string body, string message)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Trap : SmartContract
            {
                public static int Calc(int a, int b) { {{body}} return 1; }
            }
            """;
        var res = Compile(source, useMir: true, emitDump: true);
        StringAssert.Contains(res.ctx.DumpMir(), "fn Calc(");
        var contract = new TestEngine(true).Deploy<MathContract>(res.nef, res.manifest);
        var error = Assert.ThrowsExactly<TestException>(() => contract.Calc(0, 0));
        Assert.AreEqual(message, ((VMUnhandledException)error.InnerException!).ExceptionObject.GetString());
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
    [DataRow("s == null", "Eq")]
    [DataRow("\"x\" != s", "Ne")]
    public void TestMirOversizedLiteralComparison(string comparison, string op)
    {
        string literal = new string('\u00e9', (int)ExecutionEngineLimits.Default.MaxComparableSize / 2) + "x";
        string source = $$"""
            using Neo.SmartContract.Framework;
            public class Compare : SmartContract
            {
                public static bool Check(int a, int b) { string s = "{{literal}}"; return {{comparison}}; }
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
}
