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
        /// Environment variable that overrides whether the full NeoIR pipeline runs when
        /// <see cref="UseNeoIr"/>, <see cref="OptimizeIr"/>, and <see cref="VerifyIr"/> are not explicitly set.
        /// Accepts truthy values (<c>1</c>, <c>true</c>, <c>yes</c>, <c>on</c>) and falsy values
        /// (<c>0</c>, <c>false</c>, <c>no</c>, <c>off</c>).
        /// </summary>
        public const string UseNeoIrEnvironmentVariable = "NEO_COMPILER_USE_NEOIR";

        private bool? _useNeoIr;
        private bool? _verifyIr;
        private bool? _optimizeIr;

        /// <summary>
        /// Gets or sets whether the one-click NeoIR compilation pipeline is enabled
        /// (runs multi-pass NeoIR optimization and compile-time <c>NC5002</c> stack verification).
        /// Defaults to <see langword="true"/> when <see cref="Optimize"/> is not <see cref="OptimizationType.None"/>
        /// and <see cref="UseNeoIrEnvironmentVariable"/> does not override it.
        /// Setting this explicitly overrides <see cref="UseNeoIrEnvironmentVariable"/>.
        /// </summary>
        public bool UseNeoIr
        {
            get => ResolveDefaultNeoIrEnabled();
            set => _useNeoIr = value;
        }

        /// <summary>
        /// Gets or sets whether compile-time NeoIR stack and slot verification runs after method conversion.
        /// Setting this explicitly overrides <see cref="UseNeoIrEnvironmentVariable"/> and the default optimization mode.
        /// </summary>
        public bool VerifyIr
        {
            get => _verifyIr ?? ResolveDefaultNeoIrEnabled();
            set => _verifyIr = value;
        }

        /// <summary>
        /// Gets or sets whether multi-pass NeoIR optimizations and IR-to-bytecode lowering run during compilation.
        /// Setting this explicitly overrides <see cref="UseNeoIrEnvironmentVariable"/> and the default optimization mode.
        /// </summary>
        public bool OptimizeIr
        {
            get => _optimizeIr ?? ResolveDefaultNeoIrEnabled();
            set => _optimizeIr = value;
        }

        internal bool HasExplicitNeoIrOption => _useNeoIr.HasValue || _verifyIr.HasValue || _optimizeIr.HasValue;

        internal bool IsNeoIrOptimizationEnabled => _optimizeIr ?? ResolveDefaultNeoIrEnabled();

        internal bool IsNeoIrVerificationEnabled => _verifyIr ?? ResolveDefaultNeoIrEnabled();

        /// <summary>
        /// Environment variable that enables the experimental Typed SSA MIR pipeline when
        /// <see cref="UseMir"/> is not explicitly set.
        /// </summary>
        public const string UseMirEnvironmentVariable = "NEO_COMPILER_USE_MIR";

        private bool? _useMir;
        internal bool HasExplicitMirOption => _useMir.HasValue;

        /// <summary>
        /// Gets or sets whether the experimental IOperation -> Typed SSA MIR pipeline runs
        /// for supported ordinary static methods (defaults to <see langword="false"/>).
        /// Setting this explicitly overrides <see cref="UseMirEnvironmentVariable"/>.
        /// </summary>
        public bool UseMir
        {
            get => _useMir ?? ParseBooleanEnvironmentFlag(Environment.GetEnvironmentVariable(UseMirEnvironmentVariable));
            set => _useMir = value;
        }

        /// <summary>
        /// Gets or sets whether lowered MIR dumps are recorded for <see cref="CompilationContext.DumpMir"/>
        /// and CLI <c>--dump-mir</c> output.
        /// </summary>
        public bool EmitMirDump { get; set; }

        private bool ResolveDefaultNeoIrEnabled()
        {
            if (_useNeoIr.HasValue)
                return _useNeoIr.Value;
            if (Optimize.HasFlag(OptimizationType.NeoIr))
                return true;
            if (TryParseBooleanEnvironmentFlag(Environment.GetEnvironmentVariable(UseNeoIrEnvironmentVariable), out bool envEnabled))
                return envEnabled;
            return Optimize != OptimizationType.None;
        }

        internal static bool ParseBooleanEnvironmentFlag(string? value)
            => TryParseBooleanEnvironmentFlag(value, out bool parsed) && parsed;

        internal static bool TryParseBooleanEnvironmentFlag(string? value, out bool result)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                result = false;
                return false;
            }

            string trimmed = value.Trim();
            if (trimmed.Equals("1", StringComparison.Ordinal) ||
                trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
            {
                result = true;
                return true;
            }

            if (trimmed.Equals("0", StringComparison.Ordinal) ||
                trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("no", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                result = false;
                return true;
            }

            result = false;
            return false;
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
