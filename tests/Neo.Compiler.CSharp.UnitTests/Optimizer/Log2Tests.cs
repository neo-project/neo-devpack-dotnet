// Copyright (C) 2015-2026 The Neo Project.
//
// Log2Tests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Optimizer;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Level = Neo.Compiler.CompilationOptions.OptimizationType;

namespace Neo.Compiler.CSharp.UnitTests.Optimizer;

[TestClass]
public class Log2Tests
{
    [TestMethod]
    [DataRow(Level.None)]
    [DataRow(Level.Basic)]
    [DataRow(Level.Experimental)]
    [DataRow(Level.All)]
    public void CompilesAndExecutesLog2(Level level)
    {
        (string Expression, int Expected)[] cases =
        [
            ("BitOperations.Log2(0u)", 0), ("int.Log2(1)", 0), ("int.Log2(2)", 1),
            ("int.Log2(3)", 1), ("int.Log2(4)", 2), ("int.Log2(7)", 2), ("int.Log2(8)", 3),
            ("byte.Log2(byte.MaxValue)", 7), ("BigInteger.Log2(256)", 8), ("int.Log2(257)", 8),
            ("BitOperations.Log2(1024u)", 10), ("BitOperations.Log2(ulong.MaxValue)", 63),
            ("sbyte.Log2(sbyte.MaxValue)", 6), ("short.Log2(short.MaxValue)", 14),
            ("ushort.Log2(ushort.MaxValue)", 15), ("int.Log2(int.MaxValue)", 30),
            ("uint.Log2(uint.MaxValue)", 31), ("long.Log2(long.MaxValue)", 62),
            ("ulong.Log2(ulong.MaxValue)", 63), ("int.Log2(K * 2)", 10),
            ("byte.Log2(unchecked((byte)511))", 7), ("byte.Log2(checked((byte)128))", 7),
            ("BigInteger.Log2((BigInteger.One << 254) - 1)", 253),
            ($"BigInteger.Log2(BigInteger.Parse(\"{(BigInteger.One << 255) - 1}\"))", 254),
            ("int.Log2(int.Log2(256))", 3)
        ];
        var methods = cases.Select((c, i) => $"public static BigInteger V{i}() => {c.Expression};");
        string source = $$"""
            using System.Numerics;
            public class Probe : Neo.SmartContract.Framework.SmartContract
            {
                private const int K = 512;
                private static readonly int Field = 256;
                {{string.Join(Environment.NewLine, methods)}}
                public static int FromField() => int.Log2(Field);
                public static int Dynamic(int n) => int.Log2(n);
                public static int Negative() => int.Log2(-1);
                public static BigInteger TooWide() => BigInteger.Log2((BigInteger.One << 255) - 1);
                public static BigInteger ValidMax() => BigInteger.Log2(((BigInteger.One << 254) - 1) * 2 + 1);
                public static int Join(int n) => int.Log2(n > 0 ? 256 : 8);
                public static int Finally(int n)
                {
                    try { n = int.Log2(1024); }
                    finally { n += int.Log2(4); }
                    return n;
                }
                public static int Overflow(int n) => byte.Log2(checked((byte)n));
                public static int Branch(int n) => n > 0 ? int.Log2(8) + int.Log2(4) : int.Log2(n);
                public static int Catch(int n)
                {
                    try { return int.Log2(n); }
                    catch { return int.Log2(64); }
                }
                public static int Effect(int n) => int.Log2(n++) + n;
            }
            """;
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cs");
        try
        {
            File.WriteAllText(path, source);
            var compiler = new CompilationEngine(new CompilationOptions
            {
                Optimize = level,
                Debug = CompilationOptions.DebugType.Extended
            });
            var context = compiler.CompileSources(path).Single();
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var (nef, manifest, debug) = context.CreateResults();
            Assert.AreEqual(NefFile.ComputeChecksum(nef), nef.CheckSum);
            var script = new Script(nef.Script, true);
            bool fold = level.HasFlag(Level.Experimental);
            int Offset(string name) => manifest.Abi.Methods.Single(m => m.Name == name).Offset;
            void Run(string name, int? expected, int? arg = null)
            {
                using ExecutionEngine engine = new();
                engine.LoadScript(script, initialPosition: Offset(name));
                if (arg.HasValue) engine.Push(arg.Value);
                Assert.AreEqual(expected.HasValue ? VMState.HALT : VMState.FAULT, engine.Execute(), name);
                if (!expected.HasValue) return;
                var item = engine.ResultStack.Single();
                Assert.AreEqual(VM.Types.StackItemType.Integer, item.Type, name);
                Assert.AreEqual(new BigInteger(expected.Value), item.GetInteger(), name);
            }

            for (int i = 0; i < cases.Length; i++)
            {
                string name = $"v{i}";
                Run(name, cases[i].Expected);
                if (!fold) continue;
                int offset = Offset(name);
                using ScriptBuilder builder = new();
                builder.EmitPush(new BigInteger(cases[i].Expected)).Emit(OpCode.RET);
                var expected = builder.ToArray();
                Assert.AreSequenceEqual(expected, nef.Script.AsMemory().Slice(offset, expected.Length).ToArray(), cases[i].Expression);
            }
            if (fold)
            {
                Run("fromField", 8);
                Assert.AreEqual(OpCode.PUSH8, script.GetInstruction(Offset("fromField")).OpCode);
                var again = PassManager.OptimizeWithReport(nef, manifest, debug);
                Assert.AreSequenceEqual(nef.Script.AsMemory().ToArray(), again.Nef.Script.AsMemory().ToArray());
            }
            else Assert.AreNotEqual(OpCode.PUSH10, script.GetInstruction(Offset("v10")).OpCode);
            Run("negative", null);
            Run("tooWide", null);
            Run("validMax", 254);
            Run("join", 8, 1);
            Run("join", 3, 0);
            Run("finally", 12, 1);
            Run("dynamic", null, int.MinValue);
            Run("dynamic", 10, 1024);
            Run("overflow", null, 256);
            Run("branch", 5, 1);
            Run("branch", 0, 0);
            Run("catch", 6, -1);
            Run("effect", 12, 8);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
