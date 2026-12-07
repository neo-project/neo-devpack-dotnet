// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ByRefForwardedInstanceField.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the accompanying
// file LICENSE in the main directory of the repository for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ByRefForwardedInstanceField
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.Numerics;

        public class Contract : SmartContract
        {
            private class Box { public int Value; }

            public static int RefField()
            {
                var box = new Box { Value = 8 };
                OuterRef(ref box.Value);
                return box.Value;
            }

            private static void OuterRef(ref int value) => InnerRef(ref value);
            private static void InnerRef(ref int value) => value = 3;

            public static int OutField()
            {
                var box = new Box { Value = 8 };
                OuterOut(out box.Value);
                return box.Value;
            }

            private static void OuterOut(out int value) => InnerOut(out value);
            private static void InnerOut(out int value) => value = 4;

            public static int RecursiveField()
            {
                var root = new Box { Value = 7 };
                Recurse(ref root.Value, 1);
                return root.Value;
            }

            private static void Recurse(ref int value, int depth)
            {
                value += 10;
                if (depth == 0) { value = 55; return; }
                var child = new Box { Value = 1 };
                Recurse(ref child.Value, depth - 1);
                value += 3;
            }

            public static int RecursiveLocal()
            {
                var root = new Box { Value = 7 };
                int child = RecurseLocal(ref root.Value, 1);
                return root.Value * 1000 + child;
            }

            private static int RecurseLocal(ref int value, int depth)
            {
                value += 10;
                if (depth == 0) { value = 77; return value; }
                int child = 2;
                RecurseLocal(ref child, depth - 1);
                value += 3;
                return child;
            }

            private class NumberBox { public BigInteger Value; }

            public static BigInteger SystemOutField()
            {
                var box = new NumberBox { Value = 999 };
                bool parsed = Parse(out box.Value);
                return parsed ? box.Value : -1;
            }

            private static bool Parse(out BigInteger value)
                => BigInteger.TryParse("123", out value);

            public static int LocalRef()
            {
                int value = 8;
                OuterRef(ref value);
                return value;
            }
        }
        """;

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ForwardedFieldWritesSurviveCallAndRecursion(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(Source, options);
        Assert.IsTrue(context.Success, string.Join(System.Environment.NewLine, context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ByRefContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(3), contract.RefField());
        Assert.AreEqual(new BigInteger(4), contract.OutField());
        Assert.AreEqual(new BigInteger(20), contract.RecursiveField());
        Assert.AreEqual(new BigInteger(20077), contract.RecursiveLocal());
        Assert.AreEqual(new BigInteger(123), contract.SystemOutField());
        Assert.AreEqual(new BigInteger(3), contract.LocalRef());
    }

    public abstract class ByRefContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("refField")] public abstract BigInteger? RefField();
        [DisplayName("outField")] public abstract BigInteger? OutField();
        [DisplayName("recursiveField")] public abstract BigInteger? RecursiveField();
        [DisplayName("recursiveLocal")] public abstract BigInteger? RecursiveLocal();
        [DisplayName("systemOutField")] public abstract BigInteger? SystemOutField();
        [DisplayName("localRef")] public abstract BigInteger? LocalRef();
    }
}
