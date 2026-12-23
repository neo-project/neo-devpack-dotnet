using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class SampleNep17Token(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), Neo.SmartContract.Testing.TestingStandards.INep17Standard, Neo.SmartContract.Testing.TestingStandards.IVerifiable, IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""SampleNep17Token"",""groups"":[],""features"":{},""supportedstandards"":[""NEP-17""],""abi"":{""methods"":[{""name"":""symbol"",""parameters"":[],""returntype"":""String"",""offset"":0,""safe"":true},{""name"":""decimals"",""parameters"":[],""returntype"":""Integer"",""offset"":19,""safe"":true},{""name"":""totalSupply"",""parameters"":[],""returntype"":""Integer"",""offset"":21,""safe"":true},{""name"":""balanceOf"",""parameters"":[{""name"":""owner"",""type"":""Hash160""}],""returntype"":""Integer"",""offset"":63,""safe"":true},{""name"":""transfer"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""to"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""data"",""type"":""Any""}],""returntype"":""Boolean"",""offset"":365,""safe"":false},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":764,""safe"":true},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":809,""safe"":false},{""name"":""getMinter"",""parameters"":[],""returntype"":""Hash160"",""offset"":888,""safe"":true},{""name"":""setMinter"",""parameters"":[{""name"":""newMinter"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":933,""safe"":false},{""name"":""mint"",""parameters"":[{""name"":""to"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1013,""safe"":false},{""name"":""burn"",""parameters"":[{""name"":""account"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1060,""safe"":false},{""name"":""verify"",""parameters"":[],""returntype"":""Boolean"",""offset"":1110,""safe"":true},{""name"":""update"",""parameters"":[{""name"":""nefFile"",""type"":""ByteArray""},{""name"":""manifest"",""type"":""String""}],""returntype"":""Boolean"",""offset"":1116,""safe"":false},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":1160,""safe"":false}],""events"":[{""name"":""Transfer"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""to"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}]},{""name"":""SetOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}]},{""name"":""SetMinter"",""parameters"":[{""name"":""newMinter"",""type"":""Hash160""}]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""core-dev"",""Version"":""0.0.1"",""Description"":""A sample NEP-17 token"",""Sourcecode"":""https://github.com/neo-project/neo-devpack-dotnet/tree/master/examples/"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM05lby5Db21waWxlci5DU2hhcnAgMy4xMS4zK2YxMGFlZGM4MzhmYTgzNTA5MmQzNjBjZWRlMTU5NzYxYTYuLi5HaHR0cHM6Ly9naXRodWIuY29tL25lby1wcm9qZWN0L25lby1kZXZwYWNrLWRvdG5ldC90cmVlL21hc3Rlci9leGFtcGxlcy8AAv2j+kNG6lMqJY/El92t22Q3yf3/CmlzQ29udHJhY3QBAAEF/aP6Q0bqUyolj8SX3a3bZDfJ/f8GdXBkYXRlAwAADwAA/b0EDBBTYW1wbGVOZXAxN1Rva2VuQBhADAEAQfa0a+JBkl3oMUrYJgZFWCIE2yFAVwABeAwBAEGb9mfOQeY/GIRAVwEBeErZKCQGRQkiBsoAFLOqJiUMIFRoZSBhcmd1bWVudCAib3duZXIiIGlzIGludmFsaWQuOnhwDAEB2zBoi0HVjV7oStgmBkUQIgTbISICQErZKCQGRQkiBsoAFLNAStgmBkUQIgTbIUBB1Y1e6ECLQFcCAnhxDAEB2zBpi3BoQdWNXuhK2CYGRRAiBNshcWl5nkpxRWkQtSYFCSIZaRCzJgpoQXVU9ZQiCWloQTkM4woIIgJAQXVU9ZRAQTkM4wpAVwMDeHEMAQHbMGmLcGhB1Y1e6ErYJgZFECIE2yF6n3FpELUmBQkiRHh5lyYFCCI8aRCzJgpoQXVU9ZQiCWloQTkM4wp5cgwBAdswaotwaGhB1Y1e6ErYJgZFECIE2yF6nlBBOQzjCggiAkBXAAR4StkoJAZFCSIGygAUs6omJAwfVGhlIGFyZ3VtZW50ICJmcm9tIiBpcyBpbnZhbGlkLjp5StkoJAZFCSIGygAUs6omIgwdVGhlIGFyZ3VtZW50ICJ0byIgaXMgaW52YWxpZC46ehC1JiMMHlRoZSBhbW91bnQgY2Fubm90IGJlIG5lZ2F0aXZlLjp4Qfgn7IyqJgUJIh56ELQmEHp5eDX0/v//qiYFCSILe3p5eDQMCCICQEH4J+yMQFcBBHp5eBPADAhUcmFuc2ZlckGVAW9heXBoC5eqJAUJIgZ5NwAAJh97engTwB8MDm9uTkVQMTdQYXltZW50eUFifVtSRUA3AABAQWJ9W1JAVwACeZkQtSYLDAZhbW91bnQ6eRCzJgQiInh5UDUd/v//RTV6/f//eZ5KNYr9//9FC3l4CzV8////QFcAAnmZELUmCwwGYW1vdW50OnkQsyYEIjF4eZtQNeL9//+qJg4MCWV4Y2VwdGlvbjo1Mf3//3mfSjVB/f//RQt5C3g1M////0BXAQAMAf/bMEHVjV7ocGgLlyYFWSIQaErYJAlKygAUKAM6IgJANNtB+CfsjEBXAAE09SQWDBFObyBBdXRob3JpemF0aW9uITp4StkoJAZFCSIGygAUsyYfeAwB/9swQTkM4wp4EcAMCFNldE93bmVyQZUBb2FAQTkM4wpAVwEADAH92zBB1Y1e6HBoC5cmBVoiEGhK2CQJSsoAFCgDOiICQDTbQfgn7IxAVwABNXn///8kFgwRTm8gQXV0aG9yaXphdGlvbiE6eErZKCQGRQkiBsoAFLOqJgQiIHgMAf3bMEE5DOMKeBHADAlTZXRNaW50ZXJBlQFvYUBXAAI1Kf///6okBQkiBTSaqiYWDBFObyBBdXRob3JpemF0aW9uITp5eDVb/v//QFcAAjX6/v//qiQFCSIINWv///+qJhYMEU5vIEF1dGhvcml6YXRpb24hOnl4NWP+//9ANcv+//9AVwACNcL+//8kFgwRTm8gQXV0aG9yaXphdGlvbiE6C3l4NwEACCICQDcBAEBWAxBgEGAMFGKZMx5XjGZFMfS/kn/Y2DEr0jQ4YQwUYpkzHleMZkUx9L+Sf9jYMSvSNDhiQFgvcsI=").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Events

    public delegate void delSetMinter(UInt160? newMinter);

    [DisplayName("SetMinter")]
    public event delSetMinter? OnSetMinter;

    public delegate void delSetOwner(UInt160? newOwner);

    [DisplayName("SetOwner")]
    public event delSetOwner? OnSetOwner;

    [DisplayName("Transfer")]
    public event Neo.SmartContract.Testing.TestingStandards.INep17Standard.delTransfer? OnTransfer;

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? Decimals { [DisplayName("decimals")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? Minter { [DisplayName("getMinter")] get; [DisplayName("setMinter")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? Owner { [DisplayName("getOwner")] get; [DisplayName("setOwner")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract string? Symbol { [DisplayName("symbol")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? TotalSupply { [DisplayName("totalSupply")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? Verify { [DisplayName("verify")] get; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("balanceOf")]
    public abstract BigInteger? BalanceOf(UInt160? owner);

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("burn")]
    public abstract void Burn(UInt160? account, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("mint")]
    public abstract void Mint(UInt160? to, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("transfer")]
    public abstract bool? Transfer(UInt160? from, UInt160? to, BigInteger? amount, object? data = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("update")]
    public abstract bool? Update(byte[]? nefFile, string? manifest);

    #endregion
}
