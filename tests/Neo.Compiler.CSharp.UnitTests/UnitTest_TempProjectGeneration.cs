using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Compiler;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;

namespace Neo.Compiler.CSharp.UnitTests
{
    [TestClass]
    public class UnitTest_TempProjectGeneration
    {
        [TestMethod]
        public void TempProjectUsesCompilerTargetFrameworkAndPreview()
        {
            string tempSource = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".cs");
            File.WriteAllText(tempSource, "public class TempContract { }");

            try
            {
                var content = InvokeBuildTempProjectContent(new CompilationSourceReferences(), new[] { tempSource });
                var expectedTfm = RuntimeAssemblyResolver.CompilerTargetFrameworkMoniker;

                StringAssert.Contains(content, $"<TargetFramework>{expectedTfm}</TargetFramework>");
                StringAssert.Contains(content, "<LangVersion>preview</LangVersion>");
            }
            finally
            {
                if (File.Exists(tempSource))
                {
                    File.Delete(tempSource);
                }
            }
        }

        [TestMethod]
        public void BuildReferencesKeyIsStableAcrossOrdering()
        {
            var first = new CompilationSourceReferences
            {
                Packages =
                [
                    ("Neo.SmartContract.Framework", "3.9.0"),
                    ("Neo.Json", "3.9.0")
                ],
                Projects =
                [
                    Path.Combine(Path.GetTempPath(), "b", "ProjectB.csproj"),
                    Path.Combine(Path.GetTempPath(), "a", "ProjectA.csproj")
                ]
            };

            var second = new CompilationSourceReferences
            {
                Packages =
                [
                    ("Neo.Json", "3.9.0"),
                    ("Neo.SmartContract.Framework", "3.9.0")
                ],
                Projects =
                [
                    Path.Combine(Path.GetTempPath(), "a", "ProjectA.csproj"),
                    Path.Combine(Path.GetTempPath(), "b", "ProjectB.csproj")
                ]
            };

            var firstKey = InvokeBuildReferencesKey(first);
            var secondKey = InvokeBuildReferencesKey(second);

            Assert.AreEqual(firstKey, secondKey);
        }

        [TestMethod]
        public void TempProjectEscapesXmlAttributeValues()
        {
            var sourceFile = Path.Combine(Path.GetTempPath(), "Source\n\r\t'\"<&>.cs");
            var projectFile = Path.Combine(Path.GetTempPath(), "Project\n\r\t'\"<&>.csproj");
            var references = new CompilationSourceReferences
            {
                Packages =
                [
                    ("Neo\n\r\t'\"<&>", "3.9\n\r\t'\"<&>")
                ],
                Projects =
                [
                    projectFile
                ]
            };

            var content = InvokeBuildTempProjectContent(references, new[] { sourceFile });
            var document = XDocument.Parse(content);

            StringAssert.Contains(content, "&apos;");
            StringAssert.Contains(content, "&#xA;");
            StringAssert.Contains(content, "&#xD;");
            StringAssert.Contains(content, "&#x9;");

            var compile = document.Descendants("Compile").Single(u => u.Attribute("Include") is not null);
            var package = document.Descendants("PackageReference").Single();
            var project = document.Descendants("ProjectReference").Single();

            Assert.AreEqual(Path.GetFullPath(sourceFile), compile.Attribute("Include")!.Value);
            Assert.AreEqual("Neo\n\r\t'\"<&>", package.Attribute("Include")!.Value);
            Assert.AreEqual("3.9\n\r\t'\"<&>", package.Attribute("Version")!.Value);
            Assert.AreEqual(projectFile, project.Attribute("Include")!.Value);
        }

        [TestMethod]
        public void TemporaryProjectWorkspace_ManagesTransientAndPersistentLifecycles()
        {
            var workspace = new TemporaryProjectWorkspace();

            // Uninitialized guards and no-op cleanup.
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = workspace.ProjectPath);
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                workspace.WriteProject(new CompilationSourceReferences(), ["Contract.cs"]));
            workspace.Cleanup();

            // Transient lifecycle, including regenerating a missing nuget.config.
            workspace.PrepareTransient();
            var transientProjectPath = workspace.ProjectPath;
            var transientDir = Path.GetDirectoryName(transientProjectPath)!;
            var transientNuGetConfig = Path.Combine(transientDir, "nuget.config");
            Assert.IsTrue(File.Exists(transientNuGetConfig));

            File.Delete(transientNuGetConfig);
            workspace.WriteProject(new CompilationSourceReferences(), ["Contract.cs"]);
            Assert.IsTrue(File.Exists(transientProjectPath));
            Assert.IsTrue(File.Exists(transientNuGetConfig));

            workspace.Cleanup();
            Assert.IsFalse(Directory.Exists(transientDir));

            // Persistent lifecycle: initial creation, same-key reuse, key change, external deletion, and cleanup.
            workspace.EnsurePersistent("key-a");
            var persistentDirA = Path.GetDirectoryName(workspace.ProjectPath)!;
            Assert.IsTrue(Directory.Exists(persistentDirA));

            workspace.EnsurePersistent("key-a");
            Assert.AreEqual(persistentDirA, Path.GetDirectoryName(workspace.ProjectPath));

            workspace.EnsurePersistent("key-b");
            var persistentDirB = Path.GetDirectoryName(workspace.ProjectPath)!;
            Assert.AreNotEqual(persistentDirA, persistentDirB);
            Assert.IsFalse(Directory.Exists(persistentDirA));
            Assert.IsTrue(Directory.Exists(persistentDirB));

            Directory.Delete(persistentDirB, recursive: true);
            workspace.EnsurePersistent("key-b");
            var recreatedDirB = Path.GetDirectoryName(workspace.ProjectPath)!;
            Assert.IsTrue(Directory.Exists(recreatedDirB));

            Directory.Delete(recreatedDirB, recursive: true);
            workspace.Cleanup();

            Assert.AreEqual("|", TemporaryProjectWorkspace.BuildReferencesKey(new CompilationSourceReferences()));
            Assert.AreEqual("|", TemporaryProjectWorkspace.BuildReferencesKey(new CompilationSourceReferences
            {
                Packages = [],
                Projects = []
            }));
        }

        private static string InvokeBuildTempProjectContent(CompilationSourceReferences references, string[] sourceFiles)
        {
            var workspaceType = typeof(CompilationEngine).Assembly.GetType("Neo.Compiler.TemporaryProjectWorkspace")
                ?? throw new InvalidOperationException("Unable to locate TemporaryProjectWorkspace type via reflection.");

            var method = workspaceType.GetMethod("BuildTempProjectContent", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("Unable to locate BuildTempProjectContent method via reflection.");

            return (string)method.Invoke(null, new object[] { references, sourceFiles })!;
        }

        private static string InvokeBuildReferencesKey(CompilationSourceReferences references)
        {
            var workspaceType = typeof(CompilationEngine).Assembly.GetType("Neo.Compiler.TemporaryProjectWorkspace")
                ?? throw new InvalidOperationException("Unable to locate TemporaryProjectWorkspace type via reflection.");

            var method = workspaceType.GetMethod("BuildReferencesKey", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("Unable to locate BuildReferencesKey method via reflection.");

            return (string)method.Invoke(null, new object[] { references })!;
        }
    }
}
