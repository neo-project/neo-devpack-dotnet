// Copyright (C) 2015-2026 The Neo Project.
//
// Contract_TemporaryStorage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System.Numerics;

namespace Neo.SmartContract.Framework.UnitTests.TestClasses
{
    public class Contract_TemporaryStorage : SmartContract
    {
        public static UInt160 TemporaryStorageHash()
        {
            return TemporaryStorage.Hash;
        }

        public static void Put(ByteString key, ByteString value, ulong validTill)
        {
            TemporaryStorage.Put(key, value, validTill);
        }

        public static ByteString Get(ByteString key)
        {
            return TemporaryStorage.Get(key);
        }

        public static ByteString GetByHash(UInt160 hash, ByteString key)
        {
            return TemporaryStorage.Get(hash, key);
        }

        public static ulong GetExpiration(ByteString key)
        {
            return TemporaryStorage.GetExpiration(key);
        }

        public static ulong GetExpirationByHash(UInt160 hash, ByteString key)
        {
            return TemporaryStorage.GetExpiration(hash, key);
        }

        public static void Delete(ByteString key)
        {
            TemporaryStorage.Delete(key);
        }

        public static void Renew(ByteString key, ulong validTill)
        {
            TemporaryStorage.Renew(key, validTill);
        }

        public static int FindCount(ByteString prefix)
        {
            var iterator = TemporaryStorage.Find(prefix, FindOptions.ValuesOnly);
            int count = 0;
            while (iterator.Next())
                count++;
            return count;
        }

        public static int FindCountByHash(UInt160 hash, ByteString prefix)
        {
            var iterator = TemporaryStorage.Find(hash, prefix, FindOptions.KeysOnly);
            int count = 0;
            while (iterator.Next())
                count++;
            return count;
        }

        public static ulong PolicyMaxTtl()
        {
            return Policy.GetTemporaryStorageMaxTTL();
        }

        public static BigInteger? PolicyHardforkHeight(string hardfork)
        {
            return Policy.GetHardforkActivationHeight(hardfork);
        }
    }
}
