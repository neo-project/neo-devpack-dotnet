// Copyright (C) 2015-2026 The Neo Project.
//
// Contract_InlineLocals.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Runtime.CompilerServices;

namespace Neo.Compiler.CSharp.TestContracts
{
    // Inlined methods that declare locals, each inlined twice in the same caller.
    public class Contract_InlineLocals : SmartContract.Framework.SmartContract
    {
        public static int Plain(int a, int b) => Square(a) + Square(b);

        public static int Loop(int[] a, int[] b)
        {
            int first = Sum(a);
            int second = Sum(b);
            return first * 1000 + second;
        }

        public static int Pattern(object? a, object? b) => Length(a) * 10 + Length(b);

        public static int Counter(int a, int b) => Count(a) * 100 + Count(b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Square(int x)
        {
            int y = x * x;
            return y;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Sum(int[] values)
        {
            int total = 0;
            foreach (int value in values)
                total += value;
            return total;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Length(object? o)
        {
            if (o is string s)
                return s.Length;
            return -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Count(int n)
        {
            int count = 0;
            for (int i = 0; i < n; i++)
                count++;
            return count;
        }
    }
}
