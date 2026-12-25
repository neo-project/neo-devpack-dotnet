// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_ByteStringLiteralOptimization.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Json;
using Neo.Optimizer;
using Neo.SmartContract.Testing;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.ComponentModel;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ByteStringLiteralOptimization
{
    [TestMethod]
    public void ExplicitByteStringCastFromConstantByteArraySkipsBufferConvert()
    {
        const string source = """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static ByteString Key()
    {
        return (ByteString)new byte[] { 0x01, 0x02 };
    }
}
""";

        var instructions = GetMethodInstructions(source, "Contract.Key()");

        CollectionAssert.DoesNotContain(
            instructions.Select(p => p.OpCode).ToArray(),
            OpCode.CONVERT,
            "Constant byte-array literals cast to ByteString should compile as direct PUSHDATA without Buffer conversion.");
    }

    [TestMethod]
    public void ExplicitByteStringStorageKeySkipsBufferConvert()
    {
        const string source = """
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static ByteString? Read()
    {
        return Storage.Get(Storage.CurrentContext, (ByteString)new byte[] { 0x01 });
    }
}
""";

        var instructions = GetMethodInstructions(source, "Contract.Read()");

        Assert.IsFalse(
            HasConvertTo(instructions, StackItemType.Buffer),
            "Explicit ByteString storage keys should avoid the expensive byte[] Buffer conversion.");
    }

    [TestMethod]
    public void ExplicitByteStringCastFromParenthesizedImplicitArraySkipsBufferConvert()
    {
        const string source = """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static ByteString Key()
    {
        return (ByteString)(new[] { (byte)0x01, (byte)0x02 });
    }
}
""";

        var instructions = GetMethodInstructions(source, "Contract.Key()");

        Assert.IsFalse(
            HasConvertTo(instructions, StackItemType.Buffer),
            "Parenthesized implicit byte-array literals cast to ByteString should still compile as direct PUSHDATA.");
    }

    [TestMethod]
    public void ExplicitByteStringCastFromVariableByteArrayUsesStandardConversion()
    {
        const string source = """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static ByteString Key(byte[] value)
    {
        return (ByteString)value;
    }
}
""";

        var instructions = GetMethodInstructionsByIdPrefix(source, "Contract.Key(");

        Assert.IsTrue(
            instructions.Any(p => p.OpCode == OpCode.LDARG0),
            "Variable byte-array casts should read the runtime argument instead of compiling as constant PUSHDATA.");
    }

    [TestMethod]
    public void ExplicitByteStringCastFromNonConstantByteArrayUsesStandardConversion()
    {
        const string source = """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static ByteString Key(byte value)
    {
        return (ByteString)new byte[] { value };
    }
}
""";

        var instructions = GetMethodInstructionsByIdPrefix(source, "Contract.Key(");

        Assert.IsTrue(
            instructions.Any(p => p.OpCode == OpCode.LDARG0),
            "Non-constant byte-array literals should read runtime values instead of compiling as constant PUSHDATA.");
    }

    [TestMethod]
    public void ByteArrayLiteralStillCreatesBuffer()
    {
        const string source = """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static byte[] Key()
    {
        return new byte[] { 0x01, 0x02 };
    }
}
""";

        var instructions = GetMethodInstructions(source, "Contract.Key()");

        Assert.IsTrue(
            HasConvertTo(instructions, StackItemType.Buffer),
            "Plain byte[] literals should still compile as Buffer values.");
    }

    [TestMethod]
    public void OptimizedByteStringLiteralExecutesInVm()
    {
        const string source = """
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.ComponentModel;

public class Contract : SmartContract
{
    [DisplayName("literal")]
    public static ByteString Literal()
    {
        return (ByteString)new byte[] { 0x01, 0x02 };
    }

    [DisplayName("parenthesizedImplicit")]
    public static ByteString ParenthesizedImplicit()
    {
        return (ByteString)(new[] { (byte)0x03, (byte)0x04 });
    }

    [DisplayName("storageRoundTrip")]
    public static ByteString? StorageRoundTrip()
    {
        Storage.Put(
            Storage.CurrentContext,
            (ByteString)new byte[] { 0x05 },
            (ByteString)new byte[] { 0x06, 0x07 });
        return Storage.Get(Storage.CurrentContext, (ByteString)new byte[] { 0x05 });
    }
}
""";

        var context = TestHelper.CompileSingleContract(source);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ByteStringLiteralContract>(context.CreateExecutable(), context.CreateManifest());

        CollectionAssert.AreEqual(new byte[] { 0x01, 0x02 }, contract.Literal());
        CollectionAssert.AreEqual(new byte[] { 0x03, 0x04 }, contract.ParenthesizedImplicit());
        CollectionAssert.AreEqual(new byte[] { 0x06, 0x07 }, contract.StorageRoundTrip());
    }

    private static readonly byte[] BoundaryBytes = [0x00, 0x01, 0x7f, 0x80, 0xff];

    private static readonly CompilationOptions.OptimizationType[] OptimizationLevels =
    [
        CompilationOptions.OptimizationType.None,
        CompilationOptions.OptimizationType.Basic,
        CompilationOptions.OptimizationType.All
    ];

    [TestMethod]
    public void RuntimeSingleBytePrefixConcatSkipsIntermediateConvertAndNullCheck()
    {
        const string source = """
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
    public static ByteString PrefixPlusSuffix(byte key, ByteString? suffix)
        => (ByteString)new byte[] { key } + suffix;

    public static ByteString PrefixPlusConstant(byte key)
        => (ByteString)new byte[] { key } + "abc";

    public static ByteString PrefixSuffixPlusByte(ByteString? prefix, byte key)
        => prefix + (ByteString)new byte[] { key };

    public static ByteString BothBytes(byte a, byte b)
        => (ByteString)new byte[] { a } + (ByteString)new byte[] { b };

    public static ByteString ExtensionConcatLeft(byte key, ByteString suffix)
        => ((ByteString)new byte[] { key }).Concat(suffix);

    public static ByteString ExtensionConcatRight(ByteString prefix, byte key)
        => prefix.Concat((ByteString)new byte[] { key });

    public static ByteString StringConcatLeft(byte key, ByteString? suffix)
        => string.Concat((ByteString)new byte[] { key }, suffix);

    public static ByteString StringConcatRight(ByteString? prefix, byte key)
        => string.Concat(prefix, (ByteString)new byte[] { key });

    public static ByteString? StorageGetKey(byte key)
        => Storage.Get(Storage.CurrentContext, (ByteString)new byte[] { key });

    public static Iterator StorageFindPrefix(byte key)
        => Storage.Find((ByteString)new byte[] { key }, FindOptions.KeysOnly);

    public static void StoragePutKey(byte key, ByteString value)
        => Storage.Put((ByteString)new byte[] { key }, value);
}
""";

        foreach (var level in OptimizationLevels)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = level;

            var plusLeft = GetMethodInstructionsByIdPrefix(source, "Contract.PrefixPlusSuffix(", options);
            Assert.AreEqual(1, CountConvertTo(plusLeft, StackItemType.ByteString), $"Expected only final CONVERT ByteString for PrefixPlusSuffix ({level}).");
            Assert.AreEqual(1, plusLeft.Count(i => i.OpCode == OpCode.ISNULL), $"Expected null check only on dynamic suffix ({level}).");

            var plusConst = GetMethodInstructionsByIdPrefix(source, "Contract.PrefixPlusConstant(", options);
            Assert.AreEqual(1, CountConvertTo(plusConst, StackItemType.ByteString), $"Expected only final CONVERT ByteString for PrefixPlusConstant ({level}).");
            Assert.AreEqual(0, plusConst.Count(i => i.OpCode == OpCode.ISNULL), $"Expected no null checks for PrefixPlusConstant ({level}).");

            var plusRight = GetMethodInstructionsByIdPrefix(source, "Contract.PrefixSuffixPlusByte(", options);
            Assert.AreEqual(1, CountConvertTo(plusRight, StackItemType.ByteString), $"Expected only final CONVERT ByteString for PrefixSuffixPlusByte ({level}).");
            Assert.AreEqual(1, plusRight.Count(i => i.OpCode == OpCode.ISNULL), $"Expected null check only on dynamic prefix ({level}).");

            var bothBytes = GetMethodInstructionsByIdPrefix(source, "Contract.BothBytes(", options);
            Assert.AreEqual(1, CountConvertTo(bothBytes, StackItemType.ByteString), $"Expected only final CONVERT ByteString for BothBytes ({level}).");
            Assert.AreEqual(0, bothBytes.Count(i => i.OpCode == OpCode.ISNULL), $"Expected no null checks for BothBytes ({level}).");

            var extLeft = GetMethodInstructionsByIdPrefix(source, "Contract.ExtensionConcatLeft(", options);
            Assert.AreEqual(1, CountConvertTo(extLeft, StackItemType.ByteString), $"Expected only final CONVERT ByteString for ExtensionConcatLeft ({level}).");

            var extRight = GetMethodInstructionsByIdPrefix(source, "Contract.ExtensionConcatRight(", options);
            Assert.AreEqual(1, CountConvertTo(extRight, StackItemType.ByteString), $"Expected only final CONVERT ByteString for ExtensionConcatRight ({level}).");

            var strLeft = GetMethodInstructionsByIdPrefix(source, "Contract.StringConcatLeft(", options);
            Assert.AreEqual(1, CountConvertTo(strLeft, StackItemType.ByteString), $"Expected only final CONVERT ByteString for StringConcatLeft ({level}).");
            Assert.AreEqual(1, strLeft.Count(i => i.OpCode == OpCode.ISNULL), $"Expected null check only on dynamic suffix ({level}).");

            var strRight = GetMethodInstructionsByIdPrefix(source, "Contract.StringConcatRight(", options);
            Assert.AreEqual(1, CountConvertTo(strRight, StackItemType.ByteString), $"Expected only final CONVERT ByteString for StringConcatRight ({level}).");
            Assert.AreEqual(1, strRight.Count(i => i.OpCode == OpCode.ISNULL), $"Expected null check only on dynamic prefix ({level}).");

            var storageGet = GetMethodInstructionsByIdPrefix(source, "Contract.StorageGetKey(", options);
            Assert.AreEqual(0, CountConvertTo(storageGet, StackItemType.ByteString), $"Expected no CONVERT ByteString for Storage.Get ({level}).");

            var storageFind = GetMethodInstructionsByIdPrefix(source, "Contract.StorageFindPrefix(", options);
            Assert.AreEqual(0, CountConvertTo(storageFind, StackItemType.ByteString), $"Expected no CONVERT ByteString for Storage.Find ({level}).");

            var storagePut = GetMethodInstructionsByIdPrefix(source, "Contract.StoragePutKey(", options);
            Assert.AreEqual(0, CountConvertTo(storagePut, StackItemType.ByteString), $"Expected no CONVERT ByteString for Storage.Put ({level}).");
        }
    }

    [TestMethod]
    public void ExistingByteArrayCastStillSnapshotsBeforeMutation()
    {
        const string source = """
using Neo.SmartContract.Framework;
using System.ComponentModel;

public class Contract : SmartContract
{
    private static ByteString Mutate(byte[] buf)
    {
        buf[0] = 0xee;
        return "tail";
    }

    [DisplayName("plusMutate")]
    public static ByteString PlusMutate(byte initial)
    {
        byte[] buf = new byte[] { initial };
        return ((ByteString)buf) + Mutate(buf);
    }

    [DisplayName("concatMutate")]
    public static ByteString ConcatMutate(byte initial)
    {
        byte[] buf = new byte[] { initial };
        return ((ByteString)buf).Concat(Mutate(buf));
    }

    [DisplayName("stringConcatMutate")]
    public static ByteString StringConcatMutate(byte initial)
    {
        byte[] buf = new byte[] { initial };
        return string.Concat((ByteString)buf, Mutate(buf));
    }

    [DisplayName("mutableArray")]
    public static byte[] MutableArray(byte initial)
    {
        byte[] buf = new byte[] { initial };
        buf[0] = (byte)(initial ^ 0xff);
        return buf;
    }
}
""";

        foreach (var level in OptimizationLevels)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = level;

            var plusInstructions = GetMethodInstructionsByIdPrefix(source, "Contract.PlusMutate(", options);
            Assert.AreEqual(2, CountConvertTo(plusInstructions, StackItemType.ByteString),
                $"Existing byte[] cast before '+' must still snapshot via CONVERT ByteString ({level}).");

            var concatInstructions = GetMethodInstructionsByIdPrefix(source, "Contract.ConcatMutate(", options);
            Assert.AreEqual(2, CountConvertTo(concatInstructions, StackItemType.ByteString),
                $"Existing byte[] cast before Concat must still snapshot via CONVERT ByteString ({level}).");

            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var engine = new TestEngine(true);
            var contract = engine.Deploy<SnapshotContract>(context.CreateExecutable(), context.CreateManifest());

            foreach (byte b in BoundaryBytes)
            {
                byte[] expected = [b, (byte)'t', (byte)'a', (byte)'i', (byte)'l'];
                CollectionAssert.AreEqual(expected, contract.PlusMutate(b), $"PlusMutate({b:x2}) / {level}");
                CollectionAssert.AreEqual(expected, contract.ConcatMutate(b), $"ConcatMutate({b:x2}) / {level}");
                CollectionAssert.AreEqual(expected, contract.StringConcatMutate(b), $"StringConcatMutate({b:x2}) / {level}");
                CollectionAssert.AreEqual(new byte[] { (byte)(b ^ 0xff) }, contract.MutableArray(b), $"MutableArray({b:x2}) / {level}");
            }
        }
    }

    [TestMethod]
    public void RuntimeSingleBytePrefixBoundaryValuesExecuteInVm()
    {
        const string source = """
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Services;
using System.ComponentModel;

public class Contract : SmartContract
{
    [DisplayName("standalone")]
    public static ByteString Standalone(byte key)
        => (ByteString)new byte[] { key };

    [DisplayName("standaloneImplicit")]
    public static ByteString StandaloneImplicit(byte key)
        => (ByteString)(new[] { key });

    [DisplayName("plusSuffix")]
    public static ByteString PlusSuffix(byte key, ByteString? suffix)
        => (ByteString)new byte[] { key } + suffix;

    [DisplayName("plusSuffixIsByteString")]
    public static bool PlusSuffixIsByteString(byte key, ByteString? suffix)
    {
        ByteString value = (ByteString)new byte[] { key } + suffix;
        var map = new Map<ByteString, int>();
        map[value] = 1;
        return map[value] == 1 && ((object)value) is string;
    }

    [DisplayName("prefixPlusByte")]
    public static ByteString PrefixPlusByte(ByteString? prefix, byte key)
        => prefix + (ByteString)new byte[] { key };

    [DisplayName("bothBytes")]
    public static ByteString BothBytes(byte a, byte b)
        => (ByteString)new byte[] { a } + (ByteString)new byte[] { b };

    [DisplayName("concatLeft")]
    public static ByteString ConcatLeft(byte key, ByteString suffix)
        => ((ByteString)new byte[] { key }).Concat(suffix);

    [DisplayName("concatRight")]
    public static ByteString ConcatRight(ByteString prefix, byte key)
        => prefix.Concat((ByteString)new byte[] { key });

    [DisplayName("stringConcatLeft")]
    public static ByteString StringConcatLeft(byte key, ByteString? suffix)
        => string.Concat((ByteString)new byte[] { key }, suffix);

    [DisplayName("stringConcatRight")]
    public static ByteString StringConcatRight(ByteString? prefix, byte key)
        => string.Concat(prefix, (ByteString)new byte[] { key });

    [DisplayName("stringConcatEmpty")]
    public static ByteString StringConcatEmpty(byte key)
        => string.Concat((ByteString)new byte[] { key }, "");

    [DisplayName("helperConcat")]
    public static byte[] HelperConcat(byte[] prefix, byte key)
        => prefix.Concat((ByteString)new byte[] { key });

    [DisplayName("storageRoundTrip")]
    public static ByteString? StorageRoundTrip(byte key, ByteString suffix, ByteString val)
    {
        Storage.Put((ByteString)new byte[] { key }, val);
        Storage.Put(Storage.CurrentContext, (ByteString)new byte[] { key } + suffix, val);
        var direct = Storage.Get(Storage.CurrentContext, (ByteString)new byte[] { key });
        var prefixed = Storage.Get((ByteString)new byte[] { key } + suffix);
        var foundCount = 0;
        var iter = Storage.Find((ByteString)new byte[] { key }, FindOptions.KeysOnly);
        while (iter.Next()) foundCount++;
        return foundCount == 2 && direct == val ? prefixed : null;
    }

    [DisplayName("storageMapRoundTrip")]
    public static ByteString? StorageMapRoundTrip(byte prefix, byte key, ByteString val)
    {
        var map = new StorageMap(Storage.CurrentContext, (ByteString)new byte[] { prefix });
        map.Put((ByteString)new byte[] { key }, val);
        return map.Get((ByteString)new byte[] { key });
    }

    [DisplayName("storageMapInlinePrefixIsByteString")]
    public static bool StorageMapInlinePrefixIsByteString(byte key)
    {
        var map = new StorageMap(Storage.CurrentContext, (ByteString)new byte[] { key });
        return ((object[])(object)map)[1] is string;
    }

    [DisplayName("storageMapLocalPrefixIsByteString")]
    public static bool StorageMapLocalPrefixIsByteString(byte key)
    {
        ByteString prefix = (ByteString)new byte[] { key };
        var map = new StorageMap(Storage.CurrentContext, prefix);
        return ((object[])(object)map)[1] is string;
    }

    [DisplayName("storageMapDefaultContextInlinePrefixIsByteString")]
    public static bool StorageMapDefaultContextInlinePrefixIsByteString(byte key)
    {
        var map = new StorageMap((ByteString)new byte[] { key });
        return ((object[])(object)map)[1] is string;
    }

    [DisplayName("storageMapDefaultContextLocalPrefixIsByteString")]
    public static bool StorageMapDefaultContextLocalPrefixIsByteString(byte key)
    {
        ByteString prefix = (ByteString)new byte[] { key };
        var map = new StorageMap(prefix);
        return ((object[])(object)map)[1] is string;
    }

    private static byte NextByte(ref string log, string tag, byte value)
    {
        log += tag;
        return value;
    }

    private static ByteString NextStr(ref string log, string tag, string value)
    {
        log += tag;
        return value;
    }

    [DisplayName("evalOrder")]
    public static string EvalOrder()
    {
        string log = "";
        var a = (ByteString)new byte[] { NextByte(ref log, "1", 0x80) } + NextStr(ref log, "2", "x");
        var b = NextStr(ref log, "3", "y") + (ByteString)new byte[] { NextByte(ref log, "4", 0xff) };
        var c = ((ByteString)new byte[] { NextByte(ref log, "5", 0x00) }).Concat(NextStr(ref log, "6", "z"));
        var d = string.Concat((ByteString)new byte[] { NextByte(ref log, "7", 0x01) }, NextStr(ref log, "8", "w"));
        return a.Length == 2 && b.Length == 2 && c.Length == 2 && d.Length == 2 ? log : "bad";
    }
}
""";

        byte[] suffix = [0xab, 0xcd];
        foreach (var level in OptimizationLevels)
        {
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = level;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

            var engine = new TestEngine(true);
            var contract = engine.Deploy<RuntimePrefixContract>(context.CreateExecutable(), context.CreateManifest());

            Assert.AreEqual("12345678", contract.EvalOrder(), $"EvalOrder / {level}");

            foreach (byte key in BoundaryBytes)
            {
                byte[] single = [key];
                byte[] keyPlusSuffix = [key, .. suffix];
                byte[] suffixPlusKey = [.. suffix, key];

                CollectionAssert.AreEqual(single, contract.Standalone(key), $"Standalone({key:x2}) / {level}");
                CollectionAssert.AreEqual(single, contract.StandaloneImplicit(key), $"StandaloneImplicit({key:x2}) / {level}");
                CollectionAssert.AreEqual(keyPlusSuffix, contract.PlusSuffix(key, suffix), $"PlusSuffix({key:x2}) / {level}");
                CollectionAssert.AreEqual(single, contract.PlusSuffix(key, null), $"PlusSuffixNull({key:x2}) / {level}");
                Assert.IsTrue(contract.PlusSuffixIsByteString(key, null), $"PlusSuffixIsByteString({key:x2}, null) / {level}");
                Assert.IsTrue(contract.PlusSuffixIsByteString(key, suffix), $"PlusSuffixIsByteString({key:x2}, suffix) / {level}");
                CollectionAssert.AreEqual(suffixPlusKey, contract.PrefixPlusByte(suffix, key), $"PrefixPlusByte({key:x2}) / {level}");
                CollectionAssert.AreEqual(single, contract.PrefixPlusByte(null, key), $"PrefixPlusByteNull({key:x2}) / {level}");
                CollectionAssert.AreEqual(new byte[] { key, 0x80 }, contract.BothBytes(key, 0x80), $"BothBytes({key:x2}) / {level}");
                CollectionAssert.AreEqual(keyPlusSuffix, contract.ConcatLeft(key, suffix), $"ConcatLeft({key:x2}) / {level}");
                CollectionAssert.AreEqual(suffixPlusKey, contract.ConcatRight(suffix, key), $"ConcatRight({key:x2}) / {level}");
                CollectionAssert.AreEqual(keyPlusSuffix, contract.StringConcatLeft(key, suffix), $"StringConcatLeft({key:x2}) / {level}");
                CollectionAssert.AreEqual(single, contract.StringConcatLeft(key, null), $"StringConcatLeftNull({key:x2}) / {level}");
                CollectionAssert.AreEqual(suffixPlusKey, contract.StringConcatRight(suffix, key), $"StringConcatRight({key:x2}) / {level}");
                CollectionAssert.AreEqual(single, contract.StringConcatRight(null, key), $"StringConcatRightNull({key:x2}) / {level}");
                CollectionAssert.AreEqual(single, contract.StringConcatEmpty(key), $"StringConcatEmpty({key:x2}) / {level}");
                CollectionAssert.AreEqual(suffixPlusKey, contract.HelperConcat(suffix, key), $"HelperConcat({key:x2}) / {level}");

                byte[] stored = [0x42, key];
                CollectionAssert.AreEqual(stored, contract.StorageRoundTrip(key, suffix, stored), $"StorageRoundTrip({key:x2}) / {level}");
                CollectionAssert.AreEqual(stored, contract.StorageMapRoundTrip(key, 0xfe, stored), $"StorageMapRoundTrip({key:x2}) / {level}");
                Assert.IsTrue(contract.StorageMapInlinePrefixIsByteString(key), $"StorageMapInlinePrefixIsByteString({key:x2}) / {level}");
                Assert.IsTrue(contract.StorageMapLocalPrefixIsByteString(key), $"StorageMapLocalPrefixIsByteString({key:x2}) / {level}");
                Assert.IsTrue(contract.StorageMapDefaultContextInlinePrefixIsByteString(key), $"StorageMapDefaultContextInlinePrefixIsByteString({key:x2}) / {level}");
                Assert.IsTrue(contract.StorageMapDefaultContextLocalPrefixIsByteString(key), $"StorageMapDefaultContextLocalPrefixIsByteString({key:x2}) / {level}");
            }
        }
    }

    private static Neo.VM.Instruction[] GetMethodInstructions(string source, string methodId, CompilationOptions? options = null)
    {
        return GetMethodInstructions(source, methodId, exactMatch: true, options);
    }

    private static Neo.VM.Instruction[] GetMethodInstructionsByIdPrefix(string source, string methodIdPrefix, CompilationOptions? options = null)
    {
        return GetMethodInstructions(source, methodIdPrefix, exactMatch: false, options);
    }

    private static Neo.VM.Instruction[] GetMethodInstructions(string source, string methodId, bool exactMatch, CompilationOptions? options = null)
    {
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var nef = context.CreateExecutable();
        var debugInfo = context.CreateDebugInformation();
        var (start, end) = GetMethodRange(debugInfo, methodId, exactMatch);

        return ((Script)nef.Script)
            .EnumerateInstructions()
            .Where(i => i.address >= start && i.address <= end)
            .Select(i => i.instruction)
            .ToArray();
    }

    private static (int start, int end) GetMethodRange(JObject debugInfo, string methodId, bool exactMatch)
    {
        var methods = (JArray)debugInfo["methods"]!;
        var method = methods
            .OfType<JObject>()
            .FirstOrDefault(m =>
            {
                var id = m["id"]?.GetString();
                return exactMatch
                    ? string.Equals(id, methodId, StringComparison.Ordinal)
                    : id?.StartsWith(methodId, StringComparison.Ordinal) == true;
            });

        Assert.IsNotNull(method, $"Unable to find method '{methodId}' in debug info.");

        var range = method["range"]!.GetString();
        var dashIndex = range.IndexOf('-', StringComparison.Ordinal);
        Assert.IsTrue(dashIndex > 0, "Method range should include a dash-delimited offset span.");

        var start = int.Parse(range[..dashIndex]);
        var end = int.Parse(range[(dashIndex + 1)..]);
        return (start, end);
    }

    private static bool HasConvertTo(Neo.VM.Instruction[] instructions, StackItemType type)
    {
        return CountConvertTo(instructions, type) > 0;
    }

    private static int CountConvertTo(Neo.VM.Instruction[] instructions, StackItemType type)
    {
        return instructions.Count(instruction =>
            instruction.OpCode == OpCode.CONVERT &&
            instruction.Operand.Span.Length == 1 &&
            instruction.Operand.Span[0] == (byte)type);
    }

    public abstract class ByteStringLiteralContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("literal")]
        public abstract byte[]? Literal();

        [DisplayName("parenthesizedImplicit")]
        public abstract byte[]? ParenthesizedImplicit();

        [DisplayName("storageRoundTrip")]
        public abstract byte[]? StorageRoundTrip();
    }

    public abstract class SnapshotContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("plusMutate")]
        public abstract byte[]? PlusMutate(byte initial);

        [DisplayName("concatMutate")]
        public abstract byte[]? ConcatMutate(byte initial);

        [DisplayName("stringConcatMutate")]
        public abstract byte[]? StringConcatMutate(byte initial);

        [DisplayName("mutableArray")]
        public abstract byte[]? MutableArray(byte initial);
    }

    public abstract class RuntimePrefixContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("standalone")]
        public abstract byte[]? Standalone(byte key);

        [DisplayName("standaloneImplicit")]
        public abstract byte[]? StandaloneImplicit(byte key);

        [DisplayName("plusSuffix")]
        public abstract byte[]? PlusSuffix(byte key, byte[]? suffix);

        [DisplayName("plusSuffixIsByteString")]
        public abstract bool? PlusSuffixIsByteString(byte key, byte[]? suffix);

        [DisplayName("prefixPlusByte")]
        public abstract byte[]? PrefixPlusByte(byte[]? prefix, byte key);

        [DisplayName("bothBytes")]
        public abstract byte[]? BothBytes(byte a, byte b);

        [DisplayName("concatLeft")]
        public abstract byte[]? ConcatLeft(byte key, byte[] suffix);

        [DisplayName("concatRight")]
        public abstract byte[]? ConcatRight(byte[] prefix, byte key);

        [DisplayName("stringConcatLeft")]
        public abstract byte[]? StringConcatLeft(byte key, byte[]? suffix);

        [DisplayName("stringConcatRight")]
        public abstract byte[]? StringConcatRight(byte[]? prefix, byte key);

        [DisplayName("stringConcatEmpty")]
        public abstract byte[]? StringConcatEmpty(byte key);

        [DisplayName("helperConcat")]
        public abstract byte[]? HelperConcat(byte[] prefix, byte key);

        [DisplayName("storageRoundTrip")]
        public abstract byte[]? StorageRoundTrip(byte key, byte[] suffix, byte[] val);

        [DisplayName("storageMapRoundTrip")]
        public abstract byte[]? StorageMapRoundTrip(byte prefix, byte key, byte[] val);

        [DisplayName("storageMapInlinePrefixIsByteString")]
        public abstract bool? StorageMapInlinePrefixIsByteString(byte key);

        [DisplayName("storageMapLocalPrefixIsByteString")]
        public abstract bool? StorageMapLocalPrefixIsByteString(byte key);

        [DisplayName("storageMapDefaultContextInlinePrefixIsByteString")]
        public abstract bool? StorageMapDefaultContextInlinePrefixIsByteString(byte key);

        [DisplayName("storageMapDefaultContextLocalPrefixIsByteString")]
        public abstract bool? StorageMapDefaultContextLocalPrefixIsByteString(byte key);

        [DisplayName("evalOrder")]
        public abstract string? EvalOrder();
    }
}
