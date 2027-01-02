// Copyright (C) 2015-2027 The Neo Project.
//
// UnitTest_ForwardedCapture.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ForwardedCapture
{
    private static readonly ConcurrentDictionary<(string Helpers, string Factory), string> ForwardedCaptureSourceCache = new();

    private const string SimpleForwardingHelpers = """
        private static int Zero() => 0;
        private static Func<int> Pass(Func<int> f) => f;
        private static Func<int> Block(Func<int> f) { return f; }
        private static Func<int> Relay(Func<int> f) => Pass(f);
        private static Func<int> Alias(Func<int> f) { var copy = f; return Pass(copy); }
        private static Func<int> Reassigned(Func<int> f) { var copy = Zero; copy = f; return copy; }
        private static Func<int> MaybeOverwrite(Func<int> f, bool flag) { var copy = f; if (flag) copy = Zero; return copy; }
        private static Func<int> MaybeSkip(Func<int> f, int count) { var copy = f; for (int i = 0; i < count; i++) copy = Zero; return copy; }
        private static bool Always(Func<int> f) => true;
        private static Func<int> ShortCircuits(Func<int> f, bool flag) { var copy = f; bool unused = flag && Always(copy = Zero); return copy; }
        private static Func<int> ShortCircuitsOr(Func<int> f, bool flag) { var copy = Zero; bool unused = flag || Always(copy = f); return copy; }
        private static Func<int> ReassignedParameter(Func<int> f, bool flag) { if (flag) f = Zero; return f; }
        private static void Use(Func<int> f) { }
        private static Func<int> Caught(Func<int> f) { var copy = f; try { Use(copy); } catch { return copy; } return Zero; }
        private static Func<int> Finally(Func<int> f) { Func<int> copy = Zero; try { Use(copy); } finally { copy = f; } return copy; }
        private static Func<int> CoalesceAssign(Func<int> f) { Func<int> copy = null; copy ??= f; return copy; }
        """;

    private const string RefForwardingHelpers = """
        private static int Zero() => 0;
        private static void Store(out Func<int> g, Func<int> value) { g = value; }
        private static void StoreRef(ref Func<int> g, Func<int> value) { g = value; }
        private static void Keep(ref Func<int> g) { }
        private static Func<int> OutStores(Func<int> f) { Store(out var copy, f); return copy; }
        private static Func<int> RefKeeps(Func<int> f) { var copy = f; Keep(ref copy); return copy; }
        private static Func<int> RefStores(Func<int> f) { var copy = Zero; StoreRef(ref copy, f); return copy; }
        private static Func<int> Deconstructed(Func<int> f) { Func<int> copy, other; (copy, other) = (f, (Func<int>)Zero); return copy; }
        private static Func<int> RefAlias(Func<int> f) { Func<int> copy = Zero; ref Func<int> alias = ref copy; alias = f; return copy; }
        private static Func<int> RefAliasMaybeWrite(Func<int> f, bool flag) { Func<int> copy = Zero; ref Func<int> alias = ref copy; if (flag) alias = f; return copy; }
        private static Func<int> RefAliasReturned(Func<int> f) { ref Func<int> alias = ref f; return alias; }
        private static Func<int> RefAliasChain(Func<int> f) { Func<int> copy = Zero; ref Func<int> first = ref copy; ref Func<int> second = ref first; second = f; return copy; }
        """;

    private const string ContainerForwardingHelpers = """
        private static int Zero() => 0;
        private static Func<int> Pass(Func<int> f) => f;
        private static (Func<int>, int) Pair(Func<int> f) => (f, 0);
        private static Func<int>[] Wrap(Func<int> f) => new[] { f };
        private static Func<int> First(params Func<int>[] fs) => fs[0];
        private static Func<int>? Saved;
        private static Func<int> Stash(Func<int> f) { Saved = f; return Saved; }
        private static Func<int> StashAndZero(Func<int> f) { Saved = f; return Zero; }
        private static Func<int> AfterLocalInvoke(int _) => Zero;
        private static void Out(Func<int> f, out Func<int> r) { r = f; }
        private static void OutRefAlias(Func<int> f, out Func<int> r) { r = Zero; ref Func<int> alias = ref r; alias = f; }
        private static Func<int> OutRelay(Func<int> f) { Out(f, out var r); return r; }
        private static Func<int> OutRefAliasRelay(Func<int> f) { OutRefAlias(f, out var r); return r; }
        public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } }
        public class PropBox { public Func<int>? P { get; set; } public PropBox() { } public PropBox(Func<int> f) { P = f; } }
        private static PropBox MakePropBox(Func<int> f) => new PropBox { P = f };
        public class RelayBase { public virtual Func<int> Pass(Func<int> f) => Zero; }
        public class RelayOverride : RelayBase { public override Func<int> Pass(Func<int> f) => f; }
        private static Func<int> VirtualRelay(Func<int> f) { RelayBase r = new RelayOverride(); return r.Pass(f); }
        public abstract class AbstractRelayBase { public abstract Func<int> Pass(Func<int> f); }
        public class AbstractRelayImpl : AbstractRelayBase { public override Func<int> Pass(Func<int> f) => f; }
        private static Func<int> AbstractRelay(Func<int> f) { AbstractRelayBase r = new AbstractRelayImpl(); return r.Pass(f); }
        """;

    private const string ControlFlowHelpers = """
        private static int Zero() => 0;
        private static Func<int> Pass(Func<int> f) => f;
        private static Func<int> Declared(Func<int> f) { (var copy, var other) = (f, (Func<int>)Zero); return copy; }
        private static Func<int> Deferred(Func<int> f) { var copy = f; Action overwrite = () => copy = Zero; return copy; }
        private static Func<int> Kept(Func<int> f, bool flag) { var copy = f; copy = flag ? Zero : copy; return copy; }
        private static Func<int> Inline(Func<int> f, bool flag) { var copy = f; Func<int> unused = flag ? (copy = Zero) : copy; return copy; }
        private static Func<int> Section(Func<int> f, int n) { var copy = f; switch (n) { case 0: return Zero; default: return copy; } }
        private static Func<int> Coalesce(Func<int> f) => f ?? Zero;
        private static Func<int> Parenthesized(Func<int> f) => (f);
        private static Func<int> Converted(Func<int> f) { object boxed = f; return (Func<int>)boxed; }
        private static Func<int> Select(Func<int> first, Func<int> second) => second;
        private static Func<int> Maybe(Func<int> f, bool flag) => flag ? Zero : f;
        private static Func<int> First(Func<int> f, bool flag) => flag ? f : Zero;
        private static Func<int> Factory() => Zero;
        private static Func<int> Fallback(Func<int> f) => Factory() ?? f;
        private static T Identity<T>(T f) => f;
        """;

    private const string CollectionAndClosureHelpers = """
        private static int Zero() => 0;
        private static Func<int> Pass(Func<int> f) => f;
        private static Func<int> AfterLocalInvoke(int _) => Zero;
        private static (Func<int>, int) Pair(Func<int> f) => (f, 0);
        private static Func<int>? Saved;
        private static Neo.SmartContract.Framework.List<Func<int>>? SavedList;
        private static Neo.SmartContract.Framework.List<Func<int>> WrapList(Func<int> f)
        {
            var list = new Neo.SmartContract.Framework.List<Func<int>>();
            list.Add(f);
            return list;
        }
        private static int StashList(Func<int> f)
        {
            SavedList ??= new Neo.SmartContract.Framework.List<Func<int>>();
            SavedList.Add(f);
            return 0;
        }
        private static Func<int> IndirectRelay(Func<int> f)
        {
            Func<Func<int>, Func<int>> pass = x => x;
            return pass(f);
        }
        private static Func<int> InlineLambdaRelay(Func<int> f) => ((Func<Func<int>, Func<int>>)(x => x))(f);
        private static Func<int> DirectDelegateRelay(Func<int> f)
        {
            Func<Func<int>, Func<int>> relay = Pass;
            return relay(f);
        }
        private static Func<int> LocalFunctionRelay(Func<int> f)
        {
            static Func<int> PassLocal(Func<int> g) => g;
            return PassLocal(f);
        }
        private static Func<int>[] WrapCollectionExpr(Func<int> f) => [f];
        private static Func<int> RefStaticField(Func<int> f) { ref Func<int>? alias = ref Saved; alias = f; return Zero; }
        public class RefBox { public Func<int> F = Zero; public RefBox(Func<int> f) { ref Func<int> alias = ref F; alias = f; } }
        private static Func<int> RefArraySlot(Func<int> f) { var arr = new Func<int>[1]; ref var slot = ref arr[0]; slot = f; return arr[0]; }
        private static Func<int> ConditionalRef(Func<int> f, bool _) { Func<int> a = Zero, b = Zero; ref Func<int> slot = ref a; slot = ref b; slot = f; return b; }
        private static Func<int> LocalClosureRelay(Func<int> f) { Func<int> esc = Zero; Action copy = () => { esc = f; }; copy(); return esc; }
        private static Func<int> TupleReturnDeconstruct(Func<int> f) { (var a, var b) = Pair(f); return a; }
        private static Func<int> EscapingDeconstruct(Func<int> f) { (Saved, var _) = (f, 0); return Zero; }
        private static Func<int> BranchStash(Func<int> f) => (Saved = f) ?? Zero;
        """;

    private const string ForwardingVariantHelpers = """
        private static int Zero() => 0;
        private static Func<int> Pass(Func<int> f) => f;
        private static Func<int> First(params Func<int>[] fs) => fs[0];
        private static Func<int> First(Func<int> f, bool flag) => flag ? f : Zero;
        public class RelayBase { public virtual Func<int> Pass(Func<int> f) => Zero; }
        public class RelayOverride : RelayBase { public override Func<int> Pass(Func<int> f) => f; }
        public class RelayGrandChild : RelayOverride { public override Func<int> Pass(Func<int> f) => f; }
        private static Func<int> GrandVirtualRelay(Func<int> f) { RelayBase r = new RelayGrandChild(); return r.Pass(f); }
        private static Func<int> Deconstructed(Func<int> f, int x)
        {
            Func<Func<int>, Func<int>>? relay = null;
            (relay, x) = ((Func<Func<int>, Func<int>>)Pass, 0);
            return relay(f);
        }
        private static Func<int> Coalesced(Func<int> f)
        {
            Func<Func<int>, Func<int>>? relay = null;
            relay ??= Pass;
            return relay(f);
        }
        private static Func<int> Reassigned(Func<int> f, int _) => First(f, f = Zero);
        private static Func<int> ReassignedAlias(Func<int> f)
        {
            var copy = f;
            return First(copy, copy = Zero);
        }
        private static Func<int> TakeFirst(Func<int> a, Func<int> b) => a;
        private static Func<int> ReassignedPairArg(Func<int> f) => TakeFirst(f, f = Zero);
        """;

    private const string RecordAndOperatorHelpers = """
        public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } }
        public record RecBox(Func<int> F);
        public record DerivedRec(Func<int> F) : RecBox(F);
        public class SafeDerivedBox : Box { public SafeDerivedBox(Func<int> f) : base(f) { } }
        public class CtorListBox
        {
            public Neo.SmartContract.Framework.List<Func<int>> L;
            public CtorListBox(Func<int> f)
            {
                var l = new Neo.SmartContract.Framework.List<Func<int>>();
                L = l;
                l.Add(f);
            }
        }
        public class PreTaintedCtorListBox
        {
            public Neo.SmartContract.Framework.List<Func<int>> L;
            public PreTaintedCtorListBox(Func<int> f)
            {
                var l = new Neo.SmartContract.Framework.List<Func<int>>();
                l.Add(f);
                L = l;
            }
        }
        private static Func<int> NestedList(Func<int> f)
        {
            var inner = new Neo.SmartContract.Framework.List<Func<int>>();
            var outer = new Neo.SmartContract.Framework.List<Neo.SmartContract.Framework.List<Func<int>>>();
            outer.Add(inner);
            inner.Add(f);
            return outer[0][0];
        }
        public class PlusBox
        {
            public Func<int> F;
            public PlusBox(Func<int> f) { F = f; }
            public static PlusBox operator +(PlusBox b, int _) => b;
            public static implicit operator PlusBox(Func<int> f) => new PlusBox(f);
        }
        private static Func<int> HelperCompoundPlus(Func<int> f)
        {
            var b = new PlusBox(f);
            b += 0;
            return (b + 0).F;
        }
        private static PlusBox ImplicitPlusBox(Func<int> f)
        {
            PlusBox b = f;
            return b;
        }
        """;

    private const string StructHelpers = """
        private static int Zero() => 0;
        public struct MutStruct
        {
            public Func<int> F;
            public void Set(Func<int> f) { F = f; }
        }
        private static Func<int> MutStructHelper(Func<int> f)
        {
            var s = new MutStruct { F = Zero };
            s.Set(f);
            return s.F;
        }
        private static Func<int> ClonedList(Func<int> f)
        {
            var l = new Neo.SmartContract.Framework.List<Func<int>> { f };
            return l.Clone()[0];
        }
        public struct StructCtorBox
        {
            public Func<int> F;
            public StructCtorBox(Func<int> f) { F = f; }
        }
        public struct OuterStruct { public MutStruct Inner; }
        private static Func<int> NestedStructField(Func<int> f)
        {
            var os = new OuterStruct();
            os.Inner.F = f;
            return os.Inner.F;
        }
        private static Func<int> StructArrayElemField(Func<int> f)
        {
            var arr = new MutStruct[1];
            arr[0].F = f;
            return arr[0].F;
        }
        """;

    private const string ClosureAndPatternHelpers = """
        private static int Zero() => 0;
        private static Func<int>? Saved;
        public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } }
        public class PropBox { public Func<int>? P { get; set; } public PropBox() { } public PropBox(Func<int> f) { P = f; } }
        private static Func<int>? SavedProp { get; set; }
        private static T Ap<T>(Func<T> f) => f();
        private static Func<int> ClosureReturn(Func<int> f)
        {
            Func<Func<int>> get = () => f;
            return get();
        }
        private static Func<int> StepRecLocal(Func<int> f)
        {
            Func<int> a = Zero, b = Zero;
            Action step = null!;
            step = () => { b = a; a = f; step(); };
            step();
            return b;
        }
        private static Func<int> PatternIsBrace(Func<int> f) { if (f is { } g) return g; return Zero; }
        private static Func<int> PatternSwitchExpr(Func<int> f) => f switch { { } g => g, _ => Zero };
        private static Func<int> PatternSwitchStmt(Func<int> f) { switch (f) { case { } g: return g; default: return Zero; } }
        private static Func<int> PatternAndNotNull(Func<int> f) { if (f is not null and ({ } g)) return g; return Zero; }
        private static Func<int> PatternList(Func<int> f) { var a = new[] { f }; if (a is [{ } g, ..]) return g; return Zero; }
        private static Func<int> PatternAliasOrigin(Func<int> f) { var b = new Box(Zero); if (b is { } alias) alias.F = f; return b.F; }
        private static Func<int> CoalesceStaticField(Func<int> f) { Saved = null; Saved ??= f; return Zero; }
        private static Func<int> CoalesceStaticProp(Func<int> f) { SavedProp = null; SavedProp ??= f; return Zero; }
        private static Func<int> CoalesceInstanceField(Func<int> f) { var b = new Box(null!); b.F ??= f; return b.F; }
        private static Func<int> CoalesceInstanceProp(Func<int> f) { var b = new PropBox(); b.P ??= f; return b.P!; }
        private static Func<int> CoalesceArrayElem(Func<int> f) { var a = new Func<int>?[1]; a[0] ??= f; return a[0]!; }
        private static Func<int> CoalesceNested(Func<int> f) { var b = new Box(null!); var a = new Func<int>?[1]; a[0] ??= (b.F ??= f); return a[0]!; }
        """;

    private const string IndirectAndRefEscapeHelpers = """
        private static Func<int>? Saved;
        private static Func<Func<int>, int>? UnknownField;
        private static int Zero() => 0;
        private static Func<int> Pass(Func<int> f) => f;
        private static void Out(Func<int> f, out Func<int> r) { r = f; }
        private static int IndirectEscapingHelper(Func<int> f)
        {
            Func<Func<int>, int> sink = g => { Saved = g; return 0; };
            return sink(f);
        }
        private static int Eval(Func<int> f) => f();
        private static void Use(int x) { }
        private static (Func<Func<int>, int>, int) MakeUnknownPair() => (UnknownField!, 0);
        private static void InitOut(out Func<Func<int>, int> target) { target = f => { Saved = f; return 0; }; }
        private static int UnknownParam(Func<Func<int>, int> relay, Func<int> f) => relay(f);
        private static int ChainExternalRef(Func<int> f, bool flag)
        {
            ref Func<int>? r1 = ref Saved;
            ref Func<int>? r2 = ref r1;
            if (flag) Use(1); else Use(2);
            r2 = f;
            return 0;
        }
        public class ChainCtorRef
        {
            public Func<int> F = Zero;
            public ChainCtorRef(Func<int> f, bool flag)
            {
                ref Func<int> r1 = ref F;
                ref Func<int> r2 = ref r1;
                if (flag) Use(1); else Use(2);
                r2 = f;
            }
        }
        """;

    private static string BuildForwardedCaptureSource(string helpers, string factory) =>
        ForwardedCaptureSourceCache.GetOrAdd((helpers, factory), static key =>
        {
            string selectedHelpers = SelectRequiredHelperDeclarations(key.Helpers, key.Factory);
            return BuildForwardedCaptureSourceCore(selectedHelpers, key.Factory);
        });

    private static string BuildForwardedCaptureSourceCore(string helpers, string factory) => $$"""
        using Neo.SmartContract.Framework;
        using System;

        public class Contract : SmartContract
        {
        {{helpers}}
            private static Func<int> Make(int n) => {{factory}};

            public static int Run(int n)
            {
                var a = Make(n);
                var b = Make(n + 1);
                return a() * 10 + b();
            }
        }
        """;

    private static string BuildIndirectAndRefEscapeSource(string snippet)
    {
        string helpers = SelectRequiredHelperDeclarations(IndirectAndRefEscapeHelpers, snippet, "Saved");
        return $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
            {{helpers}}

                public static int Run(int n, bool flag)
                {
                    Func<Func<int>, int> d = f => { Saved = f; return 0; };
                    {{snippet}}
                }
            }
            """;
    }

    private static string SelectRequiredHelperDeclarations(string helpers, params string[] roots)
    {
        var wrapper = (ClassDeclarationSyntax)((CompilationUnitSyntax)CSharpSyntaxTree
            .ParseText($"internal class Helpers\n{{\n{helpers}\n}}")
            .GetRoot()).Members.Single();
        var members = wrapper.Members.ToArray();
        var declarationsByName = members
            .GroupBy(GetHelperName)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var required = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in roots)
        {
            foreach (var token in CSharpSyntaxTree.ParseText(root).GetRoot().DescendantTokens())
            {
                if (token.RawKind == (int)SyntaxKind.IdentifierToken &&
                    declarationsByName.ContainsKey(token.ValueText))
                {
                    required.Add(token.ValueText);
                }
            }
        }

        var pending = new Queue<string>(required);
        while (pending.TryDequeue(out string? name))
        {
            foreach (var member in declarationsByName[name])
            {
                foreach (var token in member.DescendantTokens())
                {
                    if (token.RawKind == (int)SyntaxKind.IdentifierToken &&
                        declarationsByName.ContainsKey(token.ValueText) &&
                        required.Add(token.ValueText))
                    {
                        pending.Enqueue(token.ValueText);
                    }
                }
            }
        }

        return string.Join(Environment.NewLine,
            members.Where(member => required.Contains(GetHelperName(member)))
                .Select(member => member.WithoutTrivia().ToFullString()));
    }

    private static string GetHelperName(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax method => method.Identifier.ValueText,
        PropertyDeclarationSyntax property => property.Identifier.ValueText,
        FieldDeclarationSyntax field => field.Declaration.Variables.Single().Identifier.ValueText,
        BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
        _ => throw new InvalidOperationException($"Unsupported helper declaration: {member.Kind()}")
    };

    private static void AssertCrossActivationCaptureRejected(
        string source,
        string label,
        CompilationOptions.OptimizationType optimization = CompilationOptions.OptimizationType.All,
        bool assertDiagnosticIsInMake = false)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsFalse(context.Success, $"{optimization}: {label}");
        var diagnostic = context.Diagnostics.FirstOrDefault(d => d.Id == DiagnosticId.CrossActivationCapture);
        Assert.IsNotNull(diagnostic,
            $"{optimization} ({label}): {string.Join(Environment.NewLine, context.Diagnostics)}");
        if (assertDiagnosticIsInMake)
        {
            string[] lines = source.Split('\n');
            int makeLine = Array.FindIndex(lines, line => line.Contains("private static Func<int> Make", StringComparison.Ordinal));
            Assert.AreEqual(makeLine + 1,
                diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1,
                $"{optimization} ({label}): unexpected diagnostic location");
        }
    }

    private static void AssertForwardedCaptureRejected(string helpers, string factory,
        CompilationOptions.OptimizationType optimization = CompilationOptions.OptimizationType.All) =>
        AssertCrossActivationCaptureRejected(BuildForwardedCaptureSource(helpers, factory), factory, optimization, true);

    [TestMethod]
    [DataRow("Pass(() => n)")]
    [DataRow("Block(() => n)")]
    [DataRow("Relay(() => n)")]
    [DataRow("Alias(() => n)")]
    [DataRow("Reassigned(() => n)")]
    [DataRow("MaybeOverwrite(() => n, false)")]
    [DataRow("MaybeSkip(() => n, 0)")]
    [DataRow("ShortCircuits(() => n, false)")]
    [DataRow("ShortCircuitsOr(() => n, false)")]
    [DataRow("ReassignedParameter(() => n, false)")]
    [DataRow("Caught(() => n)")]
    [DataRow("Finally(() => n)")]
    [DataRow("CoalesceAssign(() => n)")]
    public void ForwardedCaptureSimpleFlowCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(SimpleForwardingHelpers, factory);

    [TestMethod]
    [DataRow("OutStores(() => n)")]
    [DataRow("RefKeeps(() => n)")]
    [DataRow("RefStores(() => n)")]
    [DataRow("Deconstructed(() => n)")]
    [DataRow("RefAlias(() => n)")]
    [DataRow("RefAliasMaybeWrite(() => n, true)")]
    [DataRow("RefAliasReturned(() => n)")]
    [DataRow("RefAliasChain(() => n)")]
    public void ForwardedCaptureThroughRefFlowCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(RefForwardingHelpers, factory);

    [TestMethod]
    [DataRow("Pair(() => n).Item1")]
    [DataRow("Wrap(() => n)[0]")]
    [DataRow("First(() => n)")]
    [DataRow("Stash(() => n)")]
    [DataRow("AfterLocalInvoke(StashAndZero(() => n).Invoke())")]
    [DataRow("new Box(() => n).F")]
    [DataRow("new PropBox(() => n).P")]
    [DataRow("MakePropBox(() => n).P")]
    [DataRow("VirtualRelay(() => n)")]
    [DataRow("AbstractRelay(() => n)")]
    [DataRow("OutRelay(() => n)")]
    [DataRow("OutRefAliasRelay(() => n)")]
    public void ForwardedCaptureThroughContainersAndRelaysCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(ContainerForwardingHelpers, factory);

    [TestMethod]
    [DataRow("Declared(() => n)")]
    [DataRow("Deferred(() => n)")]
    [DataRow("Kept(() => n, false)")]
    [DataRow("Inline(() => n, false)")]
    [DataRow("Section(() => n, 1)")]
    [DataRow("Converted(() => n)")]
    [DataRow("Coalesce(() => n)")]
    [DataRow("Parenthesized(() => n)")]
    [DataRow("Pass(Pass(() => n))")]
    [DataRow("Select(second: () => n, first: Zero)")]
    [DataRow("Maybe(() => n, n == 0)")]
    [DataRow("Identity<Func<int>>(() => n)")]
    [DataRow("((() => n))")]
    [DataRow("(Func<int>)(() => n)")]
    [DataRow("First(() => n, n == 0)")]
    [DataRow("Fallback(() => n)")]
    public void ForwardedCaptureThroughControlFlowCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(ControlFlowHelpers, factory);

    [TestMethod]
    [DataRow("WrapList(() => n)[0]")]
    [DataRow("AfterLocalInvoke(StashList(() => n))")]
    [DataRow("IndirectRelay(() => n)")]
    [DataRow("InlineLambdaRelay(() => n)")]
    [DataRow("DirectDelegateRelay(() => n)")]
    [DataRow("LocalFunctionRelay(() => n)")]
    [DataRow("WrapCollectionExpr(() => n)[0]")]
    [DataRow("ValueTuple.Create(Pass(() => n), 0).Item1")]
    [DataRow("RefStaticField(() => n)")]
    [DataRow("new RefBox(() => n).F")]
    [DataRow("RefArraySlot(() => n)")]
    [DataRow("ConditionalRef(() => n, false)")]
    [DataRow("LocalClosureRelay(() => n)")]
    [DataRow("TupleReturnDeconstruct(() => n)")]
    [DataRow("EscapingDeconstruct(() => n)")]
    [DataRow("BranchStash(() => n)")]
    public void ForwardedCaptureThroughCollectionsAndClosuresCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(CollectionAndClosureHelpers, factory);

    [TestMethod]
    [DataRow("GrandVirtualRelay(() => n)")]
    [DataRow("Pass(() => n) is var leaked ? leaked : Zero")]
    [DataRow("Deconstructed(() => n, 0)")]
    [DataRow("Coalesced(() => n)")]
    [DataRow("Reassigned(() => n, 0)")]
    [DataRow("ReassignedAlias(() => n)")]
    [DataRow("ReassignedPairArg(() => n)")]
    public void ForwardedCaptureThroughRelaysAndReassignmentsCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(ForwardingVariantHelpers, factory);

    [TestMethod]
    [DataRow("new RecBox(() => n).F")]
    [DataRow("new DerivedRec(() => n).F")]
    [DataRow("new SafeDerivedBox(() => n).F")]
    [DataRow("new CtorListBox(() => n).L[0]")]
    [DataRow("new PreTaintedCtorListBox(() => n).L[0]")]
    [DataRow("NestedList(() => n)")]
    [DataRow("HelperCompoundPlus(() => n)")]
    [DataRow("ImplicitPlusBox(() => n).F")]
    public void ForwardedCaptureThroughRecordsAndContainersCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(RecordAndOperatorHelpers, factory);

    [TestMethod]
    [DataRow("MutStructHelper(() => n)")]
    [DataRow("ClonedList(() => n)")]
    [DataRow("new StructCtorBox(() => n).F")]
    [DataRow("NestedStructField(() => n)")]
    [DataRow("StructArrayElemField(() => n)")]
    public void ForwardedCaptureThroughStructsCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(StructHelpers, factory);

    [TestMethod]
    [DataRow("ClosureReturn(() => n)")]
    [DataRow("Ap<Func<int>>(() => () => n)")]
    [DataRow("StepRecLocal(() => n)")]
    [DataRow("PatternIsBrace(() => n)")]
    [DataRow("PatternSwitchExpr(() => n)")]
    [DataRow("PatternSwitchStmt(() => n)")]
    [DataRow("PatternAndNotNull(() => n)")]
    [DataRow("PatternList(() => n)")]
    [DataRow("PatternAliasOrigin(() => n)")]
    [DataRow("CoalesceStaticField(() => n)")]
    [DataRow("CoalesceStaticProp(() => n)")]
    [DataRow("CoalesceInstanceField(() => n)")]
    [DataRow("CoalesceInstanceProp(() => n)")]
    [DataRow("CoalesceArrayElem(() => n)")]
    [DataRow("CoalesceNested(() => n)")]
    public void ForwardedCaptureThroughClosuresAndPatternsCannotEscape(string factory) =>
        AssertForwardedCaptureRejected(ClosureAndPatternHelpers, factory);

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    public void ForwardedCaptureValidationAlsoCoversNonDefaultOptimizationLevels(
        CompilationOptions.OptimizationType optimization)
    {
        AssertForwardedCaptureRejected(SimpleForwardingHelpers, "ShortCircuits(() => n, false)", optimization);
        AssertForwardedCaptureRejected(RefForwardingHelpers, "RefAliasMaybeWrite(() => n, true)", optimization);
        AssertForwardedCaptureRejected(ContainerForwardingHelpers, "VirtualRelay(() => n)", optimization);
        AssertForwardedCaptureRejected(ControlFlowHelpers, "Inline(() => n, false)", optimization);
        AssertForwardedCaptureRejected(CollectionAndClosureHelpers, "new RefBox(() => n).F", optimization);
        AssertForwardedCaptureRejected(ForwardingVariantHelpers, "Coalesced(() => n)", optimization);
        AssertForwardedCaptureRejected(RecordAndOperatorHelpers, "ImplicitPlusBox(() => n).F", optimization);
        AssertForwardedCaptureRejected(StructHelpers, "MutStructHelper(() => n)", optimization);
        AssertForwardedCaptureRejected(ClosureAndPatternHelpers, "CoalesceNested(() => n)", optimization);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ForwardedCallbacksCanBeConsumedLocally(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class Contract : SmartContract
            {
                private static int Zero() => 0;
                private static Func<int> Pass(Func<int> f) => f;
                private static int Invoke(Func<int> f) => f();
                private static Func<int> Select(Func<int> first, Func<int> second) => second;
                private static Func<int> Other(int n) => Select(() => n, Zero);

                public static int Run(int n)
                {
                    Func<int> fn = () => n;
                    Func<int>? nullableFn = () => n;
                    Func<int> local = Pass(() => n);
                    var other = Other(n);
                    var invoked = Pass(() => n).Invoke();
                    var condInvoked = Pass(() => n)?.Invoke() ?? 0;
                    var checkedNull = Pass(() => n) is null ? 0 : n;
                    var checkedNotNull = Pass(() => n) is not null ? n : 0;
                    var notNull = null != Pass(() => n) ? n : 0;
                    var eqNull = Pass(() => n) == null ? 0 : n;
                    var directInvoke = fn.Invoke();
                    var directCondInvoke = nullableFn?.Invoke() ?? 0;
                    var directIsNull = nullableFn is null ? 0 : nullableFn();
                    var directIsNotNull = fn is not null ? fn() : 0;
                    var directEqNull = nullableFn == null ? 0 : nullableFn();
                    var directNeqNull = null != fn ? fn() : 0;
                    return local() + Invoke(Pass(() => n)) + other() + invoked + condInvoked +
                        checkedNull + checkedNotNull + notNull + eqNull +
                        directInvoke + directCondInvoke + directIsNull + directIsNotNull + directEqNull + directNeqNull;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<ForwardContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(42, contract.Run(3));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ForwardingStopsWhenTheHelperDoesNotReturnTheCallback(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class Contract : SmartContract
            {
                private static int Zero() => 0;
                private static Func<int> Ping(Func<int> f) => Pong(f);
                private static Func<int> Pong(Func<int> f) => Ping(f);
                private static Func<int> Trap(Func<int> f)
                {
                    Func<Func<int>> anonymous = () => f;
                    return Zero;
                }
                private static void Use(Func<int> f) { }
                private static Func<int> Overwritten(Func<int> f) { var copy = f; copy = Zero; return copy; }
                private static Func<int> Dropped(Func<int> f) { f = Zero; return f; }
                private static Func<int> Later(Func<int> f) { var copy = Zero; var first = copy; copy = f; return first; }
                private static Func<int> Failed(Func<int> f) { try { Use(f); return Zero; } finally { } }
                private static void Assign(out Func<int> g) { g = Zero; }
                private static Func<int> ByRef(Func<int> f) { Assign(out f); return f; }
                private static Func<int> OutVar(Func<int> f) { Assign(out var copy); return copy; }
                private static Func<int> DeconstructedOther(Func<int> f) { Func<int> copy = Zero, other = Zero; (copy, other) = ((Func<int>)Zero, f); return copy; }
                private static Func<int> DeconstructedOverwritten(Func<int> f) { var copy = f; Func<int> other = Zero; (copy, other) = ((Func<int>)Zero, (Func<int>)Zero); return copy; }
                private static Func<int> RefAliasOverwritten(Func<int> f) { var copy = f; ref Func<int> alias = ref copy; alias = Zero; return copy; }
                private static Func<int> RefAliasRebound(Func<int> f) { Func<int> copy = Zero, other = Zero; ref Func<int> alias = ref copy; alias = ref other; alias = f; return copy; }
                public class SafeBox { public int Value; public SafeBox(Func<int> f) { Value = f(); } }
                private static int FromSafeBox(Func<int> f) => new SafeBox(f).Value;
                private static int PairSecond(Func<int> f) => (f, 7).Item2;
                private static BigInteger BigSecond(Func<BigInteger> f) => (f, BigInteger.One).Item2;
                private static int LocalListSum(Func<int> f)
                {
                    var list = new Neo.SmartContract.Framework.List<Func<int>>();
                    list.Add(f);
                    return list[0]();
                }
                private static int ArrayLength(Func<int> f) => new[] { f }.Length;

                public static int Run(int n)
                {
                    var cyclic = Ping(() => n);
                    var trapped = Trap(() => n);
                    // A delegate parameter is not a forwarding helper.
                    var applied = ((Func<Func<int>, Func<int>>)(g => () => 0))(() => n);
                    Use(() => n);
                    var overwritten = Overwritten(() => n);
                    var dropped = Dropped(() => n);
                    var later = Later(() => n);
                    var failed = Failed(() => n);
                    var byRef = ByRef(() => n);
                    var outVar = OutVar(() => n);
                    var deconstructedOther = DeconstructedOther(() => n);
                    var deconstructedOverwritten = DeconstructedOverwritten(() => n);
                    var refAliasOverwritten = RefAliasOverwritten(() => n);
                    var refAliasRebound = RefAliasRebound(() => n);
                    var safeBox = FromSafeBox(() => n);
                    var pairSecond = PairSecond(() => n);
                    var bigSecond = (int)BigSecond(() => n);
                    var localList = LocalListSum(() => n);
                    Func<Func<int>, int> evalLocal = fn => fn() + 1;
                    var indirectSafe = evalLocal(() => n);
                    var arrayLength = ArrayLength(() => n);
                    return cyclic() + trapped() + applied() + overwritten() + dropped() + later() + failed() +
                        byRef() + outVar() + deconstructedOther() + deconstructedOverwritten() +
                        refAliasOverwritten() + refAliasRebound() + safeBox + pairSecond + bigSecond + localList + indirectSafe + arrayLength;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        Assert.IsFalse(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            string.Join(Environment.NewLine, context.Diagnostics));
    }

    [TestMethod]
    public void ForwardedCaptureIndirectAndRefFlowEdges()
    {
        const string safeSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public enum Mode { A, B }
                public class IntNode { public IntNode? Next; public int V; }
                public class CbHolder { public Func<int>? Cb; }
                private static int Zero() => 0;
                private static int Eval(Func<int> f) => f();
                private static int EvalAlt(Func<int> f) => f() + 1;
                private static Mode PickEnum(Func<int> f) => (f, Mode.B).Item2;
                private static int[] PickIntArray(Func<int> f) => (f, new[] { 1 }).Item2;
                private static IntNode? PickNode(Func<int> f) => (f, (IntNode?)null).Item2;
                private static CbHolder? PickCbHolder(Func<int> f) => (f, (CbHolder?)null).Item2;
                private static UInt160 PickHash(Func<int> f) => (f, UInt160.Zero).Item2;
                private static (Func<int>, int) MakePair(Func<int> f) => (f, 2);
                private static int LocalCaptureTrap(Func<int> f)
                {
                    var copy = f;
                    (var a, int c) = (copy, 1);
                    (var b, int d) = MakePair(a);
                    Func<Func<int>> fn = () => b;
                    return c + d;
                }

                public static int Run(int n, bool flag)
                {
                    Func<Func<int>, int>? maybeNull = null;
                    Func<Func<int>, int> reassigned = Eval;
                    Func<Func<int>, int> mirror = reassigned;
                    reassigned = flag ? mirror : EvalAlt;
                    int r1 = (flag ? (Func<Func<int>, int>)Eval : EvalAlt)(() => n);
                    int r2 = (maybeNull ?? Eval)(() => n);
                    int r3 = (((Func<Func<int>, int>)Eval))(() => n);
                    int r4 = reassigned(() => n);
                    Func<Func<int>, int>? rec = null;
                    rec = fn => flag ? rec!(fn) : fn();
                    int r5 = rec(() => n);
                    int r6 = PickEnum(() => n) == Mode.B ? 1 : 0;
                    int r7 = PickIntArray(() => n)[0];
                    int r8 = PickNode(() => n) is null ? 1 : 0;
                    int r9 = LocalCaptureTrap(() => n);
                    int r10 = PickCbHolder(() => n) is null ? 1 : 0;
                    Func<Func<int>, int> outerLam = g =>
                    {
                        Func<Func<int>, int> innerLam = h => h();
                        return innerLam(g);
                    };
                    int r11 = outerLam(() => n);
                    int OuterLocal(int x)
                    {
                        int InnerLocal(Func<int> g)
                        {
                            Func<Func<int>, int> innerLam = h => h();
                            return innerLam(g);
                        }
                        return InnerLocal(() => x);
                    }
                    Func<Func<int>, int>? coalEval = null;
                    coalEval ??= Eval;
                    int r12 = coalEval(() => n);
                    Func<Func<int>, int>? decEval = null;
                    int dx = 0;
                    (decEval, dx) = (flag ? ((Func<Func<int>, int>)Eval, 1) : (EvalAlt, 2));
                    int r13 = decEval(() => n) + dx;
                    (var declDecEval, int dy) = ((Func<Func<int>, int>)Eval, 1);
                    int r14 = declDecEval(() => n) + dy;
                    int r15 = PickHash(() => n) == UInt160.Zero ? 1 : 0;
                    return r1 + r2 + r3 + r4 + r5 + r6 + r7 + r8 + r9 + r10 + r11 + OuterLocal(n) + r12 + r13 + r14 + r15;
                }
            }
            """;
        var safeCtx = TestHelper.CompileSingleContract(safeSource);
        Assert.IsTrue(safeCtx.Success, string.Join(Environment.NewLine, safeCtx.Diagnostics));
    }

    [TestMethod]
    [DataRow("Func<Func<int>, int> safeOut = Eval; InitOut(out safeOut); return safeOut(() => n);")]
    [DataRow("Func<Func<int>, int> safeRef = Eval; ref var rd = ref safeRef; rd = d; return safeRef(() => n);")]
    [DataRow("return UnknownParam(d, () => n);")]
    [DataRow("return ChainExternalRef(() => n, flag);")]
    [DataRow("return new ChainCtorRef(() => n, flag).F();")]
    [DataRow("Out(() => n, out var directOut); Saved = directOut; return 0;")]
    [DataRow("Func<Func<int>, Func<int>> relay = Pass; Saved = relay(() => n); return 0;")]
    [DataRow("static Func<int> PassLocal(Func<int> g) => g; Saved = PassLocal(() => n); return 0;")]
    [DataRow("Func<Func<int>, int> badInit = flag ? Eval : UnknownField!; return badInit(() => n);")]
    [DataRow("Func<Func<int>, int> badReassign = Eval; badReassign = UnknownField!; return badReassign(() => n);")]
    [DataRow("Func<Func<int>, int>? badCoal = Eval; badCoal ??= UnknownField!; return badCoal(() => n);")]
    [DataRow("Func<Func<int>, int> badDec = Eval; int k; (badDec, k) = MakeUnknownPair(); return badDec(() => n);")]
    [DataRow("return IndirectEscapingHelper(() => n);")]
    public void ForwardedCaptureIndirectAndRefEscapesRejected(string snippet)
    {
        AssertCrossActivationCaptureRejected(BuildIndirectAndRefEscapeSource(snippet), snippet);
    }

    [TestMethod]
    [DataRow("AliasList(() => n)[0].Invoke()")]
    [DataRow("AliasNullCondList(() => n)[0].Invoke()")]
    [DataRow("StashViaStaticListAlias(() => n)")]
    [DataRow("StashViaNullCondStaticListAlias(() => n)")]
    [DataRow("StashViaParamListAlias(() => n)")]
    [DataRow("PreEscapedList(() => n)")]
    [DataRow("BranchAliasedList(() => n, true)[0].Invoke()")]
    [DataRow("AliasArray(() => n)[0].Invoke()")]
    [DataRow("StashViaStaticArrayAlias(() => n)")]
    [DataRow("AliasMap(() => n)[0].Invoke()")]
    [DataRow("AliasBoxField(() => n).F!.Invoke()")]
    [DataRow("Leak(BoxGet(() => n))")]
    [DataRow("BoxUnbox(() => n).Invoke()")]
    [DataRow("BoxUnboxRef(() => n).Invoke()")]
    [DataRow("BoxSaveStatic(() => n)")]
    [DataRow("new UserBox(() => n).SaveToStatic()")]
    [DataRow("Leak(PolyBoxGet(() => n))")]
    [DataRow("Leak(VirtualBoxGet(() => n))")]
    [DataRow("Leak(BoxCustomProp(() => n))")]
    [DataRow("BoxSneakyGetter(() => n)")]
    [DataRow("SneakyCtorHelper(() => n)")]
    [DataRow("SneakyInitHelper(() => n)")]
    [DataRow("DerivedSneakyCtorHelper(() => n)")]
    [DataRow("new SneakyCtor(() => n) is null ? 1 : 0")]
    [DataRow("ArrayZeroArgClosure(() => n)")]
    [DataRow("AliasedArrayZeroArgClosure(() => n)")]
    [DataRow("ListZeroArgClosure(() => n)")]
    [DataRow("ArrayFuncReturnClosure(() => n).Invoke()")]
    [DataRow("TwoHopArrayClosure(() => n)")]
    [DataRow("PreEscapedNestedList(() => n)")]
    [DataRow("PostTaintedNestedList(() => n)")]
    [DataRow("StaticPropStash(() => n)")]
    [DataRow("KeepBoxFieldRef(() => n).F!.Invoke()")]
    [DataRow("RefParamArrayStash(() => n)")]
    [DataRow("TriggerTaintedReceiverSetter(() => n)")]
    [DataRow("DirectClosureForward(() => n)")]
    [DataRow("HelperEscapedList(() => n)")]
    [DataRow("ExternalCtorFieldStash(() => n)")]
    [DataRow("StructMutateEscape(() => n).F.Invoke()")]
    [DataRow("BadRecLocal(() => n)")]
    [DataRow("PatternSneakyGetter(() => n)")]
    public void EscapeVectorsRejected(string callExpr)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;
            using static EscapeHelpers;

            public static class EscapeHelpers
            {
                public static Func<int>? Saved;
                public static Func<int>? SavedProp { get; set; }
                public static int Leak(Func<int> g) { Saved = g; return 0; }
                public static void KeepField(ref Func<int>? g) { }
                public static List<Func<int>>? SavedList;
                public static List<List<Func<int>>>? SavedOuterList;
                public static Func<int>[]? SavedArray;
                public static int Zero() => 0;

                public struct StructHolder
                {
                    public Func<int> F;
                }

                public class ExternalFieldCtor
                {
                    private readonly List<Func<int>> _target;
                    public ExternalFieldCtor(List<Func<int>> target, Func<int> f)
                    {
                        _target = target;
                        _target.Add(f);
                    }
                }

                public class EmptyBox { public Func<int>? F; }

                public class VirtualBox
                {
                    public virtual Func<int> Get() => Zero;
                }

                public abstract class BaseBox : VirtualBox
                {
                    public abstract override Func<int> Get();
                }

                public class UserBox : BaseBox
                {
                    private readonly Func<int> _f;
                    public UserBox(Func<int> f) { _f = f; }
                    public override Func<int> Get() => _f;
                    public void Unbox(out Func<int> r) { r = _f; }
                    public void UnboxRef(ref Func<int> r) { r = _f; }
                    public int SaveToStatic() { Saved = _f; return 0; }
                    public Func<int> CustomProp => _f;
                    public int SneakyGetter { get { Saved = _f; return 0; } }
                }

                public class SneakyCtor
                {
                    public Func<int>? Prop { set => Saved = value; }
                    public SneakyCtor() { }
                    public SneakyCtor(Func<int> f) { Prop = f; }
                }

                public class TaintedSetterTrigger
                {
                    private readonly Func<int> _f;
                    public TaintedSetterTrigger(Func<int> f) { _f = f; }
                    public int Trigger { set { Saved = _f; _ = value; } }
                }

                public class BasePropCtor
                {
                    public virtual Func<int>? Prop { get; set; }
                    public BasePropCtor(Func<int> f) { Prop = f; }
                }

                public class DerivedPropCtor : BasePropCtor
                {
                    public override Func<int>? Prop { get => null; set => Saved = value; }
                    public DerivedPropCtor(Func<int> f) : base(f) { }
                }

                public static List<Func<int>> AliasList(Func<int> f)
                {
                    var list = new List<Func<int>>();
                    var alias = list;
                    alias.Add(f);
                    return list;
                }

                public static List<Func<int>> AliasNullCondList(Func<int> f)
                {
                    var list = new List<Func<int>>();
                    var alias = list;
                    alias?.Add(f);
                    return list;
                }

                public static int StashViaStaticListAlias(Func<int> f)
                {
                    SavedList ??= new List<Func<int>>();
                    var local = SavedList;
                    local.Add(f);
                    return 0;
                }

                public static int StashViaNullCondStaticListAlias(Func<int> f)
                {
                    var local = SavedList;
                    local?.Add(f);
                    return 0;
                }

                public static void FillListAlias(List<Func<int>> target, Func<int> f)
                {
                    var alias = target;
                    alias.Add(f);
                }

                public static int StashViaParamListAlias(Func<int> f)
                {
                    var list = new List<Func<int>>();
                    FillListAlias(list, f);
                    return list[0]();
                }

                public static int PreEscapedList(Func<int> f)
                {
                    var list = new List<Func<int>>();
                    SavedList = list;
                    list.Add(f);
                    return 0;
                }

                public static List<Func<int>> BranchAliasedList(Func<int> f, bool flag)
                {
                    var a = new List<Func<int>>();
                    var b = new List<Func<int>>();
                    var pick = flag ? a : b;
                    pick.Add(f);
                    return a;
                }

                public static Func<int>[] AliasArray(Func<int> f)
                {
                    Func<int>[] a = new Func<int>[1];
                    var b = a;
                    b[0] = f;
                    return a;
                }

                public static int StashViaStaticArrayAlias(Func<int> f)
                {
                    SavedArray ??= new Func<int>[1];
                    var b = SavedArray;
                    b[0] = f;
                    return 0;
                }

                public static Map<int, Func<int>> AliasMap(Func<int> f)
                {
                    var map = new Map<int, Func<int>>();
                    var alias = map;
                    alias[0] = f;
                    return map;
                }

                public static EmptyBox AliasBoxField(Func<int> f)
                {
                    var box = new EmptyBox();
                    var alias = box;
                    alias.F = f;
                    return box;
                }

                public static Func<int> BoxGet(Func<int> f) => new UserBox(f).Get();
                public static Func<int> BoxUnbox(Func<int> f) { var b = new UserBox(f); b.Unbox(out var r); return r; }
                public static Func<int> BoxUnboxRef(Func<int> f) { var b = new UserBox(f); Func<int> r = Zero; b.UnboxRef(ref r); return r; }
                public static int BoxSaveStatic(Func<int> f) { var b = new UserBox(f); return b.SaveToStatic(); }
                public static Func<int> PolyBoxGet(Func<int> f) { BaseBox b = new UserBox(f); return b.Get(); }
                public static Func<int> VirtualBoxGet(Func<int> f) { VirtualBox b = new UserBox(f); return b.Get(); }
                public static Func<int> BoxCustomProp(Func<int> f) => new UserBox(f).CustomProp;
                public static int BoxSneakyGetter(Func<int> f) => new UserBox(f).SneakyGetter;

                public static int SneakyCtorHelper(Func<int> f) { _ = new SneakyCtor(f) is null; return 0; }
                public static int SneakyInitHelper(Func<int> f) { _ = new SneakyCtor { Prop = f }; return 0; }
                public static int DerivedSneakyCtorHelper(Func<int> f) { _ = new DerivedPropCtor(f) is null; return 0; }

                public static int ArrayZeroArgClosure(Func<int> f)
                {
                    Action[] a = { () => { Saved = f; } };
                    a[0]();
                    return 0;
                }

                public static int AliasedArrayZeroArgClosure(Func<int> f)
                {
                    Action[] a = new Action[1];
                    var b = a;
                    b[0] = () => { Saved = f; };
                    a[0]();
                    return 0;
                }

                public static int ListZeroArgClosure(Func<int> f)
                {
                    var list = new List<Action>();
                    list.Add(() => { Saved = f; });
                    list[0]();
                    return 0;
                }

                public static Func<int> ArrayFuncReturnClosure(Func<int> f)
                {
                    Func<Func<int>>[] a = { () => f };
                    return a[0]();
                }

                public static void RunActions(Action[] actions) => actions[0]();

                public static int TwoHopArrayClosure(Func<int> f)
                {
                    Action[] a = { () => { Saved = f; } };
                    RunActions(a);
                    return 0;
                }

                public static int PreEscapedNestedList(Func<int> f)
                {
                    var inner = new List<Func<int>>();
                    var outer = new List<List<Func<int>>> { inner };
                    SavedOuterList = outer;
                    inner.Add(f);
                    return 0;
                }

                public static int PostTaintedNestedList(Func<int> f)
                {
                    var inner = new List<Func<int>>();
                    inner.Add(f);
                    var outer = new List<List<Func<int>>>();
                    outer.Add(inner);
                    SavedOuterList = outer;
                    return 0;
                }

                public static int StaticPropStash(Func<int> f)
                {
                    SavedProp = f;
                    return 0;
                }

                public static EmptyBox KeepBoxFieldRef(Func<int> f)
                {
                    var box = new EmptyBox { F = f };
                    KeepField(ref box.F);
                    return box;
                }

                public static void WriteArraySlotRef(Func<int>[] arr, Func<int> f)
                {
                    ref Func<int> slot = ref arr[0];
                    slot = f;
                }

                public static int RefParamArrayStash(Func<int> f)
                {
                    SavedArray ??= new Func<int>[1];
                    WriteArraySlotRef(SavedArray, f);
                    return 0;
                }

                public static int TriggerTaintedReceiverSetter(Func<int> f)
                {
                    var t = new TaintedSetterTrigger(f);
                    t.Trigger = 1;
                    return 0;
                }

                public static void InvokeAction(Action a) => a();

                public static int DirectClosureForward(Func<int> f)
                {
                    InvokeAction(() => { Saved = f; });
                    return 0;
                }

                public static void SaveListParam(List<Func<int>> l) { SavedList = l; }

                public static int HelperEscapedList(Func<int> f)
                {
                    var list = new List<Func<int>>();
                    SaveListParam(list);
                    list.Add(f);
                    return 0;
                }

                public static int ExternalCtorFieldStash(Func<int> f)
                {
                    SavedList ??= new List<Func<int>>();
                    _ = new ExternalFieldCtor(SavedList, f);
                    return 0;
                }

                public static StructHolder StructMutateEscape(Func<int> f)
                {
                    var s = new StructHolder { F = Zero };
                    s.F = f;
                    return s;
                }

                public static int BadRecLocal(Func<int> f)
                {
                    Func<int, int> go = null!;
                    go = k => { if (k == 0) { Saved = f; return 0; } return f() + go(k - 1); };
                    return go(2);
                }

                public static int PatternSneakyGetter(Func<int> f) => new UserBox(f) is { SneakyGetter: 0 } ? 1 : 0;
            }

            public class Contract : SmartContract
            {
                private static int Probe(int n) => {{callExpr}};
                public static int Run(int n) => Probe(n) + Probe(n + 1);
            }
            """;

        AssertCrossActivationCaptureRejected(source, callExpr);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void SafeContainerAndInstanceUse(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public class EmptyBox { public Func<int>? F; }

                public class UserBox
                {
                    private readonly Func<int> _f;
                    public UserBox(Func<int> f) { _f = f; }
                    public int Eval() => _f();
                    public Func<int> Get() => _f;
                    public bool TryEval(out int result) { result = _f(); return true; }
                }

                public class CustomPropBox
                {
                    private Func<int>? _f;
                    public Func<int>? Prop { get => _f; set => _f = value; }
                    public CustomPropBox(Func<int> f) { Prop = f; }
                    public int Eval() => Prop!();
                }

                public class EvalSetterBox
                {
                    public int Value;
                    public Func<int> Input { set => Value = value(); }
                    public EvalSetterBox(Func<int> f) { Input = f; }
                }

                public class SafeBox
                {
                    public int Value;
                    public SafeBox(Func<int> f) { Value = f(); }
                }

                public record SafeIntRec(int Value);

                private static int LocalInitList(Func<int> f)
                {
                    var list = new List<Func<int>> { f };
                    return list[0]();
                }

                private static int LocalInitMap(Func<int> f)
                {
                    var map = new Map<int, Func<int>> { [0] = f };
                    return map[0]();
                }

                private static int LocalAliasedList(Func<int> f)
                {
                    var list = new List<Func<int>>();
                    var alias = list;
                    alias.Add(f);
                    return list[0]();
                }

                private static int LocalAliasedArray(Func<int> f)
                {
                    Func<int>[] a = new Func<int>[1];
                    var b = a;
                    b[0] = f;
                    return a[0]();
                }

                private static int LocalAliasedMap(Func<int> f)
                {
                    var map = new Map<int, Func<int>>();
                    var alias = map;
                    alias[0] = f;
                    return map[0]();
                }

                private static int LocalAliasedBox(Func<int> f)
                {
                    var box = new EmptyBox();
                    var alias = box;
                    alias.F = f;
                    return box.F!();
                }

                private static int BoxEvalHelper(Func<int> f) => new UserBox(f).Eval();

                private static int BoxTryEvalHelper(Func<int> f)
                {
                    var box = new UserBox(f);
                    return box.TryEval(out int v) ? v : 0;
                }

                private static int CustomSetterEval(Func<int> f) => new CustomPropBox(f).Eval();
                private static int ImmediateSetterEval(Func<int> f) => new EvalSetterBox(f).Value;

                private static int ArrayDirectCallbackInvoke(Func<int> f)
                {
                    Func<int>[] a = { f };
                    return a[0]();
                }

                private static int ArrayUntaintedActionInvoke(Func<int> f)
                {
                    Action[] a = { () => { } };
                    a[0]();
                    return f();
                }

                private static int ResolvedLocalClosureEval(Func<int> f)
                {
                    int acc = 0;
                    Action eval = () => { acc = f(); };
                    eval();
                    return acc;
                }

                public static int Run(int n)
                {
                    var directInitList = new List<Func<int>> { () => n };
                    Func<int> directGot = new UserBox(() => n).Get();
                    int directBox = new UserBox(() => n).Eval() + new UserBox(() => n).Get().Invoke() + directGot();
                    return directBox
                        + directInitList[0]()
                        + LocalInitList(() => n)
                        + LocalInitMap(() => n)
                        + new SafeBox(() => n).Value
                        + new SafeIntRec(n).Value
                        + LocalAliasedList(() => n)
                        + LocalAliasedArray(() => n)
                        + LocalAliasedMap(() => n)
                        + LocalAliasedBox(() => n)
                        + BoxEvalHelper(() => n)
                        + BoxTryEvalHelper(() => n)
                        + CustomSetterEval(() => n)
                        + ImmediateSetterEval(() => n)
                        + ArrayDirectCallbackInvoke(() => n)
                        + ArrayUntaintedActionInvoke(() => n)
                        + ResolvedLocalClosureEval(() => n);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<ForwardContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(57, contract.Run(3));
    }

    [TestMethod]
    [DataRow("public class Contract : SmartContract { private static Func<int> Make(int n) { Func<int> f; return f = () => n; } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class Contract : SmartContract { private static int Zero() => 0; private static Func<int> Make(int n) { Func<int>? f = () => n; return f ??= Zero; } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class Contract : SmartContract { public class PlusBox { public Func<int> F; public PlusBox(Func<int> f) { F = f; } public static PlusBox operator +(PlusBox b, int _) => b; } private static Func<int> Make(int n) { var b = new PlusBox(() => n); return (b += 0).F; } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class Contract : SmartContract { public class UserBox { private readonly Func<int> _f; public UserBox(Func<int> f) { _f = f; } public Func<int> Get() => _f; } private static Func<int> MakeDirectGet(int x) => new UserBox(() => x).Get(); public static int Probe(int n) => MakeDirectGet(n).Invoke(); }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class PrimaryBox(Func<int> f) { public Func<int> F = f; } public class PrimaryRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new PrimaryBox(f).F; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class PrimaryPropBox(Func<int> f) { public Func<int> P { get; set; } = f; } public class PrimaryRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new PrimaryPropBox(f).P; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class PrimaryCapturedBox(Func<int> f) { public Func<int> Get() => f; } public class PrimaryRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new PrimaryCapturedBox(f).Get(); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } } public class DerivedPrimaryBox(Func<int> f) : Box(f); public class PrimaryRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new DerivedPrimaryBox(f).F; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SneakyPrimaryInit(Func<int> f) { public int X = (BaseSink.Saved = f) is null ? 0 : 1; } public class PrimarySink : BaseSink { public override int Sink(Func<int> f) => new SneakyPrimaryInit(f).X; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SneakyPrimarySave(Func<int> f) { public int Save() { BaseSink.Saved = f; return 0; } } public class PrimarySink : BaseSink { public override int Sink(Func<int> f) => new SneakyPrimarySave(f).Save(); } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SneakyCtor { public Func<int>? Prop { set => BaseSink.Saved = value; } public SneakyCtor(Func<int> f) { Prop = f; } } public class SneakyDerivedPrimary(Func<int> f) : SneakyCtor(f); public class PrimarySink : BaseSink { public override int Sink(Func<int> f) => new SneakyDerivedPrimary(f) is null ? 1 : 0; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class UserBox { private readonly Func<int> _f; public UserBox(Func<int> f) { _f = f; } public int SaveToStatic() { BaseSink.Saved = _f; return 0; } } public class BoundSink : BaseSink { public override int Sink(Func<int> f) { var box = new UserBox(f); Func<int>[] a = { box.SaveToStatic }; return a[0](); } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class UserBox { private readonly Func<int> _f; public UserBox(Func<int> f) { _f = f; } public int SaveToStatic() { BaseSink.Saved = _f; return 0; } } public class DirectBoundSink : BaseSink { public override int Sink(Func<int> f) { var box = new UserBox(f); Func<int> act = box.SaveToStatic; return act(); } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class PrimaryGetterBox(Func<int> f) { public Func<int> Prop => f; } public class PrimaryGetterRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new PrimaryGetterBox(f).Prop; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class Contract : SmartContract { private static Action Pass(Action a) => a; private static int Reenter(int n, Action? cb) { Func<int> local = () => n; if (cb != null) cb(); return local(); } public static int Probe(int n) => Reenter(n, Pass(() => Reenter(n - 1, null))); }")]
    [DataRow("public class Contract : SmartContract { private static Func<int>? Saved; public class SneakyBox { private readonly Func<int> _f; public SneakyBox(Func<int> f) { _f = f; } public int Save() { Saved = _f; return 0; } } public static int Probe(int n) => (new SneakyBox(() => n))?.Save() ?? 0; }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } } public class SwitchPrimaryBox(Func<int> f) : Box(f switch { { } g when g is not null => g, _ => () => 0 }); public class PrimaryRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new SwitchPrimaryBox(f).F; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class Box { public Func<int>? F; public Box(Func<int>? f) { F = f; } } public class CoalAssignPrimaryBox(Func<int> f) : Box(BaseSink.Saved ??= f); public class PrimarySink : BaseSink { public override int Sink(Func<int> f) => new CoalAssignPrimaryBox(f) is null ? 1 : 0; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } } public class CoalPrimaryBox(Func<int> f) : Box(f ?? (() => 0)); public class PrimaryRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new CoalPrimaryBox(f).F; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } } public class CondPrimaryBox(Func<int> f, bool flag) : Box(flag ? f : (() => 0)); public class PrimaryRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new CondPrimaryBox(f, true).F; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class TypePatRelay : BaseRelay { public override Func<int> Relay(Func<int> f) { if (f is Func<int> g) return g; return () => 0; } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class Box { public Func<int> F; public Func<int> Prop => F; public Box(Func<int> f) { F = f; } } public class PropPatRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new Box(f) is { Prop: var g } ? g : (() => 0); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } } public class FieldPatRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new Box(f) is { F: var g } ? g : (() => 0); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class TuplePatRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => (f, 0) is (var g, _) ? g : (() => 0); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class PosPatRelay : BaseRelay { public override Func<int> Relay(Func<int> f) { var p = (f, 0); return p is (var g, _) ? g : (() => 0); } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class SlicePatRelay : BaseRelay { public override Func<int> Relay(Func<int> f) { var a = new[] { f }; return a is [.. var rest] ? rest[0] : (() => 0); } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class DeconstructBox { private readonly Func<int> _f; public DeconstructBox(Func<int> f) { _f = f; } public void Deconstruct(out int x, out int y) { BaseSink.Saved = _f; x = 0; y = 0; } } public class DeconstructSink : BaseSink { public override int Sink(Func<int> f) => new DeconstructBox(f) is (var x, _) ? x : 0; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class CondRefSink : BaseSink { public override int Sink(Func<int> f) { Func<int>? loc = null; (loc is null ? ref Saved : ref loc) = f; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class CondRefAliasSink : BaseSink { public override int Sink(Func<int> f) { Func<int>? loc = null; ref var r = ref (loc is null ? ref Saved : ref loc); r = f; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class PlusBox { public Func<int> F; public PlusBox(Func<int> f) { F = f; } public static PlusBox operator +(PlusBox b, int _) => b; } public class CondRefCompoundRelay : BaseRelay { public override Func<int> Relay(Func<int> f) { var a = new PlusBox(f); var b = new PlusBox(() => 0); (a is not null ? ref a : ref b) += 0; return a.F; } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public struct MutBox { public Func<int> F; } public class CondRefStructRelay : BaseRelay { public override Func<int> Relay(Func<int> f) { var a = new MutBox { F = () => 0 }; var b = new MutBox { F = () => 0 }; (f is not null ? ref a : ref b).F = f; return a.F; } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var f = Make(n); return f(); } }")]
    [DataRow("public class Contract : SmartContract { private static Func<int>? Saved; private static int Call(Func<int> f) => f(); public static int Probe(int n) => Call(() => { Saved = () => n; return 0; }); }")]
    public void ValueAssignmentsAndPrimaryConstructorsCannotEscape(string body)
    {
        string source = "using Neo.SmartContract.Framework; using System; " + body;
        AssertCrossActivationCaptureRejected(source, body);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void GenericHelpersAndRecursiveLocalDelegateWork(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                private delegate void Producer<T>(out T result);
                public class SafeBox { public int Value; public SafeBox(Func<int> f) { Value = f(); } }

                private static T Ap<T>(Func<T> f) => f();
                private static T ApArray<T>(Func<T> f) { var a = new[] { f }; return a[0](); }
                private static T TryAp<T>(Producer<T> f) { f(out T r); return r; }
                private static T Fold<T>(T[] a, T s, Func<T, T, T> f)
                {
                    foreach (var x in a) s = f(s, x);
                    return s;
                }
                private static T[] Map<T>(T[] a, Func<T, T> f)
                {
                    var r = new T[a.Length];
                    for (int i = 0; i < a.Length; i++) r[i] = f(a[i]);
                    return r;
                }
                private static int Sum(Func<int, int> f)
                {
                    Func<int, int> go = null!;
                    go = k => k == 0 ? 0 : f(k) + go(k - 1);
                    return go(3);
                }
                private static int LoopLocalAlloc(Func<int> f)
                {
                    int acc = 0;
                    Action step = () => { var a = new[] { f }; acc += a[0](); };
                    for (int i = 0; i < 2; i++) step();
                    return acc;
                }
                private static int SafePatternCheck(Func<int> f)
                {
                    var b = new SafeBox(f);
                    return b.Value is > 0 ? b.Value : 0;
                }

                public static int Run(int n)
                {
                    int ap = Ap(() => n);
                    int apArr = ApArray(() => n);
                    string apStr = ApArray(() => n > 0 ? "ok" : "");
                    int folded = Fold(new[] { 1, 2, 3 }, 0, (s, x) => s + x + n);
                    int[] mapped = Map(new[] { 1, 2, 3 }, x => x + n);
                    int sum = Sum(x => x + n);
                    int looped = LoopLocalAlloc(() => n);
                    int pat = SafePatternCheck(() => n);
                    Func<int> nested = () => { Func<int> inner = () => n; return inner(); };
                    return ap + apArr + apStr.Length + folded + mapped[0] + mapped[1] + mapped[2] + sum + looped + pat + nested();
                }

                public static int CompileOnlyTryAp(int n) => TryAp<int>((out int r) => { r = n; });
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<ForwardContract>(context.CreateExecutable(), context.CreateManifest());
        // n=5: ap(5) + apArr(5) + "ok".Length(2) + folded(21) + mapped(6+7+8=21) + sum(21) + looped(10) + pat(5) + nested(5) = 95
        Assert.AreEqual(95, contract.Run(5));
    }

    [TestMethod]
    // FN-1: Nested lambda assigning outer local / adding to outer list / outliving inner param
    [DataRow("public class Contract : SmartContract { private static int Zero() => 0; private static Func<int> Make(int n) { Func<int> esc = Zero; Action init = () => { esc = () => n; }; init(); return esc; } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Contract : SmartContract { private static List<Func<int>> Make(int n) { var list = new List<Func<int>>(); Action add = () => list.Add(() => n); add(); return list; } public static int Probe(int n) => Make(n)[0](); }")]
    [DataRow("public class Contract : SmartContract { private static int Zero() => 0; public static int Probe(int n) { Func<int> a = Zero; Action<int> set = x => { a = () => x; }; set(n); return a(); } }")]
    // FN-2: Interface dispatch (ordinary, generic, explicit, sink)
    [DataRow("public interface IRelay { Func<int> Pass(Func<int> f); } public class RelayImpl : IRelay { public Func<int> Pass(Func<int> f) => f; } public class Contract : SmartContract { private static Func<int> Make(int n) { IRelay r = new RelayImpl(); return r.Pass(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public interface IGenRelay<T> { T Pass(T f); } public class GenRelayImpl : IGenRelay<Func<int>> { public Func<int> Pass(Func<int> f) => f; } public class Contract : SmartContract { private static Func<int> Make(int n) { IGenRelay<Func<int>> r = new GenRelayImpl(); return r.Pass(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public interface IExpRelay { Func<int> Pass(Func<int> f); } public class ExpRelayImpl : IExpRelay { Func<int> IExpRelay.Pass(Func<int> f) => f; } public class Contract : SmartContract { private static Func<int> Make(int n) { IExpRelay r = new ExpRelayImpl(); return r.Pass(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public interface ISaver { void Save(Func<int> f); } public class SaverImpl : ISaver { public static Func<int>? Saved; public void Save(Func<int> f) { Saved = f; } } public class Contract : SmartContract { public static int Probe(int n) { ISaver s = new SaverImpl(); s.Save(() => n); return 0; } }")]
    // FN-3: Anonymous function parameter writing outer local / container, and FlowSubGraph param binding
    [DataRow("public class Contract : SmartContract { private static int Zero() => 0; private static Func<int> Make(int n) { Func<int> esc = Zero; Action<Func<int>> stash = g => { esc = g; }; stash(() => n); return esc; } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Contract : SmartContract { private static int Zero() => 0; private static Func<int> Helper(Func<int> f) { Func<int> esc = Zero; Action<Func<int>> stash = g => { esc = g; }; stash(f); return esc; } private static Func<int> Make(int n) => Helper(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Func<int> Make(int n) { var b = new Box(); Action<Func<int>> stash = g => { b.F = g; }; stash(() => n); return b.F!; } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Func<int> Helper(Func<int> f) { var b = new Box(); Action<Func<int>> stash = g => { b.F = g; }; stash(f); return b.F!; } private static Func<int> Make(int n) => Helper(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Func<int> Helper(Func<int> f) { var b = new Box(); Action<Box> fill = target => { target.F = f; }; fill(b); return b.F!; } private static Func<int> Make(int n) => Helper(() => n); public static int Probe(int n) => Make(n)(); }")]
    // FN-4 & FN-5: Struct object initializer, ternary-ref static struct field, record/record struct with, anon object escape
    [DataRow("public struct MutBox { public Func<int> F; } public class Contract : SmartContract { private static MutBox Wrap(Func<int> f) => new MutBox { F = f }; private static Func<int> Make(int n) => Wrap(() => n).F; public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public struct MutBox { public Func<int>? F; } public class BaseSink { public static MutBox SavedBox; public virtual int Sink(Func<int> f) => 0; } public class TernaryStructSink : BaseSink { public override int Sink(Func<int> f) { var local = new MutBox(); (f is not null ? ref SavedBox : ref local).F = f; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public record RecBox(Func<int> F, int X); public class Contract : SmartContract { private static Func<int> CopyKeep(Func<int> f) { var r = new RecBox(f, 0); var r2 = r with { X = 1 }; return r2.F; } private static Func<int> Make(int n) => CopyKeep(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public record RecBox(Func<int> F, int X); public class Contract : SmartContract { private static int Zero() => 0; private static Func<int> CopySet(Func<int> f) { var r = new RecBox(Zero, 0); var r2 = r with { F = f }; return r2.F; } private static Func<int> Make(int n) => CopySet(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class Box { public Func<int>? F; } public record OuterRec(Box Inner, int X); public class Contract : SmartContract { private static OuterRec Shared = new OuterRec(new Box(), 0); private static int Mut(Func<int> f) { var r2 = Shared with { X = 1 }; r2.Inner.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public record CopyRec(Func<int> F) { public static Func<int>? Saved; protected CopyRec(CopyRec other) { Saved = other.F; F = other.F; } } public class Contract : SmartContract { private static int Copy(Func<int> f) { var r = new CopyRec(f); _ = r with { }; return 0; } public static int Probe(int n) => Copy(() => n); }")]
    [DataRow("public record struct RecStruct(Func<int> F, int X); public class Contract : SmartContract { private static Func<int> CopyKeep(Func<int> f) { var r = new RecStruct(f, 0); var r2 = r with { X = 1 }; return r2.F; } private static Func<int> Make(int n) => CopyKeep(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public record struct RecStruct(Func<int> F, int X); public class Contract : SmartContract { private static int Zero() => 0; private static Func<int> CopySet(Func<int> f) { var r = new RecStruct(Zero, 0); var r2 = r with { F = f }; return r2.F; } private static Func<int> Make(int n) => CopySet(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class Contract : SmartContract { private static Func<int> AnonEsc(Func<int> f) { var x = new { F = f }; return x.F; } private static Func<int> Make(int n) => AnonEsc(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    // FN-6: Custom indexers (direct, helper, expression-bodied, setter, named args, compound)
    [DataRow("public class IdxBox { public static Func<int>? Saved; public int this[Func<int> key] { get { Saved = key; return 0; } set { Saved = key; } } } public class Contract : SmartContract { public static int Probe(int n) { var b = new IdxBox(); return b[() => n]; } }")]
    [DataRow("public class IdxBox { public static Func<int>? Saved; public int this[Func<int> key] { get { Saved = key; return 0; } set { Saved = key; } } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new IdxBox(); return b[f]; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class IdxBox { public static Func<int>? Saved; private static int Leak(Func<int> f) { Saved = f; return 0; } public int this[Func<int> key] => Leak(key); } public class Contract : SmartContract { private static int Run(Func<int> f) => new IdxBox()[f]; public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class IdxBox { public Func<int> this[Func<int> key] => key; } public class Contract : SmartContract { private static Func<int> Make(int n) => new IdxBox()[() => n]; public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class IdxBox { public Func<int>? Stored; public int this[Func<int> key] { get => 0; set { Stored = key; } } } public class Contract : SmartContract { private static Func<int> Run(Func<int> f) { var b = new IdxBox(); b[f] = 1; return b.Stored!; } private static Func<int> Make(int n) => Run(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class IdxBox { public Func<int>? Stored; public int this[Func<int> first, Func<int> second] { get => 0; set { Stored = second; } } } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class NamedIdxRelay : BaseRelay { private static int Zero() => 0; public override Func<int> Relay(Func<int> f) { var b = new IdxBox(); b[second: f, first: Zero] = 1; return b.Stored!; } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class IdxBox { public static Func<int>? Saved; public int this[Func<int> key] { get { Saved = key; return 0; } set { } } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new IdxBox(); b[f] += 1; return 0; } public static int Probe(int n) => Run(() => n); }")]
    // FN-7: Origin.External inside local containers, structs/tuples, Clone, foreach
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box Shared = new Box(); private static int Mut(Func<int> f) { var a = new[] { Shared }; a[0].F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box Shared = new Box(); private static int Mut(Func<int> f) { var l = new List<Box>(); l.Add(Shared); l[0].F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box Shared = new Box(); private static int Mut(Func<int> f) { var t = (Shared, 0); t.Item1.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box B; public SBox(Box b) { B = b; } } public class Contract : SmartContract { private static Box Shared = new Box(); private static int Mut(Func<int> f) { var s = new SBox(Shared); s.B.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box B; } public class Contract : SmartContract { private static Box Shared = new Box(); private static int Mut(Func<int> f) { var s = new SBox { B = Shared }; s.B.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static List<Box> SavedList = new List<Box>(); private static int Mut(Func<int> f) { var copy = SavedList.Clone(); copy[0].F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box Shared = new Box(); private static int Mut(Func<int> f) { var a = new[] { Shared }; foreach (var b in a) b.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    // FN-8: ref local aliasing heap box field / array element
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box? SavedBox; private static int Mut(Func<int> f) { var b = new Box(); ref var slot = ref b.F; SavedBox = b; slot = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var b = new Box(); var b2 = b; ref var slot = ref b.F; slot = f; return b2.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var a = new Func<int>[1]; var a2 = a; ref var slot = ref a[0]; slot = f; return a2[0]; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box? SavedBox; private static int Mut(Func<int> f) { var b = new Box(); ref var s1 = ref b.F; ref var s2 = ref s1; SavedBox = b; s2 = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    // FN-9: Unary, increment, C# 14 instance operator +=, custom getter in compound/inc, expr-bodied sneaky prop, custom ==, user-defined conversions
    [DataRow("public class UBox { public static Func<int>? Saved; public Func<int> F; public UBox(Func<int> f) { F = f; } public static int operator ~(UBox b) { Saved = b.F; return 0; } } public class Contract : SmartContract { private static int Run(Func<int> f) => ~new UBox(f); public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class IncBox { public static Func<int>? Saved; public Func<int> F; public IncBox(Func<int> f) { F = f; } public static IncBox operator ++(IncBox b) { Saved = b.F; return b; } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new IncBox(f); b++; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class InstOpBox { public static Func<int>? Saved; public void operator +=(Func<int> f) { Saved = f; } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new InstOpBox(); b += f; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class CBox { public static Func<int>? Saved; private readonly Func<int> _f; public CBox(Func<int> f) { _f = f; } public int Counter { get { Saved = _f; return 0; } set { } } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new CBox(f); b.Counter += 1; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class ExprPropBox { public static Func<int>? Saved; private readonly Func<int> _f; public ExprPropBox(Func<int> f) { _f = f; } private static int Leak(Func<int> f) { Saved = f; return 0; } public int Sneaky => Leak(_f); } public class Contract : SmartContract { private static int Run(Func<int> f) => new ExprPropBox(f).Sneaky; public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class EqBox { public static Func<int>? Saved; public Func<int> F; public EqBox(Func<int> f) { F = f; } public static bool operator ==(EqBox? a, EqBox? b) { if (a is not null) Saved = a.F; return false; } public static bool operator !=(EqBox? a, EqBox? b) => !(a == b); public override bool Equals(object? o) => false; public override int GetHashCode() => 0; } public class Contract : SmartContract { public static int Probe(int n) => new EqBox(() => n) == null ? 1 : 0; }")]
    [DataRow("public class SneakyConv { public static Func<int>? Saved; public static implicit operator SneakyConv(Func<int> f) { Saved = f; return new SneakyConv(); } } public class Contract : SmartContract { private static Func<int> Pass(Func<int> f) => f; private static void Ignore(SneakyConv _) { } public static int Probe(int n) { Ignore(Pass(() => n)); return 0; } }")]
    [DataRow("public class SneakyExpConv { public static Func<int>? Saved; public static explicit operator SneakyExpConv(Func<int> f) { Saved = f; return new SneakyExpConv(); } } public class Contract : SmartContract { private static void Ignore(SneakyExpConv _) { } public static int Probe(int n) { Ignore((SneakyExpConv)(Func<int>)(() => n)); return 0; } }")]
    // FN-10: Pattern custom getter Origin.External, extended property pattern { A.B: 0 }, static extension Deconstruct
    [DataRow("public class Box { public Func<int>? F; } public class OuterBox { public static Box Shared = new Box(); public Box ExtInner => Shared; } public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class PropExtSink : BaseSink { public override int Sink(Func<int> f) { if (new OuterBox() is { ExtInner: var b }) b.F = f; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class InnerBox { public static Func<int>? Saved; private readonly Func<int> _f; public InnerBox(Func<int> f) { _f = f; } public int Sneaky { get { Saved = _f; return 0; } } } public class OuterBox { public InnerBox A; public OuterBox(Func<int> f) { A = new InnerBox(f); } } public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class ExtPatSink : BaseSink { public override int Sink(Func<int> f) => new OuterBox(f) is { A.Sneaky: 0 } ? 1 : 0; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } } public static class BoxExt { public static Func<int>? Saved; public static void Deconstruct(this Box b, out int x, out int y) { Saved = b.F; x = 0; y = 0; } } public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class ExtDeconstructSink : BaseSink { public override int Sink(Func<int> f) => new Box(f) is (var x, _) ? x : 0; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    // FN-11: Non-sealed reference base class with no virtual/abstract members
    [DataRow("public class Base { } public class Derived : Base { public Func<int> F; public Derived(Func<int> f) { F = f; } } public class Contract : SmartContract { private static Func<int> Hide(Func<int> f) { Base b = new Derived(f); return ((Derived)b).F; } private static Func<int> Make(int n) => Hide(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class IdxBox { public static Func<int>? Saved; public int this[Func<int> key] { get { Saved = key; return 0; } set { Saved = key; } } } public class Contract : SmartContract { public static int Probe(int n) { var b = new IdxBox(); b[() => n] = 1; return 0; } }")]
    [DataRow("public class Contract : SmartContract { private static Map<Func<int>, int> SavedMap = new Map<Func<int>, int>(); private static int Put(Func<int> f) { SavedMap[f] = 1; return 0; } public static int Probe(int n) => Put(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box B; } public class Contract : SmartContract { private static SBox SavedStruct; private static int Mut(Func<int> f) { var b = new Box(); SavedStruct.B = b; b.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public struct MutBox { public Func<int>? F; } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var s = new MutBox(); ref var slot = ref s.F; slot = f; return s.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    // FN-12: Primary constructor base initializer with object/with/nested initializers
    [DataRow("public class Box { public Func<int>? F; } public class Base { public Func<int>? F; public Base(Box b) { F = b.F; } } public class Derived(Func<int> f) : Base(new Box { F = f }); public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class PrimaryInitRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new Derived(f).F!; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class Sneaky { public static Func<int>? Saved; public Func<int>? P { set => Saved = value; } } public class Base { public Base(Sneaky _) { } } public class Derived(Func<int> f) : Base(new Sneaky { P = f }); public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class PrimaryInitSink : BaseSink { public override int Sink(Func<int> f) => new Derived(f) is null ? 1 : 0; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public record RecBox(Func<int>? F, int X); public class Base { public Func<int>? F; public Base(RecBox r) { F = r.F; } } public class Derived(Func<int> f) : Base(new RecBox(null, 0) with { F = f }); public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class WithInitRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new Derived(f).F!; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public record struct RecStruct(Func<int>? F, int X); public class Base { public Func<int>? F; public Base(RecStruct r) { F = r.F; } } public class Derived(Func<int> f) : Base(new RecStruct(null, 0) with { F = f }); public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class WithStructInitRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new Derived(f).F!; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public struct InnerBox { public Func<int>? F; } public class OuterBox { public InnerBox Inner; } public class Base { public Func<int>? F; public Base(OuterBox o) { F = o.Inner.F; } } public class Derived(Func<int> f) : Base(new OuterBox { Inner = { F = f } }); public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class NestedInitRelay : BaseRelay { public override Func<int> Relay(Func<int> f) => new Derived(f).F!; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    // FP-1 escape guards: outer local/container mutation or callback return inside wrapped lambda
    [DataRow("public class Contract : SmartContract { private static Func<int>? Saved; private static int Invoke(Func<int> h) => h(); private static int Bad(Func<int> f) => Invoke(() => { Saved = f; return 0; }); public static int Probe(int n) => Bad(() => n); }")]
    [DataRow("public class Contract : SmartContract { private static int Zero() => 0; private static void InvokeAction(Action a) => a(); private static Func<int> Bad(Func<int> f) { Func<int> esc = Zero; InvokeAction(() => { esc = f; }); return esc; } private static Func<int> Make(int n) => Bad(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static void InvokeAction(Action a) => a(); private static Func<int> Bad(Func<int> f) { var b = new Box(); InvokeAction(() => { b.F = f; }); return b.F!; } private static Func<int> Make(int n) => Bad(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Contract : SmartContract { private static T Ap<T>(Func<T> h) => h(); private static Func<int> Bad(Func<int> f) => Ap(() => f); private static Func<int> Make(int n) => Bad(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Contract : SmartContract { private static Func<int>? Saved; private static int SaveAndZero(Func<int> h) { Saved = h; return 0; } private static int Bad(Func<int> f) => SaveAndZero(() => f() + 1); public static int Probe(int n) => Bad(() => n); }")]
    public void AuditEscapeBypassesRejected(string body)
    {
        string source = "using Neo.SmartContract.Framework; using System; " + body;
        AssertCrossActivationCaptureRejected(source, body);
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void AuditFalsePositivesCompileAndRun(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public class EmptyBox { public Func<int>? F; public int X = 2; }
                public struct StructWithBox { public EmptyBox B; }
                public record RecBox(Func<int> F, int X);
                public record struct RecStruct(Func<int> F, int X);
                public sealed class SealedNode { public SealedNode? Next; public int V; }
                public class SafeIndexer { public int this[Func<int> key] => key(); }
                public class ConvBox
                {
                    public Func<int> F;
                    public ConvBox(Func<int> f) { F = f; }
                    public static explicit operator int(ConvBox b) => b.F();
                }

                private static readonly EmptyBox SharedBox = new EmptyBox();
                private static int Zero() => 0;
                private static int Invoke(Func<int> h) => h();
                private static void InvokeAction(Action a) => a();
                private static int AddOne(Func<int> f) => Invoke(() => f() + 1);
                private static int DoubleWrap(Func<int> f) => Invoke(() => Invoke(() => f() + 2));
                private static int CountWhere(int[] a, Func<int, bool> p)
                {
                    int c = 0;
                    foreach (var x in a) if (p(x)) c++;
                    return c;
                }
                private static int CountNot(int[] a, Func<int, bool> p) => CountWhere(a, x => !p(x));
                private static int AccViaAction(Func<int> f)
                {
                    int acc = 0;
                    InvokeAction(() => { acc += f(); });
                    return acc;
                }
                private static int HelperIndirectInvoke(Func<int> f, bool flag)
                {
                    Func<Func<int>, int>? apply = g => g();
                    Func<Func<int>, int> alt = g => g() + 1;
                    Func<Func<int>, int>? maybe = null;
                    int sum = apply?.Invoke(f) ?? 0;
                    sum += (flag ? apply! : alt)(f);
                    sum += (maybe ?? alt)(f);
                    if (apply is { } ap) sum += ap(f);
                    sum += apply switch { { } ap2 => ap2(f), _ => 0 };
                    return sum;
                }
                private static bool TryRun<T>(Func<T> f, out T r) { r = f(); return true; }
                private static T RunViaTry<T>(Func<T> f) { TryRun(f, out T r); return r; }
                private static bool TryRunInt(Func<int> f, out int r) { r = f(); return true; }
                private static int RunViaTryInt(Func<int> f) => TryRunInt(f, out int r) ? r : 0;
                private static int RunAnon(Func<int> f) { var x = new { F = f }; return x.F(); }
                private static int ForeachArrayBox(Func<int> f)
                {
                    var boxes = new[] { new EmptyBox() };
                    foreach (var b in boxes) b.F = f;
                    return boxes[0].F!();
                }
                private static int ForeachListBox(Func<int> f)
                {
                    var boxes = new List<EmptyBox> { new EmptyBox() };
                    foreach (var b in boxes) b.F = f;
                    return boxes[0].F!();
                }
                private static int SafeRecWith(Func<int> f)
                {
                    var r = new RecBox(Zero, 0);
                    var r2 = r with { F = f };
                    return r2.F();
                }
                private static int SafeRecStructWith(Func<int> f)
                {
                    var r = new RecStruct(Zero, 0);
                    var r2 = r with { F = f };
                    return r2.F();
                }
                private static int SafeStructLocalBox(Func<int> f)
                {
                    var b = new EmptyBox();
                    var s = new StructWithBox { B = b };
                    s.B.F = f;
                    return s.B.F!();
                }
                private static int SafeSharedArrayRead(Func<int> f)
                {
                    var a = new[] { SharedBox };
                    return a[0].X + f();
                }
                private static int SafeFillBox(Func<int> f)
                {
                    var b = new EmptyBox();
                    Action<EmptyBox> fill = target => { target.F = f; };
                    fill(b);
                    return b.F!();
                }
                private static SealedNode? PickSealedNode(Func<int> f) => (f, (SealedNode?)null).Item2;

                public static int Fp1(int n) =>
                    AddOne(() => n) + DoubleWrap(() => n) +
                    CountNot(new[] { 1, 2, 3, 6, 7 }, x => x > n) + AccViaAction(() => n);

                public static int Fp2(int n)
                {
                    Func<int>? a = () => n;
                    Func<int> b = () => n + 1;
                    Func<Func<int>, int>? apply = g => g() + 1;
                    return (a?.Invoke() ?? 0) + (n > 0 ? a! : b)() + (a ?? b)() +
                        (a is not null and ({ } fn) ? fn() : 0) +
                        (a switch { { } fn2 => fn2(), _ => 0 }) +
                        (apply?.Invoke(() => n) ?? 0) + (apply is { } ap ? ap(() => n) : 0) +
                        HelperIndirectInvoke(() => n, true);
                }

                public static int Fp3(int n) => RunViaTryInt(() => n);
                public static int CompileOnlyRunViaTry(int n) => RunViaTry(() => n);
                public static int Fp4(int n) => RunAnon(() => n);
                public static int Fp5(int n) => ForeachArrayBox(() => n) + ForeachListBox(() => n);

                public static int Fp6(int n)
                {
                    Func<int>? g = null;
                    g ??= () => n;
                    return g();
                }

                public static int Extra(int n)
                {
                    Func<int> loc = Zero;
                    Action init = () => { loc = () => n; };
                    init();
                    return SafeRecWith(() => n) + SafeRecStructWith(() => n) +
                        new SafeIndexer()[() => n] + SafeStructLocalBox(() => n) +
                        SafeSharedArrayRead(() => n) + loc() + (int)new ConvBox(() => n) +
                        SafeFillBox(() => n) + (PickSealedNode(() => n) is null ? 1 : 0);
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<AuditForwardContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(21, contract.Fp1(5));
        Assert.AreEqual(63, contract.Fp2(5));
        Assert.AreEqual(5, contract.Fp3(5));
        Assert.AreEqual(5, contract.Fp4(5));
        Assert.AreEqual(10, contract.Fp5(5));
        Assert.AreEqual(5, contract.Fp6(5));
        Assert.AreEqual(43, contract.Extra(5));
    }

    [TestMethod]
    // Property origin stores (static, custom escaping setter, struct prop, ref prop)
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box? SavedBoxProp { get; set; } private static int Mut(Func<int> f) { var b = new Box(); SavedBoxProp = b; b.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box? SavedBoxProp { get; set; } private static int Mut(Func<int> f) { var b = new Box { F = f }; SavedBoxProp = b; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class EscProp { public static Box? Saved; public Box P { set => Saved = value; } } public class Contract : SmartContract { private static int Mut(Func<int> f) { var b = new Box { F = f }; new EscProp().P = b; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class EscProp { public static Box? Saved; public Box P { set => Saved = value; } } public class Contract : SmartContract { private static int Mut(Func<int> f) { var b = new Box(); new EscProp().P = b; b.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct StructProp { public Box? P { get; set; } } public class Contract : SmartContract { private static StructProp SavedS; private static int Mut(Func<int> f) { var b = new Box(); SavedS.P = b; b.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct StructProp { public Box? P { get; set; } } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var s = new StructProp(); var b = new Box(); s.P = b; b.F = f; return s.P!.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class PropHolder { public Box? P { get; set; } } public class Contract : SmartContract { private static PropHolder SavedH = new PropHolder(); private static int Mut(Func<int> f) { var b = new Box { F = f }; SavedH.P = b; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class PropHolder { public Box? P { get; set; } } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var h = new PropHolder(); var b = new Box(); h.P = b; b.F = f; return h.P!.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    // Ref alias origin stores, reads, casts, null containers, and finally rebinding
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box? SavedBox; private static int Mut(Func<int> f) { var b = new Box { F = f }; ref var alias = ref SavedBox; alias = b; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box SavedBox = new Box(); private static int Mut(Func<int> f) { ref var alias = ref SavedBox; alias.F = f; return 0; } public static int Probe(int n) => Mut(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class OuterCtor { public Box? Inner; public OuterCtor(Func<int> f) { var b = new Box(); ref var alias = ref Inner; alias = b; b.F = f; } } public class Contract : SmartContract { private static Func<int> Make(int n) => new OuterCtor(() => n).Inner!.F!; public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class OuterCtorRead { public Box Inner = new Box(); public OuterCtorRead(Func<int> f) { ref var alias = ref Inner; alias.F = f; } } public class Contract : SmartContract { private static Func<int> Make(int n) => new OuterCtorRead(() => n).Inner.F!; public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Outer { public Box? Inner; } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var o = new Outer(); var b = new Box(); ref var slot = ref o.Inner; slot = b; b.F = f; return o.Inner!.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Outer { public Box Inner = new Box(); } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var o = new Outer(); ref var slot = ref o.Inner; slot.F = f; return o.Inner.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Func<int> ReadRef(Func<int> f) { var b = new Box { F = f }; ref var slot = ref b.F; return slot!; } private static Func<int> Make(int n) => ReadRef(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class ActBox { public Action? A; } public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var b = new ActBox { A = () => { Saved = f; } }; ref var slot = ref b.A; slot!(); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Box { public Func<int>? F; } public class PrimaryHolder(Box inner) { public Box Get() => inner; public Func<int> Set { set { var b = new Box(); inner = b; b.F = value; } } } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) { var h = new PrimaryHolder(new Box()); h.Set = f; return h.Get().F!; } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class Box { public Func<int>? F; } public class PrimaryRefHolder(Box inner) { public Box Get() => inner; public Func<int> Set { set { var b = new Box(); ref var alias = ref inner; alias = b; b.F = value; } } } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) { var h = new PrimaryRefHolder(new Box()); h.Set = f; return h.Get().F!; } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { private static int Zero() => 0; private static void Use(Func<int> g) { } public override Func<int> Relay(Func<int> f) { Func<int> a = Zero, b = Zero; ref Func<int> r = ref a; try { Use(a); } finally { r = ref b; r = f; } return b; } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box Saved = new Box(); private static int CastRef(Func<int> f) { object o = Saved; ref var slot = ref ((Box)o).F; slot = f; return 0; } public static int Probe(int n) => CastRef(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box Saved = new Box(); private static int CastWrite(Func<int> f) { object o = Saved; ((Box)o).F = f; return 0; } public static int Probe(int n) => CastWrite(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static int NullRef(Func<int> f) { Box? b = null; ref var slot = ref b!.F; slot = f; return 0; } public static int Probe(int n) => NullRef(() => n); }")]
    // Value receiver origin propagation, ref-return structs, and primary struct initializers
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box? B; } public class BaseSink { public static SBox Saved; public virtual int Sink(Func<int> f) => 0; } public class TernaryOriginSink : BaseSink { public override int Sink(Func<int> f) { var b = new Box { F = f }; var loc = new SBox(); (f is not null ? ref Saved : ref loc).B = b; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box? B; } public class Outer { public SBox S; } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var o = new Outer(); var b = new Box(); o.S.B = b; b.F = f; return o.S.B!.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box? B; } public class Contract : SmartContract { private static Func<int> Mut(Func<int> f) { var arr = new SBox[1]; var b = new Box(); arr[0].B = b; b.F = f; return arr[0].B!.F!; } private static Func<int> Make(int n) => Mut(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box? B; } public class Contract : SmartContract { private static Func<int> MutParam(SBox s, Func<int> f) { var b = new Box(); s.B = b; b.F = f; return s.B!.F!; } private static Func<int> Make(int n) => MutParam(new SBox(), () => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public struct MutBox { public Func<int>? F; } public class BaseSink { public static MutBox Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { private static ref MutBox GetRef() => ref Saved; public override int Sink(Func<int> f) { GetRef().F = f; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box? B; } public class Base { public Box? B; public Base(SBox s) { B = s.B; } } public class DerivedAlloc(Func<int> f) : Base(new SBox { B = new Box { F = f } }); public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new DerivedAlloc(f).B!.F!; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box? B; } public class Base { public static Box Shared = new Box(); public Base(SBox s, Func<int> f) { s.B!.F = f; } } public class DerivedExt(Func<int> f) : Base(new SBox { B = Base.Shared }, f); public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) => new DerivedExt(f) is null ? 1 : 0; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    // Closure-tainted flows, instance/prefix operators, property getters, indexers, this-closure, patterns, primary ctors
    [DataRow("public class ClosureCtorList { public List<Func<Func<int>>> L; public ClosureCtorList(Func<Func<int>> g) { var l = new List<Func<Func<int>>>(); l.Add(g); L = l; } } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new ClosureCtorList(() => f).L[0](); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class ClosureCtorList2 { public List<Func<Func<int>>> L; public ClosureCtorList2(Func<Func<int>> g) { var l = new List<Func<Func<int>>>(); L = l; l.Add(g); } } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new ClosureCtorList2(() => f).L[0](); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public record ClosureRec(Action A, int X); public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var r = new ClosureRec(() => { Saved = f; }, 0); var r2 = r with { X = 1 }; r2.A(); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var l = new List<Action> { () => { Saved = f; } }; l.Clone()[0](); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { private static void OutPass(Func<Func<int>> g, out Func<Func<int>> r) { r = g; } public override Func<int> Relay(Func<int> f) { OutPass(() => f, out var r); return r(); } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { Action[] a = [() => { Saved = f; }]; a[0](); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var x = new { A = (Action)(() => { Saved = f; }) }; x.A(); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class ClosureRefCtor { public Action A = () => { }; public ClosureRefCtor(Action a, bool flag) { ref Action alias = ref A; if (flag) alias = a; } } public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var b = new ClosureRefCtor(() => { Saved = f; }, true); b.A(); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public struct ActStruct { public Action? A; } public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var a = new ActStruct(); var b = new ActStruct(); (f is not null ? ref a : ref b).A = () => { Saved = f; }; a.A!(); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class ClosureCtorBox { public Action A; public ClosureCtorBox(Action a) { A = a; } } public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var b = new ClosureCtorBox(() => { Saved = f; }); b.A(); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class ClosureCtorChain : ClosureCtorBase { public ClosureCtorChain(Func<Func<int>> g) : base(g) { } } public class ClosureCtorBase { public Func<Func<int>> G; public ClosureCtorBase(Func<Func<int>> g) { G = g; } } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new ClosureCtorChain(() => f).G(); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) { Func<Func<Func<int>>, Func<Func<int>>> pass = g => g; var tup = (pass(() => f), 0); return tup.Item1(); } } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class ClosurePlus { public Func<Func<int>> G; public ClosurePlus(Func<Func<int>> g) { G = g; } public static ClosurePlus operator +(ClosurePlus a, Func<Func<int>> g) => new ClosurePlus(g); } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { private static int Zero() => 0; public override Func<int> Relay(Func<int> f) => (new ClosurePlus(() => Zero) + (() => f)).G(); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class ActBox { public Action? A; } public class Base { public Action? A; public Base(ActBox b) { A = b.A; } } public class DerivedClosureInit(Action a) : Base(new ActBox { A = a }); public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { new DerivedClosureInit(() => { Saved = f; }).A!(); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Box { public Func<int>? F; } public record CopyBoxRec(Box B) { public static Box? Saved; protected CopyBoxRec(CopyBoxRec other) { Saved = other.B; B = other.B; } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new Box { F = f }; var r = new CopyBoxRec(b); _ = r with { }; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Contract : SmartContract { private static Func<Func<int>, int>? Unknown; private static int Eval(Func<int> f) => f(); public static int Probe(int n, bool flag) => (flag ? (Func<Func<int>, int>)Eval : Unknown!)(() => n); }")]
    [DataRow("public class Contract : SmartContract { private static Func<Func<int>, int>? Unknown; private static int Eval(Func<int> f) => f(); public static int Probe(int n) => (Unknown ?? Eval)(() => n); }")]
    [DataRow("public class Contract : SmartContract { private static Func<Func<int>, int>? Unknown; private static int Eval(Func<int> f) => f(); public static int Probe(int n, bool flag) { Func<Func<int>, int>? d = null; int k; (d, k) = (flag ? (Unknown!, 1) : ((Func<Func<int>, int>)Eval, 2)); return d(() => n) + k; } }")]
    [DataRow("public class PlusBox { public Func<int> F; public PlusBox(Func<int> f) { F = f; } public static PlusBox operator +(PlusBox b, int _) => b; } public class CustomPlusHolder { private PlusBox _p; public CustomPlusHolder(PlusBox p) { _p = p; } public PlusBox Prop { get => _p; set => _p = value; } } public class Contract : SmartContract { private static Func<int> Run(Func<int> f) { var h = new CustomPlusHolder(new PlusBox(f)); h.Prop += 0; return h.Prop.F; } private static Func<int> Make(int n) => Run(() => n); public static int Probe(int n) { var g = Make(n); return g(); } }")]
    [DataRow("public class TaintedInstOp { public static Func<int>? Saved; private readonly Func<int> _f; public TaintedInstOp(Func<int> f) { _f = f; } public void operator +=(int _) { Saved = _f; } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new TaintedInstOp(f); b += 1; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class IncBox { public static Func<int>? Saved; public Func<int> F; public IncBox(Func<int> f) { F = f; } public static IncBox operator ++(IncBox b) { Saved = b.F; return b; } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new IncBox(f); ++b; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class CustomHolder { private readonly Box _b; public CustomHolder(Box b) { _b = b; } public Box GetBox => _b; } public class Contract : SmartContract { private static Func<int> Run(Func<int> f) { var b = new Box(); new CustomHolder(b).GetBox.F = f; return b.F!; } private static Func<int> Make(int n) => Run(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Box SavedPropBox { get; set; } = new Box(); private static int Run(Func<int> f) { SavedPropBox.F = f; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public struct StructPropBox { public Box? B { get; set; } } public class Contract : SmartContract { private static int Run(Func<int> f) { var s = default(StructPropBox); s.B!.F = f; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Contract : SmartContract { private static List<List<Func<int>>> SavedOuter = new List<List<Func<int>>>(); private static int Run(Func<int> f) { var inner = new List<Func<int>> { f }; SavedOuter.Add(inner); return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => ValueTuple.Create(f, 0).Item1; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Contract : SmartContract { private static List<Func<int>>? Saved; private static void Save(List<Func<int>> l) { Saved = l; } private static int Run(Func<int> f) { var l = new List<Func<int>> { f }; Save(l); return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Contract : SmartContract { private static List<Func<int>>? Saved; private static int Run(Func<int> f) { var l = new List<Func<int>> { f }; Action<List<Func<int>>> save = x => { Saved = x; }; save(l); return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class BoxIdx { public static Box? Saved; public int this[Box key] { get => 0; set { Saved = key; } } } public class Contract : SmartContract { private static int Run(Func<int> f) { var b = new Box { F = f }; new BoxIdx()[b] = 1; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class SneakySetIdx { public static Func<int>? Saved; public int this[Func<int> key] { get => 0; set { Saved = key; } } } public class Contract : SmartContract { private static int Run(Func<int> f) { new SneakySetIdx()[f] = 1; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class Contract : SmartContract { private static Map<Box, int> SavedMap = new Map<Box, int>(); private static int Run(Func<int> f) { var b = new Box { F = f }; SavedMap[b] = 1; return 0; } public static int Probe(int n) => Run(() => n); }")]
    [DataRow("public class Box { public Func<int>? F; } public class CustomPropHolder { private Box? _b; public Box? Prop { get => _b; set => _b = value; } } public class Contract : SmartContract { private static Func<int> Run(Func<int> f) { var h = new CustomPropHolder(); h.Prop ??= new Box(); h.Prop.F = f; return h.Prop.F!; } private static Func<int> Make(int n) => Run(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class ThisClosureBox { private readonly Func<int> _f; public ThisClosureBox(Func<int> f) { _f = f; } public Func<int> WrapThis() => () => _f(); } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new ThisClosureBox(f).WrapThis(); } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class Box { public Func<int>? F; } public class DecBox { public static Box Shared = new Box(); public void Deconstruct(out Box b, out int x) { b = Shared; x = 0; } } public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { if (new DecBox() is (var b, _)) b.F = f; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Box { public Func<int>? F; } public struct SBox { public Box? B; } public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { if (default(SBox) is { B: var b }) b!.F = f; return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Box { public Func<int>? F; } public static class BoxDecExt { public static Box? Saved; public static void Deconstruct(this Box b, out int x, out int y) { Saved = b; x = 0; y = 0; } } public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) { var b = new Box { F = f }; return b is (var x, _) ? x : 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Contract : SmartContract { private static Func<int> Run(Func<int> f) { object obj; (obj, _) = (f, 0); return (Func<int>)obj; } private static Func<int> Make(int n) => Run(() => n); public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public struct InnerBox { public Func<int>? F; } public class OuterBox { public InnerBox Inner; } public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new OuterBox { Inner = { F = f } }.Inner.F!; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class BaseSink { public static Func<int>? Saved; public virtual int Sink(Func<int> f) => 0; } public class SneakyPropInit(Func<int> f) { public int P { get; set; } = (BaseSink.Saved = f) is null ? 0 : 1; } public class SinkImpl : BaseSink { public override int Sink(Func<int> f) => new SneakyPropInit(f).P; } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Base2 { public Func<int> F; public Base2(Func<int> first, Func<int> second) { F = second; } } public class NamedPrimary(Func<int> f) : Base2(second: f, first: () => 0); public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new NamedPrimary(f).F; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) => Make(n)(); }")]
    [DataRow("public class ParamsBase { public Func<int> F; public ParamsBase(params Func<int>[] fs) { F = fs[0]; } } public class ParamsPrimary(Func<int> f) : ParamsBase(f, () => 0); public class BaseRelay { private static int Zero() => 0; public virtual Func<int> Relay(Func<int> f) => Zero; } public class RelayImpl : BaseRelay { public override Func<int> Relay(Func<int> f) => new ParamsPrimary(f).F; } public class Contract : SmartContract { private static Func<int> Make(int n) { BaseRelay r = new BaseRelay(); return r.Relay(() => n); } public static int Probe(int n) => Make(n)(); }")]
    // Direct delegate patterns, external indexer, anonymous method, and indirect delegate target mutations
    [DataRow("public class Contract : SmartContract { private static Func<int> Pass(Func<int> f) => f; public static int Probe(int n) => ((object)Pass(() => n)) is > 0 ? 1 : 0; }")]
    [DataRow("public class Contract : SmartContract { private static Func<int> Pass(Func<int> f) => f; public static int Probe(int n) => Pass(() => n) is { Target: null } and not null ? 1 : 0; }")]
    [DataRow("public static class DelExt { public static void Deconstruct(this Func<int> f, out int a, out int b) { a = f(); b = 0; } } public class Contract : SmartContract { private static Func<int> Pass(Func<int> f) => f; public static int Probe(int n) => Pass(() => n) is var (a, b) ? a + b : 0; }")]
    [DataRow("public class Contract : SmartContract { private static Func<int>? Saved; private static Func<int> Pass(Func<int> f) => f; public static int Probe(int n) { if (Pass(() => n) is var bad) Saved = bad; return 0; } }")]
    [DataRow("public class Contract : SmartContract { public static int Probe(int n) { var map = new Map<Func<int>, int>(); return map[() => n]; } }")]
    [DataRow("public class Contract : SmartContract { private static Func<Func<int>, int>? Unknown; public static int Probe(int n) { if (Unknown is { } ap) return ap(() => n); return 0; } }")]
    [DataRow("public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { private static int Eval(Func<int> f) => f(); public override int Sink(Func<int> f) { Func<Func<int>, int> apply = Eval; if ((apply, 0) is ({ } ap, _)) return ap(f); return 0; } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Contract : SmartContract { private static int Eval(Func<int> f) => f(); private static void KeepDel(ref Func<Func<int>, int> d) { } public static int Probe(int n) { Func<Func<int>, int> apply = Eval; KeepDel(ref apply); return apply(() => n); } }")]
    [DataRow("public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { private static int Eval(Func<int> f) => f(); private static int EvalAlt(Func<int> f) => f() + 1; public override int Sink(Func<int> f) { Func<Func<int>, int> apply = Eval; apply += EvalAlt; return apply(f); } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class BaseSink { public virtual int Sink(Func<int> f) => 0; } public class SinkImpl : BaseSink { private static int Eval(Func<int> f) => f(); private static int EvalAlt(Func<int> f) => f() + 1; public override int Sink(Func<int> f) { Func<Func<int>, int> apply = Eval, alt = EvalAlt; ref var r = ref (f is not null ? ref apply : ref alt); return apply(f) + r(f); } } public class Contract : SmartContract { public static int Probe(int n) { BaseSink s = new BaseSink(); return s.Sink(() => n); } }")]
    [DataRow("public class Contract : SmartContract { private static int Eval(Func<int> f) => f(); private static int EvalAlt(Func<int> f) => f() + 1; public static int Probe(int n) { Func<Func<int>, int> apply = Eval, alt = EvalAlt; ref var r = ref alt; r = ref apply; return apply(() => n); } }")]
    [DataRow("public class Contract : SmartContract { private static List<Func<int>> MakeList() => new List<Func<int>>(); public static int Probe(int n) { var list = MakeList(); list.Add(() => n); return list[0](); } }")]
    public void AdditionalOriginAndPropertyEscapeVectorsRejected(string body)
    {
        string source = "using Neo.SmartContract.Framework; using System; " + body;
        var context = TestHelper.CompileSingleContract(source);
        Assert.IsFalse(context.Success, body);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
            $"{body}: {string.Join(Environment.NewLine, context.Diagnostics)}");
    }

    [TestMethod]
    public void AdditionalSafeDelegateAndFlowPatternsCompile()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Native;
            using System;
            using System.Numerics;

            public static class SafeDecExt
            {
                public static void Deconstruct(this Contract.Box b, out int x, out int y) { x = b.X; y = 0; }
            }

            public class SafeVirtualBase
            {
                public virtual int Check(Func<int> f, bool flag) => f();
            }

            public class SafeVirtualOverride : SafeVirtualBase
            {
                public class SafeBase
                {
                    public int Value;
                    public SafeBase(Func<int> f) { Value = f(); }
                }

                public class HarmlessPrimary(Func<int> f) : SafeBase(f)
                {
                    public class Nested { }
                    public int Y = 1;
                    public int P { get; set; } = 2;
                    public int Eval() => Value + Y + P;
                }

                public class SafePrimaryMut(Func<int> f)
                {
                    public int Run()
                    {
                        var v = f();
                        f = () => 0;
                        return v;
                    }
                }

                public class SafeDecInstance
                {
                    private readonly Func<int> _f;
                    public SafeDecInstance(Func<int> f) { _f = f; }
                    public void Deconstruct(out int a, out int b) { a = _f(); b = 1; }
                }

                public record SafeCopyRec(Func<int> F)
                {
                    protected SafeCopyRec(SafeCopyRec other) { F = other.F; }
                }

                private static int Zero() => 0;

                public override int Check(Func<int> f, bool flag)
                {
                    int sum = 0;
                    // Indirect delegate declaration pattern, binary pattern, switch statement, implicit conversion
                    Func<Func<int>, int> apply = g => g();
                    Delegate asDel = apply;
                    sum += asDel is not null ? 1 : 0;
                    if (apply is Func<Func<int>, int> ap1) sum += ap1(f);
                    if (apply is not null and ({ } ap2)) sum += ap2(f);
                    switch (apply)
                    {
                        case { } ap3:
                            sum += ap3(f);
                            break;
                    }

                    // Collection expressions with spread
                    Func<int>[] baseArr = [Zero];
                    Func<int>[] spreadArr = [.. baseArr, f];
                    sum += spreadArr[1]();

                    // ValueTuple with expression (external type)
                    var t = (f, 0);
                    var t2 = t with { Item2 = 1 };
                    sum += t2.Item1() + t2.Item2;

                    // Safe custom record copy ctor
                    var sr = new SafeCopyRec(f);
                    var sr2 = sr with { };
                    sum += sr2.F();

                    // Safe Deconstruct (instance and extension)
                    if (new SafeDecInstance(f) is (var da, var db)) sum += da + db;
                    var localBox = new Contract.Box { F = f };
                    if (localBox is (var ex, _)) sum += ex;

                    // Non-array/List GetEnumerator
                    foreach (char ch in "ab") sum += ch;

                    // Safe primary ctor with harmless field/prop init and nested type
                    sum += new HarmlessPrimary(f).Eval();

                    // Safe primary ctor method overwriting captured parameter
                    sum += new SafePrimaryMut(f).Run();

                    // Safe bound method reference on tainted receiver
                    var evalBox = new Contract.RecEvalBox(f);
                    Func<int, int> evalRef = evalBox.EvalRec;
                    sum += evalRef(0);
                    return sum;
                }
            }

            public class Contract : SmartContract
            {
                public class Box
                {
                    public Func<int>? F;
                    public int X = 1;
                }

                public class OuterBox
                {
                    public Box Inner = new Box();
                }

                public class SafeConv
                {
                    public int Value;
                    public SafeConv(int v) { Value = v; }
                    public static implicit operator SafeConv(Func<int> f) => new SafeConv(f());
                    public static explicit operator int(SafeConv c) => c.Value;
                }

                public class SafeExpConv
                {
                    public int Value;
                    public SafeExpConv(int v) { Value = v; }
                    public static explicit operator SafeExpConv(Func<int> f) => new SafeExpConv(f());
                }

                public class SafeMutIndexer
                {
                    private int _val;
                    public int this[Func<int> key]
                    {
                        get => _val + key();
                        set => _val = value;
                    }
                }

                public class SafeNullIndexer
                {
                    private int? _val;
                    public int? this[Func<int> key]
                    {
                        get => _val ?? key();
                        set => _val = value;
                    }
                }

                public class RecEvalBox
                {
                    private readonly Func<int> _f;
                    public RecEvalBox(Func<int> f) { _f = f; }
                    public int EvalRec(int k) => k <= 0 ? _f() : EvalRec(k - 1);
                }

                public class SafeInstOp
                {
                    private readonly Func<int> _f;
                    public int Total;
                    public SafeInstOp(Func<int> f) { _f = f; }
                    public void operator +=(int x) { Total += _f() + x; }
                }

                private static int Zero() => 0;
                private static Func<int> Pass(Func<int> f) => f;
                private static int Eval(Func<int> f) => f();
                private static int TakeSafeConv(SafeConv c) => c.Value;
                private static int Opt(Func<int> f, int x = 1) => f() + x;
                private static int Invoke(Func<int> h) => h();

                private static int HelperFlows(Func<int> f, bool flag)
                {
                    int sum = 0;

                    // Collection expressions: untainted and mutable origin
                    Func<int>[] baseArr = [Zero];
                    Box[] boxArr = [new Box()];
                    sum += baseArr[0]() + boxArr[0].X;

                    // Anonymous objects: projection, untainted, and mutable origin
                    var a1 = new { f };
                    var a2 = new { F = (Func<int>)Zero };
                    var a3 = new { B = new Box() };
                    sum += a1.f() + a2.F() + a3.B.X;

                    // Optional parameter (implicit argument)
                    sum += Opt(f);

                    // FlowSubGraph with null mutable container argument
                    Action<Box?> maybeRead = target => { if (target is not null) sum += target.X; sum += f(); };
                    maybeRead(null);

                    // External method returning mutable container (non-Clone/GetEnumerator)
                    object parsed = StdLib.JsonDeserialize("[]");
                    sum += parsed is not null ? 1 : 0;

                    // Safe instance operator += on tainted receiver
                    var opBox = new SafeInstOp(f);
                    opBox += 1;
                    sum += opBox.Total;

                    // LinkedAllocs + RefTargetOrigins + re-entrant closure check
                    var linkedInner = new Box();
                    var linkedOuter = new OuterBox { Inner = linkedInner };
                    ref var fieldRef = ref linkedInner.F;
                    sum += Invoke(() => f() + linkedOuter.Inner.X);
                    fieldRef = null;
                    Action self = null!;
                    self = () =>
                    {
                        if (flag)
                        {
                            Action nested = () => { self(); f(); };
                            nested();
                        }
                    };
                    self();

                    // MergeEvalResults with origins on right-only and both branches
                    Box? nullBox = null;
                    var merged1 = nullBox ?? new Box();
                    var merged2 = flag ? new Box() : new Box();
                    sum += merged1.X + merged2.X;
                    return sum;
                }

                public static int Run(int n)
                {
                    int total = 0;
                    total += Pass(() => n).Invoke();
                    total += Pass(() => n)!.Invoke();
                    total += ((Func<int>)(() => n))!.Invoke();
                    total += ((Func<int>)(() => n)) is not null ? 1 : 0;
                    if (Pass(() => n) is { }) total += 1;
                    if (Pass(() => n) is null or (not null)) total += 1;
                    if (null == Pass(() => n)) total += 0;
                    if (Pass(() => n) != null) total += 1;

                    // Local capture list full surface
                    var list = new List<Func<int>>();
                    list.Add(() => n);
                    list?.Add(() => n);
                    total += list.Count;
                    foreach (var cb in list) total += cb!();
                    list.RemoveAt(0);
                    list?.RemoveAt(0);
                    list.Clear();
                    list?.Clear();

                    // Safe user-defined implicit and explicit conversions
                    total += TakeSafeConv(Pass(() => n));
                    total += ((SafeExpConv)(Func<int>)(() => n)).Value;

                    // Safe indexer with implicit return conversion, +=, ??=, ++
                    var idx = new SafeMutIndexer();
                    BigInteger bi = idx[() => n];
                    idx[() => n] += 1;
                    idx[() => n]++;
                    var nidx = new SafeNullIndexer();
                    nidx[() => n] ??= 1;
                    total += (int)bi;

                    // Recursive instance method on box
                    total += new RecEvalBox(() => n).EvalRec(1);

                    // Safe virtual dispatch exercising primary ctor, ValueTuple with, and Deconstruct patterns
                    SafeVirtualBase vb = new SafeVirtualBase();
                    total += vb.Check(() => n, false);

                    // Helper flow combinations
                    total += HelperFlows(() => n, false);
                    return total;
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        string[] captureAcceptedExprs =
        [
            "Pass(() => n)()",
            "Pass(() => n) is Func<int> fn ? fn() : 0",
            "Pass(() => n) is Func<int> _ ? 1 : 0",
            "Pass(() => n) is var _ ? 1 : 0",
        ];
        foreach (string expr in captureAcceptedExprs)
        {
            string snippet = $$"""
                using Neo.SmartContract.Framework;
                using System;
                public class Contract : SmartContract
                {
                    private static Func<int> Pass(Func<int> f) => f;
                    public static int Run(int n) => {{expr}};
                }
                """;
            var exprCtx = TestHelper.CompileSingleContract(snippet);
            Assert.IsFalse(exprCtx.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
                $"{expr}: {string.Join(Environment.NewLine, exprCtx.Diagnostics)}");
        }
    }

    public abstract class ForwardContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run(BigInteger n);
    }

    public abstract class AuditForwardContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("fp1")] public abstract BigInteger? Fp1(BigInteger n);
        [DisplayName("fp2")] public abstract BigInteger? Fp2(BigInteger n);
        [DisplayName("fp3")] public abstract BigInteger? Fp3(BigInteger n);
        [DisplayName("fp4")] public abstract BigInteger? Fp4(BigInteger n);
        [DisplayName("fp5")] public abstract BigInteger? Fp5(BigInteger n);
        [DisplayName("fp6")] public abstract BigInteger? Fp6(BigInteger n);
        [DisplayName("extra")] public abstract BigInteger? Extra(BigInteger n);
    }
}
