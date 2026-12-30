using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_FieldKeyword : DebugAndTestBase<Contract_FieldKeyword>
{
    [TestMethod]
    public void Field_keyword_clamps_negative_values()
    {
        Contract.Update(0);
        Assert.AreEqual(10, Contract.Update(10));
        Assert.AreEqual(0, Contract.Update(-5));
    }

    [TestMethod]
    public void Field_keyword_tracks_last_positive_value()
    {
        Assert.AreEqual(5, Contract.RecordLastPositiveSequence(5, 0), "Zero input should preserve the previous positive value.");
        Assert.AreEqual(8, Contract.RecordLastPositiveSequence(0, 8));
    }

    [TestMethod]
    public void Field_keyword_reads_previous_value_inside_setter()
    {
        Assert.AreEqual(7, Contract.RecordLastNonZeroSequence(7, 0), "Zero input should reuse the stored field value.");
        Assert.AreEqual(3, Contract.RecordLastNonZeroSequence(0, 3));
    }

    [TestMethod]
    public void Field_keyword_handles_instance_properties()
    {
        Assert.AreEqual(12, Contract.AccumulateWallet(5, 7));
        Assert.AreEqual(4, Contract.AccumulateWallet(4, -3), "Negative values must not change the balance.");
    }

    [TestMethod]
    public void Field_keyword_tracks_boolean_state()
    {
        Assert.IsTrue(Contract.TrackPositiveWallet(true, false));
        Assert.IsFalse(Contract.TrackPositiveWallet(false, false));
        Assert.IsTrue(Contract.TrackPositiveWallet(false, true));
    }
}
