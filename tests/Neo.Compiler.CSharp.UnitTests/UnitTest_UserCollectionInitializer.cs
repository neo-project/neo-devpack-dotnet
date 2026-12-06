using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.ComponentModel;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_UserCollectionInitializer
{
    private const string Source = """
        using Neo.SmartContract.Framework;
        using System.Collections;

        public class CollectionContract : SmartContract
        {
            public class UserCollection : IEnumerable
            {
                public int Sum;
                public int Constructed;

                public UserCollection() { Constructed = 7; }
                public void Add(int value) { Sum = Sum * 10 + value; }
                public IEnumerator GetEnumerator() { return null; }
            }

            public struct UserPairCollection : IEnumerable
            {
                public int Sum;
                public void Add(int first, int second) { Sum += first * 10 + second; }
                public IEnumerator GetEnumerator() { return null; }
            }

            public static int ClassSum() => new UserCollection { 1, 2 }.Sum;
            public static int ClassConstructor() => new UserCollection { 5 }.Constructed;
            public static int StructSum() => new UserPairCollection { { 3, 4 } }.Sum;
            public static int FrameworkList() => new List<int> { 1, 2 }[1];
        }
        """;

    [TestMethod]
    public void CollectionInitializersPreserveUserInstancesAndCallAdd()
    {
        var context = TestHelper.CompileSingleContract(Source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<CollectionContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(12, contract.ClassSum());
        Assert.AreEqual(7, contract.ClassConstructor());
        Assert.AreEqual(34, contract.StructSum());
        Assert.AreEqual(2, contract.FrameworkList());
    }

    [TestMethod]
    public void FrameworkListInitializersAlwaysEmitArrayAndCopyStructs()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public class ListInitContract : SmartContract
            {
                public struct Pair
                {
                    public int X;
                }

                public static int ByteListAdd()
                {
                    var list = new List<byte> { (byte)1, (byte)2 };
                    list.Add(3);
                    return list.Count * 10 + list[2];
                }

                public static int ObjectListWithLeadingByte()
                {
                    var list = new List<object> { (byte)1, "hello" };
                    return list.Count;
                }

                public static int IntListWithLeadingByte(int x)
                {
                    var list = new List<int> { (byte)1, x };
                    return list[0] + list[1];
                }

                public static int EmptyListInitializer()
                {
                    var list = new List<int> { };
                    list.Add(7);
                    return list.Count * 10 + list[0];
                }

                public static int StructElementIsCopied()
                {
                    var p = new Pair { X = 1 };
                    var list = new List<Pair> { p };
                    p.X = 99;
                    return list[0].X;
                }
            }
            """;

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ListInitContract>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(33, contract.ByteListAdd());
        Assert.AreEqual(2, contract.ObjectListWithLeadingByte());
        Assert.AreEqual(301, contract.IntListWithLeadingByte(300));
        Assert.AreEqual(17, contract.EmptyListInitializer());
        Assert.AreEqual(1, contract.StructElementIsCopied());
    }

    public abstract class CollectionContract(SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("classSum")]
        public abstract int? ClassSum();

        [DisplayName("classConstructor")]
        public abstract int? ClassConstructor();

        [DisplayName("structSum")]
        public abstract int? StructSum();

        [DisplayName("frameworkList")]
        public abstract int? FrameworkList();
    }

    public abstract class ListInitContract(SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("byteListAdd")]
        public abstract int? ByteListAdd();

        [DisplayName("objectListWithLeadingByte")]
        public abstract int? ObjectListWithLeadingByte();

        [DisplayName("intListWithLeadingByte")]
        public abstract int? IntListWithLeadingByte(int x);

        [DisplayName("emptyListInitializer")]
        public abstract int? EmptyListInitializer();

        [DisplayName("structElementIsCopied")]
        public abstract int? StructElementIsCopied();
    }
}
