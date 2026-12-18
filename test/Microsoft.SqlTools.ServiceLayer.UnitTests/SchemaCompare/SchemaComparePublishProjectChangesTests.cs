//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

using System;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Model;
using Microsoft.SqlServer.Dac.Projects;
using Microsoft.SqlTools.ServiceLayer.SchemaCompare;
using Microsoft.SqlTools.SqlCore.SchemaCompare;
using Microsoft.SqlTools.SqlCore.SchemaCompare.Contracts;
using NUnit.Framework;

namespace Microsoft.SqlTools.ServiceLayer.UnitTests.SchemaCompare
{
    /// <summary>
    /// Update Project from Database (publish schema compare changes to a SQL project).
    /// </summary>
    public class SchemaComparePublishProjectChangesTests
    {
        private const string WindowsUserScript = "CREATE USER [DOMAIN\\some.user] WITHOUT LOGIN;";
        private const string TableScript = "CREATE TABLE [dbo].[Customers] ([Id] INT NOT NULL);";

        private string workingDirectory = string.Empty;

        [SetUp]
        public void SetUp()
        {
            workingDirectory = Path.Combine(Path.GetTempPath(), "SchemaComparePublishProjectChangesTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workingDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(workingDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort; the folder is under the temp directory.
            }
        }

        /// <summary>
        /// microsoft/vscode-mssql#23378: a Windows user's script goes in a DOMAIN folder on every platform,
        /// as the .sqlproj reads the backslash in its path as a folder.
        /// </summary>
        [Test]
        public void ObjectWithBackslashInItsName_IsWrittenToASubfolder()
        {
            string projectPath = CreateProject("Project");
            string projectFolder = Path.GetDirectoryName(projectPath)!;

            SchemaComparePublishProjectChangesOperation publish = UpdateProjectFromDacpac(projectPath, WindowsUserScript, TableScript);

            string expected = Path.Combine(projectFolder, "Security", "DOMAIN", "some.user_.sql");
            Assert.IsTrue(File.Exists(expected), "Expected the user's script at Security/DOMAIN/some.user_.sql. Files: " + ListFiles(projectFolder));
            StringAssert.Contains("DOMAIN\\some.user", File.ReadAllText(expected));
            Assert.IsFalse(Directory.GetFiles(projectFolder, "*", SearchOption.AllDirectories).Any(file => Path.GetFileName(file).Contains('\\')),
                "No script name should keep a backslash. Files: " + ListFiles(projectFolder));

            CollectionAssert.Contains(publish.AddedFiles, expected, "The response names the script where it is now.");
            Assert.IsTrue(publish.AddedFiles.All(File.Exists), "Every added file in the response exists: " + string.Join(", ", publish.AddedFiles));
            Assert.AreEqual(publish.PublishResult.AddedFiles.Length, publish.AddedFiles.Length);
        }

        /// <summary>
        /// The moved script still belongs to the project: comparing the updated project with the database
        /// it came from finds no differences.
        /// </summary>
        [Test]
        public void UpdatedProject_ComparesEqualToTheSource()
        {
            string projectPath = CreateProject("Project");
            string projectFolder = Path.GetDirectoryName(projectPath)!;
            UpdateProjectFromDacpac(projectPath, WindowsUserScript, TableScript);
            string dacpacPath = Path.Combine(workingDirectory, "Source.dacpac");

            string[] scripts = ProjectScripts(projectPath);
            Assert.IsTrue(scripts.All(File.Exists), "Every script that the .sqlproj lists exists: " + string.Join(", ", scripts));
            Assert.IsTrue(scripts.Any(script => script.EndsWith(Path.Combine("DOMAIN", "some.user_.sql"))),
                "The .sqlproj picks up the moved script: " + string.Join(", ", scripts));

            using var compare = new SchemaCompareOperation(new SchemaCompareParams
            {
                OperationId = Guid.NewGuid().ToString(),
                SourceEndpointInfo = new SchemaCompareEndpointInfo
                {
                    EndpointType = SchemaCompareEndpointType.Project,
                    ProjectFilePath = projectPath,
                    TargetScripts = scripts,
                    DataSchemaProvider = "160",
                },
                TargetEndpointInfo = new SchemaCompareEndpointInfo { EndpointType = SchemaCompareEndpointType.Dacpac, PackageFilePath = dacpacPath },
            }, new VsCodeConnectionProvider(null));
            compare.Execute();

            Assert.IsNull(compare.ErrorMessage, compare.ErrorMessage);
            Assert.AreEqual(0, compare.ComparisonResult.Differences.Count(),
                string.Join(", ", compare.ComparisonResult.Differences.Select(d => d.Name)));
        }

        /// <summary>
        /// Updating the project again changes the moved script in place, rather than writing a second copy.
        /// </summary>
        [Test]
        public void SecondUpdate_ChangesTheMovedScriptInPlace()
        {
            const string oddTable = "CREATE TABLE [dbo].[odd\\name] ([Id] INT NOT NULL);";
            const string oddTableWithColumn = "CREATE TABLE [dbo].[odd\\name] ([Id] INT NOT NULL, [Added] INT NULL);";
            string projectPath = CreateProject("Project");
            string projectFolder = Path.GetDirectoryName(projectPath)!;
            UpdateProjectFromDacpac(projectPath, oddTable);
            string moved = Path.Combine(projectFolder, "dbo", "Tables", "odd", "name_.sql");
            Assert.IsTrue(File.Exists(moved), "Files: " + ListFiles(projectFolder));

            SchemaComparePublishProjectChangesOperation second = UpdateProjectFromDacpac(projectPath, oddTableWithColumn);

            CollectionAssert.AreEqual(new[] { moved }, second.ChangedFiles);
            Assert.IsEmpty(second.AddedFiles);
            StringAssert.Contains("[Added]", File.ReadAllText(moved));
            Assert.AreEqual(1, Directory.GetFiles(projectFolder, "*.sql", SearchOption.AllDirectories).Length,
                "One script for the table. Files: " + ListFiles(projectFolder));
        }

        [Test]
        public void MoveScriptsWithBackslashInName_LeavesOtherScriptsAlone()
        {
            Assert.IsEmpty(SchemaComparePublishProjectChangesOperation.MoveScriptsWithBackslashInName(null));

            string plain = WriteFile(string.Empty, "dbo", "Tables", "Customers.sql");
            string[] moved = SchemaComparePublishProjectChangesOperation.MoveScriptsWithBackslashInName(new[] { plain });

            CollectionAssert.AreEqual(new[] { plain }, moved);
            Assert.IsTrue(File.Exists(plain));
        }

        [Test]
        public void MoveScriptsWithBackslashInName_DoesNotLeaveTheScriptsFolder()
        {
            RequireUnixPaths();
            string script = WriteFile(string.Empty, "Security", "..\\..\\outside.sql");

            string[] moved = SchemaComparePublishProjectChangesOperation.MoveScriptsWithBackslashInName(new[] { script });

            CollectionAssert.AreEqual(new[] { script }, moved);
            Assert.IsTrue(File.Exists(script), "A name with '..' stays where DacFx wrote it.");
            Assert.IsFalse(File.Exists(Path.Combine(workingDirectory, "..", "outside.sql")));
        }

        [Test]
        public void MoveScriptsWithBackslashInName_KeepsAnExistingFile()
        {
            RequireUnixPaths();
            string script = WriteFile("new", "Security", "DOMAIN\\some.user_.sql");
            string existing = WriteFile("existing", "Security", "DOMAIN", "some.user_.sql");

            string[] moved = SchemaComparePublishProjectChangesOperation.MoveScriptsWithBackslashInName(new[] { script });

            CollectionAssert.AreEqual(new[] { script }, moved);
            Assert.AreEqual("existing", File.ReadAllText(existing));
            Assert.AreEqual("new", File.ReadAllText(script));
        }

        [Test]
        public void MoveScriptsWithBackslashInName_SkipsAMissingFile()
        {
            RequireUnixPaths();
            string missing = Path.Combine(workingDirectory, "Security", "DOMAIN\\gone_.sql");

            CollectionAssert.AreEqual(new[] { missing },
                SchemaComparePublishProjectChangesOperation.MoveScriptsWithBackslashInName(new[] { missing }));
            Assert.IsFalse(Directory.Exists(Path.Combine(workingDirectory, "Security", "DOMAIN")));
        }

        [Test]
        public void MoveScriptsWithBackslashInName_MakesEachSegmentAFolder()
        {
            RequireUnixPaths();
            string script = WriteFile("x", "Security", "A\\\\B\\c_.sql");

            string[] moved = SchemaComparePublishProjectChangesOperation.MoveScriptsWithBackslashInName(new[] { script });

            string expected = Path.Combine(workingDirectory, "Security", "A", "B", "c_.sql");
            CollectionAssert.AreEqual(new[] { expected }, moved);
            Assert.IsTrue(File.Exists(expected));
            Assert.IsFalse(File.Exists(script));
        }

        private SchemaComparePublishProjectChangesOperation UpdateProjectFromDacpac(string projectPath, params string[] sourceScripts)
        {
            string dacpacPath = Path.Combine(workingDirectory, "Source.dacpac");
            using (var model = new TSqlModel(SqlServerVersion.Sql160, new TSqlModelOptions()))
            {
                foreach (string script in sourceScripts)
                {
                    model.AddObjects(script);
                }
                DacPackageExtensions.BuildPackage(dacpacPath, model, new PackageMetadata());
            }

            using var compare = new SchemaCompareOperation(new SchemaCompareParams
            {
                OperationId = Guid.NewGuid().ToString(),
                SourceEndpointInfo = new SchemaCompareEndpointInfo { EndpointType = SchemaCompareEndpointType.Dacpac, PackageFilePath = dacpacPath },
                TargetEndpointInfo = new SchemaCompareEndpointInfo
                {
                    EndpointType = SchemaCompareEndpointType.Project,
                    ProjectFilePath = projectPath,
                    TargetScripts = ProjectScripts(projectPath),
                    DataSchemaProvider = "160",
                    ExtractTarget = DacExtractTarget.SchemaObjectType,
                },
            }, new VsCodeConnectionProvider(null));
            compare.Execute();
            Assert.IsNull(compare.ErrorMessage, compare.ErrorMessage);

            var publish = new SchemaComparePublishProjectChangesOperation(new SchemaComparePublishProjectChangesParams
            {
                OperationId = Guid.NewGuid().ToString(),
                TargetProjectPath = Path.GetDirectoryName(projectPath),
                TargetFolderStructure = DacExtractTarget.SchemaObjectType,
            }, compare.ComparisonResult);
            publish.Execute();
            Assert.IsNull(publish.ErrorMessage, publish.ErrorMessage);
            return publish;
        }

        private string CreateProject(string name)
        {
            string projectPath = Path.Combine(workingDirectory, name, name + ".sqlproj");
            Directory.CreateDirectory(Path.GetDirectoryName(projectPath)!);
            _ = SqlProject.CreateProjectAsync(projectPath).GetAwaiter().GetResult();
            return projectPath;
        }

        private string WriteFile(string text, params string[] parts)
        {
            string path = Path.Combine(new[] { workingDirectory }.Concat(parts).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>The scripts that the .sqlproj includes, as full paths.</summary>
        private static string[] ProjectScripts(string projectPath) =>
            SqlProject.OpenProject(projectPath).SqlObjectScripts
                .Select(script => Path.Combine(Path.GetDirectoryName(projectPath)!, script.Path.Replace('\\', Path.DirectorySeparatorChar)))
                .ToArray();

        private static string ListFiles(string folder) =>
            string.Join(", ", Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file)));

        /// <summary>On Windows a backslash in a name is already a folder, so there is nothing to move.</summary>
        private static void RequireUnixPaths()
        {
            if (Path.DirectorySeparatorChar == '\\')
            {
                Assert.Ignore("A backslash is a folder separator on Windows.");
            }
        }
    }
}
