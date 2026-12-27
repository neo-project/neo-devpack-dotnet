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

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_ExpressionBodyPatterns"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""ternary"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":57,""safe"":false},{""name"":""andChain"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Boolean"",""offset"":77,""safe"":false},{""name"":""orNot"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Boolean"",""offset"":99,""safe"":false},{""name"":""switchExpression"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":121,""safe"":false},{""name"":""recursiveDesignation"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Boolean"",""offset"":172,""safe"":false},{""name"":""lambda"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":204,""safe"":false},{""name"":""inlined"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":239,""safe"":false},{""name"":""members"",""parameters"":[],""returntype"":""Integer"",""offset"":318,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":469,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All""}}}");

    /// <summary>
    /// Optimization: "All"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP3zAVcCAAwDbmVvcGjZKEomBGhxJgVpykAPQFcCAAwDbmVvcGjZKCYNaMoTlyYHaHEIIgMJJgVpykAPQFcCAXhwaNkoSiYEaHEmBWnKQA9AVwIBeHBo2ShKJgRocSQECUBpyhG3QFcCAXhwaNkoSiYEaHEkBAhAacqxqkBXBAF4cGjZKEomBGhxJgVpykBo2SFKJgRociYGahqgQGjZIEomBGhzJglrJgQRQBBAD0BXAgF4cGjZKCYNaMoRlyYHaHEIIgMJJAQJQGkMAUGXQFcCAQoMAAAAcGhxeGk2QFcCAXhwaNkoSiYEaHEmBWnKQA9AVwMBeHBocWnZKEomBGlyJgZqyiIDDwwCYWJwaHFp2ShKJgRpciYGasoiAw+eSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfQFkAZKBKyhQyHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ81nf7//xqgSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfnkrKFDIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnzVr/v//nkrKFDIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0BWAlcCAAwDbmVvYFhwaNkoSiYEaHEmBmnKIgMPYUDQ7hpW").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBeHBo2ShKJgRocSQECUBpyhG3QA==
    /// INITSLOT 0201 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// LDLOC1 [2 datoshi]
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
    /// Script: VwMBeHBocWnZKEomBGlyJgZqyiIDDwwCYWJwaHFp2ShKJgRpciYGasoiAw+eSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfQA==
    /// INITSLOT 0301 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// STLOC2 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSHM1 [1 datoshi]
    /// PUSHDATA1 6162 'ab' [8 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// STLOC2 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// SIZE [4 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSHM1 [1 datoshi]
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
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("inlined")]
    public abstract BigInteger? Inlined(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBCgwAAABwaHF4aTZA
    /// INITSLOT 0201 [64 datoshi]
    /// PUSHA 0C000000 [4 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// CALLA [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("lambda")]
    public abstract BigInteger? Lambda(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: WQBkoErKFDIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnzWd/v//GqBKyhQyHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+eSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfNWv+//+eSsoUMh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfQA==
    /// LDSFLD1 [2 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// MUL [8 datoshi]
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
    /// CALL_L 9DFEFFFF [512 datoshi]
    /// PUSH10 [1 datoshi]
    /// MUL [8 datoshi]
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
    /// CALL_L 6BFEFFFF [512 datoshi]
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
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("members")]
    public abstract BigInteger? Members();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwIBeHBo2ShKJgRocSQECEBpyrGqQA==
    /// INITSLOT 0201 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// RET [0 datoshi]
    /// LDLOC1 [2 datoshi]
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
    /// Script: VwIBeHBo2SgmDWjKEZcmB2hxCCIDCSQECUBpDAFBl0A=
    /// INITSLOT 0201 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// JMPIFNOT 0D [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH1 [1 datoshi]
    /// EQUAL [32 datoshi]
    /// JMPIFNOT 07 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// PUSHT [1 datoshi]
    /// JMP 03 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// JMPIF 04 [2 datoshi]
    /// PUSHF [1 datoshi]
    /// RET [0 datoshi]
    /// LDLOC1 [2 datoshi]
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
    /// Script: VwQBeHBo2ShKJgRocSYFacpAaNkhSiYEaHImBmoaoEBo2SBKJgRocyYJayYEEUAQQA9A
    /// INITSLOT 0401 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SIZE [4 datoshi]
    /// RET [0 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 21 'Integer' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC2 [2 datoshi]
    /// JMPIFNOT 06 [2 datoshi]
    /// LDLOC2 [2 datoshi]
    /// PUSH10 [1 datoshi]
    /// MUL [8 datoshi]
    /// RET [0 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 20 'Boolean' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC3 [2 datoshi]
    /// JMPIFNOT 09 [2 datoshi]
    /// LDLOC3 [2 datoshi]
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
    /// Script: VwIBeHBo2ShKJgRocSYFacpAD0A=
    /// INITSLOT 0201 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// ISTYPE 28 'ByteString' [2 datoshi]
    /// DUP [2 datoshi]
    /// JMPIFNOT 04 [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// STLOC1 [2 datoshi]
    /// JMPIFNOT 05 [2 datoshi]
    /// LDLOC1 [2 datoshi]
    /// SIZE [4 datoshi]
    /// RET [0 datoshi]
    /// PUSHM1 [1 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("ternary")]
    public abstract BigInteger? Ternary(object? o = null);

    #endregion
}
