// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ForwardedCapture.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System.Linq;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ForwardedCapture
{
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
    [DataRow("OutStores(() => n)")]
    [DataRow("RefKeeps(() => n)")]
    [DataRow("RefStores(() => n)")]
    [DataRow("Deconstructed(() => n)")]
    [DataRow("RefAlias(() => n)")]
    [DataRow("RefAliasMaybeWrite(() => n, true)")]
    [DataRow("RefAliasReturned(() => n)")]
    [DataRow("RefAliasChain(() => n)")]
    [DataRow("Pair(() => n).Item1")]
    [DataRow("Wrap(() => n)[0]")]
    [DataRow("First(() => n)")]
    [DataRow("Stash(() => n)")]
    [DataRow("AfterLocalInvoke(StashAndZero(() => n)())")]
    [DataRow("new Box(() => n).F")]
    [DataRow("new PropBox(() => n).P")]
    [DataRow("MakePropBox(() => n).P")]
    [DataRow("VirtualRelay(() => n)")]
    [DataRow("AbstractRelay(() => n)")]
    [DataRow("OutRelay(() => n)")]
    [DataRow("OutRefAliasRelay(() => n)")]
    [DataRow("MakeOutDirect(n)")]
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
    public void ForwardedCaptureCannotEscape(string factory)
    {
        string source = $$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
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
                private static Func<int> MakeOutDirect(int x) { Out(() => x, out var r); return r; }
                public class Box { public Func<int> F; public Box(Func<int> f) { F = f; } }
                public class PropBox { public Func<int>? P { get; set; } public PropBox() { } public PropBox(Func<int> f) { P = f; } }
                private static PropBox MakePropBox(Func<int> f) => new PropBox { P = f };
                public class RelayBase { public virtual Func<int> Pass(Func<int> f) => Zero; }
                public class RelayOverride : RelayBase { public override Func<int> Pass(Func<int> f) => f; }
                private static Func<int> VirtualRelay(Func<int> f) { RelayBase r = new RelayOverride(); return r.Pass(f); }
                public abstract class AbstractRelayBase { public abstract Func<int> Pass(Func<int> f); }
                public class AbstractRelayImpl : AbstractRelayBase { public override Func<int> Pass(Func<int> f) => f; }
                private static Func<int> AbstractRelay(Func<int> f) { AbstractRelayBase r = new AbstractRelayImpl(); return r.Pass(f); }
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
                private static Func<int> Make(int n) => {{factory}};

                public static int Run(int n)
                {
                    var a = Make(n);
                    var b = Make(n + 1);
                    return a() * 10 + b();
                }
            }
            """;
        foreach (var optimization in new[] { CompilationOptions.OptimizationType.None,
            CompilationOptions.OptimizationType.Basic, CompilationOptions.OptimizationType.All })
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsFalse(context.Success, $"{optimization}: {factory}");
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
                string.Join(Environment.NewLine, context.Diagnostics));
        }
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

            public class Contract : SmartContract
            {
                private static int Zero() => 0;
                private static Func<int> Pass(Func<int> f) => f;
                private static int Invoke(Func<int> f) => f();
                private static Func<int> Select(Func<int> first, Func<int> second) => second;
                private static Func<int> Other(int n) => Select(() => n, Zero);

                public static int Run(int n)
                {
                    Func<int> local = Pass(() => n);
                    var other = Other(n);
                    var invoked = Pass(() => n).Invoke();
                    var checkedNull = Pass(() => n) is null ? 0 : n;
                    var checkedNotNull = Pass(() => n) is not null ? n : 0;
                    var notNull = null != Pass(() => n) ? n : 0;
                    var eqNull = Pass(() => n) == null ? 0 : n;
                    return local() + Invoke(Pass(() => n)) + other() + invoked + checkedNull + checkedNotNull + notNull + eqNull;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<ForwardContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(21, contract.Run(3));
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
                    var arrayLength = ArrayLength(() => n);
                    return cyclic() + trapped() + applied() + overwritten() + dropped() + later() + failed() +
                        byRef() + outVar() + deconstructedOther() + deconstructedOverwritten() +
                        refAliasOverwritten() + refAliasRebound() + safeBox + pairSecond + arrayLength;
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

    public abstract class ForwardContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run(BigInteger n);
    }
}
