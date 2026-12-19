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

                private enum Small : byte { One = 1 }

                private static Iterator Values(int value)
                {
                    var context = Storage.CurrentContext;
                    Storage.Put(context, new byte[] { 0x06 }, value);
                    return Storage.Find(context, new byte[] { 0x06 }, FindOptions.ValuesOnly);
                }

                public static object ForeachInt()
                {
                    foreach (int value in Values(42)) return value;
                    return null;
                }

                public static object ForeachRaw()
                {
                    foreach (var value in Values(42)) return value;
                    return null;
                }

                public static int ForeachByte256()
                {
                    foreach (byte value in Values(256)) return value;
                    return -1;
                }

                public static object ForeachBool(int input)
                {
                    foreach (bool value in Values(input)) return value;
                    return null;
                }

                public static object ForeachNullableEnum(int input)
                {
                    foreach (Small? value in Values(input)) return value;
                    return null;
                }

                public static object ForeachShortUInt160()
                {
                    foreach (UInt160 value in Values(42)) return value;
                    return null;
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

        // Inspect the actual stack item rather than allowing the test wrapper to convert it.
        Assert.AreEqual(new Neo.VM.Types.Integer(42), contract.ForeachInt());
        Assert.IsInstanceOfType<Neo.VM.Types.ByteString>(contract.ForeachRaw());
        Assert.ThrowsExactly<TestException>(() => contract.ForeachByte256());
        Assert.AreEqual(Neo.VM.Types.Boolean.True, contract.ForeachBool(1));
        Assert.AreEqual(Neo.VM.Types.Boolean.False, contract.ForeachBool(0));
        Assert.AreEqual(new Neo.VM.Types.Integer(1), contract.ForeachNullableEnum(1));
        Assert.ThrowsExactly<TestException>(() => contract.ForeachNullableEnum(256));
        Assert.ThrowsExactly<TestException>(() => contract.ForeachShortUInt160());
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
        [DisplayName("foreachInt")] public abstract object? ForeachInt();
        [DisplayName("foreachRaw")] public abstract object? ForeachRaw();
        [DisplayName("foreachByte256")] public abstract BigInteger? ForeachByte256();
        [DisplayName("foreachBool")] public abstract object? ForeachBool(BigInteger input);
        [DisplayName("foreachNullableEnum")] public abstract object? ForeachNullableEnum(BigInteger input);
        [DisplayName("foreachShortUInt160")] public abstract object? ForeachShortUInt160();
    }
}
