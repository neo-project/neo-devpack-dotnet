// Copyright (C) 2015-2026 The Neo Project.
//
// ContractSources.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications are permitted.

using System;
using System.Collections.Generic;
using System.Text;

namespace Neo.Benchmarks;

/// <summary>
/// Size classes of the contracts used by the compiler and analyzer benchmarks.
/// </summary>
public enum ContractSize
{
    /// <summary>A single class with two storage-backed methods (tens of lines).</summary>
    Small,
    /// <summary>An NEP-17 style token with events, a helper class and a switch (hundreds of lines).</summary>
    Medium,
    /// <summary>A generated contract with many storage-backed methods and helper classes (thousands of lines).</summary>
    Large,
}

/// <summary>
/// Sources of the benchmark contracts. The same sources are linked into the
/// compiler and the analyzer benchmark projects so both measure the same input.
/// </summary>
public static class ContractSources
{
    /// <summary>
    /// Number of public methods generated for <see cref="ContractSize.Large"/>.
    /// </summary>
    public const int LargeMethodCount = 96;

    /// <summary>
    /// Number of helper classes generated for <see cref="ContractSize.Large"/>.
    /// </summary>
    public const int LargeHelperCount = 4;

    public static string Describe(ContractSize size) => size switch
    {
        ContractSize.Small => "two storage-backed methods",
        ContractSize.Medium => "NEP-17 style token, events, helper class, switch",
        ContractSize.Large => $"{LargeMethodCount} generated methods, {LargeHelperCount} helper classes",
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, "Unknown contract size."),
    };

    /// <summary>
    /// Returns the source files of a contract of the given size.
    /// </summary>
    public static IReadOnlyList<(string FileName, string Source)> Create(ContractSize size) => size switch
    {
        ContractSize.Small => [("SmallContract.cs", Small)],
        ContractSize.Medium => [("MediumContract.cs", Medium)],
        ContractSize.Large => [("LargeContract.cs", GenerateLarge())],
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, "Unknown contract size."),
    };

    private const string Small = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;
        using System.Numerics;

        namespace BenchmarkContracts
        {
            public class SmallContract : SmartContract
            {
                private const byte Prefix = 0x01;

                public static BigInteger Count()
                {
                    var map = new StorageMap(Prefix);
                    return map.GetIntegerOrZero("count");
                }

                public static BigInteger Increment(int times)
                {
                    var map = new StorageMap(Prefix);
                    var total = map.GetIntegerOrZero("count");
                    for (var i = 0; i < times; i++)
                    {
                        total += 1;
                    }
                    map.Put("count", total);
                    return total;
                }
            }
        }
        """;

    private const string Medium = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;
        using System;
        using System.ComponentModel;
        using System.Numerics;

        namespace BenchmarkContracts
        {
            [DisplayName("MediumContract")]
            public class MediumContract : SmartContract
            {
                public delegate void OnTransferDelegate(UInt160 from, UInt160 to, BigInteger amount);

                [DisplayName("Transfer")]
                public static event OnTransferDelegate OnTransfer;

                public delegate void OnMintDelegate(UInt160 to, BigInteger amount);

                [DisplayName("Mint")]
                public static event OnMintDelegate OnMint;

                private static readonly UInt160 Owner = UInt160.Parse("NUuJw4C4XJFzxAvSZnFTfsNoWZytmQKXQP");
                private const byte PrefixAccount = 0x01;
                private const byte PrefixSupply = 0x02;

                public static string Name() => "Medium";

                public static string Symbol() => "MED";

                public static uint Decimals() => 8;

                public static BigInteger TotalSupply()
                {
                    var map = new StorageMap(PrefixSupply);
                    return map.GetIntegerOrZero("supply");
                }

                public static BigInteger BalanceOf(UInt160 account)
                {
                    if (account is null || account.IsValid == false)
                        throw new InvalidOperationException("Invalid account.");
                    var map = new StorageMap(PrefixAccount);
                    return map.GetIntegerOrZero(account);
                }

                public static bool Transfer(UInt160 from, UInt160 to, BigInteger amount)
                {
                    if (from is null || to is null || amount < 0)
                        return false;
                    if (from != Owner && Runtime.CheckWitness(from) == false)
                        return false;
                    if (TransferInternal(from, to, amount) == false)
                        return false;
                    OnTransfer(from, to, amount);
                    return true;
                }

                public static void Mint(UInt160 to, BigInteger amount)
                {
                    if (Runtime.CheckWitness(Owner) == false)
                        throw new InvalidOperationException("No authorization!");
                    if (to is null || amount <= 0)
                        throw new InvalidOperationException("Invalid mint.");
                    var accounts = new StorageMap(PrefixAccount);
                    var supply = new StorageMap(PrefixSupply);
                    accounts.Put(to, accounts.GetIntegerOrZero(to) + amount);
                    supply.Put("supply", supply.GetIntegerOrZero("supply") + amount);
                    OnMint(to, amount);
                }

                public static BigInteger Round(BigInteger value, int mode)
                {
                    BigInteger result;
                    switch (mode % 4)
                    {
                        case 0:
                            result = TokenMath.Floor(value, 8);
                            break;
                        case 1:
                            result = TokenMath.Ceil(value, 8);
                            break;
                        case 2:
                            result = value;
                            break;
                        default:
                            result = TokenMath.Average(value, TotalSupply());
                            break;
                    }
                    return result;
                }

                private static bool TransferInternal(UInt160 from, UInt160 to, BigInteger amount)
                {
                    var map = new StorageMap(PrefixAccount);
                    var fromBalance = map.GetIntegerOrZero(from);
                    if (fromBalance < amount)
                        return false;
                    if (from != to)
                    {
                        map.Put(from, fromBalance - amount);
                        map.Put(to, map.GetIntegerOrZero(to) + amount);
                    }
                    return true;
                }
            }

            public static class TokenMath
            {
                public static BigInteger Floor(BigInteger value, int decimals)
                {
                    var divisor = BigInteger.Pow(10, decimals);
                    return value / divisor * divisor;
                }

                public static BigInteger Ceil(BigInteger value, int decimals)
                {
                    var divisor = BigInteger.Pow(10, decimals);
                    var remainder = value % divisor;
                    return remainder == 0 ? value : value - remainder + divisor;
                }

                public static BigInteger Average(BigInteger left, BigInteger right)
                {
                    if (left == 0 || right == 0)
                        return 0;
                    return (left + right) / 2;
                }

                public static int Compare(BigInteger left, BigInteger right)
                {
                    if (left > right) return 1;
                    if (left < right) return -1;
                    return 0;
                }
            }
        }
        """;

    private const string Large = """
        using Neo.SmartContract.Framework;
        using Neo.SmartContract.Framework.Services;
        using System;
        using System.ComponentModel;
        using System.Numerics;

        namespace BenchmarkContracts
        {
            [DisplayName("LargeContract")]
            public class LargeContract : SmartContract
            {
                public delegate void OnRecordDelegate(int id, BigInteger value);

                [DisplayName("Record")]
                public static event OnRecordDelegate OnRecord;

                public static readonly UInt160 Owner = UInt160.Parse("NUuJw4C4XJFzxAvSZnFTfsNoWZytmQKXQP");
                private const byte PrefixGlobal = 0xfe;

                public static bool IsOwner() => Runtime.CheckWitness(Owner);

                public static BigInteger GlobalScore()
                {
                    var map = new StorageMap(PrefixGlobal);
                    return map.GetIntegerOrZero("score");
                }

                public static void ResetGlobalScore()
                {
                    if (IsOwner() == false)
                        throw new InvalidOperationException("No authorization!");
                    var map = new StorageMap(PrefixGlobal);
                    map.Put("score", BigInteger.Zero);
                }

        __METHODS__
            }

        __HELPERS__
        }
        """;

    /// <summary>
    /// Generates the large contract source. The generation is deterministic so
    /// every benchmark run analyzes and compiles exactly the same code.
    /// </summary>
    public static string GenerateLarge()
    {
        var builder = new StringBuilder(64 * 1024);
        var methods = new StringBuilder();
        for (int index = 0; index < LargeMethodCount; index++)
            AppendMethod(methods, index);

        var helpers = new StringBuilder();
        for (int index = 0; index < LargeHelperCount; index++)
            AppendHelper(helpers, index);

        builder.Append(Large);
        builder.Replace("__METHODS__", methods.ToString());
        builder.Replace("__HELPERS__", helpers.ToString());
        return builder.ToString();
    }

    private const int FirstPrefix = 0x01;

    private static void AppendMethod(StringBuilder builder, int index)
    {
        int prefix = FirstPrefix + index % 16;
        int helper = index % LargeHelperCount;
        builder.AppendLine();
        builder.AppendLine($"                public static BigInteger Process{index}(int input, int mode)");
        builder.AppendLine("                {");
        builder.AppendLine($"                    var map = new StorageMap({prefix});");
        builder.AppendLine("                    var sum = map.GetIntegerOrZero(\"value\");");
        if (index % 3 == 0)
        {
            builder.AppendLine("                    try");
            builder.AppendLine("                    {");
        }
        if (index % 4 == 0)
        {
            builder.AppendLine("                        for (var i = 0; i < input && i < 32; i++)");
            builder.AppendLine("                        {");
            builder.AppendLine("                            for (var j = 0; j < 4; j++)");
            builder.AppendLine("                            {");
            builder.AppendLine("                                sum += (BigInteger)i * (BigInteger)(j + 1);");
            builder.AppendLine("                            }");
            builder.AppendLine("                        }");
        }
        else
        {
            builder.AppendLine("                        while (sum < input && mode > 0)");
            builder.AppendLine("                        {");
            builder.AppendLine("                            sum += (BigInteger)mode;");
            builder.AppendLine("                            mode -= 1;");
            builder.AppendLine("                        }");
        }
        builder.AppendLine("                        switch (mode % 4)");
        builder.AppendLine("                        {");
        builder.AppendLine("                            case 0:");
        builder.AppendLine($"                                sum = Helper{helper}.Mix({index}, sum);");
        builder.AppendLine("                                break;");
        builder.AppendLine("                            case 1:");
        builder.AppendLine("                                sum = sum * 2;");
        builder.AppendLine("                                break;");
        builder.AppendLine("                            case 2:");
        builder.AppendLine("                                sum = sum - 1;");
        builder.AppendLine("                                break;");
        builder.AppendLine("                            default:");
        builder.AppendLine($"                                sum = Helper{helper}.Clamp(sum, input);");
        builder.AppendLine("                                break;");
        builder.AppendLine("                        }");
        builder.AppendLine("                        map.Put(\"value\", sum);");
        if (index % 3 == 0)
        {
            builder.AppendLine("                    }");
            builder.AppendLine("                    catch");
            builder.AppendLine("                    {");
            builder.AppendLine("                        return BigInteger.MinusOne;");
            builder.AppendLine("                    }");
        }
        if (index % 2 == 0)
        {
            builder.AppendLine("                    if (mode > 2)");
            builder.AppendLine("                    {");
            builder.AppendLine($"                        OnRecord({index}, sum);");
            builder.AppendLine("                    }");
        }
        builder.AppendLine("                    return sum + (BigInteger)input;");
        builder.AppendLine("                }");
    }

    private static void AppendHelper(StringBuilder builder, int index)
    {
        builder.AppendLine();
        builder.AppendLine($"            public static class Helper{index}");
        builder.AppendLine("            {");
        for (int member = 0; member < 6; member++)
        {
            builder.AppendLine($"                public static BigInteger Mix{member}(int id, BigInteger value)");
            builder.AppendLine("                {");
            builder.AppendLine($"                    var factor = (BigInteger)({member + 2});");
            builder.AppendLine("                    if (id % 2 == 0)");
            builder.AppendLine("                        return value * factor + id;");
            builder.AppendLine("                    return value / factor - id;");
            builder.AppendLine("                }");
        }
        builder.AppendLine();
        builder.AppendLine("                public static BigInteger Mix(int id, BigInteger value)");
        builder.AppendLine("                {");
        builder.AppendLine($"                    return Mix{index % 6}(id, value);");
        builder.AppendLine("                }");
        builder.AppendLine();
        builder.AppendLine("                public static BigInteger Clamp(BigInteger value, int limit)");
        builder.AppendLine("                {");
        builder.AppendLine("                    if (value < 0)");
        builder.AppendLine("                        return 0;");
        builder.AppendLine("                    if (value > (BigInteger)limit)");
        builder.AppendLine("                        return (BigInteger)limit;");
        builder.AppendLine("                    return value;");
        builder.AppendLine("                }");
        builder.AppendLine("            }");
    }
}
