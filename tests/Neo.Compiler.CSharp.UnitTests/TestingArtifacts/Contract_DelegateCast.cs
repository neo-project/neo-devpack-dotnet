using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_DelegateCast(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_DelegateCast"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""invokeCastLambda"",""parameters"":[{""name"":""o"",""type"":""Any""}],""returntype"":""Integer"",""offset"":17,""safe"":false},{""name"":""invokeCastLambdaInvoke"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":36,""safe"":false},{""name"":""storeCastLambda"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":52,""safe"":false},{""name"":""castTypedLambda"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":87,""safe"":false},{""name"":""castToCustomDelegate"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":107,""safe"":false},{""name"":""castCapturingLambda"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":128,""safe"":false},{""name"":""castAction"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":151,""safe"":false},{""name"":""storeCastMethodGroup"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":175,""safe"":false},{""name"":""invokeCastMethodGroup"",""parameters"":[{""name"":""a"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":185,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":195,""safe"":false}],""events"":[]},""permissions"":[],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAONXAAF4EqBKyhQyBzW7AAAAQFcAAXg0A0BXAAF42SgmBBFAEEBXAAF4nErKFDIHNZgAAABAVwABeDQRETQOnkrKFDIHNYMAAABAVwABeBOgSsoUMgQ0ckBXAAF4NANAVwABeJ1KyhQyBDReQFcAAXg0A0BXAAF4eKBKyhQyBDRJQFcAARdgeDQDQFcAAXhYnkrKFDIENDJAVwABEGF4NARZQFcAAXicSsoUMgQ0G2FAVwABeDVN////QFcAAXg1Q////0BWAkAD/////wAAAACRSgL///9/MgwDAAAAAAEAAACfQCZaFA8=").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABEGF4NARZQA==
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH0 [1 datoshi]
    /// STSFLD1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 04 [512 datoshi]
    /// LDSFLD1 [2 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("castAction")]
    public abstract BigInteger? CastAction(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABF2B4NANA
    /// INITSLOT 0001 [64 datoshi]
    /// PUSH7 [1 datoshi]
    /// STSFLD0 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 03 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("castCapturingLambda")]
    public abstract BigInteger? CastCapturingLambda(BigInteger? a);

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
    [DisplayName("castToCustomDelegate")]
    public abstract BigInteger? CastToCustomDelegate(BigInteger? a);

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
    [DisplayName("castTypedLambda")]
    public abstract BigInteger? CastTypedLambda(BigInteger? a);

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
    [DisplayName("invokeCastLambda")]
    public abstract BigInteger? InvokeCastLambda(object? o = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeJxKyhQyBzWYAAAAQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// INC [4 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 98000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("invokeCastLambdaInvoke")]
    public abstract BigInteger? InvokeCastLambdaInvoke(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDVD////QA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 43FFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("invokeCastMethodGroup")]
    public abstract BigInteger? InvokeCastMethodGroup(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDQRETQOnkrKFDIHNYMAAABA
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL 11 [512 datoshi]
    /// PUSH1 [1 datoshi]
    /// CALL 0E [512 datoshi]
    /// ADD [8 datoshi]
    /// DUP [2 datoshi]
    /// SIZE [4 datoshi]
    /// PUSH4 [1 datoshi]
    /// JMPLE 07 [2 datoshi]
    /// CALL_L 83000000 [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("storeCastLambda")]
    public abstract BigInteger? StoreCastLambda(BigInteger? a);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDVN////QA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALL_L 4DFFFFFF [512 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("storeCastMethodGroup")]
    public abstract BigInteger? StoreCastMethodGroup(BigInteger? a);

    #endregion
}
