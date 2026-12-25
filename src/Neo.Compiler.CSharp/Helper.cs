// Copyright (C) 2015-2026 The Neo Project.
//
// Helper.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using Microsoft.CodeAnalysis;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Neo.Compiler
{
    static class Helper
    {
        public static byte[] HexToBytes(this string hex, bool removePrefix)
        {
            ReadOnlySpan<char> s = hex;
            if (removePrefix && hex.StartsWith("0x"))
                s = s[2..];
            return Convert.FromHexString(s);
        }

        public static bool IsSubclassOf(this ITypeSymbol type, string baseTypeName, bool includeThisClass = false)
        {
            ITypeSymbol? baseType = includeThisClass ? type : type.BaseType;
            while (baseType is not null)
            {
                if (baseType.Name == baseTypeName)
                    return true;
                baseType = baseType.BaseType;
            }
            return false;
        }

        public static bool IsFrameworkInitialValueAttribute(this ITypeSymbol? type, INamedTypeSymbol? frameworkAttribute)
        {
            if (frameworkAttribute is null) return false;
            for (; type is not null; type = type.BaseType)
                if (SymbolEqualityComparer.Default.Equals(type, frameworkAttribute))
                    return true;
            return false;
        }

        public static bool IsVirtualMethod(this IMethodSymbol method)
        {
            // Records and value types keep their existing direct override calls and field layout.
            return method.IsAbstract || method.IsVirtual
                || (method.IsOverride && !method.ContainingType.IsRecord && !method.ContainingType.IsValueType);
        }

        public static bool IsInternalCoreMethod(this IMethodSymbol method)
        {
            return method.Name switch
            {
                "_initialize" => true,
                "_deploy" => true,
                _ => false,
            };
        }

        public static ContractParameterType GetContractParameterType(this ITypeSymbol type)
        {
            ThrowIfUnsupportedContractType(type);

            // Unwrap Nullable<T> and ignore nullable reference annotations for ABI classification.
            type = NormalizeAbiType(type);

            if (type is IArrayTypeSymbol arrayType)
                return arrayType.Rank == 1 && arrayType.ElementType.SpecialType == SpecialType.System_Byte
                    ? ContractParameterType.ByteArray
                    : ContractParameterType.Array;

            switch (type.ToString())
            {
                case "void": return ContractParameterType.Void;
                case "bool": return ContractParameterType.Boolean;
                case "char": return ContractParameterType.Integer;
                case "sbyte": return ContractParameterType.Integer;
                case "byte": return ContractParameterType.Integer;
                case "short": return ContractParameterType.Integer;
                case "ushort": return ContractParameterType.Integer;
                case "int": return ContractParameterType.Integer;
                case "uint": return ContractParameterType.Integer;
                case "long": return ContractParameterType.Integer;
                case "ulong": return ContractParameterType.Integer;
                case "string": return ContractParameterType.String;
                case "byte[]": return ContractParameterType.ByteArray;
                case "object": return ContractParameterType.Any;
                case "Neo.Cryptography.ECC.ECPoint": // Old Neo.SmartContract.Framework
                case "Neo.SmartContract.Framework.ECPoint": return ContractParameterType.PublicKey;
                case "Neo.SmartContract.Framework.ByteString": return ContractParameterType.ByteArray;
                case "Neo.UInt160": // Old Neo.SmartContract.Framework
                case "Neo.SmartContract.Framework.UInt160": return ContractParameterType.Hash160;
                case "Neo.UInt256": // Old Neo.SmartContract.Framework
                case "Neo.SmartContract.Framework.UInt256": return ContractParameterType.Hash256;
                case "System.Numerics.BigInteger": return ContractParameterType.Integer;
            }
            if (type.IsReadOnlySpanOfByte()) return ContractParameterType.ByteArray;
            if (type.IsFrameworkType("Map", 2)) return ContractParameterType.Map;
            if (type.IsFrameworkType("List", 1)) return ContractParameterType.Array;
            if (type.TypeKind == TypeKind.Enum) return ContractParameterType.Integer;
            if (type.AllInterfaces.Any(p => p.Name == nameof(scfx::Neo.SmartContract.Framework.IApiInterface)))
                return ContractParameterType.InteropInterface;
            if (type.IsValueType) return ContractParameterType.Array;
            return ContractParameterType.Any;
        }

        internal static bool IsReadOnlySpanOfByte(this ITypeSymbol? type) =>
            type is INamedTypeSymbol { Name: "ReadOnlySpan", Arity: 1 } namedType
            && namedType.ContainingNamespace.ToDisplayString() == "System"
            && namedType.TypeArguments[0].SpecialType == SpecialType.System_Byte;

        internal static bool IsSpanOfByte(this ITypeSymbol? type) =>
            type is INamedTypeSymbol { Name: "Span", Arity: 1 } namedType
            && namedType.ContainingNamespace.ToDisplayString() == "System"
            && namedType.TypeArguments[0].SpecialType == SpecialType.System_Byte;

        internal static bool IsSpanType(this ITypeSymbol? type) =>
            type is INamedTypeSymbol { Name: "Span" or "ReadOnlySpan", Arity: 1 } namedType
            && namedType.ContainingNamespace.ToDisplayString() == "System";

        public static bool IsFrameworkType(this ITypeSymbol type, string name, int arity)
        {
            return type is INamedTypeSymbol namedType
                && namedType.Name == name
                && namedType.Arity == arity
                && namedType.ContainingNamespace.ToDisplayString() == "Neo.SmartContract.Framework"
                && namedType.ContainingAssembly.Name == typeof(scfx::Neo.SmartContract.Framework.Map<,>).Assembly.GetName().Name;
        }

        public static bool IsValidType(this ITypeSymbol type)
        {
            if (!IsSupportedContractType(type))
                return false;

            return IsSupportedContractType(NormalizeAbiType(type));
        }

        private static ITypeSymbol NormalizeAbiType(ITypeSymbol type) =>
            type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } namedType
                ? namedType.TypeArguments[0]
                : type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

        private static void ThrowIfUnsupportedContractType(ITypeSymbol type)
        {
            if (type.IsValidType())
                return;

            throw new CompilationException(type, DiagnosticId.SyntaxNotSupported, $"Type '{type}' is not supported in contract ABI.");
        }

        private static bool IsSupportedContractType(ITypeSymbol type)
        {
            if (type.SpecialType is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal)
                return false;

            if (type is not INamedTypeSymbol namedType)
                return true;

            var originalDefinition = namedType.OriginalDefinition.ToString();
            return originalDefinition is not ("System.Threading.Tasks.Task"
                or "System.Threading.Tasks.Task<TResult>"
                or "System.Threading.Tasks.ValueTask"
                or "System.Threading.Tasks.ValueTask<TResult>"
                or "System.Collections.Generic.IAsyncEnumerable<T>");
        }

        public static StackItemType GetStackItemType(this ITypeSymbol type)
        {
            return type.SpecialType switch
            {
                SpecialType.System_Boolean => StackItemType.Boolean,
                SpecialType.System_Char => StackItemType.Integer,
                SpecialType.System_SByte => StackItemType.Integer,
                SpecialType.System_Byte => StackItemType.Integer,
                SpecialType.System_Int16 => StackItemType.Integer,
                SpecialType.System_UInt16 => StackItemType.Integer,
                SpecialType.System_Int32 => StackItemType.Integer,
                SpecialType.System_UInt32 => StackItemType.Integer,
                SpecialType.System_Int64 => StackItemType.Integer,
                SpecialType.System_UInt64 => StackItemType.Integer,
                SpecialType.System_String => StackItemType.ByteString,
                _ => type.Name switch
                {
                    "byte[]" => StackItemType.Buffer,
                    nameof(BigInteger) => StackItemType.Integer,
                    nameof(ByteString) => StackItemType.ByteString,
                    _ => StackItemType.Any
                }
            };
        }

        /// <summary>
        /// Returns true when the type is a struct declared in source code. Such a struct is lowered to
        /// an array that holds its fields, so it has value semantics on top of a reference type.
        /// </summary>
        /// <remarks>
        /// Structs coming from metadata (for example <see cref="BigInteger"/> or the framework integer
        /// wrappers) are not lowered to arrays and are excluded by the missing syntax reference.
        /// Tuples are value types lowered the same way, so they are included: a tuple assignment has
        /// to copy as well.
        /// </remarks>
        public static bool IsStructArray(this ITypeSymbol type)
        {
            return type is INamedTypeSymbol { IsValueType: true, TypeKind: TypeKind.Struct, SpecialType: SpecialType.None } named
                && !named.DeclaringSyntaxReferences.IsEmpty;
        }

        public static StackItemType GetPatternType(this ITypeSymbol type)
        {
            return type.ToString() switch
            {
                "bool" => StackItemType.Boolean,
                "int" => StackItemType.Integer,
                "byte[]" => StackItemType.Buffer,
                "string" => StackItemType.ByteString,
                "Neo.SmartContract.Framework.ByteString" => StackItemType.ByteString,
                "System.Numerics.BigInteger" => StackItemType.Integer,
                _ => throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Unsupported pattern type: {type}. Supported types: bool, int, string, byte[], ByteString, BigInteger")
            };
        }

        public static AttributeData? GetAttributeFromSelfOrParent(this IMethodSymbol symbol, string name)
        {
            ISymbol? i = symbol;
            do
            {
                (AttributeData? attribute, i) = i switch
                {
                    IMethodSymbol s => (s.GetAttributesWithInherited().FirstOrDefault(p => p.AttributeClass?.Name == name), s.MethodKind == MethodKind.PropertyGet || s.MethodKind == MethodKind.PropertySet ? s.AssociatedSymbol : s.ContainingSymbol),
                    IPropertySymbol s => (s.GetAttributesWithInherited().FirstOrDefault(p => p.AttributeClass?.Name == name), s.ContainingSymbol),
                    INamedTypeSymbol s => (s.GetAttributesWithInherited().FirstOrDefault(p => p.AttributeClass?.Name == name), s.ContainingSymbol),
                    _ => (i.GetAttributes().FirstOrDefault(p => p.AttributeClass?.Name == name), i.ContainingSymbol),
                };
                if (attribute != null) return attribute;
            } while (i != null);
            return null;
        }

        public static bool IsAggressiveInlineMethod(this IMethodSymbol symbol)
        {
            foreach (AttributeData attribute in symbol.GetAttributesWithInherited())
            {
                if (attribute.ConstructorArguments.Length == 0 ||
                    attribute.AttributeClass?.Name != nameof(MethodImplAttribute) ||
                    attribute.ConstructorArguments[0].Value is null)
                    continue;

                MethodImplOptions options = (MethodImplOptions)attribute.ConstructorArguments[0].Value!;
                if ((options & MethodImplOptions.NoInlining) == MethodImplOptions.NoInlining)
                    return false;
                if ((options & MethodImplOptions.AggressiveInlining) == MethodImplOptions.AggressiveInlining)
                    return true;
            }

            return false;
        }

        public static IEnumerable<AttributeData> GetAttributesWithInherited(this INamedTypeSymbol symbol)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                yield return attribute;
            }

            var baseType = symbol.BaseType;
            while (baseType != null)
            {
                foreach (var attribute in baseType.GetAttributes())
                {
                    if (IsInherited(attribute))
                    {
                        yield return attribute;
                    }
                }

                baseType = baseType.BaseType;
            }
        }

        public static IEnumerable<AttributeData> GetAttributesWithInherited(this IMethodSymbol symbol)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                yield return attribute;
            }

            var overriddenMethod = symbol.OverriddenMethod;
            while (overriddenMethod != null)
            {
                foreach (var attribute in overriddenMethod.GetAttributes())
                {
                    if (IsInherited(attribute))
                    {
                        yield return attribute;
                    }
                }
                overriddenMethod = overriddenMethod.OverriddenMethod;
            }
        }

        public static bool InheritsFrom(INamedTypeSymbol child, INamedTypeSymbol parent)
        {
            var current = child.BaseType;
            while (current is not null)
            {
                if (SymbolEqualityComparer.Default.Equals(current, parent))
                    return true;
                current = current.BaseType;
            }
            return false;
        }

        public static IEnumerable<AttributeData> GetAttributesWithInherited(this IPropertySymbol symbol)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                yield return attribute;
            }

            var overriddenProperty = symbol.OverriddenProperty;
            while (overriddenProperty != null)
            {
                foreach (var attribute in overriddenProperty.GetAttributes())
                {
                    if (IsInherited(attribute))
                    {
                        yield return attribute;
                    }
                }
                overriddenProperty = overriddenProperty.OverriddenProperty;
            }
        }

        private static bool IsInherited(this AttributeData attribute)
        {
            if (attribute.AttributeClass == null)
            {
                return false;
            }

            foreach (var attributeAttribute in attribute.AttributeClass.GetAttributes())
            {
                var @class = attributeAttribute.AttributeClass;
                if (@class != null && @class.Name == nameof(AttributeUsageAttribute) &&
                    @class.ContainingNamespace?.Name == "System")
                {
                    foreach (var kvp in attributeAttribute.NamedArguments)
                    {
                        if (kvp.Key == nameof(AttributeUsageAttribute.Inherited))
                        {
                            return (bool)kvp.Value.Value!;
                        }
                    }

                    // Default value of Inherited is true
                    return true;
                }
            }

            return false;
        }

        public static ISymbol[] GetAllMembers(this ITypeSymbol type)
        {
            return GetAllMembersInternal(type).ToArray();
        }

        private static IEnumerable<ISymbol> GetAllMembersInternal(ITypeSymbol type)
        {
            if (type.SpecialType == SpecialType.System_Object) yield break;
            if (type.Name == nameof(Attribute)) yield break;
            List<ISymbol> myMembers = type.GetMembers().ToList();
            if (type is INamedTypeSymbol namedType && (namedType.TypeKind == TypeKind.Class || namedType.TypeKind == TypeKind.Struct))
            {
                AddDefaultInterfaceMethods(namedType, myMembers);
            }
            if (type.IsReferenceType && type.BaseType is not null)
            {
                foreach (ISymbol member in GetAllMembersInternal(type.BaseType))
                {
                    if (member is IMethodSymbol method && (method.MethodKind == MethodKind.Constructor || method.MethodKind == MethodKind.StaticConstructor))
                    {
                        continue;
                    }
                    else if (member.IsAbstract || member.IsVirtual || member.IsOverride)
                    {
                        int index = myMembers.FindIndex(p => p is IMethodSymbol method && SymbolEqualityComparer.Default.Equals(method.OverriddenMethod, member));
                        if (index >= 0)
                        {
                            yield return myMembers[index];
                            myMembers.RemoveAt(index);
                        }
                        else
                        {
                            yield return member;
                        }
                    }
                    else
                    {
                        yield return member;
                    }
                }
            }
            foreach (ISymbol member in myMembers)
            {
                yield return member;
            }
        }

        private static void AddDefaultInterfaceMethods(INamedTypeSymbol type, List<ISymbol> myMembers)
        {
            foreach (IMethodSymbol interfaceMethod in type.AllInterfaces
                .SelectMany(i => i.GetMembers())
                .OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && !m.IsAbstract)
                .Where(m => m.MethodKind == MethodKind.Ordinary || m.MethodKind == MethodKind.PropertyGet || m.MethodKind == MethodKind.PropertySet)
                .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default))
            {
                var implementation = type.FindImplementationForInterfaceMember(interfaceMethod);
                if (implementation is null)
                    continue;

                // Roslyn returns the interface member itself when the type relies on the default body.
                if (!SymbolEqualityComparer.Default.Equals(implementation, interfaceMethod))
                    continue;

                if (type.BaseType is INamedTypeSymbol baseType &&
                    baseType.FindImplementationForInterfaceMember(interfaceMethod) is not null)
                    continue;
                var existingConflict = myMembers.OfType<IMethodSymbol>()
                    .FirstOrDefault(m => m.Name == interfaceMethod.Name
                            && m.Parameters.Length == interfaceMethod.Parameters.Length
                            && !SymbolEqualityComparer.Default.Equals(m.ContainingType, interfaceMethod.ContainingType));
                if (existingConflict is not null)
                {
                    throw new CompilationException(interfaceMethod, DiagnosticId.MethodNameConflict,
                        $"Ambiguous default interface method '{interfaceMethod.Name}': " +
                        $"both '{existingConflict.ContainingType.Name}' and '{interfaceMethod.ContainingType.Name}' " +
                        $"provide a default implementation. The class '{type.Name}' must provide its own implementation.");
                }
                if (!myMembers.Any(member => SymbolEqualityComparer.Default.Equals(member, interfaceMethod)))
                    myMembers.Add(interfaceMethod);
            }
        }

        public static IFieldSymbol[] GetFields(this ITypeSymbol type)
        {
            return type.GetAllMembers().OfType<IFieldSymbol>().Where(p => !p.IsStatic).ToArray();
        }

        public static string GetDisplayName(this ISymbol symbol, bool lowercase = false)
        {
            AttributeData? attribute = symbol.GetAttributes().FirstOrDefault(p => p.AttributeClass!.Name == nameof(DisplayNameAttribute));
            if (attribute is not null) return (string)attribute.ConstructorArguments[0].Value!;
            if (symbol is IMethodSymbol method)
            {
                switch (method.MethodKind)
                {
                    case MethodKind.Constructor:
                        symbol = method.ContainingType;
                        break;
                    case MethodKind.PropertyGet:
                        ISymbol property = method.AssociatedSymbol!;
                        attribute = property.GetAttributes().FirstOrDefault(p => p.AttributeClass!.Name == nameof(DisplayNameAttribute));
                        if (attribute is not null) return (string)attribute.ConstructorArguments[0].Value!;
                        symbol = property;
                        break;
                    case MethodKind.PropertySet:
                        return "set" + symbol.Name[4..];
                    case MethodKind.StaticConstructor:
                        return "_initialize";
                }
            }
            if (!lowercase)
                return symbol.Name;
            else if (symbol.Name.Length > 1 && symbol.Name.StartsWith('_'))
                return "_" + symbol.Name[1..2].ToLowerInvariant() + symbol.Name[2..];
            else
                return symbol.Name[..1].ToLowerInvariant() + symbol.Name[1..];
        }

        public static ContractParameterDefinition ToAbiParameter(this IParameterSymbol symbol)
        {
            return new ContractParameterDefinition
            {
                Name = symbol.Name,
                Type = symbol.Type.GetContractParameterType()
            };
        }

        public static void RebuildOffsets(this IReadOnlyList<Instruction> instructions)
        {
            int offset = 0;
            foreach (Instruction instruction in instructions)
            {
                instruction.Offset = offset;
                offset += instruction.Size;
            }
        }

        public static void RebuildOperands(this IReadOnlyList<Instruction> instructions)
        {
            foreach (Instruction instruction in instructions)
            {
                if (instruction.Target is null) continue;
                bool isLong;
                if (instruction.OpCode >= OpCode.JMP && instruction.OpCode <= OpCode.CALL_L)
                    isLong = (instruction.OpCode - OpCode.JMP) % 2 != 0;
                else
                    isLong = instruction.OpCode == OpCode.PUSHA || instruction.OpCode == OpCode.CALLA || instruction.OpCode == OpCode.TRY_L || instruction.OpCode == OpCode.ENDTRY_L;
                if (instruction.OpCode == OpCode.TRY || instruction.OpCode == OpCode.TRY_L)
                {
                    int offset1 = (instruction.Target.Instruction?.Offset - instruction.Offset) ?? 0;
                    int offset2 = (instruction.Target2!.Instruction?.Offset - instruction.Offset) ?? 0;
                    if (isLong)
                    {
                        instruction.Operand = new byte[sizeof(int) + sizeof(int)];
                        BinaryPrimitives.WriteInt32LittleEndian(instruction.Operand, offset1);
                        BinaryPrimitives.WriteInt32LittleEndian(instruction.Operand.AsSpan(sizeof(int)), offset2);
                    }
                    else
                    {
                        instruction.Operand = new byte[sizeof(sbyte) + sizeof(sbyte)];
                        sbyte sbyte1 = checked((sbyte)offset1);
                        sbyte sbyte2 = checked((sbyte)offset2);
                        instruction.Operand[0] = unchecked((byte)sbyte1);
                        instruction.Operand[1] = unchecked((byte)sbyte2);
                    }
                }
                else
                {
                    int offset = instruction.Target.Instruction!.Offset - instruction.Offset;
                    if (isLong)
                    {
                        instruction.Operand = BitConverter.GetBytes(offset);
                    }
                    else
                    {
                        sbyte sbyte1 = checked((sbyte)offset);
                        instruction.Operand = new[] { unchecked((byte)sbyte1) };
                    }
                }
            }
        }
    }
}
