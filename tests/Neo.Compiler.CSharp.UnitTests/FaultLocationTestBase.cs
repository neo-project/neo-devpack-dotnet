// Copyright (C) 2015-2026 The Neo Project.
//
// FaultLocationTestBase.cs file belongs to the neo project and is free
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
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;
using Neo.VM;
using System.Linq;

namespace Neo.Compiler.CSharp.UnitTests;

public abstract class FaultLocationTestBase<T> : DebugAndTestBase<T>
    where T : SmartContract.Testing.SmartContract, IContractInfo
{
    private static readonly CompilationContext Context = TestCleanup.TestInitialize(typeof(T))!;
    private static readonly (NefFile Nef, ContractManifest Manifest, JObject Debug) Results = Context.CreateResults();

    // The generated wrapper can still contain the previous build's script.
    // Deploy the NEF and read debug locations from the same post-optimization result.
    protected FaultLocationTestBase() : base(Results.Nef, Results.Manifest) { }

    protected void AssertFault(TestException exception, string method, OpCode opCode, int index, int expectedValue)
    {
        Assert.AreEqual(VMState.FAULT, exception.State);
        Assert.IsNotNull(exception.CurrentContext);
        var addresses = DumpNef.OpCodeAddressesInMethod(NefFile, Results.Debug, method, opCode);
        Assert.HasCount(index + 1, addresses);
        Assert.AreEqual(addresses[index], exception.CurrentContext.InstructionPointer);
        Assert.AreEqual(opCode, exception.CurrentContext.CurrentInstruction?.OpCode);
        AssertLocal(exception.CurrentContext, method, expectedValue);
    }

    protected static void AssertLocal(ExecutionContext frame, string method, int expectedValue)
    {
        var (start, end) = DumpNef.GetMethodStartEndAddress(method, Results.Debug);
        Assert.IsGreaterThanOrEqualTo(start, frame.InstructionPointer);
        Assert.IsLessThanOrEqualTo(end, frame.InstructionPointer);
        var debugMethod = ((JArray)Results.Debug["methods"]!).Single(m => m!["name"]!.AsString().Split(',')[1] == method)!;
        string[]? local = ((JArray)debugMethod["variables"]!).Select(v => v!.AsString().Split(',')).SingleOrDefault(v => v[0] == "v");
        if (local is null)
        {
            // Dead stores can remove the only local in a method.
            Assert.IsNotNull(Context.LastIrOptimizationReport);
            Assert.IsNull(frame.LocalVariables);
            return;
        }
        Assert.IsNotNull(frame.LocalVariables);
        Assert.AreEqual(expectedValue, frame.LocalVariables[int.Parse(local[2])].GetInteger());
    }
}
