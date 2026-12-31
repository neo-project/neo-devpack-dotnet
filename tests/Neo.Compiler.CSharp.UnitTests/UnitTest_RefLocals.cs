using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_RefLocals : DebugAndTestBase<Contract_RefLocals>
{
    [TestMethod]
    public void Ref_local_updates_value_type()
    {
        Assert.AreEqual(10, Contract.IncrementViaRefLocal(5));
    }

    [TestMethod]
    public void Ref_local_can_rebind()
    {
        Assert.AreEqual(9, Contract.RebindRefLocal(1, 7));
    }

    [TestMethod]
    public void Ref_local_tracks_array_element()
    {
        Assert.AreEqual(99, Contract.RewriteArrayElement(2));
    }

    [TestMethod]
    public void Ref_local_updates_instance_field()
    {
        Assert.AreEqual(14, Contract.UpdateInstanceField(10));
    }

    [TestMethod]
    public void Ref_local_updates_static_field()
    {
        Assert.AreEqual(6, Contract.UpdateStaticField(5));
    }

    [TestMethod]
    public void Ref_local_updates_nested_holder()
    {
        Assert.AreEqual(13, Contract.UpdateNestedHolder(10));
    }
}
