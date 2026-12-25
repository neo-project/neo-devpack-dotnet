// Copyright (C) 2015-2026 The Neo Project.
//
// Policy.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Iterators;
using Neo.SmartContract.Native;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.SmartContract.Testing.Native;

public abstract class Policy(SmartContractInitialize initialize) : SmartContract(initialize)
{
    #region Compiled data

    public static Manifest.ContractManifest Manifest { get; } =
        NativeManifest.Get(NativeContract.Policy);

    #endregion

    #region Events

    public delegate void delHardforkActivationScheduled(string hardfork, BigInteger activationHeight);

    [DisplayName("HardforkActivationScheduled")]
#pragma warning disable CS0067 // Event is never used
    public event delHardforkActivationScheduled? OnHardforkActivationScheduled;
#pragma warning restore CS0067 // Event is never used

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract uint ExecFeeFactor { [DisplayName("getExecFeeFactor")] get; [DisplayName("setExecFeeFactor")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract long FeePerByte { [DisplayName("getFeePerByte")] get; [DisplayName("setFeePerByte")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract uint StoragePrice { [DisplayName("getStoragePrice")] get; [DisplayName("setStoragePrice")] set; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getAttributeFee")]
    public abstract uint GetAttributeFee(byte attributeType);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isBlocked")]
    public abstract bool IsBlocked(UInt160 account);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getExecPicoFeeFactor")]
    public abstract BigInteger GetExecPicoFeeFactor();

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getBlockedAccounts")]
    public abstract IIterator GetBlockedAccounts();

    /// <summary>
    /// Returns an empty iterator from Faun until Iara.
    /// </summary>
    [Obsolete("The contract fee whitelist was removed. This method is unavailable from Iara.")]
    [DisplayName("getWhitelistFeeContracts")]
    public abstract IIterator GetWhitelistFeeContracts();

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getHardforkActivationHeight")]
    public abstract BigInteger? GetHardforkActivationHeight(string hardfork);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getTemporaryStorageMaxTTL")]
    public abstract ulong GetTemporaryStorageMaxTTL();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("blockAccount")]
    public abstract bool BlockAccount(UInt160 account);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setAttributeFee")]
    public abstract void SetAttributeFee(BigInteger attributeType, uint value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unblockAccount")]
    public abstract bool UnblockAccount(UInt160 account);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("recoverFund")]
    public abstract bool? RecoverFund(UInt160 account, UInt160 token);

    /// <summary>
    /// The historical setter faults before Iara and is unavailable from Iara.
    /// </summary>
    [Obsolete("The contract fee whitelist was removed. This method is unavailable from Iara.")]
    [DisplayName("setWhitelistFeeContract")]
    public abstract void SetWhitelistFeeContract(UInt160 contractHash, string method, int argCount, long fixedFee);

    /// <summary>
    /// The historical removal method faults before Iara and is unavailable from Iara.
    /// </summary>
    [Obsolete("The contract fee whitelist was removed. This method is unavailable from Iara.")]
    [DisplayName("removeWhitelistFeeContract")]
    public abstract void RemoveWhitelistFeeContract(UInt160 contractHash, string method, int argCount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("activateHardfork")]
    public abstract void ActivateHardfork(string hardfork, uint activationDelay);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setTemporaryStorageMaxTTL")]
    public abstract void SetTemporaryStorageMaxTTL(ulong value);

    #endregion
}
