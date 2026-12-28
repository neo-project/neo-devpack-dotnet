using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_Lambda(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_Lambda"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""checkZero"",""parameters"":[{""name"":""i"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":0,""safe"":false},{""name"":""checkZero2"",""parameters"":[{""name"":""num"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":11,""safe"":false},{""name"":""checkZero3"",""parameters"":[{""name"":""num"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":30,""safe"":false},{""name"":""checkPositiveOdd"",""parameters"":[{""name"":""i"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":53,""safe"":false},{""name"":""invokeSum"",""parameters"":[{""name"":""a"",""type"":""Integer""},{""name"":""b"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":64,""safe"":false},{""name"":""invokeSum2"",""parameters"":[{""name"":""a"",""type"":""Integer""},{""name"":""b"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":78,""safe"":false},{""name"":""fibo"",""parameters"":[{""name"":""c"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":119,""safe"":false},{""name"":""changeName"",""parameters"":[{""name"":""name"",""type"":""String""}],""returntype"":""String"",""offset"":189,""safe"":false},{""name"":""changeName2"",""parameters"":[{""name"":""name"",""type"":""String""}],""returntype"":""String"",""offset"":214,""safe"":false},{""name"":""forEachVar"",""parameters"":[{""name"":""array"",""type"":""Array""}],""returntype"":""Array"",""offset"":244,""safe"":false},{""name"":""forVar"",""parameters"":[{""name"":""array"",""type"":""Array""}],""returntype"":""Array"",""offset"":307,""safe"":false},{""name"":""anyGreatThanZero"",""parameters"":[{""name"":""array"",""type"":""Array""}],""returntype"":""Boolean"",""offset"":366,""safe"":false},{""name"":""anyGreatThan"",""parameters"":[{""name"":""array"",""type"":""Array""},{""name"":""target"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":415,""safe"":false},{""name"":""whereGreaterThanZero"",""parameters"":[{""name"":""array"",""type"":""Array""}],""returntype"":""Array"",""offset"":438,""safe"":false},{""name"":""testLambdaDefault"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":473,""safe"":false},{""name"":""testLambdaNotDefault"",""parameters"":[{""name"":""a"",""type"":""Integer""},{""name"":""b"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":498,""safe"":false},{""name"":""testLambdaInModifier"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":523,""safe"":false},{""name"":""testLambdaScopedInModifier"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":541,""safe"":false},{""name"":""testLambdaRefReadonlyModifier"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":559,""safe"":false},{""name"":""expressionVoidAssignment"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":578,""safe"":false},{""name"":""expressionVoidParenthesized"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":591,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":623,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.6"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP1SA1cAAXgKdAIAADZAVwABeAppAgAANANAVwACeXg2QFcAARBnCngKCAAAADTtQFcAAXhfCrNAVwABeApHAgAANkBXAQIKTQIAAHB5eGg2QFcAAhFnDXl4NANAVwACeHmeSsoUMgc10QIAAF8NnkrKFDIHNcQCAABAVwABC2EKCgAAAGF4WTZAVwEBeBK1JgR4QFlweJ1KyhQyBzWcAgAAaDZZcHgSn0rKFDIHNYsCAABoNp5KyhQyBzV+AgAAQFcAAXhkXErYJgVFDAAMBCAhISGL2yhkXEBXAAF4YjQFRVpAWkrYJgVFDAAMBCAhISGL2yhiWkBXBAHCcXhKcspzEHAiEWpozmcOaQooAAAAz2iccGhrMO/CcmlKc8pwEHEiDGtpzmpQNs9pnHFpaDD0akBfDkBXBAHCcRBwIhF4aM5nD2kKKQAAAM9onHBoeMow7sJwaUpyynMQcSIMamnOaFA2z2mccWlrMPRoQF8PQFcAAQonAAAAeDQDQFcDAnhKccpyEHAiDmloznk2JgQIQGiccGhqMPIJQFcAAXgQt0BXAAJ5ZxAKCQAAAHg0z0BXAAF4XxC3QFcFAcJyeEpzynQQcCIRa2jOcWkQtyYFamnPaJxwaGww72pAVwABEXg0A0BXAAJ4eZ5KyhQyBzVJAQAAQFcAAnl4NANAVwACeHmeSsoUMgc1MAEAAEBXAQFYcAtleEpgNYwAAABoYEBXAQFYcAtleEpgNasAAABoYEBXAQFbcAtnEXhKYzXJAAAAaGNAVwABeGcHAGNnB18HQFcAARBnCBJ4NAVfCEBXAAJ4eZ5KyhQyBzXOAAAAZwhAVhIQZwkQZwlAVwABeF8Js0BXAAF4ELckBAlAeBGREbNAVwACeHmeSsoUMgc1mgAAAEBXAQFdcGjYJB9oEM5K2SAmBEVYEUpoyi4MUGgSTc7OUJwi80UiA1gUnkrKFDIENGZAVwEBXXBo2CQfaBDOStkgJgRFWBFKaMouDFBoEk3OzlCcIvNFIgNYFZ5KyhQyBDQ1QFcBAV8RcGjYJB9oEM5K2SAmBEVbEUpoyi4MUGgSTc7OUJwi80UiA1sWnkrKFDIENANAA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0BGeGLk").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeWcQCgkAAAB4NM9A
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// STSFLD 10 [2 datoshi]
    /// PUSHA 09000000 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL CF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("anyGreatThan")]
    public abstract bool? AnyGreatThan(IList<object>? array, BigInteger? target);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABCicAAAB4NANA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHA 27000000 [4 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 03 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("anyGreatThanZero")]
    public abstract bool? AnyGreatThanZero(IList<object>? array);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeGRcStgmBUUMAAwEICEhIYvbKGRcQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STSFLD4 [2 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// DUP [2 datoshi]
    /// ISNULL [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// DROP [2 datoshi]
    /// PUSHDATA1 [8 datoshi]
    /// PUSHDATA1 20212121 [8 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// STSFLD4 [2 datoshi]
    /// LDSFLD4 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("changeName")]
    public abstract string? ChangeName(string? name);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeGI0BUVaQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STSFLD2 [2 datoshi]
    /// CALL 05 [512 datoshi]
    /// DROP [2 datoshi]
    /// LDSFLD2 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("changeName2")]
    public abstract string? ChangeName2(string? name);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeApHAgAANkA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHA 47020000 [4 datoshi]
    /// CALLA [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("checkPositiveOdd")]
    public abstract bool? CheckPositiveOdd(BigInteger? i);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeAp0AgAANkA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHA 74020000 [4 datoshi]
    /// CALLA [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("checkZero")]
    public abstract bool? CheckZero(BigInteger? i);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeAppAgAANANA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHA 69020000 [4 datoshi]
    /// CALL 03 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("checkZero2")]
    public abstract bool? CheckZero2(BigInteger? num);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABEGcKeAoIAAAANO1A
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// STSFLD 0A [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHA 08000000 [4 datoshi]
    /// CALL ED [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("checkZero3")]
    public abstract bool? CheckZero3(BigInteger? num);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeGcHAGNnB18HQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STSFLD 07 [2 datoshi]
    /// PUSHINT8 63 [1 datoshi]
    /// STSFLD 07 [2 datoshi]
    /// LDSFLD 07 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("expressionVoidAssignment")]
    public abstract BigInteger? ExpressionVoidAssignment(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABEGcIEng0BV8IQA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// STSFLD 08 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 05 [512 datoshi]
    /// LDSFLD 08 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("expressionVoidParenthesized")]
    public abstract BigInteger? ExpressionVoidParenthesized(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABC2EKCgAAAGF4WTZA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD1 [2 datoshi]
    /// PUSHA 0A000000 [4 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// CALLA [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("fibo")]
    public abstract BigInteger? Fibo(BigInteger? c);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwQBwnF4SnLKcxBwIhFqaM5nDmkKKAAAAM9onHBoazDvwnJpSnPKcBBxIgxrac5qUDbPaZxxaWgw9GpA
    /// INITSLOT 0401 [64 datoshi]
    /// NEWARRAY0 [16 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STLOC2 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP 11 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// STSFLD 0E [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSHA 28000000 [4 datoshi]
    /// APPEND [8192 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC3 [2 datoshi]
    /// JMPLT EF [2 datoshi]
    /// NEWARRAY0 [16 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DUP [2 datoshi]
    /// STLOC3 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP 0C [2 datoshi]
    /// LDLOC3 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC2 [2 datoshi]
    /// SWAP [2 datoshi]
    /// CALLA [512 datoshi]
    /// APPEND [8192 datoshi]
    /// LDLOC1 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// JMPLT F4 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("forEachVar")]
    public abstract IList<object>? ForEachVar(IList<object>? array);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwQBwnEQcCIReGjOZw9pCikAAADPaJxwaHjKMO7CcGlKcspzEHEiDGppzmhQNs9pnHFpazD0aEA=
    /// INITSLOT 0401 [64 datoshi]
    /// NEWARRAY0 [16 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP 11 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// STSFLD 0F [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSHA 29000000 [4 datoshi]
    /// APPEND [8192 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMPLT EE [2 datoshi]
    /// NEWARRAY0 [16 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// DUP [2 datoshi]
    /// STLOC2 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC3 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMP 0C [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SWAP [2 datoshi]
    /// CALLA [512 datoshi]
    /// APPEND [8192 datoshi]
    /// LDLOC1 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// LDLOC3 [2 datoshi]
    /// JMPLT F4 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("forVar")]
    public abstract IList<object>? ForVar(IList<object>? array);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwECCk0CAABweXhoNkA=
    /// INITSLOT 0102 [64 datoshi]
    /// PUSHA 4D020000 [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALLA [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("invokeSum")]
    public abstract BigInteger? InvokeSum(BigInteger? a, BigInteger? b);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACEWcNeXg0A0A=
    /// INITSLOT 0002 [64 datoshi]
    /// PUSH1 [1 datoshi]
    /// STSFLD 0D [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 03 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("invokeSum2")]
    public abstract BigInteger? InvokeSum2(BigInteger? a, BigInteger? b);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABEXg0A0A=
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH1 [1 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 03 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLambdaDefault")]
    public abstract BigInteger? TestLambdaDefault(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBWHALZXhKYDWMAAAAaGBA
    /// INITSLOT 0101 [64 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD5 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// CALL_L 8C000000 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLambdaInModifier")]
    public abstract BigInteger? TestLambdaInModifier(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg0A0A=
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 03 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLambdaNotDefault")]
    public abstract BigInteger? TestLambdaNotDefault(BigInteger? a, BigInteger? b);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBW3ALZxF4SmM1yQAAAGhjQA==
    /// INITSLOT 0101 [64 datoshi]
    /// LDSFLD3 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD 11 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD3 [2 datoshi]
    /// CALL_L C9000000 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STSFLD3 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLambdaRefReadonlyModifier")]
    public abstract BigInteger? TestLambdaRefReadonlyModifier(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBWHALZXhKYDWrAAAAaGBA
    /// INITSLOT 0101 [64 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STSFLD5 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// CALL_L AB000000 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STSFLD0 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testLambdaScopedInModifier")]
    public abstract BigInteger? TestLambdaScopedInModifier(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwUBwnJ4SnPKdBBwIhFraM5xaRC3JgVqac9onHBobDDvakA=
    /// INITSLOT 0501 [64 datoshi]
    /// NEWARRAY0 [16 datoshi]
    /// STLOC2 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// DUP [2 datoshi]
    /// STLOC3 [2 datoshi]
    /// SIZE [4 datoshi]
    /// STLOC4 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMP 11 [2 datoshi]
    /// LDLOC3 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PICKITEM [64 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// GT [8 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// APPEND [8192 datoshi]
    /// LDLOC0 [2 datoshi]
    /// INC [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// LDLOC4 [2 datoshi]
    /// JMPLT EF [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("whereGreaterThanZero")]
    public abstract IList<object>? WhereGreaterThanZero(IList<object>? array);

    #endregion
}
