// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_Params.cs file belongs to the neo project and is free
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
using System.ComponentModel;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_Params : DebugAndTestBase<Contract_Params>
    {
        [TestMethod]
        public void Test_Params()
        {
            Assert.AreEqual(15, Contract.Test());
        }

        [TestMethod]
        public void Test_NamedArgumentFollowedByPositional()
        {
            const string source = """
                using Neo.SmartContract.Framework;
                using System.ComponentModel;
                using System.Text;

                public class Contract : SmartContract
                {
                    private static int Sum(int first, params int[] rest)
                    {
                        int sum = first;
                        foreach (int value in rest)
                            sum += value;
                        return sum;
                    }

                    [DisplayName("run")]
                    public static string Run()
                    {
                        var valueCapacity = new StringBuilder(value: "abc", 16);
                        var range = new StringBuilder(value: "hello", 1, 3, 16);
                        return Sum(first: 1, 2, 3) + ":" + valueCapacity.ToString() + ":" + range.ToString();
                    }
                }
                """;

            var context = TestHelper.CompileSingleContract(source);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var contract = new TestEngine(true).Deploy<NamedArgumentContract>(context.CreateExecutable(), context.CreateManifest());
            Assert.AreEqual("6:abc:ell", contract.Run());
        }

        public abstract class NamedArgumentContract(SmartContractInitialize initialize)
            : Neo.SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("run")]
            public abstract string? Run();
        }
    }
}
