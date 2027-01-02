// Copyright (C) 2015-2027 The Neo Project.
//
// CompilationEngine.cs file belongs to the neo project and is free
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
using Microsoft.CodeAnalysis.Diagnostics;
using Neo.Json;
using Neo.SmartContract.Analyzer;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Neo.Compiler
{
    public class CompilationEngine(CompilationOptions options)
    {
        internal Compilation? Compilation;
        internal MetadataReference? FrameworkReference;
        internal ImmutableArray<Diagnostic> AnalyzerDiagnostics { get; private set; } = [];
        internal CompilationOptions Options { get; private set; } = options;
        private static readonly MetadataReference[] CommonReferences;
        private static readonly ImmutableArray<DiagnosticAnalyzer> NeoAnalyzers = NeoAnalyzerSuite.Create();
        private static readonly Guid FrameworkModuleVersionId = typeof(scfx::Neo.SmartContract.Framework.Attributes.SafeAttribute).Assembly.ManifestModule.ModuleVersionId;
        internal const string FrameworkAssemblyName = "Neo.SmartContract.Framework";
        private static readonly StringComparison ProjectPathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        private static readonly StringComparer ProjectPathComparer = StringComparer.FromComparison(ProjectPathComparison);
        private readonly Dictionary<string, MetadataReference> MetaReferences = new();
        private string? PreparedProjectPath;
        private string? ProjectPath;
        private string? ProjectVersion;
        private string? ProjectVersionPrefix;
        private string? ProjectVersionSuffix;
        private bool _currentCompilationRestored;
        internal readonly ConcurrentDictionary<INamedTypeSymbol, CompilationContext> Contexts = new(SymbolEqualityComparer.Default);
        // Semantic diagnostics for a given SyntaxTree only depend on the shared Compilation, not
        // on which contract is currently being compiled. CompilationContext.Compile() used to call
        // GetSemanticModel(tree).GetDiagnostics() once per tree for every contract in the project,
        // recomputing the exact same diagnostics N times (N = number of contracts). Caching them
        // here means each tree's diagnostics are computed once per Compilation and shared across
        // every CompilationContext.
        // ConcurrentDictionary.GetOrAdd does not guarantee that its value factory runs only once;
        // caching Lazy<T> instances (with ExecutionAndPublication) ensures GetDiagnostics() is
        // computed exactly once per tree even when multiple threads race on the same key.
        private readonly ConcurrentDictionary<SyntaxTree, Lazy<ImmutableArray<Diagnostic>>> _semanticDiagnosticsCache = new();
        private readonly Lock tempProjectLock = new();
        private readonly TemporaryProjectWorkspace _temporaryProjectWorkspace = new();
        // dotnet restore/msbuild spawn MSBuild/NuGet processes that contend heavily for CPU, disk I/O,
        // and the shared NuGet package cache. Running many of these concurrently (e.g. when
        // multiple test classes compile projects in parallel) causes flaky failures such as
        // partially-read csproj files. Limiting (rather than fully serializing) concurrent external
        // dotnet/MSBuild invocations avoids that contention while still letting the 4-worker test
        // parallelization make progress instead of funneling every restore/evaluate through a single
        // permit, which turned total suite time into the sum of every invocation.
        private static readonly SemaphoreSlim DotnetProcessSemaphore = new(2, 2);
        internal const int MaxReferencedProjectCacheEntries = 32;
        private static readonly BoundedReferencedProjectCache ReferencedProjectCache = new(MaxReferencedProjectCacheEntries);
        private static readonly HashSet<string> UncacheableImportProperties = new(StringComparer.OrdinalIgnoreCase)
        {
            "DirectoryBuildPropsPath",
            "DirectoryBuildTargetsPath",
            "DirectoryPackagesPropsPath",
            "CustomBeforeMicrosoftCommonProps",
            "CustomAfterMicrosoftCommonProps",
            "CustomBeforeMicrosoftCommonTargets",
            "CustomAfterMicrosoftCommonTargets",
            "MSBuildProjectExtensionsPath",
            "BaseOutputPath",
            "OutputPath",
            "BaseIntermediateOutputPath",
            "IntermediateOutputPath",
            "DefaultItemExcludes",
            "DefaultExcludesInProjectFolder",
        };
        private static readonly string[] ImplicitMsBuildEnvironmentProperties =
        [
            "Configuration",
            "TargetFramework",
            "TargetFrameworks",
            "DefineConstants",
            "Nullable",
            "LangVersion",
            "EnableDefaultItems",
            "EnableDefaultCompileItems",
            "DefaultItemExcludes",
            "DefaultExcludesInProjectFolder",
            "ImportDirectoryBuildProps",
            "ImportDirectoryBuildTargets",
            "ImportDirectoryPackagesProps",
            "DirectoryBuildPropsPath",
            "DirectoryBuildTargetsPath",
            "DirectoryPackagesPropsPath",
            "ManagePackageVersionsCentrally",
            "CustomBeforeMicrosoftCommonProps",
            "CustomAfterMicrosoftCommonProps",
            "CustomBeforeMicrosoftCommonTargets",
            "CustomAfterMicrosoftCommonTargets",
            "MSBuildProjectExtensionsPath",
            "BaseOutputPath",
            "OutputPath",
            "BaseIntermediateOutputPath",
            "IntermediateOutputPath",
        ];

        internal ImmutableArray<Diagnostic> GetSemanticDiagnostics(SyntaxTree tree)
        {
            var lazy = _semanticDiagnosticsCache.GetOrAdd(tree, t => new Lazy<ImmutableArray<Diagnostic>>(() =>
                Compilation!.GetSemanticModel(t).GetDiagnostics()
                    .Where(d => d.Severity != DiagnosticSeverity.Hidden)
                    .ToImmutableArray(), LazyThreadSafetyMode.ExecutionAndPublication));
            return lazy.Value;
        }

        internal CompilationEngine CreateSiblingEngine(CompilationOptions siblingOptions)
        {
            return new CompilationEngine(siblingOptions)
            {
                Compilation = Compilation,
                FrameworkReference = FrameworkReference,
                AnalyzerDiagnostics = AnalyzerDiagnostics,
                ProjectPath = ProjectPath,
                ProjectVersion = ProjectVersion,
                ProjectVersionPrefix = ProjectVersionPrefix,
                ProjectVersionSuffix = ProjectVersionSuffix,
            };
        }

        /// <summary>
        /// Gets the version that was extracted from the project
        /// </summary>
        /// <returns>The version value based on available version properties</returns>
        public string? GetProjectVersion()
        {
            // If Version is set, use it directly
            if (!string.IsNullOrEmpty(ProjectVersion))
            {
                return ProjectVersion;
            }

            // If both VersionPrefix and VersionSuffix are set, combine them
            if (!string.IsNullOrEmpty(ProjectVersionPrefix) && !string.IsNullOrEmpty(ProjectVersionSuffix))
            {
                return $"{ProjectVersionPrefix}-{ProjectVersionSuffix}";
            }

            // If only one of them is set, use that one
            if (!string.IsNullOrEmpty(ProjectVersionPrefix))
            {
                return ProjectVersionPrefix;
            }

            if (!string.IsNullOrEmpty(ProjectVersionSuffix))
            {
                return ProjectVersionSuffix;
            }

            // No version information found
            return null;
        }

        static CompilationEngine()
        {
            CommonReferences =
            [
                RuntimeAssemblyResolver.CreateFrameworkReference("System.Runtime.dll"),
                RuntimeAssemblyResolver.CreateFrameworkReference("System.Runtime.InteropServices.dll"),
                RuntimeAssemblyResolver.CreateFrameworkReference("System.ComponentModel.Primitives.dll"),
                RuntimeAssemblyResolver.CreateFrameworkReference("System.Runtime.Numerics.dll"),
                RuntimeAssemblyResolver.CreateFrameworkReference("System.Collections.dll"),
                RuntimeAssemblyResolver.CreateFrameworkReference("System.Memory.dll")
            ];
        }

        internal List<CompilationContext> CompileFromCodeBlock(string codeBlock)
        {
            var sourceCode = $"using Neo.SmartContract.Framework.Native;\n" +
                             $"using Neo.SmartContract.Framework.Services;\n" +
                             $"using System;\n" +
                             $"using System.Text;\n" +
                             $"using System.Numerics;\n" +
                             $"using Neo.SmartContract.Framework;\n\n" +
                             $"namespace Neo.Compiler.CSharp.TestContracts;\n\n" +
                             $"public class CodeBlockTest : SmartContract.Framework.SmartContract\n{{\n\n" +
                             $"    public static void CodeBlock()\n" +
                             $"    {{\n" +
                                $"        {codeBlock}\n" +
                             $"    }}\n" +
                             $"}}\n";

            // Create a secure temporary directory with unique name to avoid race conditions
            string tempDir = Path.Combine(Path.GetTempPath(), $"neo-compiler-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string tempFilePath = Path.Combine(tempDir, "CodeBlockTest.cs");

            try
            {
                // Write source code to the secure temp file
                File.WriteAllText(tempFilePath, sourceCode);
                return CompileSources(tempFilePath);
            }
            finally
            {
                // Ensure cleanup of temp directory and all contents
                try
                {
                    if (Directory.Exists(tempDir))
                    {
                        Directory.Delete(tempDir, recursive: true);
                    }
                }
                catch
                {
                    // Best effort cleanup - don't throw from finally
                }
            }
        }

        public List<CompilationContext> Compile(IEnumerable<string> sourceFiles, IEnumerable<MetadataReference> references)
        {
            return Compile(sourceFiles, references, frameworkReference: null);
        }

        /// <summary>
        /// Compiles the source files with the supplied references and an optionally designated Neo framework reference.
        /// </summary>
        /// <param name="sourceFiles">The paths to the C# source files.</param>
        /// <param name="references">The metadata references for the compilation.</param>
        /// <param name="frameworkReference">The trusted Neo framework reference, which must be included in <paramref name="references"/>,
        /// or <see langword="null"/> to use automatic detection. Only pass a reference obtained from a trusted source.</param>
        public List<CompilationContext> Compile(IEnumerable<string> sourceFiles, IEnumerable<MetadataReference> references, MetadataReference? frameworkReference)
        {
            IEnumerable<SyntaxTree> syntaxTrees = sourceFiles.OrderBy(p => p).Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), options: Options.GetParseOptions(), path: p));
            CSharpCompilationOptions compilationOptions = new(OutputKind.DynamicallyLinkedLibrary, deterministic: true, nullableContextOptions: Options.Nullable, allowUnsafe: false);
            MetadataReference[] referenceArray = references.ToArray();
            if (frameworkReference is not null && !referenceArray.Contains(frameworkReference))
                throw new ArgumentException("The framework reference must be included in references.", nameof(frameworkReference));

            // The engine instance can be reused for a different compilation; drop diagnostics
            // cached for the previous one so stale syntax trees are not retained.
            _semanticDiagnosticsCache.Clear();
            FrameworkReference = frameworkReference ?? referenceArray.FirstOrDefault(IsTrustedFrameworkReference);
            Compilation = CSharpCompilation.Create(null, syntaxTrees, referenceArray, compilationOptions);
            AnalyzeCompilation();
            return CompileProjectContracts(Compilation);
        }

        public List<CompilationContext> CompileSources(params string[] sourceFiles)
        {
            var references = new CompilationSourceReferences();
            if (TryGetLocalFrameworkProject(out var frameworkProject))
            {
                references.Projects = [frameworkProject];
            }
            else
            {
                references.Packages = [new("Neo.SmartContract.Framework", "3.11.6")];
            }

            return CompileSources(references, sourceFiles);
        }

        public List<CompilationContext> CompileSources(CompilationSourceReferences references, params string[] sourceFiles)
        {
            ArgumentNullException.ThrowIfNull(references);
            if (sourceFiles is null || sourceFiles.Length == 0)
            {
                throw new ArgumentException("At least one source file must be provided.", nameof(sourceFiles));
            }

            lock (tempProjectLock)
            {
                if (TryCompileSourcesInMemory(references, sourceFiles, out var contexts))
                {
                    return contexts;
                }

                if (Options.SkipRestoreIfAssetsPresent)
                {
                    _temporaryProjectWorkspace.EnsurePersistent(TemporaryProjectWorkspace.BuildReferencesKey(references));
                }
                else
                {
                    _temporaryProjectWorkspace.PrepareTransient();
                }

                _temporaryProjectWorkspace.WriteProject(references, sourceFiles);

                Compilation = null;
                try
                {
                    return CompileProject(_temporaryProjectWorkspace.ProjectPath);
                }
                finally
                {
                    if (!Options.SkipRestoreIfAssetsPresent)
                    {
                        _temporaryProjectWorkspace.Cleanup();
                    }
                }
            }
        }

        internal bool TryCompileSourcesInMemory(CompilationSourceReferences references, string[] sourceFiles, out List<CompilationContext> contexts)
        {
            contexts = [];
            if (references.Packages is { Length: > 0 })
            {
                return false;
            }

            string[] projectPaths = references.Projects ?? [];
            List<ResolvedReferencedProject> resolvedProjects = new(projectPaths.Length);
            HashSet<string> seenProjects = new(ProjectPathComparer);
            foreach (string project in projectPaths)
            {
                if (string.IsNullOrWhiteSpace(project) || !File.Exists(project))
                {
                    return false;
                }

                string fullProjectPath = ResolveProjectPath(project);
                if (!seenProjects.Add(fullProjectPath))
                {
                    continue;
                }

                if (!TryGetLeafReferencedProject(fullProjectPath, out var resolvedProject))
                {
                    return false;
                }

                resolvedProjects.Add(resolvedProject);
            }

            ResetProjectState();
            List<MetadataReference> metadataReferences = new(CommonReferences.Length + resolvedProjects.Count);
            metadataReferences.AddRange(CommonReferences);
            foreach (ResolvedReferencedProject project in resolvedProjects)
            {
                metadataReferences.Add(project.MetadataReference);
                ApplyReferencedProjectVersionIfUnset(project.ProjectVersion, project.ProjectVersionPrefix, project.ProjectVersionSuffix);
                if (FrameworkReference is null && IsFrameworkLibrary(project.AssemblyName))
                {
                    FrameworkReference = project.MetadataReference;
                }
            }

            CSharpCompilationOptions compilationOptions = new(
                OutputKind.DynamicallyLinkedLibrary,
                deterministic: true,
                nullableContextOptions: Options.Nullable,
                allowUnsafe: false);
            CSharpParseOptions parseOptions = Options.GetParseOptions();
            IEnumerable<SyntaxTree> syntaxTrees = sourceFiles
                .Select(Path.GetFullPath)
                .OrderBy(p => p)
                .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), options: parseOptions, path: p));

            Compilation = CSharpCompilation.Create("TempProject", syntaxTrees, metadataReferences, compilationOptions);
            AnalyzeCompilation();
            contexts = CompileProjectContracts(Compilation);
            return true;
        }

        public List<CompilationContext> CompileProject(string csproj)
        {
            var compilation = LoadProjectCompilation(csproj, forceReload: true);
            return CompileProjectContracts(compilation);
        }

        private Compilation LoadProjectCompilation(string csproj, bool forceReload)
        {
            string requestedProjectPath = Path.GetFullPath(csproj);
            string projectPath = ResolveProjectPath(requestedProjectPath);
            if (!forceReload && Compilation is not null && string.Equals(ProjectPath, projectPath, ProjectPathComparison))
            {
                return Compilation;
            }

            ResetProjectState();
            Compilation = GetCompilation(requestedProjectPath);
            FrameworkReference = ResolveProjectFrameworkReference(Compilation);
            AnalyzeCompilation();
            ProjectPath = projectPath;
            return Compilation;
        }

        private void ResetProjectState()
        {
            Compilation = null;
            FrameworkReference = null;
            AnalyzerDiagnostics = [];
            MetaReferences.Clear();
            PreparedProjectPath = null;
            ProjectPath = null;
            ProjectVersion = null;
            ProjectVersionPrefix = null;
            ProjectVersionSuffix = null;
            _currentCompilationRestored = false;
            Contexts.Clear();
            _semanticDiagnosticsCache.Clear();
        }

        private MetadataReference? ResolveProjectFrameworkReference(Compilation compilation)
        {
            return MetaReferences
                .Where(pair => IsFrameworkLibrary(pair.Key))
                .Select(pair => pair.Value)
                .FirstOrDefault(reference => compilation.References.Contains(reference));
        }

        private static bool IsFrameworkLibrary(string libraryName)
        {
            int separator = libraryName.IndexOf('/');
            ReadOnlySpan<char> packageName = separator < 0 ? libraryName.AsSpan() : libraryName.AsSpan(0, separator);
            return packageName.Equals(FrameworkAssemblyName, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsTrustedFrameworkReference(MetadataReference reference)
        {
            if (reference is not PortableExecutableReference portableReference)
                return false;

            try
            {
                return portableReference.GetMetadata() is AssemblyMetadata assemblyMetadata &&
                    assemblyMetadata.GetModules().Any(module => module.GetModuleVersionId() == FrameworkModuleVersionId);
            }
            catch (Exception exception) when (exception is BadImageFormatException or IOException)
            {
                return false;
            }
        }

        private void AnalyzeCompilation()
        {
            // Bind global using directives before collecting diagnostics from individual semantic models.
            _ = Compilation!.GetDeclarationDiagnostics();

            if (!Options.RunAnalyzers)
            {
                AnalyzerDiagnostics = [];
                return;
            }

            AnalyzerDiagnostics = Compilation
                .WithAnalyzers(NeoAnalyzers)
                .GetAnalyzerDiagnosticsAsync()
                .GetAwaiter()
                .GetResult()
                .Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Hidden)
                .OrderBy(diagnostic => diagnostic.Location.SourceTree?.FilePath ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(diagnostic => diagnostic.Location.IsInSource ? diagnostic.Location.SourceSpan.Start : -1)
                .ThenBy(diagnostic => diagnostic.Id, StringComparer.Ordinal)
                .ThenBy(diagnostic => diagnostic.GetMessage(), StringComparer.Ordinal)
                .ToImmutableArray();
        }

        public List<CompilationContext> CompileProject(string csproj, List<INamedTypeSymbol> sortedClasses, Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> classDependencies, List<INamedTypeSymbol?> allClassSymbols, string? targetContractName = null)
        {
            if (sortedClasses == null || classDependencies == null || allClassSymbols == null)
            {
                throw new InvalidOperationException("Please call PrepareProjectContracts before calling CompileProject with sortedClasses, classDependencies and allClassSymbols parameters.");
            }

            string projectPath = ResolveProjectPath(csproj);
            if (Compilation is null || PreparedProjectPath is null || !string.Equals(PreparedProjectPath, projectPath, ProjectPathComparison))
            {
                throw new InvalidOperationException($"Project '{projectPath}' is not the project currently prepared by this compilation engine. Call {nameof(PrepareProjectContracts)} for this project before calling the prepared {nameof(CompileProject)} overload.");
            }

            Contexts.Clear();
            return targetContractName == null ? CompileProjectContractsWithPrepare(sortedClasses, classDependencies, allClassSymbols) : [CompileProjectContractWithPrepare(sortedClasses, classDependencies, allClassSymbols, targetContractName)];
        }

        public (List<INamedTypeSymbol> sortedClasses, Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> classDependencies, List<INamedTypeSymbol?> allClassSymbols) PrepareProjectContracts(string csproj)
        {
            var compilation = LoadProjectCompilation(csproj, forceReload: false);
            PreparedProjectPath = null;
            var (sortedClasses, classDependencies, allClassSymbols) = DiscoverProjectContracts(compilation);

            PreparedProjectPath = ProjectPath;
            return (sortedClasses, classDependencies, allClassSymbols);
        }

        private CompilationContext CompileProjectContractWithPrepare(List<INamedTypeSymbol> sortedClasses, Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> classDependencies, List<INamedTypeSymbol?> allClassSymbols, string targetContractName)
        {
            var c = ResolveTargetContract(sortedClasses, targetContractName);
            var dependencies = classDependencies.TryGetValue(c, out var dependency) ? dependency : [];
            var classesNotInDependencies = GetClassesNotInDependencies(allClassSymbols, dependencies);
            var context = new CompilationContext(this, c, classesNotInDependencies, allowBaseName: true);
            context.Compile();
            return context;
        }

        private static INamedTypeSymbol ResolveTargetContract(List<INamedTypeSymbol> sortedClasses, string targetContractName)
        {
            var qualifiedMatch = sortedClasses.FirstOrDefault(contract =>
                string.Equals(GetContractIdentity(contract), targetContractName, StringComparison.Ordinal));
            if (qualifiedMatch != null)
                return qualifiedMatch;

            var simpleMatches = sortedClasses
                .Where(contract => string.Equals(contract.Name, targetContractName, StringComparison.Ordinal))
                .OrderBy(GetContractIdentity, StringComparer.Ordinal)
                .ToArray();

            if (simpleMatches.Length == 1)
                return simpleMatches[0];
            if (simpleMatches.Length == 0)
                throw new ArgumentException($"targetContractName '{targetContractName}' was not found");

            throw new ArgumentException(
                $"targetContractName '{targetContractName}' is ambiguous. Use one of: {string.Join(", ", simpleMatches.Select(GetContractIdentity))}");
        }

        internal static string GetContractIdentity(INamedTypeSymbol contract)
        {
            return contract.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        }

        private static List<INamedTypeSymbol> GetClassesNotInDependencies(List<INamedTypeSymbol?> allClassSymbols, List<INamedTypeSymbol> dependencies)
        {
            var dependencySet = new HashSet<INamedTypeSymbol>(dependencies, SymbolEqualityComparer.Default);
            return allClassSymbols.OfType<INamedTypeSymbol>().Where(symbol => !dependencySet.Contains(symbol)).ToList();
        }

        private List<CompilationContext> CompileProjectContractsWithPrepare(List<INamedTypeSymbol> sortedClasses, Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> classDependencies, List<INamedTypeSymbol?> allClassSymbols)
        {
            Contexts.Clear();
            bool allowBaseName = sortedClasses.Count <= 1;
            Parallel.ForEach(sortedClasses, c =>
            {
                var dependencies = classDependencies.TryGetValue(c, out var dependency) ? dependency : [];
                var classesNotInDependencies = GetClassesNotInDependencies(allClassSymbols, dependencies);
                var context = new CompilationContext(this, c, classesNotInDependencies, allowBaseName);
                context.Compile();
                // Process the target contract add this compilation context
                Contexts.TryAdd(c, context);
            });

            return Contexts.Select(p => p.Value).ToList();
        }

        private List<CompilationContext> CompileProjectContracts(Compilation compilation)
        {
            Contexts.Clear();
            var (sortedClasses, classDependencies, allClassSymbols) = DiscoverProjectContracts(compilation);

            bool allowBaseName = sortedClasses.Count <= 1;
            Parallel.ForEach(sortedClasses, c =>
            {
                var dependencies = classDependencies.TryGetValue(c, out var dependency) ? dependency : [];
                var classesNotInDependencies = GetClassesNotInDependencies(allClassSymbols, dependencies);
                var context = new CompilationContext(this, c, classesNotInDependencies, allowBaseName);
                context.Compile();
                // Process the target contract add this compilation context
                Contexts.TryAdd(c, context);
            });

            return Contexts.Select(p => p.Value).ToList();
        }

        private static (List<INamedTypeSymbol> SortedClasses,
            Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> ClassDependencies,
            List<INamedTypeSymbol?> AllClassSymbols) DiscoverProjectContracts(Compilation compilation)
        {
            var classDependencies = new Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
            var allSmartContracts = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var allClassSymbols = new List<INamedTypeSymbol?>();
            var classSymbols = new List<INamedTypeSymbol>();

            foreach (var tree in compilation.SyntaxTrees)
            {
                var semanticModel = compilation.GetSemanticModel(tree);
                foreach (var classNode in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    var classSymbol = semanticModel.GetDeclaredSymbol(classNode);
                    allClassSymbols.Add(classSymbol);
                    if (classSymbol is null)
                        continue;

                    classSymbols.Add(classSymbol);
                    if (classSymbol is { IsAbstract: false, DeclaredAccessibility: Accessibility.Public }
                        && IsDerivedFromSmartContract(classSymbol))
                    {
                        allSmartContracts.Add(classSymbol);
                        classDependencies[classSymbol] = [];
                    }
                }
            }

            foreach (var classSymbol in classSymbols)
            {
                if (!allSmartContracts.Contains(classSymbol))
                    continue;

                foreach (var member in classSymbol.GetMembers())
                {
                    var memberTypeSymbol = (member as IFieldSymbol)?.Type ?? (member as IPropertySymbol)?.Type;
                    if (memberTypeSymbol is not INamedTypeSymbol namedTypeSymbol
                        || namedTypeSymbol.IsAbstract
                        || !allSmartContracts.Contains(namedTypeSymbol)
                        || SymbolEqualityComparer.Default.Equals(classSymbol, namedTypeSymbol))
                        continue;

                    if (!classDependencies[classSymbol].Any(p => SymbolEqualityComparer.Default.Equals(p, namedTypeSymbol)))
                        classDependencies[classSymbol].Add(namedTypeSymbol);
                }
            }

            if (classDependencies.Count == 0)
                throw new NoSmartContractFoundException();

            return (TopologicalSort(classDependencies), classDependencies, allClassSymbols);
        }

        /// <summary>
        /// Sort the classes based on their topological dependencies
        /// </summary>
        /// <param name="dependencies">Contract dependencies map</param>
        /// <returns>List of sorted contracts</returns>
        /// <exception cref="InvalidOperationException"></exception>
        private static List<INamedTypeSymbol> TopologicalSort(Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> dependencies)
        {
            var sorted = new List<INamedTypeSymbol>();
            var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var visiting = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default); // for detecting cycles

            void Visit(INamedTypeSymbol classSymbol)
            {
                if (visited.Contains(classSymbol))
                {
                    return;
                }
                if (!visiting.Add(classSymbol))
                {
                    throw new InvalidOperationException("Cyclic dependency detected");
                }

                if (dependencies.TryGetValue(classSymbol, out var dependency))
                {
                    foreach (var dep in dependency)
                    {
                        Visit(dep);
                    }
                }

                visiting.Remove(classSymbol);
                visited.Add(classSymbol);
                sorted.Add(classSymbol);
            }

            foreach (var classSymbol in dependencies.Keys)
            {
                Visit(classSymbol);
            }

            return sorted;
        }

        private const string SmartContractTypeName = "SmartContract";
        private const string SmartContractNamespace = "Neo.SmartContract.Framework";

        internal static bool IsDerivedFromSmartContract(INamedTypeSymbol classSymbol)
        {
            var baseType = classSymbol.BaseType;
            while (baseType != null)
            {
                if (baseType.Name == SmartContractTypeName &&
                    baseType.ContainingNamespace?.ToString() == SmartContractNamespace)
                {
                    return true;
                }
                baseType = baseType.BaseType;
            }
            return false;
        }

        public Compilation GetCompilation(string csproj)
        {
            return GetCompilation(csproj, skipRestoreIfAssetsPresent: Options.SkipRestoreIfAssetsPresent, requireLeafProject: false, out _, out _, out _, out _)!;
        }

        private Compilation? GetCompilation(
            string csproj,
            bool skipRestoreIfAssetsPresent,
            bool requireLeafProject,
            out bool isLeafProject,
            out string assemblyName,
            out string[] evaluatedSourceFiles,
            out bool restored)
        {
            csproj = Path.GetFullPath(csproj);
            string folder = Path.GetDirectoryName(csproj)!;
            var assetsPath = Path.Combine(folder, "obj", "project.assets.json");
            var shouldSkipRestore = skipRestoreIfAssetsPresent && File.Exists(assetsPath);
            restored = !shouldSkipRestore;

            var (sourceFiles, preprocessorSymbols) = EvaluateProject(csproj, folder, restore: restored);

            if (!File.Exists(assetsPath))
            {
                throw new FileNotFoundException($"Unable to locate '{assetsPath}'. Ensure the project has been restored.");
            }

            var assets = (JObject)JToken.Parse(File.ReadAllBytes(assetsPath))!;
            var targetPackages = ((JObject)assets["targets"]![0]!).Properties;
            isLeafProject = targetPackages.Count == 0;
            if (requireLeafProject && !isLeafProject)
            {
                assemblyName = string.Empty;
                evaluatedSourceFiles = [];
                return null;
            }

            // Parse csproj

            XDocument document = XDocument.Load(csproj);

            // Extract Version information from the project file or its Directory.Build.props
            ExtractVersionInfo(document, folder);

            List<MetadataReference> references = new(CommonReferences);
            CSharpCompilationOptions compilationOptions = new(OutputKind.DynamicallyLinkedLibrary, deterministic: true, nullableContextOptions: Options.Nullable, allowUnsafe: false);
            _currentCompilationRestored = restored;
            foreach (var (name, package) in targetPackages)
            {
                MetadataReference? reference = GetReference(name, (JObject)package!, assets, folder, compilationOptions);
                if (reference is not null) references.Add(reference);
            }
            CSharpParseOptions parseOptions = Options.GetParseOptions().WithPreprocessorSymbols(
                Options.GetParseOptions().PreprocessorSymbolNames.Concat(preprocessorSymbols).Distinct(StringComparer.Ordinal));
            var syntaxTrees = sourceFiles.OrderBy(p => p).Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), options: parseOptions, path: p));
            assemblyName = assets["project"]!["restore"]!["projectName"]!.GetString();
            evaluatedSourceFiles = sourceFiles;
            return CSharpCompilation.Create(assemblyName, syntaxTrees, references, compilationOptions);
        }

        private static (string[] SourceFiles, string[] PreprocessorSymbols) EvaluateProject(string csproj, string folder, bool restore)
        {
            string requestedProjectPath = Path.GetFullPath(csproj);
            string physicalProjectPath = ResolveProjectPath(requestedProjectPath);
            if (restore && !string.Equals(physicalProjectPath, requestedProjectPath, ProjectPathComparison))
            {
                // NuGet loses project-reference edges when restore enters through a symlinked path.
                RunMsBuildEvaluation(physicalProjectPath, Path.GetDirectoryName(physicalProjectPath)!, restore: true);
                restore = false;
            }

            return RunMsBuildEvaluation(requestedProjectPath, folder, restore);
        }

        private static (string[] SourceFiles, string[] PreprocessorSymbols) RunMsBuildEvaluation(string csproj, string folder, bool restore)
        {
            string resultFile = Path.Combine(Path.GetTempPath(), $"neo-msbuild-eval-{Guid.NewGuid():N}.json");
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = folder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("msbuild");
            startInfo.ArgumentList.Add(csproj);
            startInfo.ArgumentList.Add("-nr:false");
            if (restore)
            {
                startInfo.ArgumentList.Add("-restore");
                startInfo.ArgumentList.Add("-t:GetTargetFrameworks");
            }
            startInfo.ArgumentList.Add("-nologo");
            startInfo.ArgumentList.Add("-verbosity:quiet");
            startInfo.ArgumentList.Add("-getItem:Compile");
            startInfo.ArgumentList.Add("-getProperty:DefineConstants");
            startInfo.ArgumentList.Add($"-getResultOutputFile:{resultFile}");

            try
            {
                DotnetProcessSemaphore.Wait();
                string output;
                string error;
                int exitCode;
                try
                {
                    using var process = Process.Start(startInfo);
                    ArgumentNullException.ThrowIfNull(process);
                    Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
                    Task<string> standardError = process.StandardError.ReadToEndAsync();
                    process.WaitForExit();

                    output = standardOutput.GetAwaiter().GetResult();
                    error = standardError.GetAwaiter().GetResult();
                    exitCode = process.ExitCode;
                }
                finally
                {
                    DotnetProcessSemaphore.Release();
                }

                if (exitCode != 0)
                {
                    string details = string.Join(
                        Environment.NewLine,
                        new[] { error.Trim(), output.Trim() }.Where(static text => !string.IsNullOrWhiteSpace(text)));
                    string operation = restore ? "dotnet restore" : "dotnet msbuild project evaluation";
                    throw new InvalidOperationException($"{operation} failed with exit code {exitCode} for '{csproj}': {details}");
                }

                return ParseProjectEvaluationOutput(csproj, resultFile);
            }
            finally
            {
                try
                {
                    if (File.Exists(resultFile))
                    {
                        File.Delete(resultFile);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        internal static (string[] SourceFiles, string[] PreprocessorSymbols) ParseProjectEvaluationOutput(string csproj, string resultFile)
        {
            if (!File.Exists(resultFile))
            {
                throw new InvalidOperationException($"dotnet msbuild did not write project evaluation output for '{csproj}'.");
            }

            using FileStream stream = File.OpenRead(resultFile);
            using JsonDocument evaluation = JsonDocument.Parse(stream);
            JsonElement root = evaluation.RootElement;
            if (!root.TryGetProperty("Items", out JsonElement items) ||
                !items.TryGetProperty("Compile", out JsonElement compileItems) ||
                !root.TryGetProperty("Properties", out JsonElement properties) ||
                !properties.TryGetProperty("DefineConstants", out JsonElement defineConstants))
            {
                throw new InvalidOperationException($"dotnet msbuild returned incomplete project evaluation data for '{csproj}'.");
            }

            string[] sourceFiles = compileItems.EnumerateArray()
                .Select(item => item.GetProperty("FullPath").GetString()
                    ?? throw new InvalidOperationException($"A Compile item in '{csproj}' did not have a FullPath."))
                .ToArray();
            string[] preprocessorSymbols = (defineConstants.GetString() ?? string.Empty)
                .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            return (sourceFiles, preprocessorSymbols);
        }

        private MetadataReference? GetReference(string name, JObject package, JObject assets, string folder, CSharpCompilationOptions compilationOptions)
        {
            if (!MetaReferences.TryGetValue(name, out var reference))
            {
                string assetType = assets["libraries"]![name]!["type"]!.GetString();
                switch (assetType)
                {
                    case "package":
                        string packagesPath = assets["project"]!["restore"]!["packagesPath"]!.GetString();
                        string namePath = assets["libraries"]![name]!["path"]!.GetString();
                        string[] files = ((JArray)assets["libraries"]![name]!["files"]!)
                            .Select(p => p!.GetString())
                            .Where(p => p.StartsWith("src/"))
                            .ToArray();
                        if (files.Length == 0)
                        {
                            JObject? dllFiles = (JObject?)(package["compile"] ?? package["runtime"]);
                            if (dllFiles is null) return null;
                            foreach (var (file, _) in dllFiles.Properties)
                            {
                                if (file.EndsWith("_._")) continue;
                                string path = Path.Combine(packagesPath, namePath, file);
                                if (!File.Exists(path)) continue;
                                reference = MetadataReference.CreateFromFile(path);
                                break;
                            }
                            if (reference is null) return null;
                        }
                        else
                        {
                            string assemblyName = Path.GetDirectoryName(name)!;
                            IEnumerable<SyntaxTree> st = files.OrderBy(p => p).Select(p => Path.Combine(packagesPath, namePath, p)).Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p));
                            CSharpCompilation cr = CSharpCompilation.Create(assemblyName, st, CommonReferences, compilationOptions);
                            reference = cr.ToMetadataReference();
                        }
                        break;
                    case "project":
                        string msbuildProject = assets["libraries"]![name]!["msbuildProject"]!.GetString();
                        msbuildProject = Path.GetFullPath(msbuildProject, folder);
                        reference = GetReferencedProjectMetadataReference(msbuildProject, _currentCompilationRestored);
                        break;
                    default:
                        throw new NotSupportedException($"Unsupported dependency asset type '{assetType}' for '{name}'.");
                }
                MetaReferences.Add(name, reference);
            }
            return reference;
        }

        private static bool TryGetLocalFrameworkProject(out string frameworkProject)
        {
            var searchRoots = new[]
            {
                Directory.GetCurrentDirectory(),
                AppContext.BaseDirectory,
                Path.GetDirectoryName(typeof(CompilationEngine).Assembly.Location) ?? string.Empty
            };

            foreach (var root in searchRoots.Where(r => !string.IsNullOrEmpty(r)))
            {
                var directory = new DirectoryInfo(root);
                while (directory is not null)
                {
                    var candidate = Path.Combine(directory.FullName, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
                    if (File.Exists(candidate))
                    {
                        frameworkProject = candidate;
                        return true;
                    }

                    directory = directory.Parent;
                }
            }

            frameworkProject = string.Empty;
            return false;
        }

        private MetadataReference GetReferencedProjectMetadataReference(string csproj, bool parentRestored)
        {
            if (TryGetCachedReferencedProject(csproj, requireRestoreVerified: parentRestored, out var cached))
            {
                ApplyReferencedProjectVersionIfUnset(cached.ProjectVersion, cached.ProjectVersionPrefix, cached.ProjectVersionSuffix);
                return cached.MetadataReference;
            }

            var dependencyEngine = new CompilationEngine(Options);
            Compilation compilation = dependencyEngine.GetCompilation(
                csproj,
                skipRestoreIfAssetsPresent: true,
                requireLeafProject: false,
                out bool isLeafProject,
                out string assemblyName,
                out string[] evaluatedSourceFiles,
                out bool childRestored)!;
            ApplyReferencedProjectVersionIfUnset(
                dependencyEngine.ProjectVersion,
                dependencyEngine.ProjectVersionPrefix,
                dependencyEngine.ProjectVersionSuffix);
            MetadataReference metadataReference = compilation.ToMetadataReference();

            if (!isLeafProject || !TryCacheReferencedProject(
                csproj,
                assemblyName,
                metadataReference,
                dependencyEngine.ProjectVersion,
                dependencyEngine.ProjectVersionPrefix,
                dependencyEngine.ProjectVersionSuffix,
                evaluatedSourceFiles,
                restoreVerified: parentRestored || childRestored))
            {
                ReferencedProjectCache.Remove(CreateReferencedProjectCacheKey(csproj));
            }

            return metadataReference;
        }

        private bool TryGetLeafReferencedProject(string csproj, out ResolvedReferencedProject resolvedProject)
        {
            if (TryGetCachedReferencedProject(csproj, requireRestoreVerified: !Options.SkipRestoreIfAssetsPresent, out var cachedProject))
            {
                resolvedProject = new ResolvedReferencedProject(
                    cachedProject.AssemblyName,
                    cachedProject.MetadataReference,
                    cachedProject.ProjectVersion,
                    cachedProject.ProjectVersionPrefix,
                    cachedProject.ProjectVersionSuffix);
                return true;
            }

            var dependencyEngine = new CompilationEngine(Options);
            Compilation? compilation = dependencyEngine.GetCompilation(
                csproj,
                skipRestoreIfAssetsPresent: Options.SkipRestoreIfAssetsPresent,
                requireLeafProject: true,
                out bool isLeafProject,
                out string assemblyName,
                out string[] evaluatedSourceFiles,
                out bool restored);
            if (!isLeafProject || compilation is null)
            {
                ReferencedProjectCache.Remove(CreateReferencedProjectCacheKey(csproj));
                resolvedProject = default;
                return false;
            }

            MetadataReference metadataReference = compilation.ToMetadataReference();
            if (!TryCacheReferencedProject(
                csproj,
                assemblyName,
                metadataReference,
                dependencyEngine.ProjectVersion,
                dependencyEngine.ProjectVersionPrefix,
                dependencyEngine.ProjectVersionSuffix,
                evaluatedSourceFiles,
                restoreVerified: restored))
            {
                ReferencedProjectCache.Remove(CreateReferencedProjectCacheKey(csproj));
            }

            resolvedProject = new ResolvedReferencedProject(
                assemblyName,
                metadataReference,
                dependencyEngine.ProjectVersion,
                dependencyEngine.ProjectVersionPrefix,
                dependencyEngine.ProjectVersionSuffix);
            return true;
        }

        private void ApplyReferencedProjectVersionIfUnset(string? projectVersion, string? projectVersionPrefix, string? projectVersionSuffix)
        {
            if (string.IsNullOrEmpty(ProjectVersion) &&
                string.IsNullOrEmpty(ProjectVersionPrefix) &&
                string.IsNullOrEmpty(ProjectVersionSuffix))
            {
                ProjectVersion = projectVersion;
                ProjectVersionPrefix = projectVersionPrefix;
                ProjectVersionSuffix = projectVersionSuffix;
            }
        }

        internal bool TryGetCachedReferencedProject(string csproj, out CachedReferencedProject cached)
        {
            return TryGetCachedReferencedProject(csproj, requireRestoreVerified: !Options.SkipRestoreIfAssetsPresent, out cached);
        }

        private bool TryGetCachedReferencedProject(string csproj, bool requireRestoreVerified, out CachedReferencedProject cached)
        {
            string fullProjectPath = ResolveProjectPath(csproj);
            string key = CreateReferencedProjectCacheKey(fullProjectPath);
            return ReferencedProjectCache.TryGetFresh(key, fullProjectPath, requireRestoreVerified, out cached);
        }

        private bool TryCacheReferencedProject(
            string csproj,
            string assemblyName,
            MetadataReference metadataReference,
            string? projectVersion,
            string? projectVersionPrefix,
            string? projectVersionSuffix,
            string[] evaluatedSourceFiles,
            bool restoreVerified)
        {
            string fullProjectPath = ResolveProjectPath(csproj);
            string[] physicalSourceFiles = evaluatedSourceFiles.Select(ResolveProjectPath).ToArray();
            if (!TryCollectReferencedProjectInputs(
                fullProjectPath,
                physicalSourceFiles,
                out var trackedFiles,
                out var directoryBuildFiles,
                out var projectDirectorySources,
                out var watchedSourceDirectories,
                out var environmentVariables))
            {
                return false;
            }

            var entry = new CachedReferencedProject(
                fullProjectPath,
                assemblyName,
                metadataReference,
                projectVersion,
                projectVersionPrefix,
                projectVersionSuffix,
                trackedFiles,
                directoryBuildFiles,
                projectDirectorySources,
                watchedSourceDirectories,
                environmentVariables,
                restoreVerified);

            ReferencedProjectCache.Set(CreateReferencedProjectCacheKey(fullProjectPath), entry);
            return true;
        }

        private string CreateReferencedProjectCacheKey(string csproj)
        {
            return $"{ResolveProjectPath(csproj)}\0{(int)Options.Nullable}\0{Options.Debug != CompilationOptions.DebugType.None}";
        }

        internal static bool TryCollectReferencedProjectInputs(
            string csproj,
            string[] evaluatedSourceFiles,
            out FileFingerprint[] trackedFiles,
            out string[] directoryBuildFiles,
            out FileFingerprint[] projectDirectorySources,
            out WatchedSourceDirectory[] watchedSourceDirectories,
            out EnvironmentVariableSnapshot[] environmentVariables)
        {
            trackedFiles = [];
            directoryBuildFiles = [];
            projectDirectorySources = [];
            watchedSourceDirectories = [];
            environmentVariables = [];

            Dictionary<string, string?> currentEnvironment = ReadEnvironmentVariablesCaseInsensitive();
            foreach (string uncacheableProperty in UncacheableImportProperties)
            {
                if (currentEnvironment.TryGetValue(uncacheableProperty, out string? value) && !string.IsNullOrEmpty(value))
                {
                    return false;
                }
            }

            HashSet<string> referencedProperties = new(ImplicitMsBuildEnvironmentProperties, StringComparer.OrdinalIgnoreCase);

            string folder = Path.GetDirectoryName(csproj)!;
            string projectFileName = Path.GetFileName(csproj);
            directoryBuildFiles = CollectDirectoryBuildFiles(folder);
            projectDirectorySources = CollectDirectorySources(folder, recursive: true, excludeRootBinAndObj: true);
            HashSet<string> projectSourceSet = new(projectDirectorySources.Select(f => f.Path), ProjectPathComparer);

            HashSet<string> trackedPaths = new(ProjectPathComparer);
            Dictionary<string, bool> watchedDirs = new(ProjectPathComparer);
            Queue<string> pendingXmlFiles = new();
            HashSet<string> visitedXmlFiles = new(ProjectPathComparer);

            void TrackPath(string path) => trackedPaths.Add(path);

            void EnqueueXml(string path)
            {
                TrackPath(path);
                pendingXmlFiles.Enqueue(path);
            }

            EnqueueXml(csproj);
            TrackPath(Path.Combine(folder, "obj", "project.assets.json"));
            EnqueueXml(Path.Combine(folder, "obj", $"{projectFileName}.nuget.g.props"));
            EnqueueXml(Path.Combine(folder, "obj", $"{projectFileName}.nuget.g.targets"));
            EnqueueXml($"{csproj}.user");
            foreach (string buildFile in directoryBuildFiles)
            {
                EnqueueXml(buildFile);
            }

            while (pendingXmlFiles.Count > 0)
            {
                string xmlPath = pendingXmlFiles.Dequeue();
                if (!visitedXmlFiles.Add(xmlPath) || !File.Exists(xmlPath))
                {
                    continue;
                }

                XDocument doc;
                try
                {
                    doc = XDocument.Load(xmlPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
                {
                    return false;
                }

                XElement? root = doc.Root;
                if (root is null)
                {
                    return false;
                }

                string? projectSdk = GetAttributeValueIgnoreCase(root, "Sdk");
                if (!string.IsNullOrWhiteSpace(projectSdk) &&
                    !string.Equals(projectSdk.Trim(), "Microsoft.NET.Sdk", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string xmlDir = Path.GetDirectoryName(xmlPath)!;
                foreach (XElement element in root.DescendantsAndSelf())
                {
                    foreach (XAttribute attribute in element.Attributes())
                    {
                        if (attribute.Value.Contains("$([", StringComparison.Ordinal))
                        {
                            return false;
                        }

                        CollectReferencedPropertyNames(attribute.Value, referencedProperties);
                    }

                    foreach (XText textNode in element.Nodes().OfType<XText>())
                    {
                        if (textNode.Value.Contains("$([", StringComparison.Ordinal))
                        {
                            return false;
                        }

                        CollectReferencedPropertyNames(textNode.Value, referencedProperties);
                    }

                    string? condition = GetAttributeValueIgnoreCase(element, "Condition");
                    if (!string.IsNullOrWhiteSpace(condition) && IsUncacheableCondition(condition))
                    {
                        return false;
                    }

                    string name = element.Name.LocalName;
                    if (string.Equals(name, "Sdk", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    if (string.Equals(name, "Import", StringComparison.OrdinalIgnoreCase))
                    {
                        if (GetAttributeValueIgnoreCase(element, "Sdk") is not null)
                        {
                            return false;
                        }

                        string? importProject = GetAttributeValueIgnoreCase(element, "Project");
                        if (string.IsNullOrWhiteSpace(importProject))
                        {
                            return false;
                        }

                        foreach (string spec in importProject.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            string expandedImport = ExpandStaticProjectPathTokens(spec, xmlDir);
                            if (expandedImport.IndexOfAny(['$', '@', '%', '*', '?']) >= 0)
                            {
                                return false;
                            }

                            EnqueueXml(Path.GetFullPath(expandedImport, xmlDir));
                        }
                    }
                    else if (string.Equals(name, "Compile", StringComparison.OrdinalIgnoreCase))
                    {
                        string? include = GetAttributeValueIgnoreCase(element, "Include");
                        if (!string.IsNullOrWhiteSpace(include))
                        {
                            foreach (string spec in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            {
                                if (!TryRegisterCompileIncludeSpec(spec, xmlDir, folder, TrackPath, watchedDirs))
                                {
                                    return false;
                                }
                            }
                        }
                    }
                    else if (string.Equals(name, "PropertyGroup", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (XElement prop in element.Elements())
                        {
                            if (UncacheableImportProperties.Contains(prop.Name.LocalName))
                            {
                                return false;
                            }

                            referencedProperties.Add(prop.Name.LocalName);
                        }
                    }
                }
            }

            foreach (string sourceFile in evaluatedSourceFiles)
            {
                string fullSource = Path.GetFullPath(sourceFile);
                if (!projectSourceSet.Contains(fullSource))
                {
                    TrackPath(fullSource);
                }
            }

            try
            {
                trackedFiles = trackedPaths
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .Select(GetFileFingerprint)
                    .ToArray();
                watchedSourceDirectories = watchedDirs
                    .OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => new WatchedSourceDirectory(
                        p.Key,
                        p.Value,
                        CollectDirectorySources(p.Key, p.Value, excludeRootBinAndObj: false)))
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            environmentVariables = referencedProperties
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Select(name => new EnvironmentVariableSnapshot(
                    name,
                    currentEnvironment.TryGetValue(name, out string? value) ? value : null))
                .ToArray();

            return true;
        }

        private static Dictionary<string, string?> ReadEnvironmentVariablesCaseInsensitive()
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                values[(string)entry.Key] = (string?)entry.Value;
            }

            return values;
        }

        private static void CollectReferencedPropertyNames(string text, HashSet<string> propertyNames)
        {
            int index = 0;
            while (index < text.Length)
            {
                int start = text.IndexOf("$(", index, StringComparison.Ordinal);
                if (start < 0)
                {
                    break;
                }

                int nameStart = start + 2;
                int cursor = nameStart;
                while (cursor < text.Length && IsMsBuildPropertyNameChar(text[cursor]))
                {
                    cursor++;
                }

                if (cursor > nameStart)
                {
                    propertyNames.Add(text[nameStart..cursor]);
                }

                index = cursor;
            }
        }

        private static bool IsMsBuildPropertyNameChar(char c) =>
            char.IsLetterOrDigit(c) || c == '_' || c == '-';

        private static bool IsUncacheableCondition(string condition)
        {
            for (int i = 0; i < condition.Length; i++)
            {
                if (condition[i] != '(')
                {
                    continue;
                }

                int prev = i - 1;
                while (prev >= 0 && char.IsWhiteSpace(condition[prev]))
                {
                    prev--;
                }

                if (prev >= 0 && (char.IsLetterOrDigit(condition[prev]) || condition[prev] == '_'))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? GetAttributeValueIgnoreCase(XElement element, string attributeName)
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                if (string.Equals(attribute.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase))
                {
                    return attribute.Value;
                }
            }

            return null;
        }

        private static string ExpandStaticProjectPathTokens(string value, string xmlDir)
        {
            string dirWithSep = Path.EndsInDirectorySeparator(xmlDir) ? xmlDir : xmlDir + Path.DirectorySeparatorChar;
            // MSBuild accepts Windows path separators on Unix, where Path.GetFullPath treats them as literal characters.
            return value.Replace('\\', Path.DirectorySeparatorChar)
                .Replace("$(MSBuildThisFileDirectory)", dirWithSep, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryRegisterCompileIncludeSpec(
            string rawSpec,
            string xmlDir,
            string projectDir,
            Action<string> trackPath,
            Dictionary<string, bool> watchedDirs)
        {
            string expanded = ExpandStaticProjectPathTokens(rawSpec, xmlDir);
            if (expanded.IndexOfAny(['$', '@', '%']) >= 0)
            {
                return false;
            }

            if (expanded.IndexOfAny(['*', '?']) < 0)
            {
                trackPath(Path.GetFullPath(expanded, projectDir));
                return true;
            }

            string normalized = expanded.Replace('\\', '/');
            int firstWildcard = normalized.IndexOfAny(['*', '?']);
            int lastSlashBeforeWildcard = normalized.LastIndexOf('/', firstWildcard);
            string prefixDir = lastSlashBeforeWildcard < 0 ? string.Empty : normalized[..(lastSlashBeforeWildcard + 1)];
            string wildcardPattern = lastSlashBeforeWildcard < 0 ? normalized : normalized[(lastSlashBeforeWildcard + 1)..];
            string[] patternParts = wildcardPattern.Split('/');

            bool recursive;
            if (patternParts.Length == 1 && patternParts[0].EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                recursive = false;
            }
            else if (patternParts.Length == 2 &&
                string.Equals(patternParts[0], "**", StringComparison.Ordinal) &&
                patternParts[1].EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                recursive = true;
            }
            else
            {
                return false;
            }

            string baseDir = string.IsNullOrEmpty(prefixDir) ? projectDir : Path.GetFullPath(prefixDir, projectDir);
            bool coveredByProjectDirectory =
                IsSameOrSubDirectory(baseDir, projectDir) &&
                !IsSameOrSubDirectory(baseDir, Path.Combine(projectDir, "bin")) &&
                !IsSameOrSubDirectory(baseDir, Path.Combine(projectDir, "obj"));
            if (!coveredByProjectDirectory)
            {
                watchedDirs[baseDir] = watchedDirs.TryGetValue(baseDir, out bool existingRecursive)
                    ? existingRecursive || recursive
                    : recursive;
            }

            return true;
        }

        private static bool IsSameOrSubDirectory(string candidateDir, string rootDir)
        {
            string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidateDir));
            string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
            if (string.Equals(normalizedCandidate, normalizedRoot, ProjectPathComparison))
            {
                return true;
            }

            return normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, ProjectPathComparison);
        }

        internal static bool IsReferencedProjectCacheFresh(string csproj, CachedReferencedProject cached)
        {
            csproj = ResolveProjectPath(csproj);
            string folder = Path.GetDirectoryName(csproj)!;
            if (!Directory.Exists(folder))
            {
                return false;
            }

            Dictionary<string, string?> currentEnvironment = ReadEnvironmentVariablesCaseInsensitive();
            foreach (EnvironmentVariableSnapshot expected in cached.EnvironmentVariables)
            {
                currentEnvironment.TryGetValue(expected.Name, out string? actual);
                if (!string.Equals(actual, expected.Value, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            try
            {
                foreach (FileFingerprint expected in cached.TrackedFiles)
                {
                    if (GetFileFingerprint(expected.Path) != expected)
                    {
                        return false;
                    }
                }

                string[] currentBuildFiles = CollectDirectoryBuildFiles(folder);
                if (!currentBuildFiles.SequenceEqual(cached.DirectoryBuildFiles, ProjectPathComparer))
                {
                    return false;
                }

                if (!CollectDirectorySources(folder, recursive: true, excludeRootBinAndObj: true)
                    .AsSpan()
                    .SequenceEqual(cached.ProjectDirectorySources))
                {
                    return false;
                }

                foreach (WatchedSourceDirectory watched in cached.WatchedSourceDirectories)
                {
                    if (!CollectDirectorySources(watched.DirectoryPath, watched.Recursive, excludeRootBinAndObj: false)
                        .AsSpan()
                        .SequenceEqual(watched.Sources))
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string[] CollectDirectoryBuildFiles(string folder)
        {
            List<string> files = new();
            string? current = folder;
            while (!string.IsNullOrEmpty(current))
            {
                string props = Path.Combine(current, "Directory.Build.props");
                if (File.Exists(props))
                {
                    files.Add(props);
                }
                string targets = Path.Combine(current, "Directory.Build.targets");
                if (File.Exists(targets))
                {
                    files.Add(targets);
                }
                string packagesProps = Path.Combine(current, "Directory.Packages.props");
                if (File.Exists(packagesProps))
                {
                    files.Add(packagesProps);
                }

                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, ProjectPathComparison))
                {
                    break;
                }
                current = parent;
            }

            return files.ToArray();
        }

        private static FileFingerprint[] CollectDirectorySources(string folder, bool recursive, bool excludeRootBinAndObj)
        {
            if (!Directory.Exists(folder))
            {
                return [];
            }

            List<FileFingerprint> sources = new();
            Stack<string> pendingDirs = new();
            pendingDirs.Push(folder);
            while (pendingDirs.Count > 0)
            {
                string dir = pendingDirs.Pop();
                foreach (string file in Directory.EnumerateFiles(dir, "*.cs"))
                {
                    FileFingerprint fp = GetFileFingerprint(file);
                    if (fp.Exists)
                    {
                        sources.Add(fp);
                    }
                }

                if (!recursive)
                {
                    continue;
                }

                // Microsoft.NET.Sdk's DefaultItemExcludes only skips the project-root
                // bin/ and obj/ directories, not nested directories that share those names
                // (e.g. Features/obj/Extra.cs).
                bool isProjectRoot = string.Equals(dir, folder, ProjectPathComparison);
                foreach (string subDir in Directory.EnumerateDirectories(dir))
                {
                    if (excludeRootBinAndObj && isProjectRoot)
                    {
                        string name = Path.GetFileName(subDir);
                        if (string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    pendingDirs.Push(subDir);
                }
            }

            sources.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.Ordinal));
            return sources.ToArray();
        }

        private static FileFingerprint GetFileFingerprint(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return new FileFingerprint(path, Exists: false, Length: 0, LastWriteTimeUtcTicks: 0);
            }

            string contentHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            return new FileFingerprint(path, Exists: true, info.Length, info.LastWriteTimeUtc.Ticks, contentHash);
        }

        private readonly record struct ResolvedReferencedProject(
            string AssemblyName,
            MetadataReference MetadataReference,
            string? ProjectVersion,
            string? ProjectVersionPrefix,
            string? ProjectVersionSuffix);

        internal readonly record struct FileFingerprint(
            string Path,
            bool Exists,
            long Length,
            long LastWriteTimeUtcTicks,
            string? ContentHash = null);

        internal readonly record struct WatchedSourceDirectory(
            string DirectoryPath,
            bool Recursive,
            FileFingerprint[] Sources);

        internal readonly record struct EnvironmentVariableSnapshot(
            string Name,
            string? Value);

        internal sealed record CachedReferencedProject(
            string ProjectPath,
            string AssemblyName,
            MetadataReference MetadataReference,
            string? ProjectVersion,
            string? ProjectVersionPrefix,
            string? ProjectVersionSuffix,
            FileFingerprint[] TrackedFiles,
            string[] DirectoryBuildFiles,
            FileFingerprint[] ProjectDirectorySources,
            WatchedSourceDirectory[] WatchedSourceDirectories,
            EnvironmentVariableSnapshot[] EnvironmentVariables,
            bool RestoreVerified = true);

        internal sealed class BoundedReferencedProjectCache
        {
            private readonly int _capacity;
            private readonly Lock _gate = new();
            private readonly Dictionary<string, LinkedListNode<(string Key, CachedReferencedProject Entry)>> _entries;
            private readonly LinkedList<(string Key, CachedReferencedProject Entry)> _lru = new();

            public BoundedReferencedProjectCache(int capacity)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
                _capacity = capacity;
                _entries = new Dictionary<string, LinkedListNode<(string Key, CachedReferencedProject Entry)>>(ProjectPathComparer);
            }

            public int Count
            {
                get
                {
                    lock (_gate)
                    {
                        return _entries.Count;
                    }
                }
            }

            public bool ContainsKey(string key)
            {
                lock (_gate)
                {
                    return _entries.ContainsKey(key);
                }
            }

            public bool TryGetFresh(string key, string csproj, bool requireRestoreVerified, out CachedReferencedProject cached)
            {
                CachedReferencedProject candidate;
                lock (_gate)
                {
                    if (!_entries.TryGetValue(key, out var node))
                    {
                        cached = null!;
                        return false;
                    }

                    candidate = node.Value.Entry;
                }

                if (requireRestoreVerified && !candidate.RestoreVerified)
                {
                    cached = null!;
                    return false;
                }

                if (IsReferencedProjectCacheFresh(csproj, candidate))
                {
                    lock (_gate)
                    {
                        if (_entries.TryGetValue(key, out var currentNode) && ReferenceEquals(currentNode.Value.Entry, candidate))
                        {
                            _lru.Remove(currentNode);
                            _lru.AddFirst(currentNode);
                        }
                    }

                    cached = candidate;
                    return true;
                }

                lock (_gate)
                {
                    if (_entries.TryGetValue(key, out var currentNode) && ReferenceEquals(currentNode.Value.Entry, candidate))
                    {
                        _lru.Remove(currentNode);
                        _entries.Remove(key);
                    }
                }

                cached = null!;
                return false;
            }

            public void Set(string key, CachedReferencedProject entry)
            {
                lock (_gate)
                {
                    if (_entries.TryGetValue(key, out var existing))
                    {
                        existing.Value = (key, entry);
                        _lru.Remove(existing);
                        _lru.AddFirst(existing);
                        return;
                    }

                    PruneDeletedProjectsLocked();

                    while (_entries.Count >= _capacity && _lru.Last is { } oldest)
                    {
                        _lru.RemoveLast();
                        _entries.Remove(oldest.Value.Key);
                    }

                    var node = _lru.AddFirst((key, entry));
                    _entries.Add(key, node);
                }
            }

            public void Remove(string key)
            {
                lock (_gate)
                {
                    if (_entries.Remove(key, out var node))
                    {
                        _lru.Remove(node);
                    }
                }
            }

            private void PruneDeletedProjectsLocked()
            {
                var node = _lru.Last;
                while (node is not null)
                {
                    var prev = node.Previous;
                    if (!File.Exists(node.Value.Entry.ProjectPath))
                    {
                        _lru.Remove(node);
                        _entries.Remove(node.Value.Key);
                    }

                    node = prev;
                }
            }
        }

        /// <summary>
        /// Extracts the Version information from a project file or its referenced Directory.Build.props
        /// </summary>
        /// <param name="projectDocument">The loaded project document</param>
        /// <param name="projectDirectory">The directory containing the project file</param>
        private void ExtractVersionInfo(XDocument projectDocument, string projectDirectory)
        {
            // Try to get Version information directly from the project file
            // Get the XML namespace if it exists
            XNamespace ns = projectDocument.Root?.Name.Namespace ?? string.Empty;

            // Check for Version
            ProjectVersion = projectDocument.Root?
                .Elements(ns + "PropertyGroup")
                .Elements(ns + "Version")
                .FirstOrDefault()?.Value;

            // Check for VersionPrefix
            ProjectVersionPrefix = projectDocument.Root?
                .Elements(ns + "PropertyGroup")
                .Elements(ns + "VersionPrefix")
                .FirstOrDefault()?.Value;

            // Check for VersionSuffix
            ProjectVersionSuffix = projectDocument.Root?
                .Elements(ns + "PropertyGroup")
                .Elements(ns + "VersionSuffix")
                .FirstOrDefault()?.Value;

            // If not found in the project file, try to look for Directory.Build.props
            if (string.IsNullOrEmpty(ProjectVersion) &&
                string.IsNullOrEmpty(ProjectVersionPrefix) &&
                string.IsNullOrEmpty(ProjectVersionSuffix))
            {
                string? directoryBuildPropsPath = FindDirectoryBuildProps(projectDirectory);
                if (directoryBuildPropsPath != null)
                {
                    try
                    {
                        XDocument directoryBuildProps = XDocument.Load(directoryBuildPropsPath);

                        // Get the XML namespace if it exists
                        ns = directoryBuildProps.Root?.Name.Namespace ?? string.Empty;

                        // Check for Version
                        if (string.IsNullOrEmpty(ProjectVersion))
                        {
                            ProjectVersion = directoryBuildProps.Root?
                                .Elements(ns + "PropertyGroup")
                                .Elements(ns + "Version")
                                .FirstOrDefault()?.Value;
                        }

                        // Check for VersionPrefix
                        if (string.IsNullOrEmpty(ProjectVersionPrefix))
                        {
                            ProjectVersionPrefix = directoryBuildProps.Root?
                                .Elements(ns + "PropertyGroup")
                                .Elements(ns + "VersionPrefix")
                                .FirstOrDefault()?.Value;
                        }

                        // Check for VersionSuffix
                        if (string.IsNullOrEmpty(ProjectVersionSuffix))
                        {
                            ProjectVersionSuffix = directoryBuildProps.Root?
                                .Elements(ns + "PropertyGroup")
                                .Elements(ns + "VersionSuffix")
                                .FirstOrDefault()?.Value;
                        }
                    }
                    catch
                    {
                        // Ignore errors when trying to load Directory.Build.props
                    }
                }
            }
        }

        /// <summary>
        /// Recursively searches for Directory.Build.props starting from the specified directory and moving up
        /// </summary>
        /// <param name="directory">Starting directory</param>
        /// <returns>Path to Directory.Build.props file or null if not found</returns>
        private string? FindDirectoryBuildProps(string directory)
        {
            try
            {
                // Check if Directory.Build.props exists in the current directory
                string directoryBuildPropsPath = Path.Combine(directory, "Directory.Build.props");
                if (File.Exists(directoryBuildPropsPath))
                {
                    return directoryBuildPropsPath;
                }

                // Move up one directory if possible
                string? parentDirectory = Path.GetDirectoryName(directory);
                if (parentDirectory != null && parentDirectory != directory)
                {
                    return FindDirectoryBuildProps(parentDirectory);
                }

                // Not found
                return null;
            }
            catch
            {
                // Handle any exceptions that might occur during directory traversal
                return null;
            }
        }

        /// <summary>
        /// Resolves symbolic links in a project path to the physical filesystem path.
        /// </summary>
        /// <remarks>
        /// NuGet restore can omit project references when the restore entry point and the
        /// referenced projects are reached through different aliases of the same directory
        /// (for example, /var and /private/var on macOS). Use the physical path as the restore
        /// entry and for internal identities while preserving the caller's path for source trees
        /// and diagnostics.
        /// </remarks>
        internal static string ResolveProjectPath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            string root = Path.GetPathRoot(fullPath)!;
            string current = root;
            string[] segments = fullPath[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            try
            {
                for (int i = 0; i < segments.Length; i++)
                {
                    current = Path.Combine(current, segments[i]);
                    try
                    {
                        FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                        var target = entry.ResolveLinkTarget(returnFinalTarget: true);
                        if (target is not null) current = target.FullName;
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        for (i++; i < segments.Length; i++)
                            current = Path.Combine(current, segments[i]);
                        break;
                    }
                }

                return Path.GetFullPath(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return fullPath;
            }
        }
    }
}
