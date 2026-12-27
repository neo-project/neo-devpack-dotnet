// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_FileLocalTypes.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Json;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Coverage;
using System;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_FileLocalTypes
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void FileLocalTypes_ClassStructEnumInterfaceRecord_CompileAndRun(CompilationOptions.OptimizationType optimization)
    {
        var source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            namespace FileLocalSingleTest;

            file enum Kind
            {
                Small = 1,
                Medium = 3,
                Large = 7
            }

            file struct CounterData
            {
                public int Value;
                public Kind Kind;

                public CounterData(int value, Kind kind)
                {
                    Value = value;
                    Kind = kind;
                }

                public int Score() => Value * (int)Kind;
            }

            file interface ICalculator
            {
                int Compute(int input);
            }

            file abstract class BaseCalculator : ICalculator
            {
                public int Offset;

                protected BaseCalculator(int offset)
                {
                    Offset = offset;
                }

                public virtual int Compute(int input) => input + Offset;
            }

            file class DerivedCalculator : BaseCalculator
            {
                public static int StaticSeed = 10;
                public static int StaticMultiplier = StaticSeed * 2;

                public DerivedCalculator(int offset) : base(offset)
                {
                }

                public override int Compute(int input) => base.Compute(input) * StaticMultiplier + 5;

                public class NestedHelper
                {
                    public static int AddThree(int x) => x + 3;
                }
            }

            file record PairRecord(int Left, int Right)
            {
                public int Sum() => Left + Right;
            }

            file record struct PairRecordStruct(int A, int B);

            public class Contract : SmartContract
            {
                [DisplayName("TestClassVirtualAndStatic")]
                public static int TestClassVirtualAndStatic(int input)
                {
                    BaseCalculator calc = new DerivedCalculator(4);
                    int first = calc.Compute(input);
                    DerivedCalculator.StaticSeed += 1;
                    return first + DerivedCalculator.StaticSeed + DerivedCalculator.NestedHelper.AddThree(2);
                }

                [DisplayName("TestStructValueSemantics")]
                public static int TestStructValueSemantics(int initial)
                {
                    var original = new CounterData(initial, Kind.Medium);
                    var copy = original;
                    copy.Value += 10;
                    copy.Kind = Kind.Large;
                    return original.Score() * 1000 + copy.Score();
                }

                [DisplayName("TestRecords")]
                public static int TestRecords(int a, int b)
                {
                    var rec = new PairRecord(a, b);
                    var recStruct = new PairRecordStruct(a + 1, b + 2);
                    var copyStruct = recStruct;
                    copyStruct.A = 99;
                    return rec.Sum() * 100 + recStruct.A * 10 + recStruct.B;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var (nef, manifest, debugInfo) = context.CreateResults();
        Assert.IsNotNull(NeoDebugInfo.FromDebugInfoJson(debugInfo));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<SingleFileLocalContract>(nef, manifest);

        // calc.Compute(3): (3 + 4) * 20 + 5 = 145; StaticSeed becomes 11; NestedHelper.AddThree(2) = 5 -> 161
        Assert.AreEqual(new BigInteger(161), contract.TestClassVirtualAndStatic(3));
        // original: 5 * 3 = 15; copy: 15 * 7 = 105 -> 15105
        Assert.AreEqual(new BigInteger(15105), contract.TestStructValueSemantics(5));
        // rec.Sum() = 7; recStruct = (3, 7) -> 737
        Assert.AreEqual(new BigInteger(737), contract.TestRecords(2, 5));
    }

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void FileLocalTypes_SameNameAcrossMultipleFiles_DoNotCollide(CompilationOptions.OptimizationType optimization)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "neo-devpack-file-local-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var fileAPath = Path.Combine(tempDir, "FileA.cs");
            var fileBPath = Path.Combine(tempDir, "FileB.cs");

            File.WriteAllText(fileAPath, """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                namespace SharedNamespace;

                file enum Kind
                {
                    Weight = 2
                }

                file struct Data
                {
                    public int Value;
                    public int Score() => Value * (int)Kind.Weight;
                }

                file class BaseHelper
                {
                    public virtual int Eval(int x) => x + 1;
                }

                file class Helper : BaseHelper
                {
                    public static int Counter = 10;

                    public static int Bump(int delta)
                    {
                        Counter += delta;
                        return Counter;
                    }

                    public override int Eval(int x) => x + Counter + (int)Kind.Weight;

                    public static int Compute(int x)
                    {
                        BaseHelper h = new Helper();
                        var d = new Data { Value = x };
                        return h.Eval(d.Score());
                    }
                }

                public partial class MultiFileContract : SmartContract
                {
                    [DisplayName("RunA")]
                    public static int RunA(int x)
                    {
                        Helper.Bump(3);
                        return Helper.Compute(x);
                    }
                }
                """);

            File.WriteAllText(fileBPath, """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                namespace SharedNamespace;

                file enum Kind
                {
                    Weight = 5
                }

                file struct Data
                {
                    public int Value;
                    public int Score() => Value * (int)Kind.Weight;
                }

                file class BaseHelper
                {
                    public virtual int Eval(int x) => x + 100;
                }

                file class Helper : BaseHelper
                {
                    public static int Counter = 200;

                    public static int Bump(int delta)
                    {
                        Counter += delta * 2;
                        return Counter;
                    }

                    public override int Eval(int x) => x + Counter + (int)Kind.Weight;

                    public static int Compute(int x)
                    {
                        BaseHelper h = new Helper();
                        var d = new Data { Value = x };
                        return h.Eval(d.Score());
                    }
                }

                public partial class MultiFileContract : SmartContract
                {
                    [DisplayName("RunB")]
                    public static int RunB(int x)
                    {
                        Helper.Bump(4);
                        return Helper.Compute(x);
                    }

                    [DisplayName("RunBoth")]
                    public static int RunBoth(int x) => RunA(x) * 1000 + RunB(x);
                }
                """);

            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            var engine = new CompilationEngine(options);
            var contexts = engine.CompileSources(fileAPath, fileBPath);
            Assert.AreEqual(1, contexts.Count);
            var context = contexts[0];
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var unoptimizedDebugInfo = context.CreateDebugInformation();
            var unoptimizedMethods = ((JArray)unoptimizedDebugInfo["methods"]!).OfType<JObject>().ToArray();
            var unoptimizedIds = unoptimizedMethods.Select(m => m["id"]!.AsString()).ToArray();
            Assert.AreEqual(unoptimizedIds.Length, unoptimizedIds.Distinct(StringComparer.Ordinal).Count(),
                "Duplicate method IDs in unoptimized debug info: " + string.Join(", ", unoptimizedIds));
            var computeNames = unoptimizedMethods
                .Select(m => m["name"]!.AsString())
                .Where(name => name.EndsWith(",Compute", StringComparison.Ordinal))
                .ToArray();
            if (!options.IsNeoIrOptimizationEnabled)
            {
                Assert.AreEqual(2, computeNames.Length, "Expected both file-local Helper.Compute methods in debug info.");
                Assert.AreNotEqual(computeNames[0], computeNames[1], "File-local Helper.Compute debug names must not collide.");
            }
            var evalNames = unoptimizedMethods
                .Select(m => m["name"]!.AsString())
                .Where(name => name.EndsWith(",Eval", StringComparison.Ordinal))
                .ToArray();
            Assert.IsGreaterThanOrEqualTo(2, evalNames.Length, "Expected both file-local Eval methods in debug info.");
            Assert.AreEqual(evalNames.Length, evalNames.Distinct(StringComparer.Ordinal).Count(),
                "File-local Eval debug names must not collide.");
            Assert.IsNotNull(NeoDebugInfo.FromDebugInfoJson(unoptimizedDebugInfo));

            var (nef, manifest, debugInfo) = context.CreateResults();

            // Verify debug info parses cleanly and has no duplicate method IDs across same-named file-local types.
            var parsedDebugInfo = NeoDebugInfo.FromDebugInfoJson(debugInfo);
            var methodIds = ((JArray)debugInfo["methods"]!)
                .OfType<JObject>()
                .Select(m => m["id"]!.AsString())
                .ToArray();
            Assert.AreEqual(methodIds.Length, methodIds.Distinct(StringComparer.Ordinal).Count(),
                "Duplicate method IDs in debug info: " + string.Join(", ", methodIds));
            Assert.AreEqual(methodIds.Length, parsedDebugInfo.Methods.Count);

            var testEngine = new TestEngine(true);
            var contract = testEngine.Deploy<MultiFileLocalContract>(nef, manifest);

            // In a single invocation:
            // RunA(3): CounterA = 10 + 3 = 13; DataA.Score() = 3 * 2 = 6; EvalA(6) = 6 + 13 + 2 = 21
            // RunB(3): CounterB = 200 + 8 = 208; DataB.Score() = 3 * 5 = 15; EvalB(15) = 15 + 208 + 5 = 228
            Assert.AreEqual(new BigInteger(21), contract.RunA(3));
            Assert.AreEqual(new BigInteger(228), contract.RunB(3));
            Assert.AreEqual(new BigInteger(21228), contract.RunBoth(3));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void FileLocalSmartContract_IsNotDiscoveredAsDeployableContract()
    {
        var onlyFileLocalContractSource = """
            using Neo.SmartContract.Framework;

            file class SecretContract : SmartContract
            {
                public static int Hidden() => 1;
            }
            """;

        var tempDir = Path.Combine(Path.GetTempPath(), "neo-devpack-file-local-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var onlyFilePath = Path.Combine(tempDir, "OnlyFileLocal.cs");
            File.WriteAllText(onlyFilePath, onlyFileLocalContractSource);

            var engine = new CompilationEngine(TestHelper.CreateDefaultOptions());
            Assert.ThrowsExactly<NoSmartContractFoundException>(() => engine.CompileSources(onlyFilePath));

            var mixedFilePath = Path.Combine(tempDir, "MixedContract.cs");
            File.WriteAllText(mixedFilePath, """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                file class SecretContract : SmartContract
                {
                    public static int HiddenValue() => 42;
                }

                public class PublicContract : SmartContract
                {
                    [DisplayName("GetValue")]
                    public static int GetValue() => SecretContract.HiddenValue();
                }
                """);

            var contexts = engine.CompileSources(mixedFilePath);
            Assert.AreEqual(1, contexts.Count);
            Assert.IsTrue(contexts[0].Success, string.Join(Environment.NewLine, contexts[0].Diagnostics.Select(p => p.ToString())));
            Assert.AreEqual("PublicContract", contexts[0].ContractName);

            var testEngine = new TestEngine(true);
            var contract = testEngine.Deploy<PublicWrapperContract>(contexts[0].CreateExecutable(), contexts[0].CreateManifest());
            Assert.AreEqual(new BigInteger(42), contract.GetValue());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    public abstract class SingleFileLocalContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract BigInteger? TestClassVirtualAndStatic(BigInteger? input);
        public abstract BigInteger? TestStructValueSemantics(BigInteger? initial);
        public abstract BigInteger? TestRecords(BigInteger? a, BigInteger? b);
    }

    public abstract class MultiFileLocalContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract BigInteger? RunA(BigInteger? x);
        public abstract BigInteger? RunB(BigInteger? x);
        public abstract BigInteger? RunBoth(BigInteger? x);
    }

    public abstract class PublicWrapperContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract BigInteger? GetValue();
    }

    public abstract class SharedGenericFileLocalContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract BigInteger? RunA(BigInteger? x);
        public abstract BigInteger? RunB(BigInteger? x);
        public abstract BigInteger? CallWithBias(BigInteger? x);
    }

    [TestMethod]
    public void GenericFileLocalTypeAndAssemblyOutputHaveDistinctDebugIds()
    {
        const string sourceA = """
            using Neo.SmartContract.Framework;
            using System;

            namespace SharedNs;

            file class Box<T>
            {
                public static int Eval(int x)
                {
                    Func<int, int> fn = v => (int)v + 1;
                    return fn(x);
                }
            }

            file struct Tag { public int V; }
            internal class Holder<T> { public static int Size(T _) => 1; }

            public partial class GenericFileContract : SmartContract
            {
                public static int CallA(int x = 1) => Box<int>.Eval(x) + Holder<Tag>.Size(new Tag { V = x });
            }
            """;

        const string sourceB = """
            using System;

            namespace SharedNs;

            file class Box<T>
            {
                public static int Eval(int x)
                {
                    Func<int, int> fn = v => (int)v + 10;
                    return fn(x);
                }
            }

            public partial class GenericFileContract
            {
                public static int CallB(int x) => Box<int>.Eval(x);
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var tempDir = Path.Combine(Path.GetTempPath(), $"neo-file-local-generic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fileA = Path.Combine(tempDir, "BoxA.cs");
            var fileB = Path.Combine(tempDir, "BoxB.cs");
            File.WriteAllText(fileA, sourceA);
            File.WriteAllText(fileB, sourceB);
            var contexts = new CompilationEngine(options).CompileSources(fileA, fileB);
            Assert.AreEqual(1, contexts.Count);
            var context = contexts[0];
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

            var debugInfo = context.CreateDebugInformation();
            var ids = ((Neo.Json.JArray)debugInfo["methods"]!).Select(m => m!["id"]!.GetString()!).ToArray();
            Assert.AreEqual(ids.Length, ids.Distinct().Count(), "Duplicate debug method IDs: " + string.Join(", ", ids));
            Assert.IsTrue(ids.Any(id => id.Contains(" in ", StringComparison.Ordinal)), "Expected contextual lambda debug IDs.");
            var asm = context.CreateAssembly();
            Assert.IsTrue(asm.Contains("<int>.Eval", StringComparison.Ordinal));
            Assert.IsTrue(asm.Contains(" in ", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void FileLocalTypes_SharedGenericMethodArraysGlobalNamespaceAndContextualLambdas()
    {
        const string sourceA = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;

            file class GlobalItem
            {
                public static int BaseValue() => 3;
            }

            namespace Demo
            {
                file class Item
                {
                    public int Value;
                    public int Read() => Value + 1;
                }

                public partial class SharedGenericContract : SmartContract
                {
                    private int _bias = 100;

                    private static T Echo<T>(T x) => x;

                    private static T EchoWithLambda<T>(T x)
                    {
                        Func<T, T> fn = v => (T)v;
                        return fn(x);
                    }

                    private static int ArrayLen<T>(T[] items) => items.Length;

                    [DisplayName("RunA")]
                    public static int RunA(int x)
                    {
                        static int SumItems(Item[] items, int[] weights)
                            => items[0].Read() * weights[0];

                        var item = Echo(new Item { Value = x });
                        var echoed = EchoWithLambda(item);
                        var items = new[] { echoed };
                        return SumItems(items, new[] { 2 }) + ArrayLen(items) + GlobalItem.BaseValue();
                    }

                    [DisplayName("CallWithBias")]
                    public int CallWithBias(int x)
                        => _bias + Echo(new Item { Value = x }).Read();
                }
            }
            """;

        const string sourceB = """
            using System.ComponentModel;

            file class GlobalItem
            {
                public static int BaseValue() => 7;
            }

            namespace Demo
            {
                file class Item
                {
                    public int Value;
                    public int Read() => Value + 10;
                }

                public partial class SharedGenericContract
                {
                    [DisplayName("RunB")]
                    public static int RunB(int x)
                    {
                        static int SumItems(Item[] items, int[] weights)
                            => items[0].Read() * weights[0];

                        var item = Echo(new Item { Value = x });
                        var echoed = EchoWithLambda(item);
                        var items = new[] { echoed };
                        return SumItems(items, new[] { 3 }) + ArrayLen(items) + GlobalItem.BaseValue();
                    }
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var tempDir = Path.Combine(Path.GetTempPath(), $"neo-file-local-shared-generic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fileA = Path.Combine(tempDir, "ItemA.cs");
            var fileB = Path.Combine(tempDir, "ItemB.cs");
            File.WriteAllText(fileA, sourceA);
            File.WriteAllText(fileB, sourceB);

            var contexts = new CompilationEngine(options).CompileSources(fileA, fileB);
            Assert.AreEqual(1, contexts.Count);
            var context = contexts[0];
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var debugInfo = context.CreateDebugInformation();
            var ids = ((JArray)debugInfo["methods"]!).Select(m => m!["id"]!.GetString()!).ToArray();
            Assert.AreEqual(ids.Length, ids.Distinct(StringComparer.Ordinal).Count(),
                "Duplicate debug method IDs: " + string.Join(", ", ids));
            Assert.AreEqual(2, ids.Count(id => id.StartsWith("Demo.SharedGenericContract.Echo<Demo.", StringComparison.Ordinal)),
                "Expected distinct Echo<Item> debug IDs for both files.");
            Assert.AreEqual(2, ids.Count(id => id.Contains(" in Demo.SharedGenericContract.EchoWithLambda<Demo.", StringComparison.Ordinal)),
                "Expected distinct contextual lambda debug IDs for both files.");
            Assert.IsNotNull(NeoDebugInfo.FromDebugInfoJson(debugInfo));

            var asm = context.CreateAssembly();
            Assert.IsTrue(asm.Contains("(Forward)", StringComparison.Ordinal), "Expected forward method in assembly output.");
            Assert.IsTrue(asm.Contains(" in Demo.SharedGenericContract.EchoWithLambda<", StringComparison.Ordinal),
                "Expected contextual lambda in assembly output.");
            Assert.IsTrue(asm.Contains("Item[]", StringComparison.Ordinal), "Expected file-local array type in assembly output.");

            var (nef, manifest, _) = context.CreateResults();
            var testEngine = new TestEngine(true);
            var contract = testEngine.Deploy<SharedGenericFileLocalContract>(nef, manifest);

            // RunA(4): Read() = 4 + 1 = 5; 5 * 2 + 1 + 3 = 14
            Assert.AreEqual(new BigInteger(14), contract.RunA(4));
            // RunB(4): Read() = 4 + 10 = 14; 14 * 3 + 1 + 7 = 50
            Assert.AreEqual(new BigInteger(50), contract.RunB(4));
            // CallWithBias(4): 100 + (4 + 1) = 105
            Assert.AreEqual(new BigInteger(105), contract.CallWithBias(4));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void FileLocalTypes_ByRefOverloads_HaveDistinctDebugMethodIds()
    {
        const string source = """
            using Neo.SmartContract.Framework;
            using System.ComponentModel;

            file static class Helper
            {
                public static int Eval(int x) => x + 1;

                public static int Eval(ref int x)
                {
                    x += 2;
                    return x;
                }

                public static int Eval(out int x, int seed)
                {
                    x = seed + 3;
                    return x;
                }
            }

            public class Sample : SmartContract
            {
                [DisplayName("Run")]
                public static int Run(int x)
                {
                    int first = Helper.Eval(x);
                    int second = Helper.Eval(ref x);
                    int third = Helper.Eval(out int output, x);
                    return first * 1000 + second * 100 + third * 10 + output;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var debugInfo = context.CreateDebugInformation();
        var ids = ((JArray)debugInfo["methods"]!).Select(m => m!["id"]!.GetString()!).ToArray();
        Assert.AreEqual(ids.Length, ids.Distinct(StringComparer.Ordinal).Count(),
            "Duplicate debug method IDs: " + string.Join(", ", ids));
        Assert.IsTrue(ids.Any(id => id.EndsWith(".Eval(int)", StringComparison.Ordinal)),
            "Expected by-value Eval(int) debug ID: " + string.Join(", ", ids));
        Assert.IsTrue(ids.Any(id => id.EndsWith(".Eval(ref int)", StringComparison.Ordinal)),
            "Expected ref Eval(ref int) debug ID: " + string.Join(", ", ids));
        Assert.IsTrue(ids.Any(id => id.EndsWith(".Eval(out int, int)", StringComparison.Ordinal)),
            "Expected out Eval(out int, int) debug ID: " + string.Join(", ", ids));
        Assert.IsNotNull(NeoDebugInfo.FromDebugInfoJson(debugInfo));

        var (nef, manifest, _) = context.CreateResults();
        var testEngine = new TestEngine(true);
        var contract = testEngine.Deploy<ByRefFileLocalContract>(nef, manifest);

        // x = 5: first = 6, second = 7 (x = 7), third = 10 (output = 10) -> 6000 + 700 + 100 + 10 = 6810
        Assert.AreEqual(new BigInteger(6810), contract.Run(5));
    }

    [TestMethod]
    public void FileLocalTypes_ConversionOverloads_DistinctDebugMethodIds()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            file struct Amount
            {
                public int Value;
                public static implicit operator int(Amount amount) => amount.Value + 1;
                public static implicit operator long(Amount amount) => amount.Value + 2L;
            }

            public class Sample : SmartContract
            {
                public static long Run(int x)
                {
                    var amount = new Amount { Value = x };
                    int first = amount;
                    long second = amount;
                    return first + second;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.None;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var debugInfo = context.CreateDebugInformation();
        var ids = ((JArray)debugInfo["methods"]!).Select(m => m!["id"]!.GetString()!)
            .Where(id => id.Contains(".op_Implicit(", StringComparison.Ordinal)).ToArray();
        Assert.AreEqual(2, ids.Length);
        Assert.AreNotEqual(ids[0], ids[1]);
        Assert.IsNotNull(NeoDebugInfo.FromDebugInfoJson(debugInfo));
    }

    public abstract class ByRefFileLocalContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract BigInteger? Run(BigInteger? x);
    }
}
