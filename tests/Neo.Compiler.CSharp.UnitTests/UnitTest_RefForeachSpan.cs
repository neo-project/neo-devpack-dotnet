using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_RefForeachSpan : DebugAndTestBase<Contract_RefForeachSpan>
{
    [TestMethod]
    public void IncrementAll_updates_every_element()
    {
        var result = Contract.IncrementAll(1, 3, 5);
        Assert.AreEqual(15, result);
    }

    [TestMethod]
    public void IncrementArrayValues_handles_array_sources()
    {
        Assert.AreEqual(12, Contract.IncrementArrayValues(2, 3, 5));
    }

    [TestMethod]
    public void SegmentDouble_processes_array_segments()
    {
        Assert.AreEqual(12, Contract.SegmentDouble(2, 4));
    }
}
