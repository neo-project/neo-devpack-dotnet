// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_DelegateCast.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_DelegateCast : DebugAndTestBase<Contract_DelegateCast>
    {
        private static readonly int[] Inputs = [-5, -1, 0, 1, 2, 9, 100];

        // .NET versions of the contract methods.
        private static int Twice(int x) => x * 2;
        private static int InvokeCastLambda(object? o) => ((Func<object?, int>)(x => x is string ? 1 : 0))(o);
        private static int InvokeCastLambdaInvoke(int a) => ((Func<int, int>)(x => x + 1)).Invoke(a);
        private static int StoreCastLambda(int a)
        {
            var f = (Func<int, int>)(x => x * 3);
            return f(a) + f(1);
        }
        private static int CastTypedLambda(int a) => ((Func<int, int>)((int x) => x - 1))(a);
        private static int CastToCustomDelegate(int a) => ((Func<int, int>)(x => x * x))(a);
        private static int CastCapturingLambda(int a)
        {
            int k = 7;
            return ((Func<int, int>)(x => x + k))(a);
        }
        private static int CastAction(int a)
        {
            int r = 0;
            ((Action<int>)(x => { r = x + 1; }))(a);
            return r;
        }
        private static int StoreCastMethodGroup(int a)
        {
            var f = (Func<int, int>)Twice;
            return f(a);
        }
        private static int InvokeCastMethodGroup(int a) => ((Func<int, int>)Twice)(a);

        [TestMethod]
        public void InvokeCastLambda_Test()
        {
            foreach (var o in new object?[] { null, "", "neo", 5, true })
                Assert.AreEqual(InvokeCastLambda(o), (int)Contract.InvokeCastLambda(o)!, $"{o}");
        }

        [TestMethod]
        public void LambdaCasts_Test()
        {
            foreach (var a in Inputs)
            {
                Assert.AreEqual(InvokeCastLambdaInvoke(a), (int)Contract.InvokeCastLambdaInvoke(a)!, $"{a}");
                Assert.AreEqual(StoreCastLambda(a), (int)Contract.StoreCastLambda(a)!, $"{a}");
                Assert.AreEqual(CastTypedLambda(a), (int)Contract.CastTypedLambda(a)!, $"{a}");
                Assert.AreEqual(CastToCustomDelegate(a), (int)Contract.CastToCustomDelegate(a)!, $"{a}");
                Assert.AreEqual(CastCapturingLambda(a), (int)Contract.CastCapturingLambda(a)!, $"{a}");
                Assert.AreEqual(CastAction(a), (int)Contract.CastAction(a)!, $"{a}");
            }
        }

        [TestMethod]
        public void MethodGroupCasts_Test()
        {
            foreach (var a in Inputs)
            {
                Assert.AreEqual(StoreCastMethodGroup(a), (int)Contract.StoreCastMethodGroup(a)!, $"{a}");
                Assert.AreEqual(InvokeCastMethodGroup(a), (int)Contract.InvokeCastMethodGroup(a)!, $"{a}");
            }
        }
    }
}
