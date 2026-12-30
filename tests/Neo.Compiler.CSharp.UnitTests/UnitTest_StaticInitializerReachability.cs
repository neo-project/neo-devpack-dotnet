// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StaticInitializerReachability.cs file belongs to the neo project and is free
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
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StaticInitializerReachability
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var mode in new[]
        {
            CompilationOptions.OptimizationType.None,
            CompilationOptions.OptimizationType.Basic,
            CompilationOptions.OptimizationType.All
        })
        {
            // A write through another name can invalidate the old value before the fallback.
            yield return [mode, "int? s = 1; ref int? a = ref s; a = null; return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; s = null; return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; ref int? a = ref s; a = 2; return s ?? Helper.Ping();", 2, 0];
            yield return [mode, "int? s = 1, t = 2; ref int? a = ref s; a = ref t; a = null; return s ?? Helper.Ping();", 1, 0];
            yield return [mode, "int? s = 1, t = 2; ref int? a = ref s; ref int? b = ref a; a = ref t; b = null; return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; ref int? a = ref s; Clear(ref a); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; ref int? a = ref s; (a, _) = ((int?)null, 0); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Action clear = () => s = null; clear(); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Action set = () => s = 2; set(); return s ?? Helper.Ping();", 2, 0];
            yield return [mode, "int? s = 1; Action clear = () => s = null; return s ?? Helper.Ping();", 1, 0];
            yield return [mode, "int? s = 1; Action clear = () => { s = null; }; clear(); s = 2; return s ?? Helper.Ping();", 2, 0];
            yield return [mode, "int? s = 1; Action clear = () => { if (!Skip()) s = null; }; clear(); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Call(() => s = null); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Forward(() => s = null); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = null; Action set = () => s = 2; set(); return s ?? Helper.Ping();", 2, 0];
            yield return [mode, "int? s = 1; Action clear = () => s = null; clear?.Invoke(); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Ignore(() => s = null); return s ?? Helper.Ping();", 1, 0];
            yield return [mode, "int? s = 1; ConditionalCall(() => s = null, false); return s ?? Helper.Ping();", 1, 0];
            yield return [mode, "int? s = 1; ConditionalCall(() => s = null, true); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; ConditionalCall(() => { }, true); ConditionalCall(() => s = null, false); return s ?? Helper.Ping();", 1, 0];
            yield return [mode, "int? s = 1; ConditionalCall(() => { }, false); ConditionalCall(() => s = null, true); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Action clear = () => s = null; Action relay = () => clear(); relay(); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Action clear = () => s = null; Action relay = () => clear(); clear = () => { }; relay(); return s ?? Helper.Ping();", 1, 0];
            yield return [mode, "int? s = 1; Action clear = () => s = null; Action relay = () => { if (false) clear(); }; relay(); return s ?? Helper.Ping();", 1, 0];
            yield return [mode, "int? s = 1; Action clear = () => s = null; Action relay = () => { clear.Invoke(); }; relay(); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Action clear = () => s = null; Action relay = () => clear?.Invoke(); relay(); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "int? s = 1; Action<int?> ignore = x => { }; Action relay = () => ignore(s = null); relay(); return s ?? Helper.Boot;", 42, 99];
            yield return [mode, "string? s = \"x\"; Action clear = () => s = null; Action relay = () => clear(); relay(); try { var t = s ?? Fail(); return 1; } catch { return Helper.Ping(); }", 42, 99];
            yield return [mode, "return Rewrite(1);", 42, 99];
            yield return [mode, "return Reset(null);", 2, 0];
            yield return [mode, "int? s = 1; int? rhs = null; s += rhs; try { var t = s ?? throw new Exception(); return 1; } catch { return Helper.Ping(); }", 42, 99];
            yield return [mode, "int? s = 1; int? rhs = 2; s += rhs; try { var t = s ?? throw new Exception(); return 1; } catch { return Helper.Ping(); }", 1, 0];
            yield return [mode, "string? s = \"x\"; ref string? a = ref s; a = null; s ??= Helper.Boot.ToString(); return s == \"42\" ? 42 : 1;", 42, 99];

            // The second call must examine x even if the two argument lists have identical joined text.
            yield return [mode, "_ = Route(\"A|1=String:X\", \"Y\"); return Route(\"A\", \"X|1=String:Y\");", 42, 99];
            yield return [mode, "_ = Route(\"A|1=String:X\", \"Y\"); return Route(\"A\", \"X|1=String:Z\");", 42, 99];

            // The fallback can throw only if it executes.
            yield return [mode, "try { var t = \"x\" ?? Fail(); return 1; } catch { return Helper.Ping(); }", 1, 0];
            yield return [mode, "try { string? s = \"x\"; s ??= Fail(); return 1; } catch { return Helper.Ping(); }", 1, 0];
            yield return [mode, "try { string? s = null; s ??= Fail(); return 1; } catch { return Helper.Ping(); }", 42, 99];
            yield return [mode, "try { string? s = null; var t = s ?? Fail(); return 1; } catch { return Helper.Ping(); }", 42, 99];
            yield return [mode, "try { var t = Fail() ?? \"x\"; return 1; } catch { return Helper.Ping(); }", 42, 99];
            yield return [mode, "try { string? s = Skip() ? \"x\" : null; s ??= Fail(); return 1; } catch { return Helper.Ping(); }", 42, 99];
            yield return [mode, "string? s = \"x\"; try { while (true) { s ??= Fail(); s = null; } } catch { return Helper.Ping(); }", 42, 99];

            // The old target must survive only when the right operand is skipped.
            yield return [mode, "Func<int> f = () => Helper.Ping(); bool b = true && (f = () => 1) != null; return f();", 1, 0];
            yield return [mode, "Func<int> f = () => Helper.Ping(); bool b = false && (f = () => 1) != null; return f();", 42, 99];
            yield return [mode, "Func<int> f = () => Helper.Ping(); bool b = false || (f = () => 1) != null; return f();", 1, 0];
            yield return [mode, "Func<int> f = () => Helper.Ping(); bool b = true || (f = () => 1) != null; return f();", 42, 99];
            yield return [mode, "Func<int> f = () => Helper.Ping(); Func<int>? g = null; _ = g ?? (f = () => 1); return f();", 1, 0];
            yield return [mode, "Func<int> f = () => Helper.Ping(); Func<int>? g = () => 2; _ = g ?? (f = () => 1); return f();", 42, 99];
            yield return [mode, "Func<int> f = () => Helper.Ping(); bool b = Skip() && (f = () => 1) != null; return f();", 42, 99];
            yield return [mode, "Func<int> f = () => 1; bool b = Skip() || (f = () => Helper.Ping()) != null; return f();", 42, 99];
            yield return [mode, "Func<int> f = () => 1; Func<int>? g = Skip() ? f : null; _ = g ?? (f = () => Helper.Ping()); return f();", 42, 99];
        }
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void GetRunsOnlyRequiredInitializers(CompilationOptions.OptimizationType mode,
        string body, int expectedResult, int expectedFlag)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = mode;
        // Keep unrelated static field reads out of the other contracts.
        string route = body.Contains("Route(", StringComparison.Ordinal)
            ? """private static int Route(string x, string y) => x == "A" ? Helper.Boot : 1;"""
            : string.Empty;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;

            public static class Helper
            {
                public static readonly int Boot = Mark();
                private static int Mark() { Storage.Put(Storage.CurrentContext, "flag", 99); return 42; }
                public static int Ping() => 42;
            }

            public class Contract : SmartContract
            {
                private static string Fail() => throw new Exception();
                private static bool Skip() => false;
                private static void Clear(ref int? x) => x = null;
                private static void Call(Action callback) => callback();
                private static void Forward(Action callback) => Call(callback);
                private static void Ignore(Action callback) { }
                private static void ConditionalCall(Action callback, bool run) { if (run) callback(); }
                private static int Rewrite(int? s) { Action clear = () => s = null; clear(); return s ?? Helper.Ping(); }
                private static int Reset(int? s) { Action set = () => s = 2; set(); return s ?? Helper.Ping(); }
                {{route}}
                public static int Get() { {{body}} }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var (nef, manifest, _) = context.CreateResults();
        var contract = new TestEngine(true).Deploy<ProbeContract>(nef, manifest);
        var result = contract.Get();
        var flag = new BigInteger(contract.Storage.Get("flag").Span);
        Assert.AreEqual(((BigInteger?)expectedResult, (BigInteger)expectedFlag), (result, flag),
            $"{mode} [{body}] (result, flag)");
    }

    public abstract class ProbeContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("get")]
        public abstract BigInteger? Get();
    }
}
