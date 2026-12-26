using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_MathClamp(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_MathClamp"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""clampConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":0,""safe"":false},{""name"":""clampEqualBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":10,""safe"":false},{""name"":""clampInvalidBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":21,""safe"":false},{""name"":""clampDynamicBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""},{""name"":""min"",""type"":""Integer""},{""name"":""max"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":36,""safe"":false},{""name"":""clampNamedArguments"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":65,""safe"":false},{""name"":""clampConstantExpressions"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":75,""safe"":false},{""name"":""clampByteConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":85,""safe"":false},{""name"":""clampLongConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":96,""safe"":false},{""name"":""clampULongConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":113,""safe"":false},{""name"":""clampBigIntegerConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":138,""safe"":false},{""name"":""clampIntExtremeBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":148,""safe"":false},{""name"":""clampSByteConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":165,""safe"":false},{""name"":""clampShortConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":175,""safe"":false},{""name"":""clampUShortConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":188,""safe"":false},{""name"":""clampUIntConstantBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":201,""safe"":false},{""name"":""clampBigIntegerInvalidBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":218,""safe"":false},{""name"":""clampInvalidNamedBounds"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":233,""safe"":false},{""name"":""clampSideEffectValueConstantBounds"",""parameters"":[],""returntype"":""Integer"",""offset"":248,""safe"":false},{""name"":""clampEvaluationOrder"",""parameters"":[],""returntype"":""Integer"",""offset"":316,""safe"":false},{""name"":""clampNested"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":385,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":538,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP08AlcAAQBkEHi6uUBXAAEAKgAqeLq5QFcAAQwJbWluID4gbWF4OlcAA3h5ektLMhFFRUUMCW1pbiA+IG1heDpTurlAVwABAGQQeLq5QFcAAQBkEHi6uUBXAAEByAAaeLq5QFcAARADAAAAAAAAAIB4urlAVwABBP//////////AAAAAAAAAAAVeLq5QFcAARoA9ni6uUBXAAEC////fwIAAACAeLq5QFcAARUA+3i6uUBXAAEBLAEB1P54urlAVwABAmDqAAAaeLq5QFcAAQP/////AAAAABF4urlAVwABDAltaW4gPiBtYXg6VwABDAltaW4gPiBtYXg6EGA0MQHIAJ5KyhQyBzUaAQAAEABkU7q5WAHoA6BKyhQyBzUFAQAAnkrKFDIHNfoAAABAWEqcSsoUMgc17AAAAGBFWEAQYDTtGqBKyhQyBzXYAAAANN8AZEtLMhFFRUUMCW1pbiA+IG1heDpTurlYAegDoErKFDIHNa8AAACeSsoUMgc1pAAAAEBXAgEQcBBxIn9oeGmeSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfEBpTurlpEqIkBREiAxKgnkrKFDIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3BpSpxKyhQyHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkTMIFoFRB4urmeSsoUMgQ0CEBWARBgQAP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9AcORqCQ==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABGgD2eLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH10 [1 datoshi]
    /// PUSHINT8 F6 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampBigIntegerConstantBounds")]
    public abstract BigInteger? ClampBigIntegerConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAltaW4gPiBtYXg6
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 6D696E203E206D6178 [8 datoshi]
    /// THROW [512 datoshi]
    /// </remarks>
    [DisplayName("clampBigIntegerInvalidBounds")]
    public abstract BigInteger? ClampBigIntegerInvalidBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABAcgAGni6uUA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT16 C800 [1 datoshi]
    /// PUSH10 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampByteConstantBounds")]
    public abstract BigInteger? ClampByteConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABAGQQeLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampConstantBounds")]
    public abstract BigInteger? ClampConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABAGQQeLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampConstantExpressions")]
    public abstract BigInteger? ClampConstantExpressions(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADeHl6S0syEUVFRQwJbWluID4gbWF4OlO6uUA=
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// JMPLE 11 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 6D696E203E206D6178 [8 datoshi]
    /// THROW [512 datoshi]
    /// REVERSE3 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampDynamicBounds")]
    public abstract BigInteger? ClampDynamicBounds(BigInteger? value, BigInteger? min, BigInteger? max);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABACoAKni6uUA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampEqualBounds")]
    public abstract BigInteger? ClampEqualBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: EGA07RqgSsoUMgc12AAAADTfAGRLSzIRRUVFDAltaW4gPiBtYXg6U7q5WAHoA6BKyhQyBzWvAAAAnkrKFDIHNaQAAABA
    /// PUSH0 [1 datoshi]
    /// STSFLD0 [2 datoshi]
    /// CALL ED [512 datoshi]
    /// PUSH10 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L D8000000 [512 datoshi]
    /// CALL DF [512 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// JMPLE 11 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 6D696E203E206D6178 [8 datoshi]
    /// THROW [512 datoshi]
    /// REVERSE3 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSHINT16 E803 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L AF000000 [512 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L A4000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampEvaluationOrder")]
    public abstract BigInteger? ClampEvaluationOrder();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABAv///38CAAAAgHi6uUA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT32 FFFFFF7F [1 datoshi]
    /// PUSHINT32 00000080 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampIntExtremeBounds")]
    public abstract BigInteger? ClampIntExtremeBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAltaW4gPiBtYXg6
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 6D696E203E206D6178 [8 datoshi]
    /// THROW [512 datoshi]
    /// </remarks>
    [DisplayName("clampInvalidBounds")]
    public abstract BigInteger? ClampInvalidBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAltaW4gPiBtYXg6
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 6D696E203E206D6178 [8 datoshi]
    /// THROW [512 datoshi]
    /// </remarks>
    [DisplayName("clampInvalidNamedBounds")]
    public abstract BigInteger? ClampInvalidNamedBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABEAMAAAAAAAAAgHi6uUA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSHINT64 0000000000000080 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampLongConstantBounds")]
    public abstract BigInteger? ClampLongConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABAGQQeLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampNamedArguments")]
    public abstract BigInteger? ClampNamedArguments(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBEHAQcSJ/aHhpnkrKFDIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxAaU7q5aRKiJAURIgMSoJ5KyhQyHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9waUqcSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpEzCBaBUQeLq5nkrKFDIENAhA
    /// INITSLOT 0201 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP 7F [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// ADD [8 datoshi]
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
    /// PUSH0 [1 datoshi]
    /// PUSH10 [1 datoshi]
    /// REVERSE3 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MOD [8 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// ADD [8 datoshi]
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
    /// STLOC0 [2 datoshi]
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
    /// LDLOC1 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// JMPLT 81 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH5 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 08 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampNested")]
    public abstract BigInteger? ClampNested(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABFQD7eLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH5 [1 datoshi]
    /// PUSHINT8 FB [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampSByteConstantBounds")]
    public abstract BigInteger? ClampSByteConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABASwBAdT+eLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT16 2C01 [1 datoshi]
    /// PUSHINT16 D4FE [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampShortConstantBounds")]
    public abstract BigInteger? ClampShortConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: EGA0MQHIAJ5KyhQyBzUaAQAAEABkU7q5WAHoA6BKyhQyBzUFAQAAnkrKFDIHNfoAAABA
    /// PUSH0 [1 datoshi]
    /// STSFLD0 [2 datoshi]
    /// CALL 31 [512 datoshi]
    /// PUSHINT16 C800 [1 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 1A010000 [512 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// REVERSE3 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSHINT16 E803 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 05010000 [512 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L FA000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampSideEffectValueConstantBounds")]
    public abstract BigInteger? ClampSideEffectValueConstantBounds();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABA/////8AAAAAEXi6uUA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT64 FFFFFFFF00000000 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampUIntConstantBounds")]
    public abstract BigInteger? ClampUIntConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABBP//////////AAAAAAAAAAAVeLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT128 FFFFFFFFFFFFFFFF0000000000000000 [4 datoshi]
    /// PUSH5 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampULongConstantBounds")]
    public abstract BigInteger? ClampULongConstantBounds(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABAmDqAAAaeLq5QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHINT32 60EA0000 [1 datoshi]
    /// PUSH10 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// MAX [8 datoshi]
    /// MIN [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("clampUShortConstantBounds")]
    public abstract BigInteger? ClampUShortConstantBounds(BigInteger? value);

    #endregion
}
