// Copyright (C) 2015-2027 The Neo Project.
//
// SystemCall.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;
using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System.Linq.Expressions;
using Neo.VM;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Array = System.Array;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    private delegate void SystemCallHandler(MethodConvert methodConvert, SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments);

    private static readonly Dictionary<string, SystemCallHandler> SystemCallHandlers = [];

    static MethodConvert()
    {
        RegisterSystemCallHandlers();
    }

    private static void RegisterHandler<TResult>(Expression<Func<TResult>> expression, SystemCallHandler handler)
    {
        var key = GetKeyFromExpression(expression);
        AddHandler(key, handler);
    }

    private static void RegisterHandler<T, TResult>(Expression<Func<T, TResult>> expression, SystemCallHandler handler, string? key = null)
    {
        key ??= GetKeyFromExpression(expression, typeof(T));
        AddHandler(key, handler);
    }

    private static void RegisterHandler<T1, T2, TResult>(Expression<Func<T1, T2, TResult>> expression, SystemCallHandler handler, string? key = null)
    {
        key ??= GetKeyFromExpression(expression, typeof(T1), typeof(T2));
        AddHandler(key, handler);
    }

    private static void RegisterHandler<T1, T2, T3, TResult>(Expression<Func<T1, T2, T3, TResult>> expression, SystemCallHandler handler)
    {
        var key = GetKeyFromExpression(expression, typeof(T1), typeof(T2), typeof(T3));
        AddHandler(key, handler);
    }
    private static void RegisterHandler<T1, T2, T3, T4>(Expression<Func<T1, T2, T3, T4, bool>> expression, SystemCallHandler handler)
    {
        var key = GetKeyFromExpression(expression, typeof(T1), typeof(T2), typeof(T3), typeof(T4));
        AddHandler(key, handler);
    }

    private static void RegisterHandler<T1, T2, T3, T4, T5, TResult>(Expression<Func<T1, T2, T3, T4, T5, TResult>> expression, SystemCallHandler handler)
    {
        var key = GetKeyFromExpression(expression, typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5));
        AddHandler(key, handler);
    }

    private static void RegisterHandler<T>(Expression<Action<T>> expression, SystemCallHandler handler)
    {
        var key = GetKeyFromExpression(expression, typeof(T));
        AddHandler(key, handler);
    }

    private static void RegisterHandler<T1, T2>(Expression<Action<T1, T2>> expression, SystemCallHandler handler)
    {
        var key = GetKeyFromExpression(expression, typeof(T1), typeof(T2));
        AddHandler(key, handler);
    }

    private static void RegisterHandler<T1, T2, T3>(Expression<Action<T1, T2, T3>> expression, SystemCallHandler handler)
    {
        var key = GetKeyFromExpression(expression, typeof(T1), typeof(T2), typeof(T3));
        AddHandler(key, handler);
    }

    private static void AddHandler(string key, SystemCallHandler handler)
    {
        // Several CLR signatures intentionally share one compiler implementation (for example
        // nullable/params aliases for string.Trim and string.Split). Keep those idempotent aliases
        // while rejecting a duplicate key that would replace a different handler.
        if (SystemCallHandlers.TryGetValue(key, out var existing))
        {
            if (existing == handler && handler is not null)
                return;
            throw new InvalidOperationException($"Duplicate system call handler registration: {key}");
        }

        if (!SystemCallHandlers.TryAdd(key, handler))
            throw new InvalidOperationException($"Duplicate system call handler registration: {key}");
    }

    private static void AddAlias(string key, SystemCallHandler handler)
    {
        if (SystemCallHandlers.TryAdd(key, handler)) return;
        if (!SystemCallHandlers[key].Equals(handler))
            throw new InvalidOperationException($"Conflicting system call handler alias: {key}");
    }

    private static string GetKeyFromExpression(LambdaExpression expression, params Type[] argumentTypes)
    {
        return expression.Body switch
        {
            MethodCallExpression methodCall => GetMethodCallKey(methodCall, argumentTypes),
            MemberExpression { Member: PropertyInfo property } => $"{GetShortTypeName(property.DeclaringType!)}.{property.Name}.get",
            MemberExpression { Member: FieldInfo field } => $"{GetShortTypeName(field.DeclaringType!)}.{field.Name}",
            UnaryExpression { NodeType: ExpressionType.Convert } unaryExpression => GetUnaryExpressionKey(unaryExpression),
            IndexExpression indexExpression => GetIndexExpressionKey(indexExpression),
            _ => throw new ArgumentException("Expression must be a method call, property, field access, or special member.", nameof(expression)),
        };
    }

    private static string GetMethodCallKey(MethodCallExpression methodCall, Type[] argumentTypes)
    {
        var method = methodCall.Method;
        var declaringType = method.DeclaringType!;
        // Static method
        if (methodCall.Object == null) return GetMethodKey(method, argumentTypes);

        var methodName = method.Name;
        var paramNames = argumentTypes.Select(GetShortTypeName).ToArray();
        var parameters = paramNames.Length > 0 ? string.Join(", ", paramNames[1..]) : null;

        if (method.IsSpecialName && (methodName.StartsWith("get_Char") || methodName.StartsWith("set_Char")))
        {
            var accessorType = methodName.StartsWith("get_Char") ? "get" : "set";
            return $"{GetShortTypeName(declaringType)}.this[{parameters}].{accessorType}";
        }

        if (method.IsGenericMethod)
        {
            var containingType = GetShortTypeName(declaringType);
            var genericArguments = $"<{string.Join(", ", method.GetGenericArguments().Select(GetShortTypeName))}>";
            return $"{containingType}.{methodName}{genericArguments}({parameters})";
        }

        return $"{paramNames[0]}.{methodName}({parameters})";
    }

    private static string GetUnaryExpressionKey(UnaryExpression unaryExpression)
    {
        var operandType = GetShortTypeName(unaryExpression.Operand.Type);
        var targetType = GetShortTypeName(unaryExpression.Type);
        return unaryExpression.Method!.Name == "op_Implicit"
            ? $"{targetType}.implicit operator {targetType}({operandType})"
            : $"{operandType}.explicit operator {targetType}({operandType})";
    }

    private static string GetIndexExpressionKey(IndexExpression indexExpression)
    {
        var indexParams = string.Join(", ", indexExpression.Arguments.Select(arg => GetShortTypeName(arg.Type)));
        return $"{GetShortTypeName(indexExpression.Object!.Type)}.this[{indexParams}].get";
    }

    private static string GetMethodKey(MethodInfo method, Type[] argumentTypes)
    {
        var declaringType = method.DeclaringType!;
        var containingType = GetShortTypeName(declaringType);
        var parameters = string.Join(", ", argumentTypes.Select(GetShortTypeName));

        switch (method.IsSpecialName)
        {
            case true when method.Name.StartsWith("get_Char") || method.Name.StartsWith("set_Char"):
                {
                    var accessorType = method.Name.StartsWith("get_Char") ? "get" : "set";
                    return $"{containingType}.this[{parameters}].{accessorType}";
                }
            case true when method.Name.StartsWith("op_"):
                {
                    var operatorName = GetOperatorName(method.Name);
                    if (operatorName is "implicit operator" or "explicit operator")
                    {
                        var returnType = GetShortTypeName(method.ReturnType);
                        return $"{containingType}.{operatorName} {returnType}({parameters})";
                    }
                    return $"{containingType}.{operatorName}({parameters})";
                }
            default:
                {
                    var genericArguments = method.IsGenericMethod
                        ? $"<{string.Join(", ", method.GetGenericArguments().Select(GetShortTypeName))}>"
                        : "";

                    return $"{containingType}.{method.Name}{genericArguments}({parameters})";
                }
        }
    }

    private static string GetShortTypeName(Type type)
    {
        if (type.IsArray)
        {
            return GetShortTypeName(type.GetElementType()!) + "[]";
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>))
        {
            return GetShortTypeName(type.GetGenericArguments()[0]) + "?";
        }

        return type switch
        {
            _ when type == typeof(int) => "int",
            _ when type == typeof(long) => "long",
            _ when type == typeof(short) => "short",
            _ when type == typeof(byte) => "byte",
            _ when type == typeof(bool) => "bool",
            _ when type == typeof(string) => "string",
            _ when type == typeof(char) => "char",
            _ when type == typeof(void) => "void",
            _ when type == typeof(object) => "object",
            _ when type == typeof(sbyte) => "sbyte",
            _ when type == typeof(uint) => "uint",
            _ when type == typeof(ulong) => "ulong",
            _ when type == typeof(ushort) => "ushort",
            // _ when type == typeof(byte[]) => "byte[]",
            _ when type == typeof(BigInteger) => "System.Numerics.BigInteger",
            _ when type == typeof(BitOperations) => "System.Numerics.BitOperations",
            _ when type == typeof(Array) => "System.Array",
            _ when type == typeof(Math) => "System.Math",
            _ when type == typeof(Type) => "System.Type",
            _ when type == typeof(Enum) => "System.Enum",
            _ when type.IsGenericType => $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(GetShortTypeName))}>",
            _ => type.Name,
        };
    }

    private static string GetOperatorName(string methodName)
    {
        return methodName switch
        {
            "op_Implicit" => "implicit operator",
            "op_Explicit" => "explicit operator",
            _ => methodName.StartsWith("op_") ? methodName[3..] : methodName
        };
    }

    /// <summary>
    /// Attempts to process system constructors. Performs different processing operations based on the method symbol.
    /// </summary>
    /// <param name="model">The semantic model used to obtain detailed information about the symbol.</param>
    /// <param name="symbol">The method symbol to be processed.</param>
    /// <param name="arguments">A list of syntax nodes representing the arguments of the method.</param>
    /// <returns>True if system constructors are successfully processed; otherwise, false.</returns>
    private bool TryProcessSystemConstructors(SemanticModel model, IMethodSymbol symbol, IReadOnlyList<ArgumentSyntax> arguments)
    {
        if (symbol.ContainingType is not { } containingType)
            return false;

        if (containingType.DeclaringSyntaxReferences.IsEmpty &&
            containingType.IsSubclassOf(nameof(Exception), includeThisClass: true))
        {
            switch (arguments.Count)
            {
                case 0:
                    Push("exception");
                    break;
                case 1:
                    ConvertExpression(model, arguments[0].Expression);
                    break;
                default:
                    throw new CompilationException(arguments[1], DiagnosticId.MultiplyThrows, "Only a single parameter is supported for exceptions.");
            }
            return true;
        }

        if (TryProcessStringConstructor(model, symbol, arguments))
            return true;

        if (containingType.ToString() == "System.Text.StringBuilder")
        {
            HandleStringBuilderConstructor(this, model, symbol, null, arguments);
            return true;
        }

        switch (symbol.ToString())
        {
            //For the BigInteger(byte[]) constructor, prepares method arguments and changes the return type to integer.
            case "System.Numerics.BigInteger.BigInteger(byte[])":
                PrepareArgumentsForMethod(model, symbol, arguments);
                ChangeType(VM.Types.StackItemType.Integer);
                return true;
            //For other constructors, such as List<T>(), return processing failure.
            default:
                return false;
        }
    }

    /// <summary>
    /// Attempts to process system methods. Performs different processing operations based on the method symbol.
    /// </summary>
    /// <param name="model">The semantic model used to obtain detailed information about the symbol.</param>
    /// <param name="symbol">The method symbol to be processed.</param>
    /// <param name="instanceExpression">The instance expression representing the instance of method invocation, if any.</param>
    /// <param name="arguments">A list of syntax nodes representing the arguments of the method.</param>
    /// <returns>True if system methods are successfully processed; otherwise, false.</returns>
    private bool TryProcessSystemMethods(SemanticModel model, IMethodSymbol symbol, ExpressionSyntax? instanceExpression, IReadOnlyList<SyntaxNode>? arguments)
    {
        // if calling ExecutionEngine.Assert(bool, string), use JMPIF + ABORTMSG
        // in order to save GAS and for safety.
        // It is possible to have non UTF-8 string in the message, and ASSERTMSG fails
        // no matter the asserted condition is true or not
        if (symbol.Name == "Assert" && symbol.Parameters.Length == 2
         && symbol.Parameters[0].Type.ToString() == "bool"
         && symbol.Parameters[1].Type.ToString() == "string"
         && symbol.ContainingNamespace.ToString() == "Neo.SmartContract.Framework")
        {
            using var tempScope = PreserveAnonymousVariables();
            JumpTarget continueExecution = new();

            byte conditionSlot = AddAnonymousVariable();
            byte messageSlot = AddAnonymousVariable();
            foreach (SyntaxNode argument in arguments!)
            {
                if (model.GetOperation(argument) is not IArgumentOperation { Parameter: { } parameter }
                    || parameter.Ordinal is < 0 or > 1)
                    throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, "Unable to bind Assert argument.");

                ConvertExpression(model, ExtractExpression(argument));
                AccessSlot(OpCode.STLOC, parameter.Ordinal == 0 ? conditionSlot : messageSlot);
            }

            AccessSlot(OpCode.LDLOC, conditionSlot);
            Jump(OpCode.JMPIF_L, continueExecution);
            AccessSlot(OpCode.LDLOC, messageSlot);
            AbortMsg();
            continueExecution.Instruction = Nop();
            return true;
        }

        //If the method belongs to a delegate and the method name is "Invoke",
        //calls the PrepareArgumentsForMethod method with CallingConvention.Cdecl convention and changes the return type to integer.
        //Example: Func<int, int, int>(privateSum).Invoke(a, b);
        //see ~/tests/Neo.Compiler.CSharp.TestContracts/Contract_Delegate.cs
        if (symbol.ContainingType.TypeKind == TypeKind.Delegate && symbol.Name == "Invoke")
        {
            var savedByRefParameters = arguments is not null
                ? SaveRecursiveByRefParameters(model, symbol, arguments)
                : [];
            if (arguments is not null)
                PrepareArgumentsForMethod(model, symbol, arguments, CallingConvention.Cdecl);
            if (instanceExpression is not null)
                ConvertExpression(model, instanceExpression);
            else
                // Conditional access has already evaluated the receiver below the arguments.
                HandleInstanceOnStack(symbol, true, CallingConvention.Cdecl);
            Instruction callInstruction = CallA();
            callInstruction.IndirectCallSignature = new IR.IrCallSignature(symbol.Parameters.Length, !symbol.ReturnsVoid);
            _delegateCallSignatures[callInstruction] = (symbol.Parameters.Length, !symbol.ReturnsVoid);
            if (savedByRefParameters.Count > 0)
            {
                EmitOutStaticFieldSync(symbol.Parameters, skipBoundInstanceParams: true);
                GetCurrentOutStaticFieldSyncScope().Clear();
                RestoreRecursiveByRefParameters(savedByRefParameters);
            }
            return true;
        }

        if (symbol.ContainingType.SpecialType == SpecialType.System_Enum)
        {
            if (symbol.IsGenericMethod && symbol.Name == "Parse")
            {
                if (symbol.Parameters.Length == 1)
                    HandleEnumParseGeneric(this, model, symbol, instanceExpression, arguments);
                else
                    HandleEnumParseGenericIgnoreCase(this, model, symbol, instanceExpression, arguments);
                return true;
            }

            if (symbol.IsGenericMethod && symbol.Name == "TryParse")
            {
                if (symbol.Parameters.Length == 2)
                    HandleEnumTryParseGeneric(this, model, symbol, instanceExpression, arguments);
                else
                    HandleEnumTryParseGenericIgnoreCase(this, model, symbol, instanceExpression, arguments);
                return true;
            }

            if (symbol.IsGenericMethod && symbol.Name == "GetValues")
            {
                HandleEnumGetValuesGeneric(this, model, symbol, instanceExpression, arguments);
                return true;
            }

            if (symbol.IsGenericMethod && symbol.Name == "GetNames")
            {
                HandleEnumGetNamesGeneric(this, model, symbol, instanceExpression, arguments);
                return true;
            }

            if (symbol.Name == "HasFlag" && symbol.Parameters.Length == 1)
            {
                HandleEnumHasFlag(this, model, symbol, instanceExpression, arguments);
                return true;
            }

            if (symbol.Name == "ToString" && symbol.Parameters.Length == 0 && instanceExpression is not null)
            {
                HandleEnumToString(this, model, symbol, instanceExpression, arguments);
                return true;
            }
        }

        if (symbol.Name == "Equals" && instanceExpression is not null && arguments is not null
            && symbol.ContainingType.IsTupleType && symbol.Parameters is [{ Type.IsTupleType: true }])
        {
            HandleTupleEquals(this, model, symbol, instanceExpression, arguments);
            return true;
        }

        if (symbol.Name == "Equals" && symbol.ContainingType.SpecialType == SpecialType.System_ValueType
            && instanceExpression is not null && arguments is [ArgumentSyntax equalsArgument]
            && model.GetTypeInfo(instanceExpression).Type is INamedTypeSymbol { IsTupleType: false } structType
            && structType.IsStructArray())
        {
            HandleStructEquals(this, model, symbol, instanceExpression, equalsArgument, structType);
            return true;
        }

        if (TryProcessSpanMember(model, symbol, instanceExpression, arguments))
            return true;

        var key = symbol.ToString()!.Replace("out ", "");
        key = (from parameter in symbol.Parameters let parameterType = parameter.Type.ToString() where !parameter.Type.IsValueType && parameterType!.EndsWith('?') select parameterType).Aggregate(key, (current, parameterType) => current.Replace(parameterType, parameterType[..^1]));
        if (key == "string.ToString()") key = "object.ToString()";
        if (key.StartsWith("System.Enum.GetName<")) key = "System.Enum.GetName<>()";
        if (key.StartsWith("System.Enum.GetName(")) key = "System.Enum.GetName()";
        if (symbol.IsGenericMethod && symbol.ContainingType.SpecialType == SpecialType.System_Array) key = symbol.OriginalDefinition.ToString()!;
        if (SystemCallHandlers.TryGetValue(key, out var handler))
        {
            handler(this, model, symbol, instanceExpression, arguments);
            return true;
        }

        if (TryProcessNullableMember(model, symbol, instanceExpression, arguments))
            return true;

        // A member declared by an exception type that comes from metadata: inside a
        // contract an exception is represented by its message (a ByteString), both when
        // the contract throws it and when the VM hands it to a catch handler. Message and
        // ToString() are that ByteString itself; any other member has no value to read,
        // and the virtual call would only fault at runtime. Without an instance
        // expression the receiver is already on the stack (conditional access).
        if (!symbol.IsStatic && symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty
            && symbol.ContainingType.IsSubclassOf(nameof(Exception), includeThisClass: true))
        {
            // Message is reached through its accessor (get_Message).
            if (symbol.Parameters.Length == 0
                && (symbol.Name == "ToString" || symbol.AssociatedSymbol is IPropertySymbol { Name: "Message" }))
            {
                if (instanceExpression is not null)
                    ConvertExpression(model, instanceExpression);
                return true;
            }
            throw new CompilationException(instanceExpression, DiagnosticId.ExternMethod, $"Unknown method: {symbol}");
        }

        // typeof(T) is lowered to a ByteString naming the type, so a System.Type value has
        // no members to read. Non-virtual members already fail with "Unknown method"; a
        // virtual one (Name, FullName, ToString(), ...) would dispatch through a vtable
        // that does not exist and fault at runtime, so report it the same way.
        if (!symbol.IsStatic && symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty
            && symbol.ContainingType.ToString() is "System.Type" or "System.Reflection.MemberInfo")
            throw new CompilationException(instanceExpression, DiagnosticId.ExternMethod, $"Unknown method: {symbol}");
        return false;
    }

    private bool TryProcessSpanMember(
        SemanticModel model,
        IMethodSymbol symbol,
        ExpressionSyntax? instanceExpression,
        IReadOnlyList<SyntaxNode>? arguments)
    {
        if (!symbol.ContainingType.IsSpanType())
            return false;

        if (symbol.IsStatic)
        {
            if (symbol.Name != "get_Empty" || symbol.Parameters.Length != 0)
                return false;

            PushDefault(symbol.ContainingType);
            return true;
        }

        if (instanceExpression is null)
            return false;

        switch (symbol.Name)
        {
            case "get_Length" when symbol.Parameters.Length == 0:
                ConvertExpression(model, instanceExpression);
                Size();
                return true;
            case "get_IsEmpty" when symbol.Parameters.Length == 0:
                ConvertExpression(model, instanceExpression);
                Size();
                Push(0);
                AddInstruction(OpCode.NUMEQUAL);
                return true;
            case "ToArray" when symbol.Parameters.Length == 0 && (symbol.ContainingType.IsReadOnlySpanOfByte() || symbol.ContainingType.IsSpanOfByte()):
                {
                    ConvertExpression(model, instanceExpression);
                    byte sourceSlot = AddAnonymousVariable();
                    EmitByteBufferCopy(sourceSlot);
                    RemoveAnonymousVariable(sourceSlot);
                    return true;
                }
            case "get_Item" when symbol.Parameters.Length == 1 && arguments is [var indexArg] && symbol.ContainingType.IsReadOnlySpanOfByte():
                ConvertExpression(model, instanceExpression);
                ConvertExpression(model, ExtractExpression(indexArg));
                PickItem();
                return true;
            default:
                return false;
        }
    }
}
