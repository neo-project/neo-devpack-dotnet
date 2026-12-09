// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ListPatterns.cs file belongs to the neo project and is free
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
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ListPatterns
{
    // The contract below uses the same arrays and patterns as these .NET helpers.
    private static int[]? Sample(int id) => id switch
    {
        0 => null,
        1 => [],
        2 => [1],
        3 => [1, 4],
        4 => [1, 2, 3],
        5 => [1, 2, 3, 4],
        6 => [1, 7, 9, 4],
        7 => [0, 2],
        8 => [5, 6, 7],
        _ => [9, 8, 7, 6, 5],
    };

    private static int Classify(int id)
    {
        int[]? v = Sample(id);
        int mask = 0;
        if (v is []) mask |= 1;
        if (v is [..]) mask |= 2;
        if (v is [1]) mask |= 4;
        if (v is [1, 2, 3]) mask |= 8;
        if (v is [1, .., 4]) mask |= 16;
        if (v is [_, 2, ..]) mask |= 32;
        if (v is [.., > 5, _]) mask |= 64;
        if (v is [>= 0 and < 5, not 2, .. _]) mask |= 128;
        if (v is not [1, ..]) mask |= 256;
        if (v is [.., 4] or [0, ..]) mask |= 512;
        return mask;
    }

    private static int Capture(int id) => Sample(id) is [int first, .., int last] ? first * 100 + last : -1;

    private static int Shape(int id) => Sample(id) switch
    {
        null => -1,
        [] => 0,
        [_] => 1,
        [1, ..] => 2,
        [.., 7] => 3,
        _ => 4,
    };

    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void ListPatternsMatchDotNet(CompilationOptions.OptimizationType optimization)
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int[]? Sample(int id) => id switch
                {
                    0 => null,
                    1 => new int[0],
                    2 => new[] { 1 },
                    3 => new[] { 1, 4 },
                    4 => new[] { 1, 2, 3 },
                    5 => new[] { 1, 2, 3, 4 },
                    6 => new[] { 1, 7, 9, 4 },
                    7 => new[] { 0, 2 },
                    8 => new[] { 5, 6, 7 },
                    _ => new[] { 9, 8, 7, 6, 5 },
                };

                [DisplayName("classify")]
                public static int Classify(int id)
                {
                    int[]? v = Sample(id);
                    int mask = 0;
                    if (v is []) mask |= 1;
                    if (v is [..]) mask |= 2;
                    if (v is [1]) mask |= 4;
                    if (v is [1, 2, 3]) mask |= 8;
                    if (v is [1, .., 4]) mask |= 16;
                    if (v is [_, 2, ..]) mask |= 32;
                    if (v is [.., > 5, _]) mask |= 64;
                    if (v is [>= 0 and < 5, not 2, .. _]) mask |= 128;
                    if (v is not [1, ..]) mask |= 256;
                    if (v is [.., 4] or [0, ..]) mask |= 512;
                    return mask;
                }

                [DisplayName("capture")]
                public static int Capture(int id)
                {
                    return Sample(id) is [int first, .., int last] ? first * 100 + last : -1;
                }

                [DisplayName("shape")]
                public static int Shape(int id) => Sample(id) switch
                {
                    null => -1,
                    [] => 0,
                    [_] => 1,
                    [1, ..] => 2,
                    [.., 7] => 3,
                    _ => 4,
                };

                [DisplayName("shapeStatement")]
                public static int ShapeStatement(int id)
                {
                    switch (Sample(id))
                    {
                        case [1, .., int x] when x > 3: return x;
                        case [_, _, _]: return 3;
                        default: return 0;
                    }
                }

                [DisplayName("designation")]
                public static int Designation(int id)
                {
                    return Sample(id) is [1, ..] whole ? whole.Length : -1;
                }

                [DisplayName("jagged")]
                public static bool Jagged(bool match)
                {
                    int[][] grid = match
                        ? new[] { new[] { 1, 2 }, new[] { 3 }, new[] { 4, 2 } }
                        : new[] { new[] { 1, 2 }, new[] { 3 }, new[] { 4, 5 } };
                    return grid is [[1, ..], [_], [.., 2]];
                }

                [DisplayName("strings")]
                public static bool Strings(string[] names) => names is ["neo", .., "n3"];

                [DisplayName("bytes")]
                public static bool Bytes(byte[] data) => data is [0x01, _, .., 0xff];
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ListPatternsContract>(context.CreateExecutable(), context.CreateManifest());

        for (int id = 0; id <= 9; id++)
        {
            Assert.AreEqual(Classify(id), (int)contract.Classify(id)!, $"classify({id})");
            Assert.AreEqual(Capture(id), (int)contract.Capture(id)!, $"capture({id})");
            Assert.AreEqual(Shape(id), (int)contract.Shape(id)!, $"shape({id})");
            int[]? sample = Sample(id);
            int expectedStatement = sample switch
            {
                [1, .., int x] when x > 3 => x,
                [_, _, _] => 3,
                _ => 0,
            };
            Assert.AreEqual(expectedStatement, (int)contract.ShapeStatement(id)!, $"shapeStatement({id})");
            Assert.AreEqual(sample is [1, ..] whole ? whole.Length : -1, (int)contract.Designation(id)!, $"designation({id})");
        }

        Assert.IsTrue(contract.Jagged(true));
        Assert.IsFalse(contract.Jagged(false));
        Assert.IsTrue(contract.Strings(["neo", "n3"]));
        Assert.IsTrue(contract.Strings(["neo", "x", "y", "n3"]));
        Assert.IsFalse(contract.Strings(["neo"]));
        Assert.IsFalse(contract.Strings(["n3", "neo"]));
        Assert.IsTrue(contract.Bytes([0x01, 0x00, 0xff]));
        Assert.IsTrue(contract.Bytes([0x01, 0x02, 0x03, 0xff]));
        Assert.IsFalse(contract.Bytes([0x01, 0xff]));
        Assert.IsFalse(contract.Bytes([0x01, 0x02, 0x03, 0xfe]));
    }

    [TestMethod]
    public void UnsupportedListPatternsAreRejected()
    {
        AssertRejected("public static bool M(int[] v) => v is [1, .. var rest] && rest.Length > 0;", "cannot match or capture the slice");
        AssertRejected("public static bool M(string s) => s is ['a', ..];", "only supported on single-dimensional arrays");
    }

    private static void AssertRejected(string member, string expectedMessage)
    {
        var source = $$"""
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                {{member}}
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsFalse(context.Success);
        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString()));
        StringAssert.Contains(diagnostics, expectedMessage);
    }

    public abstract class ListPatternsContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("classify")]
        public abstract BigInteger? Classify(BigInteger? id);

        [DisplayName("capture")]
        public abstract BigInteger? Capture(BigInteger? id);

        [DisplayName("shape")]
        public abstract BigInteger? Shape(BigInteger? id);

        [DisplayName("shapeStatement")]
        public abstract BigInteger? ShapeStatement(BigInteger? id);

        [DisplayName("designation")]
        public abstract BigInteger? Designation(BigInteger? id);

        [DisplayName("jagged")]
        public abstract bool Jagged(bool match);

        [DisplayName("strings")]
        public abstract bool Strings(string[] names);

        [DisplayName("bytes")]
        public abstract bool Bytes(byte[] data);
    }
}
