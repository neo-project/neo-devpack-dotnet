extern alias scfx;

using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_CompilationEngineReuse
{
    [TestMethod]
    public void CompileProject_ReusedEngineCompilesEachProjectSources()
    {
        using var firstProject = TempContractProject.Create("FirstContract", 1);
        using var secondProject = TempContractProject.Create("SecondContract", 2);
        var engine = CreateEngine();

        var firstResult = engine.CompileProject(firstProject.ProjectFile).Single();
        var secondResult = engine.CompileProject(secondProject.ProjectFile).Single();

        Assert.AreEqual("FirstContract", firstResult.ContractName);
        Assert.AreEqual("SecondContract", secondResult.ContractName);
    }

    [TestMethod]
    public void PrepareProjectContracts_ReusedEnginePreparesEachProjectSources()
    {
        using var firstProject = TempContractProject.Create("FirstContract", 1);
        using var secondProject = TempContractProject.Create("SecondContract", 2);
        var engine = CreateEngine();

        var (firstClasses, _, _) = engine.PrepareProjectContracts(firstProject.ProjectFile);
        var (secondClasses, _, _) = engine.PrepareProjectContracts(secondProject.ProjectFile);

        CollectionAssert.AreEqual(new[] { "FirstContract" }, firstClasses.Select(p => p.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "SecondContract" }, secondClasses.Select(p => p.Name).ToArray());
    }

    [TestMethod]
    public void CompileProject_PreparedOverloadRejectsDifferentPreparedProject()
    {
        using var firstProject = TempContractProject.Create("FirstContract", 1);
        using var secondProject = TempContractProject.Create("SecondContract", 2);
        var engine = CreateEngine();

        var (firstClasses, firstDependencies, firstSymbols) = engine.PrepareProjectContracts(firstProject.ProjectFile);
        var (secondClasses, secondDependencies, secondSymbols) = engine.PrepareProjectContracts(secondProject.ProjectFile);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            engine.CompileProject(firstProject.ProjectFile, firstClasses, firstDependencies, firstSymbols));

        StringAssert.Contains(exception.Message, firstProject.ProjectFile);
        StringAssert.Contains(exception.Message, nameof(CompilationEngine.PrepareProjectContracts));

        var secondResult = engine.CompileProject(secondProject.ProjectFile, secondClasses, secondDependencies, secondSymbols).Single();
        Assert.AreEqual("SecondContract", secondResult.ContractName);
    }

    [TestMethod]
    public void CompileSources_ReusedEngineRefreshesTemporaryProject()
    {
        using var firstProject = TempContractProject.Create("FirstContract", 1);
        using var secondProject = TempContractProject.Create("SecondContract", 2);
        var engine = CreateEngine();

        var firstResult = engine.CompileSources(firstProject.SourceFile).Single();
        var secondResult = engine.CompileSources(secondProject.SourceFile).Single();

        Assert.AreEqual("FirstContract", firstResult.ContractName);
        Assert.AreEqual("SecondContract", secondResult.ContractName);
    }

    [TestMethod]
    public void CompileSources_WithEmptyReferencesCompilesInMemory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var sourceFile = Path.Combine(tempDir, "StandaloneContract.cs");
            File.WriteAllText(sourceFile, """
namespace Neo.SmartContract.Framework
{
    public abstract class SmartContract
    {
        public static void _initialize() { }
    }
}

public class StandaloneContract : Neo.SmartContract.Framework.SmartContract
{
    public static int Main() => 42;
}
""");

            var engine = new CompilationEngine(new CompilationOptions());
            var result = engine.CompileSources(new CompilationSourceReferences(), sourceFile).Single();

            Assert.IsTrue(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            Assert.AreEqual("StandaloneContract", result.ContractName);
            Assert.AreEqual("TempProject", engine.Compilation!.AssemblyName);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CompileSources_InvalidatesCachedReferencedProjectWhenSourceChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "Helper.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(libSource, "public static class Helper { public const int Value = 1; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => Helper.Value;
}
""");

            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            var references = new CompilationSourceReferences
            {
                Projects = [frameworkProject, libProject]
            };

            var engine = new CompilationEngine(new CompilationOptions());
            var first = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(first.Success, string.Join(Environment.NewLine, first.Diagnostics));

            // Modify the referenced library source and verify the cache invalidates cleanly.
            File.WriteAllText(libSource, "public static class Helper { public const int Other = 2; }");
            File.SetLastWriteTimeUtc(libSource, File.GetLastWriteTimeUtc(libSource).AddSeconds(2));

            var second = engine.CompileSources(references, contractSource).Single();
            Assert.IsFalse(second.Success);
            Assert.IsTrue(second.Diagnostics.Any(d => d.Id == "CS0117"),
                string.Join(Environment.NewLine, second.Diagnostics));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CompileSources_ValidatesArguments()
    {
        var engine = new CompilationEngine(new CompilationOptions());

        Assert.ThrowsExactly<ArgumentNullException>(() => engine.CompileSources((CompilationSourceReferences)null!, "Contract.cs"));
        Assert.ThrowsExactly<ArgumentException>(() => engine.CompileSources(new CompilationSourceReferences(), Array.Empty<string>()));
        Assert.ThrowsExactly<ArgumentException>(() => engine.CompileSources(new CompilationSourceReferences(), (string[])null!));
    }

    [TestMethod]
    public void TryCompileSourcesInMemory_HandlesEmptyPackagesAndRejectsUnsupportedReferences()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var sourceFile = Path.Combine(tempDir, "StandaloneContract.cs");
            File.WriteAllText(sourceFile, """
namespace Neo.SmartContract.Framework
{
    public abstract class SmartContract
    {
        public static void _initialize() { }
    }
}

public class StandaloneContract : Neo.SmartContract.Framework.SmartContract
{
    public static int Main() => 7;
}
""");

            var engine = new CompilationEngine(new CompilationOptions());

            Assert.IsTrue(engine.TryCompileSourcesInMemory(
                new CompilationSourceReferences { Packages = [] },
                [sourceFile],
                out var contexts));
            Assert.AreEqual("StandaloneContract", contexts.Single().ContractName);

            Assert.IsFalse(engine.TryCompileSourcesInMemory(
                new CompilationSourceReferences { Packages = [("Neo.SmartContract.Framework", "3.11.3")] },
                [sourceFile],
                out _));

            Assert.IsFalse(engine.TryCompileSourcesInMemory(
                new CompilationSourceReferences { Projects = [" "] },
                [sourceFile],
                out _));

            Assert.IsFalse(engine.TryCompileSourcesInMemory(
                new CompilationSourceReferences { Projects = [Path.Combine(tempDir, "Missing.csproj")] },
                [sourceFile],
                out _));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CompileSources_InvalidatesCachedReferencedProjectAcrossProjectChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var sharedDir = Directory.CreateDirectory(Path.Combine(tempDir, "Shared")).FullName;
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "Helper.cs");
            var externalSource = Path.Combine(sharedDir, "External.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="..\Shared\External.cs" />
  </ItemGroup>
</Project>
""");
            File.WriteAllText(libSource, "public static class Helper { public const int Base = 1; }");
            File.WriteAllText(externalSource, "public static class ExternalHelper { public const int Value = 1; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => ExternalHelper.Value;
}
""");

            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            var references = new CompilationSourceReferences
            {
                Projects = [frameworkProject, libProject, libProject]
            };

            var engine = new CompilationEngine(new CompilationOptions());

            // 1. Initial compile caches leaf project with external linked source and skips duplicate project path.
            var initial = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(initial.Success, string.Join(Environment.NewLine, initial.Diagnostics));
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            // 2. Adding a new source file inside the project directory invalidates via source count change.
            var extraSource = Path.Combine(libDir, "Extra.cs");
            File.WriteAllText(extraSource, "public static class Extra { public const int Number = 9; }");
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));
            File.Delete(extraSource);
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            // 3. Adding Directory.Build.targets invalidates via build file count change.
            var targetsFile = Path.Combine(libDir, "Directory.Build.targets");
            File.WriteAllText(targetsFile, "<Project />");
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));
            File.Delete(targetsFile);
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            // 4. Modifying the external linked file invalidates via TrackedFiles fingerprint mismatch.
            File.WriteAllText(externalSource, "public static class ExternalHelper { public const int Value = 22; }");
            File.SetLastWriteTimeUtc(externalSource, File.GetLastWriteTimeUtc(externalSource).AddSeconds(2));
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));

            // 5. Deleting a tracked file invalidates via missing file fingerprint.
            File.Delete(externalSource);
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));

            // 6. Deleting the project directory makes the cached entry stale.
            Directory.Delete(libDir, recursive: true);
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void CompileSources_FallsBackToTemporaryWorkspaceForNonLeafProject()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var wrapperDir = Directory.CreateDirectory(Path.Combine(tempDir, "Wrapper")).FullName;
        try
        {
            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            var wrapperProject = Path.Combine(wrapperDir, "Wrapper.csproj");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(wrapperProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
  </ItemGroup>
</Project>
""");
            File.WriteAllText(Path.Combine(wrapperDir, "WrapperHelper.cs"), "public static class WrapperHelper { public const int Value = 42; }");

            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class WrapperContract : SmartContract
{
    public static int Main() => WrapperHelper.Value;
}
""");

            var references = new CompilationSourceReferences
            {
                Projects = [wrapperProject]
            };

            var transientEngine = new CompilationEngine(new CompilationOptions { SkipRestoreIfAssetsPresent = false });
            var transientResult = transientEngine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(transientResult.Success, string.Join(Environment.NewLine, transientResult.Diagnostics));
            Assert.AreEqual("WrapperContract", transientResult.ContractName);

            var persistentEngine = new CompilationEngine(new CompilationOptions { SkipRestoreIfAssetsPresent = true });
            var persistentResult = persistentEngine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(persistentResult.Success, string.Join(Environment.NewLine, persistentResult.Diagnostics));
            Assert.AreEqual("WrapperContract", persistentResult.ContractName);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void Compile_ReusedEngineDiscardsPreviousSemanticDiagnostics()
    {
        using var firstProject = TempContractProject.Create("FirstContract", 1);
        using var secondProject = TempContractProject.Create("SecondContract", 2);
        var engine = CreateEngine();
        var frameworkReference = MetadataReference.CreateFromFile(
            typeof(scfx::Neo.SmartContract.Framework.SmartContract).Assembly.Location);
        MetadataReference[] references = CreateDirectReferences(frameworkReference);

        engine.Compile([firstProject.SourceFile], references, frameworkReference).Single();
        SyntaxTree firstTree = engine.Compilation!.SyntaxTrees.Single();
        CollectionAssert.Contains(CachedSyntaxTrees(engine), firstTree);

        engine.Compile([secondProject.SourceFile], references, frameworkReference).Single();
        SyntaxTree[] currentTrees = engine.Compilation!.SyntaxTrees.ToArray();
        SyntaxTree[] cachedTrees = CachedSyntaxTrees(engine);

        CollectionAssert.DoesNotContain(cachedTrees, firstTree);
        CollectionAssert.AreEquivalent(currentTrees, cachedTrees);
    }

    private static CompilationEngine CreateEngine() => new(new CompilationOptions
    {
        SkipRestoreIfAssetsPresent = true
    });

    private static MetadataReference[] CreateDirectReferences(MetadataReference frameworkReference)
    {
        string trustedAssemblies = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return trustedAssemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => !string.Equals(Path.GetFileNameWithoutExtension(path),
                CompilationEngine.FrameworkAssemblyName, StringComparison.OrdinalIgnoreCase))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .Append(frameworkReference)
            .ToArray();
    }

    private static SyntaxTree[] CachedSyntaxTrees(CompilationEngine engine)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object cache = typeof(CompilationEngine).GetField("_semanticDiagnosticsCache", flags)!
            .GetValue(engine)!;
        var keys = (IEnumerable)cache.GetType().GetProperty("Keys")!.GetValue(cache)!;
        return keys.Cast<SyntaxTree>().ToArray();
    }

    private sealed class TempContractProject : IDisposable
    {
        private readonly string _projectDirectory;

        public string ProjectFile { get; }
        public string SourceFile { get; }

        private TempContractProject(string projectDirectory, string projectFile, string sourceFile)
        {
            _projectDirectory = projectDirectory;
            ProjectFile = projectFile;
            SourceFile = sourceFile;
        }

        public static TempContractProject Create(string contractName, int returnValue)
        {
            var projectDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(projectDirectory);
            var projectFile = Path.Combine(projectDirectory, "ContractProject.csproj");
            var sourceFile = Path.Combine(projectDirectory, $"{contractName}.cs");
            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");

            File.WriteAllText(projectFile, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
  </ItemGroup>
</Project>
""");
            File.WriteAllText(sourceFile, $$"""
using Neo.SmartContract.Framework;

public class {{contractName}} : SmartContract
{
    public static int Main() => {{returnValue}};
}
""");

            return new TempContractProject(projectDirectory, projectFile, sourceFile);
        }

        public void Dispose()
        {
            Directory.Delete(_projectDirectory, recursive: true);
        }
    }
}
