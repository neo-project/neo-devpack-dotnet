using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_RefSupport : DebugAndTestBase<Contract_RefSupport>
{
    [TestMethod]
    public void Ref_parameter_updates_local()
    {
        Assert.AreEqual(6, Contract.IncrementRefLocal(5));
    }

    [TestMethod]
    public void Ref_parameter_updates_static_field()
    {
        Assert.AreEqual(11, Contract.IncrementRefStaticField(10));
    }

    [TestMethod]
    public void Ref_parameter_updates_instance_field()
    {
        Assert.AreEqual(8, Contract.IncrementRefInstanceField(7));
    }

    [TestMethod]
    public void Out_parameter_assigns_value()
    {
        Assert.AreEqual(123, Contract.ProduceOutValue());
        Assert.AreEqual(123, Contract.ProduceOutStaticField());
        Assert.AreEqual(123, Contract.ProduceOutInstanceField());
    }

    [TestMethod]
    public void Ref_parameter_allows_swapping()
    {
        Assert.AreEqual(21, Contract.SwapDigits(1, 2));
    }
}
