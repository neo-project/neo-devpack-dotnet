using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.CSharp.UnitTests.Syntax;
using Neo.Compiler.SecurityAnalyzer;
using System;
using System.IO;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests.SecurityAnalyzer;

[TestClass]
[DoNotParallelize]
public class TokenCallbackAuthorizationAnalyzerTests
{
    [TestMethod]
    public void TokenCallbacks_WritingStorageWithoutCallingScriptHashValidation_AreFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }

    public static void onNEP11Payment(UInt160 from, BigInteger amount, ByteString tokenId, object data)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, amount);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(),
            context.CreateManifest(),
            null);

        CollectionAssert.AreEquivalent(
            new[] { "onNEP17Payment", "onNEP11Payment" },
            result.vulnerableMethodNames.ToArray());
    }

    [TestMethod]
    public void TokenCallbacks_WithCallingScriptHashValidation_AreNotFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(),
            context.CreateManifest(),
            null);

        Assert.AreEqual(0, result.vulnerableMethodNames.Count);
    }

    [TestMethod]
    public void TokenCallbacks_WithNonGatingCallerComparison_AreFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        if (Runtime.CallingScriptHash == GAS.Hash) Runtime.Log(""gas paid"");
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(), context.CreateManifest(), null);

        CollectionAssert.AreEquivalent(new[] { "onNEP17Payment" }, result.vulnerableMethodNames.ToArray());
    }

    [TestMethod]
    public void TokenCallbacks_WithWriteInsideCallerBranch_AreNotFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        if (Runtime.CallingScriptHash == GAS.Hash)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(), context.CreateManifest(), null);

        Assert.AreEqual(0, result.vulnerableMethodNames.Count);
    }

    [TestMethod]
    public void TokenCallbacks_FetchedAndDroppedCallingScriptHash_AreStillFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        _ = Runtime.CallingScriptHash;
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(),
            context.CreateManifest(),
            null);

        CollectionAssert.AreEquivalent(new[] { "onNEP17Payment" }, result.vulnerableMethodNames.ToArray());
    }

    [TestMethod]
    public void TokenCallbacks_ValidateCallingScriptHashAfterStorageWrite_AreFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        UInt160 caller = Runtime.CallingScriptHash;
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
        if (caller != NEO.Hash) throw new Exception();
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(),
            context.CreateManifest(),
            null);

        CollectionAssert.AreEquivalent(new[] { "onNEP17Payment" }, result.vulnerableMethodNames.ToArray());
    }

    [TestMethod]
    public void TokenCallbacks_RequireExactCallbackCasing()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.ComponentModel;
using System.Numerics;

public class Contract : SmartContract
{
    [DisplayName(""OnNEP17Payment"")]
    public static void Payment(UInt160 from, BigInteger amount, object data)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(),
            context.CreateManifest(),
            null);

        Assert.AreEqual(0, result.vulnerableMethodNames.Count);
    }

    [TestMethod]
    public void SecurityAnalyzer_AnalyzeWithPrint_IncludesTokenCallbackWarnings()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        using var stdout = new StringWriter();
        TextWriter originalOut = Console.Out;
        try
        {
            Console.SetOut(stdout);
            Neo.Compiler.SecurityAnalyzer.SecurityAnalyzer.AnalyzeWithPrint(
                context.CreateExecutable(),
                context.CreateManifest(),
                null);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        StringAssert.Contains(stdout.ToString(), "onNEP17Payment");
        StringAssert.Contains(stdout.ToString(), "Runtime.CallingScriptHash");
    }

    [TestMethod]
    public void OracleCallback_WritingStorageWithoutCallingScriptHashValidation_IsFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void onOracleResponse(string url, object userData, OracleResponseCode code, string result)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, result);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(), context.CreateManifest(), null);

        CollectionAssert.AreEquivalent(new[] { "onOracleResponse" }, result.vulnerableMethodNames.ToArray());
        StringAssert.Contains(result.GetWarningInfo(), "Runtime.CallingScriptHash");

        // MissingCheckWitnessAnalyzer leaves the callback to this analyzer.
        Assert.AreEqual(0, MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
            context.CreateExecutable(), context.CreateManifest(), null).vulnerableMethodNames.Count);
    }

    [TestMethod]
    public void OracleCallback_WithCallingScriptHashValidation_IsNotFlagged()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System;

public class Contract : SmartContract
{
    public static void onOracleResponse(string url, object userData, OracleResponseCode code, string result)
    {
        if (Runtime.CallingScriptHash != Oracle.Hash)
            throw new InvalidOperationException(""No Authorization!"");
        Storage.Put(Storage.CurrentContext, ""Response"", result);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(), context.CreateManifest(), null);

        Assert.AreEqual(0, result.vulnerableMethodNames.Count);
    }

    [TestMethod]
    public void OracleCallback_RequireExactCallbackCasing()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System.ComponentModel;

public class Contract : SmartContract
{
    [DisplayName(""OnOracleResponse"")]
    public static void Response(string url, object userData, OracleResponseCode code, string result)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, result);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(), context.CreateManifest(), null);

        Assert.AreEqual(0, result.vulnerableMethodNames.Count);
    }

    [TestMethod]
    public void OracleCallback_NamedByTheRequest_IsTreatedAsCallback()
    {
        // The callback is whatever method the request names; it need not be called onOracleResponse.
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void RequestPrice(string url)
    {
        Oracle.Request(url, ""$.price"", ""onPrice"", null, Oracle.MinimumResponseFee);
    }

    public static void RequestRate(string url, object userData, long gas)
    {
        Oracle.Request(url, null, ""onRate"", userData, gas);
    }

    public static void OnPrice(string url, object userData, OracleResponseCode code, string result)
    {
        ExecutionEngine.Assert(Runtime.CallingScriptHash == Oracle.Hash, ""only the oracle"");
        Storage.Put(Storage.CurrentContext, ""price"", result);
    }

    public static void OnRate(string url, object userData, OracleResponseCode code, string result)
    {
        Storage.Put(Storage.CurrentContext, ""rate"", result);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var nef = context.CreateExecutable();
        var manifest = context.CreateManifest();
        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(nef, manifest, null);

        CollectionAssert.AreEquivalent(new[] { "onRate" }, result.vulnerableMethodNames.ToArray());
        // A guarded one gets no CheckWitness advice, which would break the callback.
        Assert.AreEqual(0, MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
            nef, manifest, null).vulnerableMethodNames.Count);
    }

    [TestMethod]
    public void OracleCallback_WithComputedName_IsLeftToCheckWitnessAnalysis()
    {
        const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void Request(string url, string callback)
    {
        Oracle.Request(url, null, callback, null, Oracle.MinimumResponseFee);
    }

    public static void OnPrice(string url, object userData, OracleResponseCode code, string result)
    {
        Storage.Put(Storage.CurrentContext, ""price"", result);
    }
}";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var nef = context.CreateExecutable();
        var manifest = context.CreateManifest();

        Assert.AreEqual(0, TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(nef, manifest, null).vulnerableMethodNames.Count);
        CollectionAssert.AreEquivalent(
            new[] { "onPrice" },
            MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(nef, manifest, null).vulnerableMethodNames.ToArray());
    }

    private const string ContractHead = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System;
using System.Numerics;

public class Contract : SmartContract
{
    public static void onNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
";

    private const string CreditHelper = @"

    private static void Credit(BigInteger amount)
    {
        var a = amount + 1;
        var b = a * 2;
        var c = b - 3;
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, c);
    }";

    private static string[] AnalyzeCallback(string body, string extraMembers = "")
    {
        var context = TestHelper.CompileSingleContract(ContractHead + body + "    }\n" + extraMembers + "}\n");
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var result = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(
            context.CreateExecutable(),
            context.CreateManifest(),
            null);
        return result.vulnerableMethodNames.ToArray();
    }

    private static void AssertProtected(string body, string extraMembers = "") =>
        Assert.AreEqual(0, AnalyzeCallback(body, extraMembers).Length, body);

    private static void AssertVulnerable(string body, string extraMembers = "") =>
        CollectionAssert.AreEquivalent(new[] { "onNEP17Payment" }, AnalyzeCallback(body, extraMembers), body);

    [TestMethod]
    public void TokenCallbacks_WritesInHelpers_ProtectedByCallbackCheck_AreNotFlagged()
    {
        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        Credit(amount);
", CreditHelper);

        AssertProtected(@"
        if (Runtime.CallingScriptHash == NEO.Hash) Credit(amount);
", CreditHelper);

        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) return;
        Credit(amount);
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_HelperWrite_BeforeCallerCheck_AreFlagged()
    {
        AssertVulnerable(@"
        Credit(amount);
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_HelperCheckingCallerBeforeItsWrite_AreNotFlagged()
    {
        AssertProtected(@"
        Credit(amount);
", @"

    private static void Credit(BigInteger amount)
    {
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }");
    }

    [TestMethod]
    public void TokenCallbacks_UnrelatedUnguardedMethods_DoNotAffectCallback()
    {
        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        Credit(amount);
", CreditHelper + @"

    public static void Other()
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }");
    }

    [TestMethod]
    public void TokenCallbacks_CallerCheckThroughLocalVariable_AreNotFlagged()
    {
        AssertProtected(@"
        UInt160 caller = Runtime.CallingScriptHash;
        if (caller != NEO.Hash) throw new Exception();
        Credit(amount);
", CreditHelper);

        AssertProtected(@"
        UInt160 caller = Runtime.CallingScriptHash;
        if (!(caller == NEO.Hash)) throw new Exception();
        Credit(amount);
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_CallerCheckThroughSwitch_AreNotFlagged()
    {
        AssertProtected(@"
        switch (Runtime.CallingScriptHash == NEO.Hash)
        {
            case true:
                Credit(amount);
                break;
            default:
                break;
        }
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_CallerCheckThroughAssert_AreNotFlagged()
    {
        AssertProtected(@"
        ExecutionEngine.Assert(Runtime.CallingScriptHash == NEO.Hash);
        Credit(amount);
", CreditHelper);

        AssertProtected(@"
        ExecutionEngine.Assert(Runtime.CallingScriptHash == NEO.Hash, ""invalid caller"");
        Credit(amount);
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_CallerCheckInsideLoop_AreNotFlagged()
    {
        AssertProtected(@"
        for (int i = 0; i < 10; i++)
        {
            if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
            Credit(amount);
        }
", CreditHelper);

        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        for (int i = 0; i < 10; i++) Credit(amount);
", CreditHelper);

        AssertProtected(@"
        while (true)
        {
            if (Runtime.CallingScriptHash != NEO.Hash) break;
            Credit(amount);
            return;
        }
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_CallerCheckNotDominatingWrite_AreFlagged()
    {
        // The caller is only checked for positive amounts.
        AssertVulnerable(@"
        if (amount > 0)
        {
            if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        }
        Credit(amount);
", CreditHelper);

        // Neither comparison stops execution on a mismatch.
        AssertVulnerable(@"
        if (Runtime.CallingScriptHash != NEO.Hash) Runtime.Log(""unexpected caller"");
        if (Runtime.CallingScriptHash == GAS.Hash) { }
        Credit(amount);
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_WriteInCatchBlock_NotCoveredByTryCheck_AreFlagged()
    {
        // The catch block also runs for exceptions raised before the check.
        AssertVulnerable(@"
        try
        {
            if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
            Credit(amount);
        }
        catch { Credit(amount); }
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_CatchBlockWithoutWrite_AreNotFlagged()
    {
        AssertProtected(@"
        try
        {
            if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
            Credit(amount);
        }
        catch { }
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_WriteInFinallyWithoutCallerCheck_AreFlagged()
    {
        AssertVulnerable(@"
        try { Credit(amount); }
        finally { Credit(amount); }
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_LeavingTryFinallyWithReturnOrBreak_AreNotFlagged()
    {
        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        foreach (var item in new[] { 1, 2 })
        {
            try { Credit(amount); }
            finally { Runtime.Log(""credited""); }
            if (item == 2) return;
        }
", CreditHelper);

        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        foreach (var item in new[] { 1, 2 })
        {
            try
            {
                try { Credit(amount); }
                finally { Runtime.Log(""inner""); }
                if (item == 1) break;
            }
            finally { Runtime.Log(""outer""); }
        }
", CreditHelper);
    }

    [TestMethod]
    public void TokenCallbacks_WriteThroughStorageMapAfterCallerCheck_AreNotFlagged()
    {
        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        StorageMap map = new(Storage.CurrentContext, new byte[] { 0xAA });
        map.Put(new byte[] { 0x01 }, amount);
");
    }

    [TestMethod]
    public void TokenCallbacks_CallsOfVulnerableMethods_CountAsWrites()
    {
        const string recursion = @"

    private static void A(BigInteger amount) { B(amount); }

    private static void B(BigInteger amount)
    {
        // Keep the write reachable even when the compiler eliminates non-returning calls.
        if (amount > 0) A(amount - 1);
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, amount);
    }";

        // A and B check nothing, so a callback reaching them writes unprotected.
        AssertVulnerable(@"
        A(amount);
", recursion);

        // A check in the callback protects the call chain it precedes.
        AssertProtected(@"
        if (Runtime.CallingScriptHash != NEO.Hash) throw new Exception();
        A(amount);
", recursion);
    }
}
