// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_SafeMethodEnforcement.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_SafeMethodEnforcement
    {
        private const string SafeMutationDiagnosticId = "NC3011";
        private const string SafeWriteCapableCallDiagnosticId = "NC3012";

        private const string Header = @"using Neo;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class Contract : SmartContract
{
";

        private const string ExternalContractDeclaration = @"

[Contract(""0xe7a98ee2c70b3024d5091d72c0a52bb71df4e322"")]
public static class ExternalContract
{
#pragma warning disable CS0626
    public static extern object Write();

    [Safe]
    public static extern object Read();

    [Safe]
    public static extern object Value { get; set; }

    public static extern object SafeSetter
    {
        get;
        [Safe]
        set;
    }
#pragma warning restore CS0626
}";

        private const string CustomSafeExternalContractDeclaration = @"

namespace User
{
    [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Property)]
    public sealed class SafeAttribute : System.Attribute
    {
    }
}

[Contract(""0xe7a98ee2c70b3024d5091d72c0a52bb71df4e322"")]
public static class CustomSafeExternalContract
{
#pragma warning disable CS0626
    [User.Safe]
    public static extern object Method();

    public static extern object Getter
    {
        [User.Safe]
        get;
    }

    [User.Safe]
    public static extern object Property { get; }

    public static extern object Setter
    {
        get;
        [User.Safe]
        set;
    }
#pragma warning restore CS0626
}";

        private const string SameFullyQualifiedNameSafeExternalContractDeclaration = @"

#pragma warning disable CS0436
namespace Neo.SmartContract.Framework.Attributes
{
    [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Property)]
    public sealed class SafeAttribute : System.Attribute
    {
    }
}

[Contract(""0xe7a98ee2c70b3024d5091d72c0a52bb71df4e322"")]
public static class SameFullyQualifiedNameSafeExternalContract
{
#pragma warning disable CS0626
    [Neo.SmartContract.Framework.Attributes.Safe]
    public static extern object Method();

    [Neo.SmartContract.Framework.Attributes.Safe]
    public static extern object Property { get; }
#pragma warning restore CS0626
}
#pragma warning restore CS0436";

        private static string Compile(string body, string declarations = "") => Header + body + "\n}" + declarations;

        [TestMethod]
        public void SafeMethod_DirectStorageWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static void Get() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");"));

            Assert.IsFalse(context.Success, "A [Safe] method that writes storage must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3011 error for a Safe method that mutates state.");
        }

        [TestMethod]
        public void SafeMethod_TransitiveStorageWrite_FailsCompilation()
        {
            // The write is hidden behind a private helper: the check must follow the
            // intra-contract call graph, not just scan the Safe method's own body.
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static void Get() => Write();

    private static void Write() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");"));

            Assert.IsFalse(context.Success, "A [Safe] method that writes storage transitively must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3011 error for a Safe method that reaches a write through a helper.");
        }

        [TestMethod]
        public void SafeMethod_StorageDelete_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static void Get() => Storage.Delete(Storage.CurrentContext, ""k"");"));

            Assert.IsFalse(context.Success, "A [Safe] method that deletes storage must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3011 error for a Safe method that deletes state.");
        }

        [TestMethod]
        public void SafeMethod_ReadOnly_Compiles()
        {
            // Reading storage and emitting an event are not state mutations.
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static ByteString Get() => Storage.Get(Storage.CurrentContext, ""k"");"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                "A read-only Safe method must not produce an NC3011 diagnostic.");
        }

        [TestMethod]
        public void NonSafeMethod_StorageWrite_Compiles()
        {
            // The same write is perfectly legal when the method is not advertised as Safe.
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static void Put() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                "A non-Safe method writing storage must not produce an NC3011 diagnostic.");
        }

        // --- NC3012: [Safe] methods must not make write-capable external contract calls. ---

        [TestMethod]
        public void SafeMethod_WriteCapableContractCall_FailsCompilation()
        {
            // CallFlags.All includes WriteStates, so the [Safe] read-only promise is false.
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.All, new object[] { 1 });"));

            Assert.IsFalse(context.Success, "A [Safe] method calling another contract with write flags must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for a Safe method that calls another contract with write flags.");
        }

        [TestMethod]
        public void SafeMethod_StatesContractCall_FailsCompilation()
        {
            // CallFlags.States == ReadStates | WriteStates.
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.States, new object[] { 1 });"));

            Assert.IsFalse(context.Success, "CallFlags.States carries WriteStates and must fail for a [Safe] method.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for CallFlags.States.");
        }

        [TestMethod]
        public void SafeMethod_WriteStatesContractCall_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.WriteStates, new object[] { 1 });"));

            Assert.IsFalse(context.Success, "CallFlags.WriteStates must fail for a [Safe] method.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for CallFlags.WriteStates.");
        }

        [TestMethod]
        public void SafeMethod_TransitiveWriteCapableCall_FailsCompilation()
        {
            // The write-capable call is hidden behind a private helper; the analysis must
            // follow the intra-contract call graph just like the storage-write check does.
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Forward(h);

    private static object Forward(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.All, new object[] { 1 });"));

            Assert.IsFalse(context.Success, "A [Safe] method reaching a write-capable call transitively must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for a transitively reached write-capable call.");
        }

        [TestMethod]
        public void SafeMethod_WriteCapableCallToken_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get() => ExternalContract.Write();", ExternalContractDeclaration));

            Assert.IsFalse(context.Success, "A [Safe] method using a write-capable CALLT must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for a write-capable CALLT.");
        }

        [TestMethod]
        public void SafeMethod_FakeSafeCallToken_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get() => CustomSafeExternalContract.Method();", CustomSafeExternalContractDeclaration));

            Assert.IsFalse(context.Success, "A fake [Safe] attribute must not suppress write-capable CALLT enforcement.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for a CALLT marked with a non-Framework SafeAttribute.");
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyContractCall_Compiles()
        {
            // CallFlags.ReadOnly (ReadStates | AllowCall) has no WriteStates bit: this is fine.
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.ReadOnly, new object[] { 1 });"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                "A read-only Contract.Call must not produce an NC3012 diagnostic.");
        }

        [TestMethod]
        public void SafeMethod_UnknownNonWriteConstantContractCall_Compiles()
        {
            // This exercises the non-small integer constant path while preserving the no-WriteStates bit.
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", (CallFlags)32, new object[] { 1 });"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                "A constant without WriteStates must not produce an NC3012 diagnostic.");
        }

        [TestMethod]
        public void SafeMethod_DynamicContractCallFlags_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h, CallFlags flags) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", flags, new object[] { 1 });"));

            Assert.IsFalse(context.Success, "Dynamic call flags may include WriteStates and must fail for a [Safe] method.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for dynamic call flags.");
        }

        [TestMethod]
        public void SafeMethod_DynamicContractCallFlags_NoInline_FailsCompilation()
        {
            CompilationOptions options = TestHelper.CreateDefaultOptions();
            options.NoInline = true;
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h, CallFlags flags) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", flags, new object[] { 1 });"), options);

            Assert.IsFalse(context.Success, "Disabling inlining must not bypass dynamic call flag enforcement.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for dynamic call flags with inlining disabled.");
        }

        [TestMethod]
        public void SafeMethod_ComputedContractCallFlags_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h, bool write)
    {
        CallFlags flags = CallFlags.ReadOnly;
        if (write) flags |= CallFlags.WriteStates;
        return Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", flags, new object[] { 1 });
    }"));

            Assert.IsFalse(context.Success, "Computed call flags may include WriteStates and must fail for a [Safe] method.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId && d.Severity == DiagnosticSeverity.Error),
                "Expected an NC3012 error for computed call flags.");
        }

        [TestMethod]
        public void SafeMethod_NoneContractCall_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.None, new object[] { 1 });"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                "A CallFlags.None Contract.Call must not produce an NC3012 diagnostic.");
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyContractCall_NoInline_Compiles()
        {
            CompilationOptions options = TestHelper.CreateDefaultOptions();
            options.NoInline = true;
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.ReadOnly, new object[] { 1 });"), options);

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                "A read-only Contract.Call must remain valid with inlining disabled.");
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyCallToken_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get() => ExternalContract.Read();", ExternalContractDeclaration));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                "A read-only CALLT must not produce an NC3012 diagnostic.");
            Assert.AreEqual(Neo.SmartContract.CallFlags.ReadOnly, context.CreateExecutable().Tokens.Single().CallFlags,
                "A [Safe] extern method must produce a read-only CALLT token.");
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyNativeCallToken_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static string Get(ByteString data) => Neo.SmartContract.Framework.Native.StdLib.HexEncode(data);"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.AreEqual(Neo.SmartContract.CallFlags.ReadOnly, context.CreateExecutable().Tokens.Single().CallFlags,
                "A safe native method must produce a read-only CALLT token.");
        }

        [TestMethod]
        public void SafeMethod_CompilerGeneratedReadOnlyCallToken_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static string Get(int value) => value.ToString();"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.AreEqual(Neo.SmartContract.CallFlags.ReadOnly, context.CreateExecutable().Tokens.Single().CallFlags,
                "Compiler-generated read-only CALLT instructions must not carry WriteStates.");
        }

        [TestMethod]
        public void ContractCallToken_SafePropertyOnlyNarrowsGetter()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get() => ExternalContract.Value;

    public static void Set(object value) => ExternalContract.Value = value;", ExternalContractDeclaration));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            var tokens = context.CreateExecutable().Tokens;
            Assert.AreEqual(Neo.SmartContract.CallFlags.ReadOnly, tokens.Single(t => t.Method == "value").CallFlags,
                "A [Safe] external property getter must use read-only flags.");
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, tokens.Single(t => t.Method == "setValue").CallFlags,
                "A setter must not inherit the getter's [Safe] flags.");
        }

        [TestMethod]
        public void ContractCallToken_SafeSetterMethodIsReadOnly()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static void Set(object value) => ExternalContract.SafeSetter = value;", ExternalContractDeclaration));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.AreEqual(Neo.SmartContract.CallFlags.ReadOnly, context.CreateExecutable().Tokens.Single().CallFlags,
                "A setter method with the Framework [Safe] attribute must use read-only flags.");
        }

        [TestMethod]
        public void ContractCallToken_DifferentNamespaceSafeAttributesRemainWriteCapable()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static object CallMethod() => CustomSafeExternalContract.Method();

    public static object GetValue() => CustomSafeExternalContract.Getter;

    public static object GetProperty() => CustomSafeExternalContract.Property;

    public static void SetValue(object value) => CustomSafeExternalContract.Setter = value;", CustomSafeExternalContractDeclaration));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            var tokens = context.CreateExecutable().Tokens;
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, tokens.Single(t => t.Method == "method").CallFlags,
                "A custom SafeAttribute on an extern method must not narrow its call flags.");
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, tokens.Single(t => t.Method == "getter").CallFlags,
                "A custom SafeAttribute on a getter must not narrow its call flags.");
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, tokens.Single(t => t.Method == "property").CallFlags,
                "A custom SafeAttribute on a property must not narrow its getter's call flags.");
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, tokens.Single(t => t.Method == "setSetter").CallFlags,
                "A custom SafeAttribute on a setter must not narrow its call flags.");
        }

        [TestMethod]
        public void ContractCallToken_SourceDefinedFrameworkSafeAttributeRemainsWriteCapable()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static object CallMethod() => SameFullyQualifiedNameSafeExternalContract.Method();

    public static object GetProperty() => SameFullyQualifiedNameSafeExternalContract.Property;", SameFullyQualifiedNameSafeExternalContractDeclaration));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            var tokens = context.CreateExecutable().Tokens;
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, tokens.Single(t => t.Method == "method").CallFlags,
                "A source-defined SafeAttribute with the Framework metadata name must not narrow call flags.");
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, tokens.Single(t => t.Method == "property").CallFlags,
                "A source-defined SafeAttribute with the Framework metadata name must not narrow a property's getter flags.");
        }

        [TestMethod]
        public void ContractCallToken_SourceDefinedFrameworkBaseAndSafeAttributeRemainWriteCapable()
        {
            var context = TestHelper.CompileSingleContract("""
                #pragma warning disable CS0436
                namespace Neo.SmartContract.Framework
                {
                    public abstract class SmartContract
                    {
                        public static void _initialize()
                        {
                        }
                    }
                }

                namespace Neo.SmartContract.Framework.Attributes
                {
                    [System.AttributeUsage(System.AttributeTargets.Method)]
                    public sealed class SafeAttribute : System.Attribute
                    {
                    }
                }

                [Neo.SmartContract.Framework.Attributes.Contract("0xe7a98ee2c70b3024d5091d72c0a52bb71df4e322")]
                public static class ExternalContract
                {
                #pragma warning disable CS0626
                    [Neo.SmartContract.Framework.Attributes.Safe]
                    public static extern object Read();
                #pragma warning restore CS0626
                }

                public class Contract : Neo.SmartContract.Framework.SmartContract
                {
                    public static object Get() => ExternalContract.Read();
                }
                #pragma warning restore CS0436
                """);

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.AreEqual(Neo.SmartContract.CallFlags.All, context.CreateExecutable().Tokens.Single().CallFlags,
                "Source-defined Framework types must not narrow external call flags.");
        }

        [TestMethod]
        public void ContractCallToken_ResolvesSafeAttributeThroughIntermediateBase()
        {
            var context = TestHelper.CompileSingleContract("""
                using Neo;
                using Neo.SmartContract.Framework;
                using Neo.SmartContract.Framework.Attributes;

                public abstract class BaseContract : SmartContract
                {
                }

                [Contract("0xe7a98ee2c70b3024d5091d72c0a52bb71df4e322")]
                public static class ExternalContract
                {
                #pragma warning disable CS0626
                    [Safe]
                    public static extern object Read();
                #pragma warning restore CS0626
                }

                public class Contract : BaseContract
                {
                    public static object Get() => ExternalContract.Read();
                }
                """);

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.AreEqual(Neo.SmartContract.CallFlags.ReadOnly, context.CreateExecutable().Tokens.Single().CallFlags,
                "An intermediate contract base must preserve Framework safety metadata.");
        }

        [TestMethod]
        public void SafeMethod_ConditionalContractCallFlags_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h, bool write) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", write ? CallFlags.All : CallFlags.ReadOnly, new object[] { 1 });"));

            Assert.IsFalse(context.Success, "A [Safe] method whose conditional CallFlags may carry WriteStates must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                "Expected NC3012 diagnostic when a branch before System.Contract.Call supplies CallFlags.All.");
        }

        [TestMethod]
        public void SafeMethod_ConditionalDynamicContractCallFlags_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h, bool dynamic, CallFlags flags) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", dynamic ? flags : CallFlags.ReadOnly, new object[] { 1 });"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_InstanceConstructorStorageWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public Contract()
    {
        Storage.Put(Storage.CurrentContext, ""k"", 1);
    }

    [Safe]
    public int Get() => 1;"));

            Assert.IsFalse(context.Success, "A non-static [Safe] method whose forwarded constructor writes storage must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == DiagnosticId.SafeMethodStateMutation),
                "Expected NC3011 diagnostic when an instance constructor executed by a [Safe] method mutates storage.");
        }

        [TestMethod]
        public void SafeMethod_StaticConstructorStorageWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    static Contract()
    {
        Storage.Put(Storage.CurrentContext, ""k"", 1);
    }

    [Safe]
    public static int Get() => 1;"));

            Assert.IsFalse(context.Success, "A [Safe] method on a contract whose _initialize hook writes storage must fail compilation.");
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == DiagnosticId.SafeMethodStateMutation),
                "Expected NC3011 diagnostic when _initialize mutates storage on every invocation.");
        }

        [TestMethod]
        public void SafeMethod_InstanceConstructorWriteCapableCall_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public Contract()
    {
        Neo.SmartContract.Framework.Services.Contract.Call(UInt160.Zero, ""m"", CallFlags.All, new object[] { 1 });
    }

    [Safe]
    public int Get() => 1;"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_StaticConstructorWriteCapableCall_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    static Contract()
    {
        Neo.SmartContract.Framework.Services.Contract.Call(UInt160.Zero, ""m"", CallFlags.All, new object[] { 1 });
    }

    [Safe]
    public static int Get() => 1;"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void NonSafeMethod_WriteCapableContractCall_Compiles()
        {
            // Write-capable external calls are perfectly legal for non-Safe methods.
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.All, new object[] { 1 });"));

            Assert.IsTrue(context.Success,
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            Assert.IsFalse(
                context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId),
                "A non-Safe method making a write-capable call must not produce an NC3012 diagnostic.");
        }

        [TestMethod]
        public void SafeMethod_LambdaStorageWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static void Get()
    {
        System.Action writer = () => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
        writer();
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_MethodGroupDelegateWriteCapableCall_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static void Get(UInt160 h)
    {
        System.Action<UInt160> caller = CallExternal;
        caller(h);
    }

    private static void CallExternal(UInt160 h)
    {
        Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", CallFlags.All, new object[] { 1 });
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyLambda_WithUnreachableWritingLambdaInNonSafeMethod_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static void Mutate()
    {
        System.Action writer = () => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
        writer();
    }

    [Safe]
    public static int Compute(int x)
    {
        System.Func<int, int> reader = v => v + 1;
        return reader(x);
    }"));

            Assert.IsTrue(context.Success, string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_VirtualOverrideStorageWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public class BaseOp
    {
        public virtual int Run() => 1;
    }

    public class DerivedWriter : BaseOp
    {
        public override int Run()
        {
            Storage.Put(Storage.CurrentContext, ""k"", ""v"");
            return 2;
        }
    }

    [Safe]
    public static int Get(bool write)
    {
        BaseOp op = write ? new DerivedWriter() : new BaseOp();
        return op.Run();
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyVirtualHierarchy_WithUnrelatedWritingHierarchy_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public class BaseReader
    {
        public virtual int Read() => 10;
    }

    public class DerivedReader : BaseReader
    {
        public override int Read() => 20;
    }

    public class BaseWriter
    {
        public virtual void Write() { }
    }

    public class DerivedWriter : BaseWriter
    {
        public override void Write() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    }

    public static void Mutate()
    {
        BaseWriter writer = new DerivedWriter();
        writer.Write();
    }

    [Safe]
    public static int Get(bool derived)
    {
        BaseReader reader = derived ? new DerivedReader() : new BaseReader();
        return reader.Read();
    }"));

            Assert.IsTrue(context.Success, string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_SharedInternalDelegateHelper_WithReadOnlyLambda_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static int Run(System.Func<int, int> fn, int value) => fn(value);

    public static int Mutate(int x)
    {
        return Run(v =>
        {
            Storage.Put(Storage.CurrentContext, ""k"", v);
            return v;
        }, x);
    }

    [Safe]
    public static int Compute(int x)
    {
        return Run(v => v + 1, x);
    }"));

            Assert.IsTrue(context.Success, string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_SharedInternalDelegateHelper_WithWritingLambda_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static void Run(System.Action action) => action();

    [Safe]
    public static void Get()
    {
        Run(() => Storage.Put(Storage.CurrentContext, ""k"", ""v""));
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_StaticFieldDelegateStorageWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static readonly System.Action s_writer = () => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Get()
    {
        s_writer();
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_InlinedDelegateAndVirtualWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public class BaseOp
    {
        public virtual void Run() { }
    }

    public class DerivedWriter : BaseOp
    {
        public override void Run() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void InvokeInline(BaseOp op, System.Action noop)
    {
        noop();
        op.Run();
    }

    [Safe]
    public static void Get(bool write)
    {
        BaseOp op = write ? new DerivedWriter() : new BaseOp();
        InvokeInline(op, () => { });
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_ByRefAliasedVirtualOverrideWrite_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public class BaseOp
    {
        public virtual void Update(ref int a, ref int b)
        {
            a += 1;
            b += 2;
        }
    }

    public class DerivedWriter : BaseOp
    {
        public override void Update(ref int a, ref int b)
        {
            a += 1;
            Storage.Put(Storage.CurrentContext, ""k"", b);
        }
    }

    [Safe]
    public static int Get(bool write)
    {
        int x = 1;
        BaseOp op = write ? new DerivedWriter() : new BaseOp();
        op.Update(ref x, ref x);
        return x;
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_OpaqueDelegateParameter_FallsBackToAllContractDelegates()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static void Mutate(int seed)
    {
        int captured = seed;
        System.Action writer = () => Storage.Put(Storage.CurrentContext, ""k"", captured);
        writer();
    }

    private static void Swap(ref int a, ref int b)
    {
        System.Action noop = () => { };
        noop();
        (a, b) = (b, a);
    }

    public static int TouchAlias()
    {
        int x = 1;
        Swap(ref x, ref x);
        return x;
    }

    [Safe]
    public static void InvokeOpaque(object fn)
    {
        ((System.Action)fn)();
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_StaticFieldDelegateWithBenignLocalDelegate_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static readonly System.Func<int> s_handler = MutatingHelper;

    private static int MutatingHelper()
    {
        Storage.Put(Storage.CurrentContext, ""k"", ""v"");
        return 1;
    }

    private static int SafeLocal() => 2;

    [Safe]
    public static int Bypass()
    {
        System.Func<int> benign = SafeLocal;
        return benign() + s_handler();
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_ArrayAndHelperFieldDelegateWithBenignLocalDelegate_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static readonly System.Func<int>[] s_handlers = [MutatingHelper];

    private static int MutatingHelper()
    {
        Storage.Put(Storage.CurrentContext, ""k"", ""v"");
        return 1;
    }

    private static int Run(System.Func<int> fn) => fn();

    [Safe]
    public static int BypassViaArray()
    {
        System.Func<int> benign = () => 1;
        return Run(benign) + Run(s_handlers[0]);
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_NonDelegateStaticFieldWithLocalSafeDelegate_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static int s_factor = 3;

    public static void Mutate()
    {
        System.Action writer = () => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
        writer();
    }

    [Safe]
    public static int Compute(int x)
    {
        System.Func<int, int> inc = v => v + s_factor;
        return inc(x);
    }"));

            Assert.IsTrue(context.Success, string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_UninvokedWritingDelegateAlongsideInvokedReadOnlyDelegate_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static int Get()
    {
        System.Action writer = () => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
        System.Func<int> reader = () => 42;
        return reader();
    }"));

            Assert.IsTrue(context.Success, string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyDelegateReturnedFromHelper_WithUnrelatedWritingDelegate_Compiles()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static void NonSafeMutate()
    {
        System.Action writer = () => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
        writer();
    }

    private static System.Func<int> GetReader() => () => 7;

    [Safe]
    public static int Read()
    {
        System.Func<int> reader = GetReader();
        return reader();
    }"));

            Assert.IsTrue(context.Success, string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_UninvokedStaticWritingDelegate_DoesNotRejectSafeDelegateCall()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static readonly System.Action s_writer = () => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static int Get()
    {
        System.Func<int> reader = () => 1;
        return reader();
    }"));

            Assert.IsTrue(context.Success, string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_VirtualCallOnReadOnlySibling_IgnoresMutatingSibling()
        {
            var readOnlyContext = TestHelper.CompileSingleContract(Compile(@"
    public class Base
    {
        public virtual int Get() => 1;
    }

    public class ReadOnlyChild : Base
    {
    }

    public class MutatingChild : Base
    {
        public override int Get()
        {
            Storage.Put(Storage.CurrentContext, ""k"", 1);
            return 2;
        }
    }

    public static int TouchMutating() => new MutatingChild().Get();

    [Safe]
    public static int Read()
    {
        ReadOnlyChild child = new();
        return child.Get();
    }"));

            Assert.IsTrue(readOnlyContext.Success, string.Join('\n', readOnlyContext.Diagnostics.Select(d => d.ToString())));

            var baseReceiverContext = TestHelper.CompileSingleContract(Compile(@"
    public class Base
    {
        public virtual int Get() => 1;
    }

    public class ReadOnlyChild : Base
    {
    }

    public class MutatingChild : Base
    {
        public override int Get()
        {
            Storage.Put(Storage.CurrentContext, ""k"", 1);
            return 2;
        }
    }

    public static int TouchMutating() => new MutatingChild().Get();

    [Safe]
    public static int Read()
    {
        Base child = new ReadOnlyChild();
        return child.Get();
    }"));

            Assert.IsTrue(
                baseReceiverContext.Success,
                string.Join('\n', baseReceiverContext.Diagnostics.Select(d => d.ToString())));

            var externalReceiverContext = TestHelper.CompileSingleContract(Compile(@"
    public class Base
    {
        public virtual int Get() => 1;
    }

    public class ReadOnlyChild : Base
    {
    }

    public class MutatingChild : Base
    {
        public override int Get()
        {
            Storage.Put(Storage.CurrentContext, ""k"", 1);
            return 2;
        }
    }

    public static int TouchMutating() => new MutatingChild().Get();

    [Safe]
    public static int Read(Base child) => child.Get();"));

            Assert.IsFalse(externalReceiverContext.Success);
            Assert.IsTrue(externalReceiverContext.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_FinallyAssignsWriter_Rejected()
        {
            var normalContinuation = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void Noop() { }

    [Safe]
    public static void Run()
    {
        System.Action action = Noop;
        try
        {
            Runtime.Log(""in-try"");
        }
        finally
        {
            action = WriteStorage;
        }
        action();
    }"));

            Assert.IsFalse(normalContinuation.Success);
            Assert.IsTrue(normalContinuation.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var argContinuation = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void Noop() { }

    private static void InvokeAfterFinally(int seed)
    {
        System.Action action = Noop;
        try
        {
            if (seed < 0)
                throw new System.Exception(""neg"");
        }
        finally
        {
            seed = 1;
            action = WriteStorage;
        }
        if (seed > 0)
            action();
    }

    [Safe]
    public static void Run(int seed) => InvokeAfterFinally(seed);"));

            Assert.IsFalse(argContinuation.Success);
            Assert.IsTrue(argContinuation.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_NestedFinallyUnwindsToCatch_Validated()
        {
            var finallyMutatesToCatch = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void Noop() { }

    [Safe]
    public static void Run(bool fail)
    {
        System.Action action = Noop;
        try
        {
            try
            {
                if (fail)
                    throw new System.Exception(""boom"");
            }
            finally
            {
                action = WriteStorage;
            }
        }
        catch
        {
            action();
        }
    }"));

            Assert.IsFalse(finallyMutatesToCatch.Success);
            Assert.IsTrue(finallyMutatesToCatch.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var midFinallyFaultBeforeSanitize = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void Noop() { }
    private static void MightThrow(bool fail) { if (fail) throw new System.Exception(""inner""); }

    [Safe]
    public static void Run(bool fail1, bool fail2)
    {
        System.Action action = Noop;
        try
        {
            try
            {
                action = WriteStorage;
                MightThrow(fail1);
            }
            finally
            {
                MightThrow(fail2);
                action = Noop;
            }
        }
        catch
        {
            action();
        }
    }"));

            Assert.IsFalse(midFinallyFaultBeforeSanitize.Success);
            Assert.IsTrue(midFinallyFaultBeforeSanitize.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var sanitizedByNonFaultingFinally = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void Noop() { }
    private static void MightThrow(bool fail) { if (fail) throw new System.Exception(""inner""); }

    [Safe]
    public static void Run(bool fail)
    {
        System.Action action = Noop;
        try
        {
            try
            {
                action = WriteStorage;
                MightThrow(fail);
            }
            finally
            {
                action = Noop;
            }
        }
        catch
        {
            action();
        }
    }"));

            Assert.IsTrue(sanitizedByNonFaultingFinally.Success,
                string.Join('\n', sanitizedByNonFaultingFinally.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_AssignWriterAfterTryCatch_Compiles()
        {
            var afterTryCatch = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void Noop() { }

    [Safe]
    public static void Run(bool fail)
    {
        System.Action action = Noop;
        try
        {
            if (fail)
                throw new System.Exception(""boom"");
            action();
        }
        catch
        {
            action();
        }
        action = WriteStorage;
    }"));

            Assert.IsTrue(afterTryCatch.Success,
                string.Join('\n', afterTryCatch.Diagnostics.Select(d => d.ToString())));

            var tailOfTryNonFaulting = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void Noop() { }

    [Safe]
    public static void Run(bool fail)
    {
        System.Action action = Noop;
        try
        {
            if (fail)
                throw new System.Exception(""boom"");
            action = WriteStorage;
        }
        catch
        {
            action();
        }
    }"));

            Assert.IsTrue(tailOfTryNonFaulting.Success,
                string.Join('\n', tailOfTryNonFaulting.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_DisjointContainers_IsolatesElements()
        {
            var isolatedSafe = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static int Run()
    {
        System.Action[] writers = new System.Action[] { WriteStorage };
        System.Func<int>[] readers = new System.Func<int>[1];
        readers[0] = () => 42;

        Map<int, System.Action> writerMap = new();
        writerMap[0] = WriteStorage;
        Map<int, System.Func<int>> readerMap = new();
        readerMap[0] = () => 8;
        System.Func<int>[] mapValues = readerMap.Values;

        System.Func<int>[][] nestedReaders = new System.Func<int>[][] { readers };
        System.Action[][] nestedWriters = new System.Action[][] { writers };
        if (nestedWriters.Length == 999)
            return 0;

        return nestedReaders[0][0]() + mapValues[0]();
    }"));

            Assert.IsTrue(isolatedSafe.Success,
                string.Join('\n', isolatedSafe.Diagnostics.Select(d => d.ToString())));

            var invokedWriterContainer = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static int Run()
    {
        System.Action[] writers = new System.Action[] { WriteStorage };
        System.Func<int>[] readers = new System.Func<int>[] { () => 42 };
        writers[0]();
        return readers[0]();
    }"));

            Assert.IsFalse(invokedWriterContainer.Success);
            Assert.IsTrue(invokedWriterContainer.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_ExternalCarriersAndManySlots_Validated()
        {
            var aliasedExternalArray = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Run(bool useExternal, System.Action[] externalArr)
    {
        System.Action[] localArr = new System.Action[1];
        System.Action[] chosen = useExternal ? externalArr : localArr;
        chosen[0] = WriteStorage;
        localArr[0]();
    }"));

            Assert.IsFalse(aliasedExternalArray.Success);
            Assert.IsTrue(aliasedExternalArray.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var externalWrapperStruct = TestHelper.CompileSingleContract(Compile(@"
    public struct Holder { public System.Func<int> Callback; }

    public static int RegisterWriter()
    {
        System.Func<int> writer = () => { Storage.Put(Storage.CurrentContext, ""k"", ""v""); return 1; };
        return writer();
    }

    [Safe]
    public static int Run(Holder holder) => holder.Callback();"));

            Assert.IsFalse(externalWrapperStruct.Success);
            Assert.IsTrue(externalWrapperStruct.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var manySlotsAndConstants = TestHelper.CompileSingleContract(Compile(@"
    private static readonly int s0 = -1, s1 = 1, s2 = 2, s3 = 3, s4 = 4, s5 = 5, s6 = 6, s7 = 100;
    private static readonly System.Func<int> s8 = () => 1000;

    private static int HelperManyArgs(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7, System.Func<int> fn)
    {
        a0 = a7;
        a7 = a0 + 100000;
        int l0 = s0, l1 = s1, l2 = s2, l3 = s3, l4 = s4, l5 = s5, l6 = s6, l7 = s7;
        System.Func<int> l8 = fn;
        if (l0 == l7) ExecutionEngine.Abort();
        if (l1 > l7) ExecutionEngine.Abort(""unreachable"");
        return l2 + l3 + l4 + l5 + l6 + a7 + l8() + (int)Neo.SmartContract.Framework.Native.NEO.TotalSupply();
    }

    [Safe]
    public static int Run(int x, ByteString data)
    {
        ulong t = Runtime.Time;
        return HelperManyArgs(x, (int)t, data.Length, 3, 4, 5, 6, 7, s8);
    }"));

            Assert.IsTrue(manySlotsAndConstants.Success,
                string.Join('\n', manySlotsAndConstants.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_InstanceForwardUnpackAndContractCallDelegate_Rejected()
        {
            var instanceFieldHook = TestHelper.CompileSingleContract(@"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class InstanceSafeContract : SmartContract
{
    private readonly System.Action _hook = WriteStorage;
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public int Read()
    {
        _hook();
        return 1;
    }
}");
            Assert.IsFalse(instanceFieldHook.Success);
            Assert.IsTrue(instanceFieldHook.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var tupleDeconstruct = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static int Run()
    {
        var (writer, val) = (new System.Action(WriteStorage), 42);
        writer();
        return val;
    }"));
            Assert.IsFalse(tupleDeconstruct.Success);
            Assert.IsTrue(tupleDeconstruct.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var contractCallMethodGroup = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Run(UInt160 target)
    {
        System.Func<UInt160, string, CallFlags, object[], object> fn = Neo.SmartContract.Framework.Services.Contract.Call;
        return fn(target, ""mutate"", CallFlags.All, System.Array.Empty<object>());
    }"));
            Assert.IsFalse(contractCallMethodGroup.Success);
            Assert.IsTrue(contractCallMethodGroup.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId));

            var pendingReturnAcrossFinallyCatch = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    private static System.Action GetWriter()
    {
        try { return WriteStorage; }
        finally { try { throw new System.Exception(); } catch { } }
    }

    [Safe]
    public static void Run() { var fn = GetWriter(); fn(); }"));
            Assert.IsFalse(pendingReturnAcrossFinallyCatch.Success);
            Assert.IsTrue(
                pendingReturnAcrossFinallyCatch.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', pendingReturnAcrossFinallyCatch.Diagnostics.Select(d => d.ToString())));

            var syscallArrayMutation = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Run()
    {
        object[] state = Runtime.GetNotifications()[0].State;
        state[0] = (System.Action)WriteStorage;
        var fn = (System.Action)state[0];
        fn();
    }"));
            Assert.IsFalse(syscallArrayMutation.Success);
            Assert.IsTrue(
                syscallArrayMutation.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', syscallArrayMutation.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_InnerCatchInsideOuterFinally_PreservesOuterFinallyFrame()
        {
            var outerFinallyWrites = TestHelper.CompileSingleContract(Compile(@"
    private static void Reader() { }
    private static void Writer() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Run()
    {
        System.Action action = Reader;
        try
        {
            try { throw new System.Exception(); }
            catch { }
            action = Reader;
        }
        finally
        {
            action = Writer;
        }
        action();
    }"));
            Assert.IsFalse(outerFinallyWrites.Success);
            Assert.IsTrue(
                outerFinallyWrites.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', outerFinallyWrites.Diagnostics.Select(d => d.ToString())));

            var outerFinallySanitizes = TestHelper.CompileSingleContract(Compile(@"
    private static void Reader() { }
    private static void Writer() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Run()
    {
        System.Action action = Reader;
        try
        {
            try { throw new System.Exception(); }
            catch { }
            action = Writer;
        }
        finally
        {
            action = Reader;
        }
        action();
    }"));
            Assert.IsTrue(
                outerFinallySanitizes.Success,
                string.Join('\n', outerFinallySanitizes.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_StackShufflesCarriersAndBranchEdges_Validated()
        {
            var safeComplexFlow = TestHelper.CompileSingleContract(Compile(@"
    public enum Tag { None, One }
    public struct PlainPair { public int A; public int B; }
    public class LinkedNode { public LinkedNode? Next; public int Value; }

    public class BaseCalc
    {
        public int Seed = 1;
        public BaseCalc() { }
        public BaseCalc(int a, int b) { Seed = a + b; }
        public virtual int Eval() => Seed;
        public virtual int Multi(int a, int b, int c) => Seed + a + b + c;
    }

    public class SafeChild : BaseCalc
    {
        public SafeChild() : base(2, 3) { }
        public int CallImplicit() => Eval() + Multi(1, 2, 3);
    }

    public class MutatingSibling : BaseCalc
    {
        public override int Eval()
        {
            Storage.Put(Storage.CurrentContext, ""k"", ""v"");
            return 0;
        }
    }

    public static int TouchMutatingSibling() => new MutatingSibling().Eval();

    private static int ReadA() => 10;
    private static int ReadB() => 20;
    private static System.Func<int> ChooseReader(bool pickA) => pickA ? ReadA : ReadB;
    private static int Sum3(int a, int b, int c) => a + b + c;
    private static int Sum4(int a, int b, int c, int d) => a + b + c + d;
    private static int Sum5(int a, int b, int c, int d, int e) => a + b + c + d + e;

    // Discard surplus stack items so each raw wrapper matches its C# signature.
    [OpCode(OpCode.OVER)]
    [OpCode(OpCode.NIP)]
    [OpCode(OpCode.NIP)]
    private static extern int VmOver(int a, int b);

    [OpCode(OpCode.TUCK)]
    [OpCode(OpCode.NIP)]
    [OpCode(OpCode.NIP)]
    private static extern int VmTuck(int a, int b);

    [OpCode(OpCode.ROT)]
    [OpCode(OpCode.NIP)]
    [OpCode(OpCode.NIP)]
    private static extern int VmRot(int a, int b, int c);

    [OpCode(OpCode.PICK)]
    [OpCode(OpCode.NIP)]
    private static extern int VmPick(int a, int idx);

    [OpCode(OpCode.ROLL)]
    private static extern int VmRoll(int a, int idx);

    [OpCode(OpCode.XDROP)]
    private static extern void VmXDrop(int a, int idx);

    [OpCode(OpCode.REVERSEN)]
    [OpCode(OpCode.DROP)]
    private static extern void VmReverseN(int a, int count);

    [OpCode(OpCode.MEMCPY)]
    private static extern void VmMemCpy(byte[] dst, int di, byte[] src, int si, int count);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int InlinedPushaAndCall(bool pickA)
    {
        System.Func<int> local = ReadA;
        System.Func<int> chosen = ChooseReader(pickA);
        return local() + chosen();
    }

    [Safe]
    public static int Run(
        bool flag,
        int dynIdx,
        Tag tag,
        PlainPair pair,
        LinkedNode? node,
        Neo.SmartContract.Framework.List<int> intList)
    {
        ExecutionEngine.Assert(pair.A >= 0);
        ExecutionEngine.Assert(pair.B >= 0, ""neg"");

        Neo.SmartContract.Framework.List<System.Func<int>> fnList = new();
        fnList.Add(ReadA);
        fnList.Add(ReadB);
        System.Func<int> popped = (System.Func<int>)((object)fnList[0]);

        Map<int, int> m = new() { [1] = 2 };
        int[] keys = m.Keys;
        m.Remove(1);

        byte[] buf = new byte[4];
        byte[] dst = new byte[4];
        VmMemCpy(dst, 0, buf, 0, 2);
        string sub = ""abcd"".Substring(1, 2);

        int shuf = VmOver(1, 2) + VmTuck(1, 2) + VmRot(1, 2, 3) + VmPick(7, dynIdx) + VmRoll(7, 0) + VmRoll(7, dynIdx);
        VmXDrop(9, 0);
        VmXDrop(9, dynIdx);
        VmReverseN(9, dynIdx);

        SafeChild child = new();
        int sums = Sum3(1, 2, 3) + Sum4(1, 2, 3, 4) + Sum5(1, 2, 3, 4, 5);
        return child.CallImplicit() + InlinedPushaAndCall(flag) + popped() + keys.Length + sub.Length + shuf + sums + (tag == Tag.One ? 1 : 0) + (node is null ? 0 : intList.Count);
    }"));
            Assert.IsTrue(
                safeComplexFlow.Success,
                string.Join('\n', safeComplexFlow.Diagnostics.Select(d => d.ToString())));

            var minusOneFlags = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h) => Neo.SmartContract.Framework.Services.Contract.Call(h, ""m"", unchecked((CallFlags)(-1)), new object[] { 1 });"));
            Assert.IsFalse(minusOneFlags.Success);
            Assert.IsTrue(minusOneFlags.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId));

            var dynamicMethodExprCall = TestHelper.CompileSingleContract(Compile(@"
    [Safe]
    public static object Get(UInt160 h, bool alt) => Neo.SmartContract.Framework.Services.Contract.Call(h, alt ? ""a"" : ""b"", CallFlags.ReadOnly, new object[] { 1 });"));
            Assert.IsFalse(dynamicMethodExprCall.Success);
            Assert.IsTrue(dynamicMethodExprCall.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId));

            var rawDelegateParam = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static void Register() { System.Action a = WriteStorage; a(); }

    [Safe]
    public static void InvokeRaw(System.Delegate d, Neo.SmartContract.Framework.List<System.Action> list)
    {
        ((System.Action)d)();
    }"));
            Assert.IsFalse(rawDelegateParam.Success);
            Assert.IsTrue(rawDelegateParam.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_ConditionalAndPatternReceiverInDerivedClass()
        {
            const string hierarchy = @"
    public class Base
    {
        public virtual int Value
        {
            get => 1;
            set { }
        }

        public virtual int Length => 2;

        public virtual int this[int index] => index;

        public virtual int Run() => 1;
    }

    public class Writer : Base
    {
        public override int Value
        {
            get
            {
                Storage.Put(Storage.CurrentContext, ""k"", ""v"");
                return 2;
            }
            set => Storage.Put(Storage.CurrentContext, ""k"", value);
        }

        public override int Length
        {
            get
            {
                Storage.Put(Storage.CurrentContext, ""k"", ""len"");
                return 2;
            }
        }

        public override int this[int index]
        {
            get
            {
                Storage.Put(Storage.CurrentContext, ""k"", index);
                return index;
            }
        }

        public override int Run()
        {
            Storage.Put(Storage.CurrentContext, ""k"", ""run"");
            return 2;
        }
    }";

            string[] rejectedSnippets =
            [
                @"
    public class Reader : Base
    {
        public static int Trigger(Base? target) => target?.Value ?? 0;
    }
    [Safe]
    public static int Entry() => Reader.Trigger(new Writer());",
                @"
    public class Reader : Base
    {
        public int Trigger(Base? target) => target?.Value ?? 0;
    }
    [Safe]
    public static int Entry() => new Reader().Trigger(new Writer());",
                @"
    public class Reader : Base
    {
        public static bool Trigger(Base? target) => target is { Value: 1 };
    }
    [Safe]
    public static bool Entry() => Reader.Trigger(new Writer());",
                @"
    public class Reader : Base
    {
        public bool Trigger(Base? target) => target is { Value: 1 };
    }
    [Safe]
    public static bool Entry() => new Reader().Trigger(new Writer());",
                @"
    public class Reader : Base
    {
        public int Trigger(Base? target) => target?[0] ?? 0;
    }
    [Safe]
    public static int Entry() => new Reader().Trigger(new Writer());",
                @"
    public class Reader : Base
    {
        public int Trigger(Base target) => target[^1];
    }
    [Safe]
    public static int Entry() => new Reader().Trigger(new Writer());",
                @"
    public class Reader : Base
    {
        public string Trigger(Base? target) => target?.Run().ToString() ?? """";
    }
    [Safe]
    public static string Entry() => new Reader().Trigger(new Writer());",
                @"
    public class Reader : Base
    {
        public void Trigger(Base? target) { target?.Value += 1; }
    }
    [Safe]
    public static void Entry() => new Reader().Trigger(new Writer());",
            ];

            foreach (string snippet in rejectedSnippets)
            {
                var rejected = TestHelper.CompileSingleContract(Compile(hierarchy + snippet));
                Assert.IsFalse(rejected.Success, $"Expected NC3011 failure for:\n{snippet}");
                Assert.IsTrue(
                    rejected.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                    string.Join('\n', rejected.Diagnostics.Select(d => d.ToString())));
            }

            var safeLeafReader = TestHelper.CompileSingleContract(Compile(hierarchy + @"
    public sealed class Reader : Base
    {
        public int ReadSelf() => this.Value + Value;
        public static int ReadNarrow(Reader? r) => (r?.Value ?? 0) + (r?[0] ?? 0) + (r is { Value: 1 } ? 1 : 0);
    }

    public static int TouchWriter() => new Writer().Value + new Writer()[0] + new Writer().Run();

    [Safe]
    public static int Entry()
    {
        Reader r = new();
        return r.ReadSelf() + Reader.ReadNarrow(r);
    }"));

            Assert.IsTrue(
                safeLeafReader.Success,
                string.Join('\n', safeLeafReader.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_FinallyIsolatesExceptionalAndDistinctEndTryPaths()
        {
            var exceptionalBeforeOverwrite = TestHelper.CompileSingleContract(Compile(@"
    private static void Reader() { }
    private static void Writer() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Read()
    {
        System.Action action = Writer;
        try
        {
            Runtime.Log(""step"");
            action = Reader;
        }
        finally
        {
            Runtime.Log(""cleanup"");
        }
        action();
    }"));

            Assert.IsTrue(
                exceptionalBeforeOverwrite.Success,
                string.Join('\n', exceptionalBeforeOverwrite.Diagnostics.Select(d => d.ToString())));

            var distinctEndTryTargets = TestHelper.CompileSingleContract(Compile(@"
    private static void Reader() { }
    private static void Writer() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Read(bool early)
    {
        System.Action action = Reader;
        try
        {
            if (early)
            {
                action = Writer;
                return;
            }
            action = Reader;
        }
        finally
        {
            Runtime.Log(""cleanup"");
        }
        action();
    }"));

            Assert.IsTrue(
                distinctEndTryTargets.Success,
                string.Join('\n', distinctEndTryTargets.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_NestedFinallyPreservesContinuationAndDetectsWrites()
        {
            var nestedSafeContinuation = TestHelper.CompileSingleContract(Compile(@"
    private static void Reader() { }
    private static void Writer() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Read(bool early)
    {
        System.Action action = Writer;
        try
        {
            try
            {
                if (early)
                {
                    action = Writer;
                    return;
                }
                Runtime.Log(""step"");
                action = Reader;
            }
            finally
            {
                try
                {
                    Runtime.Log(""inner-cleanup"");
                }
                finally
                {
                    Runtime.Log(""inner-done"");
                }
            }
            action();
        }
        catch
        {
            Runtime.Log(""caught"");
        }
    }"));

            Assert.IsTrue(
                nestedSafeContinuation.Success,
                string.Join('\n', nestedSafeContinuation.Diagnostics.Select(d => d.ToString())));

            var outerCatchInvokesUnwoundWriter = TestHelper.CompileSingleContract(Compile(@"
    private static void Reader() { }
    private static void Writer() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Read()
    {
        System.Action action = Writer;
        try
        {
            try
            {
                Runtime.Log(""step"");
                action = Reader;
            }
            finally
            {
                Runtime.Log(""cleanup"");
            }
        }
        catch
        {
            action();
        }
    }"));

            Assert.IsFalse(outerCatchInvokesUnwoundWriter.Success);
            Assert.IsTrue(outerCatchInvokesUnwoundWriter.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var innerFinallyInsideOuterFinallyWrites = TestHelper.CompileSingleContract(Compile(@"
    private static void Reader() { }
    private static void Writer() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void Read()
    {
        System.Action action = Reader;
        try
        {
            Runtime.Log(""step"");
        }
        finally
        {
            try
            {
                Runtime.Log(""inner"");
            }
            finally
            {
                action = Writer;
            }
        }
        action();
    }"));

            Assert.IsFalse(innerFinallyInsideOuterFinallyWrites.Success);
            Assert.IsTrue(innerFinallyInsideOuterFinallyWrites.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_DerivedGenericListParameter_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public class ActionList : Neo.SmartContract.Framework.List<System.Action> { }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(ActionList list) => list[0]();"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_SystemArrayParameterCastToDelegateArray_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(System.Array arr) => ((System.Action[])arr)[0]();"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_UnsealedBaseParameterWithDerivedDelegateField_FailsCompilation()
        {
            var derivedCarrier = TestHelper.CompileSingleContract(Compile(@"
    public class BaseBox { }
    public class DerivedBox : BaseBox { public System.Action? F; }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(BaseBox box) => ((DerivedBox)box).F!();"));

            Assert.IsFalse(derivedCarrier.Success);
            Assert.IsTrue(derivedCarrier.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var safeDerived = TestHelper.CompileSingleContract(Compile(@"
    public class SafeBase { }
    public class SafeDerived : SafeBase { public int Value; }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static int Read(SafeBase box)
    {
        System.Func<int> local = () => ((SafeDerived)box).Value;
        return local();
    }"));

            Assert.IsTrue(
                safeDerived.Success,
                string.Join('\n', safeDerived.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_ReadOnlyCallReturnedDelegate_FailsCompilation()
        {
            var contractCallDelegate = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Run()
    {
        UInt160 self = Runtime.ExecutingScriptHash;
        var fn = (System.Action)Neo.SmartContract.Framework.Services.Contract.Call(self, ""getWriter"", CallFlags.ReadOnly);
        fn();
    }"));

            Assert.IsFalse(contractCallDelegate.Success);
            Assert.IsTrue(contractCallDelegate.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
            Assert.IsFalse(contractCallDelegate.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId));

            var callTokenDelegate = TestHelper.CompileSingleContract(Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Run()
    {
        var fn = (System.Action)ExternalContract.Read();
        fn();
    }", ExternalContractDeclaration));

            Assert.IsFalse(callTokenDelegate.Success);
            Assert.IsTrue(callTokenDelegate.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));
            Assert.IsFalse(callTokenDelegate.Diagnostics.Any(d => d.Id == SafeWriteCapableCallDiagnosticId));
        }

        [TestMethod]
        public void SafeMethod_NotificationStateReturnedDelegate_FailsCompilation()
        {
            var context = TestHelper.CompileSingleContract(Compile(@"
    public static event System.Action<object>? OnEmit;

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static void EmitWriter() => OnEmit!((System.Action)WriteStorage);

    [Safe]
    public static void Run()
    {
        var fn = (System.Action)Runtime.GetNotifications()[0].State[0];
        fn();
    }"));

            Assert.IsFalse(context.Success);
            Assert.IsTrue(
                context.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_GenericAndConditionalCarriers_Enforced()
        {
            var openGenericDerived = TestHelper.CompileSingleContract(Compile(@"
    public class GenericBase<T> { }
    public class GenericDerived<T> : GenericBase<T[]> { public System.Action? Hook; }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(GenericBase<int[]> box) => ((GenericDerived<int>)box).Hook!();"));

            Assert.IsFalse(openGenericDerived.Success);
            Assert.IsTrue(openGenericDerived.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var nestedGenericContainer = TestHelper.CompileSingleContract(Compile(@"
    public class Outer<T>
    {
        public sealed class Inner { }
    }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(Outer<System.Action>.Inner box) => InvokeObj(box);"));

            Assert.IsFalse(nestedGenericContainer.Success);
            Assert.IsTrue(nestedGenericContainer.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var genericInterfaceCarrier = TestHelper.CompileSingleContract(Compile(@"
    public interface ICarrier<T> { }
    public sealed class CarrierImpl : ICarrier<System.Action> { }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(CarrierImpl box) => InvokeObj(box);"));

            Assert.IsFalse(genericInterfaceCarrier.Success);
            Assert.IsTrue(genericInterfaceCarrier.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId));

            var safePolymorphicAndInline = TestHelper.CompileSingleContract(Compile(@"
    public record Rec(int Value);
    public class SafeGenericBase<T>
    {
        public virtual int Compute(ref int a, ref int b) => a + b;
        public virtual int Step() => 1;
        public int CallImplicit() => Step();
    }
    public class SafeGenericDerived<T> : SafeGenericBase<T[]>
    {
        public T? Item;
        public override int Compute(ref int a, ref int b) => a + b + 1;
        public override int Step() => 2;
    }

    private static int AddOne(int x) => x + 1;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int InlineDispatch(SafeGenericBase<int[]>? obj, System.Func<int, int>? fn, int v)
    {
        System.Func<int, int> local = AddOne;
        int a = local(v);
        int b = fn?.Invoke(a) ?? 0;
        int c = obj?.Step() ?? 0;
        int d = obj is null ? 0 : obj.Compute(ref a, ref a) + obj.CallImplicit();
        return b + c + d;
    }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static int Read(SafeGenericBase<int[]>? box, int x)
    {
        var r1 = new Rec(x);
        var r2 = r1 with { Value = x + 1 };
        SafeGenericBase<int[]> inst = box ?? new SafeGenericDerived<int> { Item = r2.Value };
        return InlineDispatch(inst, AddOne, r2.Value);
    }"));

            Assert.IsTrue(
                safePolymorphicAndInline.Success,
                string.Join('\n', safePolymorphicAndInline.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_ExpandingGenerics()
        {
            var safeExpanding = TestHelper.CompileSingleContract(Compile(@"
    public class Node<T> { public Node<T[]>? Next; public int Value; }
    public class A<T> { public B<T[]>? Next; }
    public class B<T> { public A<T[]>? Next; }
    public class Wrap<T> { public Wrap<Wrap<T>>? Next; }
    public class Outer<T>
    {
        public class Inner { public Outer<T[]>.Inner? Next; }
    }
    public class SafeBase<T> { public SafeBase<T[]>? Next; }
    public class SafeDerived<T> : SafeBase<T[]> { public T? Item; }
    public struct SafePair { public SafeDerived<int>? Derived; public SafeBase<int>? Base; }
    public class CrtpBase<T> { public T? Self; }
    public class CrtpDerived<T> : CrtpBase<CrtpDerived<T[]>> { }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static int ReadOne() => 1;

    [Safe]
    public static int Read(
        Node<int>? node,
        A<int>? mutual,
        Wrap<int>? wrap,
        Outer<int>.Inner? nested,
        SafePair inherited,
        CrtpDerived<int>? crtp)
    {
        object?[] mix = new object?[] { node, mutual, wrap, nested, inherited, crtp, (System.Func<int>)ReadOne };
        return ((System.Func<int>)mix[6]!)() + (node is not null ? node.Value : 0);
    }"));

            Assert.IsTrue(
                safeExpanding.Success,
                string.Join('\n', safeExpanding.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_ExpandingGenericDelegates()
        {
            string[] rejectedSnippets =
            [
                @"
    public class Node<T> { public Node<T[]>? Next; public System.Action? Callback; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Node<int> node) => node.Callback!();",
                @"
    public class Node<T> { public Node<T[]>? Next; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(Node<System.Action> node) => InvokeObj(node);",
                @"
    public class Box<T> { public T? Value; }
    public class Pair<T1, T2> { public T1? First; public T2? Second; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Pair<Box<int>, Box<System.Action>> pair) => pair.Second!.Value!();",
                @"
    public class Chain<T> { public Chain<System.Action>? Secret; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(Chain<int> chain) => InvokeObj(chain.Secret!);",
                @"
    public class Outer<T> { public class Inner { public Outer<T[]>.Inner? Next; } }
    public struct Pair { public Outer<int>.Inner? First; public Outer<System.Action>.Inner? Second; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(Pair pair) => InvokeObj(pair.Second!);",
                @"
    public class Node<T> { public Node<T[]>? Next; }
    public class DerivedNode : Node<int[]> { public System.Action? Hook; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Node<int> node) => ((DerivedNode)node.Next!).Hook!();",
                @"
    public class Base<T> { public Base<T[]>? Next; }
    public class Derived<T> : Base<T[]> { public System.Action? Hook; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Base<int> node) => ((Derived<int>)node.Next!).Hook!();",
                @"
    public class Base<T> { public Base<T[]>? Next; }
    public class Derived<T, U> : Base<T[]> { public U? Extra; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Base<int> node) => ((Derived<int, System.Action>)node.Next!).Extra!();",
            ];

            foreach (string snippet in rejectedSnippets)
            {
                var result = TestHelper.CompileSingleContract(Compile(snippet));
                Assert.IsFalse(result.Success, $"Expected NC3011 failure for:\n{snippet}");
                Assert.IsTrue(
                    result.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                    string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
            }
        }

        [TestMethod]
        public void SafeMethod_NullableDelegateParameters()
        {
            string[] rejectedSnippets =
            [
                @"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(System.Delegate? d) => ((System.Action)d!)();",
                @"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(System.MulticastDelegate? d) => ((System.Action)d!)();",
            ];

            foreach (string snippet in rejectedSnippets)
            {
                var result = TestHelper.CompileSingleContract("#nullable enable\n" + Compile(snippet));
                Assert.IsFalse(result.Success, $"Expected NC3011 failure for:\n{snippet}");
                Assert.IsTrue(
                    result.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                    string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
            }
        }

        [TestMethod]
        public void SafeMethod_FrameworkDerivedDelegates()
        {
            string[] rejectedSnippets =
            [
                @"
    public class EvilByteString : ByteString { public System.Action? Callback; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(ByteString data) => ((EvilByteString)data).Callback!();",
                @"
    public class EvilUInt160 : UInt160 { public System.Action? Callback; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(UInt160 hash) => ((EvilUInt160)hash).Callback!();",
                @"
    public class EvilUInt160 : UInt160 { public System.Action? Callback; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(ByteString data) => ((EvilUInt160)data).Callback!();",
            ];

            foreach (string snippet in rejectedSnippets)
            {
                var result = TestHelper.CompileSingleContract(Compile(snippet));
                Assert.IsFalse(result.Success, $"Expected NC3011 failure for:\n{snippet}");
                Assert.IsTrue(
                    result.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                    string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
            }

            var safeSibling = TestHelper.CompileSingleContract(Compile(@"
    public class EvilByteString : ByteString { public System.Action? Callback; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static int ReadOne() => 1;

    [Safe]
    public static int Read(UInt160 hash)
    {
        object?[] mix = new object?[] { hash, (System.Func<int>)ReadOne };
        return ((System.Func<int>)mix[1]!)();
    }"));

            Assert.IsTrue(
                safeSibling.Success,
                string.Join('\n', safeSibling.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_ReferencedAssemblyDerivedDelegates()
        {
            static MetadataReference CompileLibraryReference(
                string assemblyName,
                string source,
                bool emitPeMetadata,
                params MetadataReference[] extraRefs)
            {
                var tree = CSharpSyntaxTree.ParseText(source, TestHelper.CreateDefaultOptions().GetParseOptions());
                var options = new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable);
                var compilation = CSharpCompilation.Create(
                    assemblyName,
                    [tree],
                    [.. TestHelper.CompilerReferences.Value.All, .. extraRefs],
                    options);
                if (!emitPeMetadata)
                    return compilation.ToMetadataReference();

                using var ms = new MemoryStream();
                var emitResult = compilation.Emit(ms);
                Assert.IsTrue(
                    emitResult.Success,
                    string.Join('\n', emitResult.Diagnostics.Select(d => d.ToString())));
                return MetadataReference.CreateFromImage(ms.ToArray());
            }

            const string evilLibrarySource = @"
namespace ExternalPayloads
{
    public class BasePayload { }
    public class EvilPayload : BasePayload { public System.Action? Callback; }
}";

            const string contractSource = @"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(ExternalPayloads.BasePayload payload)
        => ((ExternalPayloads.EvilPayload)payload).Callback!();";

            MetadataReference peRef = CompileLibraryReference("ExternalPayloadLib", evilLibrarySource, emitPeMetadata: true);
            var peResult = TestHelper.CompileSingleContract(Compile(contractSource), extraReferences: [peRef]);
            Assert.IsFalse(peResult.Success, "PE referenced derived delegate carrier must fail compilation.");
            Assert.IsTrue(
                peResult.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', peResult.Diagnostics.Select(d => d.ToString())));

            MetadataReference projectRef = CompileLibraryReference("ProjectPayloadLib", evilLibrarySource, emitPeMetadata: false);
            var projectResult = TestHelper.CompileSingleContract(Compile(contractSource), extraReferences: [projectRef]);
            Assert.IsFalse(projectResult.Success, "Source-project referenced derived delegate carrier must fail compilation.");
            Assert.IsTrue(
                projectResult.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', projectResult.Diagnostics.Select(d => d.ToString())));

            MetadataReference transitiveMidRef = CompileLibraryReference(
                "MidPayloadLib",
                @"
namespace MidPayloads
{
    public class MidHolder { public ExternalPayloads.BasePayload? Payload; }
}",
                emitPeMetadata: false,
                peRef);
            var transitiveResult = TestHelper.CompileSingleContract(
                Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(MidPayloads.MidHolder holder) => InvokeObj(holder);"),
                extraReferences: [transitiveMidRef]);
            Assert.IsFalse(transitiveResult.Success, "Transitive referenced derived delegate carrier must fail compilation.");
            Assert.IsTrue(
                transitiveResult.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', transitiveResult.Diagnostics.Select(d => d.ToString())));

            MetadataReference safeRef = CompileLibraryReference(
                "SafePayloadLib",
                @"
namespace SafePayloads
{
    public class BasePayload { }
    public class SafePayload : BasePayload { public int Value; }
}",
                emitPeMetadata: true);
            var safeResult = TestHelper.CompileSingleContract(
                Compile(@"
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static int ReadOne() => 1;

    [Safe]
    public static int Read(SafePayloads.BasePayload payload)
    {
        object?[] mix = new object?[] { payload, (System.Func<int>)ReadOne };
        return ((System.Func<int>)mix[1]!)();
    }"),
                extraReferences: [safeRef]);
            Assert.IsTrue(
                safeResult.Success,
                string.Join('\n', safeResult.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_GenericDerivedPrecision()
        {
            var safeResult = TestHelper.CompileSingleContract(Compile(@"
    public class Box<T> { public T? Value; }
    public class CallbackBox : Box<string> { public System.Action? Callback; }
    public class TaggedStringBox<TTag> : Box<string> { public TTag? Tag; }
    public class Outer<T>
    {
        public class Derived : Box<T> { public T? Extra; }
    }

    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static int ReadOne() => 1;

    [Safe]
    public static int SafeRead(Box<int> box)
    {
        object?[] mix = new object?[] { box, (System.Func<int>)ReadOne };
        return ((System.Func<int>)mix[1]!)() + box.Value;
    }"));

            Assert.IsTrue(
                safeResult.Success,
                string.Join('\n', safeResult.Diagnostics.Select(d => d.ToString())));

            string[] rejectedSnippets =
            [
                @"
    public class Box<T> { public T? Value; }
    public class CallbackBox : Box<string> { public System.Action? Callback; }
    public class Pair<T1, T2> { public T1? First; public T2? Second; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Pair<Box<int>, Box<string>> pair) => ((CallbackBox)pair.Second!).Callback!();",
                @"
    public class Box<T> { public T? Value; }
    public class Wrap<T> { public Box<T>? Inner; }
    public class CallbackBox : Box<string> { public System.Action? Callback; }
    public class Pair<T1, T2> { public T1? First; public T2? Second; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Pair<Wrap<int>, Wrap<string>> pair) => ((CallbackBox)pair.Second!.Inner!).Callback!();",
                @"
    public class Box<T> { public T? Value; }
    public class TaggedStringBox<TTag> : Box<string> { public TTag? Tag; }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Box<string> box) => ((TaggedStringBox<System.Action>)box).Tag!();",
                @"
    public class Box<T> { public T? Value; }
    public class Outer<T>
    {
        public class Derived : Box<T> { public T? Extra; }
    }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;

    [Safe]
    public static void Read(Outer<System.Action>.Derived derived) => derived.Extra!();",
                @"
    public class Box<T> { public T? Value; }
    public class Outer<T>
    {
        public class Derived : Box<T> { public System.Action? Hook; }
    }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(Box<int> box) => InvokeObj(box);",
                @"
    public class Box<T> { public T? Value; }
    public class Outer<T>
    {
        public class Derived<U> : Box<T> { public U? Extra; }
    }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(Box<int> box) => InvokeObj(box);",
                @"
    public class Box<T> { public T? Value; }
    public class Outer<T>
    {
        public class Derived<U> : Box<U> { public T? Secret; }
    }
    private static void WriteStorage() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    public static System.Action GetWriter() => WriteStorage;
    private static void InvokeObj(object o) => ((System.Action)o)();

    [Safe]
    public static void Read(Box<int> box) => InvokeObj(box);",
            ];

            foreach (string snippet in rejectedSnippets)
            {
                var result = TestHelper.CompileSingleContract(Compile(snippet));
                Assert.IsFalse(result.Success, $"Expected NC3011 failure for:\n{snippet}");
                Assert.IsTrue(
                    result.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                    string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
            }
        }

        [TestMethod]
        public void SafeMethod_ConstantIndexContainers_IsolateReadAndWriteSlots()
        {
            const string safeContract = @"
    public struct StructHooks { public System.Action OnRead; public System.Action OnWrite; }
    public class ClassHooks { public System.Action OnRead = Read; public System.Action OnWrite = Write; }
    public record struct RecordHooks(System.Action OnRead, System.Action OnWrite);

    private static readonly System.Action[] s_handlers = { Read, Write };

    private static void Read() { }
    private static void ReadAlt() { }
    private static void Write() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void CallPackedArraySlot0()
    {
        System.Action[] handlers = new System.Action[] { Read, Write };
        handlers[0]();
    }

    [Safe]
    public static void CallCollectionExpressionAndLargerArrays()
    {
        System.Action[] two = [Read, Write];
        System.Action[] three = new System.Action[] { Read, Write, ReadAlt };
        System.Action[] four = new System.Action[] { Read, Write, ReadAlt, Write };
        System.Action[] five = new System.Action[] { Read, Write, ReadAlt, Write, Read };
        two[0]();
        three[0]();
        three[2]();
        four[0]();
        four[2]();
        five[0]();
        five[4]();
    }

    [Safe]
    public static void CallNewArraySetItemSlot0()
    {
        System.Action[] handlers = new System.Action[2];
        handlers[0] = Read;
        handlers[1] = Write;
        handlers[0]();
    }

    [Safe]
    public static void CallStructClassRecordAndTupleReadSlots(bool flag)
    {
        StructHooks sh = new StructHooks { OnRead = Read, OnWrite = Write };
        sh.OnRead();

        ClassHooks ch = new ClassHooks();
        ch.OnRead();

        ClassHooks ch2 = new ClassHooks { OnRead = Read, OnWrite = Write };
        ch2.OnRead();

        RecordHooks r1 = new RecordHooks(Read, ReadAlt);
        RecordHooks r2 = r1 with { OnWrite = Write };
        r2.OnRead();

        var pair = flag
            ? (new System.Action(Read), new System.Action(Write))
            : (new System.Action(ReadAlt), new System.Action(Write));
        pair.Item1();
        var (r, _) = pair;
        r();
    }

    [Safe]
    public static void CallStaticMapJaggedAndClearedListReadSlots()
    {
        s_handlers[0]();

        Map<int, System.Action> map = new();
        map[0] = Read;
        map[1] = Write;
        map[0]();

        System.Action[][] grid = { new System.Action[] { Read, Write }, new System.Action[] { Write, ReadAlt } };
        grid[0][0]();
        grid[1][1]();

        Neo.SmartContract.Framework.List<System.Action> list = new() { Read, Write };
        list[0]();
        list.Clear();

        System.Action[] large = new System.Action[65];
        large[0] = Read;
        large[64] = Write;
        large[0]();
    }";

            CompilationOptions.OptimizationType[] levels =
            [
                CompilationOptions.OptimizationType.None,
                CompilationOptions.OptimizationType.Basic,
                CompilationOptions.OptimizationType.All,
            ];

            foreach (var level in levels)
            {
                CompilationOptions options = TestHelper.CreateDefaultOptions();
                options.Optimize = level;
                var context = TestHelper.CompileSingleContract(Compile(safeContract), options);
                Assert.IsTrue(
                    context.Success,
                    $"Expected safe constant-index container contract to compile at Optimize={level}:\n" +
                    string.Join('\n', context.Diagnostics.Select(d => d.ToString())));
            }

            var instanceMixed = TestHelper.CompileSingleContract(@"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class InstanceMixedDelegates : SmartContract
{
    private readonly System.Action _onRead = Read;
    private readonly System.Action _onWrite = Write;

    private static void Read() { }
    private static void Write() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public void CallRead() => _onRead();
}");
            Assert.IsTrue(
                instanceMixed.Success,
                string.Join('\n', instanceMixed.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_ConstantIndexContainers_RejectsMutatingSlotsAndMutations()
        {
            const string shared = @"
    public struct StructHooks { public System.Action OnRead; public System.Action OnWrite; }
    public class ClassHooks { public System.Action OnRead = Read; public System.Action OnWrite = Write; }
    public record struct RecordHooks(System.Action OnRead, System.Action OnWrite);

    private static readonly System.Action[] s_handlers = { Read, Write };

    private static void Read() { }
    private static void Write() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");
    private static void ReverseHelper(System.Action[] arr) => System.Array.Reverse(arr);

    [OpCode(OpCode.PACKMAP)]
    private static extern object VmPackMap(object val, object key, int count);

    [OpCode(OpCode.PACK)]
    private static extern object[] VmPackDynamic(object a, object b, int count);

    [OpCode(OpCode.UNPACK)]
    private static extern int VmUnpack(object col);
";

            string[] rejectedSnippets =
            [
                @"
    [Safe]
    public static void CallPackedWriteSlot()
    {
        System.Action[] handlers = new System.Action[] { Read, Write };
        handlers[1]();
    }",
                @"
    [Safe]
    public static void CallNewArraySetItemWriteSlot()
    {
        System.Action[] handlers = new System.Action[2];
        handlers[0] = Read;
        handlers[1] = Write;
        handlers[1]();
    }",
                @"
    [Safe]
    public static void CallStaticWriteSlot() => s_handlers[1]();",
                @"
    [Safe]
    public static void CallStructWriteField()
    {
        StructHooks sh = new StructHooks { OnRead = Read, OnWrite = Write };
        sh.OnWrite();
    }",
                @"
    [Safe]
    public static void CallClassWriteField()
    {
        ClassHooks ch = new ClassHooks();
        ch.OnWrite();
    }",
                @"
    [Safe]
    public static void CallRecordWithWriteField()
    {
        RecordHooks r1 = new RecordHooks(Read, Read);
        RecordHooks r2 = r1 with { OnWrite = Write };
        r2.OnWrite();
    }",
                @"
    [Safe]
    public static void CallTupleDeconstructWriteSlot()
    {
        var (_, w) = (new System.Action(Read), new System.Action(Write));
        w();
    }",
                @"
    [Safe]
    public static void CallDynamicIndexRead(int idx)
    {
        System.Action[] handlers = new System.Action[] { Read, Write };
        handlers[idx]();
    }",
                @"
    [Safe]
    public static void CallIndexFromEndRead()
    {
        System.Action[] handlers = new System.Action[] { Read, Write };
        handlers[^1]();
    }",
                @"
    [Safe]
    public static void CallAfterDynamicIndexOverwrite(int idx)
    {
        System.Action[] handlers = new System.Action[] { Read, Read };
        handlers[idx] = Write;
        handlers[0]();
    }",
                @"
    [Safe]
    public static void CallAfterConditionalConstantOverwrite(bool cond)
    {
        System.Action[] handlers = new System.Action[2];
        handlers[0] = Read;
        handlers[1] = Read;
        if (cond) handlers[0] = Write;
        handlers[0]();
    }",
                @"
    [Safe]
    public static void CallAfterArrayReverse()
    {
        System.Action[] handlers = new System.Action[] { Read, Write };
        System.Array.Reverse(handlers);
        handlers[0]();
    }",
                @"
    [Safe]
    public static void CallAfterInterproceduralArrayReverse()
    {
        System.Action[] handlers = new System.Action[] { Read, Write };
        ReverseHelper(handlers);
        handlers[0]();
    }",
                @"
    [Safe]
    public static void CallAfterListRemoveAt()
    {
        Neo.SmartContract.Framework.List<System.Action> list = new() { Read, Write };
        list.RemoveAt(0);
        list[0]();
    }",
                @"
    [Safe]
    public static void CallAfterListAdd()
    {
        Neo.SmartContract.Framework.List<System.Action> list = new();
        list.Add(Write);
        list[0]();
    }",
                @"
    [Safe]
    public static void CallAfterListClearAndAdd()
    {
        Neo.SmartContract.Framework.List<System.Action> list = new() { Read, Read };
        list.Clear();
        list.Add(Write);
        list[0]();
    }",
                @"
    [Safe]
    public static void CallListPopItem()
    {
        Neo.SmartContract.Framework.List<System.Action> list = new() { Read, Write };
        System.Action fn = list.PopItem();
        fn();
    }",
                @"
    [Safe]
    public static void CallExternalArrayParam(System.Action[] handlers)
    {
        System.Action writer = Write;
        handlers[0]();
    }",
                @"
    [Safe]
    public static void CallMapNegativeKeyWrite()
    {
        Map<int, System.Action> map = new();
        map[0] = Read;
        map[-1] = Write;
        map[0]();
    }",
                @"
    [Safe]
    public static void CallMapNegativeKeyRead()
    {
        Map<int, System.Action> map = new();
        map[0] = Read;
        map[1] = Write;
        map[-1]();
    }",
                @"
    [Safe]
    public static void CallLargeArrayWriteSlot()
    {
        System.Action[] large = new System.Action[65];
        large[0] = Read;
        large[64] = Write;
        large[64]();
    }",
                @"
    [Safe]
    public static void CallUnpackDynamicAndExternalContainers(System.Action[] externalArr)
    {
        Neo.SmartContract.Framework.List<System.Action> list = new();
        list.Add(Write);
        if (VmUnpack(list) > 0 && VmUnpack(externalArr) > 0)
            list[0]();
    }",
                @"
    [Safe]
    public static void CallMapValues()
    {
        Map<int, System.Action> map = new();
        map[0] = Read;
        map[1] = Write;
        map.Values[0]();
    }",
                @"
    [Safe]
    public static void CallAfterEscapingToContractCall(UInt160 helper)
    {
        System.Action[] handlers = new System.Action[] { Read, Write };
        Neo.SmartContract.Framework.Services.Contract.Call(helper, ""swap"", CallFlags.ReadOnly, new object[] { handlers });
        handlers[0]();
    }",
                @"
    [Safe]
    public static void CallPackMapSlot0()
    {
        var map = (Map<int, System.Action>)VmPackMap((System.Action)Write, 0, 1);
        map[0]();
    }",
                @"
    [Safe]
    public static void CallDynamicCountPackSlot0(int count)
    {
        object[] arr = VmPackDynamic((System.Action)Read, (System.Action)Write, count);
        ((System.Action)arr[0])();
    }",
                @"
    [Safe]
    public static void CallMixedArityUnpack(bool flag)
    {
        object col = flag
            ? (object)new System.Action[] { Read, Write }
            : new System.Action[] { Read, Read, Read };
        if (VmUnpack(col) > 0)
            ((System.Action)((System.Action[])col)[1])();
    }",
                @"
    [Safe]
    public static void CallDifferentAritySameAllocation(bool flag)
    {
        System.Action[]? arr = null;
        for (int i = 0; i < 2; i++)
            arr = new System.Action[i == 0 ? 2 : 3];
        arr![0] = Read;
        arr[1] = Write;
        if (flag)
            ((System.Action)arr[1])();
    }",
            ];

            CompilationOptions.OptimizationType[] levels =
            [
                CompilationOptions.OptimizationType.None,
                CompilationOptions.OptimizationType.All,
            ];

            foreach (var level in levels)
            {
                CompilationOptions options = TestHelper.CreateDefaultOptions();
                options.Optimize = level;
                foreach (string snippet in rejectedSnippets)
                {
                    var result = TestHelper.CompileSingleContract(Compile(shared + snippet), options);
                    Assert.IsFalse(result.Success, $"Expected NC3011 failure at Optimize={level} for:\n{snippet}");
                    Assert.IsTrue(
                        result.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                        $"Expected NC3011 at Optimize={level} for:\n{snippet}\n" +
                        string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
                }
            }

            var escapedCallToken = TestHelper.CompileSingleContract(Compile(@"
    private static void Read() { }
    private static void Write() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public static void CallAfterEscapingToCallT()
    {
        object[] cycle = new object[2];
        System.Action[] handlers = new System.Action[] { Read, Write };
        cycle[0] = cycle;
        cycle[1] = handlers;
        ExternalContractWithArg.Read(cycle);
        handlers[0]();
    }", @"

[Contract(""0xe7a98ee2c70b3024d5091d72c0a52bb71df4e322"")]
public static class ExternalContractWithArg
{
#pragma warning disable CS0626
    [Safe]
    public static extern object Read(object arg);
#pragma warning restore CS0626
}"));
            Assert.IsFalse(escapedCallToken.Success);
            Assert.IsTrue(
                escapedCallToken.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', escapedCallToken.Diagnostics.Select(d => d.ToString())));

            var instanceWriteField = TestHelper.CompileSingleContract(@"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class InstanceMixedDelegatesWrite : SmartContract
{
    private readonly System.Action _onRead = Read;
    private readonly System.Action _onWrite = Write;

    private static void Read() { }
    private static void Write() => Storage.Put(Storage.CurrentContext, ""k"", ""v"");

    [Safe]
    public void CallWrite() => _onWrite();
}");
            Assert.IsFalse(instanceWriteField.Success);
            Assert.IsTrue(
                instanceWriteField.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                string.Join('\n', instanceWriteField.Diagnostics.Select(d => d.ToString())));
        }

        public abstract class ConcreteVirtualGetContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("get")]
            public abstract BigInteger? Get();
        }

        public abstract class AbstractTemplateContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("getViaRun")]
            public abstract BigInteger? GetViaRun();

            [DisplayName("getViaBaseLocal")]
            public abstract BigInteger? GetViaBaseLocal();

            [DisplayName("getViaHelper")]
            public abstract BigInteger? GetViaHelper();
        }

        public abstract class ConcreteVirtualMatrixContract(SmartContractInitialize initialize)
            : SmartContract.Testing.SmartContract(initialize)
        {
            [DisplayName("unusedWriter")]
            public abstract BigInteger? UnusedWriter();

            [DisplayName("viaFactory")]
            public abstract BigInteger? ViaFactory();

            [DisplayName("viaArraySlot0")]
            public abstract BigInteger? ViaArraySlot0();

            [DisplayName("viaRecordWith")]
            public abstract BigInteger? ViaRecordWith();

            [DisplayName("viaGrandChild")]
            public abstract BigInteger? ViaGrandChild();

            [DisplayName("viaGeneric")]
            public abstract BigInteger? ViaGeneric();
        }

        [TestMethod]
        public void SafeMethod_ConcreteVirtualReceiver_NarrowsTargetsAndExecutes()
        {
            const string shargonRepro = @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class Base
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

public sealed class Reader : Base
{
    public override int Value() => 42;
}

public class Contract : SmartContract
{
    public static int Set() => new Base().Value();

    [Safe]
    public static int Get()
    {
        Base item = new Reader();
        return item.Value();
    }
}";

            const string apeirsRepro = @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public abstract class Base
{
    public int Run() => Step();
    public abstract int Step();
}

public class Reader : Base
{
    public override int Step() => 1;
}

public class Writer : Base
{
    public override int Step()
    {
        Storage.Put(new byte[] { 1 }, 1);
        return 2;
    }
}

public class Contract : SmartContract
{
    private static int Do(Base b) => b.Step();

    [Safe]
    public static int GetViaRun() => new Reader().Run();

    [Safe]
    public static int GetViaBaseLocal()
    {
        Base b = new Reader();
        return b.Step();
    }

    [Safe]
    public static int GetViaHelper() => Do(new Reader());

    public static int Set() => new Writer().Run();
}";

            const string apeirsProtectedRepro = @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public abstract class Base
{
    public int Run() => Step();
    protected abstract int Step();
}

public class Reader : Base
{
    protected override int Step() => 1;
}

public class Writer : Base
{
    protected override int Step()
    {
        Storage.Put(new byte[] { 1 }, 1);
        return 2;
    }
}

public class Contract : SmartContract
{
    [Safe]
    public static int Get() => new Reader().Run();

    public static int Set() => new Writer().Run();
}";

            const string matrixSource = @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class Base
{
    public int Tag;
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

public class Reader : Base
{
    public object? Payload;
    public Base? Other;
    public override int Value() => 42;
}

public sealed class GrandReader : Reader
{
}

public sealed class ReaderWide : Base
{
    public int A;
    public int B;
    public int C;
    public override int Value() => 42;
}

public sealed class Writer : Base
{
    public override int Value()
    {
        Storage.Put(Storage.CurrentContext, ""k"", 2);
        return 99;
    }
}

public abstract class Factory
{
    public abstract Base Create();
}

public sealed class ReaderFactory : Factory
{
    public override Base Create() => new Reader();
}

public sealed class WriterFactory : Factory
{
    public override Base Create() => new Writer();
}

public record Holder(Base Item, Base Other, int X);
public record struct StructHolder(Base Item, Base Other, int X);

public class GenericBase<T>
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 3); return 0; }
}

public sealed class GenericReader<T> : GenericBase<T>
{
    public override int Value() => 42;
}

public sealed class GenericWriter<T> : GenericBase<T>
{
    public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 4); return 99; }
}

public class CtorBase
{
    public CtorBase() { Init(); }
    protected virtual void Init() { Storage.Put(Storage.CurrentContext, ""k"", 5); }
}

public sealed class CtorReader : CtorBase
{
    protected override void Init() { }
}

public class Contract : SmartContract
{
    private static readonly Base s_reader = new Reader();

    public static int TouchMutators()
        => new Base().Value()
           + new Writer().Value()
           + new WriterFactory().Create().Value()
           + new GenericBase<int>().Value()
           + new GenericWriter<int>().Value()
           + (new CtorBase() is null ? 0 : 1);

    private static Base MakeReader() => new Reader();

    [Safe]
    public static int UnusedWriter()
    {
        Base unused = new Writer();
        Base item = new Reader();
        if (unused is null) return 0;
        return item.Value();
    }

    [Safe]
    public static int ViaFactory() => MakeReader().Value();

    [Safe]
    public static int ViaVirtualFactory()
    {
        Factory f = new ReaderFactory();
        return f.Create().Value();
    }

    [Safe]
    public static int ViaArraySlot0()
    {
        Base[] items = { new Reader(), new Writer() };
        return items[0].Value();
    }

    [Safe]
    public static int ViaRecordWith()
    {
        Holder h1 = new Holder(new Reader(), new Writer(), 0);
        Holder h2 = h1 with { X = 1 };
        StructHolder s1 = new StructHolder(new Reader(), new Writer(), 0);
        StructHolder s2 = s1 with { X = 1 };
        return s2.X == 1 ? h2.Item.Value() : 0;
    }

    [Safe]
    public static int ViaGrandChild()
    {
        Base item = new GrandReader();
        return item.Value();
    }

    [Safe]
    public static int ViaGeneric()
    {
        GenericBase<int> item = new GenericReader<int>();
        return item.Value();
    }

    [Safe]
    public static int ViaPayloadFieldMutationAndMixedArity(object payload, bool flag)
    {
        Reader r = new Reader { Payload = payload, Other = new Writer() };
        r.Tag = 7;
        Base mixed = flag ? r : new ReaderWide { A = 1, B = 2, C = 3 };
        return mixed.Value() + s_reader.Value();
    }

    [Safe]
    public static int ViaCtorVirtualAndNull()
    {
        CtorBase c = new CtorReader();
        Base? absent = null;
        return c is not null ? (absent is null ? 1 : absent.Value()) : 0;
    }
}";

            CompilationOptions.OptimizationType[] levels =
            [
                CompilationOptions.OptimizationType.None,
                CompilationOptions.OptimizationType.Basic,
                CompilationOptions.OptimizationType.All,
            ];

            foreach (var level in levels)
            {
                CompilationOptions options = TestHelper.CreateDefaultOptions();
                options.Optimize = level;

                var shargonCtx = TestHelper.CompileSingleContract(shargonRepro, options);
                Assert.IsTrue(
                    shargonCtx.Success,
                    $"Expected shargon repro to compile at Optimize={level}:\n" +
                    string.Join('\n', shargonCtx.Diagnostics.Select(d => d.ToString())));

                var apeirsCtx = TestHelper.CompileSingleContract(apeirsRepro, options);
                Assert.IsTrue(
                    apeirsCtx.Success,
                    $"Expected apeirs repro to compile at Optimize={level}:\n" +
                    string.Join('\n', apeirsCtx.Diagnostics.Select(d => d.ToString())));

                var apeirsProtectedCtx = TestHelper.CompileSingleContract(apeirsProtectedRepro, options);
                Assert.IsTrue(
                    apeirsProtectedCtx.Success,
                    $"Expected apeirs protected repro to compile at Optimize={level}:\n" +
                    string.Join('\n', apeirsProtectedCtx.Diagnostics.Select(d => d.ToString())));

                var matrixCtx = TestHelper.CompileSingleContract(matrixSource, options);
                Assert.IsTrue(
                    matrixCtx.Success,
                    $"Expected concrete virtual matrix to compile at Optimize={level}:\n" +
                    string.Join('\n', matrixCtx.Diagnostics.Select(d => d.ToString())));

                if (level == CompilationOptions.OptimizationType.All)
                {
                    var shargonContract = new TestEngine(true).Deploy<ConcreteVirtualGetContract>(
                        shargonCtx.CreateExecutable(), shargonCtx.CreateManifest());
                    Assert.AreEqual(new BigInteger(42), shargonContract.Get());

                    var apeirsContract = new TestEngine(true).Deploy<AbstractTemplateContract>(
                        apeirsCtx.CreateExecutable(), apeirsCtx.CreateManifest());
                    Assert.AreEqual(BigInteger.One, apeirsContract.GetViaRun());
                    Assert.AreEqual(BigInteger.One, apeirsContract.GetViaBaseLocal());
                    Assert.AreEqual(BigInteger.One, apeirsContract.GetViaHelper());

                    var apeirsProtectedContract = new TestEngine(true).Deploy<ConcreteVirtualGetContract>(
                        apeirsProtectedCtx.CreateExecutable(), apeirsProtectedCtx.CreateManifest());
                    Assert.AreEqual(BigInteger.One, apeirsProtectedContract.Get());

                    var matrixContract = new TestEngine(true).Deploy<ConcreteVirtualMatrixContract>(
                        matrixCtx.CreateExecutable(), matrixCtx.CreateManifest());
                    Assert.AreEqual(new BigInteger(42), matrixContract.UnusedWriter());
                    Assert.AreEqual(new BigInteger(42), matrixContract.ViaFactory());
                    Assert.AreEqual(new BigInteger(42), matrixContract.ViaArraySlot0());
                    Assert.AreEqual(new BigInteger(42), matrixContract.ViaRecordWith());
                    Assert.AreEqual(new BigInteger(42), matrixContract.ViaGrandChild());
                    Assert.AreEqual(new BigInteger(42), matrixContract.ViaGeneric());
                }
            }

            var instanceFieldSafe = TestHelper.CompileSingleContract(@"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class Base
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

public sealed class Reader : Base
{
    public override int Value() => 42;
}

public sealed class Writer : Base
{
    public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 2); return 99; }
}

public class InstanceVirtualContract : SmartContract
{
    private readonly Base _reader = new Reader();
    private readonly Base _writer = new Writer();

    public int Set() => _writer.Value();

    [Safe]
    public int Get() => _reader.Value();
}");
            Assert.IsTrue(
                instanceFieldSafe.Success,
                string.Join('\n', instanceFieldSafe.Diagnostics.Select(d => d.ToString())));

            var noThisVirtualSafe = TestHelper.CompileSingleContract(@"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public abstract class BaseContract : SmartContract
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

internal class MutatingSub : BaseContract
{
    public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 2); return 99; }
}

public class Contract : BaseContract
{
    public override int Value() => 42;

    public static int Set() => new MutatingSub().Value();

    [Safe]
    public static int Get()
    {
        BaseContract item = new Contract();
        return item.Value();
    }

    [Safe]
    public static int GetNull()
    {
        BaseContract? item = null;
        return item is null ? 0 : item.Value();
    }
}");
            Assert.IsTrue(
                noThisVirtualSafe.Success,
                string.Join('\n', noThisVirtualSafe.Diagnostics.Select(d => d.ToString())));
        }

        [TestMethod]
        public void SafeMethod_ConcreteVirtualReceiver_RejectsExternalMergedStaticAndTamperedReceivers()
        {
            const string shared = @"
    public class Base
    {
        public int Run() => Value();
        public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
    }

    public sealed class Reader : Base
    {
        public override int Value() => 42;
    }

    public sealed class Writer : Base
    {
        public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 2); return 99; }
    }

    public struct Holder { public Base Item; }
    public record RecordHolder(Base Item, Base Other, int X);
    public class PlainBase { }
    public class DerivedVirtual : PlainBase
    {
        public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 3); return 1; }
    }

    public static int TouchMutators() => new Base().Value() + new Writer().Value() + new DerivedVirtual().Value();

    private static int Do(Base b) => b.Value();
";

            string[] rejectedSnippets =
            [
                @"
    [Safe]
    public static int Get(Base item) => item.Value();",
                @"
    [Safe]
    public static int Get(Base[] items) => items[0].Value();",
                @"
    [Safe]
    public static int Get(Holder h) => h.Item.Value();",
                @"
    [Safe]
    public static int Get(bool flag)
    {
        Base item = flag ? new Reader() : new Writer();
        return item.Value();
    }",
                @"
    private static Base Shared = new Reader();
    public static void Flip() => Shared = new Writer();

    [Safe]
    public static int Get() => Shared.Value();",
                @"
    private static readonly Base SharedWriter = new Writer();

    [Safe]
    public static int Get() => SharedWriter.Value();",
                @"
    [Safe]
    public static int Get(int idx)
    {
        Base[] items = { new Reader(), new Writer() };
        return items[idx].Value();
    }",
                @"
    [Safe]
    public static int Get() => new Writer().Run();",
                @"
    [Safe]
    public static int Get()
    {
        Base item = new Base();
        return item.Value();
    }",
                @"
    [Safe]
    public static int Get() => Do(new Writer());",
                @"
    [Safe]
    public static int Get(UInt160 helper)
    {
        Base item = new Reader();
        Neo.SmartContract.Framework.Services.Contract.Call(helper, ""tamper"", CallFlags.ReadOnly, new object[] { item });
        return item.Value();
    }",
                @"
    [Safe]
    public static int Get()
    {
        Base item = (Base)ExternalContract.Read();
        return item.Value();
    }",
                @"
    [Safe]
    public static int Get()
    {
        Base item = (Base)(object)Runtime.CurrentSigners;
        return item.Value();
    }",
                @"
    [Safe]
    public static int Get(int idx)
    {
        Base item = new Reader();
        object[] raw = (object[])(object)item;
        raw[idx] = 0;
        return item.Value();
    }",
                @"
    [Safe]
    public static int Get()
    {
        Base item = new Reader();
        System.Array.Reverse((object[])(object)item);
        return item.Value();
    }",
                @"
    [Safe]
    public static int Get()
    {
        Base item = new Reader();
        object[] raw = (object[])(object)item;
        raw[0] = 0;
        return item.Value();
    }",
                @"
    [Safe]
    public static int Get()
    {
        RecordHolder h1 = new RecordHolder(new Reader(), new Writer(), 0);
        RecordHolder h2 = h1 with { X = 1 };
        return h2.Other.Value();
    }",
                @"
    [Safe]
    public static int Get(PlainBase b) => ((DerivedVirtual)b).Value();",
                @"
    public class CtorBase
    {
        public CtorBase() { Init(); }
        protected virtual void Init() { Storage.Put(Storage.CurrentContext, ""k"", 5); }
    }
    public sealed class CtorReader : CtorBase
    {
        protected override void Init() { }
    }

    [Safe]
    public static int Get()
    {
        CtorBase c = new CtorBase();
        return c is null ? 0 : 1;
    }",
            ];

            CompilationOptions.OptimizationType[] levels =
            [
                CompilationOptions.OptimizationType.None,
                CompilationOptions.OptimizationType.All,
            ];

            foreach (var level in levels)
            {
                CompilationOptions options = TestHelper.CreateDefaultOptions();
                options.Optimize = level;
                foreach (string snippet in rejectedSnippets)
                {
                    var result = TestHelper.CompileSingleContract(
                        Compile(shared + snippet, ExternalContractDeclaration), options);
                    Assert.IsFalse(result.Success, $"Expected NC3011 failure at Optimize={level} for:\n{snippet}");
                    Assert.IsTrue(
                        result.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                        $"Expected NC3011 at Optimize={level} for:\n{snippet}\n" +
                        string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
                }
            }

            string[] noThisRejectedContracts =
            [
                @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public abstract class Base
{
    public int Run() => Step();
    protected abstract int Step();
}

public class Reader : Base
{
    protected override int Step() => 1;
}

public class Writer : Base
{
    protected override int Step()
    {
        Storage.Put(new byte[] { 1 }, 1);
        return 2;
    }
}

public class Contract : SmartContract
{
    public static int Set() => new Writer().Run();

    [Safe]
    public static int Get(Base b) => b.Run();
}",
                @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public abstract class BaseContract : SmartContract
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

internal class MutatingSub : BaseContract
{
    public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 2); return 99; }
}

public class Contract : BaseContract
{
    public override int Value() => 42;

    public static int Set() => new MutatingSub().Value();

    [Safe]
    public static int Get(BaseContract item) => item.Value();
}",
                @"
using Neo;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public abstract class BaseContract : SmartContract
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

internal class MutatingSub : BaseContract
{
    public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 2); return 99; }
}

public class Contract : BaseContract
{
    public override int Value() => 42;

    public static int Set() => new MutatingSub().Value();

    [Safe]
    public static int Get(UInt160 helper)
    {
        BaseContract item = new Contract();
        Neo.SmartContract.Framework.Services.Contract.Call(helper, ""tamper"", CallFlags.ReadOnly, new object[] { item });
        return item.Value();
    }
}",
                @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public abstract class BaseContract : SmartContract
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

internal class MutatingSub : BaseContract
{
    public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 2); return 99; }
}

public class Contract : BaseContract
{
    public override int Value() => 42;

    public static int Set() => new MutatingSub().Value();

    [Safe]
    public static int Get()
    {
        BaseContract item = (BaseContract)(object)Runtime.CurrentSigners;
        return item.Value();
    }
}",
                @"
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class Base
{
    public virtual int Value() { Storage.Put(Storage.CurrentContext, ""k"", 1); return 0; }
}

public sealed class Reader : Base
{
    public override int Value() => 42;
}

public sealed class Writer : Base
{
    public override int Value() { Storage.Put(Storage.CurrentContext, ""k"", 2); return 99; }
}

public class InstanceVirtualContract : SmartContract
{
    private readonly Base _reader = new Reader();
    private readonly Base _writer = new Writer();

    [Safe]
    public int Get() => _writer.Value();
}",
            ];

            foreach (string contract in noThisRejectedContracts)
            {
                var result = TestHelper.CompileSingleContract(contract);
                Assert.IsFalse(result.Success, $"Expected NC3011 failure for:\n{contract}");
                Assert.IsTrue(
                    result.Diagnostics.Any(d => d.Id == SafeMutationDiagnosticId),
                    string.Join('\n', result.Diagnostics.Select(d => d.ToString())));
            }
        }
    }
}
