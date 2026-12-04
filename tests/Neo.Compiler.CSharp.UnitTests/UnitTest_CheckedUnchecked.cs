// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_CheckedUnchecked.cs file belongs to the neo project and is free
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

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_CheckedUnchecked : DebugAndTestBase<Contract_CheckedUnchecked>
    {
        [TestMethod]
        public void TestUnboxUnsignedValues()
        {
            Assert.AreEqual(42, Contract.UnboxUInt(42));
            Assert.ThrowsExactly<TestException>(() => Contract.UnboxUInt(-1));
            Assert.ThrowsExactly<TestException>(() => Contract.UnboxUInt((ulong)uint.MaxValue + 1));
            Assert.AreEqual(42, Contract.UnboxULong(42));
            Assert.ThrowsExactly<TestException>(() => Contract.UnboxULong(-1));
        }

        [TestMethod]
        public void TestUnboxUInt160Length()
        {
            Assert.AreEqual(true, Contract.UnboxUInt160(Neo.UInt160.Parse("0x0000000000000000000000000000000000000001")));
            Assert.ThrowsExactly<TestException>(() => Contract.UnboxUInt160(new byte[1]));
            Assert.ThrowsExactly<TestException>(() => Contract.UnboxUInt160(new byte[21]));
        }

        [TestMethod]
        public void TestAddChecked()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.AddChecked(int.MaxValue, 1));
        }

        [TestMethod]
        public void TestAddUnchecked()
        {
            Assert.AreEqual(int.MinValue, Contract.AddUnchecked(int.MaxValue, 1));
        }

        [TestMethod]
        public void TestSubChecked()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.SubChecked(int.MinValue, 1));
            Assert.ThrowsExactly<TestException>(() => Contract.SubChecked(int.MaxValue, -1));
            Assert.ThrowsExactly<TestException>(() => Contract.SubChecked(0, int.MinValue));
            Assert.AreEqual(int.MaxValue - 1, Contract.SubChecked(int.MaxValue, 1));
            Assert.AreEqual(int.MinValue + 1, Contract.SubChecked(int.MinValue, -1));
        }

        [TestMethod]
        public void TestSubUnchecked()
        {
            Assert.AreEqual(int.MaxValue, Contract.SubUnchecked(int.MinValue, 1));
            Assert.AreEqual(int.MinValue, Contract.SubUnchecked(int.MaxValue, -1));
            Assert.AreEqual(int.MinValue, Contract.SubUnchecked(0, int.MinValue));
            Assert.AreEqual(int.MaxValue - 1, Contract.SubUnchecked(int.MaxValue, 1));
        }

        [TestMethod]
        public void TestMulChecked()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.MulChecked(int.MaxValue, 2));
            Assert.ThrowsExactly<TestException>(() => Contract.MulChecked(int.MinValue, 2));
            Assert.ThrowsExactly<TestException>(() => Contract.MulChecked(int.MinValue, -1));
            Assert.AreEqual(6, Contract.MulChecked(2, 3));
            Assert.AreEqual(0, Contract.MulChecked(int.MaxValue, 0));
        }

        [TestMethod]
        public void TestMulUnchecked()
        {
            Assert.AreEqual(-2, Contract.MulUnchecked(int.MaxValue, 2));
            Assert.AreEqual(0, Contract.MulUnchecked(int.MinValue, 2));
            Assert.AreEqual(int.MinValue, Contract.MulUnchecked(int.MinValue, -1));
            Assert.AreEqual(6, Contract.MulUnchecked(2, 3));
        }

        [TestMethod]
        public void TestCastChecked()
        {
            Assert.ThrowsExactly<TestException>(() => Contract.CastChecked(-1));

            Assert.ThrowsExactly<TestException>(() => Contract.CastChecked(int.MinValue));

            Assert.AreEqual(2147483647, Contract.CastChecked(int.MaxValue));

            Assert.AreEqual(0, Contract.CastChecked(ulong.MinValue));

            Assert.ThrowsExactly<TestException>(() => Contract.CastChecked(ulong.MaxValue));

            Assert.ThrowsExactly<TestException>(() => Contract.CastChecked(long.MinValue));

            Assert.ThrowsExactly<TestException>(() => Contract.CastChecked(long.MaxValue));
        }

        [TestMethod]
        public void TestCastUnchecked()
        {
            Assert.AreEqual(uint.MaxValue, Contract.CastUnchecked(-1));

            Assert.AreEqual(2147483648, Contract.CastUnchecked(int.MinValue));

            Assert.AreEqual(2147483647, Contract.CastUnchecked(int.MaxValue));

            Assert.AreEqual(0, Contract.CastUnchecked(ulong.MinValue));

            Assert.AreEqual(4294967295, Contract.CastUnchecked(ulong.MaxValue));

            Assert.AreEqual(0, Contract.CastUnchecked(long.MinValue));

            Assert.AreEqual(4294967295, Contract.CastUnchecked(long.MaxValue));
        }
    }
}
