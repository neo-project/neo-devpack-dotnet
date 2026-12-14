// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_NarrowShift.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_NarrowShift
{
    [TestMethod]
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    public void CheckedCompoundShiftNarrowsAfterIntShift(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                public static byte Shift(byte x, int count) { checked { x <<= count; } return x; }
                public static sbyte SignedByte(sbyte x, int count) => checked(x <<= count);
                public static ushort UnsignedShort(ushort x, int count) => checked(x <<= count);
                public static char Character(char x, int count) => checked(x <<= count);
                public static short? Lifted(short? x, int count) { checked { x <<= count; } return x; }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var contract = new TestEngine(true).Deploy<ShiftContract>(context.CreateExecutable(), context.CreateManifest());

        foreach ((byte value, int count) in new (byte, int)[] { (2, 31), (64, 33), (128, 25), (255, 32) })
        {
            byte expected = value;
            checked { expected <<= count; }
            Assert.AreEqual((int)expected, contract.Shift(value, count));
        }

        foreach ((short? value, int count) in new (short?, int)[] { (-2, -1), (-1, 15), (0, 31), (null, 31) })
        {
            short? expected = checked((short?)(value << count));
            Assert.AreEqual((BigInteger?)expected, contract.Lifted(value, count));
        }

        Assert.AreEqual(0, contract.SignedByte(-2, 31));
        Assert.AreEqual(0, contract.UnsignedShort(32768, 17));
        Assert.AreEqual(0, contract.Character(2, 31));
        Assert.ThrowsExactly<TestException>(() => contract.SignedByte(1, 7));
        Assert.ThrowsExactly<TestException>(() => contract.UnsignedShort(1, 16));
        Assert.ThrowsExactly<TestException>(() => contract.Character(1, 16));
        Assert.ThrowsExactly<TestException>(() => contract.Shift(1, 8));
        Assert.ThrowsExactly<TestException>(() => contract.Lifted(1, 15));
    }

    public abstract class ShiftContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("shift")] public abstract BigInteger? Shift(BigInteger x, BigInteger count);
        [DisplayName("signedByte")] public abstract BigInteger? SignedByte(BigInteger x, BigInteger count);
        [DisplayName("unsignedShort")] public abstract BigInteger? UnsignedShort(BigInteger x, BigInteger count);
        [DisplayName("character")] public abstract BigInteger? Character(BigInteger x, BigInteger count);
        [DisplayName("lifted")] public abstract BigInteger? Lifted(BigInteger? x, BigInteger count);
    }
}
