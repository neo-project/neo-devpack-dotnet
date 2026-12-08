// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ArrayReverse.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ArrayReverse
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void TypedArrayReverseReversesInPlace(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int ReverseInts()
                {
                    int[] values = new int[] { 1, 2, 3, 4 };
                    int[] alias = values;
                    Array.Reverse(values);
                    return alias[0] * 1000 + alias[1] * 100 + alias[2] * 10 + alias[3];
                }

                public static int ReverseIntsLength(int n)
                {
                    int[] values = new int[n];
                    for (int i = 0; i < n; i++) values[i] = i + 1;
                    Array.Reverse(values);
                    return n == 0 ? 0 : values[0] * 10 + values[values.Length - 1];
                }

                public static string ReverseStrings()
                {
                    string[] values = new string[] { "a", "b", "c" };
                    Array.Reverse(values);
                    return values[0] + values[1] + values[2];
                }

                public static byte[] ReverseBytes()
                {
                    byte[] values = new byte[] { 1, 2, 3 };
                    byte[] alias = values;
                    Array.Reverse(values);
                    return alias;
                }

                public static int ReverseAsArray()
                {
                    int[] values = new int[] { 1, 2, 3 };
                    Array.Reverse((Array)values);
                    return values[0] * 100 + values[1] * 10 + values[2];
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<ArrayReverseContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(4321), contract.ReverseInts());
        Assert.AreEqual(BigInteger.Zero, contract.ReverseIntsLength(0));
        Assert.AreEqual(new BigInteger(11), contract.ReverseIntsLength(1));
        Assert.AreEqual(new BigInteger(51), contract.ReverseIntsLength(5));
        Assert.AreEqual("cba", contract.ReverseStrings());
        CollectionAssert.AreEqual(new byte[] { 3, 2, 1 }, contract.ReverseBytes());
        Assert.AreEqual(new BigInteger(321), contract.ReverseAsArray());
    }

    public abstract class ArrayReverseContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("reverseInts")] public abstract BigInteger? ReverseInts();
        [DisplayName("reverseIntsLength")] public abstract BigInteger? ReverseIntsLength(BigInteger? n);
        [DisplayName("reverseStrings")] public abstract string? ReverseStrings();
        [DisplayName("reverseBytes")] public abstract byte[]? ReverseBytes();
        [DisplayName("reverseAsArray")] public abstract BigInteger? ReverseAsArray();
    }
}
