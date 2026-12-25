// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ArrayRangeDiagnostic.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.CSharp.UnitTests.Syntax;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ArrayRangeDiagnostic
{
    [TestMethod]
    public void UnsupportedRangeReceiver_ShouldReportTheProfileDiagnostic()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Slice()
                {
                    ReadOnlySpan<byte> values = "abcd"u8;
                    return values[1..^1].Length;
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var diagnostic = context.Diagnostics.Single(item => item.Id == "NC2010");

        Assert.IsFalse(context.Success);
        Assert.AreEqual(
            "Range access is not supported for 'System.ReadOnlySpan<byte>'. Use ranges only with one-dimensional array or string receivers.",
            diagnostic.GetMessage());
    }

    [TestMethod]
    public void CustomSliceReturningArray_ShouldReportNC2010()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class Sliceable
            {
                public int Length => 4;
                public int[] Slice(int start, int length) => new int[length];
            }

            public class Contract : SmartContract
            {
                public static int[] Slice(Sliceable values) => values[1..^1];
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var diagnostic = context.Diagnostics.Single(item => item.Id == "NC2010");

        Assert.IsFalse(context.Success);
        Assert.AreEqual(
            "Range access is not supported for 'Sliceable'. Use ranges only with one-dimensional array or string receivers.",
            diagnostic.GetMessage());
    }

    [TestMethod]
    public void ParenthesizedUnsupportedRangeReceiver_ShouldReportNC2010()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int Slice()
                {
                    ReadOnlySpan<byte> values = "abcd"u8;
                    return values[(1..^1)].Length;
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        var diagnostic = context.Diagnostics.Single(item => item.Id == "NC2010");

        Assert.IsFalse(context.Success);
        Assert.AreEqual(
            "Range access is not supported for 'System.ReadOnlySpan<byte>'. Use ranges only with one-dimensional array or string receivers.",
            diagnostic.GetMessage());
    }
}
