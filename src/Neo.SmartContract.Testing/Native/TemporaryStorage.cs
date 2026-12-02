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

using Neo.SmartContract.Iterators;
using Neo.SmartContract.Native;
using System.ComponentModel;

namespace Neo.SmartContract.Testing.Native;

public abstract class TemporaryStorage(SmartContractInitialize initialize) : SmartContract(initialize)
{
    #region Compiled data

    public static Manifest.ContractManifest Manifest { get; } =
        NativeManifest.Get(NativeContract.TemporaryStorage);

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("get")]
    public abstract byte[]? Get(byte[] key);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("get")]
    public abstract byte[]? Get(UInt160 hash, byte[] key);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getExpiration")]
    public abstract ulong GetExpiration(byte[] key);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getExpiration")]
    public abstract ulong GetExpiration(UInt160 hash, byte[] key);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("find")]
    public abstract IIterator Find(byte[] prefix, Neo.SmartContract.FindOptions options);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("find")]
    public abstract IIterator Find(UInt160 hash, byte[] prefix, Neo.SmartContract.FindOptions options);

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("put")]
    public abstract void Put(byte[] key, byte[] value, ulong validTill);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("delete")]
    public abstract void Delete(byte[] key);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("renew")]
    public abstract void Renew(byte[] key, ulong validTill);

    #endregion
}
