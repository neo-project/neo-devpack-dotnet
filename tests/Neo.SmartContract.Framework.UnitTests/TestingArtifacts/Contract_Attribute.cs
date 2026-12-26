using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_Attribute(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_Attribute"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""test"",""parameters"":[],""returntype"":""Boolean"",""offset"":0,""safe"":false},{""name"":""reentrantB"",""parameters"":[],""returntype"":""Void"",""offset"":101,""safe"":false},{""name"":""reentrantA"",""parameters"":[],""returntype"":""Void"",""offset"":245,""safe"":false},{""name"":""reentrantTest"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Void"",""offset"":293,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":450,""safe"":false}],""events"":[]},""permissions"":[{""contract"":""0xacce6fd80d44e1796aa0c2c625e9e4e0ce39efc0"",""methods"":[""base64Decode""]}],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHA7znO4OTpJcbCoGp54UQN2G/OrAxiYXNlNjREZWNvZGUBAAEFAAD97AFXAQBY2CY9WQsSwAwcQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBPUtwNwAA2zBK2CQK2yhKygAUKAM6aBBR0GBYNAQIQFcAAXgQzkH4J+yMJA4MCWV4Y2VwdGlvbjpAVwABQFrYJhxbCwsTwAwLbm9SZWVudHJhbnQB/wASTTQQYlo0IjsABT0GWjRWP0BXAAN6eBFR0HkRiE4QUdARwHgQUdBAVwIBeBHOeBDOEM5Qi0HVjV7o2HAMD0FscmVhZHkgZW50ZXJlZHFoJARp4BF4Ec54EM4QzlCLQTkM4wpAVwABeBHOeBDOEM5Qi0F1VPWUQFzYJhxbCwsTwAwLbm9SZWVudHJhbnQB/wASTTSAZFw0kjsACjVM////PQZcNME/QFcCAV3YJi9eCwsTwAwNcmVlbnRyYW50VGVzdAH/ABJNcHFoEVHQaRGIThBR0BHAaBBR0GVdNBk7ABJ4JAQ9EHgAeyoFEDS7PQZdNEA/QFcCAXgRzngQzhDOUItB1Y1e6NhwDA9BbHJlYWR5IGVudGVyZWRxaCQEaeAReBHOeBDOEM5Qi0E5DOMKQFcAAXgRzngQzhDOUItBdVT1lEBWBwqd/v//Cn7+//8SwGEKEf///wrQ/v//EsBjCtH///8KkP///xLAZkAHBzFj").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: XNgmHFsLCxPADAtub1JlZW50cmFudAH/ABJNNIBkXDSSOwAKNUz///89Blw0wT9A
    /// LDSFLD4 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 1C [2 datoshi]
    /// LDSFLD3 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHDATA1 6E6F5265656E7472616E74 'noReentrant' [8 datoshi]
    /// PUSHINT16 FF00 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// CALL 80 [512 datoshi]
    /// STSFLD4 [2 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// CALL 92 [512 datoshi]
    /// TRY 000A [4 datoshi]
    /// CALL_L 4CFFFFFF [512 datoshi]
    /// ENDTRY 06 [4 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// CALL C1 [512 datoshi]
    /// ENDFINALLY [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("reentrantA")]
    public abstract void ReentrantA();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WtgmHFsLCxPADAtub1JlZW50cmFudAH/ABJNNBBiWjQiOwAFPQZaNFY/QA==
    /// LDSFLD2 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 1C [2 datoshi]
    /// LDSFLD3 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHDATA1 6E6F5265656E7472616E74 'noReentrant' [8 datoshi]
    /// PUSHINT16 FF00 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// CALL 10 [512 datoshi]
    /// STSFLD2 [2 datoshi]
    /// LDSFLD2 [2 datoshi]
    /// CALL 22 [512 datoshi]
    /// TRY 0005 [4 datoshi]
    /// ENDTRY 06 [4 datoshi]
    /// LDSFLD2 [2 datoshi]
    /// CALL 56 [512 datoshi]
    /// ENDFINALLY [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("reentrantB")]
    public abstract void ReentrantB();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBXdgmL14LCxPADA1yZWVudHJhbnRUZXN0Af8AEk1wcWgRUdBpEYhOEFHQEcBoEFHQZV00GTsAEngkBD0QeAB7KgUQNLs9Bl00QD9A
    /// INITSLOT 0201 [64 datoshi]
    /// LDSFLD5 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 2F [2 datoshi]
    /// LDSFLD6 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHDATA1 7265656E7472616E7454657374 'reentrantTest' [8 datoshi]
    /// PUSHINT16 FF00 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// NEWBUFFER [256 datoshi]
    /// TUCK [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// STSFLD5 [2 datoshi]
    /// LDSFLD5 [2 datoshi]
    /// CALL 19 [512 datoshi]
    /// TRY 0012 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// ENDTRY 10 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 7B [1 datoshi]
    /// JMPNE 05 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// CALL BB [512 datoshi]
    /// ENDTRY 06 [4 datoshi]
    /// LDSFLD5 [2 datoshi]
    /// CALL 40 [512 datoshi]
    /// ENDFINALLY [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("reentrantTest")]
    public abstract void ReentrantTest(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAWNgmPVkLEsAMHEFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQT1LcDcAANswStgkCtsoSsoAFCgDOmgQUdBgWDQECEA=
    /// INITSLOT 0100 [64 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 3D [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHDATA1 4141414141414141414141414141414141414141414141414141413D [8 datoshi]
    /// OVER [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// CALLT 0000 [32768 datoshi]
    /// CONVERT 30 'Buffer' [8192 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIF 0A [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSHINT8 14 [1 datoshi]
    /// JMPEQ 03 [2 datoshi]
    /// THROW [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// CALL 04 [512 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("test")]
    public abstract bool? Test();

    #endregion
}
