using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_PartialCrossFile(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_PartialCrossFile"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""getBaseValue"",""parameters"":[],""returntype"":""Integer"",""offset"":0,""safe"":false},{""name"":""testCrossFileCall"",""parameters"":[],""returntype"":""Integer"",""offset"":3,""safe"":false},{""name"":""getMultiplier"",""parameters"":[],""returntype"":""Integer"",""offset"":15,""safe"":false},{""name"":""testCrossFileCallReverse"",""parameters"":[],""returntype"":""Integer"",""offset"":17,""safe"":false},{""name"":""expressionBodyTest"",""parameters"":[],""returntype"":""Integer"",""offset"":29,""safe"":false},{""name"":""complexCrossFileExpression"",""parameters"":[],""returntype"":""Integer"",""offset"":32,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAFIAZEAVAGSgSsoUMgQ0KUAVQABkFZ5KyhQyBDQbQABpQFcBAAH0AXBoAGSeSsoUMgQ0BXBoQAP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9AT9bJjg==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAAfQBcGgAZJ5KyhQyBDQFcGhA
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHINT16 F401 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 05 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("complexCrossFileExpression")]
    public abstract BigInteger? ComplexCrossFileExpression();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: AGlA
    /// PUSHINT8 69 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("expressionBodyTest")]
    public abstract BigInteger? ExpressionBodyTest();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: AGRA
    /// PUSHINT8 64 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("getBaseValue")]
    public abstract BigInteger? GetBaseValue();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: FUA=
    /// PUSH5 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("getMultiplier")]
    public abstract BigInteger? GetMultiplier();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: FQBkoErKFDIENClA
    /// PUSH5 [1 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 29 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testCrossFileCall")]
    public abstract BigInteger? TestCrossFileCall();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: AGQVnkrKFDIENBtA
    /// PUSHINT8 64 [1 datoshi]
    /// PUSH5 [1 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 1B [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testCrossFileCallReverse")]
    public abstract BigInteger? TestCrossFileCallReverse();

    #endregion
}
