using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_String(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_String"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""testMain"",""parameters"":[],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""testEqual"",""parameters"":[],""returntype"":""Void"",""offset"":80,""safe"":false},{""name"":""testSubstring"",""parameters"":[],""returntype"":""Void"",""offset"":92,""safe"":false},{""name"":""testEmpty"",""parameters"":[],""returntype"":""String"",""offset"":127,""safe"":false},{""name"":""testIsNullOrEmpty"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":130,""safe"":false},{""name"":""testIsNullOrWhiteSpace"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":144,""safe"":false},{""name"":""testEndWith"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":189,""safe"":false},{""name"":""testEndsWithOneByte"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":214,""safe"":false},{""name"":""testEndWith"",""parameters"":[{""name"":""strA"",""type"":""String""},{""name"":""strB"",""type"":""String""}],""returntype"":""Boolean"",""offset"":233,""safe"":false},{""name"":""testContains"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":255,""safe"":false},{""name"":""testContainsChar"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""c"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":272,""safe"":false},{""name"":""containsEmpty"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Boolean"",""offset"":367,""safe"":false},{""name"":""containsAscii"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Boolean"",""offset"":388,""safe"":false},{""name"":""containsUtf8Char"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Boolean"",""offset"":401,""safe"":false},{""name"":""containsNullChar"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Boolean"",""offset"":415,""safe"":false},{""name"":""containsSurrogate"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Boolean"",""offset"":428,""safe"":false},{""name"":""containsValue"",""parameters"":[{""name"":""source"",""type"":""String""},{""name"":""value"",""type"":""String""}],""returntype"":""Boolean"",""offset"":443,""safe"":false},{""name"":""testStartsWith"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":454,""safe"":false},{""name"":""testStartsWithOneByte"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":479,""safe"":false},{""name"":""testStartsWith2"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":496,""safe"":false},{""name"":""testStartsWithPrefix"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""prefix"",""type"":""String""}],""returntype"":""Boolean"",""offset"":518,""safe"":false},{""name"":""testStartsWith50"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":540,""safe"":false},{""name"":""testStartsWithUtf8"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":612,""safe"":false},{""name"":""testContainsUtf8"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":635,""safe"":false},{""name"":""testEndsWithUtf8"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":649,""safe"":false},{""name"":""testContainsUtf8MultiByte"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":671,""safe"":false},{""name"":""testStartsWithEmbeddedNull"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Boolean"",""offset"":686,""safe"":false},{""name"":""testCompare"",""parameters"":[{""name"":""left"",""type"":""String""},{""name"":""right"",""type"":""String""}],""returntype"":""Integer"",""offset"":709,""safe"":false},{""name"":""testIndexOf"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Integer"",""offset"":734,""safe"":false},{""name"":""testIndexOfEmpty"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""Integer"",""offset"":749,""safe"":false},{""name"":""testLastIndexOf"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Integer"",""offset"":767,""safe"":false},{""name"":""testLastIndexOfValue"",""parameters"":[{""name"":""source"",""type"":""String""},{""name"":""value"",""type"":""String""}],""returntype"":""Integer"",""offset"":786,""safe"":false},{""name"":""testInterpolatedStringHandler"",""parameters"":[],""returntype"":""String"",""offset"":799,""safe"":false},{""name"":""testTrim"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1102,""safe"":false},{""name"":""testTrimStart"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1168,""safe"":false},{""name"":""testTrimStartChar"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""trimChar"",""type"":""Integer""}],""returntype"":""String"",""offset"":1214,""safe"":false},{""name"":""testTrimEnd"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1375,""safe"":false},{""name"":""testTrimConst"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1412,""safe"":false},{""name"":""testTrimConstStart"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1465,""safe"":false},{""name"":""testTrimConstEnd"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1498,""safe"":false},{""name"":""testTrimEndChar"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""trimChar"",""type"":""Integer""}],""returntype"":""String"",""offset"":1536,""safe"":false},{""name"":""testTrimArray"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1712,""safe"":false},{""name"":""testTrimStartArray"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1765,""safe"":false},{""name"":""testTrimEndArray"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1798,""safe"":false},{""name"":""testTrimArrayNonAscii"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1836,""safe"":false},{""name"":""testTrimStartArrayNonAscii"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1927,""safe"":false},{""name"":""testTrimEndArrayNonAscii"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""String"",""offset"":1989,""safe"":false},{""name"":""testPickItem"",""parameters"":[{""name"":""s"",""type"":""String""},{""name"":""index"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":2066,""safe"":false},{""name"":""testSubstringToEnd"",""parameters"":[{""name"":""s"",""type"":""String""},{""name"":""startIndex"",""type"":""Integer""}],""returntype"":""String"",""offset"":2073,""safe"":false},{""name"":""substringCaught"",""parameters"":[{""name"":""s"",""type"":""String""},{""name"":""startIndex"",""type"":""Integer""}],""returntype"":""String"",""offset"":2119,""safe"":false},{""name"":""substringRangeCaught"",""parameters"":[{""name"":""s"",""type"":""String""},{""name"":""startIndex"",""type"":""Integer""},{""name"":""length"",""type"":""Integer""}],""returntype"":""String"",""offset"":2188,""safe"":false},{""name"":""testConcat"",""parameters"":[{""name"":""s1"",""type"":""String""},{""name"":""s2"",""type"":""String""}],""returntype"":""String"",""offset"":2278,""safe"":false},{""name"":""testSplit"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2302,""safe"":false},{""name"":""testSplitRemoveEmpty"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2332,""safe"":false},{""name"":""testSplitCharArray"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2355,""safe"":false},{""name"":""testSplitUnicodeTwoByte"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2382,""safe"":false},{""name"":""testSplitUnicodeThreeByte"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2407,""safe"":false},{""name"":""testSplitNullChar"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2433,""safe"":false},{""name"":""testSplitUnicodeRemoveEmpty"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2455,""safe"":false},{""name"":""testSplitUnicodeCharArray"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2480,""safe"":false},{""name"":""testSplitRuntimeChar"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""separator"",""type"":""Integer""}],""returntype"":""Array"",""offset"":2510,""safe"":false},{""name"":""testSplitStringArray"",""parameters"":[{""name"":""str"",""type"":""String""}],""returntype"":""Array"",""offset"":2624,""safe"":false},{""name"":""testRemove"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""startIndex"",""type"":""Integer""}],""returntype"":""String"",""offset"":2652,""safe"":false},{""name"":""testRemoveRange"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""startIndex"",""type"":""Integer""},{""name"":""count"",""type"":""Integer""}],""returntype"":""String"",""offset"":2661,""safe"":false},{""name"":""testInsert"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""startIndex"",""type"":""Integer""},{""name"":""value"",""type"":""String""}],""returntype"":""String"",""offset"":2748,""safe"":false},{""name"":""testReplace"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""oldValue"",""type"":""String""},{""name"":""newValue"",""type"":""String""}],""returntype"":""String"",""offset"":2771,""safe"":false},{""name"":""testIndexOfChar"",""parameters"":[{""name"":""s"",""type"":""String""},{""name"":""c"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":2855,""safe"":false},{""name"":""testIndexOfConstChar"",""parameters"":[{""name"":""s"",""type"":""String""}],""returntype"":""Integer"",""offset"":2948,""safe"":false},{""name"":""testLastIndexOfChar"",""parameters"":[{""name"":""s"",""type"":""String""},{""name"":""c"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":2959,""safe"":false},{""name"":""testLastIndexOfConstChar"",""parameters"":[{""name"":""s"",""type"":""String""}],""returntype"":""Integer"",""offset"":3056,""safe"":false},{""name"":""testToLower"",""parameters"":[{""name"":""s"",""type"":""String""}],""returntype"":""String"",""offset"":3071,""safe"":false},{""name"":""testToUpper"",""parameters"":[{""name"":""s"",""type"":""String""}],""returntype"":""String"",""offset"":3114,""safe"":false},{""name"":""testTrimChar"",""parameters"":[{""name"":""s"",""type"":""String""},{""name"":""trimChar"",""type"":""Integer""}],""returntype"":""String"",""offset"":3179,""safe"":false},{""name"":""testLength"",""parameters"":[{""name"":""s"",""type"":""String""}],""returntype"":""Integer"",""offset"":3401,""safe"":false},{""name"":""testStringCharCount"",""parameters"":[{""name"":""c"",""type"":""Integer""},{""name"":""length"",""type"":""Integer""}],""returntype"":""String"",""offset"":3407,""safe"":false},{""name"":""testStringBuilderBasic"",""parameters"":[],""returntype"":""String"",""offset"":3535,""safe"":false},{""name"":""testStringBuilderLength"",""parameters"":[],""returntype"":""Integer"",""offset"":3633,""safe"":false},{""name"":""testStringBuilderClear"",""parameters"":[],""returntype"":""String"",""offset"":3738,""safe"":false},{""name"":""testStringBuilderAppendLineConstants"",""parameters"":[{""name"":""dynamicValue"",""type"":""String""}],""returntype"":""String"",""offset"":3803,""safe"":false},{""name"":""testAppendLineHello"",""parameters"":[],""returntype"":""String"",""offset"":3966,""safe"":false},{""name"":""testAppendLineEmpty"",""parameters"":[],""returntype"":""String"",""offset"":3999,""safe"":false},{""name"":""testAppendLineConstString"",""parameters"":[],""returntype"":""String"",""offset"":4027,""safe"":false},{""name"":""testAppendLineDynamic"",""parameters"":[{""name"":""value"",""type"":""String""}],""returntype"":""String"",""offset"":4058,""safe"":false},{""name"":""testAppendLineLong"",""parameters"":[],""returntype"":""String"",""offset"":4096,""safe"":false},{""name"":""testStringBuilderAppendBuilder"",""parameters"":[],""returntype"":""String"",""offset"":4224,""safe"":false},{""name"":""testStringBuilderRange"",""parameters"":[{""name"":""value"",""type"":""String""},{""name"":""startIndex"",""type"":""Integer""},{""name"":""length"",""type"":""Integer""}],""returntype"":""String"",""offset"":4335,""safe"":false},{""name"":""testStringBuilderNamedArguments"",""parameters"":[],""returntype"":""String"",""offset"":4421,""safe"":false}],""events"":[]},""permissions"":[{""contract"":""0xacce6fd80d44e1796aa0c2c625e9e4e0ce39efc0"",""methods"":[""itoa"",""memoryCompare"",""memorySearch"",""stringSplit""]},{""contract"":""0xda65b600f7124ce6c79950c1772a36403104f2be"",""methods"":[""currentHash"",""getBlock""]}],""trusts"":[],""extra"":{""Version"":""3.11.6"",""nef"":{""optimization"":""All, NeoIr""}}}");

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
    /// Script: VwABDAF4eDcDABC4QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 78 'x' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("containsAscii")]
    public abstract bool? ContainsAscii(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErYJgoMAFA3AwAiBEUQELhA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 0A [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// SWAP [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// JMP 04 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("containsEmpty")]
    public abstract bool? ContainsEmpty(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAEAeDcDABC4QA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("containsNullChar")]
    public abstract bool? ContainsNullChar(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAPvv714NwMAELhA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("containsSurrogate")]
    public abstract bool? ContainsSurrogate(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDALDqXg3AwAQuEA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 C3A9 '??' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("containsUtf8Char")]
    public abstract bool? ContainsUtf8Char(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3AwAQuEA=
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("containsValue")]
    public abstract bool? ContainsValue(string? source, string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwECQ3A7LQB4eUoQMAlLyktLMhlFRUVDaDIFRSL7DApzdGFydEluZGV4OlCfjtsoPRRFQ2gyBUUi+wwGY2F1Z2h0PQJA
    /// INITSLOT 0102 [64 datoshi]
    /// DEPTH [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// TRY 2D00 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLT 09 [2 datoshi]
    /// OVER [2 datoshi]
    /// SIZE [4 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// JMPLE 19 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DEPTH [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP FB [2 datoshi]
    /// PUSHDATA1 7374617274496E646578 'startIndex' [8 datoshi]
    /// THROW [512 datoshi]
    /// SWAP [2 datoshi]
    /// SUB [8 datoshi]
    /// RIGHT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// ENDTRY 14 [4 datoshi]
    /// DROP [2 datoshi]
    /// DEPTH [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP FB [2 datoshi]
    /// PUSHDATA1 636175676874 'caught' [8 datoshi]
    /// ENDTRY 02 [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("substringCaught")]
    public abstract string? SubstringCaught(string? s, BigInteger? startIndex);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMDQ3A7QgB4eXFyaRAuFkNoMgVFIvsMCnN0YXJ0SW5kZXg6ehAwCWrKaXqeLhJDaDIFRSL7DAZsZW5ndGg6aml6jNsoPRRxQ2gyBUUi+wwGY2F1Z2h0PQJA
    /// INITSLOT 0303 [64 datoshi]
    /// DEPTH [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// TRY 4200 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPGE 16 [2 datoshi]
    /// DEPTH [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP FB [2 datoshi]
    /// PUSHDATA1 7374617274496E646578 'startIndex' [8 datoshi]
    /// THROW [512 datoshi]
    /// LDARG2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLT 09 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// SIZE [4 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// ADD [8 datoshi]
    /// JMPGE 12 [2 datoshi]
    /// DEPTH [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP FB [2 datoshi]
    /// PUSHDATA1 6C656E677468 'length' [8 datoshi]
    /// THROW [512 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// ENDTRY 14 [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// DEPTH [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP FB [2 datoshi]
    /// PUSHDATA1 636175676874 'caught' [8 datoshi]
    /// ENDTRY 02 [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("substringRangeCaught")]
    public abstract string? SubstringRangeCaught(string? s, BigInteger? startIndex, BigInteger? length);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEADAFhEcBwaEpKEM4MBE5lbwqLEFDQRWgQztsoQA==
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHDATA1 61 'a' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 4E656F0A 'Neo\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testAppendLineConstString")]
    public abstract string? TestAppendLineConstString();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBDAFhEcBwaEp4StgmBUUMAEsQzlCLDAEKixBQ0EVoEM7bKEA=
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHDATA1 61 'a' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 0A '\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testAppendLineDynamic")]
    public abstract string? TestAppendLineDynamic(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEADAFhEcBwaEpKEM4MAQqLEFDQRWgQztsoQA==
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHDATA1 61 'a' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 0A '\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testAppendLineEmpty")]
    public abstract string? TestAppendLineEmpty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEADAFhEcBwaEpKEM4MBkhlbGxvCosQUNBFaBDO2yhA
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHDATA1 61 'a' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 48656C6C6F0A 'Hello\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testAppendLineHello")]
    public abstract string? TestAppendLineHello();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEADAFhEcBwaEpKEM4MZTAxMjM0NTY3ODkwMTIzNDU2Nzg5MDEyMzQ1Njc4OTAxMjM0NTY3ODkwMTIzNDU2Nzg5MDEyMzQ1Njc4OTAxMjM0NTY3ODkwMTIzNDU2Nzg5MDEyMzQ1Njc4OTAxMjM0NTY3ODkKixBQ0EVoEM7bKEA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHDATA1 61 'a' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 303132333435363738393031323334353637383930313233343536373839303132333435363738393031323334353637383930313233343536373839303132333435363738393031323334353637383930313233343536373839303132333435363738390A '0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testAppendLineLong")]
    public abstract string? TestAppendLineLong();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXhK2CYGRdidQEvYJgZFRRFANwQAQA==
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// DROP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// DEC [4 datoshi]
    /// RET [0 datoshi]
    /// OVER [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// RET [0 datoshi]
    /// CALLT 0400 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testCompare")]
    public abstract BigInteger? TestCompare(string? left, string? right);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXhK2CYFRQwAUErYJgVFDACL2yhA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// SWAP [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testConcat")]
    public abstract string? TestConcat(string? s1, string? s2);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAV3b3JsZHg3AwAQuEA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 776F726C64 'world' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testContains")]
    public abstract bool? TestContains(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeQB/Mkp5Af8HMjR5AgDYAAACAOAAALskH3kAP5EgqHkWqQA/kRionnkcqR+RngLggID/niIhDAPvv70iGnkAP5EYqHkWqZ4BwICeIgp5SiQGRQwBAHg3AwAQuEA=
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 34 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 1F [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 21 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 1A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 0A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 06 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testContainsChar")]
    public abstract bool? TestContainsChar(string? str, BigInteger? c);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDALDqXg3AwAQuEA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 C3A9 '??' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testContainsUtf8")]
    public abstract bool? TestContainsUtf8(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAPDqXh4NwMAELhA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 C3A978 '??x' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testContainsUtf8MultiByte")]
    public abstract bool? TestContainsUtf8MultiByte(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DABA
    /// PUSHDATA1 [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testEmpty")]
    public abstract string? TestEmpty();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKFS4FRQlAFY7bKAwFd29ybGSXQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH5 [1 datoshi]
    /// JMPGE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH5 [1 datoshi]
    /// RIGHT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// PUSHDATA1 776F726C64 'world' [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testEndWith")]
    public abstract bool? TestEndWith(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXhLykvKSy4HRUVFCUCO2yiXQA==
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// OVER [2 datoshi]
    /// SIZE [4 datoshi]
    /// OVER [2 datoshi]
    /// SIZE [4 datoshi]
    /// OVER [2 datoshi]
    /// JMPGE 07 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// RIGHT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testEndWith")]
    public abstract bool? TestEndWith(string? strA, string? strB);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKSiQGRUUJQJ3OAC+zQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 06 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// DEC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2F [1 datoshi]
    /// NUMEQUAL [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testEndsWithOneByte")]
    public abstract bool? TestEndsWithOneByte(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKEi4FRQlAEo7bKAwCw6mXQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH2 [1 datoshi]
    /// JMPGE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH2 [1 datoshi]
    /// RIGHT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// PUSHDATA1 C3A9 '??' [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testEndsWithUtf8")]
    public abstract bool? TestEndsWithUtf8(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DARUcnVlQc/nR5ZA
    /// PUSHDATA1 54727565 'True' [8 datoshi]
    /// SYSCALL CFE74796 'System.Runtime.Log' [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testEqual")]
    public abstract void TestEqual();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAV3b3JsZHg3AwBA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 776F726C64 'world' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testIndexOf")]
    public abstract BigInteger? TestIndexOf(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeQB/Mkp5Af8HMjR5AgDYAAACAOAAALskH3kAP5EgqHkWqQA/kRionnkcqR+RngLggID/niIhDAPvv70iGnkAP5EYqHkWqZ4BwICeIgp5SiQGRQwBAHg3AwBA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 34 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 1F [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 21 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 1A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 0A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 06 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testIndexOfChar")]
    public abstract BigInteger? TestIndexOfChar(string? s, BigInteger? c);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAEqeDcDAEA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 2A '*' [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testIndexOfConstChar")]
    public abstract BigInteger? TestIndexOfConstChar(string? s);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErYJgkMAFA3AwBARRBA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 09 [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// SWAP [2 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// RET [0 datoshi]
    /// DROP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testIndexOfEmpty")]
    public abstract BigInteger? TestIndexOfEmpty(string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADekrYqjl4eY1Qi3hKynmfjovbKEA=
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// NOT [4 datoshi]
    /// ASSERT [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LEFT [2048 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// LDARG1 [2 datoshi]
    /// SUB [8 datoshi]
    /// RIGHT [2048 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testInsert")]
    public abstract string? TestInsert(string? str, BigInteger? startIndex, string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIABAAAoN7Frck1NgAAAAAAAABwDCxnRW9Tb3plRWZTb3ZVWENzVlp1TmNSQlcxdTRpTXN2NWdYc3ZmdDdmSnJuQ3EMB1NCeXRlOiAA1jcCAIsMCCwgQnl0ZTogiwAqNwIAiwwKLCBVU2hvcnQ6IIsB6AM3AgCLDAIsIIsMBlVJbnQ6IAJAQg8ANwIAiwwJLCBVTG9uZzogiwMAEKXU6AAAADcCAIsMAiwgi4sMDEJpZ0ludGVnZXI6IGg3AgCLDAgsIENoYXI6IIsAQXBoiwwKLCBTdHJpbmc6IIsMBUhlbGxviwwCLCCLiwwJRUNQb2ludDogaYsMDiwgQnl0ZVN0cmluZzogiwwNU3lzdGVtLkJ5dGVbXYsMCCwgQm9vbDogiwwEVHJ1ZYuL2yhA
    /// INITSLOT 0200 [64 datoshi]
    /// PUSHINT128 0000A0DEC5ADC9353600000000000000 [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHDATA1 67456F536F7A654566536F7655584373565A754E63524257317534694D73763567587376667437664A726E43 'gEoSozeEfSovUXCsVZuNcRBW1u4iMsv5gXsvft7fJrnC' [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSHDATA1 53427974653A20 [8 datoshi]
    /// PUSHINT8 D6 [1 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20427974653A20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C205553686F72743A20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHINT16 E803 [1 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 55496E743A20 [8 datoshi]
    /// PUSHINT32 40420F00 [1 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20554C6F6E673A20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHINT64 0010A5D4E8000000 [1 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 426967496E74656765723A20 [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20436861723A20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHINT8 41 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20537472696E673A20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 48656C6C6F 'Hello' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 4543506F696E743A20 [8 datoshi]
    /// LDLOC1 [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C2042797465537472696E673A20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 53797374656D2E427974655B5D 'System.Byte[]' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2C20426F6F6C3A20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 54727565 'True' [8 datoshi]
    /// CAT [2048 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testInterpolatedStringHandler")]
    public abstract string? TestInterpolatedStringHandler();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErYJAXKqkBFCEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// SIZE [4 datoshi]
    /// NOT [4 datoshi]
    /// RET [0 datoshi]
    /// DROP [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testIsNullOrEmpty")]
    public abstract bool? TestIsNullOrEmpty(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMBeEpw2CQkaMpxEHJqaS4baGrOAwA+AAABAAAAUKkRkSYHapxyIucJQAhA
    /// INITSLOT 0301 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIF 24 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// JMPGE 1B [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT64 003E000001000000 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SHR [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// AND [8 datoshi]
    /// JMPIFNOT 07 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC2 [2 datoshi]
    /// JMP E7 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testIsNullOrWhiteSpace")]
    public abstract bool? TestIsNullOrWhiteSpace(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABCHhKygwFd29ybGRRNwUAQA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHT [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSHDATA1 776F726C64 'world' [8 datoshi]
    /// ROT [2 datoshi]
    /// CALLT 0500 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLastIndexOf")]
    public abstract BigInteger? TestLastIndexOf(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACCHhKynkAfzJKeQH/BzI0eQIA2AAAAgDgAAC7JB95AD+RIKh5FqkAP5EYqJ55HKkfkZ4C4ICA/54iIQwD77+9Ihp5AD+RGKh5FqmeAcCAniIKeUokBkUMAQBRNwUAQA==
    /// INITSLOT 0002 [64 datoshi]
    /// PUSHT [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 34 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 1F [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 21 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 1A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 0A [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 06 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// ROT [2 datoshi]
    /// CALLT 0500 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLastIndexOfChar")]
    public abstract BigInteger? TestLastIndexOfChar(string? s, BigInteger? c);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABCHhKygwBKlE3BQBA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHT [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSHDATA1 2A '*' [8 datoshi]
    /// ROT [2 datoshi]
    /// CALLT 0500 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLastIndexOfConstChar")]
    public abstract BigInteger? TestLastIndexOfConstChar(string? s);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACCHhKynlRNwUAQA==
    /// INITSLOT 0002 [64 datoshi]
    /// PUSHT [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// LDARG1 [2 datoshi]
    /// ROT [2 datoshi]
    /// CALLT 0500 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLastIndexOfValue")]
    public abstract BigInteger? TestLastIndexOfValue(string? source, string? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeMpA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLength")]
    public abstract BigInteger? TestLength(string? s);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMADARNYXJrcAwAcTcBADcAABTOcgwHSGVsbG8sIGiLDAEgi2mLDBchIEN1cnJlbnQgdGltZXN0YW1wIGlzIItqNwIAiwwBLotBz+dHlkA=
    /// INITSLOT 0300 [64 datoshi]
    /// PUSHDATA1 4D61726B 'Mark' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// CALLT 0100 [32768 datoshi]
    /// CALLT 0000 [32768 datoshi]
    /// PUSH4 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// STLOC2 [2 datoshi]
    /// PUSHDATA1 48656C6C6F2C20 [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// CAT [2048 datoshi]
    /// LDLOC1 [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 212043757272656E742074696D657374616D7020697320 [8 datoshi]
    /// CAT [2048 datoshi]
    /// LDLOC2 [2 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2E '.' [8 datoshi]
    /// CAT [2048 datoshi]
    /// SYSCALL CFE74796 'System.Runtime.Log' [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testMain")]
    public abstract void TestMain();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeHnOQA==
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testPickItem")]
    public abstract BigInteger? TestPickItem(string? s, BigInteger? index);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeHmN2yhA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRemove")]
    public abstract string? TestRemove(string? str, BigInteger? startIndex);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADeHkQLhcMEkludmFsaWQgc3RhcnRJbmRleDp6EC4SDA1JbnZhbGlkIGNvdW50OkrKeZ96LhIMDUludmFsaWQgcmFuZ2U6SnmNUErKeZ96n46L2yhA
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPGE 17 [2 datoshi]
    /// PUSHDATA1 496E76616C6964207374617274496E646578 [8 datoshi]
    /// THROW [512 datoshi]
    /// LDARG2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPGE 12 [2 datoshi]
    /// PUSHDATA1 496E76616C696420636F756E74 [8 datoshi]
    /// THROW [512 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// LDARG1 [2 datoshi]
    /// SUB [8 datoshi]
    /// LDARG2 [2 datoshi]
    /// JMPGE 12 [2 datoshi]
    /// PUSHDATA1 496E76616C69642072616E6765 [8 datoshi]
    /// THROW [512 datoshi]
    /// DUP [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LEFT [2048 datoshi]
    /// SWAP [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// LDARG1 [2 datoshi]
    /// SUB [8 datoshi]
    /// LDARG2 [2 datoshi]
    /// SUB [8 datoshi]
    /// RIGHT [2048 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRemoveRange")]
    public abstract string? TestRemoveRange(string? str, BigInteger? startIndex, BigInteger? count);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwQDekrYJgVFDABzecpyajkQeXg3CABwaA8oNnhojWuLaGqecWlqnnjKLBxpeXg3CABwaA8oEXhpaGmfjItri2hqnnEi6Hh4ymmfjovbKEB42yhA
    /// INITSLOT 0403 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// STLOC3 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// ASSERT [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0800 [32768 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPEQ 36 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LEFT [2048 datoshi]
    /// LDLOC3 [2 datoshi]
    /// CAT [2048 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// ADD [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// ADD [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMPGT 1C [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0800 [32768 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPEQ 11 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SUB [8 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CAT [2048 datoshi]
    /// LDLOC3 [2 datoshi]
    /// CAT [2048 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// ADD [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP E8 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SUB [8 datoshi]
    /// RIGHT [2048 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testReplace")]
    public abstract string? TestReplace(string? str, string? oldValue, string? newValue);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBACARwAL///9/eHBFRQwBIHFo2yhwaWg3BgBA
    /// INITSLOT 0201 [64 datoshi]
    /// PUSHINT8 20 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHINT32 FFFFFF7F [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0600 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplit")]
    public abstract IList<object>? TestSplit(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBACARwBF4cEVFDAEgcWjbKHAIaWg3BwBA
    /// INITSLOT 0201 [64 datoshi]
    /// PUSHINT8 20 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitCharArray")]
    public abstract IList<object>? TestSplitCharArray(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBEBB4cEVFaNsocAkMAQBoNwcAQA==
    /// INITSLOT 0101 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitNullChar")]
    public abstract IList<object>? TestSplitNullChar(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBACAReHBFRWjbKHAIDAEgaDcHAEA=
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHINT8 20 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitRemoveEmpty")]
    public abstract IList<object>? TestSplitRemoveEmpty(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwICeRB4cUVwadsocWgAfzJOaAH/BzI2aAIA2AAAAgDgAAC7JCFoAD+RIKhoFqkAP5EYqJ5oHKkfkZ4C4ICA/57bKCInDAPvv70iIGgAP5EYqGgWqZ4BwICe2ygiDmhKJAhFDAEAIgTbKHAJaGk3BwBA
    /// INITSLOT 0202 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// DROP [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4E [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 36 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 21 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 27 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 20 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 0E [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 08 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// JMP 04 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitRuntimeChar")]
    public abstract IList<object>? TestSplitRuntimeChar(string? str, BigInteger? separator);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBDAEgEcAReHBFRQwBIHFo2yhwCGloNwcAQA==
    /// INITSLOT 0201 [64 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitStringArray")]
    public abstract IList<object>? TestSplitStringArray(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBAS1OEcAReHBFRQwD5LitcWjbKHAIaWg3BwBA
    /// INITSLOT 0201 [64 datoshi]
    /// PUSHINT16 2D4E [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 E4B8AD '???' [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitUnicodeCharArray")]
    public abstract IList<object>? TestSplitUnicodeCharArray(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBAekAEXhwRUVo2yhwCAwCw6loNwcAQA==
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHINT16 E900 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// PUSHDATA1 C3A9 '??' [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitUnicodeRemoveEmpty")]
    public abstract IList<object>? TestSplitUnicodeRemoveEmpty(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBAS1OEHhwRUVo2yhwCQwD5LitaDcHAEA=
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHINT16 2D4E [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSHDATA1 E4B8AD '???' [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitUnicodeThreeByte")]
    public abstract IList<object>? TestSplitUnicodeThreeByte(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBAekAEHhwRUVo2yhwCQwCw6loNwcAQA==
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHINT16 E900 [1 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSHDATA1 C3A9 '??' [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSplitUnicodeTwoByte")]
    public abstract IList<object>? TestSplitUnicodeTwoByte(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKFS4FRQlAFY3bKAwFd29ybGSXQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH5 [1 datoshi]
    /// JMPGE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH5 [1 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// PUSHDATA1 776F726C64 'world' [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStartsWith")]
    public abstract bool? TestStartsWith(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKEi4FRQlAEo3bKAwCYWKXQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH2 [1 datoshi]
    /// JMPGE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH2 [1 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// PUSHDATA1 6162 'ab' [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStartsWith2")]
    public abstract bool? TestStartsWith2(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKADIuBUUJQAAyjdsoDDJ4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eJdA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSHINT8 32 [1 datoshi]
    /// JMPGE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSHINT8 32 [1 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// PUSHDATA1 7878787878787878787878787878787878787878787878787878787878787878787878787878787878787878787878787878 'xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx' [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStartsWith50")]
    public abstract bool? TestStartsWith50(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKEy4FRQlAE43bKAwDYQBil0A=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH3 [1 datoshi]
    /// JMPGE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH3 [1 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// PUSHDATA1 610062 [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStartsWithEmbeddedNull")]
    public abstract bool? TestStartsWithEmbeddedNull(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKJAVFCUAQzgAvs0A=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2F [1 datoshi]
    /// NUMEQUAL [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStartsWithOneByte")]
    public abstract bool? TestStartsWithOneByte(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXhLykvKSy4HRUVFCUCN2yiXQA==
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// OVER [2 datoshi]
    /// SIZE [4 datoshi]
    /// OVER [2 datoshi]
    /// SIZE [4 datoshi]
    /// OVER [2 datoshi]
    /// JMPGE 07 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStartsWithPrefix")]
    public abstract bool? TestStartsWithPrefix(string? str, string? prefix);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeErKEy4FRQlAE43bKAwDw6l4l0A=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH3 [1 datoshi]
    /// JMPGE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH3 [1 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// PUSHDATA1 C3A978 '??x' [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStartsWithUtf8")]
    public abstract bool? TestStartsWithUtf8(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIADANuZW8RwHAMCSBjb21waWxlchHAcWhKaRDOStgmBUUMAEsQzlCLEFDQRWhKShDODAEKixBQ0EUMABHAcWlKDAdwcmV2aWV3SxDOUIsQUNBFaEppEM5K2CYFRQwASxDOUIsQUNBFaBDO2yhA
    /// INITSLOT 0200 [64 datoshi]
    /// PUSHDATA1 6E656F 'neo' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHDATA1 20636F6D70696C6572 [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 0A '\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 70726576696577 'preview' [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringBuilderAppendBuilder")]
    public abstract string? TestStringBuilderAppendBuilder();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBDAZzdGFydDoRwHBoSkoQzgwGSGVsbG8KixBQ0EVoSkoQzgwBCosQUNBFaEpKEM4MDEhlbGxvIFdvcmxkCosQUNBFaEpKEM4MBE5lbwqLEFDQRWhKShDODBRow6lsbG8g5L2g5aW9IAAgZW5kCosQUNBFaEp4StgmBUUMAEsQzlCLDAEKixBQ0EVoSgwASxDOUIsMAQqLEFDQRWgQztsoQA==
    /// INITSLOT 0101 [64 datoshi]
    /// PUSHDATA1 73746172743A 'start:' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 48656C6C6F0A 'Hello\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 0A '\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 48656C6C6F20576F726C640A [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 4E656F0A 'Neo\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 68C3A96C6C6F20E4BDA0E5A5BD200020656E640A [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 0A '\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 0A '\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringBuilderAppendLineConstants")]
    public abstract string? TestStringBuilderAppendLineConstants(string? dynamicValue);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEADAARwHBoSgwDbmVvSxDOUIsQUNBFaEoMASBLEM5QixBQ0EVoSgwIY29tcGlsZXJLEM5QixBQ0EVoSkoQzgwBCosQUNBFaEpKEM4MCHJ1bnRpbWUKixBQ0EVoEM7bKEA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 6E656F 'neo' [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 636F6D70696C6572 'compiler' [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 0A '\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 72756E74696D650A 'runtime\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringBuilderBasic")]
    public abstract string? TestStringBuilderBasic();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEADAZwcmVmaXgRwHBoShAMANBFaEpKEM4MBG5lbwqLEFDQRWhKDAljb250cmFjdHNLEM5QixBQ0EVoEM7bKEA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHDATA1 707265666978 'prefix' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHDATA1 6E656F0A 'neo\n' [8 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 636F6E747261637473 'contracts' [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringBuilderClear")]
    public abstract string? TestStringBuilderClear();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIADANuZW8RwHBoSgwBIEsQzlCLEFDQRWhKDAJ2bUsQzlCLEFDQRQwAEcBxaUoMASBLEM5QixBQ0EVpSgwHdG9vbGluZ0sQzlCLEFDQRWhKaRDOStgmBUUMAEsQzlCLEFDQRWgQzspA
    /// INITSLOT 0200 [64 datoshi]
    /// PUSHDATA1 6E656F 'neo' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 766D 'vm' [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 20 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 746F6F6C696E67 'tooling' [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SIZE [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringBuilderLength")]
    public abstract BigInteger? TestStringBuilderLength();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIADAJoaRHAcAwFaGVsbG8RE0tLnhNNRUWMEcBxaBDO2yhK2CYFRQwAaRDO2yhK2CYERUCL2yhA
    /// INITSLOT 0200 [64 datoshi]
    /// PUSHDATA1 6869 'hi' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHDATA1 68656C6C6F 'hello' [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// PUSH3 [1 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// ADD [8 datoshi]
    /// PUSH3 [1 datoshi]
    /// PICK [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// SUBSTR [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// DROP [2 datoshi]
    /// RET [0 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringBuilderNamedArguments")]
    public abstract string? TestStringBuilderNamedArguments();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEDeErYJgVFDAB5eksQMA5KEDAKS0ueE03KMiNFRUUMG0FyZ3VtZW50T3V0T2ZSYW5nZUV4Y2VwdGlvbjqMEcBwaEoMASFLEM5QixBQ0EVoEM7bKEA=
    /// INITSLOT 0103 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLT 0E [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLT 0A [2 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// ADD [8 datoshi]
    /// PUSH3 [1 datoshi]
    /// PICK [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMPLE 23 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 417267756D656E744F75744F6652616E6765457863657074696F6E 'ArgumentOutOfRangeException' [8 datoshi]
    /// THROW [512 datoshi]
    /// SUBSTR [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHDATA1 21 '!' [8 datoshi]
    /// OVER [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringBuilderRange")]
    public abstract string? TestStringBuilderRange(string? value, BigInteger? startIndex, BigInteger? length);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwICeAB/Mkp4Af8HMjR4AgDYAAACAOAAALskH3gAP5EgqHgWqQA/kRionngcqR+RngLggID/niIhDAPvv70iGngAP5EYqHgWqZ4BwICeIgp4SiQGRQwBAHF5cGgQLhMMDk5lZ2F0aXZlIGNvdW50OgwAaBAyCWmLaJ1wIvfbKEA=
    /// INITSLOT 0202 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 34 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 1F [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 21 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 1A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// JMP 0A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 06 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPGE 13 [2 datoshi]
    /// PUSHDATA1 4E6567617469766520636F756E74 [8 datoshi]
    /// THROW [512 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLE 09 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// CAT [2048 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP F7 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testStringCharCount")]
    public abstract string? TestStringCharCount(BigInteger? c, BigInteger? length);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEADAgwMTIzNDU2N3BoF45Bz+dHlmgRFBJNRYxBz+dHlkA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHDATA1 3031323334353637 '01234567' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH7 [1 datoshi]
    /// RIGHT [2048 datoshi]
    /// SYSCALL CFE74796 'System.Runtime.Log' [32768 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PUSH4 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// DROP [2 datoshi]
    /// SUBSTR [2048 datoshi]
    /// SYSCALL CFE74796 'System.Runtime.Log' [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSubstring")]
    public abstract void TestSubstring();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwECQ3B4eUoQMAlLyktLMhlFRUVDaDIFRSL7DApzdGFydEluZGV4OlCfjtsoQA==
    /// INITSLOT 0102 [64 datoshi]
    /// DEPTH [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLT 09 [2 datoshi]
    /// OVER [2 datoshi]
    /// SIZE [4 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// JMPLE 19 [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DROP [2 datoshi]
    /// DEPTH [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// JMP FB [2 datoshi]
    /// PUSHDATA1 7374617274496E646578 'startIndex' [8 datoshi]
    /// THROW [512 datoshi]
    /// SWAP [2 datoshi]
    /// SUB [8 datoshi]
    /// RIGHT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testSubstringToEnd")]
    public abstract string? TestSubstringToEnd(string? s, BigInteger? startIndex);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBeErKSnCNEHFpaC4bSmnOAEEAW7smDEpKac4AIJ5pUNBpnHEi5dsoQA==
    /// INITSLOT 0201 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// DUP [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LEFT [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPGE 1B [2 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 41 [1 datoshi]
    /// PUSHINT8 5B [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIFNOT 0C [2 datoshi]
    /// DUP [2 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 20 [1 datoshi]
    /// ADD [8 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// LDLOC1 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP E5 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testToLower")]
    public abstract string? TestToLower(string? s);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABDAAQSnjKLjR4S85KAGEAe7skH0oQMghKAYAAMA5FeEsRjFFQi1CcItxRUItQnCLVACCfUVCLUJwiy0XbKEA=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// PUSH0 [1 datoshi]
    /// DUP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMPGE 34 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// OVER [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// DUP [2 datoshi]
    /// PUSHINT8 61 [1 datoshi]
    /// PUSHINT8 7B [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 1F [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLE 08 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSHINT16 8000 [1 datoshi]
    /// JMPLT 0E [2 datoshi]
    /// DROP [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// OVER [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// SUBSTR [2048 datoshi]
    /// ROT [2 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// SWAP [2 datoshi]
    /// INC [4 datoshi]
    /// JMP DC [2 datoshi]
    /// ROT [2 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// SWAP [2 datoshi]
    /// INC [4 datoshi]
    /// JMP D5 [2 datoshi]
    /// PUSHINT8 20 [1 datoshi]
    /// SUB [8 datoshi]
    /// ROT [2 datoshi]
    /// SWAP [2 datoshi]
    /// CAT [2048 datoshi]
    /// SWAP [2 datoshi]
    /// INC [4 datoshi]
    /// JMP CB [2 datoshi]
    /// DROP [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testToUpper")]
    public abstract string? TestToUpper(string? s);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeErKcBBKaC4XeEvOAwA+AAABAAAAUKkRkSYFnCLpaJ1LSy4WeEvOAwA+AAABAAAAUKkRkSYEIulLn5yM2yhA
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPGE 17 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// OVER [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT64 003E000001000000 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SHR [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// AND [8 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// INC [4 datoshi]
    /// JMP E9 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DEC [4 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// JMPGE 16 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// OVER [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT64 003E000001000000 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SHR [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// AND [8 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// JMP E9 [2 datoshi]
    /// OVER [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrim")]
    public abstract string? TestTrim(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMBeMpyEHBqnXFoai4OeGjOACoqB2iccCLyaWgyDnhpzgAqKgdpnXEi8nhoaWifnIzbKEA=
    /// INITSLOT 0301 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// JMPGE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimArray")]
    public abstract string? TestTrimArray(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwQBDALDqXJ4ynMQcGudcWgSnmssGXhozmoQzioReGiczmoRzioIaBKecCLlaRKfnGgwH3hpEp+czmoQzioUeGkSn5yczmoRzioIaRKfcSLeeGhpaJ+cjNsoQA==
    /// INITSLOT 0401 [64 datoshi]
    /// PUSHDATA1 C3A9 '??' [8 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC3 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// LDLOC3 [2 datoshi]
    /// JMPGT 19 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 11 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP E5 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLT 1F [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 14 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// SUB [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP DE [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimArrayNonAscii")]
    public abstract string? TestTrimArrayNonAscii(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwUCeQB/Mk55Af8HMjZ5AgDYAAACAOAAALskIXkAP5EgqHkWqQA/kRionnkcqR+RngLggID/ntsoIicMA++/vSIgeQA/kRioeRapngHAgJ7bKCIOeUokCEUMAQAiBNsoc2vKcHjKdBBxbJ1yaWiebCwreGnOaxDOKiNoETIZeGmczmsRzioWaBIyDHhpEp7OaxLOKghpaJ5xItNqaJ+caTA0eGpon5zOaxDOKiloETIfeGpon5yczmsRzioZaBIyD3hqaJ+cEp7OaxLOKghqaJ9yIsl4aWppn5yM2yhA
    /// INITSLOT 0502 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4E [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 36 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 21 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 27 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 20 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 0E [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 08 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// JMP 04 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC3 [2 datoshi]
    /// LDLOC3 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC4 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC4 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ADD [8 datoshi]
    /// LDLOC4 [2 datoshi]
    /// JMPGT 2B [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 23 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// JMPLE 19 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC3 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 16 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// JMPLE 0C [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC3 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ADD [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP D3 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// LDLOC1 [2 datoshi]
    /// JMPLT 34 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 29 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// JMPLE 1F [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC3 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 19 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// JMPLE 0F [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC3 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// STLOC2 [2 datoshi]
    /// JMP C9 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimChar")]
    public abstract string? TestTrimChar(string? s, BigInteger? trimChar);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMBeMpyEHBqnXFoai4OeGjOACoqB2iccCLyaWgyDnhpzgAqKgdpnXEi8nhoaWifnIzbKEA=
    /// INITSLOT 0301 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// JMPGE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimConst")]
    public abstract string? TestTrimConst(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeMqdcGgPMg54aM4AKioHaJ1wIvJoDygKeBBonIzbKEAMAEA=
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// DEC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPLE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPEQ 0A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimConstEnd")]
    public abstract string? TestTrimConstEnd(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBeMpxEHBoaS4OeGjOACoqB2iccCLyeGhpaJ+M2yhA
    /// INITSLOT 0201 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// JMPGE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimConstStart")]
    public abstract string? TestTrimConstStart(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeEpwSspKJhidaEvOAwA+AAABAAAAUKkRkSYEIuqcjdsoQA==
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 18 [2 datoshi]
    /// DEC [4 datoshi]
    /// LDLOC0 [2 datoshi]
    /// OVER [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT64 003E000001000000 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SHR [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// AND [8 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// JMP EA [2 datoshi]
    /// INC [4 datoshi]
    /// LEFT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimEnd")]
    public abstract string? TestTrimEnd(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeMqdcGgPMg54aM4AKioHaJ1wIvJoDygKeBBonIzbKEAMAEA=
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// DEC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPLE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DEC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPEQ 0A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimEndArray")]
    public abstract string? TestTrimEndArray(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBDAPkuK1xeMqdcGgTn5wQMCx4aBOfnM5pEM4qIXhoE5+cnM5pEc4qFXhoE5+cEp7OaRLOKghoE59wItFoDygKeBBonIzbKEAMAEA=
    /// INITSLOT 0201 [64 datoshi]
    /// PUSHDATA1 E4B8AD '???' [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// DEC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLT 2C [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 21 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 15 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// SUB [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP D1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPEQ 0A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimEndArrayNonAscii")]
    public abstract string? TestTrimEndArrayNonAscii(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMCeQB/Mk55Af8HMjZ5AgDYAAACAOAAALskIXkAP5EgqHkWqQA/kRionnkcqR+RngLggID/ntsoIicMA++/vSIgeQA/kRioeRapngHAgJ7bKCIOeUokCEUMAQAiBNsocmrKcHjKnXFpaJ+cEDA0eGlon5zOahDOKiloETIfeGlon5yczmoRzioZaBIyD3hpaJ+cEp7OahLOKghpaJ9xIslpDygKeBBpnIzbKEAMAEA=
    /// INITSLOT 0302 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4E [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 36 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 21 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 27 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 20 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 0E [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 08 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// JMP 04 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// DEC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PUSH0 [1 datoshi]
    /// JMPLT 34 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 29 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// JMPLE 1F [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 19 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// JMPLE 0F [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// INC [4 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP C9 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// JMPEQ 0A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LDLOC1 [2 datoshi]
    /// INC [4 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimEndChar")]
    public abstract string? TestTrimEndChar(string? str, BigInteger? trimChar);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeErKSnAmJRBLS84DAD4AAAEAAABQqRGRJgecSmgw60omCWhQn47bKEBFQA==
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// DUP [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMPIFNOT 25 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// OVER [2 datoshi]
    /// OVER [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT64 003E000001000000 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SHR [8 datoshi]
    /// PUSH1 [1 datoshi]
    /// AND [8 datoshi]
    /// JMPIFNOT 07 [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLT EB [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 09 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SWAP [2 datoshi]
    /// SUB [8 datoshi]
    /// RIGHT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// DROP [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimStart")]
    public abstract string? TestTrimStart(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBeMpxEHBoaS4OeGjOACoqB2iccCLyeGhpaJ+M2yhA
    /// INITSLOT 0201 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// JMPGE 0E [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 2A [1 datoshi]
    /// JMPNE 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP F2 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimStartArray")]
    public abstract string? TestTrimStartArray(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMBDAPkuK1xeMpyEHBoE55qLCN4aM5pEM4qG3honM5pEc4qEnhoEp7OaRLOKghoE55wItt4aGpon4zbKEA=
    /// INITSLOT 0301 [64 datoshi]
    /// PUSHDATA1 E4B8AD '???' [8 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// ADD [8 datoshi]
    /// LDLOC2 [2 datoshi]
    /// JMPGT 23 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 1B [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 12 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// ADD [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP DB [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimStartArrayNonAscii")]
    public abstract string? TestTrimStartArrayNonAscii(string? str);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwQCeQB/Mk55Af8HMjZ5AgDYAAACAOAAALskIXkAP5EgqHkWqQA/kRionnkcqR+RngLggID/ntsoIicMA++/vSIgeQA/kRioeRapngHAgJ7bKCIOeUokCEUMAQAiBNsocmrKcXjKcxBwaGmeaywreGjOahDOKiNpETIZeGiczmoRzioWaRIyDHhoEp7OahLOKghoaZ5wItN4aGton4zbKEA=
    /// INITSLOT 0402 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 7F [1 datoshi]
    /// JMPLE 4E [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT16 FF07 [1 datoshi]
    /// JMPLE 36 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT32 00D80000 [1 datoshi]
    /// PUSHINT32 00E00000 [1 datoshi]
    /// WITHIN [8 datoshi]
    /// JMPIF 21 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH16 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// ADD [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// SHR [8 datoshi]
    /// PUSH15 [1 datoshi]
    /// AND [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT32 E08080FF [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 27 [2 datoshi]
    /// PUSHDATA1 EFBFBD '???' [8 datoshi]
    /// JMP 20 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSHINT8 3F [1 datoshi]
    /// AND [8 datoshi]
    /// PUSH8 [1 datoshi]
    /// SHL [8 datoshi]
    /// LDARG1 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// SHR [8 datoshi]
    /// ADD [8 datoshi]
    /// PUSHINT16 C080 [1 datoshi]
    /// ADD [8 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// JMP 0E [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIF 08 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 00 [8 datoshi]
    /// JMP 04 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// ADD [8 datoshi]
    /// LDLOC3 [2 datoshi]
    /// JMPGT 2B [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 23 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// JMPLE 19 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 16 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// JMPLE 0C [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// JMPNE 08 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// ADD [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP D3 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC3 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SUB [8 datoshi]
    /// SUBSTR [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTrimStartChar")]
    public abstract string? TestTrimStartChar(string? str, BigInteger? trimChar);

    #endregion
}
