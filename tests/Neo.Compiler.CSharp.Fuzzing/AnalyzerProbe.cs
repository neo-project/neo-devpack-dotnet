// Copyright (C) 2015-2026 The Neo Project.
//
// AnalyzerProbe.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Neo.SmartContract.Analyzer;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;

namespace Neo.Compiler.Fuzzing;

/// <summary>
/// Fuzz target for the Neo analyzer suite (<c>--analyzer-probe</c>).
/// </summary>
/// <remarks>
/// <para>
/// The compiler fuzz loop only looks at the artifacts of sources that compile; the
/// analyzers run on every source the user saves, including the half-edited one in
/// the IDE. This probe feeds the suite with generated, mutated, deliberately
/// incomplete and hand-written hostile sources and checks the three properties the
/// IDE experience depends on:
/// </para>
/// <list type="bullet">
/// <item><description>no analyzer crashes (no exception, no Roslyn <c>AD*</c> "analyzer threw an exception" diagnostic);</description></item>
/// <item><description>the output is deterministic: identical for a fresh compilation, for a
/// sequential run instead of the concurrent one, and for the same source analyzed again after
/// other sources with the same analyzer instances (no state leaking between compilations);</description></item>
/// <item><description>every reported diagnostic is well formed: an <c>NC</c> id, a location inside the
/// analyzed source, a message, and no duplicate (id, location, message) triples.</description></item>
/// </list>
/// </remarks>
public static class AnalyzerProbe
{
    /// <summary>Diagnostic ids of the Neo analyzers.</summary>
    private static readonly Regex DiagnosticIdPattern = new(@"^NC\d{4}$", RegexOptions.Compiled);

    /// <summary>Token whose removal produces the kind of incomplete code an editor holds between keystrokes.</summary>
    private const string StructuralTokens = "{};()[]";

    private static readonly char[] LineBreaks = ['\n'];

    public static int Run(int seed, int iterations, string? outputDirectory)
    {
        var random = new Random(seed);
        var generator = new SourceGenerator(seed);
        var mutator = new SourceMutator(seed + 1);
        ImmutableArray<MetadataReference> references = CompilerHarness.CreateReferences();
        // The same instances analyze every source, exactly like CompilationEngine reuses its
        // static suite: an analyzer that keeps state across compilations is visible here.
        ImmutableArray<DiagnosticAnalyzer> analyzers = NeoAnalyzerSuite.Create();
        int familyCount = Enum.GetValues<FeatureFamily>().Length;
        var parseOptions = CompilerHarness.CreateDefaultOptions().GetParseOptions();

        var findings = new Dictionary<string, FuzzFinding>(StringComparer.Ordinal);
        int generatedCount = 0, mutatedCount = 0, incompleteCount = 0, diagnosticsCount = 0;
        var diagnosticsPerId = new SortedDictionary<string, int>(StringComparer.Ordinal);
        string? recheckSource = null;
        AnalyzerRun? recheckResult = null;

        Console.WriteLine("Neo analyzer fuzz target: no crash, deterministic output, well-formed diagnostics");
        Console.WriteLine($"  seed       : {seed}");
        Console.WriteLine($"  iterations : {iterations}");
        Console.WriteLine($"  analyzers  : {analyzers.Length}");
        Console.WriteLine();

        for (int i = 0; i < iterations; i++)
        {
            string source;
            if (i < HostileSources.Length)
            {
                source = HostileSources[i];
            }
            else
            {
                source = generator.GenerateForFeature((FeatureFamily)random.Next(familyCount));
                generatedCount++;
                if (random.Next(2) == 0)
                {
                    source = mutator.Mutate(source);
                    mutatedCount++;
                }
            }

            if (random.Next(3) == 0)
            {
                source = ApplyIncompleteEdit(random, source);
                incompleteCount++;
            }

            AnalyzerRun first = Analyze(CreateCompilation(source, references, parseOptions), analyzers);
            diagnosticsCount += first.Diagnostics.Length;
            foreach (string id in first.Diagnostics.Select(d => d.Id))
            {
                diagnosticsPerId[id] = diagnosticsPerId.GetValueOrDefault(id) + 1;
            }

            void Report(FuzzOutcome outcome, string detail, Exception? exception = null) =>
                AddFinding(findings, new FuzzFinding(outcome, source, detail,
                    exception is null ? null : $"{exception.GetType().FullName}: {exception.Message}",
                    exception?.ToString()));

            CheckCrash(first, Report);
            CheckWellFormed(first, Report);

            // Deterministic on a fresh compilation, with the same (concurrent) execution mode.
            AnalyzerRun second = Analyze(CreateCompilation(source, references, parseOptions), analyzers);
            if (!first.HasSameDiagnostics(second))
            {
                Report(FuzzOutcome.NonDeterministic,
                    $"Two consecutive runs of the suite produced different diagnostics:{DescribeDifference(first, second)}");
            }

            // Deterministic when analyzers run one at a time instead of concurrently.
            AnalyzerRun sequential = Analyze(CreateCompilation(source, references, parseOptions), analyzers, concurrent: false);
            if (!first.HasSameDiagnostics(sequential))
            {
                Report(FuzzOutcome.NonDeterministic,
                    $"Concurrent and sequential analysis produced different diagnostics:{DescribeDifference(first, sequential)}");
            }

            // Deterministic when the same source is analyzed again after another source went
            // through the same analyzer instances (state leaking across compilations).
            if (recheckSource is not null && recheckResult is not null && recheckSource != source)
            {
                AnalyzerRun again = Analyze(CreateCompilation(recheckSource, references, parseOptions), analyzers);
                if (!recheckResult.HasSameDiagnostics(again))
                {
                    AddFinding(findings, new FuzzFinding(FuzzOutcome.NonDeterministic, recheckSource,
                        $"Diagnostics changed when the source was analyzed again after another compilation:{DescribeDifference(recheckResult, again)}"));
                }
            }

            if (i % 3 == 0)
            {
                recheckSource = source;
                recheckResult = first;
            }

            if ((i + 1) % 25 == 0 || i + 1 == iterations)
            {
                Console.WriteLine($"[{i + 1,6} it] generated={generatedCount,5} mutated={mutatedCount,5} incomplete={incompleteCount,5} " +
                                  $"diagnostics={diagnosticsCount,6} findings={findings.Count,3}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Completed {iterations} iterations (generated={generatedCount}, mutated={mutatedCount}, incomplete={incompleteCount}).");
        Console.WriteLine($"Analyzer diagnostics reported: {diagnosticsCount} across {diagnosticsPerId.Count} ids" +
            (diagnosticsPerId.Count == 0 ? "." : ": " + string.Join(", ", diagnosticsPerId.Select(p => $"{p.Key} x{p.Value}")) + "."));
        Console.WriteLine("(An id count of zero means the generated inputs never reached the analyzers' triggers.)");

        return Program.WriteFindings(findings.Values.ToList(), outputDirectory);
    }

    /// <summary>
    /// Result of running the suite once on one compilation.
    /// </summary>
    private sealed record AnalyzerRun(ImmutableArray<Diagnostic> Diagnostics, List<(DiagnosticAnalyzer? Analyzer, Exception Exception)> Failures)
    {
        public bool HasSameDiagnostics(AnalyzerRun other) =>
            Signatures().SequenceEqual(other.Signatures());

        /// <summary>
        /// Diagnostics in the order the compiler reports them, as comparable strings.
        /// </summary>
        public IEnumerable<string> Signatures() => Diagnostics
            .OrderBy(d => d.Location.SourceTree?.FilePath ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(d => d.Location.IsInSource ? d.Location.SourceSpan.Start : -1)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ThenBy(d => d.GetMessage(), StringComparer.Ordinal)
            .Select(d => $"{d.Id}|{d.Severity}|{(d.Location.IsInSource ? d.Location.SourceSpan : default)}|{d.GetMessage()}");
    }

    /// <summary>
    /// Runs the full suite on the compilation the way <c>CompilationEngine.AnalyzeCompilation</c> does.
    /// </summary>
    private static AnalyzerRun Analyze(CSharpCompilation compilation, ImmutableArray<DiagnosticAnalyzer> analyzers, bool concurrent = true)
    {
        var failures = new List<(DiagnosticAnalyzer?, Exception)>();
        var options = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions([]),
            // Roslyn reports an analyzer exception as an AD* "analyzer threw an exception" diagnostic,
            // which is what nccs surfaces to the user; the callback additionally records the analyzer
            // and the exception itself for the report.
            (exception, analyzer, _) =>
            {
                lock (failures) { failures.Add((analyzer, exception)); }
            },
            concurrentAnalysis: concurrent,
            logAnalyzerExecutionTime: false);

        try
        {
            ImmutableArray<Diagnostic> diagnostics = compilation
                .WithAnalyzers(analyzers, options)
                .GetAnalyzerDiagnosticsAsync()
                .GetAwaiter()
                .GetResult();
            return new AnalyzerRun(diagnostics, failures);
        }
        catch (Exception ex)
        {
            // The driver itself failed before an analyzer could be blamed.
            failures.Add((null, ex));
            return new AnalyzerRun([], failures);
        }
    }

    private static CSharpCompilation CreateCompilation(
        string source, ImmutableArray<MetadataReference> references, CSharpParseOptions parseOptions)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, options: parseOptions, path: "FuzzContract.cs");
        return CSharpCompilation.Create(
            "FuzzContract",
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, deterministic: true, nullableContextOptions: NullableContextOptions.Enable));
    }

    /// <summary>Records a defect found in the source currently being analyzed.</summary>
    private delegate void ReportAction(FuzzOutcome outcome, string detail, Exception? exception = null);

    private static void CheckCrash(AnalyzerRun run, ReportAction report)
    {
        foreach ((DiagnosticAnalyzer? analyzer, Exception exception) in run.Failures)
        {
            report(FuzzOutcome.AnalyzerCrash,
                $"{analyzer?.GetType().FullName ?? "Analyzer driver"} threw {exception.GetType().FullName}: {exception.Message}",
                exception);
        }

        foreach (Diagnostic diagnostic in run.Diagnostics.Where(d => d.Id.StartsWith("AD", StringComparison.Ordinal)))
        {
            report(FuzzOutcome.AnalyzerCrash, $"{diagnostic.Id}: {diagnostic.GetMessage()}");
        }
    }

    private static void CheckWellFormed(AnalyzerRun run, ReportAction report)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Diagnostic diagnostic in run.Diagnostics)
        {
            if (!DiagnosticIdPattern.IsMatch(diagnostic.Id))
            {
                report(FuzzOutcome.InvalidDiagnostic, $"{diagnostic.Id} is not an NC diagnostic id: {diagnostic.GetMessage()}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(diagnostic.GetMessage()))
            {
                report(FuzzOutcome.InvalidDiagnostic, $"{diagnostic.Id} was reported without a message.");
            }

            Location location = diagnostic.Location;
            if (location.Kind != LocationKind.SourceFile || !location.IsInSource)
            {
                report(FuzzOutcome.InvalidDiagnostic, $"{diagnostic.Id} was reported without a source location: {diagnostic.GetMessage()}");
                continue;
            }

            var span = location.SourceSpan;
            if (span.End > location.SourceTree!.Length)
            {
                report(FuzzOutcome.InvalidDiagnostic,
                    $"{diagnostic.Id} was reported at {span}, which is outside the {location.SourceTree.Length} character source.");
                continue;
            }

            string key = $"{diagnostic.Id}|{span.Start}|{span.Length}|{diagnostic.GetMessage()}";
            if (!seen.Add(key))
            {
                report(FuzzOutcome.InvalidDiagnostic, $"{diagnostic.Id} was reported twice at {span}: {diagnostic.GetMessage()}");
            }
        }
    }

    /// <summary>
    /// Describes the first differences between two runs, for the finding detail.
    /// </summary>
    private static string DescribeDifference(AnalyzerRun expected, AnalyzerRun actual)
    {
        string[] expectedSignatures = expected.Signatures().ToArray();
        string[] actualSignatures = actual.Signatures().ToArray();
        var missing = expectedSignatures.Except(actualSignatures).Take(3).Select(s => $"  - {s}");
        var added = actualSignatures.Except(expectedSignatures).Take(3).Select(s => $"  + {s}");
        return Environment.NewLine + string.Join(Environment.NewLine, missing.Concat(added));
    }

    private static void AddFinding(Dictionary<string, FuzzFinding> findings, FuzzFinding finding)
    {
        if (findings.TryGetValue(finding.Signature, out FuzzFinding? existing))
        {
            existing.Occurrences++;
        }
        else
        {
            findings[finding.Signature] = finding;
        }
    }

    /// <summary>
    /// Applies the kind of edit an editor holds between keystrokes: a truncated tail, a deleted
    /// line, a deleted brace or semicolon, a dropped closing brace or a duplicated line.
    /// </summary>
    private static string ApplyIncompleteEdit(Random random, string source)
    {
        if (source.Length == 0)
        {
            return source;
        }

        switch (random.Next(5))
        {
            case 0:
                // The user stopped typing somewhere in the last 70% of the file.
                return source[..(int)(source.Length * (0.3 + random.NextDouble() * 0.7))];
            case 1:
                {
                    string[] lines = source.Split(LineBreaks);
                    lines[random.Next(lines.Length)] = string.Empty;
                    return string.Join('\n', lines);
                }
            case 2:
                {
                    var candidates = new List<int>();
                    for (int index = 0; index < source.Length; index++)
                    {
                        if (StructuralTokens.Contains(source[index]))
                        {
                            candidates.Add(index);
                        }
                    }
                    return candidates.Count == 0 ? source : source.Remove(candidates[random.Next(candidates.Count)], 1);
                }
            case 3:
                {
                    int last = source.LastIndexOf('}');
                    return last < 0 ? source : source.Remove(last, 1);
                }
            default:
                {
                    string[] lines = source.Split(LineBreaks);
                    int line = random.Next(lines.Length);
                    lines[line] = lines[line] + Environment.NewLine + lines[line];
                    return string.Join('\n', lines);
                }
        }
    }

    /// <summary>
    /// Hand-written sources that combine constructs the generated corpus does not produce:
    /// preprocessor directives, unsafe code, pattern matching, generic math, attributes on
    /// every target, unterminated lexemes and files that are not contracts at all.
    /// </summary>
    private static readonly string[] HostileSources =
    [
        // Preprocessor directives, pragma suppressions and conditional code.
        """
        #pragma warning disable NC1001
        #nullable disable warnings
        using System;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;

        namespace Fuzz.Hostile
        {
            public partial class DirectiveContract : SmartContract
            {
        #if DEBUG
                public int DebugOnly() => Storage.GetStorageValue("debug")?.Length ?? 0;
        #else
                public int ReleaseOnly() => 1;
        #endif
                private static readonly byte[] Buffer = new byte[16];

                public static int BufferSize
                {
                    get { return sizeof(byte) * 16; }
                }
            }
        }
        #pragma warning restore NC1001
        """,

        // Unsafe code, pointers, stackalloc and checked contexts.
        """
        using System;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;

        public unsafe class UnsafeContract : SmartContract
        {
            public int PointerMath(int* value) => *value + 1;
            public int DelegatePointer(delegate*<int, int> call) => call(1);
            public int StackAlloc()
            {
                Span<byte> buffer = stackalloc byte[8];
                fixed (byte* pointer = buffer)
                {
                    return pointer[0] + sizeof(long);
                }
            }
            public int CheckedOverflow(int a, int b)
            {
                checked { return a + b; }
            }
            public int UncheckedOverflow(int a, int b)
            {
                unchecked { return a * b + int.MaxValue; }
            }
        }
        """,

        // Iterators, local functions, nested lambdas and try/finally.
        """
        using System;
        using System.Collections.Generic;
        using Neo.SmartContract.Framework;

        public class IteratorContract : SmartContract
        {
            public IEnumerable<int> Range(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        yield return i;
                    }
                    finally
                    {
                        Console.WriteLine(i);
                    }
                }
            }

            public int Nested(int seed)
            {
                static int Local(int x) => x * 2;
                Func<int, Func<int, int>> nested = a => b => Local(a) + b;
                return nested(seed)(Local(seed));
            }
        }
        """,

        // Pattern matching, records, required members and init accessors.
        """
        using System;
        using Neo.SmartContract.Framework;

        public record struct Point(int X, int Y) { public int Z { get; init; } }
        public record class Owner(string Name) { public required UInt160 Address { get; init; } }

        public class PatternContract : SmartContract
        {
            public int Classify(object value)
            {
                return value switch
                {
                    null => 0,
                    int n and > 10 => 1,
                    string { Length: > 0 } s when s.Length < 100 => 2,
                    int[] [var first, ..] => first,
                    Point { X: var x, Y: var y } and var p when p.Z == 0 => x + y,
                    not Point => 3,
                    _ => 4
                };
            }

            public Owner Rename(Owner owner) => owner with { Name = owner.Name + "!" };
            public Point Move(Point point) => point with { X = point.X + 1 };
        }
        """,

        // Static abstract interface members and generic math.
        """
        using System;
        using System.Numerics;
        using Neo.SmartContract.Framework;

        public interface IAccumulator<T> where T : INumber<T>
        {
            static abstract T Zero { get; }
            static abstract T Add(T a, T b);
            abstract T Scale(int factor);
        }

        public class GenericMathContract : SmartContract
        {
            public T Sum<T>(T[] values) where T : IAccumulator<T>
            {
                T total = T.Zero;
                foreach (T value in values)
                {
                    total = T.Add(total, value);
                }
                return total;
            }
        }
        """,

        // Attributes on every possible target.
        """
        using System;
        using System.ComponentModel;
        using System.Runtime.CompilerServices;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Services;

        [assembly: CLSCompliant(false)]
        [module: Debuggable(true)]

        namespace Fuzz.Attributes
        {
            [DisplayName("AttributeContract")]
            public class AttributeContract : SmartContract
            {
                [field: NonSerialized]
                public static int Counter;

                public event EventHandler<int> OnChange;

                [method: MethodImpl(MethodImplOptions.AggressiveOptimization)]
                public int Compute([CallerLineNumber] int line = 0, params object[] rest)
                {
                    OnChange?.Invoke(this, line);
                    return line;
                }

                public int Property
                {
                    [return: MarshalAs(UnmanagedType.I4)]
                    get { return 1; }
                    set { Counter = value; }
                }
            }
        }
        """,

        // Unterminated lexemes: raw strings, block comments and unicode escapes.
        @"using System;
using Neo.SmartContract.Framework;

public class LexicalContract : SmartContract
{
    public string Raw() => """"""
        unterminated raw string
    public string Verbatim() => @""unterminated
    /* unterminated block comment
    public char Escape() => '\u{1F600';
    public string Interpolated() => $""""{Raw()}"";
}",
        // Partial members, extern methods, aliases and file-scoped namespaces.
        """
        global using System.Numerics;
        using Buffer = System.Byte[];
        using static System.Math;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;

        namespace Fuzz.Partial;

        public partial class PartialContract : SmartContract
        {
            public partial int Computed { get; }
            public partial int Computed => Max(1, 2);
            private partial int Hidden();
            private partial int Hidden() => 3;
            public extern int External(int value);
        }

        public class AliasContract : SmartContract
        {
            public int UseAlias(Buffer buffer) => buffer.Length;
            public int UseBigInteger(BigInteger value) => (int)value;
        }
        """,

        // Files that are not contracts: empty, comments only, no SmartContract base, several classes.
        "",
        "// only a comment\n/* and another */",
        """
        using System;
        using System.Linq;
        using System.Numerics;
        using System.Collections.Generic;
        using Neo.SmartContract.Framework;

        public class NotAContract
        {
            public static List<int> Cache { get; } = new();
            public decimal Price { get; set; }
            public double Ratio => 0.5;
            public int Query(int[] values) => values.Where(v => v > 0).Sum();
            public int Task() => System.Threading.Tasks.Task.Run(() => 1).Result;
            public int Float(float f) => (int)f;
            public int Volatile() { volatile int field; field = 1; return field; }
            public int Ref() { int value = 1; ref int r = ref value; r++; return value; }
        }

        public class AlsoNotAContract : NotAContract { }
        """,

        // A NEP-17 declaration whose methods do not match the standard.
        """
        using System;
        using System.Numerics;
        using System.ComponentModel;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Attributes;
        using Neo.SmartContract.Framework.Services;

        namespace Fuzz.Standard
        {
            [SupportedStandards(NepStandard.Nep17)]
            [DisplayName("BrokenToken")]
            public class BrokenToken : SmartContract
            {
                public static byte[] Balance(UInt160 account) => new byte[16];
                public static bool Transfer(UInt160 from, UInt160 to, BigInteger amount) => true;
                public static BigInteger TotalAmount => BigInteger.One;
                public static string Symbol => "BRK";
                public override string ToString() => nameof(BrokenToken);
            }
        }
        """,

        // Duplicated members, conflicting overloads and recursive initializers.
        """
        using System;
        using System.Numerics;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;

        public class BrokenContract : SmartContract
        {
            private static readonly BigInteger A = B + 1;
            private static readonly BigInteger B = A + 1;
            private static int Counter = Counter + 1;

            public int Dup() => 1;
            public int Dup() => 2;
            public int Dup(int a, int b) => a + b;
            public string Dup(string a) => a;

            public int Loop() => Loop();
            public int Div(int a, int b) => a / b;
            public int Shift(int a) => a << 33 >> -1;
            public int Cast(long a) => (int)(int)(int)a;
            public int NullDeref() => ((string)null!).Length;
        }
        """,

        // Storage, maps, events and native calls with edge-case keys and types.
        """
        using System;
        using System.Numerics;
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Native;
        using Neo.SmartContract.Framework.Services;

        public class StorageContract : SmartContract
        {
            private static readonly StorageMap Map = new(0x00);
            private static readonly StorageMap SamePrefix = new(0);

            public event Action<UInt160, byte[]> OnStore;

            public void Put(byte[] key, object value)
            {
                object stored = value switch
                {
                    int i => i,
                    long l => l,
                    byte[] b => b,
                    UInt160 a => a,
                    null => 0,
                    _ => value.ToString()!
                };
                Storage.Put(Storage.CurrentContext, key, (byte[])stored);
                Map.Put(key, (BigInteger)stored);
                SamePrefix.Put(key, BigInteger.Zero);
                OnStore?.Invoke((UInt160)key, (byte[])stored);
            }

            public BigInteger Gas() => GAS.BalanceOf((UInt160)"0x00") + NEO.Decimals();
            public byte[] Hash() => CryptoLib.Sha256(Map.GetArray(byte.MinValue)) ?? [];
            public byte[] Random() => Runtime.GetRandomArray(-1);
        }
        """,
    ];
}
