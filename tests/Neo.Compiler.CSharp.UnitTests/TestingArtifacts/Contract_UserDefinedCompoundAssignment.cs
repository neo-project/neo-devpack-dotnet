using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_UserDefinedCompoundAssignment(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_UserDefinedCompoundAssignment"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""structLocalTarget"",""parameters"":[],""returntype"":""Integer"",""offset"":0,""safe"":false},{""name"":""structStaticFieldTarget"",""parameters"":[],""returntype"":""Integer"",""offset"":94,""safe"":false},{""name"":""structArrayElementTarget"",""parameters"":[],""returntype"":""Integer"",""offset"":110,""safe"":false},{""name"":""structMemberAccessTarget"",""parameters"":[],""returntype"":""Integer"",""offset"":172,""safe"":false},{""name"":""classLocalTarget"",""parameters"":[],""returntype"":""Integer"",""offset"":216,""safe"":false},{""name"":""classParameterTarget"",""parameters"":[],""returntype"":""Integer"",""offset"":285,""safe"":false},{""name"":""receiverEvaluatedBeforeArgument"",""parameters"":[],""returntype"":""Integer"",""offset"":305,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":331,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP14AVcBABARvxJLNDRwFWg0OGhKEM6dSsoUMgc1QgEAAE4QUNBFaEoQzhKgSsoUMgc1LQEAAE4QUNBFaBDOQFcAAnl4EFHQQFcAAnhKEM55nkrKFDIHNQgBAABOEFDQRUAQEb8TSzTZYBRYNN1YEM5AVwEAEBG/Gks0xhARvxFLNL9QEsBwFWgQzjS+aBDOEM4AZKBKyhQyBzXFAAAAaBHOEM6eSsoUMgc1tQAAAEBXAQAQEb8RwBARvwAUSzSCS3BKEM4Rv0ZoEFHQcBJoEM41eP///2gQzhDOQFcBABARwAAeSzQdcBhoNCFoShDOE59KyhQyBDRoThBQ0EVoEM5AVwACeXgQUdBAVwACeEoQznmeSsoUMgQ0Rk4QUNBFQFcBABARwAAySzTYcBJoNNxoEM5AEBHAAChLNMdhWRARwBBLNL5hFVA0wlkQzkBWAhARv2AQEcAAKEs0p2FAA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0DhxdiJ").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAEBHAAB5LNB1wGGg0IWhKEM4Tn0rKFDIENGhOEFDQRWgQzkA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHINT8 1E [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL 1D [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH8 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 21 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH3 [1 datoshi]
    /// SUB [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 04 [2 datoshi]
    /// CALL 68 [512 datoshi]
    /// TUCK [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("classLocalTarget")]
    public abstract BigInteger? ClassLocalTarget();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAEBHAADJLNNhwEmg03GgQzkA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHINT8 32 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL D8 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL DC [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("classParameterTarget")]
    public abstract BigInteger? ClassParameterTarget();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: EBHAAChLNMdhWRARwBBLNL5hFVA0wlkQzkA=
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSHINT8 28 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL C7 [512 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL BE [512 datoshi]
    /// STSFLD1 [2 datoshi]
    /// PUSH5 [1 datoshi]
    /// SWAP [2 datoshi]
    /// CALL C2 [512 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("receiverEvaluatedBeforeArgument")]
    public abstract BigInteger? ReceiverEvaluatedBeforeArgument();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAEBG/Gks0xhARvxFLNL9QEsBwFWgQzjS+aBDOEM4AZKBKyhQyBzXFAAAAaBHOEM6eSsoUMgc1tQAAAEA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACKSTRUCT [2048 datoshi]
    /// PUSH10 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL C6 [512 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACKSTRUCT [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL BF [512 datoshi]
    /// SWAP [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// PACK [2048 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH5 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CALL BE [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSHINT8 64 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L C5000000 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH1 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L B5000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("structArrayElementTarget")]
    public abstract BigInteger? StructArrayElementTarget();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAEBG/Eks0NHAVaDQ4aEoQzp1KyhQyBzVCAQAAThBQ0EVoShDOEqBKyhQyBzUtAQAAThBQ0EVoEM5A
    /// INITSLOT 0100 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACKSTRUCT [2048 datoshi]
    /// PUSH2 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL 34 [512 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH5 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// CALL 38 [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// DEC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 42010000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH2 [1 datoshi]
    /// MUL [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 2D010000 [512 datoshi]
    /// TUCK [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// SWAP [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// DROP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("structLocalTarget")]
    public abstract BigInteger? StructLocalTarget();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwEAEBG/EcAQEb8AFEs0gktwShDOEb9GaBBR0HASaBDONXj///9oEM4QzkA=
    /// INITSLOT 0100 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACKSTRUCT [2048 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACK [2048 datoshi]
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACKSTRUCT [2048 datoshi]
    /// PUSHINT8 14 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL 82 [512 datoshi]
    /// OVER [2 datoshi]
    /// STLOC0 [2 datoshi]
    /// DUP [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACKSTRUCT [2048 datoshi]
    /// NIP [2 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// ROT [2 datoshi]
    /// SETITEM [8192 datoshi]
    /// STLOC0 [2 datoshi]
    /// PUSH2 [1 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// CALL_L 78FFFFFF [512 datoshi]
    /// LDLOC0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("structMemberAccessTarget")]
    public abstract BigInteger? StructMemberAccessTarget();

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: EBG/E0s02WAUWDTdWBDOQA==
    /// PUSH0 [1 datoshi]
    /// PUSH1 [1 datoshi]
    /// PACKSTRUCT [2048 datoshi]
    /// PUSH3 [1 datoshi]
    /// OVER [2 datoshi]
    /// CALL D9 [512 datoshi]
    /// STSFLD0 [2 datoshi]
    /// PUSH4 [1 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// CALL DD [512 datoshi]
    /// LDSFLD0 [2 datoshi]
    /// PUSH0 [1 datoshi]
    /// PICKITEM [64 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("structStaticFieldTarget")]
    public abstract BigInteger? StructStaticFieldTarget();

    #endregion
}
