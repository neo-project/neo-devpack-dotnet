// Copyright (C) 2015-2026 The Neo Project.
//
// Contract_DelegateCast.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;

namespace Neo.Compiler.CSharp.TestContracts
{
    // Lambdas and method groups converted to a delegate type with a cast expression.
    public class Contract_DelegateCast : SmartContract.Framework.SmartContract
    {
        public delegate int Transform(int x);

        private static int Twice(int x) => x * 2;

        public static int InvokeCastLambda(object? o) => ((Func<object?, int>)(x => x is string ? 1 : 0))(o);

        public static int InvokeCastLambdaInvoke(int a) => ((Func<int, int>)(x => x + 1)).Invoke(a);

        public static int StoreCastLambda(int a)
        {
            var f = (Func<int, int>)(x => x * 3);
            return f(a) + f(1);
        }

        public static int CastTypedLambda(int a) => ((Func<int, int>)((int x) => x - 1))(a);

        public static int CastToCustomDelegate(int a) => ((Transform)(x => x * x))(a);

        public static int CastCapturingLambda(int a)
        {
            int k = 7;
            return ((Func<int, int>)(x => x + k))(a);
        }

        public static int CastAction(int a)
        {
            int r = 0;
            ((Action<int>)(x => { r = x + 1; }))(a);
            return r;
        }

        public static int StoreCastMethodGroup(int a)
        {
            var f = (Func<int, int>)Twice;
            return f(a);
        }

        public static int InvokeCastMethodGroup(int a) => ((Func<int, int>)Twice)(a);
    }
}
