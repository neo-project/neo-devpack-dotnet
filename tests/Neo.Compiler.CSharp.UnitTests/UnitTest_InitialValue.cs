using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_InitialValue : DebugAndTestBase<Contract_InitialValue>
{
    [TestMethod]
    public void SingleParameterInitialValueInfersFieldType()
    {
        Assert.AreEqual(new BigInteger(42), Contract.GetInferredInteger());
        Assert.AreEqual("DefaultName", Contract.GetDefaultName());
        CollectionAssert.AreEqual(new byte[] { 0x00, 0x11, 0x22, 0x33 }, Contract.GetInferredBytes());
    }

    [TestMethod]
    public void ExplicitInitialValueTypesArePreserved()
    {
        Assert.AreEqual(new BigInteger(18), Contract.GetDefaultAge());
        Assert.AreEqual(UInt160.Parse("0x71a87191aef3fcf5e4441d791ded67ebab1aee7e"), Contract.GetDefaultOwner());
    }
}
