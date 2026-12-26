// Copyright (C) 2015-2026 The Neo Project.
//
// SecurityAnalysisReport.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.IO;

namespace Neo.Compiler.SecurityAnalyzer
{
    /// <summary>
    /// Structured aggregate report produced by <see cref="SecurityAnalyzer.Analyze(SecurityAnalysisContext)"/>.
    /// </summary>
    public sealed class SecurityAnalysisReport
    {
        internal SecurityAnalysisReport(
            SecurityAnalysisContext context,
            ReEntrancyAnalyzer.ReEntrancyVulnerabilityPair reEntrancy,
            WriteInTryAnalyzer.WriteInTryVulnerability writeInTry,
            TokenCallbackAuthorizationAnalyzer.TokenCallbackAuthorizationVulnerability tokenCallbacks,
            CheckWitnessAnalyzer.CheckWitnessVulnerability checkWitness,
            MissingCheckWitnessAnalyzer.MissingCheckWitnessVulnerability missingCheckWitness,
            UnboundedOperationAnalyzer.UnboundedOperationVulnerability unboundedOperations,
            bool canUpdate,
            bool canDestroy)
        {
            Context = context;
            ReEntrancy = reEntrancy;
            WriteInTry = writeInTry;
            TokenCallbacks = tokenCallbacks;
            CheckWitness = checkWitness;
            MissingCheckWitness = missingCheckWitness;
            UnboundedOperations = unboundedOperations;
            CanUpdate = canUpdate;
            CanDestroy = canDestroy;
        }

        public SecurityAnalysisContext Context { get; }
        public ReEntrancyAnalyzer.ReEntrancyVulnerabilityPair ReEntrancy { get; }
        public WriteInTryAnalyzer.WriteInTryVulnerability WriteInTry { get; }
        public TokenCallbackAuthorizationAnalyzer.TokenCallbackAuthorizationVulnerability TokenCallbacks { get; }
        public CheckWitnessAnalyzer.CheckWitnessVulnerability CheckWitness { get; }
        public MissingCheckWitnessAnalyzer.MissingCheckWitnessVulnerability MissingCheckWitness { get; }
        public UnboundedOperationAnalyzer.UnboundedOperationVulnerability UnboundedOperations { get; }
        public bool CanUpdate { get; }
        public bool CanDestroy { get; }

        public bool HasWarnings =>
            ReEntrancy.vulnerabilityPairs.Count > 0
            || WriteInTry.Vulnerabilities.Count > 0
            || TokenCallbacks.vulnerableMethodNames.Count > 0
            || CheckWitness.droppedCheckWitnessResults.Count > 0
            || MissingCheckWitness.vulnerableMethodNames.Count > 0
            || MissingCheckWitness.unauthenticatedLifecycleMethodNames.Count > 0
            || UnboundedOperations.backwardJumpAddresses.Count > 0
            || UnboundedOperations.recursiveCallAddresses.Count > 0;

        public void Print(TextWriter? output = null)
        {
            TextWriter writer = output ?? Console.Out;
            WriteWarning(writer, ReEntrancy.GetWarningInfo(print: false));
            WriteWarning(writer, WriteInTry.GetWarningInfo(print: false));
            WriteWarning(writer, TokenCallbacks.GetWarningInfo(print: false));
            WriteWarning(writer, CheckWitness.GetWarningInfo(print: false));
            WriteWarning(writer, MissingCheckWitness.GetWarningInfo(print: false));
            WriteWarning(writer, UnboundedOperations.GetWarningInfo(print: false));
            if (CanUpdate)
                writer.WriteLine("[SECURITY] This contract can be updated.");
            if (CanDestroy)
                writer.WriteLine("[SECURITY] This contract can be destroyed.");
            if (!CanUpdate && !CanDestroy)
                writer.WriteLine("[SECURITY] This contract cannot be updated or destroyed, or maybe you used abstract code styles to do so.");
        }

        private static void WriteWarning(TextWriter writer, string warning)
        {
            if (!string.IsNullOrEmpty(warning))
                writer.Write(warning);
        }
    }
}
