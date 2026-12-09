#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationStageBuilder
    {
        private const int SupportedFormatVersion = 1;
        private const string SourceSpecArchivePath = "Migration/source.stage.json";
        private const string BuildReportArchivePath = "Migration/build-report.txt";
        private const string CSharpOperationsArchivePath = "Migration/csharp-operations.json";

        public static string Inspect(string stageSpecPath)
        {
            RefactorMigrationStageDocument document = ReadAndValidateDocument(
                stageSpecPath,
                out List<ResolvedStageFile> files,
                out RefactorMigrationCSharpOperationSpec[] csharpOperations);
            var builder = new StringBuilder();
            builder.AppendLine($"Stage: {document.manifest.stageId} {document.manifest.stageVersion}");
            builder.AppendLine($"Description: {document.manifest.description}");
            builder.AppendLine($"Unity prefix: {document.manifest.unityVersionPrefix}");
            builder.AppendLine($"Package files: {files.Count}");
            builder.AppendLine($"Install files: {files.Count(file => !string.IsNullOrEmpty(file.DestinationPath))}");
            builder.AppendLine($"C# operations: {csharpOperations.Length}");
            builder.AppendLine($"Auto SHA preconditions: {CountAutoShaPreconditions(files, csharpOperations)}");
            builder.AppendLine();

            foreach (ResolvedStageFile file in files)
            {
                builder.Append("[FILE] ").Append(file.SourceRelativePath)
                    .Append(" -> ").Append(file.PackagePath);
                if (!string.IsNullOrEmpty(file.DestinationPath))
                    builder.Append(" -> ").Append(file.DestinationPath);
                if (file.RequireDestinationSha256)
                    builder.Append(" [capture destination SHA256]");
                builder.AppendLine();
            }

            for (int i = 0; i < csharpOperations.Length; i++)
            {
                RefactorMigrationCSharpOperationSpec operation = csharpOperations[i];
                builder.Append("[CSHARP] ").Append(operation.operation)
                    .Append(" -> ").Append(operation.targetPath);
                if (!string.IsNullOrWhiteSpace(operation.typeName))
                    builder.Append(" :: ").Append(operation.typeName);
                if (!string.IsNullOrWhiteSpace(operation.methodName))
                    builder.Append('.').Append(operation.methodName);
                if (!string.IsNullOrWhiteSpace(operation.anchor))
                    builder.Append(" :: anchor=").Append(operation.anchor);
                builder.AppendLine();
            }

            return builder.ToString();
        }

        public static RefactorMigrationStageBuildResult Build(string stageSpecPath, string outputPath)
        {
            RefactorMigrationStageDocument document = ReadAndValidateDocument(
                stageSpecPath,
                out List<ResolvedStageFile> files,
                out RefactorMigrationCSharpOperationSpec[] csharpOperations);
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new InvalidOperationException("Output package path is empty.");

            string outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            RefactorMigrationManifest manifest = CloneManifest(document.manifest);
            ApplyGeneratedInstallFiles(manifest, files);
            ApplyGeneratedCSharpHandler(manifest, csharpOperations);
            int autoRequiredCount = ApplyCapturedRequiredFiles(manifest, files);
            autoRequiredCount += ApplyCapturedCSharpRequiredFiles(manifest, csharpOperations);

            string buildSummary = BuildSummary(
                stageSpecPath,
                outputPath,
                manifest,
                files,
                csharpOperations.Length,
                autoRequiredCount);

            using (var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, false))
            {
                WriteText(archive, "manifest.json", JsonUtility.ToJson(manifest, true));
                WriteText(archive, "README.txt", BuildPackageReadme(manifest));
                WriteText(archive, BuildReportArchivePath, buildSummary);

                if (document.includeSourceSpecInPackage)
                    WriteText(archive, SourceSpecArchivePath, File.ReadAllText(stageSpecPath, Encoding.UTF8));

                if (csharpOperations.Length > 0)
                {
                    var csharpDocument = new RefactorMigrationCSharpOperationsDocument
                    {
                        formatVersion = 1,
                        operations = csharpOperations
                    };
                    WriteText(archive, CSharpOperationsArchivePath, JsonUtility.ToJson(csharpDocument, true));
                }

                for (int i = 0; i < files.Count; i++)
                    WriteFile(archive, files[i].AbsoluteSourcePath, files[i].PackagePath);
            }

            string dryRun = document.runDryRunAfterBuild ? RefactorMigrationRunner.DryRun(outputPath) : string.Empty;
            if (document.runDryRunAfterBuild &&
                dryRun.IndexOf("Status: dry_run_ok", StringComparison.Ordinal) < 0)
            {
                TryDeleteFailedPackage(outputPath);
                throw new InvalidOperationException(
                    "The generated package failed the existing migration Dry Run and was deleted.\n\n" + dryRun);
            }

            string packageSha = RefactorMigrationHash.ComputeSha256(outputPath);

            return new RefactorMigrationStageBuildResult
            {
                StageId = manifest.stageId,
                StageVersion = manifest.stageVersion,
                OutputPath = outputPath,
                PackageSha256 = packageSha,
                PackageFileCount = files.Count,
                InstallFileCount = manifest.installFiles?.Length ?? 0,
                CSharpOperationCount = csharpOperations.Length,
                AutoRequiredFileCount = autoRequiredCount,
                DryRunReport = dryRun
            };
        }

        public static string BuildDisplayText(string stageSpecPath, string outputPath)
        {
            RefactorMigrationStageBuildResult result = Build(stageSpecPath, outputPath);
            var builder = new StringBuilder();
            builder.AppendLine($"Stage: {result.StageId} {result.StageVersion}");
            builder.AppendLine("Status: package_built");
            builder.AppendLine($"Output: {result.OutputPath}");
            builder.AppendLine($"SHA-256: {result.PackageSha256}");
            builder.AppendLine($"Package files: {result.PackageFileCount}");
            builder.AppendLine($"Install files: {result.InstallFileCount}");
            builder.AppendLine($"C# operations: {result.CSharpOperationCount}");
            builder.AppendLine($"Auto SHA preconditions: {result.AutoRequiredFileCount}");

            if (!string.IsNullOrWhiteSpace(result.DryRunReport))
            {
                builder.AppendLine();
                builder.AppendLine("Dry Run:");
                builder.AppendLine(result.DryRunReport.TrimEnd());
            }

            return builder.ToString();
        }

        public static string ExportTemplate(string outputPath)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new InvalidOperationException("Stage spec output path is empty.");

            var document = new RefactorMigrationStageDocument
            {
                formatVersion = SupportedFormatVersion,
                manifest = new RefactorMigrationManifest
                {
                    formatVersion = 1,
                    stageId = "example-stage",
                    stageVersion = "1.0.0",
                    description = "Replace with the real migration description.",
                    projectId = Application.productName,
                    unityVersionPrefix = GetUnityMajorMinorPrefix(),
                    requiredFiles = Array.Empty<RequiredFileSpec>(),
                    requiredTypes = Array.Empty<string>(),
                    installFiles = Array.Empty<InstallFileSpec>(),
                    assetOperations = Array.Empty<SerializedPropertyOperation>(),
                    prefabOperations = Array.Empty<PrefabOperation>(),
                    handlers = Array.Empty<MigrationHandlerSpec>(),
                    deleteAfterCompile = Array.Empty<string>(),
                    finalValidation = new FinalValidationSpec()
                },
                files = Array.Empty<RefactorMigrationStageFileSpec>(),
                csharpOperations = Array.Empty<RefactorMigrationCSharpOperationSpec>(),
                includeSourceSpecInPackage = true,
                runDryRunAfterBuild = true
            };

            RefactorMigrationJson.Write(outputPath, document, true);
            return "Stage authoring template exported: " + outputPath;
        }

        private static RefactorMigrationStageDocument ReadAndValidateDocument(
            string stageSpecPath,
            out List<ResolvedStageFile> resolvedFiles,
            out RefactorMigrationCSharpOperationSpec[] resolvedCSharpOperations)
        {
            if (string.IsNullOrWhiteSpace(stageSpecPath) || !File.Exists(stageSpecPath))
                throw new FileNotFoundException("Stage authoring spec not found.", stageSpecPath);

            RefactorMigrationStageDocument document = RefactorMigrationJson.Read<RefactorMigrationStageDocument>(stageSpecPath);
            if (document == null)
                throw new InvalidDataException("Stage authoring spec cannot be parsed.");
            if (document.formatVersion != SupportedFormatVersion)
                throw new InvalidDataException("Unsupported .stage formatVersion: " + document.formatVersion);
            if (document.manifest == null)
                throw new InvalidDataException("manifest is required.");
            if (document.manifest.formatVersion != 1)
                throw new InvalidDataException("Unsupported migration manifest formatVersion: " + document.manifest.formatVersion);
            if (string.IsNullOrWhiteSpace(document.manifest.stageId))
                throw new InvalidDataException("manifest.stageId is required.");
            if (string.IsNullOrWhiteSpace(document.manifest.stageVersion))
                throw new InvalidDataException("manifest.stageVersion is required.");
            if (document.manifest.installFiles != null && document.manifest.installFiles.Length > 0)
            {
                throw new InvalidDataException(
                    "manifest.installFiles must be empty in .stage. Use files[].destinationPath as the single authoritative install-file source.");
            }

            resolvedFiles = ResolveFiles(stageSpecPath, document.files ?? Array.Empty<RefactorMigrationStageFileSpec>());
            resolvedCSharpOperations = ResolveCSharpOperations(
                stageSpecPath,
                document.csharpOperations ?? Array.Empty<RefactorMigrationCSharpOperationSpec>());
            ValidateManifestPaths(document.manifest);
            return document;
        }

        private static List<ResolvedStageFile> ResolveFiles(
            string stageSpecPath,
            RefactorMigrationStageFileSpec[] fileSpecs)
        {
            string stageDirectory = Path.GetDirectoryName(Path.GetFullPath(stageSpecPath)) ?? RefactorMigrationPaths.ProjectRoot;
            string stageRoot = stageDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var result = new List<ResolvedStageFile>(fileSpecs.Length);
            var packagePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var destinationPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < fileSpecs.Length; i++)
            {
                RefactorMigrationStageFileSpec spec = fileSpecs[i];
                if (spec == null)
                    continue;
                if (string.IsNullOrWhiteSpace(spec.sourcePath))
                    throw new InvalidDataException($"files[{i}].sourcePath is required.");
                if (Path.IsPathRooted(spec.sourcePath))
                    throw new InvalidDataException($"files[{i}].sourcePath must be relative to the .stage file.");

                string absoluteSource = Path.GetFullPath(Path.Combine(stageDirectory, spec.sourcePath));
                if (!absoluteSource.StartsWith(stageRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"files[{i}].sourcePath escapes the stage directory: {spec.sourcePath}");
                if (!File.Exists(absoluteSource))
                    throw new FileNotFoundException($"files[{i}] source file is missing.", absoluteSource);

                string packagePath = NormalizePackagePath(spec.packagePath);
                if (string.IsNullOrEmpty(packagePath))
                    packagePath = BuildAutomaticPackagePath(i, absoluteSource);
                if (!packagePaths.Add(packagePath))
                    throw new InvalidDataException("Duplicate packagePath: " + packagePath);

                string destination = RefactorMigrationPaths.NormalizeProjectPath(spec.destinationPath);
                if (!string.IsNullOrEmpty(destination))
                {
                    if (!RefactorMigrationPaths.IsSafeAssetPath(destination))
                        throw new InvalidDataException($"files[{i}].destinationPath is unsafe: {spec.destinationPath}");
                    if (!destinationPaths.Add(destination))
                        throw new InvalidDataException("Duplicate destinationPath: " + destination);
                }
                else if (spec.requireDestinationSha256)
                {
                    throw new InvalidDataException($"files[{i}] requests destination SHA256 but has no destinationPath.");
                }

                result.Add(new ResolvedStageFile
                {
                    SourceRelativePath = spec.sourcePath.Replace('\\', '/'),
                    AbsoluteSourcePath = absoluteSource,
                    PackagePath = packagePath,
                    DestinationPath = destination,
                    RequireDestinationSha256 = spec.requireDestinationSha256
                });
            }

            return result;
        }

        private static RefactorMigrationCSharpOperationSpec[] ResolveCSharpOperations(
            string stageSpecPath,
            RefactorMigrationCSharpOperationSpec[] operations)
        {
            string stageDirectory = Path.GetDirectoryName(Path.GetFullPath(stageSpecPath)) ?? RefactorMigrationPaths.ProjectRoot;
            string stageRoot = stageDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var result = new RefactorMigrationCSharpOperationSpec[operations.Length];

            for (int i = 0; i < operations.Length; i++)
            {
                RefactorMigrationCSharpOperationSpec source = operations[i];
                if (source == null)
                    throw new InvalidDataException($"csharpOperations[{i}] is null.");

                var resolved = new RefactorMigrationCSharpOperationSpec
                {
                    targetPath = RefactorMigrationPaths.NormalizeProjectPath(source.targetPath),
                    operation = (source.operation ?? string.Empty).Trim().ToLowerInvariant(),
                    typeName = source.typeName,
                    methodName = source.methodName,
                    anchor = source.anchor,
                    occurrence = source.occurrence,
                    content = source.content,
                    contentSourcePath = string.Empty,
                    beforeContains = source.beforeContains ?? Array.Empty<string>(),
                    beforeNotContains = source.beforeNotContains ?? Array.Empty<string>(),
                    afterContains = source.afterContains ?? Array.Empty<string>(),
                    afterNotContains = source.afterNotContains ?? Array.Empty<string>()
                };

                if (!RefactorMigrationPaths.IsSafeAssetPath(resolved.targetPath) ||
                    !resolved.targetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"csharpOperations[{i}].targetPath must be a safe Assets/*.cs path: {source.targetPath}");
                if (resolved.occurrence < 0)
                    throw new InvalidDataException($"csharpOperations[{i}].occurrence must be >= 0.");
                if (!HasAssertions(resolved.afterContains) && !HasAssertions(resolved.afterNotContains))
                {
                    throw new InvalidDataException(
                        $"csharpOperations[{i}] must declare afterContains and/or afterNotContains. " +
                        "Declarative C# patches require an explicit semantic final state.");
                }

                bool requiresContent;
                switch (resolved.operation)
                {
                    case "replace_method":
                        if (string.IsNullOrWhiteSpace(resolved.typeName) || string.IsNullOrWhiteSpace(resolved.methodName))
                            throw new InvalidDataException($"csharpOperations[{i}] replace_method requires typeName and methodName.");
                        if (!HasAssertions(resolved.afterContains))
                            throw new InvalidDataException($"csharpOperations[{i}] replace_method requires at least one afterContains assertion.");
                        requiresContent = true;
                        break;
                    case "remove_method":
                        if (string.IsNullOrWhiteSpace(resolved.typeName) || string.IsNullOrWhiteSpace(resolved.methodName))
                            throw new InvalidDataException($"csharpOperations[{i}] remove_method requires typeName and methodName.");
                        if (!HasAssertions(resolved.afterNotContains))
                            throw new InvalidDataException($"csharpOperations[{i}] remove_method requires at least one afterNotContains assertion.");
                        requiresContent = false;
                        break;
                    case "add_member":
                        if (string.IsNullOrWhiteSpace(resolved.typeName))
                            throw new InvalidDataException($"csharpOperations[{i}] add_member requires typeName.");
                        if (!HasAssertions(resolved.afterContains))
                            throw new InvalidDataException($"csharpOperations[{i}] add_member requires at least one afterContains assertion.");
                        requiresContent = true;
                        break;
                    case "replace_block":
                        if (string.IsNullOrWhiteSpace(resolved.anchor))
                            throw new InvalidDataException($"csharpOperations[{i}] replace_block requires anchor.");
                        if (!HasAssertions(resolved.afterContains))
                            throw new InvalidDataException($"csharpOperations[{i}] replace_block requires at least one afterContains assertion.");
                        requiresContent = true;
                        break;
                    case "remove_block":
                        if (string.IsNullOrWhiteSpace(resolved.anchor))
                            throw new InvalidDataException($"csharpOperations[{i}] remove_block requires anchor.");
                        if (!HasAssertions(resolved.afterNotContains))
                            throw new InvalidDataException($"csharpOperations[{i}] remove_block requires at least one afterNotContains assertion.");
                        requiresContent = false;
                        break;
                    default:
                        throw new InvalidDataException(
                            $"csharpOperations[{i}].operation is unsupported: {source.operation}. " +
                            "Supported: replace_method, remove_method, add_member, replace_block, remove_block.");
                }

                bool hasInlineContent = !string.IsNullOrWhiteSpace(source.content);
                bool hasContentFile = !string.IsNullOrWhiteSpace(source.contentSourcePath);
                if (hasInlineContent && hasContentFile)
                {
                    throw new InvalidDataException(
                        $"csharpOperations[{i}] must use either content or contentSourcePath, not both.");
                }

                if (hasContentFile)
                {
                    if (Path.IsPathRooted(source.contentSourcePath))
                        throw new InvalidDataException($"csharpOperations[{i}].contentSourcePath must be relative to the .stage file.");

                    string absoluteContent = Path.GetFullPath(Path.Combine(stageDirectory, source.contentSourcePath));
                    if (!absoluteContent.StartsWith(stageRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"csharpOperations[{i}].contentSourcePath escapes the stage directory.");
                    if (!File.Exists(absoluteContent))
                        throw new FileNotFoundException($"csharpOperations[{i}] content source is missing.", absoluteContent);
                    resolved.content = File.ReadAllText(absoluteContent, Encoding.UTF8);
                }

                if (requiresContent && string.IsNullOrWhiteSpace(resolved.content))
                    throw new InvalidDataException($"csharpOperations[{i}] requires content or contentSourcePath.");

                result[i] = resolved;
            }

            return result;
        }

        private static bool HasAssertions(string[] values)
        {
            if (values == null)
                return false;
            for (int i = 0; i < values.Length; i++)
            {
                if (!string.IsNullOrEmpty(values[i]))
                    return true;
            }
            return false;
        }

        private static int CountAutoShaPreconditions(
            List<ResolvedStageFile> files,
            RefactorMigrationCSharpOperationSpec[] operations)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Count; i++)
            {
                ResolvedStageFile file = files[i];
                if (file.RequireDestinationSha256 && !string.IsNullOrEmpty(file.DestinationPath))
                    paths.Add(file.DestinationPath);
            }

            for (int i = 0; i < operations.Length; i++)
            {
                RefactorMigrationCSharpOperationSpec operation = operations[i];
                if (operation != null && !string.IsNullOrWhiteSpace(operation.targetPath))
                    paths.Add(RefactorMigrationPaths.NormalizeProjectPath(operation.targetPath));
            }
            return paths.Count;
        }

        private static void ValidateManifestPaths(RefactorMigrationManifest manifest)
        {
            if (manifest.requiredFiles != null)
            {
                for (int i = 0; i < manifest.requiredFiles.Length; i++)
                {
                    RequiredFileSpec required = manifest.requiredFiles[i];
                    if (required != null && !RefactorMigrationPaths.IsSafeAssetPath(required.path))
                        throw new InvalidDataException($"manifest.requiredFiles[{i}].path is unsafe: {required.path}");
                }
            }

            if (manifest.assetOperations != null)
            {
                for (int i = 0; i < manifest.assetOperations.Length; i++)
                {
                    SerializedPropertyOperation operation = manifest.assetOperations[i];
                    if (operation != null && !RefactorMigrationPaths.IsSafeAssetPath(operation.targetPath))
                        throw new InvalidDataException($"manifest.assetOperations[{i}].targetPath is unsafe: {operation.targetPath}");
                }
            }

            if (manifest.prefabOperations != null)
            {
                for (int i = 0; i < manifest.prefabOperations.Length; i++)
                {
                    PrefabOperation operation = manifest.prefabOperations[i];
                    if (operation != null && !RefactorMigrationPaths.IsSafeAssetPath(operation.prefabPath))
                        throw new InvalidDataException($"manifest.prefabOperations[{i}].prefabPath is unsafe: {operation.prefabPath}");
                }
            }

            if (manifest.deleteAfterCompile != null)
            {
                for (int i = 0; i < manifest.deleteAfterCompile.Length; i++)
                {
                    if (!RefactorMigrationPaths.IsSafeAssetPath(manifest.deleteAfterCompile[i]))
                        throw new InvalidDataException($"manifest.deleteAfterCompile[{i}] is unsafe: {manifest.deleteAfterCompile[i]}");
                }
            }
        }

        private static RefactorMigrationManifest CloneManifest(RefactorMigrationManifest source)
        {
            string json = JsonUtility.ToJson(source, false);
            RefactorMigrationManifest clone = JsonUtility.FromJson<RefactorMigrationManifest>(json);
            if (clone == null)
                throw new InvalidDataException("Failed to clone migration manifest.");
            return clone;
        }

        private static void ApplyGeneratedInstallFiles(RefactorMigrationManifest manifest, List<ResolvedStageFile> files)
        {
            manifest.installFiles = files
                .Where(file => !string.IsNullOrEmpty(file.DestinationPath))
                .Select(file => new InstallFileSpec
                {
                    sourcePath = file.PackagePath,
                    destinationPath = file.DestinationPath
                })
                .ToArray();
        }

        private static void ApplyGeneratedCSharpHandler(
            RefactorMigrationManifest manifest,
            RefactorMigrationCSharpOperationSpec[] operations)
        {
            if (operations == null || operations.Length == 0)
                return;

            var handlers = new List<MigrationHandlerSpec>(manifest.handlers ?? Array.Empty<MigrationHandlerSpec>());
            for (int i = 0; i < handlers.Count; i++)
            {
                MigrationHandlerSpec existing = handlers[i];
                if (existing == null ||
                    !string.Equals(existing.id, RefactorMigrationCSharpOperationsHandler.HandlerId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.Equals(existing.inputPath, CSharpOperationsArchivePath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "manifest.handlers already contains the generic C# handler with a different inputPath.");
                }
                manifest.handlers = handlers.ToArray();
                return;
            }

            handlers.Add(new MigrationHandlerSpec
            {
                id = RefactorMigrationCSharpOperationsHandler.HandlerId,
                inputPath = CSharpOperationsArchivePath
            });
            manifest.handlers = handlers.ToArray();
        }

        private static int ApplyCapturedCSharpRequiredFiles(
            RefactorMigrationManifest manifest,
            RefactorMigrationCSharpOperationSpec[] operations)
        {
            if (operations == null || operations.Length == 0)
                return 0;

            var required = new List<RequiredFileSpec>(manifest.requiredFiles ?? Array.Empty<RequiredFileSpec>());
            var byPath = new Dictionary<string, RequiredFileSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < required.Count; i++)
            {
                RequiredFileSpec existing = required[i];
                if (existing == null)
                    continue;
                string normalized = RefactorMigrationPaths.NormalizeProjectPath(existing.path);
                if (!byPath.ContainsKey(normalized))
                    byPath.Add(normalized, existing);
            }

            int added = 0;
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < operations.Length; i++)
            {
                RefactorMigrationCSharpOperationSpec operation = operations[i];
                if (operation == null)
                    continue;

                string targetPath = RefactorMigrationPaths.NormalizeProjectPath(operation.targetPath);
                if (!seenTargets.Add(targetPath))
                    continue;

                string absoluteTarget = RefactorMigrationPaths.ToAbsoluteProjectPath(targetPath);
                if (!File.Exists(absoluteTarget))
                    throw new FileNotFoundException("C# operation target does not exist.", absoluteTarget);

                string sha = RefactorMigrationHash.ComputeSha256(absoluteTarget);
                if (byPath.TryGetValue(targetPath, out RequiredFileSpec existing))
                {
                    if (string.IsNullOrWhiteSpace(existing.sha256))
                    {
                        existing.sha256 = sha;
                        added++;
                    }
                    else if (!string.Equals(existing.sha256, sha, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"Required-file SHA256 conflicts with the current C# operation target {targetPath}. " +
                            $"Manifest={existing.sha256}, actual={sha}.");
                    }
                    continue;
                }

                var generated = new RequiredFileSpec
                {
                    path = targetPath,
                    sha256 = sha
                };
                required.Add(generated);
                byPath.Add(targetPath, generated);
                added++;
            }

            manifest.requiredFiles = required.ToArray();
            return added;
        }

        private static int ApplyCapturedRequiredFiles(RefactorMigrationManifest manifest, List<ResolvedStageFile> files)
        {
            var required = new List<RequiredFileSpec>(manifest.requiredFiles ?? Array.Empty<RequiredFileSpec>());
            var byPath = new Dictionary<string, RequiredFileSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < required.Count; i++)
            {
                RequiredFileSpec existing = required[i];
                if (existing == null)
                    continue;
                string normalized = RefactorMigrationPaths.NormalizeProjectPath(existing.path);
                if (!byPath.ContainsKey(normalized))
                    byPath.Add(normalized, existing);
            }

            int added = 0;
            foreach (ResolvedStageFile file in files)
            {
                if (!file.RequireDestinationSha256)
                    continue;

                string absoluteDestination = RefactorMigrationPaths.ToAbsoluteProjectPath(file.DestinationPath);
                if (!File.Exists(absoluteDestination))
                    throw new FileNotFoundException("Destination SHA256 precondition requested but destination file does not exist.", absoluteDestination);

                string sha = RefactorMigrationHash.ComputeSha256(absoluteDestination);
                if (byPath.TryGetValue(file.DestinationPath, out RequiredFileSpec existing))
                {
                    if (string.IsNullOrWhiteSpace(existing.sha256))
                    {
                        existing.sha256 = sha;
                        added++;
                    }
                    else if (!string.Equals(existing.sha256, sha, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"Required-file SHA256 conflicts with captured destination hash for {file.DestinationPath}. " +
                            $"Manifest={existing.sha256}, actual={sha}.");
                    }
                    continue;
                }

                var generated = new RequiredFileSpec
                {
                    path = file.DestinationPath,
                    sha256 = sha
                };
                required.Add(generated);
                byPath.Add(file.DestinationPath, generated);
                added++;
            }

            manifest.requiredFiles = required.ToArray();
            return added;
        }

        private static string NormalizePackagePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;
            if (Path.IsPathRooted(path))
                throw new InvalidDataException("packagePath must be relative: " + path);

            string normalized = path.Replace('\\', '/').TrimStart('/');
            if (normalized.IndexOf("../", StringComparison.Ordinal) >= 0 || normalized.EndsWith("/..", StringComparison.Ordinal))
                throw new InvalidDataException("Unsafe packagePath: " + path);
            if (normalized.IndexOf(':') >= 0)
                throw new InvalidDataException("Unsafe packagePath: " + path);
            if (IsReservedPackagePath(normalized))
                throw new InvalidDataException("packagePath is reserved by the builder: " + path);
            return normalized;
        }

        private static bool IsReservedPackagePath(string normalized)
        {
            return string.Equals(normalized, "manifest.json", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "README.txt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, SourceSpecArchivePath, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, BuildReportArchivePath, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, CSharpOperationsArchivePath, StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildAutomaticPackagePath(int index, string absoluteSource)
        {
            string extension = Path.GetExtension(absoluteSource);
            return "Files/f" + index.ToString("D4") + extension;
        }

        private static string BuildSummary(
            string stageSpecPath,
            string outputPath,
            RefactorMigrationManifest manifest,
            List<ResolvedStageFile> files,
            int csharpOperationCount,
            int autoRequiredCount)
        {
            var builder = new StringBuilder();
            builder.AppendLine("Migration Authoring Build");
            builder.AppendLine();
            builder.AppendLine($"Stage: {manifest.stageId} {manifest.stageVersion}");
            builder.AppendLine($"Source spec: {Path.GetFileName(stageSpecPath)}");
            builder.AppendLine($"Output: {Path.GetFileName(outputPath)}");
            builder.AppendLine($"Unity: {Application.unityVersion}");
            builder.AppendLine($"Package files: {files.Count}");
            builder.AppendLine($"Install files: {files.Count(file => !string.IsNullOrEmpty(file.DestinationPath))}");
            builder.AppendLine($"C# operations: {csharpOperationCount}");
            builder.AppendLine($"Captured SHA preconditions: {autoRequiredCount}");
            return builder.ToString();
        }

        private static string BuildPackageReadme(RefactorMigrationManifest manifest)
        {
            var builder = new StringBuilder();
            builder.AppendLine("Refactor Migration package");
            builder.AppendLine();
            builder.AppendLine($"Stage: {manifest.stageId} {manifest.stageVersion}");
            builder.AppendLine(manifest.description ?? string.Empty);
            builder.AppendLine();
            builder.AppendLine("This package was generated from a .stage.json authoring spec.");
            builder.AppendLine("manifest.json remains the runtime source consumed by RefactorMigrationRunner.");
            builder.AppendLine("Migration/source.stage.json is provenance only and is not executed by the runner.");
            builder.AppendLine("Declarative csharpOperations are compiled into Migration/csharp-operations.json and executed by the permanent generic handler.");
            return builder.ToString();
        }

        private static void WriteText(ZipArchive archive, string path, string text)
        {
            ZipArchiveEntry entry = CreateDeterministicEntry(archive, path);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                writer.Write(text ?? string.Empty);
        }

        private static void WriteFile(ZipArchive archive, string absolutePath, string packagePath)
        {
            ZipArchiveEntry entry = CreateDeterministicEntry(archive, packagePath);
            using (Stream input = File.OpenRead(absolutePath))
            using (Stream output = entry.Open())
                input.CopyTo(output);
        }

        private static ZipArchiveEntry CreateDeterministicEntry(ZipArchive archive, string path)
        {
            ZipArchiveEntry entry = archive.CreateEntry(path, System.IO.Compression.CompressionLevel.Optimal);
            entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return entry;
        }

        private static void TryDeleteFailedPackage(string outputPath)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(outputPath) && File.Exists(outputPath))
                    File.Delete(outputPath);
            }
            catch
            {
                // Preserve the original Dry Run failure as the actionable error.
            }
        }

        private static string GetUnityMajorMinorPrefix()
        {
            string version = Application.unityVersion ?? string.Empty;
            int firstDot = version.IndexOf('.');
            if (firstDot < 0)
                return version;
            int secondDot = version.IndexOf('.', firstDot + 1);
            return secondDot < 0 ? version : version.Substring(0, secondDot);
        }

        private sealed class ResolvedStageFile
        {
            public string SourceRelativePath;
            public string AbsoluteSourcePath;
            public string PackagePath;
            public string DestinationPath;
            public bool RequireDestinationSha256;
        }
    }
}
#endif
