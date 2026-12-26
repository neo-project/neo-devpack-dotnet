// Copyright (C) 2015-2026 The Neo Project.
//
// SecurityAnalyzer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using System;

namespace Neo.Compiler.SecurityAnalyzer
{
    public static class SecurityAnalyzer
    {
        public static SecurityAnalysisReport Analyze(NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
            => Analyze(SecurityAnalysisContext.Create(nef, manifest, debugInfo));

        public static SecurityAnalysisReport Analyze(SecurityAnalysisContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            return new SecurityAnalysisReport(
                context,
                ReEntrancyAnalyzer.AnalyzeSingleContractReEntrancy(context),
                WriteInTryAnalyzer.AnalyzeWriteInTry(context),
                TokenCallbackAuthorizationAnalyzer.AnalyzeTokenCallbacks(context),
                CheckWitnessAnalyzer.AnalyzeCheckWitness(context),
                MissingCheckWitnessAnalyzer.AnalyzeMissingCheckWitness(context),
                UnboundedOperationAnalyzer.AnalyzeUnboundedOperations(context),
                UpdateAnalyzer.AnalyzeUpdate(context),
                UpdateAnalyzer.AnalyzeDestroy(context));
        }

        public static void AnalyzeWithPrint(NefFile nef, ContractManifest manifest, JToken? debugInfo = null)
            => Analyze(nef, manifest, debugInfo).Print();
    }
}
