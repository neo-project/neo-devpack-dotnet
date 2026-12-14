// Copyright (C) 2015-2026 The Neo Project.
//
// TestCleanup.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Coverage;
using Neo.SmartContract.Testing.Extensions;
using System.Reflection;
using System.Text.RegularExpressions;
using Neo.SmartContract.Testing.TestingStandards;

namespace Neo.SmartContract.Template.UnitTests.templates
{
    [TestClass]
    public class TestCleanup : TestCleanupBase
    {
        private static readonly Regex WhiteSpaceRegex = new("\\s");
        public static readonly ConcurrentDictionary<Type, (CompilationContext Context, NeoDebugInfo? DbgInfo)> CachedContracts = new();

        [AssemblyCleanup]
        public static void EnsureCoverage()
        {
            var assembly = Assembly.GetExecutingAssembly();
            try
            {
                GasTrackingSession.Finish(assembly);
            }
            finally
            {
                EnsureCoverageInternal(assembly, CachedContracts.Select(u => (u.Key, u.Value.DbgInfo)));
            }
        }

        [TestMethod]
        public void EnsureArtifactsUpToDate()
        {
            if (CachedContracts.Count > 0) return; // Maybe a UT call it

            // Define paths

            string frameworkPath = Path.GetFullPath("../../../../../src/Neo.SmartContract.Framework/Neo.SmartContract.Framework.csproj");
            string templatePath = Path.GetFullPath("../../../../../src/Neo.SmartContract.Template/templates");
            string artifactsPath = Path.GetFullPath("../../../templates");

            // Compile

            var result = new CompilationEngine(new CompilationOptions()
            {
                Debug = CompilationOptions.DebugType.Extended,
                CompilerVersion = "TestingEngine",
                Optimize = CompilationOptions.OptimizationType.All,
                Nullable = Microsoft.CodeAnalysis.NullableContextOptions.Enable
            })
            .CompileSources(new CompilationSourceReferences() { Projects = [frameworkPath] },
                [
                    Path.Combine(templatePath, "neocontractnep17/Nep17Contract.cs"),
                    Path.Combine(templatePath, "neocontractnep11/Nep11Contract.cs"),
                    Path.Combine(templatePath, "neocontractoracle/OracleRequest.cs"),
                    Path.Combine(templatePath, "neocontractowner/Ownable.cs"),
                    Path.Combine(templatePath, "neocontractsolution/NeoContractSolution/SmartContract.cs")
                ]);

            Assert.IsTrue(result.Count == 5 && result.All(u => u.Success), "Error compiling templates");

            // Ensure Nep17

            var root = Path.GetPathRoot(templatePath) ?? "";
            var context = result.FirstOrDefault(p => p.ContractName == "Nep17Contract") ?? throw new InvalidOperationException();
            (var artifact, var dbg) = CreateArtifact<Nep17ContractTemplate>(context, root,
                Path.Combine(artifactsPath, "neocontractnep17/TestingArtifacts/Nep17ContractTemplate.artifacts.cs"));

            CachedContracts[typeof(Nep17ContractTemplate)] = (context, dbg);

            // Ensure Nep11

            context = result.FirstOrDefault(p => p.ContractName == "Nep11Contract") ?? throw new InvalidOperationException();
            (artifact, dbg) = CreateArtifact<Nep11ContractTemplate>(context, root,
                Path.Combine(artifactsPath, "neocontractnep11/TestingArtifacts/Nep11ContractTemplate.artifacts.cs"));

            CachedContracts[typeof(Nep11ContractTemplate)] = (context, dbg);

            // Ensure Oracle

            context = result.FirstOrDefault(p => p.ContractName == "OracleRequest") ?? throw new InvalidOperationException();
            (artifact, dbg) = CreateArtifact<OracleRequestTemplate>(context, root,
                Path.Combine(artifactsPath, "neocontractoracle/TestingArtifacts/OracleRequestTemplate.artifacts.cs"));

            CachedContracts[typeof(OracleRequestTemplate)] = (context, dbg);

            // Ensure Ownable

            context = result.FirstOrDefault(p => p.ContractName == "Ownable") ?? throw new InvalidOperationException();
            (artifact, dbg) = CreateArtifact<OwnableTemplate>(context, root,
                Path.Combine(artifactsPath, "neocontractowner/TestingArtifacts/OwnableTemplate.artifacts.cs"));

            CachedContracts[typeof(OwnableTemplate)] = (context, dbg);

            // Ensure Solution Contract

            context = result.FirstOrDefault(p => p.ContractName == "Contract") ?? throw new InvalidOperationException();
            (artifact, dbg) = CreateArtifact<NeoContractSolutionTemplate>(context, root,
                Path.Combine(artifactsPath, "neocontractsolution/TestingArtifacts/NeoContractSolutionTemplate.artifacts.cs"));

            CachedContracts[typeof(NeoContractSolutionTemplate)] = (context, dbg);
        }

        private static (string artifact, NeoDebugInfo debugInfo) CreateArtifact<T>(CompilationContext context, string rootDebug, string artifactsPath)
        {
            (var nef, var manifest, var debugInfo) = context.CreateResults(rootDebug);
            var debug = NeoDebugInfo.FromDebugInfoJson(debugInfo);
            var artifact = manifest.GetArtifactsSource(typeof(T).Name, nef, generateProperties: true, debugInfo: debugInfo);

            string writtenArtifact = File.Exists(artifactsPath) ? File.ReadAllText(artifactsPath) : "";
            if (string.IsNullOrEmpty(writtenArtifact) || WhiteSpaceRegex.Replace(artifact, "") != WhiteSpaceRegex.Replace(writtenArtifact, ""))
            {
                // Uncomment to overwrite the artifact file
                File.WriteAllText(artifactsPath, artifact);
                Assert.Fail($"{typeof(T).Name} artifact was wrong");
            }

            return (artifact, debug);
        }
    }
}
