// Copyright (C) 2015-2026 The Neo Project.
//
// ArrayRangeUsageAnalyzerUnitTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VerifyCS = Microsoft.CodeAnalysis.CSharp.Testing.MSTest.AnalyzerVerifier<
    Neo.SmartContract.Analyzer.ArrayRangeUsageAnalyzer>;

namespace Neo.SmartContract.Analyzer.UnitTests;

[TestClass]
public class ArrayRangeUsageAnalyzerUnitTests
{
    [TestMethod]
    public async Task UnsupportedRangeReceiver_ShouldReportDiagnostic()
    {
        var test = """
                   using System;

                   class Sliceable
                   {
                       public int Length => 4;
                       public Sliceable Slice(int start, int length) => this;
                   }

                   class Test
                   {
                       ReadOnlySpan<byte> SliceSpan(ReadOnlySpan<byte> values) => values[{|#0:1..^1|}];
                       ReadOnlySpan<byte> SliceParenthesizedSpan(ReadOnlySpan<byte> values) => values[({|#3:1..^1|})];
                       Sliceable SliceCustom(Sliceable values) => values[{|#1:1..^1|}];
                       Sliceable? SliceConditional(Sliceable? values) => values?[{|#2:1..^1|}];
                       Sliceable? SliceConditionalParenthesized(Sliceable? values) => values?[({|#4:1..^1|})];
                   }
                   """;

        var expectedSpan = VerifyCS.Diagnostic(ArrayRangeUsageAnalyzer.DiagnosticId)
            .WithLocation(0)
            .WithArguments("System.ReadOnlySpan<byte>");
        var expectedCustom = VerifyCS.Diagnostic(ArrayRangeUsageAnalyzer.DiagnosticId)
            .WithLocation(1)
            .WithArguments("Sliceable");
        var expectedConditional = VerifyCS.Diagnostic(ArrayRangeUsageAnalyzer.DiagnosticId)
            .WithLocation(2)
            .WithArguments("Sliceable");
        var expectedParenthesizedSpan = VerifyCS.Diagnostic(ArrayRangeUsageAnalyzer.DiagnosticId)
            .WithLocation(3)
            .WithArguments("System.ReadOnlySpan<byte>");
        var expectedConditionalParenthesized = VerifyCS.Diagnostic(ArrayRangeUsageAnalyzer.DiagnosticId)
            .WithLocation(4)
            .WithArguments("Sliceable");

        await VerifyCS.VerifyAnalyzerAsync(
            test,
            expectedSpan,
            expectedParenthesizedSpan,
            expectedCustom,
            expectedConditional,
            expectedConditionalParenthesized);
    }

    [TestMethod]
    public async Task OneDimensionalArrayAndStringRanges_ShouldNotReportDiagnostic()
    {
        var test = """
                   struct Point { public int X; }

                   class Test
                   {
                       byte[] SliceBytes(byte[] values) => values[1..^1];
                       string SliceString(string value) => value[1..^1];
                       int[] SliceInts(int[] values) => values[1..^1];
                       string[] SliceStrings(string[] values) => values[..^1];
                       Point[] SliceStructs(Point[] values) => values[1..];
                       int[][] SliceJagged(int[][] values) => values[..];
                       int[]? SliceConditional(int[]? values) => values?[1..^1];
                       int[] SliceParenthesizedInts(int[] values) => values[(1..^1)];
                       string SliceParenthesizedString(string value) => value[(1..^1)];
                       int[]? SliceConditionalParenthesized(int[]? values) => values?[(1..^1)];
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task UserDefinedRangeIndexer_ShouldNotReportDiagnostic()
    {
        var test = """
                   using System;

                   class RangeContainer
                   {
                       public int this[Range range] => 0;
                   }

                   class Test
                   {
                       int Read(RangeContainer values) => values[1..^1];
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }
}
