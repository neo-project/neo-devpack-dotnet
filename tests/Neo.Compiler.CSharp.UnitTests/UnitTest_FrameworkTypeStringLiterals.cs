// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_FrameworkTypeStringLiterals.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.Wallets;
using System;
using System.ComponentModel;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_FrameworkTypeStringLiterals
{
    private const string Hash160Hex = "ef4073a0f2b305a38ec4050e4d3d28bc40ea63f5";
    private const string Address = "NXV7ZhHiyM1aHXwpVsRZC6BwNFP2jghXAq";
    private const string Hash256Hex = "edcf8679104ec2911a4fe29ad7db232a493e5b990fb1da7af0c7b989948c8925";
    private const string PublicKeyHex = "024700db2e90d9f02c4f9fc862abaca92725f95b4fddcc8d7ffa538693ecf463a9";

    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ConstantStringsConvertOutsideFieldInitializers(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                private const string HashText = "{{Hash160Hex}}";
                private static readonly UInt160 FieldHash = "{{Hash160Hex}}";

                public static UInt160 LocalHash()
                {
                    UInt160 value = "{{Hash160Hex}}";
                    return value;
                }

                public static UInt160 LocalPrefixedHash()
                {
                    UInt160 value = "0x{{Hash160Hex}}";
                    return value;
                }

                public static UInt160 LocalAddress()
                {
                    UInt160 value = "{{Address}}";
                    return value;
                }

                public static UInt160 LocalFromConst()
                {
                    UInt160 value = HashText;
                    return value;
                }

                public static UInt160 AssignedHash()
                {
                    UInt160 value;
                    value = "{{Hash160Hex}}";
                    return value;
                }

                public static UInt160 ReturnedHash() => "{{Hash160Hex}}";

                public static UInt160 ArgumentHash() => Identity("{{Hash160Hex}}");

                public static bool LocalEqualsField()
                {
                    UInt160 value = "{{Hash160Hex}}";
                    return value.Equals(FieldHash);
                }

                public static UInt256 LocalHash256()
                {
                    UInt256 value = "{{Hash256Hex}}";
                    return value;
                }

                public static UInt256 LocalPrefixedHash256()
                {
                    UInt256 value = "0x{{Hash256Hex}}";
                    return value;
                }

                public static ECPoint LocalPublicKey()
                {
                    ECPoint value = "{{PublicKeyHex}}";
                    return value;
                }

                private static UInt160 Identity(UInt160 value) => value;
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<FrameworkTypeStringLiteralsContract>(context.CreateExecutable(), context.CreateManifest());
        var hash = UInt160.Parse(Hash160Hex);
        Assert.AreEqual(hash, contract.LocalHash());
        Assert.AreEqual(hash, contract.LocalPrefixedHash());
        Assert.AreEqual(Address.ToScriptHash(ProtocolSettings.Default.AddressVersion), contract.LocalAddress());
        Assert.AreEqual(hash, contract.LocalFromConst());
        Assert.AreEqual(hash, contract.AssignedHash());
        Assert.AreEqual(hash, contract.ReturnedHash());
        Assert.AreEqual(hash, contract.ArgumentHash());
        Assert.IsTrue(contract.LocalEqualsField());
        Assert.AreEqual(UInt256.Parse(Hash256Hex), contract.LocalHash256());
        Assert.AreEqual(UInt256.Parse(Hash256Hex), contract.LocalPrefixedHash256());
        Assert.AreEqual(Cryptography.ECC.ECPoint.Parse(PublicKeyHex, Cryptography.ECC.ECCurve.Secp256r1), contract.LocalPublicKey());
    }

    [TestMethod]
    [DataRow("UInt160", "abcd")]
    [DataRow("UInt256", "abcd")]
    [DataRow("ECPoint", "abcd")]
    public void InvalidLocalLiteralReportsInvalidInitialValue(string type, string literal)
    {
        var context = TestHelper.CompileSingleContract($$"""
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                public static {{type}} Test()
                {
                    {{type}} value = "{{literal}}";
                    return value;
                }
            }
            """);

        var diagnostics = string.Join(Environment.NewLine, context.Diagnostics);
        Assert.IsFalse(context.Success, diagnostics);
        Assert.IsTrue(context.Diagnostics.Any(d => d.Id == DiagnosticId.InvalidInitialValue), diagnostics);
    }

    public abstract class FrameworkTypeStringLiteralsContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("localHash")] public abstract UInt160? LocalHash();
        [DisplayName("localPrefixedHash")] public abstract UInt160? LocalPrefixedHash();
        [DisplayName("localAddress")] public abstract UInt160? LocalAddress();
        [DisplayName("localFromConst")] public abstract UInt160? LocalFromConst();
        [DisplayName("assignedHash")] public abstract UInt160? AssignedHash();
        [DisplayName("returnedHash")] public abstract UInt160? ReturnedHash();
        [DisplayName("argumentHash")] public abstract UInt160? ArgumentHash();
        [DisplayName("localEqualsField")] public abstract bool? LocalEqualsField();
        [DisplayName("localHash256")] public abstract UInt256? LocalHash256();
        [DisplayName("localPrefixedHash256")] public abstract UInt256? LocalPrefixedHash256();
        [DisplayName("localPublicKey")] public abstract Cryptography.ECC.ECPoint? LocalPublicKey();
    }
}
