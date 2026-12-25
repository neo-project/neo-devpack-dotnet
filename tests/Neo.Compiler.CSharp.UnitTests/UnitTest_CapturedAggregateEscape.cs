// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_CapturedAggregateEscape.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_CapturedAggregateEscape
{
    [TestMethod]
    [DataRow("private static (Func<int>, int) Make(int n) => (() => n, 0); public static int Probe() => Make(3).Item1();")]
    [DataRow("private static (Func<int>, int) Make(int n) { (Func<int>, int) pair = (() => n, 0); return pair; } public static int Probe() => Make(3).Item1();")]
    [DataRow("private static ((int, Func<int>), int) Make(int n) => ((0, () => n), 0); public static int Probe() => Make(3).Item1.Item2();")]
    [DataRow("private static (int, Func<int>) Pass((int, Func<int>) value) => value; private static (int, Func<int>) Make(int n) => Pass((0, () => n)); public static int Probe() => Make(3).Item2();")]
    [DataRow("private static void Store(List<Func<int>> list, int n) { list.Add(() => n); } public static int Probe() { var list = new List<Func<int>>(); Store(list, 3); return list[0](); }")]
    [DataRow("private static void Store(List<Func<int>> list, int n) { var alias = list; alias.Add(() => n); } public static int Probe() { var list = new List<Func<int>>(); Store(list, 3); return list[0](); }")]
    [DataRow("private static List<Func<int>> list = new(); private static void Store(int n) { list.Add(() => n); } public static int Probe() { Store(3); return list[0](); }")]
    [DataRow("private static List<Func<int>> Make(int n) { var list = new List<Func<int>>(); list.Add(() => n); var alias = list; return alias; } public static int Probe() => Make(3)[0]();")]
    [DataRow("private static Func<int> Make(int n) { var list = new List<Func<int>>(); list.Add(() => n); return list[0]; } public static int Probe() => Make(3)();")]
    [DataRow("private static (Func<int>, int) Make(int n) => ValueTuple.Create(() => n, 0); public static int Probe() => Make(3).Item1();")]
    [DataRow("private class Box { public Func<int> Callback; public Box(Func<int> callback) { Callback = callback; } } private static Box Make(int n) => new Box(() => n); public static int Probe() => Make(3).Callback();")]
    [DataRow("private class Box { public Func<int> Callback; public Box(Func<int> callback) { Callback = callback; } } private static Box Make(int n) => new(() => n); public static int Probe() => Make(3).Callback();")]
    [DataRow("private static List<Func<int>>? Saved = new(); private static void Store(int n) { Saved?.Add(() => n); } public static int Probe() { Store(3); return Saved![0](); }")]
    [DataRow("private static List<Func<int>>? Saved = new(); private static List<Func<int>>? MakeList() => Saved; private static void Store(int n) { (MakeList())?.Add(() => n); } public static int Probe() { Store(3); return Saved![0](); }")]
    [DataRow("private static void Store(List<Func<int>>? list, int n) { list?.Add(() => n); } public static int Probe() { var list = new List<Func<int>>(); Store(list, 3); return list[0](); }")]
    [DataRow("private static List<Func<int>> Make(int n) { var list = new List<Func<int>>(); list?.Add(() => n); return list; } public static int Probe() => Make(3)[0]();")]
    [DataRow("private class SubList : List<Func<int>> { public void Store(int n) { Add(() => n); } } public static int Probe() { var s = new SubList(); s.Store(3); return s[0](); }")]
    [DataRow("private class SubList : List<Func<int>> { public void Store(int n) { this.Add(() => n); } } public static int Probe() { var s = new SubList(); s.Store(3); return s[0](); }")]
    [DataRow("private class SubList : List<Func<int>> { public void Store(int n) { base.Add(() => n); } } public static int Probe() { var s = new SubList(); s.Store(3); return s[0](); }")]
    [DataRow("private static Func<int>? Saved; private class SneakyCtor { public Func<int>? Prop { set => Saved = value; } public SneakyCtor(Func<int> f) { Prop = f; } } public static int Probe(int n) { _ = new SneakyCtor(() => n) is null; return Saved!(); }")]
    [DataRow("private static Func<int>? Saved; private class SneakyCtor { public Func<int>? Prop { set => Saved = value; } public SneakyCtor(Func<int> f) { Prop = f; } } public static int Probe(int n) { _ = new SneakyCtor(() => n) == null; return Saved!(); }")]
    public void AggregateCaptureCannotEscape(string members)
    {
        AssertCaptureRejected(Wrap(members));
    }

    [TestMethod]
    [DataRow("Add", "int unused", "Add(0)")]
    [DataRow("Clear", "int unused", "Clear(0)")]
    [DataRow("RemoveAt", "bool unused", "RemoveAt(true)")]
    [DataRow("Count", "", "Count()")]
    public void ListExtensionCannotEscape(string name, string parameter, string call)
    {
        var source = Wrap($"private static List<Func<int>> Make(int n) {{ var list = new List<Func<int>>(); list.Add(() => n); return list.{call}; }} public static int Probe() => Make(3)[0]();") +
            $" public static class Extensions {{ public static List<Func<int>> {name}(this List<Func<int>> list{(parameter.Length == 0 ? "" : ", " + parameter)}) => list; }}";
        AssertCaptureRejected(source);
    }

    private static void AssertCaptureRejected(string source)
    {
        foreach (var optimization in new[] { CompilationOptions.OptimizationType.None, CompilationOptions.OptimizationType.Basic, CompilationOptions.OptimizationType.All })
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsFalse(context.Success, optimization.ToString());
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.CrossActivationCapture),
                $"{optimization}: {string.Join(Environment.NewLine, context.Diagnostics)}");
        }
    }

    [TestMethod]
    [DataRow("public static int Probe(int n) { var list = new List<Func<int>>(); list.Add(() => n); return list[0](); }")]
    [DataRow("public static int Probe(int n) { var list = new List<Func<int>>(); list?.Add(() => n); return list[0](); }")]
    [DataRow("public static int Probe(int n) { var list = new List<Func<int>>(); list.Add(() => n); foreach (var item in list) return item(); return 0; }")]
    [DataRow("private static (Func<int>, int) Make() => (() => 3, 0); public static int Probe() => Make().Item1();")]
    [DataRow("private static void Store(List<Func<int>> list) { list.Add(() => 3); } public static int Probe() { var list = new List<Func<int>>(); Store(list); return list[0](); }")]
    [DataRow("private static int Invoke(Func<int> f) => f(); public static int Probe(int n) => Invoke(() => n);")]
    [DataRow("public static int Probe(int n) { var list = new List<Func<int>>(); list.Add(() => n); list.RemoveAt(0); list.Clear(); list.Add(() => n); return list.Count + list[0](); }")]
    [DataRow("private class Box { public Func<int> Callback; public Box(Func<int> callback) { Callback = callback; } } private static Box Make() => new Box(() => 3); public static int Probe() => Make().Callback();")]
    public void LocalAndNonCapturingDelegatesRemainSupported(string members)
    {
        var context = TestHelper.CompileSingleContract(Wrap(members));
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
    }

    private static string Wrap(string members) =>
        "using Neo.SmartContract.Framework; using System; public class Contract : SmartContract { " + members + " }";
}
