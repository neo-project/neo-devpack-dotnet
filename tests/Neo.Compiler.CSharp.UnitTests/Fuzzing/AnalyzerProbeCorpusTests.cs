// Copyright (C) 2015-2026 The Neo Project.
//
// AnalyzerProbeCorpusTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit/license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Analyzer;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;

namespace Neo.Compiler.CSharp.UnitTests.Fuzzing;

/// <summary>
/// Runs the complete analyzer suite over the fixed in-CI counterpart of the analyzer fuzz corpus.
/// </summary>
/// <remarks>
/// <para>
/// The compiler fuzz loop only looks at the artifacts of sources that compile; the analyzers run
/// on every source the user saves, including the half-edited one in the IDE, where Roslyn reports
/// an analyzer exception as an <c>AD*</c> diagnostic and silently disables the analyzer for the
/// rest of the file. The fuzz target (<c>neofuzz --analyzer-probe</c>) explores this space at
/// random and out of CI; this test pins the deterministic part of its corpus: complete contracts
/// that exercise different analyzers (including the using alias that crashed
/// <c>LinqUsageAnalyzer</c>), every prefix of them (the user stopped typing) and every deleted
/// brace, parenthesis or semicolon.
/// </para>
/// <para>
/// Besides "no crash", the test pins the two properties the IDE experience depends on: the
/// diagnostics are the same for two compilations of the same input analyzed by the same analyzer
/// instances (no state leaking between compilations), and every diagnostic can be mapped back to the
/// source (an <c>NC</c> id, a location inside the file, a message, no duplicates).
/// </para>
/// </remarks>
[TestClass]
public class AnalyzerProbeCorpusTests
{
    private const int MaxTokenDeletionsPerSource = 40;

    private static readonly Regex DiagnosticIdPattern = new(@"^NC\d{4}$", RegexOptions.Compiled);

    private static readonly string[] StructuralTokens = ["{", "}", "(", ")", ";"];

    private static readonly char[] FirstTokenBreaks = [' ', '\t', '(', '='];

    [TestMethod]
    public void Corpus_DoesNotCrashAnalyzers_AndReportsDeterministicWellFormedDiagnostics()
    {
        ImmutableArray<DiagnosticAnalyzer> analyzers = NeoAnalyzerSuite.Create();
        int variants = 0;
        int diagnostics = 0;

        foreach (string source in Sources)
        {
            // The complete contract comes first: whatever the suite reports for the whole file is
            // the baseline the edits are compared against, and it must satisfy the same rules.
            foreach (string variant in IncompleteEdits(source))
            {
                variants++;
                AnalyzerRun first = Analyze(CreateCompilation(variant), analyzers, variant);
                diagnostics += first.Diagnostics.Length;

                AssertNoCrash(variant, first);
                AssertWellFormed(variant, first.Diagnostics);

                // The same analyzer instances, a fresh compilation: the output must not depend on
                // what the suite analyzed before.
                AnalyzerRun second = Analyze(CreateCompilation(variant), analyzers, variant);
                Assert.IsTrue(Signatures(first.Diagnostics).SequenceEqual(Signatures(second.Diagnostics)),
                    $"The suite reported different diagnostics for two compilations of the same edit:{Environment.NewLine}{variant}");
            }
        }

        Assert.IsTrue(variants > 150, $"The corpus is too small to be meaningful: {variants} variants.");
        Assert.IsTrue(diagnostics > 0, "The corpus never produced an analyzer diagnostic, so the suite was not exercised.");
    }

    /// <summary>
    /// Every prefix of the source ending after a line (the user stopped typing there), every prefix
    /// ending right after the first token of a line (the directive or attribute is still being
    /// typed), then the source with one structural token removed.
    /// </summary>
    private static IEnumerable<string> IncompleteEdits(string source)
    {
        yield return source;

        string[] lines = source.Split('\n');
        int length = 0;
        for (int i = 0; i < lines.Length - 1; i++)
        {
            string line = lines[i];
            int firstTokenStart = line.Length - line.TrimStart().Length;
            int firstTokenEnd = line.IndexOfAny(FirstTokenBreaks, firstTokenStart);
            if (firstTokenEnd > firstTokenStart)
            {
                yield return source[..(length + firstTokenEnd)];
            }

            length += line.Length + 1;
            yield return source[..length];
        }

        foreach (int index in IndicesOf(source, StructuralTokens).Take(MaxTokenDeletionsPerSource))
        {
            yield return source.Remove(index, 1);
        }
    }

    private static IEnumerable<int> IndicesOf(string source, string[] tokens)
    {
        for (int index = 0; index < source.Length; index++)
        {
            if (tokens.Contains(source[index].ToString(), StringComparer.Ordinal))
            {
                yield return index;
            }
        }
    }

    /// <summary>
    /// Builds the compilation the way <c>CompilationEngine.Compile</c> does, so the analyzers see
    /// exactly the same symbols as in a real build.
    /// </summary>
    private static CSharpCompilation CreateCompilation(string source)
    {
        var references = TestHelper.CompilerReferences.Value;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, options: TestHelper.CreateDefaultOptions().GetParseOptions(), path: "ProbeCorpus.cs");
        return CSharpCompilation.Create(
            "ProbeCorpus",
            [tree],
            references.All,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, deterministic: true, nullableContextOptions: NullableContextOptions.Enable));
    }

    /// <summary>
    /// Result of running the suite once on one compilation: the reported diagnostics and the
    /// exceptions the analyzers threw.
    /// </summary>
    private sealed record AnalyzerRun(ImmutableArray<Diagnostic> Diagnostics, IReadOnlyList<Exception> Failures);

    private static AnalyzerRun Analyze(CSharpCompilation compilation, ImmutableArray<DiagnosticAnalyzer> analyzers, string source)
    {
        var failures = new List<Exception>();
        // The exception callback is the reliable witness: Roslyn reports the first exception of an
        // analyzer as an AD* diagnostic and disables it for the rest of the compilation, so an AD*
        // check alone could miss a second analyzer failing on the same file.
        var options = new CompilationWithAnalyzersOptions(new AnalyzerOptions([]),
            (exception, _, _) => { lock (failures) { failures.Add(exception); } },
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false);
        try
        {
            ImmutableArray<Diagnostic> diagnostics = compilation.WithAnalyzers(analyzers, options).GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
            return new AnalyzerRun(diagnostics, failures);
        }
        catch (Exception ex)
        {
            Assert.Fail($"The analyzer driver threw while analyzing:{Environment.NewLine}{source}{Environment.NewLine}{ex}");
            return new AnalyzerRun([], failures);
        }
    }

    private static void AssertNoCrash(string source, AnalyzerRun run)
    {
        foreach (Exception exception in run.Failures)
        {
            Assert.Fail($"An analyzer threw while analyzing:{Environment.NewLine}{source}{Environment.NewLine}{exception}");
        }

        foreach (Diagnostic diagnostic in run.Diagnostics.Where(d => d.Id.StartsWith("AD", StringComparison.Ordinal)))
        {
            Assert.Fail($"An analyzer crashed on:{Environment.NewLine}{source}{Environment.NewLine}{diagnostic.Id}: {diagnostic.GetMessage()}");
        }
    }

    private static void AssertWellFormed(string source, ImmutableArray<Diagnostic> diagnostics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Diagnostic diagnostic in diagnostics)
        {
            if (!DiagnosticIdPattern.IsMatch(diagnostic.Id))
            {
                Assert.Fail($"{diagnostic.Id} is not an NC diagnostic id on:{Environment.NewLine}{source}{Environment.NewLine}{diagnostic.GetMessage()}");
                continue;
            }

            if (!diagnostic.Location.IsInSource)
            {
                Assert.Fail($"{diagnostic.Id} was reported without a source location on:{Environment.NewLine}{source}{Environment.NewLine}{diagnostic.GetMessage()}");
                continue;
            }

            if (diagnostic.Location.SourceSpan.End > diagnostic.Location.SourceTree!.Length)
            {
                Assert.Fail($"{diagnostic.Id} was reported outside the source on:{Environment.NewLine}{source}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(diagnostic.GetMessage()))
            {
                Assert.Fail($"{diagnostic.Id} was reported without a message on:{Environment.NewLine}{source}");
            }

            string key = $"{diagnostic.Id}|{diagnostic.Location.SourceSpan.Start}|{diagnostic.Location.SourceSpan.Length}|{diagnostic.GetMessage()}";
            if (!seen.Add(key))
            {
                Assert.Fail($"{diagnostic.Id} was reported twice on:{Environment.NewLine}{source}{Environment.NewLine}{diagnostic.GetMessage()}");
            }
        }
    }

    private static IEnumerable<string> Signatures(ImmutableArray<Diagnostic> diagnostics) => diagnostics
        .OrderBy(d => d.Location.IsInSource ? d.Location.SourceSpan.Start : -1)
        .ThenBy(d => d.Id, StringComparer.Ordinal)
        .ThenBy(d => d.GetMessage(), StringComparer.Ordinal)
        .Select(d => $"{d.Id}|{d.Severity}|{(d.Location.IsInSource ? d.Location.SourceSpan : default)}|{d.GetMessage()}");

    /// <summary>
    /// Complete contracts that trigger different analyzers, so the edits cut through diagnostics in
    /// the making: standards, storage, events, unsupported types and LINQ.
    /// </summary>
    private static readonly string[] Sources =
    [
        """
        using System;
        using System.Linq;
        using System.Numerics;
        using Buffer = System.Byte[];
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Services;

        namespace Fuzz.Edit
        {
            [SupportedStandards(NepStandard.Nep17)]
            [DisplayName("EditToken")]
            public class EditToken : SmartContract
            {
                public event Action<UInt160, UInt160, BigInteger> OnTransfer;

                private static readonly StorageMap Balances = new(0x01);
                private static readonly BigInteger Total = 100_000;

                public static string Symbol() => "EDIT";
                public static byte Decimals() => 8;
                public static BigInteger TotalSupply() => Total;
                public static BigInteger BalanceOf(UInt160 account) => Balances.GetIntegerOrZero(account);

                public static bool Transfer(UInt160 from, UInt160 to, BigInteger amount)
                {
                    if (amount < 0) return false;
                    if (!Runtime.CheckWitness(from)) return false;
                    if (to.IsZero) return false;
                    Balances.Put(from, Balances.GetIntegerOrZero(from) - amount);
                    Balances.Put(to, Balances.GetIntegerOrZero(to) + amount);
                    OnTransfer(from, to, amount);
                    return true;
                }

                public static int Size(Buffer payload) => payload.Length;
                public static ByteString Hash(Buffer payload) => CryptoLib.Sha256(payload);
                public static int Count(int[] values) => values.Count(v => v > 0);
            }
        }
        """,

        """
        using System;
        using System.Collections.Generic;
        using System.Numerics;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;

        public class EditStorage : SmartContract
        {
            private static readonly List<int> Cache = new();
            private static ulong counter;

            public static void Put(string key, int value)
            {
                var context = Storage.CurrentContext;
                Storage.Put(context, key, value);
                var map = new StorageMap(0x02);
                map.Put(key, value);
                counter++;
                for (int i = 0; i < 3; i++)
                {
                    string report = key + ":" + value + ":" + i;
                    Console.WriteLine(report);
                }
                try
                {
                    switch (value)
                    {
                        case 0: break;
                        case > 10: Cache.Add(value); break;
                        default: throw new Exception("unexpected");
                    }
                }
                catch (ApplicationException) { throw; }
            }

            public static int Get(byte[] key) => (int)Storage.Get(Storage.CurrentContext, key).ToInt();
        }
        """,

        """
        using System;
        using System.Numerics;
        using System.ComponentModel;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Native;
        using Neo.SmartContract.Framework.Services;

        [DisplayName("EditNft")]
        [SupportedStandards("NEP-11")]
        public class EditNft : SmartContract
        {
            [DisplayName("name")]
            public string Name() => "Edit Nft";
            [DisplayName("decimals")]
            public byte Decimals() => 0;
            public BigInteger TotalSupply() => NEO.BalanceOf(Runtime.ExecutingScriptHash) * 1_00000000;

            public static void OnNEP11Payment(UInt160 from, BigInteger amount, object data)
            {
                Runtime.Log("payment " + amount.ToString());
                var owner = (UInt160)data;
                Runtime.CheckWitness(owner);
            }

            public static byte[] Hash(byte[] input)
            {
                unchecked
                {
                    uint hash = 0;
                    foreach (byte b in input) hash = hash * 31 + b;
                    return BitConverter.GetBytes(hash);
                }
            }

            public static bool Parse(string value) => BigInteger.TryParse(value, out BigInteger result) && result > 0;
        }
        """,
    ];
}
