// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_OptimizerPermissions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_OptimizerPermissions
    {
        private const string Source = """
            using Neo.SmartContract.Framework.Attributes;

            [Contract("0xb6ae1662a8228ed73e372b0d0ea11716445a4281")]
            public class Proxy
            {
                public static extern int Live();
                public static extern void Dead();
            }

            [ContractPermission("0xb6ae1662a8228ed73e372b0d0ea11716445a4281", "declared")]
            public class PermissionContract : Neo.SmartContract.Framework.SmartContract
            {
                public static int Call() => Proxy.Live();
                private static void Unused() => Proxy.Dead();
            }
            """;

        [TestMethod]
        public void Test_OptimizedPermissionsKeepDeclarationsAndLiveTokens()
        {
            var basic = Compile(Source, CompilationOptions.OptimizationType.Basic);
            var optimized = Compile(Source, CompilationOptions.OptimizationType.All);

            Assert.IsTrue(basic.nef.Tokens.Any(token => token.Method == "dead"));
            StringAssert.Contains(basic.manifest.ToJson()["permissions"]!.ToString(false), "dead");
            Assert.IsFalse(optimized.nef.Tokens.Any(token => token.Method == "dead"));
            Assert.IsTrue(optimized.nef.Tokens.Any(token => token.Method == "live"));

            string permissions = optimized.manifest.ToJson()["permissions"]!.ToString(false);
            StringAssert.Contains(permissions, "live");
            StringAssert.Contains(permissions, "declared");
            Assert.IsFalse(permissions.Contains("dead"));

            string declaredSource = Source.Replace("public class PermissionContract",
                "[ContractPermission(\"0xb6ae1662a8228ed73e372b0d0ea11716445a4281\", \"dead\")] public class PermissionContract");
            var withDeclaration = Compile(declaredSource, CompilationOptions.OptimizationType.All);
            Assert.IsFalse(withDeclaration.nef.Tokens.Any(token => token.Method == "dead"));
            StringAssert.Contains(withDeclaration.manifest.ToJson()["permissions"]!.ToString(false), "dead");
        }

        private static (Neo.SmartContract.NefFile nef, Neo.SmartContract.Manifest.ContractManifest manifest) Compile(
            string source, CompilationOptions.OptimizationType optimization)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var (nef, manifest, _) = context.CreateResults();
            return (nef, manifest);
        }
    }
}
