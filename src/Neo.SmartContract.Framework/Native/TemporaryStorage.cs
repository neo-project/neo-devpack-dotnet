// Copyright (C) 2015-2026 The Neo Project.
//
// TemporaryStorage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

#pragma warning disable CS0626

using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

namespace Neo.SmartContract.Framework.Native
{
    /// <summary>
    /// Native contract for key-value entries that expire at an absolute timestamp.
    /// Available since HF_Huyao.
    /// </summary>
    [Contract("0x93463501fc72d6a55ba38ead9c8b1ae91b15c2bb")]
    public class TemporaryStorage
    {
        [ContractHash]
        public static extern UInt160 Hash { get; }

        /// <summary>
        /// Writes an entry owned by the calling contract.
        /// <paramref name="validTill"/> is the absolute expiration time, in milliseconds.
        /// CallFlags requirement: CallFlags.WriteStates.
        /// </summary>
        public static extern void Put(ByteString key, ByteString value, ulong validTill);

        /// <summary>
        /// Reads an unexpired entry owned by the calling contract.
        /// Returns null when the key is missing or already expired.
        /// CallFlags requirement: CallFlags.ReadStates.
        /// </summary>
        public static extern ByteString? Get(ByteString key);

        /// <summary>
        /// Reads an unexpired entry owned by <paramref name="hash"/>.
        /// Returns null when the key is missing or already expired.
        /// CallFlags requirement: CallFlags.ReadStates.
        /// </summary>
        public static extern ByteString? Get(UInt160 hash, ByteString key);

        /// <summary>
        /// Returns the absolute expiration time, in milliseconds, of an entry owned by the calling contract.
        /// CallFlags requirement: CallFlags.ReadStates.
        /// </summary>
        public static extern ulong GetExpiration(ByteString key);

        /// <summary>
        /// Returns the absolute expiration time, in milliseconds, of an entry owned by <paramref name="hash"/>.
        /// CallFlags requirement: CallFlags.ReadStates.
        /// </summary>
        public static extern ulong GetExpiration(UInt160 hash, ByteString key);

        /// <summary>
        /// Deletes an entry owned by the calling contract.
        /// CallFlags requirement: CallFlags.WriteStates.
        /// </summary>
        public static extern void Delete(ByteString key);

        /// <summary>
        /// Iterates unexpired entries owned by the calling contract.
        /// CallFlags requirement: CallFlags.ReadStates.
        /// </summary>
        public static extern Iterator Find(ByteString prefix, FindOptions options = FindOptions.None);

        /// <summary>
        /// Iterates unexpired entries owned by <paramref name="hash"/>.
        /// CallFlags requirement: CallFlags.ReadStates.
        /// </summary>
        public static extern Iterator Find(UInt160 hash, ByteString prefix, FindOptions options = FindOptions.None);

        /// <summary>
        /// Extends the absolute expiration time of an entry owned by the calling contract.
        /// CallFlags requirement: CallFlags.WriteStates.
        /// </summary>
        public static extern void Renew(ByteString key, ulong validTill);
    }
}
