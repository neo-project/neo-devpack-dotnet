// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_Concat.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_Concat : DebugAndTestBase<Contract_Concat>
    {
        [TestMethod]
        public void TestStringAdd1()
        {
            Assert.AreEqual("ahello", Contract.TestStringAdd1("a"));
            Assert.AreEqual("hello", Contract.TestStringAdd1(null));
        }

        [TestMethod]
        public void TestStringAdd2()
        {
            Assert.AreEqual("abhello", Contract.TestStringAdd2("a", "b"));
            Assert.AreEqual("bhello", Contract.TestStringAdd2(null, "b"));
            Assert.AreEqual("ahello", Contract.TestStringAdd2("a", null));
            Assert.AreEqual("hello", Contract.TestStringAdd2(null, null));
        }

        [TestMethod]
        public void TestStringAdd3()
        {
            Assert.AreEqual("abchello", Contract.TestStringAdd3("a", "b", "c"));
            Assert.AreEqual("bchello", Contract.TestStringAdd3(null, "b", "c"));
            Assert.AreEqual("achello", Contract.TestStringAdd3("a", null, "c"));
            Assert.AreEqual("abhello", Contract.TestStringAdd3("a", "b", null));
            Assert.AreEqual("hello", Contract.TestStringAdd3(null, null, null));
        }

        [TestMethod]
        public void TestStringAdd4()
        {
            Assert.AreEqual("abcdhello", Contract.TestStringAdd4("a", "b", "c", "d"));
            Assert.AreEqual("bcdhello", Contract.TestStringAdd4(null, "b", "c", "d"));
            Assert.AreEqual("acdhello", Contract.TestStringAdd4("a", null, "c", "d"));
            Assert.AreEqual("abdhello", Contract.TestStringAdd4("a", "b", null, "d"));
            Assert.AreEqual("abchello", Contract.TestStringAdd4("a", "b", "c", null));
            Assert.AreEqual("achello", Contract.TestStringAdd4("a", null, "c", null));
            Assert.AreEqual("hello", Contract.TestStringAdd4(null, null, null, null));
        }
    }
}
