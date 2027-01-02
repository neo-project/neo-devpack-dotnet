// Copyright (C) 2015-2026 The Neo Project.
//
// CompilationContext.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.Compiler.ABI;
using Neo.Compiler.Optimizer;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.Json;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using scfx::Neo.SmartContract.Framework;
using scfx::Neo.SmartContract.Framework.Attributes;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using ContractParameterType = Neo.SmartContract.ContractParameterType;
using Diagnostic = Microsoft.CodeAnalysis.Diagnostic;
using ECPoint = Neo.Cryptography.ECC.ECPoint;

namespace Neo.Compiler
{
    public partial class CompilationContext
    {
        private readonly CompilationEngine _engine;
        private readonly INamedTypeSymbol _targetContract;
        private readonly INamedTypeSymbol? _frameworkSafeAttribute;
        private readonly INamedTypeSymbol? _frameworkInitialValueAttribute;
        private readonly Dictionary<INamedTypeSymbol, ContractParameterType> _frameworkInitialValueTypes = new(SymbolEqualityComparer.Default);
        // Manifest attributes contribute permissions, trusts, standards and metadata to the manifest,
        // so they are only honoured when their symbol comes from the trusted framework reference.
        private readonly Dictionary<string, INamedTypeSymbol> _frameworkManifestAttributes = new(StringComparer.Ordinal);
        private readonly System.Collections.Generic.List<INamedTypeSymbol>? _nonDependencies;
        internal CompilationOptions Options => _engine.Options;
        internal Compilation Compilation => _engine.Compilation!;
        private string? _displayName, _className;
        private readonly System.Collections.Generic.List<Diagnostic> _diagnostics = new();
        private readonly HashSet<string> _supportedStandards = new();
        private readonly System.Collections.Generic.List<AbiMethod> _methodsExported = new();
        private readonly System.Collections.Generic.List<AbiEvent> _eventsExported = new();
        private readonly PermissionBuilder _permissions = new();
        private readonly System.Collections.Generic.List<(string Contract, string[] Methods)> _declaredPermissions = new();
        private readonly HashSet<string> _trusts = new();
        private readonly JObject _manifestExtra = new();
        // We can not reuse these converted methods as the offsets are determined while converting
        internal sealed class SynthesizedIrMethod
        {
            public SynthesizedIrMethod(
                string name,
                int entryStackDepth,
                bool returnsValue,
                ContractParameterType returnType,
                IR.IrValueKind returnValueKind,
                System.Collections.Generic.List<Instruction> instructions)
            {
                Name = name;
                EntryStackDepth = entryStackDepth;
                ReturnsValue = returnsValue;
                ReturnType = returnType;
                ReturnValueKind = returnValueKind;
                Instructions = instructions;
                StartTarget = new JumpTarget { Instruction = instructions[0] };
            }

            public string Name { get; }
            public int EntryStackDepth { get; }
            public bool ReturnsValue { get; }
            public ContractParameterType ReturnType { get; }
            public IR.IrValueKind ReturnValueKind { get; }
            public JumpTarget StartTarget { get; }
            public System.Collections.Generic.List<Instruction> Instructions { get; }
        }

        private readonly MethodConvertCollection _methodsConverted = new();
        private readonly MethodConvertCollection _methodsForward = new();
        private readonly System.Collections.Generic.List<MethodConvert> _methodsByRefAliases = new();
        private readonly System.Collections.Generic.List<MethodConvert> _contextualLambdas = new();
        private readonly System.Collections.Generic.List<SynthesizedIrMethod> _synthesizedIrMethods = new();
        private readonly Dictionary<(MethodConvert Method, int Signature), MethodConvert> _byRefAliasMethods = new();
        private readonly System.Collections.Generic.List<IReadOnlyDictionary<byte, byte>> _byRefAliasSignatures = new();
        private readonly System.Collections.Generic.List<MethodToken> _methodTokens = new();
        private MethodToken[]? _classicDynamicCallTokens;
        private readonly Dictionary<IFieldSymbol, byte> _staticFields = new(SymbolEqualityComparer.Default);
        private readonly HashSet<IFieldSymbol> _boxedStaticFields = new(SymbolEqualityComparer.Default);
        private readonly HashSet<byte> _staticFieldSlots = new();
        private readonly HashSet<byte> _lambdaCapturedStaticSlots = new();
        private readonly System.Collections.Generic.List<byte> _anonymousStaticFields = new();
        private readonly Dictionary<ITypeSymbol, byte> _vtables = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ISymbol, byte> _capturedStaticFields = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ISymbol, byte> _byRefInstanceBindings = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<byte, byte> _recursiveShadowSlots = new();
        private bool _hasRecursiveShadowSlots;
        private readonly ConcurrentDictionary<IMethodSymbol, bool> _needInstanceConstructorCache = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ISymbol, ImmutableDictionary<ISymbol, int>> _genericExpansionChains = new(SymbolEqualityComparer.Default);
        internal readonly struct OutSyncTarget
        {
            public OutSyncTarget(ISymbol symbol, byte? instanceSlot = null, bool instanceSlotIsLocal = false)
            {
                Symbol = symbol;
                InstanceSlot = instanceSlot;
                InstanceSlotIsLocal = instanceSlotIsLocal;
            }

            public ISymbol Symbol { get; }
            public byte? InstanceSlot { get; }
            public bool InstanceSlotIsLocal { get; }
        }

        // This dictionary is used to sync value from key symbol to value symbol
        // We need to sync the value symbol to the key symbol when the key symbol is updated
        internal Dictionary<ISymbol, System.Collections.Generic.List<OutSyncTarget>> OutStaticFieldsSync { get; } = new Dictionary<ISymbol, System.Collections.Generic.List<OutSyncTarget>>(SymbolEqualityComparer.Default);
        private byte[]? _script;

        public bool Success => _diagnostics.All(p => p.Severity != DiagnosticSeverity.Error);
        public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;
        public string? ContractName => _displayName ?? (_allowBaseName ? Options.BaseName : null) ?? _className;
        private string? Source { get; set; }

        internal IEnumerable<MethodConvert> ConvertedMethods => _methodsConverted;
        internal IEnumerable<MethodConvert> ContextualLambdas => _contextualLambdas;
        internal IEnumerable<MethodConvert> ByRefAliasMethods => _methodsByRefAliases;
        internal IEnumerable<MethodConvert> ForwardMethods => _methodsForward;
        internal IReadOnlyList<SynthesizedIrMethod> SynthesizedIrMethods => _synthesizedIrMethods;
        internal IReadOnlyList<AbiMethod> ExportedMethods => _methodsExported;
        internal IReadOnlyDictionary<IFieldSymbol, byte> StaticFieldSlots => _staticFields;
        internal IReadOnlyList<MethodToken> MethodTokens => _methodTokens;
        internal IEnumerable<IFieldSymbol> StaticFieldSymbols => _staticFields.OrderBy(p => p.Value).Select(p => p.Key);
        internal IEnumerable<(byte, ITypeSymbol)> VTables => _vtables.OrderBy(p => p.Value).Select(p => (p.Value, p.Key));
        internal IReadOnlyList<IReadOnlyDictionary<byte, byte>> ByRefAliasSignatures => _byRefAliasSignatures;
        internal int StaticFieldCount => _staticFields.Count + _anonymousStaticFields.Count + _vtables.Count;
        internal static readonly ImmutableDictionary<ISymbol, int> EmptyGenericExpansionChain =
            ImmutableDictionary.Create<ISymbol, int>(SymbolEqualityComparer.Default);

        internal static bool IsBetterGenericExpansionChain(
            ImmutableDictionary<ISymbol, int> candidate,
            ImmutableDictionary<ISymbol, int> existing)
        {
            int candidateMax = 0;
            foreach (int count in candidate.Values)
                if (count > candidateMax) candidateMax = count;
            int existingMax = 0;
            foreach (int count in existing.Values)
                if (count > existingMax) existingMax = count;
            if (candidateMax != existingMax)
                return candidateMax < existingMax;
            return candidate.Count < existing.Count;
        }

        internal static bool TryAdvanceGenericExpansionChain(
            ImmutableDictionary<ISymbol, int> parentChain,
            ISymbol candidate,
            int candidateTypeDepth,
            int parentTypeDepth,
            out ImmutableDictionary<ISymbol, int> nextChain)
        {
            ISymbol key = candidate switch
            {
                IMethodSymbol method => (method.ReducedFrom ?? method).OriginalDefinition,
                _ => candidate.OriginalDefinition
            };
            if (!parentChain.TryGetValue(key, out int prevCount))
            {
                nextChain = parentChain.SetItem(key, 0);
                return true;
            }
            int nextCount = candidateTypeDepth > parentTypeDepth ? prevCount + 1 : prevCount;
            if (nextCount > MethodConvert.MaxGenericTypeDepth)
            {
                nextChain = parentChain;
                return false;
            }
            nextChain = parentChain.SetItem(key, nextCount);
            return true;
        }

        internal ImmutableDictionary<ISymbol, int> GetGenericExpansionChain(ISymbol? symbol)
            => symbol is not null && _genericExpansionChains.TryGetValue(symbol, out ImmutableDictionary<ISymbol, int>? chain)
                ? chain
                : EmptyGenericExpansionChain;

        internal void RecordGenericExpansionChain(ISymbol symbol, ImmutableDictionary<ISymbol, int> chain)
        {
            if (_genericExpansionChains.TryGetValue(symbol, out ImmutableDictionary<ISymbol, int>? existing))
            {
                if (IsBetterGenericExpansionChain(chain, existing))
                    _genericExpansionChains[symbol] = chain;
            }
            else
            {
                _genericExpansionChains[symbol] = chain;
            }
        }
        private byte[] Script => _script ??= GetInstructions().Select(p => p.ToArray()).SelectMany(p => p).ToArray();

        /// <summary>
        /// Constructs a typed NeoIR module (<see cref="IR.IrModule"/>) directly from this compiled contract context.
        /// </summary>
        public IR.IrModule CreateIrModule() => IR.IrBuilder.Build(this);

        /// <summary>
        /// Gets the summary report from the most recent <see cref="OptimizeIr"/> execution on this context, if any.
        /// </summary>
        public IR.IrOptimizationReport? LastIrOptimizationReport { get; private set; }

        private readonly System.Collections.Generic.List<string> _mirDumps = [];

        internal void RecordMirDump(string dump) => _mirDumps.Add(dump);

        /// <summary>
        /// Returns deterministic LF-separated MIR dumps for all methods lowered via Typed SSA MIR.
        /// </summary>
        public string DumpMir() => string.Join("\n", _mirDumps);

        /// <summary>
        /// Runs multi-pass NeoIR optimizations and lowers the resulting verified IR back into this compilation context.
        /// </summary>
        public IR.IrOptimizationReport OptimizeIr(int maxIterations = 4)
        {
            int bytesBefore = Script.Length;
            int instrsBefore = GetInstructions().Count();
            int tokensBefore = _methodTokens.Count;

            IR.IrModule irModule = CreateIrModule();
            int funcsBefore = irModule.Functions.Count;
            (IR.IrModule optimized, IR.IrOptimizationReport report) = irModule.Optimize(maxIterations, enableInlining: !Options.NoInline);
            if (report.HasChanges)
            {
                // Preserve only the permissions that the same post-NEF pipeline would
                // have inferred before NeoIR removed tokens used by dynamic calls.
                if (tokensBefore > 0 && Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Experimental)
                    && GetInstructions().Any(IsSystemContractCall))
                {
                    _classicDynamicCallTokens ??= Neo.Optimizer.Optimizer.Optimize(
                        CreateExecutable(), CreateManifest(),
                        optimizationType: Options.Optimize & ~CompilationOptions.OptimizationType.NeoIr).Item1.Tokens;
                }
                IR.IrLowerer.ApplyToContext(this, optimized);
            }

            IR.IrOptimizationReport measuredReport = report with
            {
                ScriptBytesBefore = bytesBefore,
                ScriptBytesAfter = Script.Length,
                InstructionsBefore = instrsBefore,
                InstructionsAfter = GetInstructions().Count(),
                FunctionsBefore = funcsBefore,
                FunctionsAfter = optimized.Functions.Count,
                MethodTokensBefore = tokensBefore,
                MethodTokensAfter = _methodTokens.Count,
            };

            LastIrOptimizationReport = measuredReport;
            return measuredReport;
        }

        /// <summary>
        /// Compares this compiled contract across classic <c>Basic</c>, <c>Basic + NeoIR</c>,
        /// classic <c>All</c>, and <c>All + NeoIR</c> without mutating this context.
        /// </summary>
        public IR.IrComparisonEntry CompareWithNeoIr()
        {
            if (!Success)
                throw new InvalidOperationException("Cannot compare NeoIR pipelines on a failed compilation context.");

            CompilationOptions baselineOptions = new()
            {
                Nullable = Options.Nullable,
                Debug = Options.Debug,
                Optimize = CompilationOptions.OptimizationType.Basic,
                Checked = Options.Checked,
                NoInline = Options.NoInline,
                AddressVersion = Options.AddressVersion,
                BaseName = Options.BaseName,
                CompilerVersion = Options.CompilerVersion,
                SkipRestoreIfAssetsPresent = true,
                RunAnalyzers = false,
                UseMir = Options.UseMir,
                UseNeoIr = false,
                OptimizeIr = false,
                VerifyIr = false,
            };

            CompilationEngine siblingEngine = _engine.CreateSiblingEngine(baselineOptions);
            CompilationContext freshBasic = new(siblingEngine, _targetContract, _nonDependencies, _allowBaseName);
            freshBasic.Compile();
            if (!freshBasic.Success)
                throw new InvalidOperationException($"Failed to build comparison baseline for contract '{ContractName ?? _targetContract.Name}'.");

            return IR.IrComparisonReporter.MeasureFreshBaselineContext(freshBasic);
        }

        internal void ApplyIrModule(IR.IrModule module) => IR.IrLowerer.ApplyToContext(this, module);

        /// <summary>
        /// Specify the contract to be compiled.
        /// </summary>
        /// <param name="engine"> CompilationEngine that contains the compilation syntax tree and compiled methods</param>
        /// <param name="targetContract">Contract to be compiled</param>
        /// <param name="nonDependencies">Classes that is not supposed to be compiled into current target contract.</param>
        private readonly bool _allowBaseName;
        internal INamedTypeSymbol TargetContract => _targetContract;
        internal INamedTypeSymbol? FrameworkSafeAttribute => _frameworkSafeAttribute;

        internal CompilationContext(CompilationEngine engine, INamedTypeSymbol targetContract, System.Collections.Generic.List<INamedTypeSymbol>? nonDependencies = null, bool allowBaseName = true)
        {
            _engine = engine;
            _targetContract = targetContract;
            _frameworkSafeAttribute = ResolveFrameworkType(engine, typeof(SafeAttribute).FullName!);
            _frameworkInitialValueAttribute = ResolveFrameworkType(engine, typeof(InitialValueAttribute).FullName!);
            RegisterInitialValueType(typeof(IntegerAttribute), ContractParameterType.Integer);
            RegisterInitialValueType(typeof(Hash160Attribute), ContractParameterType.Hash160);
            RegisterInitialValueType(typeof(PublicKeyAttribute), ContractParameterType.PublicKey);
            RegisterInitialValueType(typeof(ByteArrayAttribute), ContractParameterType.ByteArray);
            RegisterInitialValueType(typeof(StringAttribute), ContractParameterType.String);
            _nonDependencies = nonDependencies;
            _allowBaseName = allowBaseName;

            void RegisterInitialValueType(Type attribute, ContractParameterType parameterType)
            {
                if (ResolveFrameworkType(engine, attribute.FullName!) is { } symbol)
                    _frameworkInitialValueTypes.Add(symbol, parameterType);
            }
        }

        internal AttributeData? GetInitialValueAttribute(IFieldSymbol field, out ContractParameterType? parameterType)
        {
            AttributeData? initialValue = null;
            parameterType = null;
            foreach (var attribute in field.GetAttributes())
            {
                var type = attribute.AttributeClass;
                if (type is null) continue;
                if (!type.IsFrameworkInitialValueAttribute(_frameworkInitialValueAttribute))
                {
                    if (_frameworkInitialValueAttribute is null && IsUnresolvedFrameworkInitialValueAttribute(type))
                        throw new CompilationException(field, DiagnosticId.InvalidInitialValueType,
                            "Cannot resolve InitialValueAttribute from a trusted framework reference. Pass the trusted Neo framework reference explicitly to CompilationEngine.Compile or use CompileProject with the Neo framework dependency.");
                    continue;
                }

                ContractParameterType? attributeParameterType = null;
                if (!SymbolEqualityComparer.Default.Equals(type, _frameworkInitialValueAttribute))
                {
                    if (!_frameworkInitialValueTypes.TryGetValue(type, out var derivedParameterType))
                        throw new CompilationException(field, DiagnosticId.InvalidInitialValueType, $"Unsupported initial value type: {type.Name}");
                    attributeParameterType = derivedParameterType;
                }

                if (initialValue is not null) continue;
                initialValue = attribute;
                parameterType = attributeParameterType;
            }
            return initialValue;
        }

        private bool IsUnresolvedFrameworkInitialValueAttribute(INamedTypeSymbol type)
        {
            for (INamedTypeSymbol? candidate = type; candidate is not null; candidate = candidate.BaseType)
            {
                var assembly = candidate.ContainingAssembly;
                if (string.Equals(assembly.Name, CompilationEngine.FrameworkAssemblyName, StringComparison.OrdinalIgnoreCase)
                    && !SymbolEqualityComparer.Default.Equals(assembly, _engine.Compilation?.Assembly)
                    && SymbolEqualityComparer.Default.Equals(candidate, assembly.GetTypeByMetadataName(typeof(InitialValueAttribute).FullName!)))
                    return true;
            }

            return false;
        }

        private static INamedTypeSymbol? ResolveFrameworkType(CompilationEngine engine, string metadataName)
        {
            if (engine.Compilation is null || engine.FrameworkReference is null)
                return null;

            return (engine.Compilation.GetAssemblyOrModuleSymbol(engine.FrameworkReference) as IAssemblySymbol)?
                .GetTypeByMetadataName(metadataName);
        }

        /// <summary>
        /// Determines whether <paramref name="attribute"/> is declared by the trusted framework as
        /// <paramref name="frameworkAttribute"/>, or derives from it (e.g. the ManifestExtra subclasses).
        /// </summary>
        private bool IsFrameworkManifestAttribute(AttributeData attribute, Type frameworkAttribute)
        {
            string metadataName = frameworkAttribute.FullName!;
            if (!_frameworkManifestAttributes.TryGetValue(metadataName, out INamedTypeSymbol? frameworkSymbol))
            {
                frameworkSymbol = ResolveFrameworkType(_engine, metadataName);
                if (frameworkSymbol is not null) _frameworkManifestAttributes[metadataName] = frameworkSymbol;
            }
            if (frameworkSymbol is null) return false;

            for (INamedTypeSymbol? type = attribute.AttributeClass; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
                if (SymbolEqualityComparer.Default.Equals(type, frameworkSymbol)) return true;
            return false;
        }

        /// <summary>
        /// Fails when a manifest attribute resolves to a lookalike declared in an assembly that is
        /// named like the framework but is not the trusted framework reference; such an attribute
        /// would otherwise be ignored silently. Must be called after <see cref="IsFrameworkManifestAttribute"/>.
        /// </summary>
        private void ThrowIfAlternateFramework(INamedTypeSymbol symbol, AttributeData attribute, Type frameworkAttribute)
        {
            IAssemblySymbol? assembly = attribute.AttributeClass?.ContainingAssembly;
            if (_frameworkManifestAttributes.ContainsKey(frameworkAttribute.FullName!) || _engine.Compilation is null || assembly is null) return;
            if (!string.Equals(assembly.Name, CompilationEngine.FrameworkAssemblyName, StringComparison.OrdinalIgnoreCase)) return;
            if (SymbolEqualityComparer.Default.Equals(assembly, _engine.Compilation.Assembly)) return;

            throw new CompilationException(symbol, DiagnosticId.InvalidArgument,
                $"Cannot resolve {frameworkAttribute.Name} from a trusted framework reference. Pass the trusted Neo framework reference explicitly to CompilationEngine.Compile or use CompileProject with the Neo framework dependency.");
        }

        private void RemoveEmptyInitialize()
        {
            int index = _methodsExported.FindIndex(p => p.Name == "_initialize");
            if (index < 0) return;
            AbiMethod method = _methodsExported[index];
            if (_methodsConverted[method.Symbol].Instructions.Count <= 1)
            {
                _methodsExported.RemoveAt(index);
                _methodsConverted.Remove(method.Symbol);
            }
        }

        private IEnumerable<Instruction> GetInstructions()
        {
            return _methodsConverted.SelectMany(p => p.Instructions)
                .Concat(_contextualLambdas.SelectMany(p => p.Instructions))
                .Concat(_methodsByRefAliases.SelectMany(p => p.Instructions))
                .Concat(_methodsForward.SelectMany(p => p.Instructions))
                .Concat(_synthesizedIrMethods.SelectMany(p => p.Instructions));
        }

        internal void SetSynthesizedIrMethods(System.Collections.Generic.List<SynthesizedIrMethod> helpers)
        {
            _synthesizedIrMethods.Clear();
            _synthesizedIrMethods.AddRange(helpers);
        }

        internal void PruneUnreachableMethods(ISet<MethodConvert> survivingMethods)
        {
            for (int i = _methodsConverted.Count - 1; i >= 0; i--)
            {
                if (!survivingMethods.Contains(_methodsConverted[i]))
                    _methodsConverted.RemoveAt(i);
            }
            _contextualLambdas.RemoveAll(m => !survivingMethods.Contains(m));
            _methodsByRefAliases.RemoveAll(m => !survivingMethods.Contains(m));
            for (int i = _methodsForward.Count - 1; i >= 0; i--)
            {
                if (!survivingMethods.Contains(_methodsForward[i]))
                    _methodsForward.RemoveAt(i);
            }
            _methodsExported.RemoveAll(e => !_methodsConverted.Contains(e.Symbol) && !_methodsForward.Contains(e.Symbol));
        }

        internal void ApplyStaticSlotRemap(IReadOnlyDictionary<byte, byte> staticSlotRemap)
        {
            Dictionary<IFieldSymbol, byte> remappedFields = new(SymbolEqualityComparer.Default);
            foreach (var (field, oldSlot) in _staticFields)
            {
                if (staticSlotRemap.TryGetValue(oldSlot, out byte newSlot))
                    remappedFields[field] = newSlot;
            }
            _staticFields.Clear();
            foreach (var (field, newSlot) in remappedFields)
                _staticFields[field] = newSlot;

            System.Collections.Generic.List<byte> remappedAnon = new(_anonymousStaticFields.Count);
            foreach (byte oldSlot in _anonymousStaticFields)
            {
                if (staticSlotRemap.TryGetValue(oldSlot, out byte newSlot))
                    remappedAnon.Add(newSlot);
            }
            _anonymousStaticFields.Clear();
            _anonymousStaticFields.AddRange(remappedAnon);

            Dictionary<ITypeSymbol, byte> remappedVtables = new(SymbolEqualityComparer.Default);
            foreach (var (type, oldSlot) in _vtables)
            {
                if (staticSlotRemap.TryGetValue(oldSlot, out byte newSlot))
                    remappedVtables[type] = newSlot;
            }
            _vtables.Clear();
            foreach (var (type, newSlot) in remappedVtables)
                _vtables[type] = newSlot;
        }

        internal void CompactMethodTokens()
        {
            if (_methodTokens.Count == 0)
                return;

            HashSet<ushort> usedTokenIndices = new();
            foreach (Instruction instruction in GetInstructions())
            {
                if (instruction.OpCode == VM.OpCode.CALLT && instruction.Operand is { Length: 2 })
                {
                    ushort tokenIndex = BitConverter.ToUInt16(instruction.Operand, 0);
                    if (tokenIndex < _methodTokens.Count)
                        usedTokenIndices.Add(tokenIndex);
                }
            }

            if (usedTokenIndices.Count == _methodTokens.Count)
                return;

            Dictionary<ushort, ushort> tokenRemap = new(usedTokenIndices.Count);
            System.Collections.Generic.List<MethodToken> survivingTokens = new(usedTokenIndices.Count);
            for (int i = 0; i < _methodTokens.Count; i++)
            {
                if (!usedTokenIndices.Contains((ushort)i))
                    continue;

                tokenRemap[(ushort)i] = (ushort)survivingTokens.Count;
                survivingTokens.Add(_methodTokens[i]);
            }

            foreach (Instruction instruction in GetInstructions())
            {
                if (instruction.OpCode == VM.OpCode.CALLT && instruction.Operand is { Length: 2 })
                {
                    ushort oldIndex = BitConverter.ToUInt16(instruction.Operand, 0);
                    if (tokenRemap.TryGetValue(oldIndex, out ushort newIndex))
                        instruction.Operand = BitConverter.GetBytes(newIndex);
                }
            }

            _methodTokens.Clear();
            _methodTokens.AddRange(survivingTokens);
        }

        internal void RebuildScriptFromMethods()
        {
            _script = null;
            Instruction[] instructions = GetInstructions().ToArray();
            instructions.RebuildOffsets();
            // Jump encoding is a size/canonicalization pass. Even when full optimizations are
            // disabled, we still prefer short-form jumps when the target is within range.
            BasicOptimizer.CompressJumps(instructions);
            instructions.RebuildOperands();
        }

        private int GetAbiOffset(IMethodSymbol method)
        {
            if (!_methodsForward.TryGetValue(method, out MethodConvert? convert))
                convert = _methodsConverted[method];
            return convert.Instructions[0].Offset;
        }

        private static bool ValidateContractDescriptor(string value)
        {
            if (value == "*") return true;
            if (UInt160.TryParse(value, out _)) return true;
            try
            {
                return ECPoint.TryParse(value, ECCurve.Secp256r1, out _);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or IndexOutOfRangeException)
            {
            }
            return false;
        }

        private static void ValidateContractPermission(INamedTypeSymbol symbol, string contract, IReadOnlyCollection<string> methods)
        {
            if (!ValidateContractDescriptor(contract))
                throw new CompilationException(symbol, DiagnosticId.InvalidArgument, $"The value {contract} is not a valid ContractPermission descriptor.");

            if (methods.Count == 0)
                throw new CompilationException(symbol, DiagnosticId.InvalidArgument, "ContractPermission methods cannot be empty. Use Method.Any to allow all methods.");

            foreach (string method in methods)
            {
                if (string.IsNullOrEmpty(method))
                    throw new CompilationException(symbol, DiagnosticId.InvalidArgument, "ContractPermission methods cannot contain empty strings.");
            }
        }

        internal void Compile()
        {
            _diagnostics.AddRange(_engine.AnalyzerDiagnostics);

            HashSet<INamedTypeSymbol> processed = new(SymbolEqualityComparer.Default);
            foreach (SyntaxTree tree in _engine.Compilation!.SyntaxTrees)
            {
                _diagnostics.AddRange(_engine.GetSemanticDiagnostics(tree));
            }
            if (Success)
            {
                CollectBoxedStaticFields();
                foreach (SyntaxTree tree in _engine.Compilation!.SyntaxTrees)
                {
                    SemanticModel model = _engine.Compilation!.GetSemanticModel(tree);
                    if (!Success) continue;
                    try
                    {
                        ProcessCompilationUnit(processed, model, tree.GetCompilationUnitRoot());
                    }
                    catch (CompilationException ex)
                    {
                        _diagnostics.Add(ex.Diagnostic);
                    }
                }
            }
            if (Success)
            {
                FinalizeByRefAliasMethods();
                UpdateStaticFieldSlotCount();
                RemoveEmptyInitialize();
                RebuildScriptFromMethods();
                // A method advertised as [Safe] promises wallets and dApps it is read-only and can
                // be invoked without a signature prompt. Verify that promise before IR optimization
                // so [Safe] enforcement does not depend on whether --optimize-ir is enabled.
                foreach (CompilationException violation in GetSafeMethodViolations())
                    _diagnostics.Add(violation.Diagnostic);
            }
            if (Success)
            {
                if (Options.IsNeoIrOptimizationEnabled)
                {
                    if (Options.IsNeoIrVerificationEnabled)
                    {
                        var preIrDiags = CreateIrModule().VerifyStack();
                        if (preIrDiags.Count > 0)
                        {
                            ReportIrVerificationDiagnostics(preIrDiags);
                        }
                        else
                        {
                            IR.IrOptimizationReport optReport = OptimizeIr();
                            if (optReport.RolledBackOnVerificationFailure)
                            {
                                ReportIrVerificationMessage("NeoIR optimization rolled back due to post-optimization stack verification failure.");
                            }
                            ReportIrVerificationDiagnostics(CreateIrModule().VerifyStack());
                        }
                    }
                    else
                    {
                        OptimizeIr();
                    }
                }
                else if (Options.IsNeoIrVerificationEnabled)
                {
                    ReportIrVerificationDiagnostics(CreateIrModule().VerifyStack());
                }
            }
            if (Success && _supportedStandards.Count > 0)
            {
                // A contract that advertises a NEP standard in its manifest must implement it
                // correctly; otherwise the declaration is misleading to wallets and explorers.
                // Surface any violation as a compilation error so the build fails.
                foreach (CompilationException violation in CreateManifest().GetStandardsViolations())
                    _diagnostics.Add(violation.Diagnostic);
            }

            // Diagnostics are collected from analyzers, syntax trees, and later
            // contract validation passes. Keep the public order independent of
            // which pass produced each item so IDE, build, and CLI consumers see
            // the same stable sequence.
            _diagnostics.Sort(static (left, right) =>
            {
                int result = string.Compare(
                    left.Location.SourceTree?.FilePath ?? string.Empty,
                    right.Location.SourceTree?.FilePath ?? string.Empty,
                    StringComparison.Ordinal);
                if (result != 0) return result;

                int leftStart = left.Location.IsInSource ? left.Location.SourceSpan.Start : int.MaxValue;
                int rightStart = right.Location.IsInSource ? right.Location.SourceSpan.Start : int.MaxValue;
                result = leftStart.CompareTo(rightStart);
                if (result != 0) return result;

                int leftLength = left.Location.IsInSource ? left.Location.SourceSpan.Length : int.MaxValue;
                int rightLength = right.Location.IsInSource ? right.Location.SourceSpan.Length : int.MaxValue;
                result = leftLength.CompareTo(rightLength);
                if (result != 0) return result;

                result = string.Compare(left.Id, right.Id, StringComparison.Ordinal);
                if (result != 0) return result;

                result = left.Severity.CompareTo(right.Severity);
                if (result != 0) return result;

                return string.Compare(left.GetMessage(), right.GetMessage(), StringComparison.Ordinal);
            });
        }

        public (NefFile nef, ContractManifest manifest, JObject debugInfo) CreateResults(string folder = "")
        {
            NefFile nef = CreateExecutable();
            ContractManifest manifest = CreateManifest();
            JObject debugInfo = CreateDebugInformation(folder);
            CompilationOptions.OptimizationType effectiveOptimize = LastIrOptimizationReport is not null
                ? (Options.Optimize | CompilationOptions.OptimizationType.NeoIr)
                : (Options.Optimize & ~CompilationOptions.OptimizationType.NeoIr);

            if (Options.Optimize.HasFlag(CompilationOptions.OptimizationType.Experimental))
            {
                try
                {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
                    (nef, manifest, debugInfo) = Neo.Optimizer.Optimizer.Optimize(nef, manifest, debugInfo: debugInfo!.Clone() as JObject, optimizationType: effectiveOptimize);
                    PermissionBuilder permissions = new();
                    foreach (var (contract, methods) in _declaredPermissions)
                        permissions.Add(contract, methods);
                    foreach (MethodToken token in nef.Tokens)
                        permissions.Add(token.Hash.ToString(), token.Method);
                    if (_classicDynamicCallTokens is not null && Neo.Optimizer.DumpNef.EnumerateInstructions(nef.Script)
                        .Any(static item => item.instruction.OpCode == VM.OpCode.SYSCALL &&
                            item.instruction.TokenU32 == ApplicationEngine.System_Contract_Call.Hash))
                    {
                        foreach (MethodToken token in _classicDynamicCallTokens)
                            permissions.Add(token.Hash.ToString(), token.Method);
                    }
                    JObject manifestJson = manifest.ToJson();
                    manifestJson["permissions"] = permissions.ToJson();
                    manifest.Permissions = ContractManifest.Parse(manifestJson.ToString(false)).Permissions;
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Failed to optimize: {ex}");
                    Console.Error.WriteLine("Please try again without using the experimental optimizer.");
                    Console.Error.WriteLine($"e.g. --{nameof(Options.Optimize).ToLower()}={CompilationOptions.OptimizationType.Basic}");
                    throw;
                }
            }

            // Define the optimization type inside the manifest
            if (effectiveOptimize != CompilationOptions.OptimizationType.None)
            {
                manifest.Extra ??= new JObject();
                manifest.Extra["nef"] = new JObject();
                manifest.Extra["nef"]!["optimization"] = effectiveOptimize.ToString();
            }

            return (nef, manifest, debugInfo!);
        }

        private void ReportIrVerificationDiagnostics(IReadOnlyList<IR.IrVerificationDiagnostic> irDiagnostics)
        {
            if (irDiagnostics.Count == 0)
                return;

            DiagnosticDescriptor irRule = CreateIrVerificationDescriptor();
            Location fallbackLoc = _targetContract.Locations.FirstOrDefault() ?? Location.None;
            foreach (IR.IrVerificationDiagnostic irDiag in irDiagnostics)
            {
                Location diagLoc = irDiag.SourceLocation?.Source?.Location is { IsInSource: true } exactLoc
                    ? exactLoc
                    : fallbackLoc;
                _diagnostics.Add(Diagnostic.Create(irRule, diagLoc, irDiag.ToString()));
            }
        }

        private void ReportIrVerificationMessage(string message)
        {
            DiagnosticDescriptor irRule = CreateIrVerificationDescriptor();
            Location fallbackLoc = _targetContract.Locations.FirstOrDefault() ?? Location.None;
            _diagnostics.Add(Diagnostic.Create(irRule, fallbackLoc, message));
        }

        private static DiagnosticDescriptor CreateIrVerificationDescriptor() => new(
            DiagnosticId.IrVerificationFailed,
            "NeoIR verification failed",
            "{0}",
            DiagnosticCategory.Default,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            helpLinkUri: CompilationException.GetHelpLinkUri(DiagnosticId.IrVerificationFailed));

        public NefFile CreateExecutable()
        {
            NefFile nef = new()
            {
                Compiler = _engine.Options.CompilerVersion,
                Source = Source ?? string.Empty,
                Tokens = _methodTokens.ToArray(),
                Script = Script
            };

            if (nef.Compiler.Length > 64)
            {
                // Neo.Compiler.CSharp 3.6.2+470d9a8608b41de658849994a258200d8abf7caa
                nef.Compiler = nef.Compiler.Substring(0, 61) + "...";
            }

            nef.CheckSum = NefFile.ComputeChecksum(nef);
            // Ensure that is serializable
            return nef.ToArray().AsSerializable<NefFile>();
        }

        public string CreateAssembly()
        {
            static void WriteMethod(StringBuilder builder, MethodConvert method)
            {
                foreach (Instruction i in method.Instructions)
                {
                    builder.Append($"{i.Offset:x8}: ");
                    i.ToString(builder, stringInJson: true);
                    builder.AppendLine();
                }
                builder.AppendLine();
                builder.AppendLine();
            }
            StringBuilder builder = new();
            foreach (MethodConvert method in _methodsConverted)
            {
                builder.Append("// ");
                builder.AppendLine(FormatDebugMethodId(method.Symbol));
                builder.AppendLine();
                WriteMethod(builder, method);
            }
            foreach (MethodConvert method in _contextualLambdas)
            {
                builder.Append("// ");
                builder.AppendLine(FormatDebugMethodId(method.Symbol, method.TypeOfContext));
                builder.AppendLine();
                WriteMethod(builder, method);
            }
            foreach (MethodConvert method in _methodsByRefAliases)
            {
                builder.Append("// ");
                builder.Append(method.Symbol.ToString());
                builder.AppendLine(" (ByRefAlias)");
                builder.AppendLine();
                WriteMethod(builder, method);
            }
            foreach (MethodConvert method in _methodsForward)
            {
                builder.Append("// ");
                builder.Append(FormatDebugMethodId(method.Symbol));
                builder.AppendLine(" (Forward)");
                builder.AppendLine();
                WriteMethod(builder, method);
            }
            foreach (SynthesizedIrMethod synth in _synthesizedIrMethods)
            {
                builder.Append("// ");
                builder.Append(synth.Name);
                builder.AppendLine(" (Outlined)");
                builder.AppendLine();
                foreach (Instruction i in synth.Instructions)
                {
                    builder.Append($"{i.Offset:x8}: ");
                    i.ToString(builder, stringInJson: true);
                    builder.AppendLine();
                }
                builder.AppendLine();
                builder.AppendLine();
            }
            return builder.ToString();
        }

        public ContractManifest CreateManifest()
        {
            // Check if we need to add the version from the project file
            string? versionKey = ManifestExtraAttribute.AttributeType[nameof(ContractVersionAttribute)];
            if (!_manifestExtra.ContainsProperty(versionKey))
            {
                string? projectVersion = _engine.GetProjectVersion();
                if (!string.IsNullOrEmpty(projectVersion))
                {
                    _manifestExtra[versionKey] = projectVersion;
                }
            }

            JObject json = new()
            {
                ["name"] = ContractName,
                ["groups"] = new JArray(),
                ["features"] = new JObject(),
                ["supportedstandards"] = _supportedStandards.OrderBy(p => p).Select(p => (JString)p!).ToArray(),
                ["abi"] = new JObject
                {
                    ["methods"] = _methodsExported.Select(CreateAbiMethod).ToArray(),
                    ["events"] = _eventsExported.Select(p => new JObject
                    {
                        ["name"] = p.Name,
                        ["parameters"] = p.Parameters.Select(p => p.ToJson()).ToArray()
                    }).ToArray()
                },
                ["permissions"] = _permissions.ToJson(),
                ["trusts"] = _trusts.Contains("*") ? "*" : _trusts.OrderBy(p => p.Length).ThenBy(p => p).Select(u => new JString(u)).ToArray(),
                ["extra"] = _manifestExtra
            };

            // Ensure that is serializable
            return ContractManifest.Parse(json.ToString(false));
        }

        private JObject CreateAbiMethod(AbiMethod method)
        {
            return new JObject
            {
                ["name"] = method.Name,
                ["offset"] = GetAbiOffset(method.Symbol),
                ["safe"] = method.Safe,
                ["returntype"] = method.ReturnType,
                ["parameters"] = method.Parameters.Select(p => p.ToJson()).ToArray()
            };
        }

        public JObject CreateDebugInformation(string folder = "")
        {
            System.Collections.Generic.List<string> documents = [];
            System.Collections.Generic.List<JObject> methods = [];
            string optimizationTag = LastIrOptimizationReport is { HasChanges: true }
                ? CompilationOptions.OptimizationType.NeoIr.ToString().ToLowerInvariant()
                : CompilationOptions.OptimizationType.None.ToString().ToLowerInvariant();

            foreach (var m in _methodsConverted.Concat(_contextualLambdas).Where(p => p.SyntaxNode is not null))
            {
                (System.Collections.Generic.List<JString> sequencePoints, JObject sequencePointsV2) =
                    BuildSequencePoints(m.Instructions, folder, documents, optimizationTag);

                var jsonMethod = new JObject
                {
                    ["id"] = FormatDebugMethodId(m.Symbol, m.TypeOfContext),
                    ["name"] = $"{FormatDebugTypeName(m.Symbol.ContainingType)},{m.Symbol.Name}",
                    ["range"] = $"{m.Instructions[0].Offset}-{m.Instructions[^1].Offset}",
                    ["params"] = (m.Symbol.IsStatic || m.Symbol.MethodKind == MethodKind.LocalFunction ? Array.Empty<string>() : ["this,Any"])
                        .Concat(m.Symbol.Parameters.Select(p => $"{p.Name},{p.Type.GetContractParameterType()}"))
                        .Select((p, i) => ((JString)$"{p},{i}")!)
                        .ToArray(),
                    ["return"] = m.Symbol.ReturnType.GetContractParameterType().ToString(),
                    ["variables"] = m.Variables.Select(p => ((JString)$"{p.Symbol.Name},{p.Symbol.Type.GetContractParameterType()},{p.SlotIndex}")!).ToArray(),
                    ["sequence-points"] = sequencePoints.ToArray()
                };

                if (Options.Debug == CompilationOptions.DebugType.Extended)
                {
                    // Add extra information for sequencePoints

                    jsonMethod["sequence-points-v2"] = sequencePointsV2;

                    // Add abi

                    var exported = _methodsExported.FirstOrDefault(u => SymbolEqualityComparer.Default.Equals(u.Symbol, m.Symbol));
                    if (exported != null)
                    {
                        // Add abi information if the method is exported
                        jsonMethod["abi"] = CreateAbiMethod(exported);
                    }
                }

                methods.Add(jsonMethod);
            }

            foreach (SynthesizedIrMethod synth in _synthesizedIrMethods)
            {
                if (synth.Instructions.Count == 0)
                    continue;

                (System.Collections.Generic.List<JString> synthSequencePoints, JObject synthSequencePointsV2) =
                    BuildSequencePoints(synth.Instructions, folder, documents, optimizationTag);

                var synthJson = new JObject
                {
                    ["id"] = synth.Name,
                    ["name"] = $"{ContractName ?? _targetContract.Name},{synth.Name}",
                    ["range"] = $"{synth.Instructions[0].Offset}-{synth.Instructions[^1].Offset}",
                    ["params"] = Array.Empty<JToken>(),
                    ["return"] = synth.ReturnType.ToString(),
                    ["variables"] = Array.Empty<JToken>(),
                    ["sequence-points"] = synthSequencePoints.ToArray()
                };

                if (Options.Debug == CompilationOptions.DebugType.Extended)
                    synthJson["sequence-points-v2"] = synthSequencePointsV2;

                methods.Add(synthJson);
            }

            var ret = new JObject
            {
                ["hash"] = Script.ToScriptHash().ToString(),
                ["documents"] = documents.Select(p => (JString)p!).ToArray(),
                ["document-root"] = string.IsNullOrEmpty(folder) ? JToken.Null : folder,
                ["static-variables"] = _staticFields.OrderBy(p => p.Value).Select(p => ((JString)$"{p.Key.Name},{p.Key.Type.GetContractParameterType()},{p.Value}")!).ToArray(),
                ["methods"] = methods.ToArray(),
                ["events"] = _eventsExported.Select(e => new JObject
                {
                    ["id"] = e.Name,
                    ["name"] = $"{e.Symbol.ContainingType},{e.Symbol.Name}",
                    ["params"] = e.Parameters.Select((p, i) => ((JString)$"{p.Name},{p.Type},{i}")!).ToArray()
                }).ToArray()
            };

            if (Options.Debug == CompilationOptions.DebugType.Extended)
            {
                ret["compiler"] = Options.CompilerVersion;
            }

            return ret;
        }

        private static (System.Collections.Generic.List<JString> SequencePoints, JObject SequencePointsV2) BuildSequencePoints(
            IEnumerable<Instruction> instructions,
            string folder,
            System.Collections.Generic.List<string> documents,
            string optimizationTag)
        {
            System.Collections.Generic.List<JString> sequencePoints = [];
            JObject sequencePointsV2 = new();

            foreach (var ins in instructions.Where(static i => i.Location?.Source?.Location.SourceTree is not null))
            {
                var doc = ins.Location!.Source!.Location.SourceTree!.FilePath;
                if (!string.IsNullOrEmpty(folder))
                {
                    doc = Path.GetRelativePath(folder, doc);
                }

                var index = documents.IndexOf(doc);
                if (index == -1)
                {
                    index = documents.Count;
                    documents.Add(doc);
                }

                var range = ins.Location.Source.GetRange();
                var str = $"{ins.Offset}[{index}]{range}";

                sequencePoints.Add(new JString(str));

                // Create sequence-points-v2
                var v2 = new JObject
                {
                    ["optimization"] = optimizationTag,
                    ["source"] = ins.Location.Source.ToJson(index)
                };

                if (ins.Location.Compiler != null)
                {
                    v2["compiler"] = ins.Location.Compiler.ToJson();
                }

                sequencePointsV2[ins.Offset.ToString()] = v2;
            }

            return (sequencePoints, sequencePointsV2);
        }

        private static bool ContainsFileLocalType(ITypeSymbol? type) => type switch
        {
            INamedTypeSymbol named => named.IsFileLocal
                || ContainsFileLocalType(named.ContainingType)
                || named.TypeArguments.Any(ContainsFileLocalType),
            IArrayTypeSymbol array => ContainsFileLocalType(array.ElementType),
            _ => false
        };

        private static string FormatDebugTypeName(ITypeSymbol type) => type switch
        {
            INamedTypeSymbol named when ContainsFileLocalType(named) => FormatDebugNamedTypeName(named),
            IArrayTypeSymbol array when ContainsFileLocalType(array.ElementType) => $"{FormatDebugTypeName(array.ElementType)}[{new string(',', array.Rank - 1)}]",
            _ => type.ToString()!
        };

        private static string FormatDebugNamedTypeName(INamedTypeSymbol type)
        {
            string prefix = type.ContainingType is not null
                ? $"{FormatDebugNamedTypeName(type.ContainingType)}."
                : type.ContainingNamespace.IsGlobalNamespace
                    ? string.Empty
                    : $"{type.ContainingNamespace}.";

            string name = type.IsFileLocal
                ? type.MetadataName.Split('`')[0]
                : type.Name;

            if (type.TypeArguments.Length > 0)
                name = $"{name}<{string.Join(", ", type.TypeArguments.Select(FormatDebugTypeName))}>";

            return prefix + name;
        }

        private static readonly Dictionary<RefKind, string> DebugRefKindPrefixes = new()
        {
            [RefKind.Ref] = "ref ",
            [RefKind.Out] = "out ",
            [RefKind.In] = "in ",
            [RefKind.RefReadOnlyParameter] = "ref readonly ",
        };

        private static string FormatDebugParameter(IParameterSymbol parameter)
            => DebugRefKindPrefixes.GetValueOrDefault(parameter.RefKind, string.Empty) + FormatDebugTypeName(parameter.Type);

        private static string FormatDebugMethodId(IMethodSymbol symbol, ISymbol? typeOfContext = null)
        {
            string methodId;
            if (ContainsFileLocalType(symbol.ContainingType)
                || symbol.TypeArguments.Any(ContainsFileLocalType)
                || symbol.Parameters.Any(p => ContainsFileLocalType(p.Type)))
            {
                string typeArgs = symbol.TypeArguments.Length > 0
                    ? $"<{string.Join(", ", symbol.TypeArguments.Select(FormatDebugTypeName))}>"
                    : string.Empty;
                string parameters = string.Join(", ", symbol.Parameters.Select(FormatDebugParameter));
                methodId = $"{FormatDebugTypeName(symbol.ContainingType)}.{symbol.Name}{typeArgs}({parameters})";
                if (symbol.MethodKind == MethodKind.Conversion)
                    methodId += $" -> {FormatDebugTypeName(symbol.ReturnType)}";
            }
            else
            {
                methodId = symbol.ToString()!;
            }

            return typeOfContext is IMethodSymbol contextMethod
                ? $"{methodId} in {FormatDebugMethodId(contextMethod)}"
                : methodId;
        }

        private void ProcessCompilationUnit(HashSet<INamedTypeSymbol> processed, SemanticModel model, CompilationUnitSyntax syntax)
        {
            // Only the target contract's static constructor is emitted. Reject other
            // explicit constructors instead of silently compiling their fields with
            // default values and dropping their assignments.
            foreach (ConstructorDeclarationSyntax constructor in syntax.DescendantNodes().OfType<ConstructorDeclarationSyntax>())
            {
                if (!constructor.Modifiers.Any(SyntaxKind.StaticKeyword)) continue;
                IMethodSymbol? method = model.GetDeclaredSymbol(constructor);
                if (method is null || SymbolEqualityComparer.Default.Equals(method.ContainingType, _targetContract)) continue;
                // A project can contain several contracts. An independent contract's
                // static constructor is compiled in its own context, not this one.
                if (method.ContainingType is { IsAbstract: false, DeclaredAccessibility: Accessibility.Public } otherContract &&
                    CompilationEngine.IsDerivedFromSmartContract(otherContract) &&
                    !Helper.InheritsFrom(_targetContract, otherContract)) continue;
                throw new CompilationException(method, DiagnosticId.SyntaxNotSupported,
                    $"Static constructor on '{method.ContainingType}' is not supported outside the target contract.");
            }

            foreach (MemberDeclarationSyntax member in syntax.Members)
                ProcessMemberDeclaration(processed, model, member);
        }

        private void ProcessMemberDeclaration(HashSet<INamedTypeSymbol> processed, SemanticModel model, MemberDeclarationSyntax syntax)
        {
            switch (syntax)
            {
                case BaseNamespaceDeclarationSyntax @namespace:
                    foreach (MemberDeclarationSyntax member in @namespace.Members)
                        ProcessMemberDeclaration(processed, model, member);
                    break;
                case ClassDeclarationSyntax @class:
                    INamedTypeSymbol symbol = model.GetDeclaredSymbol(@class)!;
                    if (!SymbolEqualityComparer.Default.Equals(symbol, _targetContract) &&
                        _nonDependencies != null &&
                        _nonDependencies.Contains(symbol, SymbolEqualityComparer.Default))
                        return;
                    if (processed.Add(symbol)) ProcessClass(model, symbol);
                    break;
            }
        }

        private void ProcessClass(SemanticModel model, INamedTypeSymbol symbol)
        {
            if (symbol.IsSubclassOf(nameof(Attribute))) return;
            bool isPublic = symbol.DeclaredAccessibility == Accessibility.Public;
            bool isAbstract = symbol.IsAbstract;
            bool isContractType = symbol.IsSubclassOf(nameof(scfx.Neo.SmartContract.Framework.SmartContract));
            bool isSmartContract = isPublic && !isAbstract && isContractType;

            if (isSmartContract)
            {
                // Considering that the complication will process all classes for every smart contract
                // it is possible to process multiple smart contract classes in the same project
                // As a result, we must stop the process if the current contract class is not the target contract
                // For example, if the target contract is "Contract1" and the project contains "Contract1" and "Contract2"
                // the process must skip when the "Contract2" class is processed
                if (!SymbolEqualityComparer.Default.Equals(_targetContract, symbol))
                {
                    return;
                }

                foreach (var attribute in symbol.GetAttributesWithInherited())
                {
                    if (attribute.AttributeClass!.IsSubclassOf(nameof(ManifestExtraAttribute)))
                    {
                        if (!IsFrameworkManifestAttribute(attribute, typeof(ManifestExtraAttribute)))
                        {
                            ThrowIfAlternateFramework(symbol, attribute, typeof(ManifestExtraAttribute));
                            continue;
                        }
                        _manifestExtra[ManifestExtraAttribute.AttributeType[attribute.AttributeClass!.Name]] = (string)attribute.ConstructorArguments[0].Value!;

                        // ContractSourceCodeAttribute also needs to set the Source property
                        if (attribute.AttributeClass!.Name == nameof(ContractSourceCodeAttribute))
                        {
                            Source = (string)attribute.ConstructorArguments[0].Value!;
                        }

                        continue;
                    }

                    // DisplayNameAttribute is a BCL type that only sets the manifest name; the attributes
                    // below reach the trusted framework and may widen what the contract is allowed to do.
                    Type? frameworkAttribute = attribute.AttributeClass!.Name switch
                    {
                        nameof(ManifestExtraAttribute) => typeof(ManifestExtraAttribute),
                        nameof(ContractPermissionAttribute) => typeof(ContractPermissionAttribute),
                        nameof(ContractTrustAttribute) => typeof(ContractTrustAttribute),
                        nameof(SupportedStandardsAttribute) => typeof(SupportedStandardsAttribute),
                        _ => null
                    };
                    if (frameworkAttribute is not null && !IsFrameworkManifestAttribute(attribute, frameworkAttribute))
                    {
                        ThrowIfAlternateFramework(symbol, attribute, frameworkAttribute);
                        continue;
                    }

                    switch (attribute.AttributeClass.Name)
                    {
                        case nameof(DisplayNameAttribute):
                            string displayName = (string)attribute.ConstructorArguments[0].Value!;
                            if (string.IsNullOrEmpty(displayName))
                                throw new CompilationException(symbol, DiagnosticId.InvalidArgument, "Contract display name cannot be empty.");
                            _displayName = displayName;
                            break;
                        case nameof(ManifestExtraAttribute):
                            _manifestExtra[(string)attribute.ConstructorArguments[0].Value!] = (string)attribute.ConstructorArguments[1].Value!;
                            break;
                        case nameof(ContractPermissionAttribute):
                            string contract = (string)attribute.ConstructorArguments[0].Value!;
                            string[] methods = attribute.ConstructorArguments.Length == 1
                                ? [Method.Any]
                                : attribute.ConstructorArguments[1].Values.Select(p => (string)p.Value!).ToArray();
                            ValidateContractPermission(symbol, contract, methods);
                            _declaredPermissions.Add((contract, methods));
                            _permissions.Add(contract, methods);
                            break;
                        case nameof(ContractTrustAttribute):
                            string trust = (string)attribute.ConstructorArguments[0].Value!;
                            if (!ValidateContractDescriptor(trust))
                                throw new CompilationException(symbol, DiagnosticId.InvalidArgument, $"The value {trust} is not a valid ContractTrust descriptor.");
                            _trusts.Add(trust);
                            break;
                        case nameof(SupportedStandardsAttribute):
                            _supportedStandards.UnionWith(
                                attribute.ConstructorArguments[0].Values
                                    .Select(p => p.Value)
                                    .Select(p =>
                                        p is int ip && Enum.IsDefined(typeof(NepStandard), ip)
                                            ? ((NepStandard)ip).ToStandard()
                                            : p as string
                                    )
                                    .Where(v => v != null)! // Ensure null values are not added
                            );
                            break;
                    }
                }

                foreach (var attribute in symbol.AllInterfaces
                    .SelectMany(i => i.GetAttributes())
                    .Where(a => a.AttributeClass?.Name == nameof(SupportedStandardsAttribute)
                        && IsFrameworkManifestAttribute(a, typeof(SupportedStandardsAttribute))))
                {
                    _supportedStandards.UnionWith(
                        attribute.ConstructorArguments[0].Values
                            .Select(p => p.Value)
                            .Select(p =>
                                p is int ip && Enum.IsDefined(typeof(NepStandard), ip)
                                    ? ((NepStandard)ip).ToStandard()
                                    : p as string
                            )
                            .Where(v => v != null)!);
                }

                _className = symbol.Name;
            }
            HashSet<IMethodSymbol>? exportMethods = null;
            if (isSmartContract)
            {
                Dictionary<(string, int), IMethodSymbol> export = new();
                // export methods `new`ed in child class, not those hidden in parent class
                foreach (ISymbol member in symbol.GetAllMembers())
                {
                    switch (member)
                    {
                        //case IEventSymbol @event when isSmartContract:
                        //    ProcessEvent(@event);
                        //    break;
                        case IMethodSymbol method when method.Name != "_initialize"
                            && method.MethodKind is MethodKind.Ordinary or MethodKind.PropertyGet or MethodKind.PropertySet
                            && method.DeclaredAccessibility == Accessibility.Public:
                            if (export.TryGetValue((method.Name, method.Parameters.Length), out IMethodSymbol? existingMethod))
                            {
                                INamedTypeSymbol containingType = method.ContainingType;
                                INamedTypeSymbol existingType = existingMethod.ContainingType;
                                if (Helper.InheritsFrom(containingType, existingType))
                                    export[(method.Name, method.Parameters.Length)] = method;
                                else if (!Helper.InheritsFrom(existingType, containingType))
                                    // no inheritance relationship, but having 2 methods of same name and same count of args
                                    throw new CompilationException(symbol, DiagnosticId.MethodNameConflict, $"Duplicate method key: {method.Name},{method.Parameters.Length}.");
                                // else existingType inherits from containingType; do nothing
                            }
                            else
                                export.Add((method.Name, method.Parameters.Length), method);
                            break;
                    }
                }
                exportMethods = [.. export.Values];
            }
            foreach (ISymbol member in symbol.GetAllMembers())
            {
                switch (member)
                {
                    case IEventSymbol @event when isSmartContract:
                        ProcessEvent(@event);
                        break;
                    case IMethodSymbol method when method.Name != "_initialize" && method.MethodKind != MethodKind.StaticConstructor:
                        if (!isSmartContract || method.DeclaredAccessibility != Accessibility.Public)
                            ProcessMethod(model, method, false);
                        else if (exportMethods!.Contains(method))
                            ProcessMethod(model, method, true);
                        break;
                }
            }
            if (isSmartContract)
            {
                IMethodSymbol initialize = symbol.StaticConstructors.Length == 0
                    ? symbol.GetAllMembers().OfType<IMethodSymbol>().First(p => p.Name == "_initialize")
                    : symbol.StaticConstructors[0];
                ProcessMethod(model, initialize, true);
            }
        }

        private void ProcessEvent(IEventSymbol symbol)
        {
            if (symbol.DeclaredAccessibility != Accessibility.Public) return;
            INamedTypeSymbol type = (INamedTypeSymbol)symbol.Type;
            if (!type.DelegateInvokeMethod!.ReturnsVoid)
                throw new CompilationException(symbol, DiagnosticId.EventReturns, $"Event return value is not supported.");
            AddEvent(new AbiEvent(symbol), true);
        }

        internal void AddEvent(AbiEvent ev, bool throwErrorIfExists)
        {
            ValidateExportedEventName(ev);
            if (_eventsExported.Any(u => u.Name == ev.Name))
            {
                if (!throwErrorIfExists) return;
                throw new CompilationException(ev.Symbol, DiagnosticId.EventNameConflict, $"Duplicate event name: {ev.Name}.");
            }
            _eventsExported.Add(ev);
        }

        private static void ValidateExportedEventName(AbiEvent ev)
        {
            if (string.IsNullOrEmpty(ev.Name))
                throw new CompilationException(ev.Symbol, DiagnosticId.InvalidArgument, "Contract event display name cannot be empty.");
        }

        private static void ValidateExportedMethodName(AbiMethod method)
        {
            if (string.IsNullOrEmpty(method.Name))
                throw new CompilationException(method.Symbol, DiagnosticId.InvalidMethodName, "Contract method display name cannot be empty.");
        }

        private void ProcessMethod(SemanticModel model, IMethodSymbol symbol, bool export)
        {
            if (symbol.IsAbstract) return;
            if (symbol.MethodKind != MethodKind.StaticConstructor)
            {
                if (symbol.DeclaredAccessibility != Accessibility.Public)
                    export = false;
                if (symbol.MethodKind != MethodKind.Ordinary && symbol.MethodKind != MethodKind.PropertyGet && symbol.MethodKind != MethodKind.PropertySet)
                    return;
            }
            if (export)
            {
                AbiMethod method = new(symbol, _frameworkSafeAttribute);
                ValidateExportedMethodName(method);
                if (_methodsExported.Any(u => u.Name == method.Name && u.Parameters.Length == method.Parameters.Length))
                    throw new CompilationException(symbol, DiagnosticId.MethodNameConflict, $"Duplicate method key: {method.Name},{method.Parameters.Length}.");
                _methodsExported.Add(method);
            }

            if (symbol.IsAggressiveInlineMethod())
            {
                if (export)
                    throw new CompilationException(symbol, DiagnosticId.SyntaxNotSupported, $"Cannot set contract interface '{symbol.Name}' as inline. Remove [MethodImpl(MethodImplOptions.AggressiveInlining)] attribute from contract interface methods.");
                return;
            }

            MethodConvert convert = ConvertMethod(model, symbol);
            if (export && (NeedInstanceConstructor(symbol) || symbol.Parameters.Any(p => p.RefKind is RefKind.In or RefKind.RefReadOnlyParameter)))
            {
                MethodConvert forward = new(this, symbol);
                forward.ConvertForward(model, convert);
                _methodsForward.Add(forward);
            }
        }

        /// <summary>
        /// Determines whether non-static calls need an explicit instance constructor receiver.
        /// </summary>
        internal bool NeedInstanceConstructor(IMethodSymbol symbol)
        {
            if (_needInstanceConstructorCache.TryGetValue(symbol, out bool result))
                return result;

            result = NeedInstanceConstructorCore(symbol);
            _needInstanceConstructorCache[symbol] = result;
            return result;

            static bool NeedInstanceConstructorCore(IMethodSymbol symbol)
            {
                if (symbol.IsStatic || symbol.MethodKind is MethodKind.AnonymousFunction or MethodKind.LocalFunction)
                    return false;
                INamedTypeSymbol? containingClass = symbol.ContainingType;
                if (containingClass == null)
                    return false;
                // non-static methods in class
                if ((symbol.MethodKind == MethodKind.Constructor || symbol.MethodKind == MethodKind.SharedConstructor)
                    && !CompilationEngine.IsDerivedFromSmartContract(containingClass))
                    // is constructor, and is not smart contract
                    // typically seen in framework methods
                    return true;
                if (containingClass!.Constructors
                    .FirstOrDefault(p => p.Parameters.Length == 0 && !p.IsStatic)?
                    .DeclaringSyntaxReferences.Length > 0)
                    // has explicit constructor
                    return true;
                // No explicit non-static constructor in class
                // is smart contract, or is normal non-static method (whether contract or not)
                if (!MethodConvert.s_pattern.IsMatch(containingClass?.BaseType?.ToString() ?? string.Empty))
                    // class itself is not directly inheriting smart contract; can have more base classes
                    return true;
                // is non-static method, directly inheriting smart contract
                if (containingClass!.GetFields().Any((IFieldSymbol f) => !f.IsStatic))
                    // has non-static fields
                    return true;
                return false;
            }
        }

        internal MethodConvert ConvertMethod(SemanticModel model, IMethodSymbol symbol)
        {
            if (!_methodsConverted.TryGetValue(symbol, out MethodConvert? method))
            {
                method = new MethodConvert(this, symbol);
                _methodsConverted.Add(method);
                if (!symbol.DeclaringSyntaxReferences.IsEmpty
                  && symbol.ToString() != "Neo.SmartContract.Framework.SmartContract._initialize()")
                {
                    // The following codes typically switch the code context from user's contract to devpack framework codes.
                    // Be aware that, the context of the _initialize method should be remained in the user's contract
                    ISourceAssemblySymbol assembly = (ISourceAssemblySymbol)symbol.ContainingAssembly;
                    model = assembly.Compilation.GetSemanticModel(symbol.DeclaringSyntaxReferences[0].SyntaxTree);
                }
                method.Convert(model);
            }
            return method;
        }

        internal MethodConvert ConvertContextualLambda(SemanticModel model, IMethodSymbol symbol, IMethodSymbol caller)
        {
            // An anonymous function symbol belongs to the generic definition. Each constructed
            // caller needs its own body so generic type-dependent expressions can use that caller's type arguments.
            MethodConvert method = new(this, symbol, caller);
            _contextualLambdas.Add(method);
            method.Convert(model);
            return method;
        }

        internal MethodConvert AddByRefAliasMethod(MethodConvert method, IReadOnlyDictionary<byte, byte> aliases)
        {
            int signature = GetOrAddByRefAliasSignature(aliases);
            return AddByRefAliasMethod(method, signature);
        }

        private MethodConvert AddByRefAliasMethod(MethodConvert method, int signature)
        {
            if (_byRefAliasMethods.TryGetValue((method, signature), out MethodConvert? existing))
                return existing;

            MethodConvert alias = new(this, method.Symbol);
            _byRefAliasMethods.Add((method, signature), alias);
            _methodsByRefAliases.Add(alias);
            return alias;
        }

        private void FinalizeByRefAliasMethods()
        {
            var pending = new Queue<(MethodConvert Method, int Signature)>(
                _byRefAliasMethods.Keys);
            var referencedSlotCache = new Dictionary<MethodConvert, HashSet<byte>>();

            while (pending.Count > 0)
            {
                (MethodConvert method, int signature) = pending.Dequeue();
                MethodConvert alias = _byRefAliasMethods[(method, signature)];
                if (alias.Instructions.Count > 0)
                    continue;

                IReadOnlyDictionary<byte, byte> currentAliases = _byRefAliasSignatures[signature];
                Dictionary<MethodConvert.ByRefCallSiteInfo, MethodConvert.ByRefCallSitePlan>? callSitePlans = null;
                Dictionary<MethodConvert.ByRefCallSiteInfo, MethodConvert>? plannedTargets = null;

                if (method.ByRefCallSites.Count > 0)
                {
                    callSitePlans = new Dictionary<MethodConvert.ByRefCallSiteInfo, MethodConvert.ByRefCallSitePlan>();
                    plannedTargets = new Dictionary<MethodConvert.ByRefCallSiteInfo, MethodConvert>();

                    foreach (MethodConvert.ByRefCallSiteInfo callInfo in method.ByRefCallSites)
                    {
                        if (callInfo.DirectCallInstruction is null || callInfo.OriginalCallee is null)
                            continue;

                        MethodConvert.ByRefCallSitePlan plan = PlanByRefAliasCallSite(callInfo, currentAliases, referencedSlotCache);
                        callSitePlans[callInfo] = plan;

                        MethodConvert targetCallee;
                        if (plan.CalleeAliases.Count > 0)
                        {
                            int callSignature = GetOrAddByRefAliasSignature(plan.CalleeAliases);
                            targetCallee = AddByRefAliasMethod(callInfo.OriginalCallee, callSignature);
                            if (targetCallee.Instructions.Count == 0)
                                pending.Enqueue((callInfo.OriginalCallee, callSignature));
                        }
                        else
                        {
                            targetCallee = callInfo.OriginalCallee;
                        }
                        plannedTargets[callInfo] = targetCallee;
                    }
                }

                MethodConvert clone = method.CloneWithCapturedStaticFields(currentAliases, callSitePlans);
                alias.CopyAliasFrom(clone);

                HashSet<Instruction> retargetedCalls = new();
                HashSet<MethodConvert> replacedTargets = new();

                if (plannedTargets is { Count: > 0 })
                {
                    int clonedIndex = 0;
                    foreach (MethodConvert.ByRefCallSiteInfo originalCallInfo in method.ByRefCallSites)
                    {
                        if (originalCallInfo.DirectCallInstruction is null)
                            continue;

                        MethodConvert.ByRefCallSiteInfo clonedCallInfo = alias.ByRefCallSites[clonedIndex++];
                        if (!plannedTargets.TryGetValue(originalCallInfo, out MethodConvert? targetCallee) ||
                            clonedCallInfo.DirectCallInstruction is null)
                            continue;

                        if (alias.DirectCallTargets.TryGetValue(clonedCallInfo.DirectCallInstruction, out MethodConvert? previousTarget) &&
                            previousTarget != targetCallee)
                        {
                            replacedTargets.Add(previousTarget);
                        }

                        alias.ReplaceByRefAliasCall(clonedCallInfo.DirectCallInstruction, targetCallee);
                        retargetedCalls.Add(clonedCallInfo.DirectCallInstruction);
                    }
                }

                foreach ((Instruction callInstruction, MethodConvert callee) in alias.DirectCallTargets.ToArray())
                {
                    if (retargetedCalls.Contains(callInstruction) || _byRefAliasMethods.Values.Contains(callee))
                        continue;

                    HashSet<byte> referencedSlots = GetReferencedStaticSlots(callee, referencedSlotCache);
                    Dictionary<byte, byte> filteredAliases = new();
                    foreach ((byte key, byte value) in currentAliases)
                    {
                        if (referencedSlots.Contains(key))
                            filteredAliases[key] = value;
                    }

                    if (filteredAliases.Count == 0)
                        continue;

                    int callSignature = GetOrAddByRefAliasSignature(filteredAliases);
                    MethodConvert aliasCallee = AddByRefAliasMethod(callee, callSignature);
                    alias.ReplaceByRefAliasCall(callInstruction, aliasCallee);
                    replacedTargets.Add(callee);
                    if (aliasCallee.Instructions.Count == 0)
                        pending.Enqueue((callee, callSignature));
                }

                if (replacedTargets.Count > 0)
                    alias.PruneUnusedByRefAliasCallees(replacedTargets);
            }
        }

        private static byte ResolveAliasSlot(IReadOnlyDictionary<byte, byte> aliases, byte slot)
            => aliases.TryGetValue(slot, out byte target) ? target : slot;

        private MethodConvert.ByRefCallSitePlan PlanByRefAliasCallSite(
            MethodConvert.ByRefCallSiteInfo callInfo,
            IReadOnlyDictionary<byte, byte> callerAliases,
            Dictionary<MethodConvert, HashSet<byte>> referencedSlotCache)
        {
            MethodConvert.ByRefCallSitePlan plan = new();
            System.Collections.Generic.List<MethodConvert.ByRefParameterArgumentInfo> paramList = [.. callInfo.Parameters.Values];
            int count = paramList.Count;

            HashSet<byte> calleeParamSlots = new();
            HashSet<byte> calleeBindingSlots = new();
            Dictionary<byte, int> slotToIndex = new();
            byte?[] effectiveSources = new byte?[count];

            for (int i = 0; i < count; i++)
            {
                MethodConvert.ByRefParameterArgumentInfo p = paramList[i];
                calleeParamSlots.Add(p.CalleeSlot);
                calleeBindingSlots.Add(p.CalleeBindingSlot);
                slotToIndex[p.CalleeSlot] = i;
                plan.EffectiveBindingSlots[p.CalleeBindingSlot] = p.CalleeBindingSlot;

                if (p.SourceSlot is byte src)
                {
                    effectiveSources[i] = ResolveAliasSlot(callerAliases, src);
                }
                else if (callInfo.CallSiteAliases.TryGetValue(p.CalleeSlot, out byte directAlias))
                {
                    byte resolvedDirect = ResolveAliasSlot(callerAliases, directAlias);
                    if (IsDirectAliasSlot(resolvedDirect))
                        effectiveSources[i] = resolvedDirect;
                }
            }

            // Union-find to group callee parameters that refer to the same underlying storage location.
            int[] parent = new int[count];
            for (int i = 0; i < count; i++)
                parent[i] = i;

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }

            void Union(int a, int b)
            {
                int ra = Find(a);
                int rb = Find(b);
                if (ra != rb)
                    parent[rb] = ra;
            }

            for (int i = 0; i < count; i++)
            {
                if (callInfo.CallSiteAliases.TryGetValue(paramList[i].CalleeSlot, out byte aliasTarget) &&
                    slotToIndex.TryGetValue(aliasTarget, out int targetIndex))
                {
                    Union(i, targetIndex);
                }

                if (effectiveSources[i] is not byte srcI)
                    continue;

                for (int j = i + 1; j < count; j++)
                {
                    if (effectiveSources[j] == srcI)
                        Union(i, j);
                }
            }

            Dictionary<int, System.Collections.Generic.List<int>> groupMap = new();
            for (int i = 0; i < count; i++)
            {
                int root = Find(i);
                if (!groupMap.TryGetValue(root, out System.Collections.Generic.List<int>? members))
                {
                    members = [];
                    groupMap[root] = members;
                }
                members.Add(i);
            }

            HashSet<byte> usedCalleeSlots = new();
            System.Collections.Generic.List<System.Collections.Generic.List<int>> unpinnedGroups = [];

            foreach (System.Collections.Generic.List<int> members in groupMap.Values)
            {
                byte? pinnedSlot = null;
                foreach (int i in members)
                {
                    if (effectiveSources[i] is byte src && IsDirectAliasSlot(src))
                    {
                        pinnedSlot = src;
                        break;
                    }
                }

                if (pinnedSlot is null)
                {
                    foreach (int i in members)
                    {
                        MethodConvert.ByRefParameterArgumentInfo p = paramList[i];
                        if (p.IsForwardedInPlace &&
                            !callInfo.CallSiteAliases.ContainsKey(p.CalleeSlot) &&
                            effectiveSources[i] is byte inPlace)
                        {
                            pinnedSlot = inPlace;
                            break;
                        }
                    }
                }

                if (pinnedSlot is byte target)
                {
                    usedCalleeSlots.Add(target);
                    foreach (int i in members)
                    {
                        byte c = paramList[i].CalleeSlot;
                        plan.EffectiveCalleeSlots[c] = target;
                        if (target != c)
                            plan.CalleeAliases[c] = target;
                    }
                }
                else
                {
                    unpinnedGroups.Add(members);
                }
            }

            // Assign multi-parameter alias groups before singletons so co-aliased parameters
            // can keep their canonical leader slot when available.
            foreach (System.Collections.Generic.List<int> members in unpinnedGroups.OrderByDescending(g => g.Count))
            {
                byte leader;
                if (members.Count >= 2)
                {
                    byte? preferred = null;
                    foreach (int i in members)
                    {
                        if (callInfo.CallSiteAliases.TryGetValue(paramList[i].CalleeSlot, out byte aliasTarget) &&
                            slotToIndex.TryGetValue(aliasTarget, out int targetIdx) &&
                            members.Contains(targetIdx) &&
                            !usedCalleeSlots.Contains(aliasTarget))
                        {
                            preferred = aliasTarget;
                            break;
                        }
                    }

                    if (preferred is null)
                    {
                        foreach (int i in members)
                        {
                            if (!paramList[i].IsReadOnly && !usedCalleeSlots.Contains(paramList[i].CalleeSlot))
                            {
                                preferred = paramList[i].CalleeSlot;
                                break;
                            }
                        }
                    }

                    if (preferred is null)
                    {
                        foreach (int i in members)
                        {
                            if (!usedCalleeSlots.Contains(paramList[i].CalleeSlot))
                            {
                                preferred = paramList[i].CalleeSlot;
                                break;
                            }
                        }
                    }

                    leader = preferred ?? GetOrAddRecursiveShadowSlot(paramList[members[0]].CalleeSlot, usedCalleeSlots);
                }
                else
                {
                    byte canonical = paramList[members[0]].CalleeSlot;
                    leader = !usedCalleeSlots.Contains(canonical)
                        ? canonical
                        : GetOrAddRecursiveShadowSlot(canonical, usedCalleeSlots);
                }

                usedCalleeSlots.Add(leader);
                foreach (int i in members)
                {
                    byte c = paramList[i].CalleeSlot;
                    plan.EffectiveCalleeSlots[c] = leader;
                    if (leader != c)
                        plan.CalleeAliases[c] = leader;
                }
            }

            // Propagate outer non-parameter aliases only if referenced by the callee or its callees.
            HashSet<byte> calleeReferencedSlots = GetReferencedStaticSlots(callInfo.OriginalCallee!, referencedSlotCache);
            foreach ((byte key, byte value) in callerAliases)
            {
                if (!calleeParamSlots.Contains(key) &&
                    !calleeBindingSlots.Contains(key) &&
                    calleeReferencedSlots.Contains(key))
                {
                    plan.CalleeAliases[key] = value;
                }
            }

            // Determine which saved recursive slots must be suppressed so we never clobber
            // static fields, lambda-captured slots, or writable ref/out writebacks.
            HashSet<byte> outSyncWriteSlots = new();
            foreach (byte targetSlot in callInfo.OutSyncWriteTargetSlots)
                outSyncWriteSlots.Add(ResolveAliasSlot(callerAliases, targetSlot));

            HashSet<byte> inPlaceWritableSlots = new();
            foreach (MethodConvert.ByRefParameterArgumentInfo p in paramList)
            {
                if (!p.IsReadOnly &&
                    p.IsForwardedInPlace &&
                    !callInfo.CallSiteAliases.ContainsKey(p.CalleeSlot) &&
                    plan.EffectiveCalleeSlots.TryGetValue(p.CalleeSlot, out byte effective))
                {
                    inPlaceWritableSlots.Add(effective);
                }
            }

            HashSet<byte> keptSavedSlots = new();
            for (int i = 0; i < callInfo.SavedSlots.Count; i++)
            {
                byte canonical = callInfo.SavedSlots[i].CalleeSlot;
                byte effective = plan.EffectiveCalleeSlots.TryGetValue(canonical, out byte mapped)
                    ? mapped
                    : canonical;
                if (IsDirectAliasSlot(effective) ||
                    outSyncWriteSlots.Contains(effective) ||
                    inPlaceWritableSlots.Contains(effective) ||
                    !keptSavedSlots.Add(effective))
                {
                    plan.SuppressedSavedSlotIndices.Add(i);
                }
            }

            return plan;
        }

        private HashSet<byte> GetReferencedStaticSlots(
            MethodConvert root,
            Dictionary<MethodConvert, HashSet<byte>> cache)
        {
            if (cache.TryGetValue(root, out HashSet<byte>? cached))
                return cached;

            HashSet<byte> slots = new();
            HashSet<MethodConvert> visited = new();
            Queue<MethodConvert> worklist = new();
            visited.Add(root);
            worklist.Enqueue(root);

            while (worklist.Count > 0)
            {
                MethodConvert current = worklist.Dequeue();
                slots.UnionWith(current.GetDirectStaticFieldSlots());

                foreach (MethodConvert callee in current.Callees)
                {
                    if (visited.Add(callee))
                        worklist.Enqueue(callee);
                }

                foreach (MethodConvert delegateTarget in current.DelegateTargets)
                {
                    if (visited.Add(delegateTarget))
                        worklist.Enqueue(delegateTarget);
                }
            }

            cache[root] = slots;
            return slots;
        }

        internal int GetOrAddByRefAliasSignature(IReadOnlyDictionary<byte, byte> aliases)
        {
            var signature = aliases.OrderBy(p => p.Key).ToArray();
            for (int i = 0; i < _byRefAliasSignatures.Count; i++)
            {
                if (_byRefAliasSignatures[i].OrderBy(p => p.Key).SequenceEqual(signature))
                    return i;
            }

            _byRefAliasSignatures.Add(signature.ToDictionary(p => p.Key, p => p.Value));
            return _byRefAliasSignatures.Count - 1;
        }

        internal ushort AddMethodToken(UInt160 hash, string method, ushort parametersCount, bool hasReturnValue, CallFlags callFlags)
        {
            int index = _methodTokens.FindIndex(p => p.Hash == hash && p.Method == method &&
                p.ParametersCount == parametersCount && p.HasReturnValue == hasReturnValue && p.CallFlags == callFlags);
            if (index >= 0) return (ushort)index;

            const int MaxMethodTokens = 128;
            if (_methodTokens.Count >= MaxMethodTokens)
                throw new CompilationException(DiagnosticId.SyntaxNotSupported, $"Contract method calls limit({MaxMethodTokens}) exceeded.");
            _methodTokens.Add(new MethodToken
            {
                Hash = hash,
                Method = method,
                ParametersCount = parametersCount,
                HasReturnValue = hasReturnValue,
                CallFlags = callFlags
            });
            _permissions.Add(hash.ToString(), method);
            return (ushort)(_methodTokens.Count - 1);
        }

        internal bool IsBoxedStaticField(IFieldSymbol symbol) =>
            _boxedStaticFields.Contains(symbol) || _boxedStaticFields.Contains(symbol.OriginalDefinition);

        private void CollectBoxedStaticFields()
        {
            Dictionary<ISymbol, HashSet<ISymbol>> byRefSources = new(SymbolEqualityComparer.Default);
            Queue<ISymbol> pending = new();
            HashSet<ISymbol> visited = new(SymbolEqualityComparer.Default);

            void Enqueue(ISymbol? symbol)
            {
                if (symbol is null) return;
                ISymbol key = CanonicalizeCapturedSymbol(symbol);
                if (visited.Add(key))
                    pending.Enqueue(key);
            }

            void AddSource(ISymbol? target, ISymbol? source)
            {
                if (target is null || source is null) return;
                ISymbol targetKey = CanonicalizeCapturedSymbol(target);
                ISymbol sourceKey = CanonicalizeCapturedSymbol(source);
                if (!byRefSources.TryGetValue(targetKey, out var sources))
                {
                    sources = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                    byRefSources[targetKey] = sources;
                }
                sources.Add(sourceKey);
            }

            foreach (SyntaxTree tree in _engine.Compilation!.SyntaxTrees)
            {
                SemanticModel model = _engine.Compilation.GetSemanticModel(tree);
                SyntaxNode root = tree.GetRoot();
                foreach (SyntaxNode node in root.DescendantNodes())
                {
                    switch (node)
                    {
                        case InvocationExpressionSyntax invocation:
                            ScanInvocationByRefArguments(model, invocation, Enqueue, AddSource);
                            break;
                        case BaseObjectCreationExpressionSyntax { ArgumentList: not null } objectCreation:
                            ScanByRefArguments(model, model.GetSymbolInfo(objectCreation).Symbol as IMethodSymbol, isDelegate: false, objectCreation.ArgumentList, Enqueue, AddSource);
                            break;
                        case ConstructorInitializerSyntax constructorInitializer:
                            ScanByRefArguments(model, model.GetSymbolInfo(constructorInitializer).Symbol as IMethodSymbol, isDelegate: false, constructorInitializer.ArgumentList, Enqueue, AddSource);
                            break;
                        case VariableDeclaratorSyntax { Initializer.Value: RefExpressionSyntax refInit } declarator:
                            AddSource(model.GetDeclaredSymbol(declarator), ResolveRefTargetSymbol(model, refInit));
                            break;
                        case AssignmentExpressionSyntax { Right: RefExpressionSyntax refAssign } assignment:
                            AddSource(model.GetSymbolInfo(assignment.Left).Symbol, ResolveRefTargetSymbol(model, refAssign));
                            break;
                    }
                }
            }

            while (pending.Count > 0)
            {
                ISymbol current = pending.Dequeue();
                if (current is IFieldSymbol { IsStatic: true, IsConst: false } field)
                {
                    _boxedStaticFields.Add(field);
                    _boxedStaticFields.Add(field.OriginalDefinition);
                    continue;
                }

                if (byRefSources.TryGetValue(current, out var sources))
                {
                    foreach (ISymbol source in sources)
                        Enqueue(source);
                }
                if (!SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, current) &&
                    byRefSources.TryGetValue(current.OriginalDefinition, out var originalSources))
                {
                    foreach (ISymbol source in originalSources)
                        Enqueue(source);
                }
            }
        }

        private static ISymbol? ResolveRefTargetSymbol(SemanticModel model, ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case RefExpressionSyntax refExpr:
                        expression = refExpr.Expression;
                        break;
                    case ParenthesizedExpressionSyntax paren:
                        expression = paren.Expression;
                        break;
                    case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                        expression = postfix.Operand;
                        break;
                    case MemberAccessExpressionSyntax memberAccess:
                        ISymbol? memberSymbol = model.GetSymbolInfo(memberAccess).Symbol;
                        if (memberSymbol is IFieldSymbol { IsStatic: false, ContainingType.IsValueType: true })
                        {
                            expression = memberAccess.Expression;
                            break;
                        }
                        return memberSymbol;
                    default:
                        return model.GetSymbolInfo(expression).Symbol;
                }
            }
        }

        private static void ScanInvocationByRefArguments(
            SemanticModel model,
            InvocationExpressionSyntax invocation,
            Action<ISymbol?> enqueue,
            Action<ISymbol?, ISymbol?> addSource)
        {
            bool isDelegate = (model.GetSymbolInfo(invocation).Symbol is IMethodSymbol invSym &&
                invSym.ContainingType.TypeKind == TypeKind.Delegate &&
                invSym.Name == "Invoke")
                || model.GetTypeInfo(invocation.Expression).Type?.TypeKind == TypeKind.Delegate;

            IMethodSymbol? targetMethod = isDelegate
                ? null
                : model.GetSymbolInfo(invocation).Symbol as IMethodSymbol;

            ScanByRefArguments(model, targetMethod, isDelegate, invocation.ArgumentList, enqueue, addSource);
        }

        private static void ScanByRefArguments(
            SemanticModel model,
            IMethodSymbol? targetMethod,
            bool isDelegate,
            ArgumentListSyntax argumentList,
            Action<ISymbol?> enqueue,
            Action<ISymbol?, ISymbol?> addSource)
        {
            int positionalIndex = 0;
            foreach (ArgumentSyntax argument in argumentList.Arguments)
            {
                IParameterSymbol? parameter = null;
                if (targetMethod is not null)
                {
                    if (argument.NameColon is null)
                    {
                        parameter = targetMethod.Parameters.ElementAtOrDefault(positionalIndex++);
                    }
                    else
                    {
                        parameter = targetMethod.Parameters.FirstOrDefault(p => p.Name == argument.NameColon.Name.Identifier.ValueText);
                        if (parameter is not null)
                            positionalIndex = Math.Max(positionalIndex, parameter.Ordinal + 1);
                    }
                    if (parameter is not null && targetMethod.ReducedFrom is { } reducedFrom)
                        parameter = reducedFrom.Parameters[parameter.Ordinal + 1];
                }

                if (!argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) &&
                    !argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
                    continue;

                ISymbol? argSymbol = ResolveRefTargetSymbol(model, argument.Expression);
                if (argSymbol is not (IFieldSymbol { IsStatic: true, IsConst: false } or IParameterSymbol or ILocalSymbol))
                    continue;

                if (isDelegate || targetMethod?.IsVirtualMethod() == true)
                {
                    enqueue(argSymbol);
                }
                else if (parameter is not null)
                {
                    addSource(parameter, argSymbol);
                    if (!SymbolEqualityComparer.Default.Equals(parameter.OriginalDefinition, parameter))
                        addSource(parameter.OriginalDefinition, argSymbol);
                }
            }
        }

        internal byte AddStaticField(IFieldSymbol symbol)
        {
            // A static field declared by a type that comes from metadata (e.g. Guid.Empty,
            // TimeSpan.Zero) has no storage inside a contract: reading it would yield an
            // uninitialized slot and writing it would be lost.
            if (symbol.ContainingType.DeclaringSyntaxReferences.IsEmpty)
                throw new CompilationException(symbol, DiagnosticId.ExternMethod, $"Unknown field: {symbol}");
            if (!_staticFields.TryGetValue(symbol, out byte index))
            {
                index = GetNextStaticSlot(symbol);
                _staticFields.Add(symbol, index);
                _staticFieldSlots.Add(index);
            }
            return index;
        }

        internal void MarkLambdaCapturedStaticSlot(byte slot)
        {
            _lambdaCapturedStaticSlots.Add(slot);
        }

        internal bool IsDirectAliasSlot(byte slot)
            => _staticFieldSlots.Contains(slot) || _lambdaCapturedStaticSlots.Contains(slot);

        internal byte AddAnonymousStaticField()
        {
            byte index = GetNextStaticSlot();
            _anonymousStaticFields.Add(index);
            return index;
        }

        internal byte GetOrAddCapturedStaticField(ISymbol symbol)
        {
            symbol = CanonicalizeCapturedSymbol(symbol);
            if (_capturedStaticFields.TryGetValue(symbol, out var field))
            {
                return field;
            }
            byte index = GetNextStaticSlot(symbol);
            _anonymousStaticFields.Add(index);
            _capturedStaticFields.TryAdd(symbol, index);
            return index;
        }

        internal bool TryGetCapturedStaticField(ISymbol local, out byte staticFieldIndex)
        {
            return _capturedStaticFields.TryGetValue(CanonicalizeCapturedSymbol(local), out staticFieldIndex);
        }

        internal byte GetOrAddByRefInstanceBinding(IParameterSymbol parameter)
        {
            ISymbol key = CanonicalizeCapturedSymbol(parameter);
            if (!_byRefInstanceBindings.TryGetValue(key, out byte index))
            {
                index = AddAnonymousStaticField();
                _byRefInstanceBindings.Add(key, index);
            }
            return index;
        }

        internal byte GetOrAddRecursiveShadowSlot(byte slot, HashSet<byte>? forbidden = null)
        {
            if (!_recursiveShadowSlots.TryGetValue(slot, out byte shadow))
            {
                shadow = AddAnonymousStaticField();
                _recursiveShadowSlots.Add(slot, shadow);
                _hasRecursiveShadowSlots = true;
            }
            if (forbidden is not null && forbidden.Contains(shadow))
            {
                shadow = AddAnonymousStaticField();
                _hasRecursiveShadowSlots = true;
            }
            return shadow;
        }

        private void UpdateStaticFieldSlotCount()
        {
            if (!_hasRecursiveShadowSlots)
                return;
            byte count = (byte)StaticFieldCount;
            foreach (MethodConvert method in _methodsConverted)
            {
                if (method.Instructions.Count > 0 && method.Instructions[0].OpCode == VM.OpCode.INITSSLOT)
                    method.Instructions[0].Operand = [count];
            }
        }

        private static ISymbol CanonicalizeCapturedSymbol(ISymbol symbol)
        {
            if (symbol is not IParameterSymbol parameter)
                return symbol;

            if (parameter.ContainingSymbol is IMethodSymbol { ReducedFrom: { } reducedFrom })
                parameter = reducedFrom.Parameters[parameter.Ordinal + 1];

            // Lambdas reference parameters from the source definition, even when
            // their enclosing method is converted for a constructed generic type.
            if (parameter.RefKind is not (RefKind.Ref or RefKind.Out or RefKind.In or RefKind.RefReadOnlyParameter))
                return parameter.OriginalDefinition;

            while (parameter.ContainingSymbol is IMethodSymbol { OverriddenMethod: not null } method)
                parameter = method.OverriddenMethod.Parameters[parameter.Ordinal];
            return parameter;
        }

        internal byte AddVTable(ITypeSymbol type)
        {
            if (!_vtables.TryGetValue(type, out byte index))
            {
                index = GetNextStaticSlot(type);
                _vtables.Add(type, index);
            }
            return index;
        }

        private byte GetNextStaticSlot(ISymbol? symbol = null)
        {
            if (StaticFieldCount >= byte.MaxValue)
            {
                const string message = "A contract cannot use more than 255 static slots (including compiler-generated slots).";
                throw symbol is null
                    ? new CompilationException(DiagnosticId.StaticSlotLimit, message)
                    : new CompilationException(symbol, DiagnosticId.StaticSlotLimit, message);
            }
            return (byte)StaticFieldCount;
        }

        internal void AssociateCapturedStaticField(ISymbol symbol, byte index)
        {
            _capturedStaticFields[CanonicalizeCapturedSymbol(symbol)] = index;
        }

        internal UInt160? GetContractHash() => Script.ToScriptHash();
    }
}
