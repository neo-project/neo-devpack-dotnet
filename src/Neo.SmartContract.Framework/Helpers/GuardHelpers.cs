// Copyright (C) 2015-2026 The Neo Project.
//
// GuardHelpers.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Framework.Services;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Neo.SmartContract.Framework.Helpers
{
    /// <summary>
    /// Provides guard utilities for contract preconditions and postconditions
    /// </summary>
    [ExcludeFromCodeCoverage]
    public static class GuardHelpers
    {
        /// <summary>
        /// Requires that a condition is true, otherwise throws with the specified error code
        /// </summary>
        /// <param name="condition">The condition to check</param>
        /// <param name="errorCode">Short error code to reduce GAS costs</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Require(bool condition, string errorCode)
        {
            ExecutionEngine.Assert(condition, errorCode);
        }

        /// <summary>
        /// Ensures that a postcondition is true, otherwise throws with the specified error code
        /// </summary>
        /// <param name="condition">The postcondition to check</param>
        /// <param name="errorCode">Short error code to reduce GAS costs</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Ensure(bool condition, string errorCode)
        {
            ExecutionEngine.Assert(condition, $"POST:{errorCode}");
        }

        /// <summary>
        /// Reverts the transaction with the specified error code
        /// </summary>
        /// <param name="errorCode">Short error code to reduce GAS costs</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Revert(string errorCode)
        {
            ExecutionEngine.Abort(errorCode);
        }

        /// <summary>
        /// Requires that a value is not null
        /// </summary>
        /// <param name="value">The value to check</param>
        /// <param name="paramName">The parameter name for error reporting</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireNotNull(object? value, string paramName)
        {
            ExecutionEngine.Assert(value is not null, $"NULL:{paramName}");
        }

        /// <summary>
        /// Requires that an amount is non-negative
        /// </summary>
        /// <param name="amount">The amount to check</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireNonNegative(BigInteger amount)
        {
            ExecutionEngine.Assert(amount >= 0, "NEGATIVE");
        }

        /// <summary>
        /// Requires that an amount is positive (greater than zero)
        /// </summary>
        /// <param name="amount">The amount to check</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequirePositive(BigInteger amount)
        {
            ExecutionEngine.Assert(amount > 0, "NOT_POSITIVE");
        }

        /// <summary>
        /// Requires that a UInt160 address is valid (not zero)
        /// </summary>
        /// <param name="address">The address to check</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireValidAddress(UInt160 address)
        {
            ExecutionEngine.Assert(address is not null && address.IsValidAndNotZero, "INVALID_ADDR");
        }

        /// <summary>
        /// Requires that the caller has witness for the specified account
        /// </summary>
        /// <param name="account">The account to check witness for</param>
        /// <param name="errorCode">Optional custom error code</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireWitness(UInt160 account, string errorCode = "NO_WITNESS")
        {
            ExecutionEngine.Assert(Runtime.CheckWitness(account), errorCode);
        }

        /// <summary>
        /// Requires that a value is within the specified range (inclusive)
        /// </summary>
        /// <param name="value">The value to check</param>
        /// <param name="min">Minimum allowed value (inclusive)</param>
        /// <param name="max">Maximum allowed value (inclusive)</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireInRange(BigInteger value, BigInteger min, BigInteger max)
        {
            ExecutionEngine.Assert(value >= min && value <= max, "OUT_OF_RANGE");
        }

        /// <summary>
        /// Requires that two values are equal
        /// </summary>
        /// <param name="actual">The actual value</param>
        /// <param name="expected">The expected value</param>
        /// <param name="errorCode">Optional custom error code</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireEquals(object actual, object expected, string errorCode = "NOT_EQUAL")
        {
            ExecutionEngine.Assert(actual.Equals(expected), errorCode);
        }

        /// <summary>
        /// Requires that the calling script hash matches the expected contract
        /// </summary>
        /// <param name="expectedCaller">The expected calling script hash</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireCaller(UInt160 expectedCaller)
        {
            ExecutionEngine.Assert(Runtime.CallingScriptHash == expectedCaller, "INVALID_CALLER");
        }

        /// <summary>
        /// Requires that a string is not null or empty
        /// </summary>
        /// <param name="value">The string to check</param>
        /// <param name="paramName">The parameter name for error reporting</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RequireNotEmpty(string value, string paramName)
        {
            ExecutionEngine.Assert(!string.IsNullOrEmpty(value), $"EMPTY:{paramName}");
        }
    }
}
