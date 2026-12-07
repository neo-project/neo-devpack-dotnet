// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ModifierExceptionCleanup.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ModifierExceptionCleanup
{
    private static (NefFile Nef, ContractManifest Manifest) CompileWith(string source, CompilationOptions.OptimizationType optimize)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimize;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));
        var (nef, manifest, _) = context.CreateResults();
        return (nef, manifest);
    }

    [DataRow(CompilationOptions.OptimizationType.All)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [TestMethod]
    public void NoReentrant_CallbackThrowCaughtInBatchPayout_MustNotPermanentlyLockVault(CompilationOptions.OptimizationType optimize)
    {
        var vaultSource = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;
            using System.ComponentModel;
            using System.Numerics;

            [ContractPermission(Permission.Any, "onNEP17Payment")]
            public class VaultContract : SmartContract
            {
                private static LocalStorageMap Balances => new(0x01);

                [NoReentrant]
                [DisplayName("deposit")]
                public static void Deposit(UInt160 account, BigInteger amount)
                {
                    ExecutionEngine.Assert(account.IsValidAndNotZero, "invalid account");
                    ExecutionEngine.Assert(amount > 0, "amount must be positive");
                    Balances.Put(account, Balances.GetIntegerOrZero(account) + amount);
                }

                [Safe]
                [DisplayName("balanceOf")]
                public static BigInteger BalanceOf(UInt160 account)
                {
                    return Balances.GetIntegerOrZero(account);
                }

                // Zero throw statements in the vault itself — only Assert + external callback.
                [NoReentrant]
                [DisplayName("withdraw")]
                public static void Withdraw(UInt160 to, BigInteger amount)
                {
                    ExecutionEngine.Assert(to.IsValidAndNotZero, "invalid recipient");
                    ExecutionEngine.Assert(amount >= 0, "negative amount");
                    BigInteger bal = Balances.GetIntegerOrZero(to);
                    ExecutionEngine.Assert(bal >= amount, "insufficient balance");
                    if (amount > 0)
                        Balances.Put(to, bal - amount);
                    if (Neo.SmartContract.Framework.Native.ContractManagement.IsContract(to))
                        Contract.Call(to, "onNEP17Payment", CallFlags.All, Runtime.ExecutingScriptHash, amount, null);
                }

                // Best-effort batch payout: catches per-recipient callback failures so one
                // reverting receiver cannot block payouts to other users.
                [DisplayName("tryWithdraw")]
                public static bool TryWithdraw(UInt160 to, BigInteger amount)
                {
                    try
                    {
                        Withdraw(to, amount);
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }

                [DisplayName("batchWithdrawPair")]
                public static BigInteger BatchWithdrawPair(UInt160 first, BigInteger firstAmount, UInt160 second, BigInteger secondAmount)
                {
                    BigInteger succeeded = 0;
                    try
                    {
                        Withdraw(first, firstAmount);
                        succeeded++;
                    }
                    catch
                    {
                        // Skip reverting recipient and continue to the next recipient.
                    }

                    try
                    {
                        Withdraw(second, secondAmount);
                        succeeded++;
                    }
                    catch
                    {
                        // Skip reverting recipient.
                    }

                    return succeeded;
                }
            }
            """;

        var revertingReceiverSource = """
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;
            using System.Numerics;

            public class RevertingReceiverContract : SmartContract
            {
                [DisplayName("onNEP17Payment")]
                public static void OnNEP17Payment(UInt160 from, BigInteger amount, object? data)
                {
                    throw new Exception("callback rejected");
                }
            }
            """;

        var (vaultNef, vaultManifest) = CompileWith(vaultSource, optimize);
        var (receiverNef, receiverManifest) = CompileWith(revertingReceiverSource, optimize);

        var engine = new TestEngine(true);
        var vault = engine.Deploy<VaultProxy>(vaultNef, vaultManifest);
        var revertingReceiver = engine.Deploy<RevertingReceiverProxy>(receiverNef, receiverManifest);

        var alice = UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314");
        vault.Deposit(alice, 1000);
        Assert.AreEqual(new BigInteger(1000), vault.BalanceOf(alice));

        // Best-effort withdraw encounters a reverting receiver's OnNEP17Payment callback, catches
        // the thrown exception, and HALTs cleanly. Pre-patch, [NoReentrant].Exit() is skipped and
        // the reentrancy lock stays persisted in storage forever.
        Assert.IsFalse(vault.TryWithdraw(revertingReceiver.Hash, BigInteger.Zero));

        // Honest user Alice must still be able to withdraw her funds and deposit in future calls.
        vault.Withdraw(alice, 400);
        Assert.AreEqual(new BigInteger(600), vault.BalanceOf(alice));
        vault.Deposit(alice, 100);
        Assert.AreEqual(new BigInteger(700), vault.BalanceOf(alice));

        // A mixed batch (reverting receiver followed by honest Alice) must also succeed for Alice.
        BigInteger? mixedSucceeded = vault.BatchWithdrawPair(
            revertingReceiver.Hash, BigInteger.Zero,
            alice, new BigInteger(200));
        Assert.AreEqual(BigInteger.One, mixedSucceeded);
        Assert.AreEqual(new BigInteger(500), vault.BalanceOf(alice));
    }

    [TestMethod]
    public void NoReentrant_StackedWithOnlyOwner_CaughtUnauthorizedCallMustNotBrickContract()
    {
        var adminVaultSource = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;
            using System.ComponentModel;
            using System.Numerics;

            public class AdminVaultContract : SmartContract
            {
                private const byte Prefix_Owner = 0xFF;

                [DisplayName("initOwner")]
                public static void InitOwner(UInt160 owner)
                {
                    Storage.Put(new byte[] { Prefix_Owner }, owner);
                }

                [NoReentrant]
                [OnlyOwner]
                [DisplayName("adminAction")]
                public static BigInteger AdminAction()
                {
                    return 42;
                }

                [NoReentrant]
                [DisplayName("userAction")]
                public static BigInteger UserAction()
                {
                    return 7;
                }

                [DisplayName("tryAdminAction")]
                public static bool TryAdminAction()
                {
                    try
                    {
                        AdminAction();
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }
            }
            """;

        var (vaultNef, vaultManifest) = CompileWith(adminVaultSource, CompilationOptions.OptimizationType.All);

        var engine = new TestEngine(true);
        var vault = engine.Deploy<AdminVaultProxy>(vaultNef, vaultManifest);

        var owner = UInt160.Parse("0x1111111111111111111111111111111111111111");
        var unauth = UInt160.Parse("0x2222222222222222222222222222222222222222");
        vault.InitOwner(owner);

        // Unauthorized caller triggers OnlyOwnerAttribute.Enter() throw ("No Authorization!")
        // inside TryAdminAction. Because [NoReentrant] entered first, its Exit() must still run.
        engine.SetTransactionSigners(unauth);
        Assert.IsFalse(vault.TryAdminAction());

        // Direct unauthorized call must still be rejected.
        Assert.ThrowsExactly<TestException>(() => vault.AdminAction());

        // Legitimate owner and users must NOT be permanently locked out.
        engine.SetTransactionSigners(owner);
        Assert.AreEqual(new BigInteger(42), vault.AdminAction());
        Assert.AreEqual(new BigInteger(7), vault.UserAction());
    }

    [TestMethod]
    public void NoReentrantMethod_ValidationAndRuntimeThrows_MustNotPermanentlyLockMethod()
    {
        var targetSource = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using System;
            using System.ComponentModel;
            using System.Numerics;

            public class GuardedContract : SmartContract
            {
                [NoReentrantMethod]
                [DisplayName("transferAmount")]
                public static BigInteger TransferAmount(BigInteger amount)
                {
                    if (amount <= 0) throw new Exception("amount must be positive");
                    return amount;
                }

                [NoReentrantMethod]
                [DisplayName("divide")]
                public static int Divide(int a, int b)
                {
                    return a / b;
                }

                [NoReentrant]
                [DisplayName("checkedAdd")]
                public static int CheckedAdd(int a, int b)
                {
                    return checked(a + b);
                }

                [NoReentrant]
                [DisplayName("alwaysThrows")]
                public static void AlwaysThrows()
                {
                    throw new Exception("always");
                }

                [DisplayName("tryTransferAmount")]
                public static bool TryTransferAmount(BigInteger amount)
                {
                    try
                    {
                        TransferAmount(amount);
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }

                [DisplayName("tryDivide")]
                public static bool TryDivide(int a, int b)
                {
                    try
                    {
                        Divide(a, b);
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }

                [DisplayName("tryCheckedAdd")]
                public static bool TryCheckedAdd(int a, int b)
                {
                    try
                    {
                        CheckedAdd(a, b);
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }

                [DisplayName("tryAlwaysThrows")]
                public static bool TryAlwaysThrows()
                {
                    try
                    {
                        AlwaysThrows();
                        return false;
                    }
                    catch
                    {
                        return true;
                    }
                }
            }
            """;

        var (targetNef, targetManifest) = CompileWith(targetSource, CompilationOptions.OptimizationType.All);

        var engine = new TestEngine(true);
        var target = engine.Deploy<GuardedProxy>(targetNef, targetManifest);

        // Explicit validation throw caught inside contract must not lock TransferAmount.
        Assert.IsFalse(target.TryTransferAmount(-1));
        Assert.AreEqual(new BigInteger(55), target.TransferAmount(55));

        // Runtime DivideByZeroException caught inside contract must not lock Divide.
        Assert.IsFalse(target.TryDivide(10, 0));
        Assert.AreEqual(new BigInteger(5), target.Divide(10, 2));

        // Checked arithmetic OverflowException caught inside contract must not lock CheckedAdd.
        Assert.IsFalse(target.TryCheckedAdd(int.MaxValue, 1));
        Assert.AreEqual(new BigInteger(3), target.CheckedAdd(1, 2));

        // Unconditionally throwing method with [NoReentrant] must still release lock on throw.
        Assert.IsTrue(target.TryAlwaysThrows());
        Assert.AreEqual(new BigInteger(9), target.CheckedAdd(4, 5));
    }

    [TestMethod]
    public void ModifierExit_PreservesReentrancyProtection_ReturnValues_AndLifoOrder()
    {
        var contractSource = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;
            using System;
            using System.ComponentModel;
            using System.Numerics;

            public class ThrowReentrantGuardAttribute : ModifierAttribute
            {
                private readonly LocalStorageMap _map;
                private readonly string _key;

                public ThrowReentrantGuardAttribute(byte prefix = 0xFA, string key = "guard")
                {
                    _map = new(prefix);
                    _key = key;
                }

                public override void Enter()
                {
                    if (_map.Get(_key) != null)
                        throw new Exception("Reentered");
                    _map.Put(_key, 1);
                }

                public override void Exit()
                {
                    _map.Delete(_key);
                }
            }

            public class TraceModifierAttribute : ModifierAttribute
            {
                private readonly string _tag;
                private readonly bool _throwOnEnter;

                public TraceModifierAttribute(string tag, bool throwOnEnter = false)
                {
                    _tag = tag;
                    _throwOnEnter = throwOnEnter;
                }

                private static void Append(string entry)
                {
                    ByteString? cur = Storage.Get(new byte[] { 0xF0 });
                    string next = cur is null ? entry : (string)cur + "," + entry;
                    Storage.Put(new byte[] { 0xF0 }, next);
                }

                public override void Enter()
                {
                    Append("enter:" + _tag);
                    if (_throwOnEnter)
                        throw new Exception("enter-fail:" + _tag);
                }

                public override void Exit()
                {
                    Append("exit:" + _tag);
                }
            }

            public class ControlContract : SmartContract
            {
                [Safe]
                [DisplayName("getTrace")]
                public static string GetTrace() => (string)(Storage.Get(new byte[] { 0xF0 }) ?? (ByteString)"");

                [DisplayName("clearTrace")]
                public static void ClearTrace() => Storage.Delete(new byte[] { 0xF0 });

                // Reentrant inner call whose Enter() throws MUST NOT execute Exit() and unlock outer call.
                [ThrowReentrantGuard]
                [DisplayName("reentrantProbe")]
                public static BigInteger ReentrantProbe(BigInteger depth)
                {
                    if (depth == 0)
                    {
                        bool firstBlocked = false;
                        bool secondBlocked = false;
                        try { ReentrantProbe(1); } catch { firstBlocked = true; }
                        try { ReentrantProbe(2); } catch { secondBlocked = true; }
                        return (firstBlocked && secondBlocked) ? 1 : 0;
                    }
                    return 999;
                }

                // Return inside try/finally inside a [NoReentrant] method must preserve return value and unlock.
                [NoReentrant]
                [DisplayName("returnFromTryFinally")]
                public static BigInteger ReturnFromTryFinally(bool shouldThrow)
                {
                    try
                    {
                        if (shouldThrow)
                            throw new Exception("inner");
                        return 123;
                    }
                    finally
                    {
                        Storage.Put(new byte[] { 0xF1 }, 1);
                    }
                }

                [DisplayName("catchReturnFromTryFinally")]
                public static bool CatchReturnFromTryFinally()
                {
                    try
                    {
                        ReturnFromTryFinally(true);
                        return false;
                    }
                    catch
                    {
                        return true;
                    }
                }

                [TraceModifier("A")]
                [TraceModifier("B")]
                [DisplayName("lifoNormal")]
                public static BigInteger LifoNormal() => 77;

                [TraceModifier("A")]
                [TraceModifier("B")]
                [DisplayName("lifoThrow")]
                public static void LifoThrow() => throw new Exception("body");

                [TraceModifier("A")]
                [TraceModifier("B", true)]
                [DisplayName("lifoSecondEnterThrows")]
                public static void LifoSecondEnterThrows() { }

                [DisplayName("callCatchLifoThrow")]
                public static bool CallCatchLifoThrow()
                {
                    try { LifoThrow(); return false; } catch { return true; }
                }

                [DisplayName("callCatchLifoSecondEnter")]
                public static bool CallCatchLifoSecondEnter()
                {
                    try { LifoSecondEnterThrows(); return false; } catch { return true; }
                }
            }
            """;

        var (nef, manifest) = CompileWith(contractSource, CompilationOptions.OptimizationType.All);
        var engine = new TestEngine(true);
        var c = engine.Deploy<ControlProxy>(nef, manifest);

        // Control 1: failed Enter() in reentrant call MUST NOT run Exit() and unlock outer call.
        Assert.AreEqual(new BigInteger(1), c.ReentrantProbe(0));
        // Outer call cleaned up cleanly, so a subsequent top-level call succeeds.
        Assert.AreEqual(new BigInteger(999), c.ReentrantProbe(1));

        // Control 2: return inside try/finally inside [NoReentrant] + caught throw.
        Assert.AreEqual(new BigInteger(123), c.ReturnFromTryFinally(false));
        Assert.IsTrue(c.CatchReturnFromTryFinally());
        Assert.AreEqual(new BigInteger(123), c.ReturnFromTryFinally(false));

        // Control 3: LIFO unwind order on normal return, body throw, and second-modifier Enter() throw.
        c.ClearTrace();
        Assert.AreEqual(new BigInteger(77), c.LifoNormal());
        Assert.AreEqual("enter:A,enter:B,exit:B,exit:A", c.GetTrace());

        c.ClearTrace();
        Assert.IsTrue(c.CallCatchLifoThrow());
        Assert.AreEqual("enter:A,enter:B,exit:B,exit:A", c.GetTrace());

        c.ClearTrace();
        Assert.IsTrue(c.CallCatchLifoSecondEnter());
        Assert.AreEqual("enter:A,enter:B,exit:A", c.GetTrace());
    }

    [TestMethod]
    public void NoReentrant_FirstOfTwoModifiers_BlocksCallFromSecondExit()
    {
        var source = """
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Attributes;
            using Neo.SmartContract.Framework.Services;
            using System.ComponentModel;
            using System.Numerics;

            public class CallOnExitAttribute : ModifierAttribute
            {
                public override void Enter() { }

                public override void Exit()
                {
                    // Bound the callback so an incorrect exit order cannot recurse indefinitely.
                    if (Storage.Get(new byte[] { 0xE1 }) != null) return;
                    Storage.Put(new byte[] { 0xE1 }, 1);
                    Contract.Call(Runtime.ExecutingScriptHash, "increment", CallFlags.All);
                }
            }

            [ContractPermission(Permission.Any, Method.Any)]
            public class ExitCallbackContract : SmartContract
            {
                private static LocalStorageMap Values => new(0xE0);

                [NoReentrant]
                [CallOnExit]
                [DisplayName("increment")]
                public static void Increment() => Values.Put("count", Values.GetIntegerOrZero("count") + 1);

                [Safe]
                [DisplayName("count")]
                public static BigInteger Count() => Values.GetIntegerOrZero("count");
            }
            """;

        var (nef, manifest) = CompileWith(source, CompilationOptions.OptimizationType.All);
        var contract = new TestEngine(true).Deploy<ExitCallbackProxy>(nef, manifest);

        var exception = Assert.ThrowsExactly<TestException>(() => contract.Increment());
        StringAssert.Contains(exception.Message, "Already entered");
        Assert.AreEqual(BigInteger.Zero, contract.Count());
    }

    public abstract class VaultProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("deposit")]
        public abstract void Deposit(UInt160? account, BigInteger? amount);

        [DisplayName("balanceOf")]
        public abstract BigInteger? BalanceOf(UInt160? account);

        [DisplayName("withdraw")]
        public abstract void Withdraw(UInt160? to, BigInteger? amount);

        [DisplayName("tryWithdraw")]
        public abstract bool? TryWithdraw(UInt160? to, BigInteger? amount);

        [DisplayName("batchWithdrawPair")]
        public abstract BigInteger? BatchWithdrawPair(UInt160? first, BigInteger? firstAmount, UInt160? second, BigInteger? secondAmount);
    }

    public abstract class RevertingReceiverProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
    }

    public abstract class AdminVaultProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("initOwner")]
        public abstract void InitOwner(UInt160? owner);

        [DisplayName("adminAction")]
        public abstract BigInteger? AdminAction();

        [DisplayName("userAction")]
        public abstract BigInteger? UserAction();

        [DisplayName("tryAdminAction")]
        public abstract bool? TryAdminAction();
    }

    public abstract class GuardedProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("transferAmount")]
        public abstract BigInteger? TransferAmount(BigInteger? amount);

        [DisplayName("divide")]
        public abstract BigInteger? Divide(BigInteger? a, BigInteger? b);

        [DisplayName("checkedAdd")]
        public abstract BigInteger? CheckedAdd(BigInteger? a, BigInteger? b);

        [DisplayName("tryTransferAmount")]
        public abstract bool? TryTransferAmount(BigInteger? amount);

        [DisplayName("tryDivide")]
        public abstract bool? TryDivide(BigInteger? a, BigInteger? b);

        [DisplayName("tryCheckedAdd")]
        public abstract bool? TryCheckedAdd(BigInteger? a, BigInteger? b);

        [DisplayName("tryAlwaysThrows")]
        public abstract bool? TryAlwaysThrows();
    }

    public abstract class ControlProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("getTrace")]
        public abstract string? GetTrace();

        [DisplayName("clearTrace")]
        public abstract void ClearTrace();

        [DisplayName("reentrantProbe")]
        public abstract BigInteger? ReentrantProbe(BigInteger? depth);

        [DisplayName("returnFromTryFinally")]
        public abstract BigInteger? ReturnFromTryFinally(bool? shouldThrow);

        [DisplayName("catchReturnFromTryFinally")]
        public abstract bool? CatchReturnFromTryFinally();

        [DisplayName("lifoNormal")]
        public abstract BigInteger? LifoNormal();

        [DisplayName("callCatchLifoThrow")]
        public abstract bool? CallCatchLifoThrow();

        [DisplayName("callCatchLifoSecondEnter")]
        public abstract bool? CallCatchLifoSecondEnter();
    }

    public abstract class ExitCallbackProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("increment")]
        public abstract void Increment();

        [DisplayName("count")]
        public abstract BigInteger? Count();
    }
}
