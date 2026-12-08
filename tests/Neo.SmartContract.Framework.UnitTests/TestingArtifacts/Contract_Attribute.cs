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

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_Attribute"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""test"",""parameters"":[],""returntype"":""Boolean"",""offset"":0,""safe"":false},{""name"":""reentrantB"",""parameters"":[],""returntype"":""Void"",""offset"":104,""safe"":false},{""name"":""reentrantA"",""parameters"":[],""returntype"":""Void"",""offset"":250,""safe"":false},{""name"":""reentrantTest"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Void"",""offset"":301,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":466,""safe"":false}],""events"":[]},""permissions"":[{""contract"":""0xacce6fd80d44e1796aa0c2c625e9e4e0ce39efc0"",""methods"":[""base64Decode""]}],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All""}}}");

    /// <summary>
    /// Optimization: "All"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHA7znO4OTpJcbCoGp54UQN2G/OrAxiYXNlNjREZWNvZGUBAAEFAAD9/AFY2CYoWQsSwAwcQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBPUs0CGBYNB8IQFcAAnk3AADbMErYJArbKErKABQoAzp4EFHQQFcAAXgQzkH4J+yMJA4MCWV4Y2VwdGlvbjpAVwABQFrYJhxbCwsTwAwLbm9SZWVudHJhbnQB/wASTTQQYlo0IjsABT0GWjRYP0BXAAN6eBFR0HkRiE4QUdARwHgQUdBAVwMBeBHOeBDOEM5Qi0HVjV7ocGjYcQwPQWxyZWFkeSBlbnRlcmVkcmkkBGrgEXgRzngQzhDOUItBOQzjCkBXAAF4Ec54EM4QzlCLQXVU9ZRAXNgmH1sLCxPADAtub1JlZW50cmFudAH/ABJNNX7///9kXDSNOwAKNUf///89Blw0vj9AVwABXdgmHl4LCxPADA1yZWVudHJhbnRUZXN0Af8AEk00HmVdNDA7ABN4JAQ9EXgAe7MmBRA0yz0GXTRYP0BXAAN6eBFR0HkRiE4QUdARwHgQUdBAVwMBeBHOeBDOEM5Qi0HVjV7ocGjYcQwPQWxyZWFkeSBlbnRlcmVkcmkkBGrgEXgRzngQzhDOUItBOQzjCkBXAAF4Ec54EM4QzlCLQXVU9ZRAVgcKkP7//wpx/v//EsBhCgb///8Kw/7//xLAYwrR////Co7///8SwGZA5YmiQQ==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: XNgmH1sLCxPADAtub1JlZW50cmFudAH/ABJNNX7///9kXDSNOwAKNUf///89Blw0vj9A
    /// LDSFLD4 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 1F [2 datoshi]
    /// LDSFLD3 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHDATA1 6E6F5265656E7472616E74 'noReentrant' [8 datoshi]
    /// PUSHINT16 FF00 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// CALL_L 7EFFFFFF [512 datoshi]
    /// STSFLD4 [2 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// CALL 8D [512 datoshi]
    /// TRY 000A [4 datoshi]
    /// CALL_L 47FFFFFF [512 datoshi]
    /// ENDTRY 06 [4 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// CALL BE [512 datoshi]
    /// ENDFINALLY [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("reentrantA")]
    public abstract void ReentrantA();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WtgmHFsLCxPADAtub1JlZW50cmFudAH/ABJNNBBiWjQiOwAFPQZaNFg/QA==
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
    /// CALL 58 [512 datoshi]
    /// ENDFINALLY [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("reentrantB")]
    public abstract void ReentrantB();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABXdgmHl4LCxPADA1yZWVudHJhbnRUZXN0Af8AEk00HmVdNDA7ABN4JAQ9EXgAe7MmBRA0yz0GXTRYP0A=
    /// INITSLOT 0001 [64 datoshi]
    /// LDSFLD5 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 1E [2 datoshi]
    /// LDSFLD6 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHDATA1 7265656E7472616E7454657374 'reentrantTest' [8 datoshi]
    /// PUSHINT16 FF00 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// CALL 1E [512 datoshi]
    /// STSFLD5 [2 datoshi]
    /// LDSFLD5 [2 datoshi]
    /// CALL 30 [512 datoshi]
    /// TRY 0013 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// ENDTRY 11 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 7B [1 datoshi]
    /// NUMEQUAL [8 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// CALL CB [512 datoshi]
    /// ENDTRY 06 [4 datoshi]
    /// LDSFLD5 [2 datoshi]
    /// CALL 58 [512 datoshi]
    /// ENDFINALLY [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("reentrantTest")]
    public abstract void ReentrantTest(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WNgmKFkLEsAMHEFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQT1LNAhgWDQfCEA=
    /// LDSFLD0 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 28 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHDATA1 4141414141414141414141414141414141414141414141414141413D [8 datoshi]
    /// OVER [2 datoshi]
    /// CALL 08 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// CALL 1F [512 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("test")]
    public abstract bool? Test();

    #endregion
}
