// Copyright (C) 2015-2027 The Neo Project.
//
// UnitTest_ExtendedPropertyPatterns.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.ComponentModel;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_ExtendedPropertyPatterns
{
    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void ExtendedPropertyPatterns_MatchDotNetSemantics(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using System;
            using System.ComponentModel;
            using Neo.SmartContract.Framework;

            public class Contract : SmartContract
            {
                public struct Point
                {
                    public int X;
                    public int Y { get; set; }

                    public Point(int x, int y)
                    {
                        X = x;
                        Y = y;
                    }
                }

                public struct Bounds
                {
                    public Point Origin;
                    public Point Size;
                }

                public class Leaf
                {
                    public string? Tag { get; set; }
                    public int Code;
                    public int? OptionalCode { get; set; }
                }

                public class Middle
                {
                    public Leaf? C { get; set; }
                    public int Value { get; set; }
                    public string? Text { get; set; }
                    public int[]? Items { get; set; }
                    public Point Pos;
                    public Point? NullablePos { get; set; }
                    public Bounds Box;
                }

                public class Outer
                {
                    public Middle? Inner { get; set; }
                    public Middle? Other { get; set; }
                    public (int Left, int Right)? Pair { get; set; }
                }

                public class BaseMetric
                {
                    public virtual int Score => 1;
                }

                public class BoostedMetric : BaseMetric
                {
                    public override int Score => 42;
                }

                public class MetricHolder
                {
                    public BaseMetric? Metric { get; set; }
                }

                public class ShortCircuitHolder
                {
                    public Middle? First { get; set; }
                    public Middle Second => throw new Exception("Second property must not be evaluated.");
                }

                private static Outer? BuildSample(int id) => id switch
                {
                    0 => null,
                    1 => new Outer { Inner = null },
                    2 => new Outer { Inner = new Middle { Value = 42, C = null, Text = null, Items = null, Pos = new Point(5, 8), NullablePos = null } },
                    3 => new Outer { Inner = new Middle { Value = 42, C = new Leaf { Tag = "hi", Code = 7, OptionalCode = 11 }, Text = "neo", Items = new[] { 1, 2, 4 }, Pos = new Point(5, 8), NullablePos = new Point(5, 9), Box = new Bounds { Origin = new Point(3, 4), Size = new Point(10, 20) } }, Other = new Middle { Pos = new Point(1, 2) }, Pair = (10, 20) },
                    4 => new Outer { Inner = new Middle { Value = 0, C = new Leaf { Tag = null, Code = 0, OptionalCode = null }, Text = "ab", Items = new[] { 1, 9 }, Pos = new Point(10, 8), NullablePos = new Point(4, 9), Box = new Bounds { Origin = new Point(-1, 4), Size = new Point(10, 20) } }, Other = new Middle { Pos = new Point(1, 9) }, Pair = (10, 99) },
                    _ => new Outer { Inner = new Middle { Value = 7, C = new Leaf { Tag = "other", Code = 3, OptionalCode = 0 }, Text = "abcd", Items = new[] { 2, 3, 4 }, Pos = new Point(0, 8), NullablePos = new Point(9, 1) }, Pair = null },
                };

                [DisplayName("matchTwoLevel")]
                public static bool MatchTwoLevel(int id) => BuildSample(id) is Outer { Inner.Value: 42 };

                [DisplayName("matchThreeLevel")]
                public static bool MatchThreeLevel(int id) => BuildSample(id) is { Inner.C.Tag: "hi" };

                [DisplayName("matchNullLeaf")]
                public static bool MatchNullLeaf(int id) => BuildSample(id) is { Inner.C.Tag: null };

                [DisplayName("matchStructFieldRange")]
                public static bool MatchStructFieldRange(int id) => BuildSample(id) is { Inner.Pos.X: > 0 and < 10 };

                [DisplayName("matchNestedStructField")]
                public static bool MatchNestedStructField(int id) => BuildSample(id) is { Inner.Box.Origin.X: >= 0 };

                [DisplayName("matchNullableStruct")]
                public static bool MatchNullableStruct(int id) => BuildSample(id) is { Inner.NullablePos.X: 5 };

                [DisplayName("matchNullableStructRange")]
                public static bool MatchNullableStructRange(int id) => BuildSample(id) is { Inner.NullablePos.X: > 4 and < 10 };

                [DisplayName("matchNotZero")]
                public static bool MatchNotZero(int id) => BuildSample(id) is not { Inner.Value: 0 };

                [DisplayName("matchBuiltInLength")]
                public static bool MatchBuiltInLength(int id) => BuildSample(id) is { Inner.Text.Length: 3, Inner.Items.Length: 3 };

                [DisplayName("matchNestedPatterns")]
                public static bool MatchNestedPatterns(int id) => BuildSample(id) is { Inner.C: { Code: 7 }, Inner.Items: [1, .., 4] };

                [DisplayName("matchMultipleBranches")]
                public static bool MatchMultipleBranches(int id) => BuildSample(id) is { Inner.Pos.X: 5, Other.Pos.Y: 2 };

                [DisplayName("matchNullableTuple")]
                public static bool MatchNullableTuple(int id) => BuildSample(id) is { Pair.Left: 10, Pair.Right: 20 };

                [DisplayName("captureVar")]
                public static int CaptureVar(int id)
                {
                    if (BuildSample(id) is { Inner.Value: var v })
                        return v;
                    return -1;
                }

                [DisplayName("captureTypedInt")]
                public static int CaptureTypedInt(int id)
                {
                    if (BuildSample(id) is { Inner.Value: int v } && v > 0)
                        return v;
                    return -1;
                }

                [DisplayName("captureNullableLeafDecl")]
                public static int CaptureNullableLeafDecl(int id)
                {
                    if (BuildSample(id) is { Inner.C.OptionalCode: int code, Inner.C.Tag: string tag })
                        return code * 10 + tag.Length;
                    return -1;
                }

                [DisplayName("captureNullLeafWithVar")]
                public static int CaptureNullLeafWithVar(int id)
                {
                    if (BuildSample(id) is { Inner.C.Tag: var tag })
                        return tag is null ? 0 : tag.Length;
                    return -1;
                }

                [DisplayName("captureWithOuterDesignation")]
                public static int CaptureWithOuterDesignation(int id)
                {
                    if (BuildSample(id) is Outer { Inner.C.Code: int code, Inner.Text: _ } whole)
                        return code * 10 + (whole.Inner!.Value);
                    return -1;
                }

                [DisplayName("captureStructCopiesValue")]
                public static int CaptureStructCopiesValue(int id)
                {
                    Outer? sample = BuildSample(id);
                    if (sample is { Inner.Pos: var copy })
                    {
                        copy.X = 999;
                        return sample.Inner!.Pos.X;
                    }
                    return -1;
                }

                [DisplayName("switchExpression")]
                public static int SwitchExpression(int id) => BuildSample(id) switch
                {
                    null => -10,
                    { Inner.C.Tag: "hi", Inner.Value: int v } => v + 100,
                    { Inner.Value: 0 } => 0,
                    { Inner.NullablePos.X: > 5 } => 50,
                    { Inner.Value: var v } => v,
                    _ => -1,
                };

                [DisplayName("switchStatement")]
                public static int SwitchStatement(int id)
                {
                    switch (BuildSample(id))
                    {
                        case { Inner.C.Code: int code } when code > 5:
                            return code;
                        case { Inner.Text.Length: 2 }:
                            return 22;
                        case { Inner.Value: var v }:
                            return v;
                        default:
                            return -1;
                    }
                }

                [DisplayName("virtualProperty")]
                public static bool VirtualProperty(bool boosted, bool isNull)
                {
                    MetricHolder holder = new MetricHolder
                    {
                        Metric = isNull ? null : (boosted ? new BoostedMetric() : new BaseMetric())
                    };
                    return holder is { Metric.Score: 42 };
                }

                [DisplayName("shortCircuitOnNull")]
                public static bool ShortCircuitOnNull(bool nullFirst)
                {
                    ShortCircuitHolder holder = new ShortCircuitHolder
                    {
                        First = nullFirst ? null : new Middle { Value = 1 }
                    };
                    return holder is { First.Value: 42, Second.Value: 1 };
                }

                [DisplayName("stackBalanceLoop")]
                public static int StackBalanceLoop()
                {
                    int hits = 0;
                    for (int i = 0; i <= 5; i++)
                    {
                        if (BuildSample(i) is { Inner.NullablePos.X: > 0 })
                            hits++;
                        if (BuildSample(i) is { Inner.C.Tag: "hi" })
                            hits += 10;
                    }
                    return hits;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<ExtendedPropertyPatternsContract>(context.CreateExecutable(), context.CreateManifest());

        // id: 0=null outer, 1=null inner, 2=inner(Value=42, C=null, Text=null, NullablePos=null),
        //     3=full match, 4=inner(Value=0, C.Tag=null, Text="ab", Pos.X=10, NullablePos.X=4, Box.Origin.X=-1, Other.Pos.Y=9, Pair=(10,99)),
        //     5=inner(Value=7, C.Tag="other", Text="abcd", Pos.X=0, NullablePos.X=9, Pair=null)
        bool[] expectedTwoLevel = [false, false, true, true, false, false];
        bool[] expectedThreeLevel = [false, false, false, true, false, false];
        bool[] expectedNullLeaf = [false, false, false, false, true, false];
        bool[] expectedStructFieldRange = [false, false, true, true, false, false];
        bool[] expectedNestedStructField = [false, false, true, true, false, true];
        bool[] expectedNullableStruct = [false, false, false, true, false, false];
        bool[] expectedNullableStructRange = [false, false, false, true, false, true];
        bool[] expectedNotZero = [true, true, true, true, false, true];
        bool[] expectedBuiltInLength = [false, false, false, true, false, false];
        bool[] expectedNestedPatterns = [false, false, false, true, false, false];
        bool[] expectedMultipleBranches = [false, false, false, true, false, false];
        bool[] expectedNullableTuple = [false, false, false, true, false, false];
        int[] expectedCaptureVar = [-1, -1, 42, 42, 0, 7];
        int[] expectedCaptureTypedInt = [-1, -1, 42, 42, -1, 7];
        int[] expectedCaptureNullableLeafDecl = [-1, -1, -1, 112, -1, 5];
        int[] expectedCaptureNullLeafWithVar = [-1, -1, -1, 2, 0, 5];
        int[] expectedCaptureWithOuter = [-1, -1, -1, 112, 0, 37];
        int[] expectedCaptureStructCopy = [-1, -1, 5, 5, 10, 0];
        int[] expectedSwitchExpr = [-10, -1, 42, 142, 0, 50];
        int[] expectedSwitchStmt = [-1, -1, 42, 7, 22, 7];

        for (int id = 0; id <= 5; id++)
        {
            Assert.AreEqual(expectedTwoLevel[id], contract.MatchTwoLevel(id), $"matchTwoLevel({id}) [{optimization}]");
            Assert.AreEqual(expectedThreeLevel[id], contract.MatchThreeLevel(id), $"matchThreeLevel({id}) [{optimization}]");
            Assert.AreEqual(expectedNullLeaf[id], contract.MatchNullLeaf(id), $"matchNullLeaf({id}) [{optimization}]");
            Assert.AreEqual(expectedStructFieldRange[id], contract.MatchStructFieldRange(id), $"matchStructFieldRange({id}) [{optimization}]");
            Assert.AreEqual(expectedNestedStructField[id], contract.MatchNestedStructField(id), $"matchNestedStructField({id}) [{optimization}]");
            Assert.AreEqual(expectedNullableStruct[id], contract.MatchNullableStruct(id), $"matchNullableStruct({id}) [{optimization}]");
            Assert.AreEqual(expectedNullableStructRange[id], contract.MatchNullableStructRange(id), $"matchNullableStructRange({id}) [{optimization}]");
            Assert.AreEqual(expectedNotZero[id], contract.MatchNotZero(id), $"matchNotZero({id}) [{optimization}]");
            Assert.AreEqual(expectedBuiltInLength[id], contract.MatchBuiltInLength(id), $"matchBuiltInLength({id}) [{optimization}]");
            Assert.AreEqual(expectedNestedPatterns[id], contract.MatchNestedPatterns(id), $"matchNestedPatterns({id}) [{optimization}]");
            Assert.AreEqual(expectedMultipleBranches[id], contract.MatchMultipleBranches(id), $"matchMultipleBranches({id}) [{optimization}]");
            Assert.AreEqual(expectedNullableTuple[id], contract.MatchNullableTuple(id), $"matchNullableTuple({id}) [{optimization}]");
            Assert.AreEqual(expectedCaptureVar[id], (int)contract.CaptureVar(id)!, $"captureVar({id}) [{optimization}]");
            Assert.AreEqual(expectedCaptureTypedInt[id], (int)contract.CaptureTypedInt(id)!, $"captureTypedInt({id}) [{optimization}]");
            Assert.AreEqual(expectedCaptureNullableLeafDecl[id], (int)contract.CaptureNullableLeafDecl(id)!, $"captureNullableLeafDecl({id}) [{optimization}]");
            Assert.AreEqual(expectedCaptureNullLeafWithVar[id], (int)contract.CaptureNullLeafWithVar(id)!, $"captureNullLeafWithVar({id}) [{optimization}]");
            Assert.AreEqual(expectedCaptureWithOuter[id], (int)contract.CaptureWithOuterDesignation(id)!, $"captureWithOuter({id}) [{optimization}]");
            Assert.AreEqual(expectedCaptureStructCopy[id], (int)contract.CaptureStructCopiesValue(id)!, $"captureStructCopy({id}) [{optimization}]");
            Assert.AreEqual(expectedSwitchExpr[id], (int)contract.SwitchExpression(id)!, $"switchExpression({id}) [{optimization}]");
            Assert.AreEqual(expectedSwitchStmt[id], (int)contract.SwitchStatement(id)!, $"switchStatement({id}) [{optimization}]");
        }

        Assert.IsTrue(contract.VirtualProperty(true, false));
        Assert.IsFalse(contract.VirtualProperty(false, false));
        Assert.IsFalse(contract.VirtualProperty(true, true));
        Assert.IsFalse(contract.ShortCircuitOnNull(true));
        Assert.IsFalse(contract.ShortCircuitOnNull(false));
        Assert.AreEqual(13, (int)contract.StackBalanceLoop()!);
    }

    [DataRow(CompilationOptions.OptimizationType.None)]
    [DataRow(CompilationOptions.OptimizationType.Basic)]
    [DataRow(CompilationOptions.OptimizationType.All)]
    [TestMethod]
    public void SharedPrefixGetters_EvaluatedOnceAcrossOptimizations(CompilationOptions.OptimizationType optimization)
    {
        const string source = """
            using System.ComponentModel;
            using Neo.SmartContract.Framework;

            public class SharedPrefixContract : SmartContract
            {
                public class Leaf
                {
                    public int A;
                    public int B;
                }

                public class CountingGetters
                {
                    public int Reads;
                    public int InnerReads;
                    public bool ReturnNull;
                    public int A => ++Reads;
                    public int B => ++Reads;

                    public CountingGetters? Inner
                    {
                        get
                        {
                            InnerReads++;
                            return ReturnNull ? null : this;
                        }
                    }
                }

                public class CountingOuter
                {
                    public int Reads;
                    public int Flag;
                    public bool ReturnNull;

                    public Leaf? Inner
                    {
                        get
                        {
                            Reads++;
                            return ReturnNull ? null : new Leaf { A = Reads, B = Reads };
                        }
                    }
                }

                public class CountingMid
                {
                    public int InnerReads;
                    public int Tag;
                    public bool ReturnNullInner;

                    public Leaf? Inner
                    {
                        get
                        {
                            InnerReads++;
                            return ReturnNullInner ? null : new Leaf { A = InnerReads, B = InnerReads };
                        }
                    }
                }

                public class DeepOuter
                {
                    public int MidReads;
                    public CountingMid? LastMid;
                    public bool ReturnNullMid;
                    public bool ReturnNullInner;

                    public CountingMid? Mid
                    {
                        get
                        {
                            MidReads++;
                            if (ReturnNullMid)
                                return null;
                            LastMid = new CountingMid { Tag = MidReads, ReturnNullInner = ReturnNullInner };
                            return LastMid;
                        }
                    }
                }

                [DisplayName("sharedInnerMatch")]
                public static int SharedInnerMatch()
                {
                    var o = new CountingOuter();
                    bool matched = o is { Inner.A: 1, Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("sharedInnerNestedAndPath")]
                public static int SharedInnerNestedAndPath()
                {
                    var o = new CountingOuter();
                    bool matched = o is { Inner: { A: 1 }, Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("sharedInnerDiscardThenPath")]
                public static int SharedInnerDiscardThenPath()
                {
                    var o = new CountingOuter();
                    bool matched = o is { Inner: _, Inner.A: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("discardedLeafThenSibling")]
                public static int DiscardedLeafThenSibling()
                {
                    var o = new CountingGetters();
                    bool matched = o is { Inner.A: _, Inner.B: 1 };
                    return (matched ? 100 : 0) + o.InnerReads * 10 + o.Reads;
                }

                [DisplayName("discardedLeafOnly")]
                public static int DiscardedLeafOnly(bool returnNull)
                {
                    var o = new CountingGetters { ReturnNull = returnNull };
                    bool matched = o is { Inner.A: var _ };
                    return (matched ? 100 : 0) + o.InnerReads * 10 + o.Reads;
                }

                [DisplayName("sharedInnerNull")]
                public static int SharedInnerNull()
                {
                    var o = new CountingOuter { ReturnNull = true };
                    bool matched = o is { Inner.A: 1, Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("sharedInnerDiscardThenPathNull")]
                public static int SharedInnerDiscardThenPathNull()
                {
                    var o = new CountingOuter { ReturnNull = true };
                    bool matched = o is { Inner: _, Inner.A: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("deepSharedPrefix")]
                public static int DeepSharedPrefix()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.A: 1, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepSharedPrefixWithSibling")]
                public static int DeepSharedPrefixWithSibling()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.A: 1, Mid.Inner.B: 1, Mid.Tag: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepSharedPrefixNullInner")]
                public static int DeepSharedPrefixNullInner()
                {
                    var o = new DeepOuter { ReturnNullInner = true };
                    bool matched = o is { Mid.Inner.A: 1, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepMixedNestedThenDotted")]
                public static int DeepMixedNestedThenDotted()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: { Inner.A: 1 }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepMixedDottedThenNested")]
                public static int DeepMixedDottedThenNested()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.B: 1, Mid: { Inner.A: 1 } };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deeplyNestedThenDotted")]
                public static int DeeplyNestedThenDotted()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: { Inner: { A: 1 } }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepDottedThenDeeplyNested")]
                public static int DeepDottedThenDeeplyNested()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.B: 1, Mid: { Inner: { A: 1 } } };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepTypedNestedWithDesignation")]
                public static int DeepTypedNestedWithDesignation()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: CountingMid { Inner.A: 1 } m, Mid.Inner.B: 1 } && m.Tag == 1;
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepParenthesizedAndCombinator")]
                public static int DeepParenthesizedAndCombinator()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: ({ Inner.A: 1 }) and { Tag: 1 }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepTopLevelAndCombinator")]
                public static int DeepTopLevelAndCombinator()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: { Inner.A: 1 } } and { Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepOrSkippedBranchDoesNotLeak")]
                public static int DeepOrSkippedBranchDoesNotLeak()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: { Tag: 1 } or { Inner.A: 2 }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepOrReusesPriorCachedInner")]
                public static int DeepOrReusesPriorCachedInner()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.B: 1, Mid: { Inner.A: 2 } or { Inner.A: 1 } };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepNotNullMidDoesNotLeak")]
                public static int DeepNotNullMidDoesNotLeak()
                {
                    var o = new DeepOuter { ReturnNullMid = true };
                    bool matched = o is { Mid: not { Inner.A: 2 }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepNotReusesPriorCachedInner")]
                public static int DeepNotReusesPriorCachedInner()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.B: 1, Mid: not { Inner.A: 2 } };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepNestedDiscardThenDottedNullInner")]
                public static int DeepNestedDiscardThenDottedNullInner()
                {
                    var o = new DeepOuter { ReturnNullInner = true };
                    bool matched = o is { Mid: { Inner: _ }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepDottedThenEmptyNested")]
                public static int DeepDottedThenEmptyNested()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.B: 1, Mid: { } m } && m.Tag == 1;
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("orReusesFailedLeftInner")]
                public static int OrReusesFailedLeftInner()
                {
                    var o = new CountingOuter();
                    bool matched = o is { Inner.A: 0 } or { Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("orNullOuter")]
                public static int OrNullOuter()
                {
                    CountingOuter? o = null;
                    bool matched = o is { Inner.A: 0 } or { Inner.B: 1 };
                    return matched ? 10 : 0;
                }

                [DisplayName("orReusesNullInner")]
                public static int OrReusesNullInner()
                {
                    var o = new CountingOuter { ReturnNull = true };
                    bool matched = o is { Inner.A: 0 } or { Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("orReusesNullInnerMatchesNull")]
                public static int OrReusesNullInnerMatchesNull()
                {
                    var o = new CountingOuter { ReturnNull = true };
                    bool matched = o is { Inner.A: 0 } or { Inner: null };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("orShortCircuitedLeftEvaluatesRightInner")]
                public static int OrShortCircuitedLeftEvaluatesRightInner()
                {
                    var o = new CountingOuter { Flag = 0 };
                    bool matched = o is { Flag: 1, Inner.A: 0 } or { Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("orReachedLeftReusesRightInner")]
                public static int OrReachedLeftReusesRightInner()
                {
                    var o = new CountingOuter { Flag = 1 };
                    bool matched = o is { Flag: 1, Inner.A: 0 } or { Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("orNestedLeftReusesDottedRight")]
                public static int OrNestedLeftReusesDottedRight()
                {
                    var o = new CountingOuter();
                    bool matched = o is { Inner: { A: 0 } } or { Inner.B: 1 };
                    return (matched ? 10 : 0) + o.Reads;
                }

                [DisplayName("deepOrReusesFailedLeft")]
                public static int DeepOrReusesFailedLeft()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid.Inner.A: 0 } or { Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepOrReusesNullMid")]
                public static int DeepOrReusesNullMid()
                {
                    var o = new DeepOuter { ReturnNullMid = true };
                    bool matched = o is { Mid.Inner.A: 0 } or { Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepOrReusesNullInner")]
                public static int DeepOrReusesNullInner()
                {
                    var o = new DeepOuter { ReturnNullInner = true };
                    bool matched = o is { Mid.Inner.A: 0 } or { Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepNotReusesEvaluatedInner")]
                public static int DeepNotReusesEvaluatedInner()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: not { Inner.A: 2 }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }

                [DisplayName("deepOrRightBranchReusedBySibling")]
                public static int DeepOrRightBranchReusedBySibling()
                {
                    var o = new DeepOuter();
                    bool matched = o is { Mid: { Tag: 0 } or { Inner.A: 1 }, Mid.Inner.B: 1 };
                    int innerReads = o.LastMid is null ? 0 : o.LastMid.InnerReads;
                    return (matched ? 100 : 0) + o.MidReads * 10 + innerReads;
                }
            }
            """;

        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = optimization;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics.Select(p => p.ToString())));

        var engine = new TestEngine(true);
        var contract = engine.Deploy<SharedPrefixProxy>(context.CreateExecutable(), context.CreateManifest());

        Assert.AreEqual(new BigInteger(11), contract.SharedInnerMatch(), $"sharedInnerMatch [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.SharedInnerNestedAndPath(), $"sharedInnerNestedAndPath [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.SharedInnerDiscardThenPath(), $"sharedInnerDiscardThenPath [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DiscardedLeafThenSibling(), $"discardedLeafThenSibling [{optimization}]");
        Assert.AreEqual(new BigInteger(110), contract.DiscardedLeafOnly(false), $"discardedLeafOnly [{optimization}]");
        Assert.AreEqual(new BigInteger(10), contract.DiscardedLeafOnly(true), $"discardedLeafOnlyNull [{optimization}]");
        Assert.AreEqual(new BigInteger(1), contract.SharedInnerNull(), $"sharedInnerNull [{optimization}]");
        Assert.AreEqual(new BigInteger(1), contract.SharedInnerDiscardThenPathNull(), $"sharedInnerDiscardThenPathNull [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepSharedPrefix(), $"deepSharedPrefix [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepSharedPrefixWithSibling(), $"deepSharedPrefixWithSibling [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.DeepSharedPrefixNullInner(), $"deepSharedPrefixNullInner [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepMixedNestedThenDotted(), $"deepMixedNestedThenDotted [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepMixedDottedThenNested(), $"deepMixedDottedThenNested [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeeplyNestedThenDotted(), $"deeplyNestedThenDotted [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepDottedThenDeeplyNested(), $"deepDottedThenDeeplyNested [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepTypedNestedWithDesignation(), $"deepTypedNestedWithDesignation [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepParenthesizedAndCombinator(), $"deepParenthesizedAndCombinator [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepTopLevelAndCombinator(), $"deepTopLevelAndCombinator [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepOrSkippedBranchDoesNotLeak(), $"deepOrSkippedBranchDoesNotLeak [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepOrReusesPriorCachedInner(), $"deepOrReusesPriorCachedInner [{optimization}]");
        Assert.AreEqual(new BigInteger(10), contract.DeepNotNullMidDoesNotLeak(), $"deepNotNullMidDoesNotLeak [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepNotReusesPriorCachedInner(), $"deepNotReusesPriorCachedInner [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.DeepNestedDiscardThenDottedNullInner(), $"deepNestedDiscardThenDottedNullInner [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepDottedThenEmptyNested(), $"deepDottedThenEmptyNested [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.OrReusesFailedLeftInner(), $"orReusesFailedLeftInner [{optimization}]");
        Assert.AreEqual(new BigInteger(0), contract.OrNullOuter(), $"orNullOuter [{optimization}]");
        Assert.AreEqual(new BigInteger(1), contract.OrReusesNullInner(), $"orReusesNullInner [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.OrReusesNullInnerMatchesNull(), $"orReusesNullInnerMatchesNull [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.OrShortCircuitedLeftEvaluatesRightInner(), $"orShortCircuitedLeftEvaluatesRightInner [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.OrReachedLeftReusesRightInner(), $"orReachedLeftReusesRightInner [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.OrNestedLeftReusesDottedRight(), $"orNestedLeftReusesDottedRight [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepOrReusesFailedLeft(), $"deepOrReusesFailedLeft [{optimization}]");
        Assert.AreEqual(new BigInteger(10), contract.DeepOrReusesNullMid(), $"deepOrReusesNullMid [{optimization}]");
        Assert.AreEqual(new BigInteger(11), contract.DeepOrReusesNullInner(), $"deepOrReusesNullInner [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepNotReusesEvaluatedInner(), $"deepNotReusesEvaluatedInner [{optimization}]");
        Assert.AreEqual(new BigInteger(111), contract.DeepOrRightBranchReusedBySibling(), $"deepOrRightBranchReusedBySibling [{optimization}]");
    }

    public abstract class SharedPrefixProxy(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("sharedInnerMatch")]
        public abstract BigInteger SharedInnerMatch();

        [DisplayName("sharedInnerNestedAndPath")]
        public abstract BigInteger SharedInnerNestedAndPath();

        [DisplayName("sharedInnerDiscardThenPath")]
        public abstract BigInteger SharedInnerDiscardThenPath();

        [DisplayName("discardedLeafThenSibling")]
        public abstract BigInteger DiscardedLeafThenSibling();

        [DisplayName("discardedLeafOnly")]
        public abstract BigInteger DiscardedLeafOnly(bool returnNull);

        [DisplayName("sharedInnerNull")]
        public abstract BigInteger SharedInnerNull();

        [DisplayName("sharedInnerDiscardThenPathNull")]
        public abstract BigInteger SharedInnerDiscardThenPathNull();

        [DisplayName("deepSharedPrefix")]
        public abstract BigInteger DeepSharedPrefix();

        [DisplayName("deepSharedPrefixWithSibling")]
        public abstract BigInteger DeepSharedPrefixWithSibling();

        [DisplayName("deepSharedPrefixNullInner")]
        public abstract BigInteger DeepSharedPrefixNullInner();

        [DisplayName("deepMixedNestedThenDotted")]
        public abstract BigInteger DeepMixedNestedThenDotted();

        [DisplayName("deepMixedDottedThenNested")]
        public abstract BigInteger DeepMixedDottedThenNested();

        [DisplayName("deeplyNestedThenDotted")]
        public abstract BigInteger DeeplyNestedThenDotted();

        [DisplayName("deepDottedThenDeeplyNested")]
        public abstract BigInteger DeepDottedThenDeeplyNested();

        [DisplayName("deepTypedNestedWithDesignation")]
        public abstract BigInteger DeepTypedNestedWithDesignation();

        [DisplayName("deepParenthesizedAndCombinator")]
        public abstract BigInteger DeepParenthesizedAndCombinator();

        [DisplayName("deepTopLevelAndCombinator")]
        public abstract BigInteger DeepTopLevelAndCombinator();

        [DisplayName("deepOrSkippedBranchDoesNotLeak")]
        public abstract BigInteger DeepOrSkippedBranchDoesNotLeak();

        [DisplayName("deepOrReusesPriorCachedInner")]
        public abstract BigInteger DeepOrReusesPriorCachedInner();

        [DisplayName("deepNotNullMidDoesNotLeak")]
        public abstract BigInteger DeepNotNullMidDoesNotLeak();

        [DisplayName("deepNotReusesPriorCachedInner")]
        public abstract BigInteger DeepNotReusesPriorCachedInner();

        [DisplayName("deepNestedDiscardThenDottedNullInner")]
        public abstract BigInteger DeepNestedDiscardThenDottedNullInner();

        [DisplayName("deepDottedThenEmptyNested")]
        public abstract BigInteger DeepDottedThenEmptyNested();

        [DisplayName("orReusesFailedLeftInner")]
        public abstract BigInteger OrReusesFailedLeftInner();

        [DisplayName("orNullOuter")]
        public abstract BigInteger OrNullOuter();

        [DisplayName("orReusesNullInner")]
        public abstract BigInteger OrReusesNullInner();

        [DisplayName("orReusesNullInnerMatchesNull")]
        public abstract BigInteger OrReusesNullInnerMatchesNull();

        [DisplayName("orShortCircuitedLeftEvaluatesRightInner")]
        public abstract BigInteger OrShortCircuitedLeftEvaluatesRightInner();

        [DisplayName("orReachedLeftReusesRightInner")]
        public abstract BigInteger OrReachedLeftReusesRightInner();

        [DisplayName("orNestedLeftReusesDottedRight")]
        public abstract BigInteger OrNestedLeftReusesDottedRight();

        [DisplayName("deepOrReusesFailedLeft")]
        public abstract BigInteger DeepOrReusesFailedLeft();

        [DisplayName("deepOrReusesNullMid")]
        public abstract BigInteger DeepOrReusesNullMid();

        [DisplayName("deepOrReusesNullInner")]
        public abstract BigInteger DeepOrReusesNullInner();

        [DisplayName("deepNotReusesEvaluatedInner")]
        public abstract BigInteger DeepNotReusesEvaluatedInner();

        [DisplayName("deepOrRightBranchReusedBySibling")]
        public abstract BigInteger DeepOrRightBranchReusedBySibling();
    }

    public abstract class ExtendedPropertyPatternsContract(SmartContractInitialize initialize)
        : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("matchTwoLevel")]
        public abstract bool MatchTwoLevel(BigInteger id);

        [DisplayName("matchThreeLevel")]
        public abstract bool MatchThreeLevel(BigInteger id);

        [DisplayName("matchNullLeaf")]
        public abstract bool MatchNullLeaf(BigInteger id);

        [DisplayName("matchStructFieldRange")]
        public abstract bool MatchStructFieldRange(BigInteger id);

        [DisplayName("matchNestedStructField")]
        public abstract bool MatchNestedStructField(BigInteger id);

        [DisplayName("matchNullableStruct")]
        public abstract bool MatchNullableStruct(BigInteger id);

        [DisplayName("matchNullableStructRange")]
        public abstract bool MatchNullableStructRange(BigInteger id);

        [DisplayName("matchNotZero")]
        public abstract bool MatchNotZero(BigInteger id);

        [DisplayName("matchBuiltInLength")]
        public abstract bool MatchBuiltInLength(BigInteger id);

        [DisplayName("matchNestedPatterns")]
        public abstract bool MatchNestedPatterns(BigInteger id);

        [DisplayName("matchMultipleBranches")]
        public abstract bool MatchMultipleBranches(BigInteger id);

        [DisplayName("matchNullableTuple")]
        public abstract bool MatchNullableTuple(BigInteger id);

        [DisplayName("captureVar")]
        public abstract BigInteger? CaptureVar(BigInteger id);

        [DisplayName("captureTypedInt")]
        public abstract BigInteger? CaptureTypedInt(BigInteger id);

        [DisplayName("captureNullableLeafDecl")]
        public abstract BigInteger? CaptureNullableLeafDecl(BigInteger id);

        [DisplayName("captureNullLeafWithVar")]
        public abstract BigInteger? CaptureNullLeafWithVar(BigInteger id);

        [DisplayName("captureWithOuterDesignation")]
        public abstract BigInteger? CaptureWithOuterDesignation(BigInteger id);

        [DisplayName("captureStructCopiesValue")]
        public abstract BigInteger? CaptureStructCopiesValue(BigInteger id);

        [DisplayName("switchExpression")]
        public abstract BigInteger? SwitchExpression(BigInteger id);

        [DisplayName("switchStatement")]
        public abstract BigInteger? SwitchStatement(BigInteger id);

        [DisplayName("virtualProperty")]
        public abstract bool VirtualProperty(bool boosted, bool isNull);

        [DisplayName("shortCircuitOnNull")]
        public abstract bool ShortCircuitOnNull(bool nullFirst);

        [DisplayName("stackBalanceLoop")]
        public abstract BigInteger? StackBalanceLoop();
    }

    [TestMethod]
    public void EmptyPropertyVarDiscardAndGuaranteedTypePatternsWork()
    {
        const string source = """
            using Neo.SmartContract.Framework;

            public interface ITagged { }
            public class BaseItem : ITagged { public int Id; }
            public class SubItem : BaseItem { public int Extra; }
            public struct ValBox { public int N; }

            public class PatternCoverageContract : SmartContract
            {
                public static int CheckEmptyAndDiscard(SubItem? item, ValBox box, ValBox? optBox)
                {
                    int score = 0;
                    if (item is SubItem { } s) score += s.Id;
                    if (item is BaseItem _) score += 10;
                    if (item is ITagged _) score += 100;
                    if (item is object _) score += 1000;
                    if (item is { Extra: _ }) score += 10000;
                    if (box is { } b) score += b.N;
                    if (box is ValBox _) score += 2;
                    if (box is var _) score += 3;
                    if (optBox is var copied && copied.HasValue) score += copied.Value.N;
                    return score;
                }

                public static int Run()
                {
                    var item = new SubItem { Id = 1, Extra = 5 };
                    var box = new ValBox { N = 4 };
                    ValBox? opt = new ValBox { N = 7 };
                    int a = CheckEmptyAndDiscard(item, box, opt);
                    int b = CheckEmptyAndDiscard(null, box, null);
                    return a * 100 + b;
                }
            }
            """;
        var options = TestHelper.CreateDefaultOptions();
        options.Optimize = CompilationOptions.OptimizationType.All;
        var context = TestHelper.CompileSingleContract(source, options);
        Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
        var engine = new TestEngine(true);
        var contract = engine.Deploy<SimpleIntRunContract>(context.CreateExecutable(), context.CreateManifest());
        Assert.AreEqual(new BigInteger((1 + 10 + 100 + 1000 + 10000 + 4 + 2 + 3 + 7) * 100 + (4 + 2 + 3)), contract.Run());
    }

    [TestMethod]
    public void UnsupportedRecursiveAndVarDesignationsFailCleanly()
    {
        const string positional = """
            using Neo.SmartContract.Framework;
            public class C : SmartContract
            {
                public static bool M((int A, int B) t) => t is (1, 2);
            }
            """;
        Assert.IsFalse(TestHelper.CompileSingleContract(positional).Success);

        const string tupleVar = """
            using Neo.SmartContract.Framework;
            public class C : SmartContract
            {
                public static bool M((int A, int B) t) => t is var (a, b);
            }
            """;
        Assert.IsFalse(TestHelper.CompileSingleContract(tupleVar).Success);
    }

    public abstract class SimpleIntRunContract(SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize)
    {
        [System.ComponentModel.DisplayName("run")]
        public abstract BigInteger Run();
    }
}
