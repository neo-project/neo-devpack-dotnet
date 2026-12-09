// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ExpressionBodyPatterns.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_ExpressionBodyPatterns : DebugAndTestBase<Contract_ExpressionBodyPatterns>
    {
        private static readonly object?[] Inputs = [null, "", "A", "B", "neo", new BigInteger(5), new BigInteger(-3), true, false];

        // .NET versions of the contract methods.
        private static int Ternary(object? o) => o is string s ? s.Length : -1;
        private static bool AndChain(object? o) => o is string s && s.Length > 1;
        private static bool OrNot(object? o) => o is not string s || s.Length == 0;
        private static BigInteger SwitchExpression(object? o) => o switch
        {
            string s => s.Length,
            BigInteger i => i * 10,
            bool b => b ? 1 : 0,
            _ => -1,
        };
        private static bool RecursiveDesignation(object? o) => o is string { Length: 1 } s && s == "A";

        [TestMethod]
        public void Ternary_Test()
        {
            foreach (var o in Inputs)
                Assert.AreEqual(Ternary(o), (int)Contract.Ternary(o)!, $"{o}");
        }

        [TestMethod]
        public void AndChain_Test()
        {
            foreach (var o in Inputs)
                Assert.AreEqual(AndChain(o), Contract.AndChain(o), $"{o}");
        }

        [TestMethod]
        public void OrNot_Test()
        {
            foreach (var o in Inputs)
                Assert.AreEqual(OrNot(o), Contract.OrNot(o), $"{o}");
        }

        [TestMethod]
        public void SwitchExpression_Test()
        {
            foreach (var o in Inputs)
                Assert.AreEqual(SwitchExpression(o), Contract.SwitchExpression(o), $"{o}");
        }

        [TestMethod]
        public void RecursiveDesignation_Test()
        {
            foreach (var o in Inputs)
                Assert.AreEqual(RecursiveDesignation(o), Contract.RecursiveDesignation(o), $"{o}");
        }

        [TestMethod]
        public void Lambda_Test()
        {
            foreach (var o in Inputs)
                Assert.AreEqual(Ternary(o), (int)Contract.Lambda(o)!, $"{o}");
        }

        [TestMethod]
        public void Inlined_Test()
        {
            foreach (var o in Inputs)
                Assert.AreEqual(Ternary(o) + Ternary("ab"), (int)Contract.Inlined(o)!, $"{o}");
        }

        [TestMethod]
        public void Members_Test()
        {
            Assert.AreEqual(333, (int)Contract.Members()!);
        }
    }
}
