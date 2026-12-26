// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_Assert.cs file belongs to the neo project and is free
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
    public class UnitTest_Assert : FaultLocationTestBase<Contract_Assert>
    {
        [TestMethod]
        public void Test_NamedAssert()
        {
            Assert.AreEqual(true, Contract.TestNamedAssert(true));
            Assert.ThrowsExactly<TestException>(() => Contract.TestNamedAssert(false));
        }

        private void AssertFalseFault(TestException exception)
        {
            AssertFault(exception, nameof(Contract.TestAssertFalse), OpCode.ASSERT, index: 1, expectedValue: 1);
        }

        [TestMethod]
        public void Test_AssertFalse()
        {
            var exception = Assert.ThrowsExactly<TestException>(() => Contract.TestAssertFalse());
            AssertFalseFault(exception);
        }

        [TestMethod]
        public void Test_AssertInFunction()
        {
            var exception = Assert.ThrowsExactly<TestException>(() => Contract.TestAssertInFunction());
            AssertFalseFault(exception);
            AssertLocal(exception.InvocationStack[1], nameof(Contract.TestAssertInFunction), 0);
        }

        [TestMethod]
        public void Test_AssertInTry()
        {
            var exception = Assert.ThrowsExactly<TestException>(() => Contract.TestAssertInTry());
            AssertFalseFault(exception);
            AssertLocal(exception.InvocationStack[1], nameof(Contract.TestAssertInTry), 0);
        }

        [TestMethod]
        public void Test_AssertInCatch()
        {
            var exception = Assert.ThrowsExactly<TestException>(() => Contract.TestAssertInCatch());
            AssertFalseFault(exception);
            AssertLocal(exception.InvocationStack[1], nameof(Contract.TestAssertInCatch), 1);
        }

        [TestMethod]
        public void Test_AssertInFinally()
        {
            var exception = Assert.ThrowsExactly<TestException>(() => Contract.TestAssertInFinally());
            AssertFalseFault(exception);
            AssertLocal(exception.InvocationStack[1], nameof(Contract.TestAssertInFinally), 1);
        }
    }
}
