// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_InlineLocals.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Json;
using Neo.SmartContract.Testing;
using Neo.VM;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_InlineLocals : DebugAndTestBase<Contract_InlineLocals>
    {
        private static readonly int[] Numbers = [-3, 0, 1, 7];
        private static readonly int[][] Arrays = [[], [5], [1, 2, 3], [-4, 9]];
        private static readonly object?[] Objects = [null, "", "neo", "ab", new BigInteger(5), true];

        // .NET versions of the contract methods.
        private static int Square(int x) => x * x;
        private static int Sum(int[] values) => values.Sum();
        private static int Length(object? o) => o is string s ? s.Length : -1;
        private static int Count(int n) => Math.Max(n, 0);

        [TestMethod]
        public void Plain_Test()
        {
            foreach (int a in Numbers)
                foreach (int b in Numbers)
                    Assert.AreEqual(Square(a) + Square(b), (int)Contract.Plain(a, b)!, $"{a},{b}");
        }

        [TestMethod]
        public void Loop_Test()
        {
            foreach (int[] a in Arrays)
                foreach (int[] b in Arrays)
                    Assert.AreEqual(Sum(a) * 1000 + Sum(b), (int)Contract.Loop(a.Cast<object>().ToList(), b.Cast<object>().ToList())!);
        }

        [TestMethod]
        public void Pattern_Test()
        {
            foreach (object? a in Objects)
                foreach (object? b in Objects)
                    Assert.AreEqual(Length(a) * 10 + Length(b), (int)Contract.Pattern(a, b)!, $"{a},{b}");
        }

        [TestMethod]
        public void Counter_Test()
        {
            foreach (int a in Numbers)
                foreach (int b in Numbers)
                    Assert.AreEqual(Count(a) * 100 + Count(b), (int)Contract.Counter(a, b)!, $"{a},{b}");
        }

        [TestMethod]
        [DataRow(CompilationOptions.OptimizationType.None)]
        [DataRow(CompilationOptions.OptimizationType.Basic)]
        [DataRow(CompilationOptions.OptimizationType.All)]
        public void InlineTwice_CompilesAndExecutes(CompilationOptions.OptimizationType optimization)
        {
            string source = File.ReadAllText(Path.Combine("..", "..", "..", "..", "Neo.Compiler.CSharp.TestContracts", "Contract_InlineLocals.cs"));
            CompilationOptions options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            CompilationContext context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(d => d.ToString())));

            var engine = new TestEngine(true);
            var contract = engine.Deploy<Contract_InlineLocals>(context.CreateExecutable(), context.CreateManifest());
            foreach (int a in Numbers)
            {
                Assert.AreEqual(Square(a) + Square(2), (int)contract.Plain(a, 2)!);
                Assert.AreEqual(Count(a) * 100 + Count(2), (int)contract.Counter(a, 2)!);
            }
            foreach (int[] a in Arrays)
                Assert.AreEqual(Sum(a) * 1000 + Sum([1, 2]), (int)contract.Loop(a.Cast<object>().ToList(), new object[] { 1, 2 }.ToList())!);
            foreach (object? a in Objects)
                Assert.AreEqual(Length(a) * 10 + Length("ab"), (int)contract.Pattern(a, "ab")!);

            // Optimizers may reuse slots, but each debug variable must still fit the method frame.
            var script = (Script)context.CreateExecutable().Script;
            var methods = (JArray)context.CreateDebugInformation()["methods"]!;
            foreach (string name in new[] { "Plain", "Loop", "Pattern", "Counter" })
            {
                var method = methods.OfType<JObject>().Single(m => m["name"]!.GetString().EndsWith("," + name, StringComparison.Ordinal));
                string[] variables = ((JArray)method["variables"]!).Select(v => v!.GetString()).ToArray();
                int[] slots = variables.Select(v => int.Parse(v.Split(',')[2])).ToArray();
                int start = int.Parse(method["range"]!.GetString().Split('-')[0], CultureInfo.InvariantCulture);
                var init = script.GetInstruction(start);
                int count = init.OpCode == OpCode.INITSLOT ? init.Operand.Span[0] : 0;
                Assert.IsTrue(slots.All(index => index >= 0 && index < count), $"{name}: {string.Join(';', variables)}");
                if (optimization == CompilationOptions.OptimizationType.None && context.LastIrOptimizationReport is null)
                    Assert.AreEqual(slots.Length, slots.Distinct().Count(), $"{name}: {string.Join(';', variables)}");
            }
        }
    }
}
