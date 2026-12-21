// Copyright (C) 2015-2026 The Neo Project.
//
// CompilationOptions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Neo.Compiler
{
    public class CompilationOptions
    {
        [Flags]
        public enum OptimizationType : byte
        {
            None = 0,
            Basic = 1,
            Experimental = 2,

            All = Basic | Experimental,
            NeoIr = 4
        }

        public enum DebugType : byte
        {
            /// <summary>
            /// No debug
            /// </summary>
            None = 0,

            /// <summary>
            /// Strict NEP-19 standard
            /// </summary>
            Strict = 1,

            /// <summary>
            /// It will include Abi and compiler location information
            /// </summary>
            Extended = 2,
        }

        public NullableContextOptions Nullable { get; set; }
        public DebugType Debug { get; set; } = DebugType.None;
        public OptimizationType Optimize { get; set; } = OptimizationType.Basic;
        public bool Checked { get; set; }
        public bool NoInline { get; set; }
        public byte AddressVersion { get; set; } = 0x35;
        public string? BaseName { get; set; }
        public string CompilerVersion { get; set; }
        private CSharpParseOptions? parseOptions = null;
        public bool SkipRestoreIfAssetsPresent { get; set; }

        /// <summary>
        /// Gets or sets whether the Neo contract analyzer suite runs before contract conversion.
        /// </summary>
        public bool RunAnalyzers { get; set; }

        /// <summary>
        /// Environment variable that switches the compiler to the full NeoIR pipeline when set to a truthy value
        /// (<c>1</c>, <c>true</c>, <c>yes</c>, or <c>on</c>).
        /// </summary>
        public const string UseNeoIrEnvironmentVariable = "NEO_COMPILER_USE_NEOIR";

        private bool? _useNeoIr;
        private bool? _verifyIr;
        private bool? _optimizeIr;

        /// <summary>
        /// Gets or sets whether the one-click NeoIR compilation pipeline is enabled
        /// (runs multi-pass NeoIR optimization and compile-time <c>NC5002</c> stack verification).
        /// Setting this explicitly to <see langword="false"/> suppresses <see cref="UseNeoIrEnvironmentVariable"/>.
        /// </summary>
        public bool UseNeoIr
        {
            get => _useNeoIr ?? false;
            set => _useNeoIr = value;
        }

        /// <summary>
        /// Gets or sets whether compile-time NeoIR stack and slot verification runs after method conversion.
        /// Setting this explicitly to <see langword="false"/> suppresses <see cref="UseNeoIrEnvironmentVariable"/>.
        /// </summary>
        public bool VerifyIr
        {
            get => _verifyIr ?? false;
            set => _verifyIr = value;
        }

        /// <summary>
        /// Gets or sets whether multi-pass NeoIR optimizations and IR-to-bytecode lowering run during compilation.
        /// Setting this explicitly to <see langword="false"/> suppresses <see cref="UseNeoIrEnvironmentVariable"/>.
        /// </summary>
        public bool OptimizeIr
        {
            get => _optimizeIr ?? false;
            set => _optimizeIr = value;
        }

        internal bool IsNeoIrOptimizationEnabled
        {
            get
            {
                if (OptimizeIr || UseNeoIr || Optimize.HasFlag(OptimizationType.NeoIr))
                    return true;
                if (_optimizeIr == false || _useNeoIr == false)
                    return false;
                return ParseBooleanEnvironmentFlag(Environment.GetEnvironmentVariable(UseNeoIrEnvironmentVariable));
            }
        }

        internal bool IsNeoIrVerificationEnabled
        {
            get
            {
                if (VerifyIr || UseNeoIr || Optimize.HasFlag(OptimizationType.NeoIr))
                    return true;
                if (_verifyIr == false || _useNeoIr == false)
                    return false;
                return ParseBooleanEnvironmentFlag(Environment.GetEnvironmentVariable(UseNeoIrEnvironmentVariable));
            }
        }

        internal static bool ParseBooleanEnvironmentFlag(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string trimmed = value.Trim();
            return trimmed.Equals("1", StringComparison.Ordinal) ||
                   trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("on", StringComparison.OrdinalIgnoreCase);
        }

        public CSharpParseOptions GetParseOptions()
        {
            if (parseOptions is null)
            {
                List<string> preprocessorSymbols = new();
                if (Debug != DebugType.None) preprocessorSymbols.Add("DEBUG");
                parseOptions = new CSharpParseOptions(languageVersion: LanguageVersion.Preview, preprocessorSymbols: preprocessorSymbols);
            }
            return parseOptions;
        }

        /// <summary>
        /// Constructor
        /// </summary>
        public CompilationOptions()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            var titleAttribute = assembly.GetCustomAttribute<AssemblyTitleAttribute>()!;
            var versionAttribute = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!;

            CompilerVersion = $"{titleAttribute.Title} {versionAttribute.InformationalVersion}";
        }
    }
}
