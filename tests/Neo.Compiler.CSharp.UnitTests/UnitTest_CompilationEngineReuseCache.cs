// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_CompilationEngineReuseCache.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler;
using System;
using System.IO;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_CompilationEngineReuseCache
{
    [TestMethod]
    public void SourceContentChangeInvalidatesCacheWhenTimestampIsPreserved()
    {
        using var fixture = new ProjectFixture();
        string source = Path.Combine(fixture.ProjectDirectory, "Helper.cs");
        File.WriteAllText(source, "public static class Helper { public const int Value = 1; }");

        var cached = Capture(fixture.ProjectFile, [source]);
        Assert.IsTrue(IsFresh(fixture.ProjectFile, cached));

        DateTime originalWriteTime = File.GetLastWriteTimeUtc(source);
        File.WriteAllText(source, "public static class Helper { public const int Value = 2; }");
        File.SetLastWriteTimeUtc(source, originalWriteTime);

        Assert.IsFalse(IsFresh(fixture.ProjectFile, cached));
    }

    [TestMethod]
    [DataRow("Switch.props")]
    [DataRow(@".\Switch.props")]
    [DataRow("Base.props;Switch.props")]
    [DataRow("Switch.props;Base.props")]
    public void ImportedPropsPathsAreTracked(string imports)
    {
        using var fixture = new ProjectFixture($"""
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="{imports}" />
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
""");
        File.WriteAllText(Path.Combine(fixture.ProjectDirectory, "Base.props"), "<Project />");
        string switchProps = Path.Combine(fixture.ProjectDirectory, "Switch.props");
        File.WriteAllText(switchProps, "<Project><PropertyGroup><DefineConstants>ONE</DefineConstants></PropertyGroup></Project>");

        var cached = Capture(fixture.ProjectFile, []);
        Assert.IsTrue(IsFresh(fixture.ProjectFile, cached));

        DateTime originalWriteTime = File.GetLastWriteTimeUtc(switchProps);
        File.WriteAllText(switchProps, "<Project><PropertyGroup><DefineConstants>TWO</DefineConstants></PropertyGroup></Project>");
        File.SetLastWriteTimeUtc(switchProps, originalWriteTime);

        Assert.IsFalse(IsFresh(fixture.ProjectFile, cached));
    }

    [TestMethod]
    public void DirectoryPackagesPropsHierarchyChangesInvalidateCache()
    {
        string tempDir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string nestedDir = Directory.CreateDirectory(Path.Combine(tempDir, "Nested")).FullName;
            string libDir = Directory.CreateDirectory(Path.Combine(nestedDir, "Lib")).FullName;
            string projectFile = Path.Combine(libDir, "Lib.csproj");
            string source = Path.Combine(libDir, "Helper.cs");
            string rootPackagesProps = Path.Combine(tempDir, "Directory.Packages.props");
            string nestedPackagesProps = Path.Combine(nestedDir, "Directory.Packages.props");
            File.WriteAllText(projectFile, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
""");
            File.WriteAllText(source, "public static class Helper { }");
            File.WriteAllText(rootPackagesProps, BuildPackagesProps("Classic"));

            var classic = Capture(projectFile, [source]);
            Assert.IsTrue(IsFresh(projectFile, classic));

            File.WriteAllText(rootPackagesProps, BuildPackagesProps("Modern"));
            Assert.IsFalse(IsFresh(projectFile, classic));
            var modern = Capture(projectFile, [source]);

            File.WriteAllText(nestedPackagesProps, BuildPackagesProps("Classic"));
            Assert.IsFalse(IsFresh(projectFile, modern));
            var shadowed = Capture(projectFile, [source]);

            File.Delete(nestedPackagesProps);
            Assert.IsFalse(IsFresh(projectFile, shadowed));
            var restored = Capture(projectFile, [source]);

            File.Delete(rootPackagesProps);
            Assert.IsFalse(IsFresh(projectFile, restored));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("*.cs", true)]
    [DataRow("**/*.cs", false)]
    public void ImportedPropsCompileGlobAdditionInvalidatesCache(string pattern, bool freshAfterNestedAddition)
    {
        using var fixture = new ProjectFixture("""
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="build/config.props" />
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
""");
        string propsDir = Directory.CreateDirectory(Path.Combine(fixture.ProjectDirectory, "build")).FullName;
        var sharedDir = fixture.RootDirectory.CreateSubdirectory("Shared");
        var nestedDir = sharedDir.CreateSubdirectory("Nested");
        File.WriteAllText(
            Path.Combine(propsDir, "config.props"),
            $"""<Project><ItemGroup><Compile Include="../Shared/{pattern}" /></ItemGroup></Project>""");
        File.WriteAllText(Path.Combine(sharedDir.FullName, "One.cs"), "public static class One { }");

        var cached = Capture(fixture.ProjectFile, []);
        Assert.IsTrue(IsFresh(fixture.ProjectFile, cached));

        File.WriteAllText(Path.Combine(nestedDir.FullName, "Nested.cs"), "public static class Nested { }");
        Assert.AreEqual(freshAfterNestedAddition, IsFresh(fixture.ProjectFile, cached));

        var afterNested = Capture(fixture.ProjectFile, []);
        Assert.IsTrue(IsFresh(fixture.ProjectFile, afterNested));
        File.WriteAllText(Path.Combine(sharedDir.FullName, "Extra.cs"), "public static class Extra { }");
        Assert.IsFalse(IsFresh(fixture.ProjectFile, afterNested));
    }

    [TestMethod]
    public void NestedObjAndBinSourceAdditionsInvalidateCache()
    {
        using var fixture = new ProjectFixture();
        var cached = Capture(fixture.ProjectFile, []);
        Assert.IsTrue(IsFresh(fixture.ProjectFile, cached));

        string nestedObj = Directory.CreateDirectory(
            Path.Combine(fixture.ProjectDirectory, "Features", "obj")).FullName;
        File.WriteAllText(Path.Combine(nestedObj, "Extra.cs"), "public static class Extra { }");
        Assert.IsFalse(IsFresh(fixture.ProjectFile, cached));

        var afterObj = Capture(fixture.ProjectFile, []);
        string nestedBin = Directory.CreateDirectory(
            Path.Combine(fixture.ProjectDirectory, "Features", "bin")).FullName;
        File.WriteAllText(Path.Combine(nestedBin, "NewType.cs"), "public static class NewType { }");
        Assert.IsFalse(IsFresh(fixture.ProjectFile, afterObj));
    }

    [TestMethod]
    [DoNotParallelize]
    public void ReferencedEnvironmentPropertyChangeInvalidatesCache()
    {
        using var fixture = new ProjectFixture("""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <DefineConstants Condition="'$(NeoBuildVariant)' == 'Modern'">$(DefineConstants);MODERN</DefineConstants>
  </PropertyGroup>
</Project>
""");
        string? originalVariant = Environment.GetEnvironmentVariable("NeoBuildVariant");
        try
        {
            Environment.SetEnvironmentVariable("NeoBuildVariant", "Classic");
            var classic = Capture(fixture.ProjectFile, []);
            Assert.IsTrue(IsFresh(fixture.ProjectFile, classic));

            Environment.SetEnvironmentVariable("NeoBuildVariant", "Modern");
            Assert.IsFalse(IsFresh(fixture.ProjectFile, classic));

            var modern = Capture(fixture.ProjectFile, []);
            Assert.IsTrue(IsFresh(fixture.ProjectFile, modern));
        }
        finally
        {
            Environment.SetEnvironmentVariable("NeoBuildVariant", originalVariant);
        }
    }

    private static CompilationEngine.CachedReferencedProject Capture(string projectFile, string[] evaluatedSources)
    {
        projectFile = CompilationEngine.ResolveProjectPath(projectFile);
        Assert.IsTrue(CompilationEngine.TryCollectReferencedProjectInputs(
            projectFile,
            evaluatedSources,
            out var trackedFiles,
            out var buildFiles,
            out var directorySources,
            out var watchedDirectories,
            out var environmentVariables));
        return new CompilationEngine.CachedReferencedProject(
            projectFile,
            Path.GetFileNameWithoutExtension(projectFile),
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            null,
            null,
            null,
            trackedFiles,
            buildFiles,
            directorySources,
            watchedDirectories,
            environmentVariables);
    }

    private static bool IsFresh(
        string projectFile,
        CompilationEngine.CachedReferencedProject cached) =>
        CompilationEngine.IsReferencedProjectCacheFresh(projectFile, cached);

    private static string BuildPackagesProps(string variant) => $$"""
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
    <NeoBuildVariant>{{variant}}</NeoBuildVariant>
  </PropertyGroup>
</Project>
""";

    private sealed class ProjectFixture : IDisposable
    {
        public DirectoryInfo RootDirectory { get; } = Directory.CreateTempSubdirectory();
        public string ProjectDirectory { get; }
        public string ProjectFile { get; }

        public ProjectFixture(string? projectXml = null)
        {
            ProjectDirectory = RootDirectory.CreateSubdirectory("Lib").FullName;
            ProjectFile = Path.Combine(ProjectDirectory, "Lib.csproj");
            File.WriteAllText(ProjectFile, projectXml ?? """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
""");
        }

        public void Dispose()
        {
            if (RootDirectory.Exists)
            {
                RootDirectory.Delete(recursive: true);
            }
        }
    }
}
