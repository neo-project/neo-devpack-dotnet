using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_CSharp15(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_CSharp15"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""convertToMillimeters"",""parameters"":[{""name"":""meters"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":0,""safe"":false},{""name"":""describeClosedGate"",""parameters"":[],""returntype"":""String"",""offset"":42,""safe"":false},{""name"":""describeGate"",""parameters"":[{""name"":""open"",""type"":""Boolean""}],""returntype"":""String"",""offset"":48,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":72,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.6"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHFXAAF4AegDoErKFDIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0BYEcA0LkBXAQFYEcBweCYGWRHAcGhKSsqdzhDONkBWAgoRAAAAEcBgChUAAAARwGFAVwABDAZjbG9zZWRAVwABDARvcGVuQA+D6jw=").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeAHoA6BKyhQyHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9A
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT16 E803 [1 datoshi]
    /// MUL [8 datoshi]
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
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("convertToMillimeters")]
    public abstract BigInteger? ConvertToMillimeters(BigInteger? meters);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WBHANC5A
    /// LDSFLD0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// CALL 2E [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("describeClosedGate")]
    public abstract string? DescribeClosedGate();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBWBHAcHgmBlkRwHBoSkrKnc4QzjZA
    /// INITSLOT 0101 [64 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// DEC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CALLA [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("describeGate")]
    public abstract string? DescribeGate(bool? open);

    #endregion
}
