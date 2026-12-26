using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_Polymorphism(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_Polymorphism"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""sum"",""parameters"":[{""name"":""a"",""type"":""Integer""},{""name"":""b"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":274,""safe"":false},{""name"":""test"",""parameters"":[],""returntype"":""String"",""offset"":282,""safe"":false},{""name"":""test2"",""parameters"":[],""returntype"":""String"",""offset"":290,""safe"":false},{""name"":""abstractTest"",""parameters"":[],""returntype"":""String"",""offset"":298,""safe"":false},{""name"":""mul"",""parameters"":[{""name"":""a"",""type"":""Integer""},{""name"":""b"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":306,""safe"":false},{""name"":""sumToBeOverriden"",""parameters"":[{""name"":""a"",""type"":""Integer""},{""name"":""b"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":314,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":215,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP1tAVcAA3l6nkrKFDIHNTcBAABAVwABDAl0ZXN0RmluYWxAVwABDAR0ZXN0eDQXDAYudGVzdDKLiwwFLnRlc3SL2yhAVwABDAViYXNlMkBXAAEMDGFic3RyYWN0VGVzdAwRb3ZlcnJpZGVuQWJzdHJhY3SL2yhAVwADeXqgSsoUMgc1wwAAAEBXAgN6eXBxaWh4NXH///95eqBKyhQyBzWmAAAAnkrKFDIHNZsAAAB6SsoRMgc1rQAAAHlKyhEyBzWiAAAAcHFoaZ9KyhQyBDR2nkrKFDIENG5AVgMLCmf///8KKQAAABPAYApl////CjT///8KIP///xPAYQsKR////woJAAAAE8BiQFcAAQwEYmFzZUBYEcAj6/7//1kRwCP0/v//WRHAI/v+//9ZEcAjH////1oRwCM/////WRHAI0j///8D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfQAH/AJFKAH8yBgEAAZ9AJb8kPA==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAxhYnN0cmFjdFRlc3QMEW92ZXJyaWRlbkFic3RyYWN0i9soQA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 616273747261637454657374 'abstractTest' [8 datoshi]
    /// PUSHDATA1 6F766572726964656E4162737472616374 'overridenAbstract' [8 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("abstractTest")]
    public abstract string? AbstractTest();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADeXqgSsoUMgc1wwAAAEA=
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L C3000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("mul")]
    public abstract BigInteger? Mul(BigInteger? a, BigInteger? b);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADeXqeSsoUMgc1NwEAAEA=
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 37010000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("sum")]
    public abstract BigInteger? Sum(BigInteger? a, BigInteger? b);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIDenlwcWloeDVx////eXqgSsoUMgc1pgAAAJ5KyhQyBzWbAAAAekrKETIHNa0AAAB5SsoRMgc1ogAAAHBxaGmfSsoUMgQ0dp5KyhQyBDRuQFYDCwpn////CikAAAATwGAKZf///wo0////CiD///8TwGELCkf///8KCQAAABPAYkA=
    /// INITSLOT 0203 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 71FFFFFF [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L A6000000 [512 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 9B000000 [512 datoshi]
    /// LDARG2 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH1 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L AD000000 [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH1 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L A2000000 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SUB [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 76 [512 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 6E [512 datoshi]
    /// RET [0 datoshi]
    /// INITSSLOT 03 [16 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSHA 67FFFFFF [4 datoshi]
    /// PUSHA 29000000 [4 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STSFLD0 [2 datoshi]
    /// PUSHA 65FFFFFF [4 datoshi]
    /// PUSHA 34FFFFFF [4 datoshi]
    /// PUSHA 20FFFFFF [4 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STSFLD1 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// PUSHA 47FFFFFF [4 datoshi]
    /// PUSHA 09000000 [4 datoshi]
    /// PUSH3 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STSFLD2 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("sumToBeOverriden")]
    public abstract BigInteger? SumToBeOverriden(BigInteger? a, BigInteger? b);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAl0ZXN0RmluYWxA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 7465737446696E616C 'testFinal' [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("test")]
    public abstract string? Test();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAR0ZXN0eDQXDAYudGVzdDKLiwwFLnRlc3SL2yhA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 74657374 'test' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 17 [512 datoshi]
    /// PUSHDATA1 2E7465737432 '.test2' [8 datoshi]
    /// CAT [2048 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2E74657374 '.test' [8 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("test2")]
    public abstract string? Test2();

    #endregion
}
