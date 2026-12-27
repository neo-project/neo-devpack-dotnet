// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_Abort.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_Abort : FaultLocationTestBase<Contract_Abort>
    {
        private readonly bool[] falseTrue = [false, true];

        [TestMethod]
        public void Test_Abort()
        {
            var exception = Assert.ThrowsExactly<TestException>(() => Contract.TestAbort());
            AssertFault(exception, nameof(Contract.TestAbort), OpCode.ABORT, index: 0, expectedValue: 0);
        }

        [TestMethod]
        public void Test_AbortMsg()
        {
            var exception = Assert.ThrowsExactly<TestException>(() => Contract.TestAbortMsg());
            AssertFault(exception, nameof(Contract.TestAbortMsg), OpCode.ABORTMSG, index: 0, expectedValue: 0);
            StringAssert.Contains(exception.Message, "ABORT MSG");
        }

        [TestMethod]
        public void Test_AbortInFunction()
        {
            foreach (bool b in falseTrue)
            {
                Assert.ThrowsExactly<TestException>(() => Contract.TestAbortInFunction(b));
            }
        }

        [TestMethod]
        public void Test_AbortInTry()
        {
            foreach (bool b in falseTrue)
            {
                Assert.ThrowsExactly<TestException>(() => Contract.TestAbortInTry(b));
            }
        }

        [TestMethod]
        public void Test_AbortInCatch()
        {
            foreach (bool b in falseTrue)
            {
                Assert.ThrowsExactly<TestException>(() => Contract.TestAbortInCatch(b));
            }
        }

        [TestMethod]
        public void Test_AbortInFinally()
        {
            foreach (bool b in falseTrue)
            {
                Assert.ThrowsExactly<TestException>(() => Contract.TestAbortInFinally(b));
            }
        }

        [TestMethod]
        public void Test_GuardCleanedAfterNormalReturn()
        {
            Assert.IsTrue(Contract.GuardedCall(false));
            Assert.IsFalse(Contract.IsGuardSet());
        }

        [TestMethod]
        public void Test_AbortDoesNotLeaveGuardSet()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.GuardedCall(true));
            Assert.IsFalse(Contract.IsGuardSet());
        }

        [TestMethod]
        public void Test_AbortDoesNotBlockSubsequentCalls()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.GuardedCall(true));
            Assert.IsTrue(Contract.GuardedCall(false));
        }

        [TestMethod]
        public void Test_AbortCannotBeCaughtByContractCaller()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.CatchGuardedAbort());
            Assert.IsFalse(Contract.IsGuardSet());
            Assert.IsTrue(Contract.GuardedCall(false));
        }

        [TestMethod]
        public void Test_CatchableThrowPreservesFinallyStorageWrites()
        {
            Assert.IsTrue(Contract.CatchGuardedThrow());
            Assert.IsFalse(Contract.IsGuardSet());
            Assert.IsTrue(Contract.IsFinallyMarkerSet());
        }
    }
}
