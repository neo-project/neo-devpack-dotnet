using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_NameofUnboundGeneric : DebugAndTestBase<Contract_NameofUnboundGeneric>
{
    [TestMethod]
    public void DescribeDictionary_returns_generic_type_names()
    {
        Assert.AreEqual("Dictionary:Func", Contract.Dictionary());
    }

    [TestMethod]
    public void DescribeNested_returns_nested_generic_names()
    {
        Assert.AreEqual("Enumerator|KeyValuePair", Contract.DescribeNested());
    }

    [TestMethod]
    public void DescribeLists_returns_open_generic_names()
    {
        Assert.AreEqual("List:ValueTuple", Contract.List());
    }

    [TestMethod]
    public void DescribeNestedMembers_handles_member_types()
    {
        Assert.AreEqual("KeyCollection|Enumerator", Contract.DescribeNestedMembers());
    }
}
