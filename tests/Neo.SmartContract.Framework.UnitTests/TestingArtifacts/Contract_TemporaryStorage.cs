using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_TemporaryStorage(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_TemporaryStorage"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""temporaryStorageHash"",""parameters"":[],""returntype"":""Hash160"",""offset"":0,""safe"":false},{""name"":""put"",""parameters"":[{""name"":""key"",""type"":""ByteArray""},{""name"":""value"",""type"":""ByteArray""},{""name"":""validTill"",""type"":""Integer""}],""returntype"":""Void"",""offset"":23,""safe"":false},{""name"":""get"",""parameters"":[{""name"":""key"",""type"":""ByteArray""}],""returntype"":""ByteArray"",""offset"":33,""safe"":false},{""name"":""getByHash"",""parameters"":[{""name"":""hash"",""type"":""Hash160""},{""name"":""key"",""type"":""ByteArray""}],""returntype"":""ByteArray"",""offset"":41,""safe"":false},{""name"":""getExpiration"",""parameters"":[{""name"":""key"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":50,""safe"":false},{""name"":""getExpirationByHash"",""parameters"":[{""name"":""hash"",""type"":""Hash160""},{""name"":""key"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":58,""safe"":false},{""name"":""delete"",""parameters"":[{""name"":""key"",""type"":""ByteArray""}],""returntype"":""Void"",""offset"":67,""safe"":false},{""name"":""renew"",""parameters"":[{""name"":""key"",""type"":""ByteArray""},{""name"":""validTill"",""type"":""Integer""}],""returntype"":""Void"",""offset"":75,""safe"":false},{""name"":""findCount"",""parameters"":[{""name"":""prefix"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":84,""safe"":false},{""name"":""findCountByHash"",""parameters"":[{""name"":""hash"",""type"":""Hash160""},{""name"":""prefix"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":145,""safe"":false},{""name"":""policyMaxTtl"",""parameters"":[],""returntype"":""Integer"",""offset"":207,""safe"":false},{""name"":""policyHardforkHeight"",""parameters"":[{""name"":""hardfork"",""type"":""String""}],""returntype"":""Integer"",""offset"":211,""safe"":false}],""events"":[]},""permissions"":[{""contract"":""0x93463501fc72d6a55ba38ead9c8b1ae91b15c2bb"",""methods"":[""delete"",""find"",""get"",""getExpiration"",""put"",""renew""]},{""contract"":""0xcc5e4edd9f5f8dba8bb65734541df7a1c081c67b"",""methods"":[""getHardforkActivationHeight"",""getTemporaryStorageMaxTTL""]}],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAu7whUb6RqLnK2Oo1ul1nL8ATVGkwNwdXQDAAAPu8IVG+kai5ytjqNbpdZy/AE1RpMDZ2V0AQABBbvCFRvpGoucrY6jW6XWcvwBNUaTA2dldAIAAQW7whUb6RqLnK2Oo1ul1nL8ATVGkw1nZXRFeHBpcmF0aW9uAQABBbvCFRvpGoucrY6jW6XWcvwBNUaTDWdldEV4cGlyYXRpb24CAAEFu8IVG+kai5ytjqNbpdZy/AE1RpMGZGVsZXRlAQAAD7vCFRvpGoucrY6jW6XWcvwBNUaTBXJlbmV3AgAAD7vCFRvpGoucrY6jW6XWcvwBNUaTBGZpbmQCAAEFu8IVG+kai5ytjqNbpdZy/AE1RpMEZmluZAMAAQV7xoHAofcdVDRXtou6jV+f3U5ezBlnZXRUZW1wb3JhcnlTdG9yYWdlTWF4VFRMAAABBXvGgcCh9x1UNFe2i7qNX5/dTl7MG2dldEhhcmRmb3JrQWN0aXZhdGlvbkhlaWdodAEAAQUAANsMFLvCFRvpGoucrY6jW6XWcvwBNUaTQFcAA3p5eDcAAEBXAAF4NwEAQFcAAnl4NwIAQFcAAXg3AwBAVwACeXg3BABAVwABeDcFAEBXAAJ5eDcGAEBXAgEUeDcHAHAQcWhBnAjtnCYqaUqcSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUUi0mlAVwICEXl4NwgAcBBxaEGcCO2cJippSpxKyhQyHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRSLSaUA3CQBAVwABeDcKAEAD+VfY").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcFAEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0500 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("delete")]
    public abstract void Delete(byte[]? key);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBFHg3BwBwEHFoQZwI7ZwmKmlKnErKFDIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFItJpQA==
    /// INITSLOT 0201 [64 datoshi]
    /// PUSH4 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SYSCALL 9C08ED9C 'System.Iterator.Next' [32768 datoshi]
    /// JMPIFNOT 2A [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DUP [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 1E [2 datoshi]
    /// PUSHINT64 FFFFFFFF00000000 [1 datoshi]
    /// AND [8 datoshi]
    /// DUP [2 datoshi]
    /// PUSHINT32 FFFFFF7F [1 datoshi]
    /// JMPLE 0C [2 datoshi]
    /// PUSHINT64 0000000001000000 [1 datoshi]
    /// SUB [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP D2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("findCount")]
    public abstract BigInteger? FindCount(byte[]? prefix);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwICEXl4NwgAcBBxaEGcCO2cJippSpxKyhQyHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRSLSaUA=
    /// INITSLOT 0202 [64 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0800 [32768 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SYSCALL 9C08ED9C 'System.Iterator.Next' [32768 datoshi]
    /// JMPIFNOT 2A [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DUP [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 1E [2 datoshi]
    /// PUSHINT64 FFFFFFFF00000000 [1 datoshi]
    /// AND [8 datoshi]
    /// DUP [2 datoshi]
    /// PUSHINT32 FFFFFF7F [1 datoshi]
    /// JMPLE 0C [2 datoshi]
    /// PUSHINT64 0000000001000000 [1 datoshi]
    /// SUB [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP D2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("findCountByHash")]
    public abstract BigInteger? FindCountByHash(UInt160? hash, byte[]? prefix);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcBAEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0100 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("get")]
    public abstract byte[]? Get(byte[]? key);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3AgBA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("getByHash")]
    public abstract byte[]? GetByHash(UInt160? hash, byte[]? key);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcDAEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("getExpiration")]
    public abstract BigInteger? GetExpiration(byte[]? key);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3BABA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0400 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("getExpirationByHash")]
    public abstract BigInteger? GetExpirationByHash(UInt160? hash, byte[]? key);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcKAEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0A00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("policyHardforkHeight")]
    public abstract BigInteger? PolicyHardforkHeight(string? hardfork);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: NwkAQA==
    /// CALLT 0900 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("policyMaxTtl")]
    public abstract BigInteger? PolicyMaxTtl();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADenl4NwAAQA==
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0000 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("put")]
    public abstract void Put(byte[]? key, byte[]? value, BigInteger? validTill);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3BgBA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0600 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("renew")]
    public abstract void Renew(byte[]? key, BigInteger? validTill);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DBS7whUb6RqLnK2Oo1ul1nL8ATVGk0A=
    /// PUSHDATA1 BBC2151BE91A8B9CAD8EA35BA5D672FC01354693 [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("temporaryStorageHash")]
    public abstract UInt160? TemporaryStorageHash();

    #endregion
}
