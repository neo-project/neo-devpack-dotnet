// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_MissingCheckWitness.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler.SecurityAnalyzer;
using Neo.Compiler.CSharp.UnitTests.Syntax;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.SmartContract.Testing;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;

namespace Neo.Compiler.CSharp.UnitTests.SecurityAnalyzer
{
    [TestClass]
    public class MissingCheckWitnessTests : DebugAndTestBase<Contract_MissingCheckWitness>
    {
        [TestMethod]
        public void Test_MissingCheckWitness()
        {
            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(NefFile, Manifest, null);
            // UnsafeUpdate writes storage without CheckWitness - should be flagged
            Assert.IsTrue(result.vulnerableMethodNames.Contains("unsafeUpdate"));
            // UnsafeLocalUpdate writes local storage without CheckWitness - should be flagged
            Assert.IsTrue(result.vulnerableMethodNames.Contains("unsafeLocalUpdate"));
            // SafeUpdate has CheckWitness - should NOT be flagged
            Assert.IsFalse(result.vulnerableMethodNames.Contains("safeUpdate"));
            // SafeUpdateViaHelper delegates CheckWitness to helper - should NOT be flagged
            Assert.IsFalse(result.vulnerableMethodNames.Contains("safeUpdateViaHelper"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_WarningInfo()
        {
            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(NefFile, Manifest, null);
            string warning = result.GetWarningInfo(print: false);
            Assert.IsTrue(warning.Contains("[SECURITY]"));
            Assert.IsTrue(warning.Contains("unsafeUpdate"));
            Assert.IsTrue(warning.Contains("unsafeLocalUpdate"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotSkip_UnderscorePrefixedPublicAbiMethods()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.ComponentModel;

public class Contract : SmartContract
{
    [DisplayName(""_admin_transfer"")]
    public static void AdminTransfer()
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }
}";

            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                context.CreateExecutable(),
                context.CreateManifest(),
                null);

            Assert.IsTrue(result.vulnerableMethodNames.Contains("_admin_transfer"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Skips_Deploy_And_Initialize_Callbacks()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void _deploy(object data, bool update)
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void _initialize()
    {
        Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }
}";

            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                context.CreateExecutable(),
                context.CreateManifest(),
                null);

            Assert.IsFalse(result.vulnerableMethodNames.Contains("_deploy"));
            Assert.IsFalse(result.vulnerableMethodNames.Contains("_initialize"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Skips_Payment_And_Oracle_Callbacks()
        {
            // Both callbacks check their caller. TokenCallbackAuthorizationAnalyzer owns that
            // check, so this analyzer must not ask for a witness check here.
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

public class Contract : SmartContract
{
    public static void OnNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        ExecutionEngine.Assert(Runtime.CallingScriptHash == GAS.Hash, ""GAS only"");
        StorageMap credits = new(Storage.CurrentContext, 0x01);
        credits.Put(from, (BigInteger)credits.Get(from) + amount);
    }

    public static void OnOracleResponse(string url, object userData, OracleResponseCode code, string result)
    {
        ExecutionEngine.Assert(Runtime.CallingScriptHash == Oracle.Hash, ""only the oracle"");
        Storage.Put(Storage.CurrentContext, ""price"", result);
    }
}";

            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var nef = context.CreateExecutable();
            var manifest = context.CreateManifest();

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(nef, manifest, null);
            Assert.AreEqual(0, result.vulnerableMethodNames.Count, string.Join(", ", result.vulnerableMethodNames));
            Assert.AreEqual("", result.GetWarningInfo(print: false));

            var callbackResult = TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(nef, manifest, null);
            Assert.AreEqual(0, callbackResult.vulnerableMethodNames.Count);
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_DominatingWitness()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void GuardedUpdate(UInt160 owner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(owner));
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }
}";

            var result = AnalyzeSource(source);

            Assert.IsFalse(result.vulnerableMethodNames.Contains("guardedUpdate"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Flags_WhenBranchBypassesWitness()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void BranchBypass(UInt160 owner, bool checkWitness)
    {
        if (checkWitness)
            ExecutionEngine.Assert(Runtime.CheckWitness(owner));

        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void LifecycleBranchBypass(UInt160 owner, bool checkWitness)
    {
        if (checkWitness)
            ExecutionEngine.Assert(Runtime.CheckWitness(owner));

        ContractManagement.Destroy();
    }
}";

            var result = AnalyzeSource(source);

            Assert.IsTrue(result.vulnerableMethodNames.Contains("branchBypass"));
            Assert.IsTrue(result.unauthenticatedLifecycleMethodNames.Contains("lifecycleBranchBypass"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_RequiresHelperWitnessToDominateWrite()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void GuardedViaHelper(UInt160 owner)
    {
        EnsureWitness(owner);
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void HelperBranchBypass(UInt160 owner, bool verifyOnly)
    {
        if (verifyOnly)
        {
            EnsureWitness(owner);
            return;
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }

    private static void EnsureWitness(UInt160 owner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(owner));
    }
}";

            var result = AnalyzeSource(source);

            Assert.IsFalse(result.vulnerableMethodNames.Contains("guardedViaHelper"));
            Assert.IsTrue(result.vulnerableMethodNames.Contains("helperBranchBypass"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DistinguishesRecursiveAndGuaranteedHelpers()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void RecursiveHelperUpdate(UInt160 owner, bool recurse, bool checkWitness)
    {
        MaybeCheckWitness(owner, recurse, checkWitness);
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void GuaranteedHelperUpdate(UInt160 owner)
    {
        EnsureWitness(owner);
        Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }

    private static void MaybeCheckWitness(UInt160 owner, bool recurse, bool checkWitness)
    {
        if (recurse)
            MaybeCheckWitness(owner, false, checkWitness);

        if (!checkWitness)
            return;

        EnsureWitness(owner);
    }

    private static void EnsureWitness(UInt160 owner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(owner));
    }
}";

            var result = AnalyzeSource(source);

            Assert.IsTrue(result.vulnerableMethodNames.Contains("recursiveHelperUpdate"));
            Assert.IsFalse(result.vulnerableMethodNames.Contains("guaranteedHelperUpdate"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotTreatNonReturningHelperAsWitness()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System;

public class Contract : SmartContract
{
    public static void CatchWrite()
    {
        try
        {
            AlwaysThrow();
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
        }
    }

    private static void AlwaysThrow()
    {
        throw new Exception();
    }
}";

            var result = AnalyzeSource(source);

            Assert.IsTrue(result.vulnerableMethodNames.Contains("catchWrite"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Flags_DynamicCall_WithoutWitness()
        {
            const int helperOffset = 8;
            byte[] script =
            [
                (byte)OpCode.PUSHA, .. BitConverter.GetBytes(helperOffset),
                (byte)OpCode.CALLA,
                (byte)OpCode.RET,
                (byte)OpCode.RET,
                (byte)OpCode.SYSCALL, .. BitConverter.GetBytes(ApplicationEngine.System_Storage_Put.Hash),
                (byte)OpCode.RET
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script),
                CreateManifest(
                    Method("dynamicWrite", 0),
                    Method("_deploy", 7)),
                null);

            Assert.IsTrue(result.vulnerableMethodNames.Contains("dynamicWrite"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Flags_ContractManagementUpdate_ViaCallT_WithoutWitness()
        {
            byte[] script =
            [
                (byte)OpCode.CALLT, 0x00, 0x00,
                (byte)OpCode.RET
            ];

            MethodToken[] tokens =
            [
                LifecycleToken("update", CallFlags.All)
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script, tokens),
                CreateManifest(Method("unsafeUpgrade", 0)),
                null);

            Assert.IsTrue(result.unauthenticatedLifecycleMethodNames.Contains("unsafeUpgrade"));
            // It does not write storage, so it must not appear in the storage-write list.
            Assert.IsFalse(result.vulnerableMethodNames.Contains("unsafeUpgrade"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Flags_ContractManagementDestroy_ViaCallT_WithoutWitness()
        {
            byte[] script =
            [
                (byte)OpCode.CALLT, 0x00, 0x00,
                (byte)OpCode.RET
            ];

            MethodToken[] tokens =
            [
                LifecycleToken("destroy", CallFlags.All)
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script, tokens),
                CreateManifest(Method("unsafeDestroy", 0)),
                null);

            Assert.IsTrue(result.unauthenticatedLifecycleMethodNames.Contains("unsafeDestroy"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_ContractManagementUpdate_WhenWitnessPresent()
        {
            // SYSCALL CheckWitness, ASSERT, then CALLT update, then RET.
            var script = new List<byte>();
            script.Add((byte)OpCode.SYSCALL);
            script.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Runtime_CheckWitness.Hash));
            script.Add((byte)OpCode.ASSERT);
            script.Add((byte)OpCode.CALLT);
            script.Add(0x00);
            script.Add(0x00);
            script.Add((byte)OpCode.RET);

            MethodToken[] tokens =
            [
                LifecycleToken("update", CallFlags.All)
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script.ToArray(), tokens),
                CreateManifest(Method("guardedUpgrade", 0)),
                null);

            Assert.IsFalse(result.unauthenticatedLifecycleMethodNames.Contains("guardedUpgrade"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_NonWriteCapableContractManagementToken()
        {
            byte[] script =
            [
                (byte)OpCode.CALLT, 0x00, 0x00,
                (byte)OpCode.RET
            ];

            // Read-only call flags must not be reported as a lifecycle mutation.
            MethodToken[] tokens =
            [
                LifecycleToken("update", CallFlags.ReadOnly)
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script, tokens),
                CreateManifest(Method("readOnlyish", 0)),
                null);

            Assert.IsFalse(result.unauthenticatedLifecycleMethodNames.Contains("readOnlyish"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_InvalidLifecycleTokenIndex()
        {
            byte[] script =
            [
                (byte)OpCode.CALLT, 0x01, 0x00,
                (byte)OpCode.RET
            ];

            MethodToken[] tokens =
            [
                LifecycleToken("update", CallFlags.All)
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script, tokens),
                CreateManifest(Method("badToken", 0)),
                null);

            Assert.IsFalse(result.unauthenticatedLifecycleMethodNames.Contains("badToken"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_NonLifecycleContractManagementToken()
        {
            byte[] script =
            [
                (byte)OpCode.CALLT, 0x00, 0x00,
                (byte)OpCode.RET
            ];

            MethodToken[] tokens =
            [
                LifecycleToken("getContract", CallFlags.All)
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script, tokens),
                CreateManifest(Method("readContract", 0)),
                null);

            Assert.IsFalse(result.unauthenticatedLifecycleMethodNames.Contains("readContract"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Flags_ContractManagementUpdate_ViaSyscallPattern()
        {
            byte[] updateBytes = Encoding.UTF8.GetBytes("update");
            byte[] hashBytes = NativeContract.ContractManagement.Hash.GetSpan().ToArray();

            var script = new List<byte>();
            script.Add((byte)OpCode.PUSHDATA1);
            script.Add((byte)updateBytes.Length);
            script.AddRange(updateBytes);
            script.Add((byte)OpCode.PUSHDATA1);
            script.Add((byte)hashBytes.Length);
            script.AddRange(hashBytes);
            script.Add((byte)OpCode.SYSCALL);
            script.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Contract_Call.Hash));
            script.Add((byte)OpCode.RET);

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script.ToArray(), Array.Empty<MethodToken>()),
                CreateManifest(Method("unsafeUpgrade", 0)),
                null);

            Assert.IsTrue(result.unauthenticatedLifecycleMethodNames.Contains("unsafeUpgrade"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_ShortContractCallSyscallPattern()
        {
            byte[] script =
            [
                (byte)OpCode.SYSCALL,
                .. BitConverter.GetBytes(ApplicationEngine.System_Contract_Call.Hash),
                (byte)OpCode.RET
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script, Array.Empty<MethodToken>()),
                CreateManifest(Method("tooShort", 0)),
                null);

            Assert.IsFalse(result.unauthenticatedLifecycleMethodNames.Contains("tooShort"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_NonLifecycleContractCallSyscallPattern()
        {
            byte[] methodBytes = Encoding.UTF8.GetBytes("balanceOf");
            byte[] hashBytes = NativeContract.ContractManagement.Hash.GetSpan().ToArray();

            var script = new List<byte>();
            script.Add((byte)OpCode.PUSHDATA1);
            script.Add((byte)methodBytes.Length);
            script.AddRange(methodBytes);
            script.Add((byte)OpCode.PUSHDATA1);
            script.Add((byte)hashBytes.Length);
            script.AddRange(hashBytes);
            script.Add((byte)OpCode.SYSCALL);
            script.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Contract_Call.Hash));
            script.Add((byte)OpCode.RET);

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script.ToArray(), Array.Empty<MethodToken>()),
                CreateManifest(Method("readCall", 0)),
                null);

            Assert.IsFalse(result.unauthenticatedLifecycleMethodNames.Contains("readCall"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DoesNotFlag_WrongLifecycleSyscallHash()
        {
            byte[] updateBytes = Encoding.UTF8.GetBytes("update");
            byte[] hashBytes = new byte[20];

            var script = new List<byte>();
            script.Add((byte)OpCode.PUSHDATA1);
            script.Add((byte)updateBytes.Length);
            script.AddRange(updateBytes);
            script.Add((byte)OpCode.PUSHDATA1);
            script.Add((byte)hashBytes.Length);
            script.AddRange(hashBytes);
            script.Add((byte)OpCode.SYSCALL);
            script.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Contract_Call.Hash));
            script.Add((byte)OpCode.RET);

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script.ToArray(), Array.Empty<MethodToken>()),
                CreateManifest(Method("wrongHash", 0)),
                null);

            Assert.IsFalse(result.unauthenticatedLifecycleMethodNames.Contains("wrongHash"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_WarningInfo_IncludesLifecycleSection()
        {
            byte[] script =
            [
                (byte)OpCode.CALLT, 0x00, 0x00,
                (byte)OpCode.RET
            ];

            MethodToken[] tokens =
            [
                LifecycleToken("update", CallFlags.All)
            ];

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script, tokens),
                CreateManifest(Method("unsafeUpgrade", 0)),
                null);

            string warning = result.GetWarningInfo(print: false);
            Assert.IsTrue(warning.Contains("[SECURITY]"));
            Assert.IsTrue(warning.Contains("ContractManagement.Update/Destroy"));
            Assert.IsTrue(warning.Contains("unsafeUpgrade"));
        }

        [TestMethod]
        public void Test_MissingCheckWitness_Flags_InvertedAndUnenforcedWitnessChecks()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System;

public class Contract : SmartContract
{
    public static void InvertedBranchWrite(UInt160 owner)
    {
        if (!Runtime.CheckWitness(owner))
            Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void EarlyReturnOnWitnessDestroy(UInt160 owner)
    {
        if (Runtime.CheckWitness(owner))
            return;

        ContractManagement.Destroy();
    }

    public static void UncheckedLocalWrite(UInt160 owner)
    {
        bool ok = Runtime.CheckWitness(owner);
        if (ok || !ok)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }

    public static void SwallowedThrowWrite(UInt160 owner)
    {
        try
        {
            if (!Runtime.CheckWitness(owner))
                throw new Exception();
        }
        catch
        {
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 1);
    }

    public static void ProperlyGuardedIfThrow(UInt160 owner)
    {
        if (!Runtime.CheckWitness(owner))
            throw new Exception();

        Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
    }

    public static void ProperlyGuardedMultiOwner(UInt160 primary, UInt160 secondary)
    {
        if (Runtime.CheckWitness(primary) || Runtime.CheckWitness(secondary))
            Storage.Put(Storage.CurrentContext, new byte[] { 0x05 }, 1);
    }

    public static void BypassableDisjunctionWrite(UInt160 owner, bool skip)
    {
        if (skip || Runtime.CheckWitness(owner))
            Storage.Put(Storage.CurrentContext, new byte[] { 0x06 }, 1);
    }
}";

            var result = AnalyzeSource(source);

            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "invertedBranchWrite");
            CollectionAssert.Contains(result.unauthenticatedLifecycleMethodNames.ToArray(), "earlyReturnOnWitnessDestroy");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "uncheckedLocalWrite");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "swallowedThrowWrite");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "bypassableDisjunctionWrite");

            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "properlyGuardedIfThrow");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "properlyGuardedMultiOwner");
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DistinguishesPredicateHelpersFromEnforcingHelpers()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    private static bool IsOwner(UInt160 owner) => Runtime.CheckWitness(owner);

    public static void IgnoredPredicateHelper(UInt160 owner)
    {
        IsOwner(owner);
        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void InvertedPredicateHelper(UInt160 owner)
    {
        if (!IsOwner(owner))
            Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }

    public static void AssertedPredicateHelper(UInt160 owner)
    {
        ExecutionEngine.Assert(IsOwner(owner));
        Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 1);
    }

    public static void BranchedPredicateHelper(UInt160 owner)
    {
        if (IsOwner(owner))
            Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
    }
}";

            var result = AnalyzeSource(source);

            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "ignoredPredicateHelper");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "invertedPredicateHelper");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "assertedPredicateHelper");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "branchedPredicateHelper");
        }

        [TestMethod]
        public void Test_MissingCheckWitness_HandlesEqualityNullNestedTryFinallyAndThrowingHelpers()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System;

public class Contract : SmartContract
{
    private static void RequireByThrow(UInt160 owner)
    {
        if (!Runtime.CheckWitness(owner))
            throw new Exception();
    }

    private static void RequireByAssert(UInt160 owner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(owner), ""unauthorized"");
    }

    public static void NullComparisonBypassWrite(UInt160 owner)
    {
        object ok = Runtime.CheckWitness(owner);
        if (ok != null)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void NestedTryFinallyDoesNotPopOuterCatch(UInt160 owner)
    {
        try
        {
            try
            {
                Runtime.Log(""inner"");
            }
            finally
            {
                Runtime.Log(""cleanup"");
            }

            if (!Runtime.CheckWitness(owner))
                throw new Exception();
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
        }
    }

    public static void FinallyWriteOnFailedWitnessThrow(UInt160 owner)
    {
        try
        {
            try
            {
                if (!Runtime.CheckWitness(owner))
                    throw new Exception();
            }
            finally
            {
                Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 1);
            }
        }
        catch
        {
        }
    }

    public static void CaughtThrowingHelperWrite(UInt160 owner)
    {
        try
        {
            RequireByThrow(owner);
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
        }
    }

    public static void CaughtAssertingHelperIsSafe(UInt160 owner)
    {
        try
        {
            RequireByAssert(owner);
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x05 }, 1);
        }
    }

    public static void ExplicitBooleanEqualityAndHighLocalSlotSafe(UInt160 owner)
    {
        int a = 1, b = 2, c = 3, d = 4, e = 5, f = 6, g = 7;
        bool ok = Runtime.CheckWitness(owner);
        if (ok == false)
            return;
        if (ok != true)
            return;
        Storage.Put(Storage.CurrentContext, new byte[] { 0x06 }, a + b + c + d + e + f + g);
    }

    public static void BoolAndOrGuardVariants(UInt160 owner, bool flag)
    {
        bool ok = Runtime.CheckWitness(owner);
        bool guarded = ok & flag;
        if (guarded)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x07 }, 1);
    }

    public static void BoolOrUnguardedVariant(UInt160 owner, bool flag)
    {
        bool ok = Runtime.CheckWitness(owner);
        bool unguarded = ok | flag;
        if (unguarded)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x08 }, 1);
    }
}";

            var result = AnalyzeSource(source);

            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "nullComparisonBypassWrite");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "nestedTryFinallyDoesNotPopOuterCatch");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "finallyWriteOnFailedWitnessThrow");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "caughtThrowingHelperWrite");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "boolOrUnguardedVariant");

            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "caughtAssertingHelperIsSafe");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "explicitBooleanEqualityAndHighLocalSlotSafe");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "boolAndOrGuardVariants");
        }

        [TestMethod]
        public void Test_MissingCheckWitness_BytecodeEqualityNumericAndStackPrimitives()
        {
            // Method 1 (vulnerable): CheckWitness != 2 (NUMNOTEQUAL against PUSH2) -> always true -> Storage.Put
            var m1 = new List<byte>();
            m1.Add((byte)OpCode.PUSH0);
            m1.Add((byte)OpCode.SYSCALL);
            m1.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Runtime_CheckWitness.Hash));
            m1.Add((byte)OpCode.PUSH2);
            m1.Add((byte)OpCode.NUMNOTEQUAL);
            m1.Add((byte)OpCode.JMPIFNOT);
            m1.Add(0x07); // skip SYSCALL Storage.Put (5 bytes) + JMP (2 bytes)
            m1.Add((byte)OpCode.SYSCALL);
            m1.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Storage_Put.Hash));
            m1.Add((byte)OpCode.RET);

            // Method 2 (safe): CheckWitness == 0 -> JMPEQ skips Storage.Put, exercising DUP/SWAP/OVER/TUCK/NIP/NZ/CONVERT/BOOLAND/BOOLOR/PUSHINT8
            var m2 = new List<byte>();
            m2.Add((byte)OpCode.PUSH0);
            m2.Add((byte)OpCode.SYSCALL);
            m2.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Runtime_CheckWitness.Hash));
            m2.Add((byte)OpCode.DUP);
            m2.Add((byte)OpCode.PUSHT);
            m2.Add((byte)OpCode.SWAP);
            m2.Add((byte)OpCode.OVER);
            m2.Add((byte)OpCode.TUCK);
            m2.Add((byte)OpCode.DROP);
            m2.Add((byte)OpCode.NIP);
            m2.Add((byte)OpCode.BOOLAND);
            m2.Add((byte)OpCode.PUSHF);
            m2.Add((byte)OpCode.BOOLOR);
            m2.Add((byte)OpCode.NZ);
            m2.Add((byte)OpCode.CONVERT);
            m2.Add((byte)VM.Types.StackItemType.Boolean);
            m2.Add((byte)OpCode.PUSHINT8);
            m2.Add(0x00);
            m2.Add((byte)OpCode.JMPEQ);
            m2.Add(0x07); // jump over Storage.Put (5 bytes) + 2 = RET
            m2.Add((byte)OpCode.SYSCALL);
            m2.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Storage_Put.Hash));
            m2.Add((byte)OpCode.RET);

            // Method 3 (vulnerable): CheckWitness == PUSH0 with EQUAL (Boolean != Integer(0)) -> NOTEQUAL is always true -> Storage.Put
            var m3 = new List<byte>();
            m3.Add((byte)OpCode.PUSH0);
            m3.Add((byte)OpCode.SYSCALL);
            m3.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Runtime_CheckWitness.Hash));
            m3.Add((byte)OpCode.PUSH0);
            m3.Add((byte)OpCode.NOTEQUAL);
            m3.Add((byte)OpCode.JMPIFNOT);
            m3.Add(0x07);
            m3.Add((byte)OpCode.SYSCALL);
            m3.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Storage_Put.Hash));
            m3.Add((byte)OpCode.RET);

            int offset1 = 0;
            int offset2 = m1.Count;
            int offset3 = m1.Count + m2.Count;
            var script = new List<byte>();
            script.AddRange(m1);
            script.AddRange(m2);
            script.AddRange(m3);

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script.ToArray()),
                CreateManifest(
                    Method("numNotEqualTwoBypass", offset1),
                    Method("jmpeqZeroSafeStackOps", offset2),
                    Method("boolNotEqualIntZeroBypass", offset3)),
                null);

            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "numNotEqualTwoBypass");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "boolNotEqualIntZeroBypass");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "jmpeqZeroSafeStackOps");
        }

        [TestMethod]
        public void Test_MissingCheckWitness_CoversNumericConstantsBoolJoinsAndAbortBranches()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static void DoubleNegatedBoolAndGuard(UInt160 a, UInt160 b)
    {
        bool na = !Runtime.CheckWitness(a);
        bool nb = !Runtime.CheckWitness(b);
        if (na & nb)
            return;

        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void DoublePositiveBoolOrGuard(UInt160 a, UInt160 b)
    {
        bool wa = Runtime.CheckWitness(a);
        bool wb = Runtime.CheckWitness(b);
        if (wa | wb)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }

    public static void AbortOnFailedWitnessSafe(UInt160 owner)
    {
        if (!Runtime.CheckWitness(owner))
            ExecutionEngine.Abort();

        Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 1);
    }

    public static void BoolAndWithConstantFalseSafe(UInt160 owner)
    {
        bool ok = Runtime.CheckWitness(owner);
        if (ok & false)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
    }

    public static void BoolOrWithConstantTrueBypass(UInt160 owner)
    {
        bool ok = Runtime.CheckWitness(owner);
        if (ok | true)
            Storage.Put(Storage.CurrentContext, new byte[] { 0x05 }, 1);
    }
}";
            var sourceResult = AnalyzeSource(source);
            CollectionAssert.DoesNotContain(sourceResult.vulnerableMethodNames.ToArray(), "doubleNegatedBoolAndGuard");
            CollectionAssert.DoesNotContain(sourceResult.vulnerableMethodNames.ToArray(), "doublePositiveBoolOrGuard");
            CollectionAssert.DoesNotContain(sourceResult.vulnerableMethodNames.ToArray(), "abortOnFailedWitnessSafe");
            CollectionAssert.DoesNotContain(sourceResult.vulnerableMethodNames.ToArray(), "boolAndWithConstantFalseSafe");
            CollectionAssert.Contains(sourceResult.vulnerableMethodNames.ToArray(), "boolOrWithConstantTrueBypass");

            // Bytecode covering PUSH1/NUMEQUAL/JMPNE/PUSHM1/PUSHINT16(1)/PUSHINT32(2)/CONVERT(Integer)/stack cap
            var m1 = new List<byte>();
            for (int i = 0; i < 9; i++)
                m1.Add((byte)OpCode.PUSHM1);
            m1.Add((byte)OpCode.SYSCALL);
            m1.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Runtime_CheckWitness.Hash));
            m1.Add((byte)OpCode.PUSHINT16);
            m1.AddRange(BitConverter.GetBytes((short)1));
            m1.Add((byte)OpCode.NUMEQUAL);
            m1.Add((byte)OpCode.PUSH1);
            m1.Add((byte)OpCode.JMPNE);
            m1.Add(0x07); // jump to RET when CheckWitness != 1
            m1.Add((byte)OpCode.SYSCALL);
            m1.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Storage_Put.Hash));
            m1.Add((byte)OpCode.RET);

            var m2 = new List<byte>();
            m2.Add((byte)OpCode.PUSH0);
            m2.Add((byte)OpCode.SYSCALL);
            m2.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Runtime_CheckWitness.Hash));
            m2.Add((byte)OpCode.CONVERT);
            m2.Add((byte)VM.Types.StackItemType.Integer);
            m2.Add((byte)OpCode.PUSHINT32);
            m2.AddRange(BitConverter.GetBytes(2));
            m2.Add((byte)OpCode.NUMEQUAL);
            m2.Add((byte)OpCode.JMPIFNOT);
            m2.Add(0x07);
            m2.Add((byte)OpCode.SYSCALL);
            m2.AddRange(BitConverter.GetBytes(ApplicationEngine.System_Storage_Put.Hash));
            m2.Add((byte)OpCode.RET);

            var script = new List<byte>();
            script.AddRange(m1);
            script.AddRange(m2);

            var bcResult = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script.ToArray()),
                CreateManifest(
                    Method("numEqualOneJmpneSafe", 0),
                    Method("convertIntUnknownBypass", m1.Count)),
                null);

            CollectionAssert.DoesNotContain(bcResult.vulnerableMethodNames.ToArray(), "numEqualOneJmpneSafe");
            CollectionAssert.Contains(bcResult.vulnerableMethodNames.ToArray(), "convertIntUnknownBypass");
        }

        [TestMethod]
        public void Test_MissingCheckWitness_DistinguishesExceptionalAndNormalEndFinally()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System;

public class Contract : SmartContract
{
    public static void GuardedThrowInTryFinallySafe(UInt160 owner)
    {
        try
        {
            if (!Runtime.CheckWitness(owner))
                throw new Exception();
        }
        finally
        {
            Runtime.Log(""cleanup"");
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void GuardedThrowWithNestedFinallySafe(UInt160 owner)
    {
        try
        {
            if (!Runtime.CheckWitness(owner))
                throw new Exception();
        }
        finally
        {
            try
            {
                Runtime.Log(""inner"");
            }
            finally
            {
                Runtime.Log(""inner-cleanup"");
            }
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }

    public static void GuardedThrowWithWriteAfterNestedFinallyVulnerable(UInt160 owner)
    {
        try
        {
            if (!Runtime.CheckWitness(owner))
                throw new Exception();
        }
        finally
        {
            try
            {
                Runtime.Log(""inner"");
            }
            finally
            {
                Runtime.Log(""inner-cleanup"");
            }

            Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 1);
        }
    }

    public static void PartialGuardTryFinallyVulnerable(UInt160 owner, bool enforce)
    {
        try
        {
            if (enforce)
            {
                if (!Runtime.CheckWitness(owner))
                    throw new Exception();
            }
        }
        finally
        {
            Runtime.Log(""cleanup"");
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
    }

    public static void TryCatchRethrowWithFinallySafe(UInt160 owner)
    {
        try
        {
            if (!Runtime.CheckWitness(owner))
                throw new Exception();
        }
        catch
        {
            Runtime.Log(""catch"");
            throw;
        }
        finally
        {
            Runtime.Log(""finally"");
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x05 }, 1);
    }

    public static void TryCatchSwallowWithFinallyVulnerable(UInt160 owner)
    {
        try
        {
            if (!Runtime.CheckWitness(owner))
                throw new Exception();
        }
        catch
        {
            Runtime.Log(""catch"");
        }
        finally
        {
            Runtime.Log(""finally"");
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x06 }, 1);
    }
}";

            var result = AnalyzeSource(source);

            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "guardedThrowInTryFinallySafe");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "guardedThrowWithNestedFinallySafe");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "tryCatchRethrowWithFinallySafe");

            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "guardedThrowWithWriteAfterNestedFinallyVulnerable");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "partialGuardTryFinallyVulnerable");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "tryCatchSwallowWithFinallyVulnerable");
        }

        [TestMethod]
        public void Test_MissingCheckWitness_TracksCatchableTryInstructionsWithoutEndTryFalsePositives()
        {
            const string source = @"using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System;

public class CatchableContract : SmartContract
{
    public static void SafeEarlyReturnInTry(UInt160 owner, UInt160 externalContract)
    {
        try
        {
            if (!Runtime.CheckWitness(owner))
                return;
            Contract.Call(externalContract, ""ping"", CallFlags.ReadOnly);
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
        }
    }

    public static void VulnerableExternalCallCatchBypass(UInt160 owner, UInt160 externalContract)
    {
        try
        {
            Contract.Call(externalContract, ""ping"", CallFlags.ReadOnly);
            if (!Runtime.CheckWitness(owner))
                ExecutionEngine.Abort();
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
        }
    }

    public static void VulnerableTokenCallCatchBypass(UInt160 owner)
    {
        try
        {
            _ = GAS.BalanceOf(owner);
            ExecutionEngine.Assert(Runtime.CheckWitness(owner));
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 1);
        }
    }

    public static void VulnerableDivisionCatchBypass(UInt160 owner, int divisor)
    {
        try
        {
            int q = 10 / divisor;
            if (q > 0)
                ExecutionEngine.Assert(Runtime.CheckWitness(owner));
            else
                ExecutionEngine.Abort();
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
        }
    }

    public static void ThrowInsideFinallyReachesOuterCatch(UInt160 owner)
    {
        try
        {
            try
            {
                if (!Runtime.CheckWitness(owner))
                    throw new Exception();
            }
            finally
            {
                throw new Exception();
            }
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x05 }, 1);
        }
    }

    public static void MultipleNormalEndTryExitsWithFinally(int x)
    {
        try
        {
            if (x > 5)
                return;
            if (x < 0)
                return;
        }
        finally
        {
            Runtime.Log(""cleanup"");
        }

        Storage.Put(Storage.CurrentContext, new byte[] { 0x06 }, x);
    }
}";

            var result = AnalyzeSource(source);

            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "safeEarlyReturnInTry");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "vulnerableExternalCallCatchBypass");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "vulnerableTokenCallCatchBypass");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "vulnerableDivisionCatchBypass");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "throwInsideFinallyReachesOuterCatch");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "multipleNormalEndTryExitsWithFinally");
        }

        [TestMethod]
        public void Test_ExceptionPropagationAcrossHelperBoundaries()
        {
            const string source = @"
using System;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class HelperExceptionBoundaryContract : SmartContract
{
    private static int MayThrowOrReturnFirst(int x)
    {
        if (x < 0)
            throw new Exception(""bad"");
        return x;
    }

    private static void GuardedFirst(UInt160 owner, int x)
    {
        try
        {
            _ = MayThrowOrReturnFirst(x);
            ExecutionEngine.Assert(Runtime.CheckWitness(owner));
        }
        catch
        {
            return;
        }
    }

    public static void BypassViaEarlierThrowingHelper(UInt160 owner, int x)
    {
        GuardedFirst(owner, x);
        Storage.Put(Storage.CurrentContext, new byte[] { 0x10 }, x);
    }

    private static void GuardedSecond(UInt160 owner, int x)
    {
        try
        {
            _ = MayThrowOrReturnSecond(x);
            ExecutionEngine.Assert(Runtime.CheckWitness(owner));
        }
        catch
        {
            return;
        }
    }

    private static int MayThrowOrReturnSecond(int x)
    {
        if (x < 0)
            throw new Exception(""bad"");
        return x;
    }

    public static void BypassViaLaterThrowingHelper(UInt160 owner, int x)
    {
        GuardedSecond(owner, x);
        Storage.Put(Storage.CurrentContext, new byte[] { 0x11 }, x);
    }

    private static int LookupAndVerify(int[] items, int idx, UInt160 owner)
    {
        int value = items[idx];
        ExecutionEngine.Assert(Runtime.CheckWitness(owner));
        return value;
    }

    public static void BypassViaEscapingPickItem(int[] items, int idx, UInt160 owner)
    {
        try
        {
            _ = LookupAndVerify(items, idx, owner);
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x12 }, 1);
        }
    }
}";

            var result = AnalyzeSource(source);

            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "bypassViaEarlierThrowingHelper");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "bypassViaLaterThrowingHelper");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "bypassViaEscapingPickItem");
        }

        [TestMethod]
        public void Test_RawDivInsideTryIsVmFaultNotCatchableException()
        {
            byte[] script;
            int catchOffset;
            using (var sb = new ScriptBuilder())
            {
                // TRY catchOffset(14), 0 -> PUSH1; PUSH0; DIV; CheckWitness; ASSERT; ENDTRY +17
                sb.Emit(OpCode.TRY, new byte[] { 14, 0 });
                sb.EmitPush(1);
                sb.EmitPush(0);
                sb.Emit(OpCode.DIV);
                sb.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
                sb.Emit(OpCode.ASSERT);
                sb.Emit(OpCode.ENDTRY, new byte[] { 17 });
                catchOffset = sb.Length;
                // Catch handler: DROP; Storage.Put; ENDTRY +2; RET (never reachable from OpCode.DIV fault)
                sb.Emit(OpCode.DROP);
                sb.EmitSysCall(ApplicationEngine.System_Storage_GetContext);
                sb.EmitPush(new byte[] { 0x01 });
                sb.EmitPush(1);
                sb.EmitSysCall(ApplicationEngine.System_Storage_Put);
                sb.Emit(OpCode.ENDTRY, new byte[] { 2 });
                sb.Emit(OpCode.RET);
                script = sb.ToArray();
            }

            // Confirm the exact catch offset matches the TRY operand (offset 0 + 14).
            Assert.AreEqual(14, catchOffset);

            // Confirm NeoVM itself halts in FAULT on DIV by zero instead of entering catch.
            using (var engine = new ExecutionEngine())
            {
                engine.LoadScript(new Script(script));
                Assert.AreEqual(VMState.FAULT, engine.Execute());
            }

            var result = MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                CreateNefFile(script),
                CreateManifest(Method("main", 0)));

            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "main");
        }

        [TestMethod]
        public void Test_RecursivePredicatesAndEnforcingFinally()
        {
            const string source = @"
using System;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class RecursivePredicateAndFinallyContract : SmartContract
{
    private static bool RecursivePositive(UInt160 owner, bool recurse)
    {
        if (recurse && RecursivePositive(owner, false))
            return Runtime.CheckWitness(owner);

        return false;
    }

    private static bool MutuallyRecursiveA(UInt160 owner, int n)
    {
        if (n <= 0)
            return Runtime.CheckWitness(owner);
        return !MutuallyRecursiveB(owner, n - 1);
    }

    private static bool MutuallyRecursiveB(UInt160 owner, int n)
    {
        if (n <= 0)
            return !Runtime.CheckWitness(owner);
        return MutuallyRecursiveA(owner, n - 1);
    }

    public static void SafeViaRecursivePredicate(UInt160 owner, bool recurse)
    {
        if (RecursivePositive(owner, recurse))
            Storage.Put(Storage.CurrentContext, new byte[] { 0x01 }, 1);
    }

    public static void VulnerableViaMutuallyRecursiveFlip(UInt160 owner, int n)
    {
        if (MutuallyRecursiveA(owner, n))
            Storage.Put(Storage.CurrentContext, new byte[] { 0x02 }, 1);
    }

    public static void SafeOuterCatchViaFinally(UInt160 owner)
    {
        try
        {
            try
            {
                throw new Exception(""boom"");
            }
            finally
            {
                ExecutionEngine.Assert(Runtime.CheckWitness(owner));
            }
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 1);
        }
    }

    public static void VulnerableOuterCatchViaFinally(UInt160 owner, bool fail)
    {
        try
        {
            try
            {
                if (fail)
                    throw new Exception(""boom"");
            }
            finally
            {
                Runtime.Log(""cleanup"");
            }

            if (!Runtime.CheckWitness(owner))
                return;
        }
        catch
        {
            Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
        }
    }
}";

            var result = AnalyzeSource(source);

            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "safeViaRecursivePredicate");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "vulnerableViaMutuallyRecursiveFlip");
            CollectionAssert.DoesNotContain(result.vulnerableMethodNames.ToArray(), "safeOuterCatchViaFinally");
            CollectionAssert.Contains(result.vulnerableMethodNames.ToArray(), "vulnerableOuterCatchViaFinally");
        }

        private static MethodToken LifecycleToken(string method, CallFlags flags)
        {
            return new MethodToken
            {
                Hash = NativeContract.ContractManagement.Hash,
                Method = method,
                ParametersCount = (ushort)(method == "destroy" ? 0 : 3),
                HasReturnValue = false,
                CallFlags = flags
            };
        }

        private static NefFile CreateNefFile(byte[] script)
            => CreateNefFile(script, Array.Empty<MethodToken>());

        private static NefFile CreateNefFile(byte[] script, MethodToken[] tokens)
        {
            return new NefFile
            {
                Compiler = "test",
                Source = "test.cs",
                Tokens = tokens,
                Script = script
            };
        }

        private static ContractManifest CreateManifest(params ContractMethodDescriptor[] methods)
        {
            return new ContractManifest
            {
                Name = "TestContract",
                Groups = Array.Empty<ContractGroup>(),
                SupportedStandards = Array.Empty<string>(),
                Abi = new ContractAbi
                {
                    Methods = methods,
                    Events = Array.Empty<ContractEventDescriptor>()
                },
                Permissions = Array.Empty<ContractPermission>(),
                Trusts = WildcardContainer<ContractPermissionDescriptor>.Create(),
                Extra = null
            };
        }

        private static ContractMethodDescriptor Method(string name, int offset)
        {
            return new ContractMethodDescriptor
            {
                Name = name,
                Offset = offset,
                Parameters = Array.Empty<ContractParameterDefinition>(),
                ReturnType = ContractParameterType.Void,
                Safe = false
            };
        }

        private static MissingCheckWitnessAnalyzer.MissingCheckWitnessVulnerability AnalyzeSource(string source)
        {
            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            return MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(
                context.CreateExecutable(),
                context.CreateManifest(),
                null);
        }
    }
}
