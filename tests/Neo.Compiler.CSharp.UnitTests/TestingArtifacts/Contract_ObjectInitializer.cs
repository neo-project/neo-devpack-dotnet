using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_ObjectInitializer(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_ObjectInitializer"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""indexInitializer"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":0,""safe"":false},{""name"":""fromEndIndexInitializer"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":110,""safe"":false},{""name"":""propertyInitializer"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":169,""safe"":false},{""name"":""fieldInitializer"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":184,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":194,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAORXAQEYxCERwEoReFM0NEoSeJxKyhQyBzWwAAAAUzQjcBFoNEMaoErKFDIHNZwAAAASaDQznkrKFDIHNY0AAABAVwADFDQJeBDOeXrQQFcAAVgaoErKFDIENG94nkrKFDIENGZgQFcAAngQznnOQFcBARBgGMQhEcBKETTTEUtwEjTNaBDOylCfEzTEeFM0s3AXaDTTARAnoErKFDIENCpYnkrKFDIENCFAVwABEBASwHhLEFHQEM5AVwABeBASwBHOQFYBEGBAA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0DNXgJ5").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBASwBHOQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("fieldInitializer")]
    public abstract BigInteger? FieldInitializer(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBEGAYxCERwEoRNNMRS3ASNM1oEM7KUJ8TNMR4UzSzcBdoNNMBECegSsoUMgQ0KlieSsoUMgQ0IUA=
    /// INITSLOT 0101 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// STSFLD0 [2 datoshi]
    /// PUSH8 [1 datoshi]
    /// NEWARRAY_T 21 'Integer' [512 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// DUP [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// CALL D3 [512 datoshi]
    /// PUSH1 [1 datoshi]
    /// OVER [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// CALL CD [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SIZE [4 datoshi]
    /// SWAP [2 datoshi]
    /// SUB [8 datoshi]
    /// PUSH3 [1 datoshi]
    /// CALL C4 [512 datoshi]
    /// LDARG0 [2 datoshi]
    /// REVERSE3 [2 datoshi]
    /// CALL B3 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH7 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL D3 [512 datoshi]
    /// PUSHINT16 1027 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 2A [512 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 21 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("fromEndIndexInitializer")]
    public abstract BigInteger? FromEndIndexInitializer(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBGMQhEcBKEXhTNDRKEnicSsoUMgc1sAAAAFM0I3ARaDRDGqBKyhQyBzWcAAAAEmg0M55KyhQyBzWNAAAAQA==
    /// INITSLOT 0101 [64 datoshi]
    /// PUSH8 [1 datoshi]
    /// NEWARRAY_T 21 'Integer' [512 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// DUP [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// REVERSE3 [2 datoshi]
    /// CALL 34 [512 datoshi]
    /// DUP [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L B0000000 [512 datoshi]
    /// REVERSE3 [2 datoshi]
    /// CALL 23 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 43 [512 datoshi]
    /// PUSH10 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 9C000000 [512 datoshi]
    /// PUSH2 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 33 [512 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 8D000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("indexInitializer")]
    public abstract BigInteger? IndexInitializer(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABEBASwHhLEFHQEM5A
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// LDARG0 [2 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("propertyInitializer")]
    public abstract BigInteger? PropertyInitializer(BigInteger? a);

    #endregion
}
