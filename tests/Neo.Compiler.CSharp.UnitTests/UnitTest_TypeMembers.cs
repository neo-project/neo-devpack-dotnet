// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_TypeMembers.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_TypeMembers
{
    [TestMethod]
    [DataRow("typeof(int).Name")]
    [DataRow("typeof(int).FullName")]
    [DataRow("typeof(int).Namespace")]
    [DataRow("typeof(int).IsEnum")]
    [DataRow("typeof(int).ToString()")]
    [DataRow("typeof(int).GetHashCode()")]
    [DataRow("typeof(int).Equals(typeof(int))")]
    [DataRow("typeof(int)?.Name")]
    [DataRow("typeof(T).Name")]
    [DataRow("typeof(int).IsValueType")]
    public void UnsupportedTypeMember_ReportsDiagnostic(string expression)
    {
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static object Test() => Read(5);

                private static object Read<T>(T value)
                {
                    object result = {{expression}};
                    return result;
                }
            }
            """);

        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString()));
        Assert.IsFalse(context.Success, diagnostics);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.ExternMethod), diagnostics);
        Assert.IsTrue(context.Diagnostics.Any(d => d.GetMessage(null).StartsWith("Unknown method", StringComparison.Ordinal)), diagnostics);
        Assert.IsFalse(context.Diagnostics.Any(d => d.Id == DiagnosticId.UnexpectedCompilerError), diagnostics);
    }

    [TestMethod]
    public void SupportedTypeOfUses_StillCompile()
    {
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using System;

            public enum Color { Red, Green }

            public class Contract : SmartContract
            {
                public static bool Same() => typeof(int) == typeof(int);
                public static string Name() => Enum.GetName(typeof(Color), Color.Green);
                public static bool Defined() => Enum.IsDefined(typeof(Color), 1);
            }
            """);

        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));
    }
}
