// Copyright (C) 2015-2026 The Neo Project.
//
// UnsupportedSyntaxAnalyzerUnitTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VerifyCS = Microsoft.CodeAnalysis.CSharp.Testing.MSTest.AnalyzerVerifier<
    Neo.SmartContract.Analyzer.UnsupportedSyntaxAnalyzer>;

namespace Neo.SmartContract.Analyzer.UnitTests;

[TestClass]
public class UnsupportedSyntaxAnalyzerUnitTests
{
    [TestMethod]
    public async Task UnsafeCode_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       void M()
                       {
                           {|#0:unsafe
                           {
                               int value = 0;
                           }|}
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.UnsafeCodeRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task AnonymousMethod_IsFlagged()
    {
        var test = """
                   using System;

                   class Test
                   {
                       void M()
                       {
                           Action action = {|#0:delegate { }|};
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AnonymousMethodRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task AsyncAwait_IsFlagged()
    {
        var test = """
                   using System.Threading.Tasks;

                   class Test
                   {
                       public {|#0:async|} Task Foo()
                       {
                           {|#1:await Task.Delay(1)|};
                       }
                   }
                   """;

        var expected = new[]
        {
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AsyncMethodRuleId).WithLocation(0),
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AwaitExpressionRuleId).WithLocation(1),
        };

        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task QueryExpression_IsFlagged()
    {
        var test = """
                   using System.Linq;

                   class Test
                   {
                       void M()
                       {
                           var numbers = new[] { 1, 2, 3 };
                           var evens = {|#0:from n in numbers
                                         where n % 2 == 0
                                         select n|};
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.QueryExpressionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task DynamicBinding_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       {|#0:dynamic|} value = null;
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.DynamicBindingRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task DynamicIdentifiers_AreAllowed()
    {
        var test = """
                   class Test
                   {
                       private int @dynamic = 1;

                       int GetValue()
                       {
                           int dynamic = this.@dynamic;
                           return dynamic;
                       }
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task IteratorBlock_IsFlagged()
    {
        var test = """
                   using System.Collections.Generic;

                   class Test
                   {
                       IEnumerable<int> Run()
                       {
                           {|#0:yield return 1;|}
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.IteratorRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task PatternMatching_IsAllowed()
    {
        var test = """
                   class Test
                   {
                       bool IsInt(object value) => {|#0:value is int n|};
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task PatternMatching_InSwitchStatement_IsAllowed()
    {
        var test = """
                   class Test
                   {
                       int Parse(object value)
                       {
                           switch (value)
                           {
                               case {|#0:int number|}:
                                   return number;
                               default:
                                   return 0;
                           }
                       }
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task ExceptionFilter_IsFlagged()
    {
        var test = """
                   using System;

                   class Test
                   {
                       void M()
                       {
                           try
                           {
                           }
                           catch (Exception ex) {|#0:when (ex != null)|}
                           {
                           }
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.ExceptionFilterRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task RangeExpression_IsAllowed()
    {
        var test = """
                   class Test
                   {
                       int[] Slice(int[] items) => items[{|#0:1..^1|}];
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task NonCapturingLocalFunction_IsAllowed()
    {
        var test = """
                   using System;

                   class Test
                   {
                       int Outer(int x)
                       {
                           int Add(int a, int b) => a + b;
                           static int Double(int v) => v * 2;
                           Func<int, int> outerAdder = delta => x + delta;
                           return Double(Add(x, 1)) + outerAdder(2);
                       }
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task CapturingLocalFunction_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       int Outer(int offset)
                       {
                           {|#0:int Add(int value)
                           {
                               return value + offset;
                           }|}
                           return Add(1);
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task ThisCapturingLocalFunction_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       int _offset;

                       int Outer()
                       {
                           {|#0:int Add(int value) => value + _offset;|}
                           return Add(1);
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task GenericLocalFunction_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       int Outer(int value)
                       {
                           {|#0:T Identity<T>(T input) => input;|}
                           return Identity(value);
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task WriteOnlyCapturingLocalFunction_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       int Outer()
                       {
                           int value = 0;
                           {|#0:void Set()
                           {
                               value = 5;
                           }|}
                           Set();
                           return value;
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task LocalFunctionInGenericMethod_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       T Echo<T>(T value)
                       {
                           {|#0:static T Wrap(T input) => input;|}
                           return Wrap(value);
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task LocalFunctionInGenericType_IsFlagged()
    {
        var test = """
                   class Box<T>
                   {
                       T MakeDefault()
                       {
                           {|#0:static T Wrap() => default!;|}
                           return Wrap();
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task AsyncLocalFunction_IsFlagged()
    {
        var test = """
                   using System.Threading.Tasks;

                   class Test
                   {
                       void Outer()
                       {
                           {|#0:static async Task Work()
                           {
                               await Task.CompletedTask;
                           }|}
                           _ = Work();
                       }
                   }
                   """;

        var expected = new[]
        {
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0),
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AwaitExpressionRuleId).WithSpan(9, 13, 9, 37)
        };
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task ExternLocalFunction_IsFlagged()
    {
        var test = """
                   using System.Runtime.InteropServices;

                   class Test
                   {
                       int Outer()
                       {
                           {|#0:[DllImport("native")]
                           static extern int NativeCall();|}
                           return NativeCall();
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task RefReadonlyLocalFunction_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       int Outer(int x)
                       {
                           {|#0:ref readonly int Select(ref int value) => ref value;|}
                           return Select(ref x);
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.LocalFunctionRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task AwaitUsing_IsFlagged()
    {
        var test = """
                   using System;
                   using System.Threading.Tasks;

                   class Disposable : IAsyncDisposable
                   {
                       public ValueTask DisposeAsync() => new ValueTask();
                   }

                   class Test
                   {
                       public {|#1:async|} Task Run()
                       {
                           {|#0:await|} using var disposable = new Disposable();
                       }
                   }
                   """;

        var expected = new[]
        {
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AwaitExpressionRuleId).WithLocation(0),
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AsyncMethodRuleId).WithLocation(1),
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.UsingStatementRuleId).WithSpan(13, 15, 13, 20)
        };

        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task UsingStatement_IsFlagged()
    {
        var test = """
                   using System;

                   class Disposable : IDisposable
                   {
                       public void Dispose() { }
                   }

                   class Test
                   {
                       public void Run()
                       {
                           {|#0:using|} (var disposable = new Disposable())
                           {
                           }
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.UsingStatementRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task UsingDeclaration_IsFlagged()
    {
        var test = """
                   using System;

                   class Disposable : IDisposable
                   {
                       public void Dispose() { }
                   }

                   class Test
                   {
                       public void Run()
                       {
                           {|#0:using|} var disposable = new Disposable();
                       }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.UsingStatementRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task InParameter_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       void Run({|#0:in|} int value) { }
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.RefReadonlyParameterRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task RefLocal_IsAllowed()
    {
        var test = """
                   class Test
                   {
                       void M(int[] items)
                       {
                           {|#0:ref int|} value = {|#1:ref items[0]|};
                       }
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task AwaitForeach_IsFlagged()
    {
        var test = """
                   using System.Collections.Generic;
                   using System.Threading.Tasks;

                   class Test
                   {
                       public {|#0:async|} Task Run(IAsyncEnumerable<int> source)
                       {
                           {|#1:await|} foreach (var item in source)
                           {
                           }
                       }
                   }
                   """;

        var expected = new[]
        {
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AsyncMethodRuleId).WithLocation(0),
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.AwaitForEachRuleId).WithLocation(1),
        };

        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task NativeInt_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       {|#0:nint|} Field;
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.NativeIntRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task GlobalUsing_IsFlagged()
    {
        var test = """
                   {|#0:global|} using System;
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.GlobalUsingRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task TopLevelStatement_IsFlagged()
    {
        var test = """
                   {|#0:System.Console.WriteLine("hi");|}
                   """;

        var expected = new DiagnosticResult[]
        {
            VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.TopLevelStatementRuleId).WithLocation(0),
            DiagnosticResult.CompilerError("CS8805").WithSpan(1, 1, 1, 32),
        };

        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task FunctionPointer_IsFlagged()
    {
        var test = """
                   unsafe class Test
                   {
                       {|#0:delegate* managed<int, void>|} Ptr;
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.FunctionPointerRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task ListPatternOnArray_IsAllowed()
    {
        var test = """
                   class Test
                   {
                       bool IsMatch(int[] values) => values is [1, .. _] or [.., > 3] or [];
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task ListPatternCapturingSlice_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       bool IsMatch(int[] values) => values is [1, .. var rest] && rest.Length > 0;
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.ListPatternRuleId).WithSpan(3, 45, 3, 61);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task ListPatternOnString_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       bool IsMatch(string value) => value is ['a', ..];
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.ListPatternRuleId).WithSpan(3, 44, 3, 53);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task Utf8Literal_IsFlagged()
    {
        var test = """
                   using System;

                   class Test
                   {
                       ReadOnlySpan<byte> Data => {|#0:"neo"u8|};
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.Utf8LiteralRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task DefaultInterfaceMethod_IsAllowed()
    {
        var test = """
                   interface ITest
                   {
                       void Foo() { }
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task ExpressionBodiedDefaultInterfaceMethod_IsAllowed()
    {
        var test = """
                   interface ITest
                   {
                       int Foo() => 1;
                   }
                   """;

        await VerifyCS.VerifyAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task FileLocalType_IsFlagged()
    {
        var test = """
                   {|#0:file|} class LocalType {}
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.FileLocalTypeRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task RefReadonlyParameter_IsFlagged()
    {
        var test = """
                   class Test
                   {
                       void M({|#0:ref|} readonly int value) {}
                   }
                   """;

        var expected = VerifyCS.Diagnostic(UnsupportedSyntaxAnalyzer.RefReadonlyParameterRuleId).WithLocation(0);
        await VerifyCS.VerifyAnalyzerAsync(test, expected);
    }

    [TestMethod]
    public async Task DelegateReadOnlyParameters_AreAllowed()
    {
        var test = """
                   class Test
                   {
                       delegate int ReadIn(in int value);
                       delegate int ReadRefReadonly(ref readonly int value);
                   }
                   """;

        await VerifyPreviewAnalyzerAsync(test);
    }

    [TestMethod]
    public async Task LambdaReadOnlyParameters_AreAllowed()
    {
        var test = """
                   class Test
                   {
                       delegate int ReadIn(in int value);
                       delegate int ReadRefReadonly(ref readonly int value);

                       int Run(int value)
                       {
                           ReadIn read = (in current) => current;
                           ReadIn scopedRead = (scoped in current) => current;
                           ReadRefReadonly readonlyRead = (ref readonly current) => current;
                           return read(value) + scopedRead(value) + readonlyRead(value);
                       }
                   }
                   """;

        await VerifyPreviewAnalyzerAsync(test);
    }

    private static Task VerifyPreviewAnalyzerAsync(string test)
    {
        var verifier = new PreviewAnalyzerTest
        {
            TestCode = test
        };
        return verifier.RunAsync();
    }

    private sealed class PreviewAnalyzerTest : CSharpAnalyzerTest<UnsupportedSyntaxAnalyzer, DefaultVerifier>
    {
        protected override ParseOptions CreateParseOptions()
        {
            return ((CSharpParseOptions)base.CreateParseOptions()).WithLanguageVersion(LanguageVersion.Preview);
        }
    }
}
