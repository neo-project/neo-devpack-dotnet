// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StorageFindValuesOnlyCast.cs file belongs to the neo project and is free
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
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StorageFindValuesOnlyCast
{
    [TestMethod]
    public void ValuesOnlyBytesCanBeCastToInteger()
    {
        var context = TestHelper.CompileSingleContract("""
            using System.Numerics;
            using Neo.SmartContract.Framework;
            using Neo.SmartContract.Framework.Services;

            public class Contract : SmartContract
            {
                public static int Run()
                {
                    var context = Storage.CurrentContext;
                    Storage.Put(context, new byte[] { 0x01, 0x01 }, 1);
                    Storage.Put(context, new byte[] { 0x01, 0x02 }, -2);
                    Storage.Put(context, new byte[] { 0x01, 0x03 }, 3);
                    int total = 0;
                    foreach (var item in Storage.Find(context, new byte[] { 0x01 }, FindOptions.ValuesOnly))
                        total += (int)item;
                    return total;
                }

                public static int RunOverflow()
                {
                    var context = Storage.CurrentContext;
                    Storage.Put(context, new byte[] { 0x02, 0x01 }, (BigInteger)int.MaxValue + 1);
                    foreach (var item in Storage.Find(context, new byte[] { 0x02 }, FindOptions.ValuesOnly))
                        return (int)item;
                    return 0;
                }
            }
            """);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<StorageFindCastContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger(2), contract.Run());
        Assert.ThrowsExactly<TestException>(() => contract.RunOverflow());
    }

    public abstract class StorageFindCastContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run();
        [DisplayName("runOverflow")] public abstract BigInteger? RunOverflow();
    }
}
