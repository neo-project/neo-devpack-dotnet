// Copyright (C) 2015-2026 The Neo Project.
//
// Contract_GenericMethodCall.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Runtime.CompilerServices;

namespace Neo.Compiler.CSharp.TestContracts
{
    // Generic methods called by their simple name with explicit type arguments: Method<T>(...).
    public class Contract_GenericMethodCall : SmartContract.Framework.SmartContract
    {
        private static T Echo<T>(T value) => value;

        private static int Size<T>(T[] items) => items.Length;

        private static int Seven<T>() => 7;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static T Pick<T>(bool first, T a, T b) => first ? a : b;

        private class Counter
        {
            private int _total;

            private T Add<T>(int amount, T result)
            {
                _total += amount;
                return result;
            }

            public int Run(int a) => Add<int>(a, a) + Add<int>(1, 0) + _total;
        }

        public static int EchoInt(int a) => Echo<int>(a);

        public static string EchoString(string s) => Echo<string>(s) + Echo<int>(s.Length);

        public static int NestedCall(int a) => Echo<int>(Echo<int>(a) + 1);

        public static int NoInferableArgument() => Seven<string>() + Seven<int>();

        public static int ArrayArgument(int a) => Size<int>(new int[] { a, a, a });

        public static int InlinedCall(bool first, int a) => Pick<int>(first, a, -a);

        public static int InstanceCall(int a) => new Counter().Run(a);

        public static int MethodGroup(int a)
        {
            Func<int, int> f = Echo<int>;
            return f(a) * 2;
        }
    }
}
