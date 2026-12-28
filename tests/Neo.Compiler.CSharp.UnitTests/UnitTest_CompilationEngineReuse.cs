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
    public void Resolve_FollowsSymlinkedDirectoriesInProjectPath()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("Creating symbolic links on Windows requires privileges that the test host may not have.");

        string tempDir = CompilationEngine.ResolveProjectPath(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        string realProjectDir = Directory.CreateDirectory(Path.Combine(tempDir, "Real", "Project")).FullName;
        string linkDir = Path.Combine(tempDir, "Link");
        string projectFile = Path.Combine(realProjectDir, "Project.csproj");
        try
        {
            Directory.CreateSymbolicLink(linkDir, Path.Combine(tempDir, "Real"));
            File.WriteAllText(projectFile, "<Project />");

            string resolved = CompilationEngine.ResolveProjectPath(Path.Combine(linkDir, "Project", "Project.csproj"));
            Assert.AreEqual(projectFile, resolved);

            string missingProject = Path.Combine(linkDir, "Missing", "Project.csproj");
            string resolvedMissing = CompilationEngine.ResolveProjectPath(missingProject);
            Assert.AreEqual(Path.Combine(tempDir, "Real", "Missing", "Project.csproj"), resolvedMissing);
            Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(resolvedMissing)));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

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
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out var cachedEntry));

            // 2. Adding a new source file inside the project directory invalidates via source count change.
            var extraSource = Path.Combine(libDir, "Extra.cs");
            File.WriteAllText(extraSource, "public static class Extra { public const int Number = 9; }");
            Assert.IsFalse(CompilationEngine.IsReferencedProjectCacheFresh(libProject, cachedEntry));
            File.Delete(extraSource);
            Assert.IsTrue(CompilationEngine.IsReferencedProjectCacheFresh(libProject, cachedEntry));

            // 3. Adding Directory.Build.targets invalidates via build file list change.
            var targetsFile = Path.Combine(libDir, "Directory.Build.targets");
            File.WriteAllText(targetsFile, "<Project />");
            Assert.IsFalse(CompilationEngine.IsReferencedProjectCacheFresh(libProject, cachedEntry));
            File.Delete(targetsFile);
            Assert.IsTrue(CompilationEngine.IsReferencedProjectCacheFresh(libProject, cachedEntry));

            // 4. Modifying the external linked file invalidates via TrackedFiles fingerprint mismatch.
            File.WriteAllText(externalSource, "public static class ExternalHelper { public const int Value = 22; }");
            File.SetLastWriteTimeUtc(externalSource, File.GetLastWriteTimeUtc(externalSource).AddSeconds(2));
            Assert.IsFalse(CompilationEngine.IsReferencedProjectCacheFresh(libProject, cachedEntry));

            // 5. Deleting a tracked file invalidates via missing file fingerprint.
            File.Delete(externalSource);
            Assert.IsFalse(CompilationEngine.IsReferencedProjectCacheFresh(libProject, cachedEntry));

            // 6. Deleting the project directory makes the cached entry stale and evicts it on lookup.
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
    public void CompileSources_HonorsRestoreOptionWhenLeafProjectAddsDependencyWithoutDeletingObj()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var depDir = Directory.CreateDirectory(Path.Combine(tempDir, "Dep")).FullName;
        var freshProjectDir = Directory.CreateDirectory(Path.Combine(tempDir, "Fresh")).FullName;
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "Helper.cs");
            var depProject = Path.Combine(depDir, "Dep.csproj");
            var depSource = Path.Combine(depDir, "DepHelper.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(depProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(depSource, "public static class DepHelper { public const int Value = 42; }");

            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(libSource, "public static class Helper { public static int GetValue() => 1; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => Helper.GetValue();
}
""");

            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            var references = new CompilationSourceReferences
            {
                Projects = [frameworkProject, libProject]
            };

            var engine = new CompilationEngine(new CompilationOptions { SkipRestoreIfAssetsPresent = false });
            var first = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(first.Success, string.Join(Environment.NewLine, first.Diagnostics));
            Assert.IsTrue(File.Exists(Path.Combine(libDir, "obj", "project.assets.json")));
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            // Add a ProjectReference to the previously-leaf library WITHOUT deleting obj/.
            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\Dep\Dep.csproj" />
  </ItemGroup>
</Project>
""");
            File.WriteAllText(libSource, "public static class Helper { public static int GetValue() => DepHelper.Value; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => Helper.GetValue() + DepHelper.Value;
}
""");

            var skipping = new CompilationEngine(new CompilationOptions { SkipRestoreIfAssetsPresent = true });
            var skipped = skipping.CompileSources(references, contractSource).Single();
            Assert.IsFalse(skipped.Success);
            Assert.IsTrue(skipping.TryGetCachedReferencedProject(libProject, out var unverifiedEntry));
            Assert.IsFalse(unverifiedEntry.RestoreVerified);
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));

            var second = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));

            // Compare against a fresh project compilation.
            // The standalone project must spell its absolute reference the same way the SDK restores it.
            var freshProject = Path.Combine(freshProjectDir, "Fresh.csproj");
            File.WriteAllText(freshProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
    <ProjectReference Include="{{CompilationEngine.ResolveProjectPath(libProject)}}" />
    <Compile Include="{{contractSource}}" />
  </ItemGroup>
</Project>
""");
            var fresh = new CompilationEngine(new CompilationOptions()).CompileProject(freshProject).Single();
            Assert.IsTrue(fresh.Success, string.Join(Environment.NewLine, fresh.Diagnostics));
            CollectionAssert.AreEqual(
                ((ReadOnlyMemory<byte>)fresh.CreateExecutable().Script).ToArray(),
                ((ReadOnlyMemory<byte>)second.CreateExecutable().Script).ToArray());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("Switch.props")]
    [DataRow(@".\Switch.props")]
    [DataRow("Base.props;Switch.props")]
    [DataRow("Switch.props;Base.props")]
    public void CompileSources_InvalidatesCachedReferencedProjectWhenImportedPropsChanges(string imports)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var freshProjectDir = Directory.CreateDirectory(Path.Combine(tempDir, "Fresh")).FullName;
        try
        {
            File.WriteAllText(Path.Combine(libDir, "Base.props"), "<Project />");
            var switchProps = Path.Combine(libDir, "Switch.props");
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "Helper.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(switchProps, """
<Project>
  <PropertyGroup>
    <DefineConstants>$(DefineConstants);ONE</DefineConstants>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(libProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="{{imports}}" />
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(libSource, """
public static class Helper
{
#if ONE
    public const int Value = 1;
#elif TWO
    public const int Value = 2;
#else
    public const int Value = 0;
#endif
}
""");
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
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            // Change DefineConstants from ONE to TWO in imported Switch.props (same length, same timestamp preserved).
            DateTime originalWriteTime = File.GetLastWriteTimeUtc(switchProps);
            File.WriteAllText(switchProps, """
<Project>
  <PropertyGroup>
    <DefineConstants>$(DefineConstants);TWO</DefineConstants>
  </PropertyGroup>
</Project>
""");
            File.SetLastWriteTimeUtc(switchProps, originalWriteTime);

            var second = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));

            // A different project path keeps the control build out of the shared cache.
            var freshLibDir = Directory.CreateDirectory(Path.Combine(freshProjectDir, "Lib")).FullName;
            foreach (var file in Directory.EnumerateFiles(libDir))
                File.Copy(file, Path.Combine(freshLibDir, Path.GetFileName(file)));
            var freshLibProject = Path.Combine(freshLibDir, "Lib.csproj");
            var freshProject = Path.Combine(freshProjectDir, "Fresh.csproj");
            File.WriteAllText(freshProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
    <ProjectReference Include="{{freshLibProject}}" />
    <Compile Include="{{contractSource}}" />
  </ItemGroup>
</Project>
""");
            var fresh = new CompilationEngine(new CompilationOptions()).CompileProject(freshProject).Single();
            Assert.IsTrue(fresh.Success, string.Join(Environment.NewLine, fresh.Diagnostics));

            byte[] firstScript = ((ReadOnlyMemory<byte>)first.CreateExecutable().Script).ToArray();
            byte[] secondScript = ((ReadOnlyMemory<byte>)second.CreateExecutable().Script).ToArray();
            byte[] freshScript = ((ReadOnlyMemory<byte>)fresh.CreateExecutable().Script).ToArray();
            CollectionAssert.AreNotEqual(firstScript, secondScript);
            CollectionAssert.AreEqual(freshScript, secondScript);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CompileSources_InvalidatesCachedReferencedProjectWhenExternalCompileGlobAddsFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var sharedDir = Directory.CreateDirectory(Path.Combine(tempDir, "Shared")).FullName;
        var nestedDir = Directory.CreateDirectory(Path.Combine(sharedDir, "Nested")).FullName;
        var freshProjectDir = Directory.CreateDirectory(Path.Combine(tempDir, "Fresh")).FullName;
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(Path.Combine(sharedDir, "One.cs"), "public static class One { public const int Value = 10; }");
            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="../Shared/*.cs" />
    <Compile Include="../Shared/Nested/**/*.cs" />
  </ItemGroup>
</Project>
""");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => One.Value;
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
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            // Add Extra.cs under ../Shared/ and a nested file under ../Shared/Nested/Sub/.
            File.WriteAllText(Path.Combine(sharedDir, "Extra.cs"), "public static class Extra { public const int Value = 32; }");
            var subDir = Directory.CreateDirectory(Path.Combine(nestedDir, "Sub")).FullName;
            File.WriteAllText(Path.Combine(subDir, "Deep.cs"), "public static class Deep { public const int Value = 5; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => One.Value + Extra.Value + Deep.Value;
}
""");

            var second = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));

            var freshProject = Path.Combine(freshProjectDir, "Fresh.csproj");
            File.WriteAllText(freshProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
    <ProjectReference Include="{{libProject}}" />
    <Compile Include="{{contractSource}}" />
  </ItemGroup>
</Project>
""");
            var fresh = new CompilationEngine(new CompilationOptions()).CompileProject(freshProject).Single();
            Assert.IsTrue(fresh.Success, string.Join(Environment.NewLine, fresh.Diagnostics));
            CollectionAssert.AreEqual(
                ((ReadOnlyMemory<byte>)fresh.CreateExecutable().Script).ToArray(),
                ((ReadOnlyMemory<byte>)second.CreateExecutable().Script).ToArray());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void TryCollectReferencedProjectInputs_SkipsCachingForUnvalidatableProjects()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        try
        {
            var projectFile = Path.Combine(libDir, "Lib.csproj");
            string[] uncacheableProjects =
            [
                """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><Sdk Name="Custom.Sdk" /></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><Import Sdk="Custom.Sdk" Project="Sdk.props" /></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><Import Project="" /></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><Import Project="$(DynamicProps)" /></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><Import Project="*.props" /></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="$(SharedDir)/*.cs" /></ItemGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="../*/*.cs" /></ItemGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="../Shared/*.txt" /></ItemGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><DirectoryBuildPropsPath>Custom.props</DirectoryBuildPropsPath></PropertyGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><DirectoryPackagesPropsPath>Custom.props</DirectoryPackagesPropsPath></PropertyGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><DefineConstants Condition="Exists('enable.txt')">ENABLED</DefineConstants></PropertyGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><DefineConstants Condition="Exists ('enable.txt')">ENABLED</DefineConstants></PropertyGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><DefineConstants Condition="$([System.IO.File]::Exists('enable.txt'))">ENABLED</DefineConstants></PropertyGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><DefineConstants Condition="HasTrailingSlash('$(Dir)')">ENABLED</DefineConstants></PropertyGroup></Project>""",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><DefineConstants>$([System.IO.File]::ReadAllText('flag.txt'))</DefineConstants></PropertyGroup></Project>""",
                """<Project><broken""",
            ];

            foreach (string xml in uncacheableProjects)
            {
                File.WriteAllText(projectFile, xml);
                bool cacheable = CompilationEngine.TryCollectReferencedProjectInputs(
                    projectFile,
                    [],
                    out _,
                    out _,
                    out _,
                    out _,
                    out _);
                Assert.IsFalse(cacheable, $"Expected uncacheable for: {xml}");
            }

            // Static $(MSBuildThisFileDirectory) import and simple property Condition are cacheable and track the imported file.
            var propsFile = Path.Combine(libDir, "Static.props");
            File.WriteAllText(propsFile, "<Project />");
            File.WriteAllText(projectFile, """
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="$(MSBuildThisFileDirectory)Static.props" />
  <PropertyGroup Condition="'$(Configuration)' == 'Release'">
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Sub/*.cs" />
    <Compile Include="../Shared/Single.cs" />
  </ItemGroup>
</Project>
""");

            Assert.IsTrue(CompilationEngine.TryCollectReferencedProjectInputs(
                projectFile,
                [],
                out var trackedFiles,
                out _,
                out _,
                out _,
                out var environmentVariables));
            Assert.IsTrue(trackedFiles.Any(f => string.Equals(f.Path, propsFile, StringComparison.OrdinalIgnoreCase) && f.Exists && f.ContentHash is not null));
            Assert.IsTrue(environmentVariables.Any(e => string.Equals(e.Name, "Configuration", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(environmentVariables.Any(e => string.Equals(e.Name, "DefineConstants", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(environmentVariables.Any(e => string.Equals(e.Name, "ImportDirectoryPackagesProps", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(environmentVariables.Any(e => string.Equals(e.Name, "DirectoryPackagesPropsPath", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(environmentVariables.Any(e => string.Equals(e.Name, "ManagePackageVersionsCentrally", StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CompileSources_SkipsCacheForDynamicCompileIncludeAndReevaluates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var sharedDir = Directory.CreateDirectory(Path.Combine(tempDir, "Shared")).FullName;
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var contractSource = Path.Combine(tempDir, "Contract.cs");
            File.WriteAllText(Path.Combine(sharedDir, "One.cs"), "public static class One { public const int Value = 1; }");
            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <SharedDir>..\Shared</SharedDir>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$(SharedDir)\*.cs" />
  </ItemGroup>
</Project>
""");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => One.Value;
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
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));

            File.WriteAllText(Path.Combine(sharedDir, "Extra.cs"), "public static class Extra { public const int Value = 2; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => One.Value + Extra.Value;
}
""");

            var second = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));
            Assert.IsFalse(engine.TryGetCachedReferencedProject(libProject, out _));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CompileSources_InvalidatesCachedReferencedProjectWhenImportedPropsGlobAddsFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var propsDir = Directory.CreateDirectory(Path.Combine(libDir, "build")).FullName;
        var sharedDir = Directory.CreateDirectory(Path.Combine(tempDir, "Shared")).FullName;
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var propsFile = Path.Combine(propsDir, "config.props");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(propsFile, """<Project><ItemGroup><Compile Include="../Shared/*.cs" /></ItemGroup></Project>""");
            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="build/config.props" />
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(Path.Combine(sharedDir, "One.cs"), "public static class One { public const int Value = 1; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => One.Value;
}
""");

            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            var references = new CompilationSourceReferences
            {
                Projects = [frameworkProject, libProject]
            };

            var engine = new CompilationEngine(new CompilationOptions { SkipRestoreIfAssetsPresent = false });
            var first = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(first.Success, string.Join(Environment.NewLine, first.Diagnostics));
            Assert.IsTrue(engine.TryGetCachedReferencedProject(frameworkProject, out _));
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            File.WriteAllText(Path.Combine(sharedDir, "Extra.cs"), "public static class Extra { public const int Value = 2; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => Extra.Value;
}
""");

            var second = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));

            var fresh = new CompilationEngine(new CompilationOptions()).GetCompilation(libProject);
            Assert.AreEqual(2, fresh.GetTypeByMetadataName("Extra")!.GetMembers("Value").OfType<IFieldSymbol>().Single().ConstantValue);
            Assert.AreEqual(2, engine.Compilation!.GetTypeByMetadataName("Extra")!.GetMembers("Value").OfType<IFieldSymbol>().Single().ConstantValue);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CompileSources_InvalidatesCachedReferencedProjectOnSameLengthPreservedTimestampSourceEdit()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "Helper.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");

            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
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

            var engine = new CompilationEngine(new CompilationOptions { SkipRestoreIfAssetsPresent = false });
            var first = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(first.Success, string.Join(Environment.NewLine, first.Diagnostics));
            Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));

            DateTime originalWriteTime = File.GetLastWriteTimeUtc(libSource);
            File.WriteAllText(libSource, File.ReadAllText(libSource).Replace("Value = 1;", "Value = 2;"));
            File.SetLastWriteTimeUtc(libSource, originalWriteTime);

            var second = engine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));
            Assert.AreEqual(2, engine.Compilation!.GetTypeByMetadataName("Helper")!.GetMembers("Value").OfType<IFieldSymbol>().Single().ConstantValue);
            CollectionAssert.AreNotEqual(
                ((ReadOnlyMemory<byte>)first.CreateExecutable().Script).ToArray(),
                ((ReadOnlyMemory<byte>)second.CreateExecutable().Script).ToArray());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("ImportGlob")]
    [DataRow("Switch")]
    [DataRow("SourceStamp")]
    public void CompileSources_ReevaluatesConditionalAndImportedProjectsAccurately(string variant)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var sharedDir = Directory.CreateDirectory(Path.Combine(tempDir, "Shared")).FullName;
        var propsDir = Directory.CreateDirectory(Path.Combine(libDir, "build")).FullName;
        try
        {
            var proj = Path.Combine(libDir, "Lib.csproj");
            var contract = Path.Combine(tempDir, "Contract.cs");
            var src = Path.Combine(libDir, "Helper.cs");
            var props = Path.Combine(propsDir, "config.props");

            File.WriteAllText(props, """<Project><ItemGroup><Compile Include="../Shared/*.cs" /></ItemGroup></Project>""");
            File.WriteAllText(proj, """
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="build/config.props" />
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <DefineConstants Condition="Exists('enable.txt')">$(DefineConstants);ENABLED</DefineConstants>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(src, """
public static class Helper
{
#if ENABLED
    public const int Value = 3;
#else
    public const int Value = 1;
#endif
}
""");
            File.WriteAllText(Path.Combine(sharedDir, "One.cs"), "public class One { }");
            string entry = "using Neo.SmartContract.Framework; public class Contract : SmartContract { public static int Main() => Helper.Value; }";
            File.WriteAllText(contract, entry);

            var framework = Path.Combine(Syntax.SyntaxProbeLoader.GetRepositoryRoot(), "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            var references = new CompilationSourceReferences { Projects = [framework, proj] };
            var engine = new CompilationEngine(new CompilationOptions { SkipRestoreIfAssetsPresent = false });
            var first = engine.CompileSources(references, contract).Single();
            Assert.IsTrue(first.Success, string.Join(Environment.NewLine, first.Diagnostics));
            Assert.IsTrue(engine.TryGetCachedReferencedProject(framework, out _));
            Assert.IsFalse(engine.TryGetCachedReferencedProject(proj, out _));

            if (variant == "ImportGlob")
            {
                File.WriteAllText(Path.Combine(sharedDir, "Extra.cs"), "public class Extra { public const int Value = 2; }");
                File.WriteAllText(contract, entry.Replace("Helper.Value", "Extra.Value"));
            }
            else if (variant == "Switch")
            {
                File.WriteAllText(Path.Combine(libDir, "enable.txt"), "");
            }
            else
            {
                var timestamp = File.GetLastWriteTimeUtc(src);
                File.WriteAllText(src, File.ReadAllText(src).Replace("Value = 1;", "Value = 2;"));
                File.SetLastWriteTimeUtc(src, timestamp);
            }

            var second = engine.CompileSources(references, contract).Single();
            var current = new CompilationEngine(new CompilationOptions()).GetCompilation(proj);
            object? GetValue(Compilation c) => c.GetTypeByMetadataName(variant == "ImportGlob" ? "Extra" : "Helper")?.GetMembers("Value").OfType<IFieldSymbol>().Single().ConstantValue;

            File.AppendAllText(proj, Environment.NewLine);
            var third = engine.CompileSources(references, contract).Single();

            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));
            Assert.AreEqual(GetValue(current), GetValue(engine.Compilation!));
            CollectionAssert.AreEqual(
                ((ReadOnlyMemory<byte>)third.CreateExecutable().Script).ToArray(),
                ((ReadOnlyMemory<byte>)second.CreateExecutable().Script).ToArray());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void CompileSources_InvalidatesCachedReferencedProjectWhenEnvironmentPropertyChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var freshDir = Directory.CreateDirectory(Path.Combine(tempDir, "Fresh")).FullName;
        string? originalVariant = Environment.GetEnvironmentVariable("NeoBuildVariant");
        string? originalDefineConstants = Environment.GetEnvironmentVariable("DefineConstants");
        string? originalDirectoryBuildPropsPath = Environment.GetEnvironmentVariable("DirectoryBuildPropsPath");
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "Helper.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");
            var freshProject = Path.Combine(freshDir, "Fresh.csproj");

            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <DefineConstants Condition="'$(NeoBuildVariant)' == 'Modern'">$(DefineConstants);MODERN</DefineConstants>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(libSource, """
public static class Helper
{
#if MODERN
    public const int Value = 2;
#elif EXTRA_ENV
    public const int Value = 3;
#else
    public const int Value = 1;
#endif
}
""");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => Helper.Value;
}
""");

            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            File.WriteAllText(freshProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
    <ProjectReference Include="{{libProject}}" />
    <Compile Include="{{contractSource}}" />
  </ItemGroup>
</Project>
""");

            var references = new CompilationSourceReferences
            {
                Projects = [frameworkProject, libProject]
            };
            var options = new CompilationOptions { SkipRestoreIfAssetsPresent = false };

            byte[] CompileWithNewEngine()
            {
                var engine = new CompilationEngine(options);
                var result = engine.CompileSources(references, contractSource).Single();
                Assert.IsTrue(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
                Assert.IsTrue(engine.TryGetCachedReferencedProject(frameworkProject, out _));
                Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));
                return ((ReadOnlyMemory<byte>)result.CreateExecutable().Script).ToArray();
            }

            byte[] CompileFreshProject()
            {
                var fresh = new CompilationEngine(options).CompileProject(freshProject).Single();
                Assert.IsTrue(fresh.Success, string.Join(Environment.NewLine, fresh.Diagnostics));
                return ((ReadOnlyMemory<byte>)fresh.CreateExecutable().Script).ToArray();
            }

            Environment.SetEnvironmentVariable("DefineConstants", null);
            Environment.SetEnvironmentVariable("NeoBuildVariant", "Classic");
            byte[] classicScript = CompileWithNewEngine();

            // Switching to Modern must invalidate the cached leaf project and match a fresh build.
            Environment.SetEnvironmentVariable("NeoBuildVariant", "Modern");
            byte[] modernScript = CompileWithNewEngine();
            byte[] freshModernScript = CompileFreshProject();
            CollectionAssert.AreNotEqual(classicScript, modernScript);
            CollectionAssert.AreEqual(freshModernScript, modernScript);

            // Re-compiling with the same environment keeps the cache entry warm and produces identical output.
            var checkEngine = new CompilationEngine(options);
            Assert.IsTrue(checkEngine.TryGetCachedReferencedProject(libProject, out var modernCached));
            byte[] modernCachedScript = CompileWithNewEngine();
            CollectionAssert.AreEqual(modernScript, modernCachedScript);
            Assert.IsTrue(checkEngine.TryGetCachedReferencedProject(libProject, out var modernCachedAfter));
            Assert.AreSame(modernCached, modernCachedAfter);

            // Unsetting NeoBuildVariant must invalidate the cached entry and revert to Classic output.
            Environment.SetEnvironmentVariable("NeoBuildVariant", null);
            byte[] unsetScript = CompileWithNewEngine();
            CollectionAssert.AreEqual(classicScript, unsetScript);

            // Changing an implicit MSBuild environment property (DefineConstants) also invalidates the cache.
            Environment.SetEnvironmentVariable("DefineConstants", "EXTRA_ENV");
            byte[] extraScript = CompileWithNewEngine();
            byte[] freshExtraScript = CompileFreshProject();
            CollectionAssert.AreNotEqual(classicScript, extraScript);
            CollectionAssert.AreNotEqual(modernScript, extraScript);
            CollectionAssert.AreEqual(freshExtraScript, extraScript);

            // Setting an uncacheable import override via environment skips caching.
            Environment.SetEnvironmentVariable("DirectoryBuildPropsPath", Path.Combine(tempDir, "Custom.props"));
            Assert.IsFalse(CompilationEngine.TryCollectReferencedProjectInputs(
                libProject,
                [],
                out _,
                out _,
                out _,
                out _,
                out _));
        }
        finally
        {
            Environment.SetEnvironmentVariable("NeoBuildVariant", originalVariant);
            Environment.SetEnvironmentVariable("DefineConstants", originalDefineConstants);
            Environment.SetEnvironmentVariable("DirectoryBuildPropsPath", originalDirectoryBuildPropsPath);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void CompileSources_InvalidatesCachedReferencedProjectWhenDirectoryPackagesPropsChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var nestedDir = Directory.CreateDirectory(Path.Combine(tempDir, "Nested")).FullName;
        var libDir = Directory.CreateDirectory(Path.Combine(nestedDir, "Lib")).FullName;
        var freshDir = Directory.CreateDirectory(Path.Combine(tempDir, "Fresh")).FullName;
        string? originalVariant = Environment.GetEnvironmentVariable("NeoBuildVariant");
        string? originalDirectoryPackagesPropsPath = Environment.GetEnvironmentVariable("DirectoryPackagesPropsPath");
        try
        {
            Environment.SetEnvironmentVariable("NeoBuildVariant", null);
            Environment.SetEnvironmentVariable("DirectoryPackagesPropsPath", null);

            var rootPackagesProps = Path.Combine(tempDir, "Directory.Packages.props");
            var nestedPackagesProps = Path.Combine(nestedDir, "Directory.Packages.props");
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "Helper.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");
            var freshProject = Path.Combine(freshDir, "Fresh.csproj");

            static string BuildPackagesProps(string variant) => $$"""
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
    <NeoBuildVariant>{{variant}}</NeoBuildVariant>
  </PropertyGroup>
</Project>
""";

            File.WriteAllText(rootPackagesProps, BuildPackagesProps("Classic"));
            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <DefineConstants Condition="'$(NeoBuildVariant)' == 'Modern'">$(DefineConstants);MODERN</DefineConstants>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(libSource, """
public static class Helper
{
#if MODERN
    public const int Value = 1240;
#else
    public const int Value = 1140;
#endif
}
""");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => Helper.Value;
}
""");

            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            File.WriteAllText(freshProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
    <ProjectReference Include="{{libProject}}" />
    <Compile Include="{{contractSource}}" />
  </ItemGroup>
</Project>
""");

            var references = new CompilationSourceReferences
            {
                Projects = [frameworkProject, libProject]
            };
            var options = new CompilationOptions { SkipRestoreIfAssetsPresent = false };

            (byte[] Script, int Value, CompilationEngine.CachedReferencedProject FrameworkCache) CompileAndVerify()
            {
                var engine = new CompilationEngine(options);
                var result = engine.CompileSources(references, contractSource).Single();
                Assert.IsTrue(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
                Assert.IsTrue(engine.TryGetCachedReferencedProject(frameworkProject, out var frameworkCache));
                Assert.IsTrue(engine.TryGetCachedReferencedProject(libProject, out _));
                int value = (int)engine.Compilation!.GetTypeByMetadataName("Helper")!
                    .GetMembers("Value").OfType<IFieldSymbol>().Single().ConstantValue!;
                return (((ReadOnlyMemory<byte>)result.CreateExecutable().Script).ToArray(), value, frameworkCache);
            }

            byte[] CompileFresh()
            {
                var fresh = new CompilationEngine(options).CompileProject(freshProject).Single();
                Assert.IsTrue(fresh.Success, string.Join(Environment.NewLine, fresh.Diagnostics));
                return ((ReadOnlyMemory<byte>)fresh.CreateExecutable().Script).ToArray();
            }

            // 1. Initial compilation with Classic in root Directory.Packages.props -> 1140.
            var (classicScript, classicValue, frameworkCacheBefore) = CompileAndVerify();
            Assert.AreEqual(1140, classicValue);
            CollectionAssert.AreEqual(CompileFresh(), classicScript);

            // 2. Editing root Directory.Packages.props (Classic -> Modern) invalidates cache -> 1240.
            File.WriteAllText(rootPackagesProps, BuildPackagesProps("Modern"));
            var (modernScript, modernValue, frameworkCacheAfterEdit) = CompileAndVerify();
            Assert.AreEqual(1240, modernValue);
            CollectionAssert.AreNotEqual(classicScript, modernScript);
            CollectionAssert.AreEqual(CompileFresh(), modernScript);
            Assert.AreSame(frameworkCacheBefore, frameworkCacheAfterEdit);

            // 3. Adding a closer Directory.Packages.props in the intermediate directory invalidates cache -> 1140.
            File.WriteAllText(nestedPackagesProps, BuildPackagesProps("Classic"));
            var (shadowedScript, shadowedValue, frameworkCacheAfterAdd) = CompileAndVerify();
            Assert.AreEqual(1140, shadowedValue);
            CollectionAssert.AreEqual(classicScript, shadowedScript);
            CollectionAssert.AreEqual(CompileFresh(), shadowedScript);
            Assert.AreSame(frameworkCacheBefore, frameworkCacheAfterAdd);

            // 4. Deleting the closer Directory.Packages.props invalidates cache -> 1240.
            File.Delete(nestedPackagesProps);
            var (restoredModernScript, restoredModernValue, frameworkCacheAfterDeleteNested) = CompileAndVerify();
            Assert.AreEqual(1240, restoredModernValue);
            CollectionAssert.AreEqual(modernScript, restoredModernScript);
            CollectionAssert.AreEqual(CompileFresh(), restoredModernScript);
            Assert.AreSame(frameworkCacheBefore, frameworkCacheAfterDeleteNested);

            // 5. Deleting root Directory.Packages.props invalidates cache -> 1140.
            File.Delete(rootPackagesProps);
            var (deletedScript, deletedValue, frameworkCacheAfterDeleteRoot) = CompileAndVerify();
            Assert.AreEqual(1140, deletedValue);
            CollectionAssert.AreEqual(classicScript, deletedScript);
            CollectionAssert.AreEqual(CompileFresh(), deletedScript);
            Assert.AreSame(frameworkCacheBefore, frameworkCacheAfterDeleteRoot);

            // 6. Setting DirectoryPackagesPropsPath via environment skips caching.
            Environment.SetEnvironmentVariable("DirectoryPackagesPropsPath", Path.Combine(tempDir, "Custom.Packages.props"));
            Assert.IsFalse(CompilationEngine.TryCollectReferencedProjectInputs(
                libProject,
                [],
                out _,
                out _,
                out _,
                out _,
                out _));
        }
        finally
        {
            Environment.SetEnvironmentVariable("NeoBuildVariant", originalVariant);
            Environment.SetEnvironmentVariable("DirectoryPackagesPropsPath", originalDirectoryPackagesPropsPath);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void BoundedReferencedProjectCache_EvictsDeletedProjectsAndEnforcesCapacity()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CompilationEngine.BoundedReferencedProjectCache(0));

            var cache = new CompilationEngine.BoundedReferencedProjectCache(capacity: 2);
            var metadataRef = MetadataReference.CreateFromFile(
                typeof(scfx::Neo.SmartContract.Framework.SmartContract).Assembly.Location);

            (string Key, string ProjectPath, CompilationEngine.CachedReferencedProject Entry) CreateProjectEntry(string name, bool restoreVerified = true)
            {
                string dir = Directory.CreateDirectory(Path.Combine(tempDir, name)).FullName;
                string csproj = Path.Combine(dir, $"{name}.csproj");
                File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
                Assert.IsTrue(CompilationEngine.TryCollectReferencedProjectInputs(
                    csproj,
                    [],
                    out var trackedFiles,
                    out var buildFiles,
                    out var dirSources,
                    out var watchedDirs,
                    out var environmentVariables));
                var entry = new CompilationEngine.CachedReferencedProject(
                    csproj,
                    name,
                    metadataRef,
                    null,
                    null,
                    null,
                    trackedFiles,
                    buildFiles,
                    dirSources,
                    watchedDirs,
                    environmentVariables,
                    restoreVerified);
                return ($"{csproj}\00\0False", csproj, entry);
            }

            var a = CreateProjectEntry("ProjA");
            var b = CreateProjectEntry("ProjB", restoreVerified: false);
            var c = CreateProjectEntry("ProjC");
            var d = CreateProjectEntry("ProjD");

            cache.Set(a.Key, a.Entry);
            cache.Set(b.Key, b.Entry);
            Assert.AreEqual(2, cache.Count);

            // Unverified entry B is skipped when restore verification is required, but reusable otherwise.
            Assert.IsFalse(cache.TryGetFresh(b.Key, b.ProjectPath, requireRestoreVerified: true, out _));
            Assert.IsTrue(cache.TryGetFresh(b.Key, b.ProjectPath, requireRestoreVerified: false, out _));

            // Access A so B becomes least-recently-used.
            Assert.IsTrue(cache.TryGetFresh(a.Key, a.ProjectPath, requireRestoreVerified: true, out _));

            // Inserting C evicts LRU entry B.
            cache.Set(c.Key, c.Entry);
            Assert.AreEqual(2, cache.Count);
            Assert.IsTrue(cache.ContainsKey(a.Key));
            Assert.IsFalse(cache.ContainsKey(b.Key));
            Assert.IsTrue(cache.ContainsKey(c.Key));

            // Updating existing key A keeps capacity unchanged.
            cache.Set(a.Key, a.Entry);
            Assert.AreEqual(2, cache.Count);

            // Deleting C on disk lets inserting D prune C instead of evicting live A.
            Directory.Delete(Path.GetDirectoryName(c.ProjectPath)!, recursive: true);
            cache.Set(d.Key, d.Entry);
            Assert.AreEqual(2, cache.Count);
            Assert.IsTrue(cache.ContainsKey(a.Key));
            Assert.IsFalse(cache.ContainsKey(c.Key));
            Assert.IsTrue(cache.ContainsKey(d.Key));

            // Deleting A and querying evicts A immediately.
            Directory.Delete(Path.GetDirectoryName(a.ProjectPath)!, recursive: true);
            Assert.IsFalse(cache.TryGetFresh(a.Key, a.ProjectPath, requireRestoreVerified: true, out _));
            Assert.AreEqual(1, cache.Count);
            Assert.IsFalse(cache.ContainsKey(a.Key));

            // Explicit Remove clears remaining entry.
            cache.Remove(d.Key);
            Assert.AreEqual(0, cache.Count);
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

    [TestMethod]
    public void CompileSources_InvalidatesCachedReferencedProjectWhenNestedObjOrBinSourceAdded()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var libDir = Directory.CreateDirectory(Path.Combine(tempDir, "Lib")).FullName;
        var freshDir = Directory.CreateDirectory(Path.Combine(tempDir, "Fresh")).FullName;
        try
        {
            var libProject = Path.Combine(libDir, "Lib.csproj");
            var libSource = Path.Combine(libDir, "One.cs");
            var contractSource = Path.Combine(tempDir, "Contract.cs");
            var freshProject = Path.Combine(freshDir, "Fresh.csproj");

            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(libSource, "public static partial class One { public static int Pick(long x) => 10; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => One.Pick(1);
}
""");

            var repoRoot = Syntax.SyntaxProbeLoader.GetRepositoryRoot();
            var frameworkProject = Path.Combine(repoRoot, "src", "Neo.SmartContract.Framework", "Neo.SmartContract.Framework.csproj");
            File.WriteAllText(freshProject, $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{{frameworkProject}}" />
    <ProjectReference Include="{{libProject}}" />
    <Compile Include="{{contractSource}}" />
  </ItemGroup>
</Project>
""");

            var references = new CompilationSourceReferences
            {
                Projects = [frameworkProject, libProject]
            };
            var options = new CompilationOptions { SkipRestoreIfAssetsPresent = false };

            static int ExecuteMain(CompilationContext context)
            {
                var nef = context.CreateExecutable();
                var entry = context.CreateManifest().Abi.GetMethod("main", 0)!.Offset;
                using var vm = new VM.ExecutionEngine();
                vm.LoadScript(nef.Script, initialPosition: entry);
                Assert.AreEqual(VM.VMState.HALT, vm.Execute());
                return (int)vm.ResultStack.Peek().GetInteger();
            }

            var firstEngine = new CompilationEngine(options);
            var first = firstEngine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(first.Success, string.Join(Environment.NewLine, first.Diagnostics));
            Assert.IsTrue(firstEngine.TryGetCachedReferencedProject(libProject, out _));
            Assert.AreEqual(10, ExecuteMain(first));

            // Add a nested Features/obj/Extra.cs overload that MSBuild compiles by default.
            var nestedObjDir = Directory.CreateDirectory(Path.Combine(libDir, "Features", "obj")).FullName;
            File.WriteAllText(Path.Combine(nestedObjDir, "Extra.cs"),
                "public static partial class One { public static int Pick(int x) => 32; }");

            var secondEngine = new CompilationEngine(options);
            var second = secondEngine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(second.Success, string.Join(Environment.NewLine, second.Diagnostics));
            Assert.AreEqual(32, ExecuteMain(second));

            var fresh = new CompilationEngine(options).CompileProject(freshProject).Single();
            Assert.IsTrue(fresh.Success, string.Join(Environment.NewLine, fresh.Diagnostics));
            CollectionAssert.AreEqual(
                ((ReadOnlyMemory<byte>)fresh.CreateExecutable().Script).ToArray(),
                ((ReadOnlyMemory<byte>)second.CreateExecutable().Script).ToArray());

            // Also verify adding a brand-new type in a nested Features/bin/ directory invalidates the cache.
            var nestedBinDir = Directory.CreateDirectory(Path.Combine(libDir, "Features", "bin")).FullName;
            File.WriteAllText(Path.Combine(nestedBinDir, "NewType.cs"),
                "public static class NewType { public static int Value() => 77; }");
            File.WriteAllText(contractSource, """
using Neo.SmartContract.Framework;

public class Contract : SmartContract
{
    public static int Main() => NewType.Value();
}
""");

            var thirdEngine = new CompilationEngine(options);
            var third = thirdEngine.CompileSources(references, contractSource).Single();
            Assert.IsTrue(third.Success, string.Join(Environment.NewLine, third.Diagnostics));
            Assert.AreEqual(77, ExecuteMain(third));

            // Customizing DefaultItemExcludes or BaseOutputPath in project XML skips caching.
            File.WriteAllText(libProject, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <BaseOutputPath>custom-bin\</BaseOutputPath>
  </PropertyGroup>
</Project>
""");
            Assert.IsFalse(CompilationEngine.TryCollectReferencedProjectInputs(
                libProject,
                [],
                out _,
                out _,
                out _,
                out _,
                out _));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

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
