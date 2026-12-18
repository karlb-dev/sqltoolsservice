//
// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
//

using System;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Compare;
using Microsoft.SqlTools.SqlCore.SchemaCompare.Contracts;
using Microsoft.SqlTools.Utility;

namespace Microsoft.SqlTools.SqlCore.SchemaCompare
{
    /// <summary>
    /// Host-agnostic schema compare publish project changes operation
    /// </summary>
    public class SchemaComparePublishProjectChangesOperation : SchemaComparePublishChangesOperation
    {
        public SchemaComparePublishProjectChangesParams Parameters { get; }

        public SchemaComparePublishProjectResult PublishResult { get; set; }

        /// <summary>
        /// Scripts that were added to the project, where they are on disk
        /// </summary>
        public string[] AddedFiles { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// Scripts that were changed in the project, where they are on disk
        /// </summary>
        public string[] ChangedFiles { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// Scripts that were deleted from the project
        /// </summary>
        public string[] DeletedFiles { get; private set; } = Array.Empty<string>();

        public SchemaComparePublishProjectChangesOperation(SchemaComparePublishProjectChangesParams parameters, SchemaComparisonResult comparisonResult) : base(comparisonResult)
        {
            Validate.IsNotNull(nameof(parameters), parameters);
            Parameters = parameters;
            OperationId = !string.IsNullOrEmpty(parameters.OperationId) ? parameters.OperationId : Guid.NewGuid().ToString();
        }

        public override void Execute()
        {
            if (CancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(CancellationToken);
            }

            try
            {
                PublishResult = ComparisonResult.PublishChangesToProject(Parameters.TargetProjectPath, Parameters.TargetFolderStructure);

                if (!PublishResult.Success)
                {
                    ErrorMessage = PublishResult.ErrorMessage;
                    throw new DacServicesException(ErrorMessage);
                }

                AddedFiles = MoveScriptsWithBackslashInName(PublishResult.AddedFiles);
                ChangedFiles = MoveScriptsWithBackslashInName(PublishResult.ChangedFiles);
                DeletedFiles = PublishResult.DeletedFiles ?? Array.Empty<string>();
            }
            catch (Exception e)
            {
                ErrorMessage = e.Message;
                Logger.Error(string.Format("Schema compare publish project changes operation {0} failed with exception {1}", OperationId, e.Message));
                throw;
            }
        }

        /// <summary>
        /// DacFx names a script after its object, so an object whose name has a backslash, such as the
        /// Windows user DOMAIN\name, gets a script path with a backslash in it. On Windows that makes a
        /// folder. On macOS and Linux the backslash stays in the file name, but the .sqlproj reads it as a
        /// folder, so the build can't find the file (SQL72001). This moves such scripts to the folders that
        /// Windows would make, so a project updated on any platform looks the same.
        /// </summary>
        /// <param name="scripts">Script paths that DacFx returned</param>
        /// <returns>Where the scripts are now</returns>
        internal static string[] MoveScriptsWithBackslashInName(string[] scripts)
        {
            if (scripts == null)
            {
                return Array.Empty<string>();
            }
            if (Path.DirectorySeparatorChar == '\\')
            {
                return scripts;
            }

            return scripts.Select(MoveScriptWithBackslashInName).ToArray();
        }

        private static string MoveScriptWithBackslashInName(string script)
        {
            string fileName = Path.GetFileName(script);
            string folder = Path.GetDirectoryName(script);
            if (string.IsNullOrEmpty(folder) || fileName.IndexOf('\\') < 0)
            {
                return script;
            }

            string[] parts = fileName.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            // Never let an object name move a script out of the folder DacFx put it in.
            if (parts.Length == 0 || parts.Any(part => part == "." || part == ".."))
            {
                Logger.Warning($"Schema compare left the script '{script}' where it is: its name can't be turned into folders.");
                return script;
            }

            string destination = Path.Combine(folder, Path.Combine(parts));
            if (!File.Exists(script))
            {
                return script;
            }
            if (File.Exists(destination))
            {
                Logger.Warning($"Schema compare left the script '{script}' where it is: '{destination}' already exists.");
                return script;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Move(script, destination);
                return destination;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Logger.Warning($"Schema compare left the script '{script}' where it is: {e.Message}");
                return script;
            }
        }
    }
}
