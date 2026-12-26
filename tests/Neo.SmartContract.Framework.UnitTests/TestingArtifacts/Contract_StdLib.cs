using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class Contract_StdLib(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""Contract_StdLib"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""base58CheckEncode"",""parameters"":[{""name"":""input"",""type"":""ByteArray""}],""returntype"":""String"",""offset"":0,""safe"":false},{""name"":""base58CheckDecode"",""parameters"":[{""name"":""input"",""type"":""String""}],""returntype"":""ByteArray"",""offset"":8,""safe"":false},{""name"":""base64Decode"",""parameters"":[{""name"":""input"",""type"":""String""}],""returntype"":""ByteArray"",""offset"":18,""safe"":false},{""name"":""base64Encode"",""parameters"":[{""name"":""input"",""type"":""ByteArray""}],""returntype"":""String"",""offset"":28,""safe"":false},{""name"":""base64UrlDecode"",""parameters"":[{""name"":""input"",""type"":""String""}],""returntype"":""ByteArray"",""offset"":38,""safe"":false},{""name"":""base64UrlEncode"",""parameters"":[{""name"":""input"",""type"":""ByteArray""}],""returntype"":""String"",""offset"":48,""safe"":false},{""name"":""base58Decode"",""parameters"":[{""name"":""input"",""type"":""String""}],""returntype"":""ByteArray"",""offset"":58,""safe"":false},{""name"":""base58Encode"",""parameters"":[{""name"":""input"",""type"":""ByteArray""}],""returntype"":""String"",""offset"":68,""safe"":false},{""name"":""atoi"",""parameters"":[{""name"":""value"",""type"":""String""},{""name"":""base"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":78,""safe"":false},{""name"":""itoa"",""parameters"":[{""name"":""value"",""type"":""Integer""},{""name"":""base"",""type"":""Integer""}],""returntype"":""String"",""offset"":87,""safe"":false},{""name"":""memoryCompare"",""parameters"":[{""name"":""str1"",""type"":""ByteArray""},{""name"":""str2"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":96,""safe"":false},{""name"":""memorySearch1"",""parameters"":[{""name"":""mem"",""type"":""ByteArray""},{""name"":""value"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":105,""safe"":false},{""name"":""memorySearch2"",""parameters"":[{""name"":""mem"",""type"":""ByteArray""},{""name"":""value"",""type"":""ByteArray""},{""name"":""start"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":114,""safe"":false},{""name"":""memorySearch3"",""parameters"":[{""name"":""mem"",""type"":""ByteArray""},{""name"":""value"",""type"":""ByteArray""},{""name"":""start"",""type"":""Integer""},{""name"":""backward"",""type"":""Boolean""}],""returntype"":""Integer"",""offset"":124,""safe"":false},{""name"":""stringSplit1"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""separator"",""type"":""String""}],""returntype"":""Array"",""offset"":135,""safe"":false},{""name"":""stringSplit2"",""parameters"":[{""name"":""str"",""type"":""String""},{""name"":""separator"",""type"":""String""},{""name"":""removeEmptyEntries"",""type"":""Boolean""}],""returntype"":""Array"",""offset"":144,""safe"":false},{""name"":""byteStringSplit"",""parameters"":[{""name"":""str"",""type"":""ByteArray""},{""name"":""separator"",""type"":""ByteArray""},{""name"":""removeEmptyEntries"",""type"":""Boolean""}],""returntype"":""Array"",""offset"":154,""safe"":false}],""events"":[]},""permissions"":[{""contract"":""0xacce6fd80d44e1796aa0c2c625e9e4e0ce39efc0"",""methods"":[""atoi"",""base58CheckDecode"",""base58CheckEncode"",""base58Decode"",""base58Encode"",""base64Decode"",""base64Encode"",""base64UrlDecode"",""base64UrlEncode"",""itoa"",""memoryCompare"",""memorySearch"",""stringSplit""]}],""trusts"":[],""extra"":{""Version"":""3.11.3"",""nef"":{""optimization"":""All, NeoIr""}}}");

    /// <summary>
    /// Optimization: "All, NeoIr"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM1Rlc3RpbmdFbmdpbmUAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABDA7znO4OTpJcbCoGp54UQN2G/OrBFiYXNlNThDaGVja0VuY29kZQEAAQXA7znO4OTpJcbCoGp54UQN2G/OrBFiYXNlNThDaGVja0RlY29kZQEAAQXA7znO4OTpJcbCoGp54UQN2G/OrAxiYXNlNjREZWNvZGUBAAEFwO85zuDk6SXGwqBqeeFEDdhvzqwMYmFzZTY0RW5jb2RlAQABBcDvOc7g5OklxsKgannhRA3Yb86sD2Jhc2U2NFVybERlY29kZQEAAQXA7znO4OTpJcbCoGp54UQN2G/OrA9iYXNlNjRVcmxFbmNvZGUBAAEFwO85zuDk6SXGwqBqeeFEDdhvzqwMYmFzZTU4RGVjb2RlAQABBcDvOc7g5OklxsKgannhRA3Yb86sDGJhc2U1OEVuY29kZQEAAQXA7znO4OTpJcbCoGp54UQN2G/OrARhdG9pAgABBcDvOc7g5OklxsKgannhRA3Yb86sBGl0b2ECAAEFwO85zuDk6SXGwqBqeeFEDdhvzqwNbWVtb3J5Q29tcGFyZQIAAQXA7znO4OTpJcbCoGp54UQN2G/OrAxtZW1vcnlTZWFyY2gCAAEFwO85zuDk6SXGwqBqeeFEDdhvzqwMbWVtb3J5U2VhcmNoAwABBcDvOc7g5OklxsKgannhRA3Yb86sDG1lbW9yeVNlYXJjaAQAAQXA7znO4OTpJcbCoGp54UQN2G/OrAtzdHJpbmdTcGxpdAIAAQXA7znO4OTpJcbCoGp54UQN2G/OrAtzdHJpbmdTcGxpdAMAAQUAAKRXAAF4NwAAQFcAAXg3AQDbMEBXAAF4NwIA2zBAVwABeNsoNwMAQFcAAXg3BADbMEBXAAF42yg3BQBAVwABeDcGANswQFcAAXjbKDcHAEBXAAJ5eDcIAEBXAAJ5eDcJAEBXAAJ5eDcKAEBXAAJ5eDcLAEBXAAN6eXg3DABAVwAEe3p5eDcNAEBXAAJ5eDcOAEBXAAN6eXg3DwBAVwADenl4Nw8AQAzEXqY=").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3CABA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0800 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("atoi")]
    public abstract BigInteger? Atoi(string? value, BigInteger? @base);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcBANswQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0100 [32768 datoshi]
    /// CONVERT 30 'Buffer' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base58CheckDecode")]
    public abstract byte[]? Base58CheckDecode(string? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcAAEA=
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0000 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base58CheckEncode")]
    public abstract string? Base58CheckEncode(byte[]? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcGANswQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0600 [32768 datoshi]
    /// CONVERT 30 'Buffer' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base58Decode")]
    public abstract byte[]? Base58Decode(string? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeNsoNwcAQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// CALLT 0700 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base58Encode")]
    public abstract string? Base58Encode(byte[]? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcCANswQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0200 [32768 datoshi]
    /// CONVERT 30 'Buffer' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base64Decode")]
    public abstract byte[]? Base64Decode(string? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeNsoNwMAQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// CALLT 0300 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base64Encode")]
    public abstract string? Base64Encode(byte[]? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeDcEANswQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0400 [32768 datoshi]
    /// CONVERT 30 'Buffer' [8192 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base64UrlDecode")]
    public abstract byte[]? Base64UrlDecode(string? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwABeNsoNwUAQA==
    /// INITSLOT 0001 [64 datoshi]
    /// LDARG0 [2 datoshi]
    /// CONVERT 28 'ByteString' [8192 datoshi]
    /// CALLT 0500 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("base64UrlEncode")]
    public abstract string? Base64UrlEncode(byte[]? input);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADenl4Nw8AQA==
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0F00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("byteStringSplit")]
    public abstract IList<object>? ByteStringSplit(byte[]? str, byte[]? separator, bool? removeEmptyEntries);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3CQBA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0900 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("itoa")]
    public abstract string? Itoa(BigInteger? value, BigInteger? @base);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3CgBA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0A00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("memoryCompare")]
    public abstract BigInteger? MemoryCompare(byte[]? str1, byte[]? str2);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3CwBA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0B00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("memorySearch1")]
    public abstract BigInteger? MemorySearch1(byte[]? mem, byte[]? value);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADenl4NwwAQA==
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0C00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("memorySearch2")]
    public abstract BigInteger? MemorySearch2(byte[]? mem, byte[]? value, BigInteger? start);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwAEe3p5eDcNAEA=
    /// INITSLOT 0004 [64 datoshi]
    /// LDARG3 [2 datoshi]
    /// LDARG2 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0D00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("memorySearch3")]
    public abstract BigInteger? MemorySearch3(byte[]? mem, byte[]? value, BigInteger? start, bool? backward);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwACeXg3DgBA
    /// INITSLOT 0002 [64 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0E00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("stringSplit1")]
    public abstract IList<object>? StringSplit1(string? str, string? separator);

    /// <summary>
    /// Unsafe method
    /// </summary>
    /// <remarks>
    /// Script: VwADenl4Nw8AQA==
    /// INITSLOT 0003 [64 datoshi]
    /// LDARG2 [2 datoshi]
    /// LDARG1 [2 datoshi]
    /// LDARG0 [2 datoshi]
    /// CALLT 0F00 [32768 datoshi]
    /// RET [0 datoshi]
    /// </remarks>
    [DisplayName("stringSplit2")]
    public abstract IList<object>? StringSplit2(string? str, string? separator, bool? removeEmptyEntries);

    #endregion
}
