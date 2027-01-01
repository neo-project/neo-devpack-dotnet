// Copyright (C) 2015-2026 The Neo Project.
//
// NativeStubNamesTest.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Native;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using scfx::Neo.SmartContract.Framework.Attributes;
using FrameworkPolicy = scfx::Neo.SmartContract.Framework.Native.Policy;

namespace Neo.SmartContract.Framework.UnitTests.Services
{
    // NativeContract.GetContractState updates offsets on shared method descriptors in Neo.
    // Keep these direct inspections away from test engines materializing native contract states.
    [TestClass]
    [DoNotParallelize]
    public class NativeStubNamesTest
    {
        /// <summary>
        /// Every extern stub of a native contract must name an existing native method, otherwise
        /// a contract calling it compiles fine and FAULTs with "Method not found" at runtime.
        /// The ABI name follows the compiler rule: [DisplayName], else the first letter lowercased.
        /// </summary>
        [TestMethod]
        public void Test_NativeStubsMatchNativeAbi()
        {
            var missing = new List<string>();
            foreach (var type in typeof(scfx::Neo.SmartContract.Framework.Native.NEO).Assembly.GetTypes())
            {
                var contract = type.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType == typeof(ContractAttribute));
                if (contract is null) continue;
                var hash = UInt160.Parse((string)contract.ConstructorArguments[0].Value!);
                var native = NativeContract.Contracts.FirstOrDefault(c => c.Hash == hash);
                if (native is null) continue;

                var abi = native.GetContractState(static (_, _, _, _) => true, ProtocolSettings.Default, null!, uint.MaxValue).Manifest.Abi;
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (method.GetMethodBody() is not null) continue; // helpers with a body are not native calls

                    MemberInfo member = method;
                    if (method.IsSpecialName && method.Name.StartsWith("get_"))
                    {
                        member = type.GetProperty(method.Name[4..], BindingFlags.Public | BindingFlags.Static)!;
                        if (member.IsDefined(typeof(ContractHashAttribute))) continue;
                    }
                    string name = member.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName
                        ?? (method.IsSpecialName && method.Name.StartsWith("set_") ? "set" + member.Name[4..]
                        : char.ToLowerInvariant(member.Name[0]) + member.Name[1..]);
                    int parameters = method.GetParameters().Length;

                    if (type == typeof(FrameworkPolicy) && method.Name == nameof(FrameworkPolicy.GetWhitelistFeeContracts))
                    {
                        // This entry is still needed when targeting networks that have not activated Iara.
                        Assert.IsTrue(method.IsDefined(typeof(System.ObsoleteAttribute)));
                        Assert.IsNull(abi.GetMethod(name, parameters));
                        foreach (var fork in new[] { Hardfork.HF_Echidna, Hardfork.HF_Faun, Hardfork.HF_Huyao, Hardfork.HF_Iara })
                        {
                            var state = native.GetContractState((_, _, hf, _) => hf <= fork, ProtocolSettings.Default, null!, uint.MaxValue);
                            bool expected = fork >= Hardfork.HF_Faun && fork < Hardfork.HF_Iara;
                            Assert.AreEqual(expected, state.Manifest.Abi.GetMethod(name, parameters) is not null, fork.ToString());
                        }
                        continue;
                    }

                    if (abi.GetMethod(name, parameters) is null)
                        missing.Add($"{type.Name}.{method.Name} -> {name}/{parameters}");
                }
            }
            Assert.AreEqual(0, missing.Count, string.Join(", ", missing));
        }
    }
}
