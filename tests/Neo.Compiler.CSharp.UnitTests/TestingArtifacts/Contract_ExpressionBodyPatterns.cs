using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_ExpressionBodyPatterns(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_ExpressionBodyPatterns"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""ternary"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":0,""safe"":false},{""name"":""andChain"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Boolean"",""offset"":18,""safe"":false},{""name"":""orNot"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Boolean"",""offset"":38,""safe"":false},{""name"":""switchExpression"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":58,""safe"":false},{""name"":""recursiveDesignation"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Boolean"",""offset"":107,""safe"":false},{""name"":""lambda"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":137,""safe"":false},{""name"":""inlined"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":162,""safe"":false},{""name"":""members"",""parameters"":[],""returntype"":""Integer"",""offset"":193,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":288,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP1bAVcBAXjZKEomBHhwJgVoykAPQFcBAXjZKEomBHhwJAQJQGjKEbdAVwEBeNkoSiYEeHAkBAhAaMqxqkBXAwF42ShKJgR4cCYFaMpAeNkhSiYEeHEmBmkaoEB42SBKJgR4ciYJaiYEEUAQQA9AVwEBeNkoJAUJIgZ4yhGXSiYEeHAkBAlAaAwBQZdAVwABeDQDQFcBAXjZKEomBHhwJgVoykAPQFcBAXjZKEomBHhwJgZoyiIDDxKeSsoUMgc1gwAAAEBXAgBZAGSgSsoUMgQ0cQtxDANuZW9waNkoSiYEaHEmBmnKIgMPGqBKyhQyBDRRnkrKFDIENEkLcQwDbmVvcGjZKCQFCSIGaMoTl0omBGhxJgZpyiIDD55KyhQyBDQhQFYCVwIADANuZW9gWHBo2ShKJgRocSYGacoiAw9hQAP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9A/OTAhw==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeNkoSiYEeHAkBAlAaMoRt0A=
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH1 [1 datoshi]
    /// GT [8 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("andChain")]
    public abstract bool? AndChain(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeNkoSiYEeHAmBmjKIgMPEp5KyhQyBzWDAAAAQA==
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// PUSH2 [1 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 83000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("inlined")]
    public abstract BigInteger? Inlined(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDQDQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 03 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("lambda")]
    public abstract BigInteger? Lambda(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIAWQBkoErKFDIENHELcQwDbmVvcGjZKEomBGhxJgZpyiIDDxqgSsoUMgQ0UZ5KyhQyBDRJC3EMA25lb3Bo2SgkBQkiBmjKE5dKJgRocSYGacoiAw+eSsoUMgQ0IUA=
    /// INITSLOT 0200 [64 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 71 [512 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSHDATA1 6E656F 'neo' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// PUSH10 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 51 [512 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 49 [512 datoshi]
    /// PUSHNULL [1 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSHDATA1 6E656F 'neo' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 06 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH3 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 21 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("members")]
    public abstract BigInteger? Members();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeNkoSiYEeHAkBAhAaMqxqkA=
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// NZ [4 datoshi]
    /// NOT [4 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("orNot")]
    public abstract bool? OrNot(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeNkoJAUJIgZ4yhGXSiYEeHAkBAlAaAwBQZdA
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// JMPIF 05 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMP 06 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH1 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSHDATA1 41 'A' [8 datoshi]
    /// EQUAL [32 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("recursiveDesignation")]
    public abstract bool? RecursiveDesignation(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwMBeNkoSiYEeHAmBWjKQHjZIUomBHhxJgZpGqBAeNkgSiYEeHImCWomBBFAEEAPQA==
    /// INITSLOT 0301 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 21 'Integer' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// PUSH10 [1 datoshi]
    /// MUL [8 datoshi]
    /// RET [0 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 20 'Boolean' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC2 [2 datoshi]
    /// JMPIFNOT 09 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// RET [0 datoshi]
    /// PUSH0 [1 datoshi]
    /// RET [0 datoshi]
    /// PUSHM1 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("switchExpression")]
    public abstract BigInteger? SwitchExpression(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEBeNkoSiYEeHAmBWjKQA9A
    /// INITSLOT 0101 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// RET [0 datoshi]
    /// PUSHM1 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("ternary")]
    public abstract BigInteger? Ternary(object? o = null);

    #endregion
}
