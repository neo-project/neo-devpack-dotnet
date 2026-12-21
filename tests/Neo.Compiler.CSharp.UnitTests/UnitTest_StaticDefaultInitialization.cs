// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StaticDefaultInitialization.cs file belongs to the neo project and is free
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
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StaticDefaultInitialization
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.Experimental)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void DefaultInitializationPrecedesExplicitInitializers(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private static int first = (number += 3);
                private static int second = (number += 4);
                private static int number;

                private static bool flagAssigned = (flag = true);
                private static bool flag;

                private static string textAssigned = (text = "ready");
                private static string? text;

                private static int helperAssigned = AssignProperty();
                private static int Property { get; set; }
                private static int AssignProperty() => Property = 12;

                private static int explicitAssignment = (explicitValue = 99);
                private static int explicitValue = 8;

                private static int readBeforeAssignment = untouched;
                private static int untouched;

                private enum State { None, Ready }
                private static State stateAssigned = (state = State.Ready);
                private static State state;

                public static int Read(int index)
                {
                    return index switch
                    {
                        0 => first,
                        1 => second,
                        2 => number,
                        3 => flagAssigned && flag ? 1 : 0,
                        4 => textAssigned == "ready" && text == "ready" ? 1 : 0,
                        5 => helperAssigned,
                        6 => Property,
                        7 => explicitAssignment,
                        8 => explicitValue,
                        9 => readBeforeAssignment,
                        10 => untouched,
                        11 => stateAssigned == State.Ready && state == State.Ready ? 1 : 0,
                        _ => -1
                    };
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<StaticDefaultContract>(context.CreateExecutable(), context.CreateManifest());
        int[] expected = [3, 7, 7, 1, 1, 12, 12, 99, 8, 0, 0, 1];
        for (int i = 0; i < expected.Length; i++)
            Assert.AreEqual(new BigInteger(expected[i]), contract.Read(i), $"Unexpected value at index {i}.");
    }

    public abstract class StaticDefaultContract(SmartContractInitialize initialize)
        : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("read")]
        public abstract BigInteger? Read(BigInteger index);
    }
}
