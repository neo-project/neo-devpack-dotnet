// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ObjectStorageValueCasts.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ObjectStorageValueCasts
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void ByteStringValuesConvertThroughObject(CompilationOptions.OptimizationType optimization)
    {
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract("""
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;
            using System.Numerics;

            public class Contract : SmartContract
            {
                public static int FindValuesOnly()
                {
                    var context = Storage.CurrentContext;
                    Storage.Put(context, new byte[] { 0x01, 0x01 }, 1);
                    Storage.Put(context, new byte[] { 0x01, 0x02 }, 2);
                    Storage.Put(context, new byte[] { 0x02, 0x01 }, 3);
                    int total = 0;
                    foreach (var item in Storage.Find(context, new byte[] { 0x01 }, FindOptions.ValuesOnly))
                        total += (int)item;
                    return total;
                }

                public static BigInteger GetBigInteger()
                {
                    Storage.Put(Storage.CurrentContext, new byte[] { 0x03 }, 42);
                    object value = Storage.Get(Storage.CurrentContext, new byte[] { 0x03 });
                    return (BigInteger)value;
                }

                public static bool GetBoolean()
                {
                    Storage.Put(Storage.CurrentContext, new byte[] { 0x04 }, 1);
                    object value = Storage.Get(Storage.CurrentContext, new byte[] { 0x04 });
                    return (bool)value;
                }

                public static byte GetOutOfRange()
                {
                    Storage.Put(Storage.CurrentContext, new byte[] { 0x05 }, 256);
                    object value = Storage.Get(Storage.CurrentContext, new byte[] { 0x05 });
                    return (byte)value;
                }

                public static byte GetBoxedString()
                {
                    object value = "A";
                    return (byte)value;
                }

                public static bool GetBoxedStringAsBoolean()
                {
                    object value = "A";
                    return (bool)value;
                }
            }
            """, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));

        var contract = new TestEngine(true).Deploy<ObjectStorageValueCastsContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(3), contract.FindValuesOnly());
        Assert.AreEqual(new BigInteger(42), contract.GetBigInteger());
        Assert.AreEqual(true, contract.GetBoolean());
        Assert.ThrowsExactly<TestException>(() => contract.GetOutOfRange());
        // Strings and storage values are both ByteString stack items after boxing.
        Assert.AreEqual(new BigInteger(65), contract.GetBoxedString());
        Assert.AreEqual(true, contract.GetBoxedStringAsBoolean());
    }

    public abstract class ObjectStorageValueCastsContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("findValuesOnly")] public abstract BigInteger? FindValuesOnly();
        [DisplayName("getBigInteger")] public abstract BigInteger? GetBigInteger();
        [DisplayName("getBoolean")] public abstract bool? GetBoolean();
        [DisplayName("getOutOfRange")] public abstract BigInteger? GetOutOfRange();
        [DisplayName("getBoxedString")] public abstract BigInteger? GetBoxedString();
        [DisplayName("getBoxedStringAsBoolean")] public abstract bool? GetBoxedStringAsBoolean();
    }
}
