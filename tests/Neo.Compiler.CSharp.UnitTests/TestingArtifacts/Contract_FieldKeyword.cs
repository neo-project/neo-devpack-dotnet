using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_FieldKeyword(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_FieldKeyword"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""update"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":26,""safe"":false},{""name"":""recordLastPositiveSequence"",""parameters"":[{""name"":""first"",""type"":""Integer""},{""name"":""second"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":41,""safe"":false},{""name"":""recordLastNonZeroSequence"",""parameters"":[{""name"":""first"",""type"":""Integer""},{""name"":""second"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":52,""safe"":false},{""name"":""accumulateWallet"",""parameters"":[{""name"":""firstDeposit"",""type"":""Integer""},{""name"":""secondDeposit"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":63,""safe"":false},{""name"":""trackPositiveWallet"",""parameters"":[{""name"":""first"",""type"":""Boolean""},{""name"":""second"",""type"":""Boolean""}],""returntype"":""Boolean"",""offset"":141,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":180,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.6"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAL1XAAF4ELcmBXgiA1lhQFcAAXgkBVoiA3hiQFcAAXgQuCYFeCIDEGBYQFcAAng003k00FlAVwACeDTWeTTTWkBXAQIJEBLAcHhoNAp5aDQGaBDOQFcAAnkQuCYqeBDOeZ5KyhQyIwP/////AAAAAJFKAv///38yEQMAAAAAAQAAAJ8iBXgQzkp4EFHQRUBXAQIJEBLAcHhoNAp5aDQGaBHOQFcAAngRziYFCCIDeUp4EVHQRUBWAxBgEGEQYkCGqr97").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwECCRASwHB4aDQKeWg0BmgQzkA=
    /// INITSLOT 0102 [64 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 0A [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 06 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("accumulateWallet")]
    public abstract BigInteger? AccumulateWallet(BigInteger? firstDeposit, BigInteger? secondDeposit);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeDTWeTTTWkA=
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL D6 [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// CALL D3 [512 datoshi]
    /// LDSFLD2 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("recordLastNonZeroSequence")]
    public abstract BigInteger? RecordLastNonZeroSequence(BigInteger? first, BigInteger? second);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeDTTeTTQWUA=
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL D3 [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// CALL D0 [512 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("recordLastPositiveSequence")]
    public abstract BigInteger? RecordLastPositiveSequence(BigInteger? first, BigInteger? second);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwECCRASwHB4aDQKeWg0BmgRzkA=
    /// INITSLOT 0102 [64 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 0A [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 06 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("trackPositiveWallet")]
    public abstract bool? TrackPositiveWallet(bool? first, bool? second);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBC4JgV4IgMQYFhA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("update")]
    public abstract BigInteger? Update(BigInteger? value);

    #endregion
}
