// Copyright (C) 2015-2026 The Neo Project.
//
// Options.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Neo.Compiler
{
    public class Options : CompilationOptions
    {
        [Flags]
        public enum GenerateArtifactsKind : byte
        {
            None = 0,
            Source = 1,
            Library = 2,

            All = Source | Library
        }

        public string? Output { get; set; }
        public bool Assembly { get; set; }
        public bool EmitIr { get; set; }
        public bool CompareIr { get; set; }
        public GenerateArtifactsKind GenerateArtifacts { get; set; } = GenerateArtifactsKind.None;
        public bool SecurityAnalysis { get; set; } = false;
        public bool GenerateContractInterface { get; set; } = false;
        public bool PrintAbi { get; set; } = false;
        /// <summary>
        /// Emits only diagnostics with the specified severity when diagnostics mode is enabled.
        /// </summary>
        public DiagnosticSeverity? DiagnosticOnly { get; set; }
        /// <summary>
        /// Optional path for a SARIF 2.1.0 diagnostic report.
        /// </summary>
        public string? Sarif { get; set; }
        internal List<Diagnostic> SarifDiagnostics { get; } = new();
    }
}
