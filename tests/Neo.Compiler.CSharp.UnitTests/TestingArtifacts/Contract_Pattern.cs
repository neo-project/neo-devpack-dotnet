using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_Pattern(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_Pattern"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""between"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":0,""safe"":false},{""name"":""between2"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":15,""safe"":false},{""name"":""between3"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":30,""safe"":false},{""name"":""testRecursivePattern"",""parameters"":[],""returntype"":""Boolean"",""offset"":68,""safe"":false},{""name"":""testRecursivePatternAllMatch"",""parameters"":[],""returntype"":""Boolean"",""offset"":97,""safe"":false},{""name"":""testRecursivePatternSecondMismatch"",""parameters"":[],""returntype"":""Boolean"",""offset"":146,""safe"":false},{""name"":""testRecursivePatternShortCircuitOnFirstMismatch"",""parameters"":[],""returntype"":""Boolean"",""offset"":181,""safe"":false},{""name"":""testRecursivePatternEmptyPropertyPatternForNull"",""parameters"":[],""returntype"":""Boolean"",""offset"":183,""safe"":false},{""name"":""testRecursivePatternEmptyPropertyPatternForValue"",""parameters"":[],""returntype"":""Boolean"",""offset"":185,""safe"":false},{""name"":""between4"",""parameters"":[{""name"":""value"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":198,""safe"":false},{""name"":""testNotPattern"",""parameters"":[{""name"":""x"",""type"":""Boolean""}],""returntype"":""Boolean"",""offset"":205,""safe"":false},{""name"":""classify"",""parameters"":[{""name"":""measurement"",""type"":""Integer""}],""returntype"":""String"",""offset"":212,""safe"":false},{""name"":""getCalendarSeason"",""parameters"":[{""name"":""month"",""type"":""Integer""}],""returntype"":""String"",""offset"":340,""safe"":false},{""name"":""testDeclarationPattern"",""parameters"":[],""returntype"":""Void"",""offset"":495,""safe"":false},{""name"":""testTypePattern"",""parameters"":[{""name"":""o1"",""type"":""Any""}],""returntype"":""Void"",""offset"":542,""safe"":false},{""name"":""testTypePattern2"",""parameters"":[{""name"":""t"",""type"":""Any""}],""returntype"":""Integer"",""offset"":563,""safe"":false}],""events"":[]},""permissions"":[{""contract"":""0xacce6fd80d44e1796aa0c2c625e9e4e0ce39efc0"",""methods"":[""itoa""]}],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHA7znO4OTpJcbCoGp54UQN2G/OrARpdG9hAQABBQAA/V4CVwABeBG3JAQJQHgAZLVAVwABeBG3JAQJQHgAZLVAVwABeBG3JAUJIgZ4ADK1JgQIQHgAMrgkBQkiBngAZLUmBAhACUAMFAAAAAAAAAAAAAAAAAAAAAAAAAAAsSQECEAJQFcBAAkJEsAJCBJNNBhwaBDOCJckBQkiB2gRzgmXJgQIQAlAVwADCHgQUdB6eBFR0EBXAQAJCRLACAgSTTTncGgQzgiXJAUJIgdoEc4JlyYECEAJQAlACUAJCRLACAgSTTTD2KpAVwABeBC2QFcAAXjYqkBXAAF4ANi1JgwMB1RvbyBsb3dAeADYuCQFCSIFeBC1JggMA0xvd0B4ELgkBQkiBXgatSYPDApBY2NlcHRhYmxlQHgauCQFCSIGeAAUtSYJDARIaWdoQHgAFLgmDQwIVG9vIGhpZ2hADBZObyBzd2l0Y2ggYXJtIG1hdGNoZWQuOlcAAXgTlyYFCCIFeBSXJgUIIgV4FZcmCwwGc3ByaW5nQHgWlyYFCCIFeBeXJgUIIgV4GJcmCwwGc3VtbWVyQHgZlyYFCCIFeBqXJgUIIgV4G5cmCwwGYXV0dW1uQHgclyYFCCIFeBGXJgUIIgV4EpcmCwwGd2ludGVyQAwSVW5leHBlY3RlZCBtb250aDogeDcAAIsMAS6L2yg6DA1IZWxsbywgV29ybGQhQc/nR5YME2dyZWV0aW5nMiBpcyBzdHJpbmdBz+dHlkBXAAF42TAmA0B42SgmA0B42SAm9kBXAAF42TAmBQgiBXjZKCYFCCIFeNkoJgQQQHjZICYEEUB42SEIKgQSQBVAWk9h+Q==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBG3JAQJQHgAZLVA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// GT [8 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// LT [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("between")]
    public abstract bool? Between(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBG3JAQJQHgAZLVA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// GT [8 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// LT [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("between2")]
    public abstract bool? Between2(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBG3JAUJIgZ4ADK1JgQIQHgAMrgkBQkiBngAZLUmBAhACUA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// GT [8 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 06 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 32 [1 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 32 [1 datoshi]
    /// GE [8 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 06 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("between3")]
    public abstract bool? Between3(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBC2QA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LE [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("between4")]
    public abstract bool? Between4(BigInteger? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeADYtSYMDAdUb28gbG93QHgA2LgkBQkiBXgQtSYIDANMb3dAeBC4JAUJIgV4GrUmDwwKQWNjZXB0YWJsZUB4GrgkBQkiBngAFLUmCQwESGlnaEB4ABS4Jg0MCFRvbyBoaWdoQAwWTm8gc3dpdGNoIGFybSBtYXRjaGVkLjo=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 D8 [1 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 0C [2 datoshi]
    /// PUSHDATA1 546F6F206C6F77 [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 D8 [1 datoshi]
    /// GE [8 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 08 [2 datoshi]
    /// PUSHDATA1 4C6F77 'Low' [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// GE [8 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH10 [1 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 0F [2 datoshi]
    /// PUSHDATA1 41636365707461626C65 'Acceptable' [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH10 [1 datoshi]
    /// GE [8 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 06 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 14 [1 datoshi]
    /// LT [8 datoshi]
    /// JMPIFNOT 09 [2 datoshi]
    /// PUSHDATA1 48696768 'High' [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSHINT8 14 [1 datoshi]
    /// GE [8 datoshi]
    /// JMPIFNOT 0D [2 datoshi]
    /// PUSHDATA1 546F6F2068696768 [8 datoshi]
    /// RET [0 datoshi]
    /// PUSHDATA1 4E6F207377697463682061726D206D6174636865642E [8 datoshi]
    /// THROW [512 datoshi]
    /// </remarks>
    [DisplayName("classify")]
    public abstract string? Classify(BigInteger? measurement);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeBOXJgUIIgV4FJcmBQgiBXgVlyYLDAZzcHJpbmdAeBaXJgUIIgV4F5cmBQgiBXgYlyYLDAZzdW1tZXJAeBmXJgUIIgV4GpcmBQgiBXgblyYLDAZhdXR1bW5AeByXJgUIIgV4EZcmBQgiBXgSlyYLDAZ3aW50ZXJADBJVbmV4cGVjdGVkIG1vbnRoOiB4NwAAiwwBLovbKDo=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH3 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH5 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 0B [2 datoshi]
    /// PUSHDATA1 737072696E67 'spring' [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH6 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH7 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH8 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 0B [2 datoshi]
    /// PUSHDATA1 73756D6D6572 'summer' [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH9 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH10 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH11 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 0B [2 datoshi]
    /// PUSHDATA1 617574756D6E 'autumn' [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH12 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 0B [2 datoshi]
    /// PUSHDATA1 77696E746572 'winter' [8 datoshi]
    /// RET [0 datoshi]
    /// PUSHDATA1 556E6578706563746564206D6F6E74683A20 [8 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0000 [32768 datoshi]
    /// CAT [2048 datoshi]
    /// PUSHDATA1 2E '.' [8 datoshi]
    /// CAT [2048 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// THROW [512 datoshi]
    /// </remarks>
    [DisplayName("getCalendarSeason")]
    public abstract string? GetCalendarSeason(BigInteger? month);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DA1IZWxsbywgV29ybGQhQc/nR5YME2dyZWV0aW5nMiBpcyBzdHJpbmdBz+dHlkA=
    /// PUSHDATA1 48656C6C6F2C20576F726C6421 [8 datoshi]
    /// SYSCALL CFE74796 'System.Runtime.Log' [32768 datoshi]
    /// PUSHDATA1 6772656574696E673220697320737472696E67 [8 datoshi]
    /// SYSCALL CFE74796 'System.Runtime.Log' [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testDeclarationPattern")]
    public abstract void TestDeclarationPattern();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeNiqQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISNULL [2 datoshi]
    /// NOT [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testNotPattern")]
    public abstract bool? TestNotPattern(bool? x);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: DBQAAAAAAAAAAAAAAAAAAAAAAAAAALEkBAhACUA=
    /// PUSHDATA1 0000000000000000000000000000000000000000 [8 datoshi]
    /// NZ [4 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRecursivePattern")]
    public abstract bool? TestRecursivePattern();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEACQkSwAkIEk00GHBoEM4IlyQFCSIHaBHOCZcmBAhACUA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSHT [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// CALL 18 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHT [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHF [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRecursivePatternAllMatch")]
    public abstract bool? TestRecursivePatternAllMatch();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: CUA=
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRecursivePatternEmptyPropertyPatternForNull")]
    public abstract bool? TestRecursivePatternEmptyPropertyPatternForNull();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: CQkSwAgIEk00w9iqQA==
    /// PUSHF [1 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHT [1 datoshi]
    /// PUSHT [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// CALL C3 [512 datoshi]
    /// ISNULL [2 datoshi]
    /// NOT [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRecursivePatternEmptyPropertyPatternForValue")]
    public abstract bool? TestRecursivePatternEmptyPropertyPatternForValue();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEACQkSwAgIEk0053BoEM4IlyQFCSIHaBHOCZcmBAhACUA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSHF [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHT [1 datoshi]
    /// PUSHT [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// PICK [2 datoshi]
    /// CALL E7 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHT [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHF [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRecursivePatternSecondMismatch")]
    public abstract bool? TestRecursivePatternSecondMismatch();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: CUA=
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testRecursivePatternShortCircuitOnFirstMismatch")]
    public abstract bool? TestRecursivePatternShortCircuitOnFirstMismatch();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeNkwJgNAeNkoJgNAeNkgJvZA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 30 'Buffer' [2 datoshi]
    /// JMPIFNOT 03 [2 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// JMPIFNOT 03 [2 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 20 'Boolean' [2 datoshi]
    /// JMPIFNOT F6 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTypePattern")]
    public abstract void TestTypePattern(object? o1 = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeNkwJgUIIgV42SgmBQgiBXjZKCYEEEB42SAmBBFAeNkhCCoEEkAVQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 30 'Buffer' [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 05 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 20 'Boolean' [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 21 'Integer' [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMPNE 04 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH5 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("testTypePattern2")]
    public abstract BigInteger? TestTypePattern2(object? t = null);

    #endregion
}
