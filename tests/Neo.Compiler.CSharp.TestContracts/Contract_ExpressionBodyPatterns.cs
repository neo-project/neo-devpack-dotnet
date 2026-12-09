// Copyright (C) 2015-2026 The Neo Project.
//
// Contract_ExpressionBodyPatterns.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Neo.Compiler.CSharp.TestContracts
{
    // Pattern variables declared outside any block: expression-bodied methods,
    // properties and accessors, lambdas, inlined methods and field initializers.
    public class Contract_ExpressionBodyPatterns : SmartContract.Framework.SmartContract
    {
        private static readonly object Boxed = "neo";
        private static readonly int FieldLength = Boxed is string s ? s.Length : -1;

        private static int PropertyLength => Boxed is string s ? s.Length : -1;

        private static int AccessorLength
        {
            get => Boxed is string { Length: 3 } s ? s.Length : -1;
        }

        public static int Ternary(object? o) => o is string s ? s.Length : -1;

        public static bool AndChain(object? o) => o is string s && s.Length > 1;

        public static bool OrNot(object? o) => o is not string s || s.Length == 0;

        public static BigInteger SwitchExpression(object? o) => o switch
        {
            string s => s.Length,
            BigInteger i => i * 10,
            bool b => b ? 1 : 0,
            _ => -1,
        };

        public static bool RecursiveDesignation(object? o) => o is string { Length: 1 } s && s == "A";

        public static int Lambda(object? o)
        {
            Func<object?, int> length = x => x is string s ? s.Length : -1;
            return length(o);
        }

        public static int Inlined(object? o) => InlineLength(o) + InlineLength("ab");

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int InlineLength(object? o) => o is string s ? s.Length : -1;

        public static int Members() => FieldLength * 100 + PropertyLength * 10 + AccessorLength;
    }
}
