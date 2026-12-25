# C# 12 Syntax Checklist

Reference: https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-12

C# 12 introduced several language features. The following probes capture their current support status.
`supported` means the compiler accepts the syntax and the implementation is intended as supported surface area.

### primary_constructors - Primary constructors

Status: supported
Scope: class
Notes: Primary constructors compile, but constructor parameters are not persisted automatically. Roslyn synthesizes the primary constructor body before Neo compiles the class.
```csharp
public class Wallet(string owner) : SmartContract.Framework.SmartContract
{
    public string Owner => owner;
}
```

### collection_expressions - Collection expressions

Status: supported
Scope: method
Notes: Collection expressions with explicit elements are supported for arrays, jagged arrays, byte arrays, and Neo framework `List<T>` values, and they are covered by runtime tests.
```csharp
int[] numbers = [1, 2, 3];
```

### collection_expression_spread_elements - Collection expressions with spread elements

Status: supported
Scope: class
Notes: Spread elements such as `[..values]` are supported for arrays, byte arrays, Neo framework `List<T>`, and spans (`Span<T>` and `ReadOnlySpan<T>`), preserving left-to-right evaluation order and struct value semantics. Spread construction is supported for `Span<T>`, while mutable `Span<T>` indexing remains unsupported and is tracked separately. Converting `string` to `ReadOnlySpan<char>` and spreading `string` directly into `char[]` are rejected at compile time because NeoVM strings are UTF-8 `ByteString` values rather than UTF-16 `char` sequences; use `char[]` or `ReadOnlySpan<byte>` / UTF-8 literals instead.
```csharp
public static int[] Clone(int[] values)
{
    return [..values];
}
```

### ref_readonly_parameters - `ref readonly` parameters

Status: unsupported
Scope: method
Notes: Declaring `ref readonly` parameters requires the C# 12 compiler pipeline. Roslyn enforces the `ref readonly` parameter semantics while Neo consumes the lowered signature.
```csharp
public static int Double(ref readonly int value) => value * 2;
```

### alias_any_type - Alias to any type pattern

Status: supported
Scope: file
Notes: Type aliases for tuples compile and can be used in method signatures. Roslyn resolves alias-any-type definitions and Neo consumes the emitted metadata.
```csharp
using Pair = (int left, int right);

namespace Neo.Compiler.CSharp.TestContracts;

public class AliasSample : SmartContract.Framework.SmartContract
{
    public static int Sum(Pair pair) => pair.left + pair.right;
}
```

### inline_arrays - Inline arrays

Status: supported
Scope: class
Notes: Inline array declarations compile with the associated attribute. Roslyn applies the inline array attribute and members before Neo compiles the struct.
```csharp
[System.Runtime.CompilerServices.InlineArray(4)]
public struct Buffer4
{
    private int _element0;
}
```

### experimental_attribute - Experimental attribute

Status: supported
Scope: class
Notes: The `Experimental` attribute compiles and can annotate APIs. Roslyn merely records the Experimental attribute metadata; Neo does not interpret it specially.
```csharp
[System.Diagnostics.CodeAnalysis.Experimental("DemoFeature")]
public class PreviewFeature : Neo.SmartContract.Framework.SmartContract
{
    public static void Call() { }
}
```

### interceptors - Interceptors

Status: unsupported
Scope: class
Notes: Method interceptors require preview compiler support and fail to compile. Roslyn handles interceptor rewrites, but Neo does not support the generated hook points.
```csharp
using System.Runtime.CompilerServices;

public static partial class Logger
{
    [InterceptsLocation("Contract.cs", 1, 1)]
    public static void Intercept()
    {
        Neo.SmartContract.Framework.Services.Runtime.Log("intercept");
    }
}
```

### primary_constructor_structs - Struct primary constructors

Status: supported
Scope: class
Notes: Structs can declare primary constructors with parameter lists.
```csharp
public readonly struct Coordinate(int X, int Y);
```

### default_lambda_parameters - Default lambda parameters

Status: supported
Scope: method
Notes: Lambdas can specify default argument values. Roslyn supplies default values when emitting the lambda method so Neo sees a normal delegate.
```csharp
var increment = (int value, int delta = 1) => value + delta;
int result = increment(5);
```

### params_spans - `params` spans

Status: supported
Scope: class
Notes: Methods can accept `params ReadOnlySpan<T>` arguments.
```csharp
public static int Sum(params ReadOnlySpan<int> values)
{
    int total = 0;
    foreach (var value in values)
    {
        total += value;
    }

    return total;
}
```
