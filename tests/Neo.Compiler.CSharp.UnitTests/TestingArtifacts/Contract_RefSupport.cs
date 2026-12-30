using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_RefSupport(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_RefSupport"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""incrementRefLocal"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":0,""safe"":false},{""name"":""incrementRefStaticField"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":106,""safe"":false},{""name"":""incrementRefInstanceField"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":125,""safe"":false},{""name"":""produceOutValue"",""parameters"":[],""returntype"":""Integer"",""offset"":161,""safe"":false},{""name"":""produceOutStaticField"",""parameters"":[],""returntype"":""Integer"",""offset"":217,""safe"":false},{""name"":""produceOutInstanceField"",""parameters"":[],""returntype"":""Integer"",""offset"":275,""safe"":false},{""name"":""swapDigits"",""parameters"":[{""name"":""first"",""type"":""Integer""},{""name"":""second"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":308,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":512,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.6"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP17AlcAAQtieEphNAZZgHhAVwEBWnBo2CQfaBDOStkgJgRFWRFKaMouDFBoEk3OzlCcIvNFIgNZSpxKyhQyBzUiAgAAaNgkJGgQzkrZICYERVkRSmjKnS4MUGgSTc7OUJwi8mhQzlHQIgNhRUBXAAF4YAtiWEphSmA1jwEAAFhAVwEBeBHAcAtiaGcHXwcQzhBfBxLAYkphSmcINXb///9oEM5AC2MQNAReQFcBAVtwAHtKaNgkJGgQzkrZICYERV4RSmjKnS4MUGgSTc7OUJwi8mhQzlHQIgNmRUBXAQAQYAtjEEpmYFtwAHtKaNgkJGgQzkrZICYERVgRSmjKnS4MUGgSTc7OUJwi8mhQzlHQIgNgRVhAVwEAEBHAcAtjaGcJEBBfCRLAY0pmSmcINX3///9oEM5AVwACC2cKC2cLeUpleEpkNCBcgF2BeBqgSsoUMgc1DQEAAHmeSsoUMgc1AQEAAEBXAwJfCnBfC3Fo2CQfaBDOStkgJgRFXBFKaMouDFBoEk3OzlCcIvNFIgNccmnYJB9pEM5K2SAmBEVdEUppyi4MUGkSTc7OUJwi80UiA11o2CQkaBDOStkgJgRFXBFKaMqdLgxQaBJNzs5QnCLyaFDOUdAiA2RqadgkI2kQzkrZICYERV0RSmnKnS4MUGkSTc7OUJwi8mlQzlHQQGVAVgwQYEBXAQFacGjYJB9oEM5K2SAmBEVYEUpoyi4MUGgSTc7OUJwi80UiA1hKnErKFDIENCto2CQkaBDOStkgJgRFWBFKaMqdLgxQaBJNzs5QnCLyaFDOUdAiA2BFQAP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9ApSXHMg==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeBHAcAtiaGcHXwcQzhBfBxLAYkphSmcINXb///9oEM5A
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STSFLD 07 [2 datoshi]
    /// LDSFLD 07 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDSFLD 07 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STSFLD2 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD1 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD 08 [2 datoshi]
    /// CALL_L 76FFFFFF [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("incrementRefInstanceField")]
    public abstract BigInteger? IncrementRefInstanceField(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABC2J4SmE0BlmAeEA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD2 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD1 [2 datoshi]
    /// CALL 06 [512 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// STARG0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("incrementRefLocal")]
    public abstract BigInteger? IncrementRefLocal(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeGALYlhKYUpgNY8BAABYQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD2 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD1 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// CALL_L 8F010000 [512 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("incrementRefStaticField")]
    public abstract BigInteger? IncrementRefStaticField(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAEBHAcAtjaGcJEBBfCRLAY0pmSmcINX3///9oEM5A
    /// INITSLOT 0100 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD3 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STSFLD 09 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDSFLD 09 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STSFLD3 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD6 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD 08 [2 datoshi]
    /// CALL_L 7DFFFFFF [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("produceOutInstanceField")]
    public abstract BigInteger? ProduceOutInstanceField();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAEGALYxBKZmBbcAB7SmjYJCRoEM5K2SAmBEVYEUpoyp0uDFBoEk3OzlCcIvJoUM5R0CIDYEVYQA==
    /// INITSLOT 0100 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// STSFLD0 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD6 [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD3 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHINT8 7B [1 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIF 24 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DUP [2 datoshi]
    /// ISTYPE 20 'Boolean' [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// DEC [4 datoshi]
    /// JMPGE 0C [2 datoshi]
    /// SWAP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// INC [4 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SWAP [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// JMP 03 [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("produceOutStaticField")]
    public abstract BigInteger? ProduceOutStaticField();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: C2MQNAReQA==
    /// PUSHNULL [1 datoshi]
    /// STSFLD3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// CALL 04 [512 datoshi]
    /// LDSFLD6 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("produceOutValue")]
    public abstract BigInteger? ProduceOutValue();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACC2cKC2cLeUpleEpkNCBcgF2BeBqgSsoUMgc1DQEAAHmeSsoUMgc1AQEAAEA=
    /// INITSLOT 0002 [64 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD 0A [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD 0B [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD5 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD4 [2 datoshi]
    /// CALL 20 [512 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// STARG0 [2 datoshi]
    /// LDSFLD5 [2 datoshi]
    /// STARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH10 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 0D010000 [512 datoshi]
    /// LDARG1 [2 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 01010000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("swapDigits")]
    public abstract BigInteger? SwapDigits(BigInteger? first, BigInteger? second);

    #endregion
}
