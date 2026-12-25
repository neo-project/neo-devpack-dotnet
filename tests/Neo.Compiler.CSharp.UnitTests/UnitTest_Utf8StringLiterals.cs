// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_Utf8StringLiterals.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Optimizer;
using Neo.SmartContract.Testing;
using Neo.VM;
using System;
using System.Linq;
using System.Text;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_Utf8StringLiterals
{
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void Utf8StringLiterals_MatchUtf8Bytes(CompilationOptions.OptimizationType optimization)
    {
        var source = """"
            using Neo.SmartContract.Framework;
            using System;
            using System.ComponentModel;

            public class Contract : SmartContract
            {
                private static int PrivateHelper(ReadOnlySpan<byte> data, int fromEnd)
                    => data.Length * 1000 + data[^fromEnd];
                private static int OptionalSpan(ReadOnlySpan<byte> data = default)
                    => data.Length * 10 + (data.IsEmpty ? 1 : 0);

                [DisplayName("Ascii")]
                public static byte[] Ascii() => "neo"u8.ToArray();
                [DisplayName("Empty")]
                public static byte[] Empty() => ""u8.ToArray();
                [DisplayName("EmbeddedNull")]
                public static byte[] EmbeddedNull() => "a\0b"u8.ToArray();
                [DisplayName("MultiByte")]
                public static byte[] MultiByte() => "你好🚀"u8.ToArray();
                [DisplayName("Verbatim")]
                public static byte[] Verbatim() => @"a\nb"u8.ToArray();
                [DisplayName("Raw")]
                public static byte[] Raw() => """
                    neo
                    n3
                    """u8.ToArray();
                [DisplayName("Length")]
                public static int Length()
                {
                    var label = "neo"u8;
                    return label.Length;
                }
                [DisplayName("EmptyFlag")]
                public static bool EmptyFlag(bool useEmpty) => useEmpty ? ""u8.IsEmpty : "x"u8.IsEmpty;
                [DisplayName("ByteAt")]
                public static int ByteAt(int index) => "neo"u8[index];
                [DisplayName("FromEnd")]
                public static int FromEnd(int offset) => PrivateHelper("neo"u8, offset);
                [DisplayName("DefaultAndEmptySpan")]
                public static int DefaultAndEmptySpan(int kind)
                {
                    if (kind == 4)
                        return OptionalSpan();
                    ReadOnlySpan<byte> span = kind switch
                    {
                        0 => default,
                        1 => default(ReadOnlySpan<byte>),
                        2 => ReadOnlySpan<byte>.Empty,
                        _ => "neo"u8
                    };
                    return span.Length * 10 + (span.IsEmpty ? 1 : 0);
                }
                [DisplayName("SumBytes")]
                public static int SumBytes()
                {
                    int sum = 0;
                    foreach (byte b in "ABC"u8)
                        sum += b;
                    return sum;
                }
                [DisplayName("CopyIsMutable")]
                public static byte[] CopyIsMutable()
                {
                    byte[] copy = "neo"u8.ToArray();
                    copy[0] = (byte)'N';
                    return copy;
                }
                [DisplayName("OriginalUnchanged")]
                public static int OriginalUnchanged() => "neo"u8[0];

                [DisplayName("Concat")]
                public static byte[] Concat() => ("ne"u8 + "o"u8).ToArray();
                [DisplayName("ConcatChained")]
                public static byte[] ConcatChained() => ("n"u8 + "e"u8 + "o"u8).ToArray();
                [DisplayName("ConcatParenthesized")]
                public static byte[] ConcatParenthesized() => ((("n"u8)) + ("e"u8 + "o"u8)).ToArray();
                [DisplayName("ConcatEmpty")]
                public static byte[] ConcatEmpty() => (""u8 + "neo"u8 + ""u8).ToArray();
                [DisplayName("ConcatMultiByte")]
                public static byte[] ConcatMultiByte() => ("你好"u8 + "🚀"u8).ToArray();
                [DisplayName("ConcatEmbeddedNull")]
                public static byte[] ConcatEmbeddedNull() => ("a\0"u8 + "b"u8).ToArray();
                [DisplayName("ConcatVerbatimAndRaw")]
                public static byte[] ConcatVerbatimAndRaw() => (@"a\nb"u8 + """c"d"""u8).ToArray();
                [DisplayName("ConcatLength")]
                public static int ConcatLength() => ("ne"u8 + "o"u8).Length;
                [DisplayName("ConcatByteAt")]
                public static int ConcatByteAt(int index) => ("ne"u8 + "o"u8)[index];
                [DisplayName("ConcatCopyIsIndependent")]
                public static bool ConcatCopyIsIndependent()
                {
                    var label = "ne"u8 + "o"u8;
                    byte[] first = label.ToArray();
                    byte[] second = label.ToArray();
                    first[0] = (byte)'N';
                    return first[0] == 'N' && second[0] == 'n' && label[0] == 'n';
                }
            }
            """";

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<Utf8Contract>(context.CreateExecutable(), context.CreateManifest());

        CollectionAssert.AreEqual("neo"u8.ToArray(), contract.Ascii());
        CollectionAssert.AreEqual(""u8.ToArray(), contract.Empty());
        CollectionAssert.AreEqual("a\0b"u8.ToArray(), contract.EmbeddedNull());
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("你好🚀"), contract.MultiByte());
        CollectionAssert.AreEqual(@"a\nb"u8.ToArray(), contract.Verbatim());
        CollectionAssert.AreEqual("""
            neo
            n3
            """u8.ToArray(), contract.Raw());
        Assert.AreEqual(3, (int)contract.Length()!);
        Assert.IsTrue(contract.EmptyFlag(true));
        Assert.IsFalse(contract.EmptyFlag(false));
        Assert.AreEqual('n', (int)contract.ByteAt(0)!);
        Assert.AreEqual('o', (int)contract.ByteAt(2)!);
        Assert.AreEqual(3000 + 'o', (int)contract.FromEnd(1)!);
        Assert.AreEqual(3000 + 'n', (int)contract.FromEnd(3)!);
        Assert.AreEqual(1, (int)contract.DefaultAndEmptySpan(0)!);
        Assert.AreEqual(1, (int)contract.DefaultAndEmptySpan(1)!);
        Assert.AreEqual(1, (int)contract.DefaultAndEmptySpan(2)!);
        Assert.AreEqual(30, (int)contract.DefaultAndEmptySpan(3)!);
        Assert.AreEqual(1, (int)contract.DefaultAndEmptySpan(4)!);
        Assert.AreEqual('A' + 'B' + 'C', (int)contract.SumBytes()!);
        CollectionAssert.AreEqual("Neo"u8.ToArray(), contract.CopyIsMutable());
        Assert.AreEqual('n', (int)contract.OriginalUnchanged()!);

        CollectionAssert.AreEqual("neo"u8.ToArray(), contract.Concat());
        CollectionAssert.AreEqual("neo"u8.ToArray(), contract.ConcatChained());
        CollectionAssert.AreEqual("neo"u8.ToArray(), contract.ConcatParenthesized());
        CollectionAssert.AreEqual("neo"u8.ToArray(), contract.ConcatEmpty());
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("你好🚀"), contract.ConcatMultiByte());
        CollectionAssert.AreEqual("a\0b"u8.ToArray(), contract.ConcatEmbeddedNull());
        CollectionAssert.AreEqual((@"a\nb"u8 + """c"d"""u8).ToArray(), contract.ConcatVerbatimAndRaw());
        Assert.AreEqual(3, (int)contract.ConcatLength()!);
        Assert.AreEqual('o', (int)contract.ConcatByteAt(2)!);
        Assert.IsTrue(contract.ConcatCopyIsIndependent());

        // Concatenation is folded at compile time, so it matches the single literal.
        var script = (Script)context.CreateExecutable().Script;
        var manifest = context.CreateManifest();
        string[] MethodBody(string name) => script.EnumerateInstructions()
            .SkipWhile(p => p.address != manifest.Abi.GetMethod(name, 0)!.Offset)
            .Select(p => p.instruction)
            .TakeWhile(p => p.OpCode != OpCode.RET)
            .Select(p => $"{p.OpCode} {Convert.ToHexString(p.Operand.Span)}")
            .ToArray();
        CollectionAssert.AreEqual(MethodBody("Ascii"), MethodBody("Concat"));
    }

    [TestMethod]
    public void ExportedAbiReadOnlySpanByte_IsRejected()
    {
        var returnSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static ReadOnlySpan<byte> BadReturn() => "neo"u8;
            }
            """;

        var returnContext = TestHelper.CompileSingleContract(returnSource);
        Assert.IsFalse(returnContext.Success);
        StringAssert.Contains(
            string.Join(Environment.NewLine, returnContext.Diagnostics.Select(p => p.ToString())),
            "exported contract ABI return type");

        var paramSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int BadParam(ReadOnlySpan<byte> data) => data.Length;
            }
            """;

        var paramContext = TestHelper.CompileSingleContract(paramSource);
        Assert.IsFalse(paramContext.Success);
        StringAssert.Contains(
            string.Join(Environment.NewLine, paramContext.Diagnostics.Select(p => p.ToString())),
            "exported contract ABI parameter type");

        var unsupportedMemberSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static int BadSlice() => "neo"u8.Slice(1).Length;
            }
            """;

        var unsupportedMemberContext = TestHelper.CompileSingleContract(unsupportedMemberSource);
        Assert.IsFalse(unsupportedMemberContext.Success);

        var unsupportedStaticSource = """
            using Neo.SmartContract.Framework;
            using System;

            public class Contract : SmartContract
            {
                public static bool BadEquals() => ReadOnlySpan<byte>.Equals("a"u8, "a"u8);
            }
            """;

        var unsupportedStaticContext = TestHelper.CompileSingleContract(unsupportedStaticSource);
        Assert.IsFalse(unsupportedStaticContext.Success);
    }

    public abstract class Utf8Contract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        public abstract byte[]? Ascii();
        public abstract byte[]? Empty();
        public abstract byte[]? EmbeddedNull();
        public abstract byte[]? MultiByte();
        public abstract byte[]? Verbatim();
        public abstract byte[]? Raw();
        public abstract System.Numerics.BigInteger? Length();
        public abstract bool? EmptyFlag(bool? useEmpty);
        public abstract System.Numerics.BigInteger? ByteAt(System.Numerics.BigInteger? index);
        public abstract System.Numerics.BigInteger? FromEnd(System.Numerics.BigInteger? offset);
        public abstract System.Numerics.BigInteger? DefaultAndEmptySpan(System.Numerics.BigInteger? kind);
        public abstract System.Numerics.BigInteger? SumBytes();
        public abstract byte[]? CopyIsMutable();
        public abstract System.Numerics.BigInteger? OriginalUnchanged();
        public abstract byte[]? Concat();
        public abstract byte[]? ConcatChained();
        public abstract byte[]? ConcatParenthesized();
        public abstract byte[]? ConcatEmpty();
        public abstract byte[]? ConcatMultiByte();
        public abstract byte[]? ConcatEmbeddedNull();
        public abstract byte[]? ConcatVerbatimAndRaw();
        public abstract System.Numerics.BigInteger? ConcatLength();
        public abstract System.Numerics.BigInteger? ConcatByteAt(System.Numerics.BigInteger? index);
        public abstract bool? ConcatCopyIsIndependent();
    }
}
