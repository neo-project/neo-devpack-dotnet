// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_InitSlot.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler;
using Neo.Json;
using Neo.Optimizer;
using Neo.SmartContract.Testing;
using Neo.VM;
using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_InitSlot
    {
        [TestMethod]
        public void EmitInitSlot_UsesActualParameterCountForGenericMethods()
        {
            var context = TestCleanup.TestInitialize(typeof(Contract_Lambda));
            Assert.IsNotNull(context, "Failed to compile Contract_Lambda for inspection.");

            static bool IsAnyGeneric(string id) =>
                id.Contains("Contract_Lambda.Any", StringComparison.Ordinal) &&
                id.Contains("System.Predicate", StringComparison.Ordinal);

            var initSlot = GetInitSlotInstruction(context!, IsAnyGeneric);

            Assert.AreEqual(OpCode.INITSLOT, initSlot.OpCode, "The first instruction must initialize stack slots.");
            var operand = initSlot.Operand.Span;
            Assert.IsTrue(operand.Length >= 2, "INITSLOT must contain local and argument counts.");
            Assert.AreEqual(2, operand[1], "Generic helpers must allocate exactly the declared parameter count.");
        }

        [TestMethod]
        public void EmitInitSlot_ReusesReleasedSystemCallTemps()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System;
                using System.Numerics;

                namespace Neo.Compiler.CSharp.TestContracts;

                public class TempSlotContract : SmartContract.Framework.SmartContract
                {
                    private enum Flags
                    {
                        None = 0,
                        A = 1,
                        B = 2
                    }

                    public static int Probe(string value)
                    {
                        int total = value.LastIndexOf("a");
                        total += value.LastIndexOf("b");
                        total += value.Trim().Length;
                        total += value.TrimStart().Length;
                        total += value.TrimEnd().Length;
                        total += value.Remove(0, 1).Length;
                        total += value.Insert(0, "z").Length;
                        total += BigInteger.TryParse(value, out BigInteger parsed) ? 1 : 0;
                        Flags parsedFlag = Enum.Parse<Flags>(value);
                        Flags parsedFlagIgnoreCase = Enum.Parse<Flags>(value, true);
                        total += parsedFlag == Flags.A ? 1 : 0;
                        total += parsedFlagIgnoreCase == Flags.B ? 1 : 0;
                        total += Enum.TryParse<Flags>(value, out Flags tryParsedFlag) ? 1 : 0;
                        total += tryParsedFlag == Flags.A ? 1 : 0;
                        total += Enum.TryParse<Flags>(value, true, out Flags tryParsedFlagIgnoreCase) ? 1 : 0;
                        total += tryParsedFlagIgnoreCase == Flags.B ? 1 : 0;
                        total += Flags.A.HasFlag(Flags.A) ? 1 : 0;
                        return total;
                    }
                }
                """;

            var context = CompileSource(source);
            var initSlot = GetInitSlotInstruction(context, static id =>
                id.Contains("TempSlotContract.Probe", StringComparison.Ordinal));

            var operand = initSlot.Operand.Span;
            Assert.IsTrue(operand.Length >= 2, "INITSLOT must contain local and argument counts.");
            // Enum parsing keeps extra slots live, and each by-ref out local stays in the invocation frame.
            Assert.IsTrue(operand[0] <= 17, $"System-call temporary locals should be reusable; actual local count was {operand[0]}.");

            var unoptimizedContext = CompileSource(source, CompilationOptions.OptimizationType.None);
            var unoptimizedInitSlot = GetInitSlotInstruction(unoptimizedContext, static id =>
                id.Contains("TempSlotContract.Probe", StringComparison.Ordinal));

            var unoptimizedOperand = unoptimizedInitSlot.Operand.Span;
            Assert.IsTrue(unoptimizedOperand.Length >= 2, "INITSLOT must contain local and argument counts.");
            Assert.IsTrue(unoptimizedOperand[0] > operand[0], "Disabling basic optimization should preserve unreleased anonymous slots.");
        }

        [TestMethod]
        public void StaticFieldDependenciesInitializeBeforeDependents()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                public class Store { public static string Who = "hello"; }
                public class Gate { public static string Greet = Store.Who; }
                public class Contract : SmartContract
                {
                    [DisplayName("getGreet")]
                    public static string GetGreet() => Gate.Greet;

                    [DisplayName("getWho")]
                    public static string GetWho() => Store.Who;
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticDependencyContract>(context.CreateExecutable(), context.CreateManifest());

            Assert.AreEqual("hello", contract.GetGreet());
            Assert.AreEqual("hello", contract.GetWho());
        }

        [TestMethod]
        public void ForwardReferencedStaticFieldsReadTypeDefaults()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                public class Contract : SmartContract
                {
                    private static int _cap = _limit;
                    private static int _limit = 100;
                    private static bool _closed = _enabled;
                    private static bool _enabled = true;
                    private static State _initialState = _configuredState;
                    private static State _configuredState = State.Ready;
                    private static int _fromHelper = ReadLaterValue();
                    private static int _laterValue = 50;
                    private static int _fromProperty = LaterProperty;
                    private static int LaterProperty { get; } = 75;

                    public enum State { None, Ready }

                    private static int ReadLaterValue() => _laterValue;

                    [DisplayName("allowsPositive")]
                    public static bool AllowsPositive(int amount) => !(amount > _cap);

                    [DisplayName("getCap")]
                    public static int GetCap() => _cap;

                    [DisplayName("getClosed")]
                    public static bool GetClosed() => _closed;

                    [DisplayName("getInitialState")]
                    public static State GetInitialState() => _initialState;

                    [DisplayName("getFromHelper")]
                    public static int GetFromHelper() => _fromHelper;

                    [DisplayName("getFromProperty")]
                    public static int GetFromProperty() => _fromProperty;
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var engine = new TestEngine(true);
            var contract = engine.Deploy<ForwardReferenceContract>(context.CreateExecutable(), context.CreateManifest());

            Assert.AreEqual(new BigInteger(0), contract.GetCap());
            Assert.IsFalse(contract.AllowsPositive(1));
            Assert.IsFalse(contract.GetClosed());
            Assert.AreEqual(new BigInteger(0), contract.GetInitialState());
            Assert.AreEqual(new BigInteger(0), contract.GetFromHelper());
            Assert.AreEqual(new BigInteger(0), contract.GetFromProperty());
        }

        [TestMethod]
        [DataRow("public struct Pt { public int X; public int Y; }", "SP.X + 1", "private static Pt SP = new Pt { X = 7, Y = 8 };")]
        [DataRow("", "Pair.Item1 + 1", "private static (int, int) Pair = (7, 8);")]
        [DataRow("public class Reader { public int Read() => Contract.B + 1; }", "new Reader().Read()", "public static int B = 5;")]
        [DataRow("public class Reader { public int Value; public Reader() { Value = Contract.B + 1; } }", "new Reader().Value", "public static int B = 5;")]
        [DataRow("public class Reader { public int Value = Contract.B + 1; }", "new Reader().Value", "public static int B = 5;")]
        [DataRow("public class Reader { public int Value { get; } = Contract.B + 1; }", "new Reader().Value", "public static int B = 5;")]
        [DataRow("public class Reader { public int Value => Contract.B + 1; }", "new Reader().Value", "public static int B = 5;")]
        [DataRow("public class ReaderBase { public int Value; public ReaderBase() { Value = Contract.B + 1; } } public class Reader : ReaderBase { }", "new Reader().Value", "public static int B = 5;")]
        public void ForwardReferencedStaticFieldsReadIndirectDefaults(string helper, string initializer, string laterField)
        {
            string source = $$"""
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                {{helper}}
                public class Contract : SmartContract
                {
                    private static int A = {{initializer}};
                    {{laterField}}

                    [DisplayName("get")]
                    public static int Get() => A;
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticInitializerContract>(context.CreateExecutable(), context.CreateManifest());
            Assert.AreEqual(new BigInteger(1), contract.Get());
        }

        [TestMethod]
        public void StaticPropertyDependenciesInitializeBeforeDependents()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                public class Store { public static string Who { get; } = "hello"; }
                public class Gate { public static string Greet = Store.Who; }
                public class Contract : SmartContract
                {
                    [DisplayName("getGreet")]
                    public static string GetGreet() => Gate.Greet;

                    [DisplayName("getWho")]
                    public static string GetWho() => Store.Who;
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticDependencyContract>(context.CreateExecutable(), context.CreateManifest());

            Assert.AreEqual("hello", contract.GetGreet());
            Assert.AreEqual("hello", contract.GetWho());
        }

        [TestMethod]
        public void StaticPropertyGetterDependenciesInitializeBeforeDependents()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                public class Values { public static string Text = "hello"; }
                public class Store { public static string Who => Values.Text; }
                public class Gate { public static string Greet = Store.Who; }
                public class Contract : SmartContract
                {
                    [DisplayName("getGreet")]
                    public static string GetGreet() => Gate.Greet;

                    [DisplayName("getWho")]
                    public static string GetWho() => Store.Who;
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticDependencyContract>(context.CreateExecutable(), context.CreateManifest());

            Assert.AreEqual("hello", contract.GetGreet());
            Assert.AreEqual("hello", contract.GetWho());
        }

        [TestMethod]
        public void StaticMethodDependenciesInitializeBeforeDependents()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;
                using System.Numerics;

                public class Rates { public static BigInteger Base = 100; }
                public static class Fees { public static BigInteger DefaultFee() => ReadBase(); private static BigInteger ReadBase() => Rates.Base; }
                public class Contract : SmartContract
                {
                    public static BigInteger Fee = Fees.DefaultFee();

                    [DisplayName("getFee")]
                    public static BigInteger GetFee() => Fee;

                    [DisplayName("getBase")]
                    public static BigInteger GetBase() => Rates.Base;
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticMethodDependencyContract>(context.CreateExecutable(), context.CreateManifest());

            Assert.AreEqual(new BigInteger(100), contract.GetFee());
            Assert.AreEqual(new BigInteger(100), contract.GetBase());
        }

        [TestMethod]
        public void StaticInitializersUsingStringMembersCompile()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                public class Names { public static string Who = "neo" + string.Empty; }
                public class Contract : SmartContract
                {
                    public static string Greet = "hello " + Names.Who;

                    [DisplayName("getGreet")]
                    public static string GetGreet() => Greet;

                    [DisplayName("getWho")]
                    public static string GetWho() => Names.Who;
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticDependencyContract>(context.CreateExecutable(), context.CreateManifest());

            Assert.AreEqual("hello neo", contract.GetGreet());
            Assert.AreEqual("neo", contract.GetWho());
        }

        [TestMethod]
        public void EmitInitSlot_ForStaticFieldInitializerTemps()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                public class Contract : SmartContract
                {
                    private static int _counter;
                    private static int Value = Combine(second: Next(), third: Next(), first: Next());

                    [DisplayName("get")]
                    public static int Get()
                    {
                        return Value;
                    }

                    private static int Next()
                    {
                        _counter++;
                        return _counter;
                    }

                    private static int Combine(int first, int second, int third)
                    {
                        return first * 100 + second * 10 + third;
                    }
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            var nef = context.CreateExecutable();
            var manifest = context.CreateManifest();
            var initialize = manifest.Abi.GetMethod("_initialize", 0);

            Assert.IsNotNull(initialize, "Static field initialization should emit an _initialize method.");

            var script = (Script)nef.Script;
            var initStaticSlot = script.GetInstruction(initialize.Offset);
            var initLocalSlot = script.GetInstruction(initialize.Offset + initStaticSlot.Size);

            Assert.AreEqual(OpCode.INITSSLOT, initStaticSlot.OpCode, "_initialize should initialize static slots first.");
            Assert.AreEqual(OpCode.INITSLOT, initLocalSlot.OpCode, "Static field initializer temporaries should initialize local slots.");

            var operand = initLocalSlot.Operand.Span;
            Assert.IsTrue(operand.Length >= 2, "INITSLOT must contain local and argument counts.");
            Assert.AreEqual(3, operand[0], "The out-of-order named argument initializer requires three temporary local slots.");
            Assert.AreEqual(0, operand[1], "_initialize should not allocate argument slots.");

            var engine = new TestEngine(true);
            var contract = engine.Deploy<StaticInitializerContract>(nef, manifest);
            Assert.AreEqual(new BigInteger(312), contract.Get());
        }

        [TestMethod]
        public void EmitInitSlot_InitializesSlotsDiscoveredFromVTableMethods()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;

                public class Contract : SmartContract
                {
                    [DisplayName("read")]
                    public static int Read()
                    {
                        return new Outer().Read();
                    }
                }

                public class Outer
                {
                    public virtual int Read()
                    {
                        return new Inner().Read();
                    }
                }

                public static class NestedState
                {
                    public static readonly Base Value = new();
                }

                public class Base
                {
                    public virtual int Read()
                    {
                        return 42;
                    }
                }

                public class Inner
                {
                    public virtual int Read()
                    {
                        return NestedState.Value.Read();
                    }
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            var nef = context.CreateExecutable();
            var manifest = context.CreateManifest();

            var engine = new TestEngine(true);
            var contract = engine.Deploy<LateDiscoveredInitializerContract>(nef, manifest);
            Assert.AreEqual(new BigInteger(42), contract.Read());
        }

        private static CompilationContext CompileSource(
            string source,
            CompilationOptions.OptimizationType optimize = CompilationOptions.OptimizationType.Basic)
        {
            string tempPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cs");
            File.WriteAllText(tempPath, source);

            try
            {
                var engine = new CompilationEngine(new CompilationOptions
                {
                    Debug = CompilationOptions.DebugType.Extended,
                    Optimize = optimize
                });
                var context = engine.CompileSources(tempPath).Single();
                Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
                return context;
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        private static Neo.VM.Instruction GetInitSlotInstruction(CompilationContext context, Func<string, bool> matchesMethod)
        {
            var nef = context.CreateExecutable();
            var debugInfo = context.CreateDebugInformation();
            var methods = (JArray)debugInfo["methods"]!;

            JObject? methodEntry = methods
                .OfType<JObject>()
                .FirstOrDefault(m => matchesMethod(m["id"]!.GetString()));

            Assert.IsNotNull(methodEntry, "Unable to find target method in debug info.");

            var range = methodEntry["range"]!.GetString();
            var dashIndex = range.IndexOf('-', StringComparison.Ordinal);
            Assert.IsTrue(dashIndex > 0, "Method range should include a dash-delimited offset span.");

            var startOffset = int.Parse(range[..dashIndex], CultureInfo.InvariantCulture);
            var script = (Script)nef.Script;

            var started = false;
            foreach (var (address, instruction) in script.EnumerateInstructions())
            {
                if (!started)
                {
                    if (address != startOffset)
                        continue;
                    started = true;
                }

                if (instruction.OpCode == OpCode.INITSLOT)
                    return instruction;
            }

            Assert.Fail($"Unable to resolve instruction at offset {startOffset} for the selected method.");
            throw new InvalidOperationException();
        }

        public abstract class StaticInitializerContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("get")]
            public abstract BigInteger? Get();
        }

        public abstract class StaticDependencyContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("getGreet")]
            public abstract string? GetGreet();

            [DisplayName("getWho")]
            public abstract string? GetWho();
        }

        public abstract class StaticMethodDependencyContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("getFee")]
            public abstract BigInteger? GetFee();

            [DisplayName("getBase")]
            public abstract BigInteger? GetBase();
        }

        public abstract class LateDiscoveredInitializerContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("read")]
            public abstract BigInteger? Read();
        }

        public abstract class ForwardReferenceContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("allowsPositive")]
            public abstract bool AllowsPositive(BigInteger amount);

            [DisplayName("getCap")]
            public abstract BigInteger? GetCap();

            [DisplayName("getClosed")]
            public abstract bool GetClosed();

            [DisplayName("getInitialState")]
            public abstract BigInteger? GetInitialState();

            [DisplayName("getFromHelper")]
            public abstract BigInteger? GetFromHelper();

            [DisplayName("getFromProperty")]
            public abstract BigInteger? GetFromProperty();
        }
    }
}
