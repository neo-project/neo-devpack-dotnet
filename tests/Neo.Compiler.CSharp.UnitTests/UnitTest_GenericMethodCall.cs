// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_GenericMethodCall.cs file belongs to the neo project and is free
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
    public class UnitTest_GenericMethodCall : DebugAndTestBase<Contract_GenericMethodCall>
    {
        private static readonly int[] Inputs = [-5, -1, 0, 1, 2, 9, 100];

        [TestMethod]
        public void ExplicitTypeArguments_Test()
        {
            foreach (var a in Inputs)
            {
                Assert.AreEqual(a, (int)Contract.EchoInt(a)!, $"{a}");
                Assert.AreEqual(a + 1, (int)Contract.NestedCall(a)!, $"{a}");
                Assert.AreEqual(3, (int)Contract.ArrayArgument(a)!, $"{a}");
                Assert.AreEqual(a, (int)Contract.InlinedCall(true, a)!, $"{a}");
                Assert.AreEqual(-a, (int)Contract.InlinedCall(false, a)!, $"{a}");
            }
            Assert.AreEqual("neo3", Contract.EchoString("neo"));
            Assert.AreEqual("0", Contract.EchoString(""));
            Assert.AreEqual(14, (int)Contract.NoInferableArgument()!);
        }

        [TestMethod]
        public void InstanceGenericMethod_Test()
        {
            // Add<int>(a, a) + Add<int>(1, 0) + _total, where _total = a + 1
            foreach (var a in Inputs)
                Assert.AreEqual(2 * a + 1, (int)Contract.InstanceCall(a)!, $"{a}");
        }

        [TestMethod]
        public void GenericMethodGroup_Test()
        {
            foreach (var a in Inputs)
                Assert.AreEqual(a * 2, (int)Contract.MethodGroup(a)!, $"{a}");
        }
    }
}
