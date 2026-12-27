// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NeoIr.DifferentialContracts.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using VMArray = Neo.VM.Types.Array;
using VMBuffer = Neo.VM.Types.Buffer;

namespace Neo.Compiler.CSharp.UnitTests.IR;

public partial class UnitTest_NeoIr
{
    [TestMethod]
    public void Test_FuzzCSharpContracts()
    {
        string[] contracts =
        [
            // 1. Mutable Buffer vs ByteString snapshot, GVN, loops, and chained conversions
            """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class FuzzBufContract : SmartContract
            {
                private static byte[] WrapBuffer(byte[] b) => b;

                public static bool MutateBetweenSnapshots(byte[] buf, int idx)
                {
                    if (buf is null || buf.Length == 0) return false;
                    ByteString first = (ByteString)WrapBuffer(buf);
                    int pos = idx < 0 ? 0 : (idx % buf.Length);
                    buf[pos] = (byte)(buf[pos] ^ 0x5A);
                    ByteString second = (ByteString)WrapBuffer(buf);
                    return first == second;
                }

                public static BigInteger LoopSizeAndZeroTrip(byte[] data, int trips, int div)
                {
                    BigInteger acc = 0;
                    for (int i = 0; i < trips; i++)
                    {
                        acc += data.Length + (100 / div);
                    }
                    return acc;
                }
            }
            """,
            // 2. Inheritance, virtual dispatch, downcasts, and untrusted Any/object external parameters
            """
            using Neo.SmartContract.Framework;
            using System.Numerics;

            public class BaseNode
            {
                public int Seed = 10;
                public virtual int Eval(int x) => Seed + x;
            }

            public class SubNode : BaseNode
            {
                public override int Eval(int x) => Seed * 2 + x;
                public virtual int SubOnly(int x) => Seed + x + 77;
            }

            public class MonomorphicVault
            {
                public int Secret = 900;
                public virtual int Read(int delta) => Secret + delta;
            }

            public class FuzzVirtContract : SmartContract
            {
                public static int DispatchHierarchy(bool makeSub, bool callSubOnly, int x)
                {
                    BaseNode node = makeSub ? new SubNode() : new BaseNode();
                    int baseRes = node.Eval(x);
                    if (callSubOnly)
                        return baseRes + ((SubNode)node).SubOnly(x);
                    return baseRes;
                }

                public static int UntrustedVault(object candidate, int delta)
                {
                    if (candidate is null)
                        return -1;
                    return ((MonomorphicVault)candidate).Read(delta);
                }
            }
            """,
            // 3. Nested try/catch/finally mutating locals in finally, early return in try, and loop-inlined default locals
            """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public class FuzzTryInlineContract : SmartContract
            {
                private static int DefaultLocalHelper(int step)
                {
                    object? maybeNull;
                    if (step % 2 == 0)
                        maybeNull = null;
                    else
                        maybeNull = step;
                    return maybeNull is null ? 1 : (int)maybeNull + 10;
                }

                public static int TryFinallyLoop(int n, int trapAt)
                {
                    int state = 5;
                    for (int i = 0; i < n; i++)
                    {
                        state += DefaultLocalHelper(i);
                        try
                        {
                            if (i == trapAt)
                                throw new Exception("trap");
                            if (i == trapAt + 3)
                                return state * 10;
                            state += 2;
                        }
                        catch
                        {
                            state += 100;
                        }
                        finally
                        {
                            state += 1000;
                        }
                    }
                    return state;
                }

                public static int CheckedOutlinerStress(int a, int b, int c)
                {
                    int x = checked(a + b);
                    int y = checked(x * c);
                    int z = checked(y - a);
                    uint u = ((uint)z) >> 2;
                    return checked((int)(u & 0x7FFF) + x);
                }
            }
            """,
            // 4. Fixed-width integer/char/enum/tuple/Nullable<T>/struct/ReadOnlySpan<byte> helper return kinds & nullability
            """
            using Neo.SmartContract.Framework;
            using System;
            using System.Numerics;

            public enum FuzzMode : byte { Alpha = 1, Beta = 2, Gamma = 3 }

            public struct CustomPair
            {
                public int A;
                public ByteString B;
            }

            public class FuzzTypesContract : SmartContract
            {
                private static long StepInt64(long v) => v + 3;
                private static ulong StepUInt64(ulong v) => v + 5;
                private static short StepInt16(short v) => (short)(v + 2);
                private static char PickChar(bool hi) => hi ? 'Z' : 'A';
                private static FuzzMode NextMode(int k) => k > 0 ? FuzzMode.Beta : FuzzMode.Alpha;
                private static int? MaybeInt(bool present, int v) => present ? v : null;
                private static (int, int) MakeTuple(int a, int b) => (a + 1, b * 2);
                private static CustomPair MakePair(int a) => new CustomPair { A = a, B = (ByteString)"tag" };
                private static ReadOnlySpan<byte> GetSpanLiteral() => "0123456789abcdef"u8;

                public static BigInteger ExerciseTypes(int x, bool flag)
                {
                    long ni = StepInt64(x);
                    ulong nui = StepUInt64((ulong)(x >= 0 ? x : 0));
                    short s16 = StepInt16((short)(x & 0xFF));
                    int ch = PickChar(flag);
                    FuzzMode mode = NextMode(x);
                    int? opt = MaybeInt(flag, x);
                    var (t1, t2) = MakeTuple(x, (int)mode);
                    CustomPair pair = MakePair(t1);
                    int spanLen = GetSpanLiteral().Length;
                    int optVal = opt is null ? -10 : opt.Value;
                    return (BigInteger)ni + (BigInteger)nui + s16 + ch + t2 + pair.A + pair.B.Length + spanLen + optVal;
                }
            }
            """,
            // 5. Delegates, static slot reordering, Storage + Notifications, switch, and try/return/finally restore loops
            """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.ComponentModel;
            using System.Numerics;

            public class FuzzStorageSwitchContract : SmartContract
            {
                private static int s0 = 1;
                private static int s1 = 2;
                private static int s2 = 3;
                private static int s3 = 4;
                private static int s4 = 5;
                private static int s5 = 6;
                private static int s6 = 7;
                private static int s_hot = 10;

                [DisplayName("OnFuzz")]
                public static event Action<int, ByteString>? OnFuzz;

                private static int DoubleIt(int v) => v * 2;
                private static int TripleIt(int v) => v * 3;

                public static int RunStateful(int selector, int payload)
                {
                    s0 += 1; s1 += 1; s2 += 1; s3 += 1; s4 += 1; s5 += 1; s6 += 1;
                    s_hot += payload;
                    s_hot += selector;
                    s_hot += 1;

                    Func<int, int> fn = selector % 2 == 0 ? DoubleIt : TripleIt;
                    int computed = fn(payload) + s_hot + s0;

                    byte[] key = new byte[] { 0xAA, (byte)(selector & 0xFF) };
                    Storage.Put(Storage.CurrentContext, key, computed);

                    int tag = selector switch
                    {
                        0 => 100,
                        1 => 200,
                        2 => 300,
                        _ => 400,
                    };

                    try
                    {
                        OnFuzz!(computed, (ByteString)"ev");
                        if (selector == 1)
                            return computed + tag + (int)(BigInteger)Storage.Get(Storage.CurrentContext, key);
                    }
                    finally
                    {
                        Storage.Put(Storage.CurrentContext, "last", tag);
                    }

                    return computed - tag + (int)(BigInteger)Storage.Get(Storage.CurrentContext, "last");
                }
            }
            """,
            // 6. Valid NeoVM CONVERT Pointer ([OpCode(OpCode.CONVERT, "10")]) on null, delegates, and non-pointer faults
            """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using System;

            public class FuzzPointerConvertContract : SmartContract
            {
                [OpCode(OpCode.CONVERT, "10")]
                private static extern Func<int, int>? AsPointerOrNull(object? candidate);

                private static int Inc(int v) => v + 1;

                public static int InvokePointerCast(int mode, int arg)
                {
                    if (mode == 0)
                    {
                        Func<int, int>? nil = AsPointerOrNull(null);
                        return nil is null ? 100 + arg : -1;
                    }
                    if (mode == 1)
                    {
                        Func<int, int> fn = Inc;
                        Func<int, int>? ok = AsPointerOrNull(fn);
                        return ok!(arg);
                    }
                    Func<int, int>? bad = AsPointerOrNull(arg);
                    return bad is null ? 0 : bad(arg);
                }
            }
            """,
        ];

        StackItem[][] untrustedInputs =
        [
            [new VMBuffer(new byte[] { 1, 2, 3 }), (Integer)1],
            [StackItem.Null, (Integer)0],
            [new VMBuffer(System.Array.Empty<byte>()), (Integer)5],
            [(ByteString)new byte[33], (Integer)0],
            [new Struct([777]), (Integer)5],
            [new Struct([777, new VMArray([1])]), (Integer)5],
        ];

        foreach (string source in contracts)
        {
            CompilationOptions baseOpts = TestHelper.CreateDefaultOptions();
            baseOpts.Optimize = CompilationOptions.OptimizationType.Basic;
            baseOpts.UseNeoIr = false;

            CompilationOptions irOpts = TestHelper.CreateDefaultOptions();
            irOpts.Optimize = CompilationOptions.OptimizationType.Basic;
            irOpts.UseNeoIr = true;

            CompilationContext baseCtx = TestHelper.CompileSingleContract(source, baseOpts);
            CompilationContext irCtx = TestHelper.CompileSingleContract(source, irOpts);
            Assert.IsTrue(baseCtx.Success, string.Join(Environment.NewLine, baseCtx.Diagnostics));
            Assert.IsTrue(irCtx.Success, string.Join(Environment.NewLine, irCtx.Diagnostics));
            Assert.IsFalse(irCtx.LastIrOptimizationReport?.RolledBackOnVerificationFailure ?? false);
            Assert.AreEqual(0, irCtx.CreateIrModule().VerifyStack().Count);

            NefFile baseNef = baseCtx.CreateExecutable();
            ContractManifest baseManifest = baseCtx.CreateManifest();
            NefFile irNef = irCtx.CreateExecutable();
            ContractManifest irManifest = irCtx.CreateManifest();

            foreach (ContractMethodDescriptor method in baseManifest.Abi.Methods)
            {
                if (method.Name.StartsWith('_'))
                    continue;

                int paramCount = method.Parameters.Length;
                List<StackItem[]> testVectors = BuildMethodVectors(paramCount, untrustedInputs);
                foreach (StackItem[] args in testVectors)
                {
                    AssertDeployedCallEquivalent(baseNef, baseManifest, irNef, irManifest, method.Name, args);
                }
            }
        }
    }

    [TestMethod]
    public void Test_VerifyTestContractsCorpus()
    {
        string testContractsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Neo.Compiler.CSharp.TestContracts"));
        Assert.IsTrue(Directory.Exists(testContractsDir), $"Missing TestContracts directory: {testContractsDir}");

        string testProj = Path.Combine(testContractsDir, "Neo.Compiler.CSharp.TestContracts.csproj");
        Assert.IsTrue(File.Exists(testProj), $"Missing TestContracts csproj: {testProj}");

        List<CompilationContext> Compile(bool useNeoIr)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = CompilationOptions.OptimizationType.Basic;
            options.UseNeoIr = useNeoIr;
            return new CompilationEngine(options).CompileProject(testProj);
        }

        static string[] SuccessfulContracts(List<CompilationContext> contexts) => contexts
            .Where(static ctx => ctx.Success)
            .Select(static ctx => ctx.TargetContract.ToDisplayString())
            .ToArray();

        var expected = SuccessfulContracts(Compile(false));
        Assert.IsNotEmpty(expected, "Classic compilation returned no test contracts.");
        var contexts = Compile(true);
        foreach (CompilationContext ctx in contexts)
        {
            string name = ctx.ContractName ?? "unknown";
            Assert.IsFalse(
                ctx.Diagnostics.Any(static d => d.Id is DiagnosticId.IrVerificationFailed or DiagnosticId.UnexpectedCompilerError),
                $"{name} emitted NeoIR verification/internal error:\n{string.Join(Environment.NewLine, ctx.Diagnostics)}");

            if (!ctx.Success)
                continue;

            Assert.IsFalse(ctx.LastIrOptimizationReport?.RolledBackOnVerificationFailure ?? false, $"{name} rolled back!");
            var diags = ctx.CreateIrModule().VerifyStack();
            Assert.AreEqual(0, diags.Count, $"{name} NC5002:\n{string.Join(Environment.NewLine, diags)}");
        }

        CollectionAssert.AreEquivalent(expected, SuccessfulContracts(contexts),
            "The two pipelines must compile the same test contracts.");
    }

    private static List<StackItem[]> BuildMethodVectors(int paramCount, StackItem[][] pairVectors)
    {
        List<StackItem[]> list = [];
        if (paramCount == 2)
        {
            list.AddRange(pairVectors);
            list.Add([(Integer)0, (Integer)0]);
            list.Add([(Integer)1, (Integer)9]);
            list.Add([(Integer)4, (Integer)2]);
            list.Add([(Integer)(-3), (Integer)5]);
        }
        else if (paramCount == 3)
        {
            list.Add([StackItem.True, StackItem.True, (Integer)5]);
            list.Add([StackItem.False, StackItem.True, (Integer)5]);
            list.Add([StackItem.False, StackItem.False, (Integer)(-7)]);
            list.Add([(Integer)0, (Integer)3, (Integer)0]);
            list.Add([(Integer)4, (Integer)1, (Integer)2]);
            list.Add([new VMBuffer(new byte[] { 10, 20 }), (Integer)0, (Integer)0]);
            list.Add([new VMBuffer(new byte[] { 10, 20 }), (Integer)2, (Integer)0]);
            list.Add([new VMBuffer(new byte[] { 10, 20 }), (Integer)3, (Integer)5]);
            list.Add([(Integer)int.MaxValue, (Integer)10, (Integer)3]);
            list.Add([(Integer)100000, (Integer)50000, (Integer)2]);
        }
        else if (paramCount == 1)
        {
            foreach (StackItem item in BuildAdversarialStackItems().Take(10))
                list.Add([item]);
        }
        else if (paramCount == 0)
        {
            list.Add([]);
        }
        return list;
    }

    private static void AssertDeployedCallEquivalent(
        NefFile baseNef,
        ContractManifest baseManifest,
        NefFile irNef,
        ContractManifest irManifest,
        string methodName,
        StackItem[] args)
    {
        TestEngine baseEngine = new(true);
        var baseDeployed = baseEngine.Native.ContractManagement.Deploy(
            baseNef.ToArray(),
            Encoding.UTF8.GetBytes(baseManifest.ToJson().ToString(false)),
            null)!;
        List<(string EventName, StackItem State)> baseNotifs = [];
        baseEngine.OnRuntimeNotify += (_, eventName, state) => baseNotifs.Add((eventName, CloneTestItem(state)));
        byte[] baseCall = BuildContractCallScript(baseDeployed.Hash, methodName, args);
        Type? baseFault = null;
        StackItem baseRes = StackItem.Null;
        try
        {
            baseRes = baseEngine.Execute((Script)baseCall);
        }
        catch (TestException ex)
        {
            baseFault = ex.GetBaseException().GetType();
        }

        TestEngine irEngine = new(true);
        var irDeployed = irEngine.Native.ContractManagement.Deploy(
            irNef.ToArray(),
            Encoding.UTF8.GetBytes(irManifest.ToJson().ToString(false)),
            null)!;
        List<(string EventName, StackItem State)> irNotifs = [];
        irEngine.OnRuntimeNotify += (_, eventName, state) => irNotifs.Add((eventName, CloneTestItem(state)));
        byte[] irCall = BuildContractCallScript(irDeployed.Hash, methodName, args);
        Type? irFault = null;
        StackItem irRes = StackItem.Null;
        try
        {
            irRes = irEngine.Execute((Script)irCall);
        }
        catch (TestException ex)
        {
            irFault = ex.GetBaseException().GetType();
        }

        Assert.AreEqual(baseFault, irFault, $"Fault category mismatch on {baseManifest.Name}.{methodName}");
        if (baseFault is null)
            Assert.IsTrue(
                DeepStackItemsEqual(baseRes, irRes),
                $"Result mismatch on {baseManifest.Name}.{methodName}: base={DescribeItem(baseRes)}, ir={DescribeItem(irRes)}");

        // Failed calls can also differ in notifications or committed storage.
        Assert.AreEqual(baseNotifs.Count, irNotifs.Count, $"Notification count mismatch on {baseManifest.Name}.{methodName}");
        for (int n = 0; n < baseNotifs.Count; n++)
        {
            Assert.AreEqual(baseNotifs[n].EventName, irNotifs[n].EventName);
            Assert.IsTrue(DeepStackItemsEqual(baseNotifs[n].State, irNotifs[n].State));
        }

        var baseStorage = baseEngine.Storage.Snapshot
            .Find(StorageKey.CreateSearchPrefix(baseDeployed.Id, ReadOnlySpan<byte>.Empty))
            .OrderBy(static kv => Convert.ToHexString(kv.Key.Key.Span), StringComparer.Ordinal)
            .ToArray();
        var irStorage = irEngine.Storage.Snapshot
            .Find(StorageKey.CreateSearchPrefix(irDeployed.Id, ReadOnlySpan<byte>.Empty))
            .OrderBy(static kv => Convert.ToHexString(kv.Key.Key.Span), StringComparer.Ordinal)
            .ToArray();
        Assert.AreEqual(baseStorage.Length, irStorage.Length, $"Storage entry count mismatch on {baseManifest.Name}.{methodName}");
        for (int s = 0; s < baseStorage.Length; s++)
        {
            Assert.IsTrue(baseStorage[s].Key.Key.Span.SequenceEqual(irStorage[s].Key.Key.Span));
            Assert.IsTrue(baseStorage[s].Value.Value.Span.SequenceEqual(irStorage[s].Value.Value.Span));
        }
    }

    private static byte[] BuildContractCallScript(UInt160 contractHash, string method, StackItem[] args)
    {
        using ScriptBuilder sb = new();
        if (args.Length == 0)
        {
            sb.Emit(OpCode.NEWARRAY0);
        }
        else
        {
            for (int i = args.Length - 1; i >= 0; i--)
                EmitPushStackItem(sb, args[i]);
            sb.EmitPush(args.Length);
            sb.Emit(OpCode.PACK);
        }
        sb.EmitPush((int)CallFlags.All);
        sb.EmitPush(method);
        sb.EmitPush(contractHash.ToArray());
        sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
        return sb.ToArray();
    }

    private static void EmitPushStackItem(ScriptBuilder sb, StackItem item)
    {
        if (item.IsNull)
        {
            sb.Emit(OpCode.PUSHNULL);
            return;
        }
        switch (item)
        {
            case Neo.VM.Types.Boolean b:
                sb.EmitPush(b.GetBoolean());
                break;
            case Integer i:
                sb.EmitPush(i.GetInteger());
                break;
            case ByteString bs:
                sb.EmitPush(bs.GetSpan());
                break;
            case VMBuffer buf:
                sb.EmitPush(buf.InnerBuffer.Span);
                sb.Emit(OpCode.CONVERT, [(byte)StackItemType.Buffer]);
                break;
            case Struct st:
                for (int k = st.Count - 1; k >= 0; k--)
                    EmitPushStackItem(sb, st[k]);
                sb.EmitPush(st.Count);
                sb.Emit(OpCode.PACKSTRUCT);
                break;
            case VMArray arr:
                for (int k = arr.Count - 1; k >= 0; k--)
                    EmitPushStackItem(sb, arr[k]);
                sb.EmitPush(arr.Count);
                sb.Emit(OpCode.PACK);
                break;
            case Map map:
                foreach (var kv in map)
                {
                    EmitPushStackItem(sb, kv.Value);
                    EmitPushStackItem(sb, kv.Key);
                }
                sb.EmitPush(map.Count);
                sb.Emit(OpCode.PACKMAP);
                break;
            default:
                sb.Emit(OpCode.PUSHNULL);
                break;
        }
    }
}
