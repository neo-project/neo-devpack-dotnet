using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_GuardHelpers_Inline(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_GuardHelpers_Inline"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""testRequire"",""parameters"":[{""name"":""condition"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":101,""safe"":false},{""name"":""testRequireNotNull"",""parameters"":[{""name"":""value"",""type"":""Any""}],""returntype"":""Void"",""offset"":119,""safe"":false},{""name"":""testRequireNonNegative"",""parameters"":[{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":149,""safe"":false},{""name"":""testRequirePositive"",""parameters"":[{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":169,""safe"":false},{""name"":""testRequireValidAddress"",""parameters"":[{""name"":""address"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":179,""safe"":false},{""name"":""testRequireWitness"",""parameters"":[{""name"":""account"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":189,""safe"":false},{""name"":""testRequireWitnessCustom"",""parameters"":[{""name"":""account"",""type"":""Hash160""},{""name"":""errorCode"",""type"":""String""}],""returntype"":""Void"",""offset"":211,""safe"":false},{""name"":""testRequireInRange"",""parameters"":[{""name"":""value"",""type"":""Integer""},{""name"":""min"",""type"":""Integer""},{""name"":""max"",""type"":""Integer""}],""returntype"":""Void"",""offset"":222,""safe"":false},{""name"":""testRequireEquals"",""parameters"":[{""name"":""actual"",""type"":""Integer""},{""name"":""expected"",""type"":""Integer""}],""returntype"":""Void"",""offset"":254,""safe"":false},{""name"":""testRequireEqualsCustom"",""parameters"":[{""name"":""actual"",""type"":""Integer""},{""name"":""expected"",""type"":""Integer""},{""name"":""errorCode"",""type"":""String""}],""returntype"":""Void"",""offset"":276,""safe"":false},{""name"":""testRequireCaller"",""parameters"":[{""name"":""expectedCaller"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":288,""safe"":false},{""name"":""testRequireNotEmpty"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Void"",""offset"":318,""safe"":false},{""name"":""testEnsure"",""parameters"":[{""name"":""condition"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":359,""safe"":false},{""name"":""testRevert"",""parameters"":[],""returntype"":""Void"",""offset"":389,""safe"":false},{""name"":""transfer"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""to"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":400,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP25AVcAAXgQtiYRDAxOT1RfUE9TSVRJVkU6QFcAAXjYJgUIIhp4DBQAAAAAAAAAAAAAAAAAAAAAAAAAAJcmEQwMSU5WQUxJRF9BRERSOkBXAAJ4Qfgn7IwkBHk6QFcAA3h5mCYEejpAVwEBDAZGQUlMRURweCQEaDpAVwEBDAdteVBhcmFtcHjYJg4MBU5VTEw6aIvbKDpAVwABeBC1Jg0MCE5FR0FUSVZFOkBXAAF4NVP///9AVwABeDVh////QFcAAQwKTk9fV0lUTkVTU3g1f////0BXAAJ5eDV0////QFcAA3h5tSYFCCIFeHq3JhEMDE9VVF9PRl9SQU5HRTpAVwACDAlOT1RfRVFVQUx5eDVM////QFcAA3p5eDVA////QFcAAUE5U248eJgmEwwOSU5WQUxJRF9DQUxMRVI6QFcBAQwIbXlTdHJpbmdweErYJAbKqiIERQgmDwwGRU1QVFk6aIvbKDpAVwEBDAhQT1NUQ09ORHB4JA4MBVBPU1Q6aIvbKDpADAhSRVZFUlRFRDpXAAN4NYT+//95NX7+//96NWD+//8MCk5PX1dJVE5FU1N4NZr+//8IQFGZB/8=").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBDAhQT1NUQ09ORHB4JA4MBVBPU1Q6aIvbKDpA
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHDATA1 504F5354434F4E44 'POSTCOND' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// JMPIF 0E [2 datoshi]
    /// PUSHDATA1 504F53543A 'POST:' [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// THROW [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testEnsure")]
    public abstract void TestEnsure(bool? condition);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBDAZGQUlMRURweCQEaDpA
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHDATA1 4641494C4544 'FAILED' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// THROW [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequire")]
    public abstract void TestRequire(bool? condition);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABQTlTbjx4mCYTDA5JTlZBTElEX0NBTExFUjpA
    /// INITSLOT 0001 [64 datoshi]
    /// SYSCALL 39536E3C 'System.Runtime.GetCallingScriptHash' [16 datoshi]
    /// LDARG0 [2 datoshi]
    /// NOTEQUAL [32 datoshi]
    /// JMPIFNOT 13 [2 datoshi]
    /// PUSHDATA1 494E56414C49445F43414C4C4552 'INVALID_CALLER' [8 datoshi]
    /// THROW [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireCaller")]
    public abstract void TestRequireCaller(UInt160? expectedCaller);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACDAlOT1RfRVFVQUx5eDVM////QA==
    /// INITSLOT 0002 [64 datoshi]
    /// PUSHDATA1 4E4F545F455155414C 'NOT_EQUAL' [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 4CFFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireEquals")]
    public abstract void TestRequireEquals(BigInteger? actual, BigInteger? expected);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADenl4NUD///9A
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 40FFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireEqualsCustom")]
    public abstract void TestRequireEqualsCustom(BigInteger? actual, BigInteger? expected, string? errorCode);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADeHm1JgUIIgV4ercmEQwMT1VUX09GX1JBTkdFOkA=
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// GT [8 datoshi]
    /// JMPIFNOT 11 [2 datoshi]
    /// PUSHDATA1 4F55545F4F465F52414E4745 'OUT_OF_RANGE' [8 datoshi]
    /// THROW [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireInRange")]
    public abstract void TestRequireInRange(BigInteger? value, BigInteger? min, BigInteger? max);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBC1Jg0MCE5FR0FUSVZFOkA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 0D [2 datoshi]
    /// PUSHDATA1 4E45474154495645 'NEGATIVE' [8 datoshi]
    /// THROW [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireNonNegative")]
    public abstract void TestRequireNonNegative(BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBDAhteVN0cmluZ3B4StgkBsqqIgRFCCYPDAZFTVBUWTpoi9soOkA=
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHDATA1 6D79537472696E67 'myString' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIF 06 [2 datoshi]
    /// SIZE [4 datoshi]
    /// NOT [4 datoshi]
    /// JMP 04 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMPIFNOT 0F [2 datoshi]
    /// PUSHDATA1 454D5054593A 'EMPTY:' [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// THROW [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireNotEmpty")]
    public abstract void TestRequireNotEmpty(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBDAdteVBhcmFtcHjYJg4MBU5VTEw6aIvbKDpA
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHDATA1 6D79506172616D 'myParam' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 0E [2 datoshi]
    /// PUSHDATA1 4E554C4C3A 'NULL:' [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// THROW [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireNotNull")]
    public abstract void TestRequireNotNull(object? value = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDVT////QA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 53FFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequirePositive")]
    public abstract void TestRequirePositive(BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDVh////QA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 61FFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireValidAddress")]
    public abstract void TestRequireValidAddress(UInt160? address);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDApOT19XSVRORVNTeDV/////QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 4E4F5F5749544E455353 'NO_WITNESS' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 7FFFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireWitness")]
    public abstract void TestRequireWitness(UInt160? account);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg1dP///0A=
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 74FFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRequireWitnessCustom")]
    public abstract void TestRequireWitnessCustom(UInt160? account, string? errorCode);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DAhSRVZFUlRFRDo=
    /// PUSHDATA1 5245564552544544 'REVERTED' [8 datoshi]
    /// THROW [512 datoshi]
    /// </remarks>
    [DisplayName("testRevert")]
    public abstract void TestRevert();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADeDWE/v//eTV+/v//ejVg/v//DApOT19XSVRORVNTeDWa/v//CEA=
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 84FEFFFF [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// CALL_L 7EFEFFFF [512 datoshi]
    /// LDARG2 [2 datoshi]
    /// CALL_L 60FEFFFF [512 datoshi]
    /// PUSHDATA1 4E4F5F5749544E455353 'NO_WITNESS' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 9AFEFFFF [512 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("transfer")]
    public abstract bool? Transfer(UInt160? from, UInt160? to, BigInteger? amount);

    #endregion
}
