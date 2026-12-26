using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_Property(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_Property"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""symbol"",""parameters"":[],""returntype"":""String"",""offset"":0,""safe"":false},{""name"":""testStaticPropertyDefaultInc"",""parameters"":[],""returntype"":""Integer"",""offset"":14,""safe"":false},{""name"":""testStaticPropertyValueInc"",""parameters"":[],""returntype"":""Integer"",""offset"":22,""safe"":false},{""name"":""testPropertyDefaultInc"",""parameters"":[],""returntype"":""Integer"",""offset"":27,""safe"":false},{""name"":""testPropertyValueInc"",""parameters"":[],""returntype"":""Integer"",""offset"":35,""safe"":false},{""name"":""incTestStaticFieldDefault"",""parameters"":[],""returntype"":""Integer"",""offset"":43,""safe"":false},{""name"":""incTestStaticFieldValue"",""parameters"":[],""returntype"":""Integer"",""offset"":51,""safe"":false},{""name"":""incTestFieldDefault"",""parameters"":[],""returntype"":""Integer"",""offset"":59,""safe"":false},{""name"":""incTestFieldValue"",""parameters"":[],""returntype"":""Integer"",""offset"":67,""safe"":false},{""name"":""publicStaticProperty"",""parameters"":[],""returntype"":""String"",""offset"":73,""safe"":false},{""name"":""setPublicStaticProperty"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Void"",""offset"":83,""safe"":false},{""name"":""publicProperty"",""parameters"":[],""returntype"":""String"",""offset"":1068,""safe"":false},{""name"":""setPublicProperty"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Void"",""offset"":1086,""safe"":false},{""name"":""uninitializedProperty"",""parameters"":[],""returntype"":""Integer"",""offset"":1104,""safe"":false},{""name"":""setUninitializedProperty"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1122,""safe"":false},{""name"":""uninitializedStaticProperty"",""parameters"":[],""returntype"":""Integer"",""offset"":99,""safe"":false},{""name"":""setUninitializedStaticProperty"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Void"",""offset"":101,""safe"":false},{""name"":""computedProperty"",""parameters"":[],""returntype"":""Integer"",""offset"":1140,""safe"":false},{""name"":""testStaticPropertyInc"",""parameters"":[],""returntype"":""Integer"",""offset"":112,""safe"":false},{""name"":""testStaticPropertyDec"",""parameters"":[],""returntype"":""Integer"",""offset"":132,""safe"":false},{""name"":""testStaticPropertyMul"",""parameters"":[],""returntype"":""Integer"",""offset"":152,""safe"":false},{""name"":""testPropertyInc"",""parameters"":[],""returntype"":""Integer"",""offset"":1158,""safe"":false},{""name"":""testPropertyDec"",""parameters"":[],""returntype"":""Integer"",""offset"":1176,""safe"":false},{""name"":""testPropertyMul"",""parameters"":[],""returntype"":""Integer"",""offset"":1194,""safe"":false},{""name"":""uninitializedPropertyInc"",""parameters"":[],""returntype"":""Integer"",""offset"":1212,""safe"":false},{""name"":""uninitializedPropertyDec"",""parameters"":[],""returntype"":""Integer"",""offset"":1230,""safe"":false},{""name"":""uninitializedPropertyMul"",""parameters"":[],""returntype"":""Integer"",""offset"":1248,""safe"":false},{""name"":""uninitializedStaticPropertyInc"",""parameters"":[],""returntype"":""Integer"",""offset"":1266,""safe"":false},{""name"":""uninitializedStaticPropertyDec"",""parameters"":[],""returntype"":""Integer"",""offset"":1284,""safe"":false},{""name"":""uninitializedStaticPropertyMul"",""parameters"":[],""returntype"":""Integer"",""offset"":1302,""safe"":false},{""name"":""concatPublicProperties"",""parameters"":[],""returntype"":""String"",""offset"":1320,""safe"":false},{""name"":""toggleProtectedProperty"",""parameters"":[],""returntype"":""Boolean"",""offset"":1338,""safe"":false},{""name"":""getComputedValue"",""parameters"":[],""returntype"":""Integer"",""offset"":1356,""safe"":false},{""name"":""reset"",""parameters"":[],""returntype"":""Void"",""offset"":1374,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":1027,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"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").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBDOEqBA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("computedProperty")]
    public abstract BigInteger? ComputedProperty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBHOStgmBUUMAAwHSW5pdGlhbErYJgRFQIvbKEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// PUSHDATA1 496E697469616C 'Initial' [8 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// DROP [2 datoshi]
    /// RET [0 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("concatPublicProperties")]
    public abstract string? ConcatPublicProperties();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDWd/P//QA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 9DFCFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("getComputedValue")]
    public abstract BigInteger? GetComputedValue();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: XwmcZwlfCUA=
    /// LDSFLD 09 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD 09 [2 datoshi]
    /// LDSFLD 09 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("incTestFieldDefault")]
    public abstract BigInteger? IncTestFieldDefault();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: EmcKXwpA
    /// PUSH2 [1 datoshi]
    /// STSFLD 0A [2 datoshi]
    /// LDSFLD 0A [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("incTestFieldValue")]
    public abstract BigInteger? IncTestFieldValue();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: XwecZwdfB0A=
    /// LDSFLD 07 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD 07 [2 datoshi]
    /// LDSFLD 07 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("incTestStaticFieldDefault")]
    public abstract BigInteger? IncTestStaticFieldDefault();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: XwicZwhfCEA=
    /// LDSFLD 08 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD 08 [2 datoshi]
    /// LDSFLD 08 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("incTestStaticFieldValue")]
    public abstract BigInteger? IncTestStaticFieldValue();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: Ec5A
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("publicProperty")]
    public abstract string? PublicProperty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DAdJbml0aWFsQA==
    /// PUSHDATA1 496E697469616C 'Initial' [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("publicStaticProperty")]
    public abstract string? PublicStaticProperty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABEGEMB0luaXRpYWxlAGRnCxB4EFHQDARUZXN0eBFR0Al4ElHQACp4E1HQEHgUUdBA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// STSFLD1 [2 datoshi]
    /// PUSHDATA1 496E697469616C 'Initial' [8 datoshi]
    /// STSFLD5 [2 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// STSFLD 0B [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// PUSHDATA1 54657374 'Test' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// PUSHF [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("reset")]
    public abstract void Reset();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: EVHQQA==
    /// PUSH1 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("setPublicProperty")]
    public abstract void SetPublicProperty(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: ZUA=
    /// STSFLD5 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("setPublicStaticProperty")]
    public abstract void SetPublicStaticProperty(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: FFHQQA==
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("setUninitializedProperty")]
    public abstract void SetUninitializedProperty(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: YEA=
    /// STSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("setUninitializedStaticProperty")]
    public abstract void SetUninitializedStaticProperty(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DAtUb2tlblN5bWJvbEA=
    /// PUSHDATA1 546F6B656E53796D626F6C 'TokenSymbol' [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("symbol")]
    public abstract string? Symbol();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeEoQzk6dUBBR0EV4ShDOTp1QEFHQRXhKEM5OnVAQUdBFeEoQzp1OUBBR0EV4ShDOnU5QEFHQRXhKEM6dTlAQUdBFeBDOQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// DEC [4 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// DEC [4 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// DEC [4 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DEC [4 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DEC [4 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DEC [4 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testPropertyDec")]
    public abstract BigInteger? TestPropertyDec();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: W5xjW5xjW0A=
    /// LDSFLD3 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD3 [2 datoshi]
    /// LDSFLD3 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD3 [2 datoshi]
    /// LDSFLD3 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testPropertyDefaultInc")]
    public abstract BigInteger? TestPropertyDefaultInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeEoQzk6cUBBR0EV4ShDOTpxQEFHQRXhKEM5OnFAQUdBFeEoQzpxOUBBR0EV4ShDOnE5QEFHQRXhKEM6cTlAQUdBFeBDOQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// INC [4 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// INC [4 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// INC [4 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// INC [4 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// INC [4 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// INC [4 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testPropertyInc")]
    public abstract BigInteger? TestPropertyInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeEoQzhKgTlAQUdBFeEoQzhKgTlAQUdBFeEoQzhKgTlAQUdBFeBDOQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testPropertyMul")]
    public abstract BigInteger? TestPropertyMul();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: XJxkXJxkXEA=
    /// LDSFLD4 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD4 [2 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD4 [2 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testPropertyValueInc")]
    public abstract BigInteger? TestPropertyValueInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WZ1hWZ1hWZ1hWZ1hWZ1hWZ1hWUA=
    /// LDSFLD1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStaticPropertyDec")]
    public abstract BigInteger? TestStaticPropertyDec();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: XpxmWpxiXkA=
    /// LDSFLD6 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD6 [2 datoshi]
    /// LDSFLD2 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD2 [2 datoshi]
    /// LDSFLD6 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStaticPropertyDefaultInc")]
    public abstract BigInteger? TestStaticPropertyDefaultInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WZxhWZxhWZxhWZxhWZxhWZxhWUA=
    /// LDSFLD1 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStaticPropertyInc")]
    public abstract BigInteger? TestStaticPropertyInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WRKgYVkSoGFZEqBhWUA=
    /// LDSFLD1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStaticPropertyMul")]
    public abstract BigInteger? TestStaticPropertyMul();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WpxiWkA=
    /// LDSFLD2 [2 datoshi]
    /// INC [4 datoshi]
    /// STSFLD2 [2 datoshi]
    /// LDSFLD2 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStaticPropertyValueInc")]
    public abstract BigInteger? TestStaticPropertyValueInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBLOqngSUdB4Es5A
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// NOT [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("toggleProtectedProperty")]
    public abstract bool? ToggleProtectedProperty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: FM5A
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedProperty")]
    public abstract BigInteger? UninitializedProperty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeEoUzk6dSsoUMgc1egMAAFAUUdBFeEoUzk6dSsoUMgc1ZQMAAFAUUdBFeEoUzk6dSsoUMgc1UAMAAFAUUdBFeEoUzp1KyhQyBzU8AwAATlAUUdBFeEoUzp1KyhQyBzUnAwAATlAUUdBFeEoUzp1KyhQyBzUSAwAATlAUUdBFeBTOQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 7A030000 [512 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 65030000 [512 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 50030000 [512 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 3C030000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 27030000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 12030000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedPropertyDec")]
    public abstract BigInteger? UninitializedPropertyDec();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeEoUzk6cSsoUMgc1/wMAAFAUUdBFeEoUzk6cSsoUMgc16gMAAFAUUdBFeEoUzk6cSsoUMgc11QMAAFAUUdBFeEoUzpxKyhQyBzXBAwAATlAUUdBFeEoUzpxKyhQyBzWsAwAATlAUUdBFeEoUzpxKyhQyBzWXAwAATlAUUdBFeBTOQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L FF030000 [512 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L EA030000 [512 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// TUCK [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L D5030000 [512 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L C1030000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L AC030000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 97030000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedPropertyInc")]
    public abstract BigInteger? UninitializedPropertyInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeEoUzhKgSsoUMgc19QIAAE5QFFHQRXhKFM4SoErKFDIHNd8CAABOUBRR0EV4ShTOEqBKyhQyBzXJAgAATlAUUdBFeBTOQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L F5020000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L DF020000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L C9020000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedPropertyMul")]
    public abstract BigInteger? UninitializedPropertyMul();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: EEA=
    /// PUSH0 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedStaticProperty")]
    public abstract BigInteger? UninitializedStaticProperty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABWEqdSsoUMgc1VgIAAGBFWEqdSsoUMgc1RwIAAGBFWEqdSsoUMgc1OAIAAGBFWJ1KyhQyBzUqAgAAYFidSsoUMgc1HQIAAGBYnUrKFDIHNRACAABgWEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 56020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 47020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 38020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 2A020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 1D020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 10020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedStaticPropertyDec")]
    public abstract BigInteger? UninitializedStaticPropertyDec();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABWEqcSsoUMgc1rwIAAGBFWEqcSsoUMgc1oAIAAGBFWEqcSsoUMgc1kQIAAGBFWJxKyhQyBzWDAgAAYFicSsoUMgc1dgIAAGBYnErKFDIHNWkCAABgWEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DUP [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L AF020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DUP [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L A0020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// DUP [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 91020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 83020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 76020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 69020000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedStaticPropertyInc")]
    public abstract BigInteger? UninitializedStaticPropertyInc();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABWBKgSsoUMgc1/QEAAGBYEqBKyhQyBzXvAQAAYFgSoErKFDIHNeEBAABgWEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L FD010000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L EF010000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L E1010000 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("uninitializedStaticPropertyMul")]
    public abstract BigInteger? UninitializedStaticPropertyMul();

    #endregion
}
