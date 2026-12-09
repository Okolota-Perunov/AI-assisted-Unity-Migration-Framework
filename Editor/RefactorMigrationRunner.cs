#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationRunner
    {
        private const string PhaseAfterInstallCompile = "after_install_compile";
        private const string PhaseAfterDeleteCompile = "after_delete_compile";
        private const string PhaseFailed = "failed";
        private const string PhaseCompleted = "completed";

        public static bool HasPendingMigration => File.Exists(RefactorMigrationPaths.PendingStatePath);

        public static PendingMigrationState LoadPendingState()
        {
            return RefactorMigrationJson.Read<PendingMigrationState>(RefactorMigrationPaths.PendingStatePath);
        }

        public static string DryRun(string packagePath)
        {
            try
            {
                using (RefactorMigrationPackage package = RefactorMigrationPackage.Open(packagePath, false))
                {
                    var report = new MigrationReportBuilder(package.Manifest.stageId, package.Manifest.stageVersion);
                    RunPreflight(package, report);
                    RefactorMigrationOperations.PreviewAssets(package.Manifest, report);
                    RefactorMigrationOperations.PreviewPrefabs(package.Manifest, report);
                    PreviewInstallAndDelete(package, report);
                    PreviewHandlers(package, report, handlersMayBeInstalledLater: true);
                    CollectHandlerAffectedPaths(package, report);
                    report.Complete(report.HasErrors ? "dry_run_failed" : "dry_run_ok");
                    SaveReport(report.Report);
                    return report.ToDisplayText();
                }
            }
            catch (Exception exception)
            {
                return $"Dry run failed:\n{exception}";
            }
        }

        public static string BeginApply(string packagePath)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return "Cannot apply migration while entering or running Play Mode.";
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                return "Cannot apply migration while Unity is compiling or updating assets.";
            if (HasPendingMigration)
                return "A migration is already pending. Resume it or rollback before starting another stage.";

            RefactorMigrationPackage package = null;
            MigrationReportBuilder report = null;
            try
            {
                package = RefactorMigrationPackage.Open(packagePath, true);
                RefactorMigrationManifest manifest = package.Manifest;
                report = new MigrationReportBuilder(manifest.stageId, manifest.stageVersion);
                RunPreflight(package, report);
                RefactorMigrationOperations.PreviewAssets(manifest, report);
                RefactorMigrationOperations.PreviewPrefabs(manifest, report);
                PreviewHandlers(package, report, handlersMayBeInstalledLater: true);
                List<string> handlerAffectedPaths = CollectHandlerAffectedPaths(package, report);

                if (report.HasErrors)
                {
                    report.Complete("preflight_failed");
                    SaveReport(report.Report);
                    TryDeleteDirectory(package.ExtractedRoot);
                    return report.ToDisplayText();
                }

                string backupPath = RefactorMigrationBackupService.CreateBackup(
                    CreateBackupManifest(manifest, handlerAffectedPaths),
                    report);
                string reportPath = CreateReportPath(manifest.stageId);
                var state = new PendingMigrationState
                {
                    stageId = manifest.stageId,
                    stageVersion = manifest.stageVersion,
                    phase = PhaseAfterInstallCompile,
                    extractedPackageRoot = package.ExtractedRoot,
                    originalPackagePath = packagePath,
                    backupZipPath = backupPath,
                    reportPath = reportPath,
                    startedAtUtc = report.Report.startedAtUtc,
                    lastMessage = "Installing package files and waiting for compilation."
                };

                InstallFiles(package, report);
                WritePendingState(state);
                report.Info("Migration", state.lastMessage);
                SaveReportToPath(report.Snapshot("pending_install_compile"), reportPath, "pending_install_compile");

                AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
                CompilationPipeline.RequestScriptCompilation();
                EditorApplication.delayCall += ResumePendingIfPossible;
                return report.ToDisplayText();
            }
            catch (Exception exception)
            {
                if (report == null)
                    return exception.ToString();

                report.Error("Migration", exception.ToString());
                report.Complete("apply_start_failed");
                SaveReport(report.Report);
                return report.ToDisplayText();
            }
        }

        public static void ResumePendingIfPossible()
        {
            if (!HasPendingMigration)
                return;

            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += ResumePendingIfPossible;
                return;
            }

            PendingMigrationState state = LoadPendingState();
            if (state == null)
            {
                Debug.LogError("[Refactor Migration] Pending state cannot be parsed.");
                return;
            }

            if (state.phase == PhaseFailed || state.phase == PhaseCompleted)
                return;

            var report = new MigrationReportBuilder(state.stageId, state.stageVersion, state.startedAtUtc);
            try
            {
                if (EditorUtility.scriptCompilationFailed)
                {
                    FailState(state, report, "Unity script compilation failed. Legacy files were not deleted.");
                    return;
                }

                using (RefactorMigrationPackage package = RefactorMigrationPackage.OpenExtracted(
                           state.extractedPackageRoot,
                           state.originalPackagePath))
                {
                    if (state.phase == PhaseAfterInstallCompile)
                    {
                        ApplyAfterInstallCompile(package, state, report);
                        return;
                    }

                    if (state.phase == PhaseAfterDeleteCompile)
                    {
                        CompleteAfterDeleteCompile(package, state, report);
                        return;
                    }

                    FailState(state, report, $"Unknown pending phase: {state.phase}");
                }
            }
            catch (Exception exception)
            {
                FailState(state, report, exception.ToString());
            }
        }

        public static string RollbackLast()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                return "Cannot rollback while Unity is playing, compiling or updating assets.";

            var report = new MigrationReportBuilder("rollback", string.Empty);
            PendingMigrationState pending = HasPendingMigration ? LoadPendingState() : null;
            bool success;

            if (pending != null)
            {
                if (string.IsNullOrWhiteSpace(pending.backupZipPath))
                {
                    report.Error(
                        "Rollback",
                        $"Pending stage {pending.stageId} {pending.stageVersion} does not contain its transaction backup path. Refusing to use an unrelated last-backup pointer.");
                    success = false;
                }
                else
                {
                    report.Info(
                        "Rollback",
                        $"Using the exact transaction backup recorded for pending stage {pending.stageId} {pending.stageVersion}.",
                        pending.backupZipPath);
                    success = RefactorMigrationBackupService.Rollback(pending.backupZipPath, report);
                }
            }
            else
            {
                report.Info("Rollback", "No pending stage exists; using the last verified backup pointer.");
                success = RefactorMigrationBackupService.RollbackLast(report);
            }

            if (success && pending != null)
            {
                TryDeleteDirectory(pending.extractedPackageRoot);
                if (File.Exists(RefactorMigrationPaths.PendingStatePath))
                    File.Delete(RefactorMigrationPaths.PendingStatePath);
            }
            else if (!success && pending != null)
            {
                report.Info(
                    "Rollback",
                    "Rollback did not fully complete. Pending state and extracted package were intentionally preserved for a retry.",
                    pending.backupZipPath);
            }

            report.Complete(success && !report.HasErrors ? "rollback_ok" : "rollback_failed");
            SaveReport(report.Report);
            return report.ToDisplayText();
        }

        public static string ReadLastReportText()
        {
            if (!File.Exists(RefactorMigrationPaths.LastReportPointerPath))
                return "No migration report exists yet.";

            string path = File.ReadAllText(RefactorMigrationPaths.LastReportPointerPath).Trim();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return "Last report file is missing.";

            MigrationReport report = RefactorMigrationJson.Read<MigrationReport>(path);
            if (report == null)
                return File.ReadAllText(path);

            var builder = new StringBuilder();
            builder.AppendLine($"Stage: {report.stageId} {report.stageVersion}");
            builder.AppendLine($"Status: {report.status}");
            builder.AppendLine($"Info: {report.infoCount}, Changes: {report.changeCount}, Warnings: {report.warningCount}, Errors: {report.errorCount}");
            builder.AppendLine();
            if (report.entries != null)
            {
                foreach (MigrationReportEntry entry in report.entries)
                {
                    builder.Append('[').Append(entry.severity?.ToUpperInvariant()).Append("] ");
                    builder.Append(entry.category).Append(": ").Append(entry.message);
                    if (!string.IsNullOrEmpty(entry.path))
                        builder.Append(" — ").Append(entry.path);
                    builder.AppendLine();
                }
            }
            return builder.ToString();
        }

        private static void ApplyAfterInstallCompile(
            RefactorMigrationPackage package,
            PendingMigrationState state,
            MigrationReportBuilder report)
        {
            RunPreflight(package, report, ignoreAlreadyInstalledHashMismatch: true);
            if (report.HasErrors)
            {
                FailState(state, report, "Preflight failed after package file installation.");
                return;
            }

            RefactorMigrationOperations.ApplyAssets(package.Manifest, report);
            RefactorMigrationOperations.ApplyPrefabs(package.Manifest, report);
            ApplyHandlers(package, report);
            ValidateHandlers(package, report);
            AssetDatabase.SaveAssets();

            if (report.HasErrors)
            {
                FailState(state, report, "Asset/prefab migration or handler validation failed. Legacy files were not deleted.");
                return;
            }

            state.phase = PhaseAfterDeleteCompile;
            state.lastMessage = "Asset migration succeeded. Deleting legacy assets and waiting for final compilation.";
            WritePendingState(state);

            DeleteLegacyFiles(package.Manifest, report);
            AssetDatabase.SaveAssets();
            SaveReportToPath(report.Snapshot("pending_delete_compile"), state.reportPath, "pending_delete_compile");

            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
            CompilationPipeline.RequestScriptCompilation();
            EditorApplication.delayCall += ResumePendingIfPossible;
        }

        private static void CompleteAfterDeleteCompile(
            RefactorMigrationPackage package,
            PendingMigrationState state,
            MigrationReportBuilder report)
        {
            RunFinalValidation(package.Manifest, report);
            if (report.HasErrors)
            {
                FailState(state, report, "Final validation failed.");
                return;
            }

            state.phase = PhaseCompleted;
            state.lastMessage = "Migration completed successfully.";
            report.Info("Migration", state.lastMessage);
            report.Complete("completed");
            SaveReportToPath(report.Report, state.reportPath, "completed");

            TryDeleteDirectory(state.extractedPackageRoot);
            if (File.Exists(RefactorMigrationPaths.PendingStatePath))
                File.Delete(RefactorMigrationPaths.PendingStatePath);

            Debug.Log($"[Refactor Migration] Stage {state.stageId} completed successfully. Report: {state.reportPath}");
        }

        private static void RunPreflight(
            RefactorMigrationPackage package,
            MigrationReportBuilder report,
            bool ignoreAlreadyInstalledHashMismatch = false)
        {
            RefactorMigrationManifest manifest = package.Manifest;
            if (manifest.formatVersion != 1)
                report.Error("Preflight", $"Unsupported manifest format version: {manifest.formatVersion}");
            if (string.IsNullOrWhiteSpace(manifest.stageId))
                report.Error("Preflight", "stageId is required.");
            if (!string.IsNullOrEmpty(manifest.unityVersionPrefix) &&
                !Application.unityVersion.StartsWith(manifest.unityVersionPrefix, StringComparison.OrdinalIgnoreCase))
            {
                report.Error("Preflight", $"Unity version mismatch. Required prefix '{manifest.unityVersionPrefix}', current '{Application.unityVersion}'.");
            }

            if (manifest.requiredFiles != null)
            {
                foreach (RequiredFileSpec required in manifest.requiredFiles)
                {
                    if (required == null)
                        continue;
                    string projectPath = RefactorMigrationPaths.NormalizeProjectPath(required.path);
                    if (!RefactorMigrationPaths.IsSafeAssetPath(projectPath))
                    {
                        report.Error("Preflight", "Unsafe required file path.", required.path);
                        continue;
                    }

                    string absolute = RefactorMigrationPaths.ToAbsoluteProjectPath(projectPath);
                    if (!File.Exists(absolute))
                    {
                        report.Error("Preflight", "Required file is missing.", projectPath);
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(required.sha256))
                    {
                        string actual = RefactorMigrationHash.ComputeSha256(absolute);
                        if (!string.Equals(actual, required.sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            if (ignoreAlreadyInstalledHashMismatch && IsInstallDestination(manifest, projectPath))
                                report.Warning("Preflight", "Required file hash changed because the package has already installed this path.", projectPath);
                            else
                                report.Error("Preflight", $"SHA256 mismatch. Expected {required.sha256}, actual {actual}.", projectPath);
                        }
                    }
                }
            }

            if (manifest.requiredTypes != null)
            {
                foreach (string typeName in manifest.requiredTypes)
                {
                    if (RefactorMigrationTypeResolver.Resolve(typeName) == null)
                        report.Error("Preflight", $"Required type cannot be resolved: {typeName}");
                }
            }

            if (manifest.installFiles != null)
            {
                foreach (InstallFileSpec install in manifest.installFiles)
                {
                    if (install == null)
                        continue;
                    if (!RefactorMigrationPaths.IsSafeAssetPath(install.destinationPath))
                        report.Error("Preflight", "Unsafe install destination.", install.destinationPath);
                    try
                    {
                        string source = package.ResolvePackageFile(install.sourcePath);
                        if (!File.Exists(source))
                            report.Error("Preflight", "Package install source is missing.", install.sourcePath);
                    }
                    catch (Exception exception)
                    {
                        report.Error("Preflight", exception.Message, install.sourcePath);
                    }
                }
            }

            report.Info("Preflight", "Preflight completed.");
        }

        private static bool IsInstallDestination(RefactorMigrationManifest manifest, string path)
        {
            return manifest.installFiles != null && manifest.installFiles.Any(file =>
                file != null && string.Equals(
                    RefactorMigrationPaths.NormalizeProjectPath(file.destinationPath),
                    path,
                    StringComparison.OrdinalIgnoreCase));
        }

        private static void PreviewInstallAndDelete(RefactorMigrationPackage package, MigrationReportBuilder report)
        {
            if (package.Manifest.installFiles != null)
            {
                foreach (InstallFileSpec file in package.Manifest.installFiles)
                {
                    if (file != null)
                        report.Change("Install preview", $"Install '{file.sourcePath}'.", file.destinationPath);
                }
            }

            if (package.Manifest.deleteAfterCompile != null)
            {
                foreach (string path in package.Manifest.deleteAfterCompile)
                    report.Change("Delete preview", "Delete after successful migration compile.", path);
            }
        }

        private static List<string> CollectHandlerAffectedPaths(
            RefactorMigrationPackage package,
            MigrationReportBuilder report)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (package.Manifest.handlers == null || package.Manifest.handlers.Length == 0)
                return result.ToList();

            var context = new RefactorMigrationContext(package, report, true);
            foreach (MigrationHandlerSpec spec in package.Manifest.handlers)
            {
                if (spec == null)
                    continue;

                IRefactorMigrationHandler handler = RefactorMigrationHandlerRegistry.Resolve(spec.id);
                if (handler == null)
                {
                    report.Info(
                        "Backup discovery",
                        $"Handler '{spec.id}' is not loaded yet; it cannot contribute dynamic backup paths before installation.");
                    continue;
                }

                MethodInfo method = handler.GetType().GetMethod(
                    "GetAffectedProjectPaths",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(RefactorMigrationContext), typeof(string) },
                    null);

                if (method == null || !typeof(IEnumerable<string>).IsAssignableFrom(method.ReturnType))
                    continue;

                IEnumerable<string> paths;
                try
                {
                    paths = method.Invoke(handler, new object[] { context, spec.inputPath }) as IEnumerable<string>;
                }
                catch (TargetInvocationException exception)
                {
                    Exception cause = exception.InnerException ?? exception;
                    report.Error("Backup discovery", $"Handler '{spec.id}' failed to discover affected paths: {cause}");
                    continue;
                }
                catch (Exception exception)
                {
                    report.Error("Backup discovery", $"Handler '{spec.id}' failed to discover affected paths: {exception}");
                    continue;
                }

                if (paths == null)
                    continue;

                foreach (string rawPath in paths)
                {
                    string path = RefactorMigrationPaths.NormalizeProjectPath(rawPath);
                    if (string.IsNullOrEmpty(path))
                        continue;
                    if (!RefactorMigrationPaths.IsSafeAssetPath(path))
                    {
                        report.Error("Backup discovery", "Handler returned an unsafe affected path.", rawPath);
                        continue;
                    }

                    result.Add(path);
                }
            }

            if (result.Count > 0)
                report.Info("Backup discovery", $"Handlers contributed {result.Count} project path(s) to the transaction backup.");

            return result.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static RefactorMigrationManifest CreateBackupManifest(
            RefactorMigrationManifest manifest,
            IEnumerable<string> additionalPaths)
        {
            string[] paths = additionalPaths == null
                ? Array.Empty<string>()
                : additionalPaths
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            if (paths.Length == 0)
                return manifest;

            InstallFileSpec[] originalInstallFiles = manifest.installFiles ?? Array.Empty<InstallFileSpec>();
            InstallFileSpec[] backupOnlyEntries = paths
                .Select(path => new InstallFileSpec
                {
                    sourcePath = string.Empty,
                    destinationPath = path
                })
                .ToArray();

            return new RefactorMigrationManifest
            {
                formatVersion = manifest.formatVersion,
                stageId = manifest.stageId,
                stageVersion = manifest.stageVersion,
                description = manifest.description,
                projectId = manifest.projectId,
                unityVersionPrefix = manifest.unityVersionPrefix,
                requiredFiles = manifest.requiredFiles,
                requiredTypes = manifest.requiredTypes,
                installFiles = originalInstallFiles.Concat(backupOnlyEntries).ToArray(),
                assetOperations = manifest.assetOperations,
                prefabOperations = manifest.prefabOperations,
                handlers = manifest.handlers,
                deleteAfterCompile = manifest.deleteAfterCompile,
                finalValidation = manifest.finalValidation
            };
        }

        private static void PreviewHandlers(
            RefactorMigrationPackage package,
            MigrationReportBuilder report,
            bool handlersMayBeInstalledLater = false)
        {
            if (package.Manifest.handlers == null)
                return;

            var context = new RefactorMigrationContext(package, report, true);
            foreach (MigrationHandlerSpec spec in package.Manifest.handlers)
            {
                if (spec == null)
                    continue;
                IRefactorMigrationHandler handler = RefactorMigrationHandlerRegistry.Resolve(spec.id);
                if (handler == null)
                {
                    if (handlersMayBeInstalledLater)
                        report.Info("Handler preview", $"Handler '{spec.id}' is not loaded yet and may be installed by this package.");
                    else
                        report.Error("Handler preview", $"Handler not found: {spec.id}");
                    continue;
                }

                handler.Preview(context, spec.inputPath);
            }
        }

        private static void ApplyHandlers(RefactorMigrationPackage package, MigrationReportBuilder report)
        {
            if (package.Manifest.handlers == null)
                return;

            var context = new RefactorMigrationContext(package, report, false);
            foreach (MigrationHandlerSpec spec in package.Manifest.handlers)
            {
                if (spec == null)
                    continue;
                IRefactorMigrationHandler handler = RefactorMigrationHandlerRegistry.Resolve(spec.id);
                if (handler == null)
                {
                    report.Error("Handler", $"Handler not found after package compilation: {spec.id}");
                    continue;
                }
                handler.Apply(context, spec.inputPath);
            }
        }

        private static void ValidateHandlers(RefactorMigrationPackage package, MigrationReportBuilder report)
        {
            if (package.Manifest.handlers == null)
                return;

            var context = new RefactorMigrationContext(package, report, false);
            foreach (MigrationHandlerSpec spec in package.Manifest.handlers)
            {
                if (spec == null)
                    continue;
                IRefactorMigrationHandler handler = RefactorMigrationHandlerRegistry.Resolve(spec.id);
                if (handler == null)
                {
                    report.Error("Handler validation", $"Handler not found: {spec.id}");
                    continue;
                }
                handler.Validate(context, spec.inputPath);
            }
        }

        private static void InstallFiles(RefactorMigrationPackage package, MigrationReportBuilder report)
        {
            if (package.Manifest.installFiles == null || package.Manifest.installFiles.Length == 0)
            {
                report.Info("Install", "Package contains no files to install.");
                return;
            }

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (InstallFileSpec file in package.Manifest.installFiles)
                {
                    if (file == null)
                        continue;
                    string source = package.ResolvePackageFile(file.sourcePath);
                    string destinationPath = RefactorMigrationPaths.NormalizeProjectPath(file.destinationPath);
                    string destination = RefactorMigrationPaths.ToAbsoluteProjectPath(destinationPath);
                    string directory = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);
                    File.Copy(source, destination, true);
                    report.Change("Install", "Installed package file.", destinationPath);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
        }

        private static void DeleteLegacyFiles(RefactorMigrationManifest manifest, MigrationReportBuilder report)
        {
            if (manifest.deleteAfterCompile == null)
                return;

            foreach (string rawPath in manifest.deleteAfterCompile)
            {
                string path = RefactorMigrationPaths.NormalizeProjectPath(rawPath);
                if (!RefactorMigrationPaths.IsSafeAssetPath(path))
                {
                    report.Error("Delete", "Unsafe delete path.", rawPath);
                    continue;
                }

                if (!AssetDatabase.DeleteAsset(path))
                {
                    if (File.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(path)))
                        report.Error("Delete", "AssetDatabase.DeleteAsset returned false.", path);
                    else
                        report.Warning("Delete", "Legacy asset was already absent.", path);
                    continue;
                }

                report.Change("Delete", "Deleted asset and its .meta through AssetDatabase.", path);
            }
        }

        private static void RunFinalValidation(RefactorMigrationManifest manifest, MigrationReportBuilder report)
        {
            FinalValidationSpec validation = manifest.finalValidation ?? new FinalValidationSpec();

            ValidateRequiredPaths(validation.requiredPaths, report);
            ValidateForbiddenPaths(validation.forbiddenPaths, report);
            ValidateRequiredTypes(validation.requiredTypes, report);
            ValidateForbiddenTypes(validation.forbiddenTypes, report);
            ValidateMissingScripts(validation.missingScriptCheckPrefabs, report);

            if (EditorUtility.scriptCompilationFailed)
                report.Error("Validation", "Unity reports script compilation errors.");
            else
                report.Info("Validation", "Unity script compilation succeeded.");
        }

        private static void ValidateRequiredPaths(IEnumerable<string> paths, MigrationReportBuilder report)
        {
            if (paths == null)
                return;
            foreach (string raw in paths)
            {
                string path = RefactorMigrationPaths.NormalizeProjectPath(raw);
                if (!RefactorMigrationPaths.IsSafeAssetPath(path) ||
                    !File.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(path)))
                    report.Error("Validation", "Required path is missing.", raw);
                else
                    report.Info("Validation", "Required path exists.", path);
            }
        }

        private static void ValidateForbiddenPaths(IEnumerable<string> paths, MigrationReportBuilder report)
        {
            if (paths == null)
                return;
            foreach (string raw in paths)
            {
                string path = RefactorMigrationPaths.NormalizeProjectPath(raw);
                if (RefactorMigrationPaths.IsSafeAssetPath(path) &&
                    File.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(path)))
                    report.Error("Validation", "Forbidden path still exists.", path);
                else
                    report.Info("Validation", "Forbidden path is absent.", path);
            }
        }

        private static void ValidateRequiredTypes(IEnumerable<string> types, MigrationReportBuilder report)
        {
            if (types == null)
                return;
            foreach (string typeName in types)
            {
                if (RefactorMigrationTypeResolver.Resolve(typeName) == null)
                    report.Error("Validation", $"Required type cannot be resolved: {typeName}");
                else
                    report.Info("Validation", $"Required type is available: {typeName}");
            }
        }

        private static void ValidateForbiddenTypes(IEnumerable<string> types, MigrationReportBuilder report)
        {
            if (types == null)
                return;
            foreach (string typeName in types)
            {
                if (RefactorMigrationTypeResolver.Resolve(typeName) != null)
                    report.Error("Validation", $"Forbidden legacy type is still available: {typeName}");
                else
                    report.Info("Validation", $"Forbidden type is absent: {typeName}");
            }
        }

        private static void ValidateMissingScripts(IEnumerable<string> prefabPaths, MigrationReportBuilder report)
        {
            if (prefabPaths == null)
                return;

            foreach (string raw in prefabPaths)
            {
                string path = RefactorMigrationPaths.NormalizeProjectPath(raw);
                GameObject root = null;
                try
                {
                    root = PrefabUtility.LoadPrefabContents(path);
                    if (root == null)
                    {
                        report.Error("Validation", "Prefab cannot be loaded for missing-script check.", path);
                        continue;
                    }

                    int missing = 0;
                    foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
                        missing += GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject);

                    if (missing > 0)
                        report.Error("Validation", $"Prefab contains {missing} missing script component(s).", path);
                    else
                        report.Info("Validation", "Prefab has no missing scripts.", path);
                }
                catch (Exception exception)
                {
                    report.Error("Validation", exception.Message, path);
                }
                finally
                {
                    if (root != null)
                        PrefabUtility.UnloadPrefabContents(root);
                }
            }
        }

        private static void FailState(PendingMigrationState state, MigrationReportBuilder report, string message)
        {
            state.phase = PhaseFailed;
            state.lastMessage = message;
            WritePendingState(state);
            report.Error("Migration", message);
            report.Complete("failed");
            SaveReportToPath(report.Report, state.reportPath, "failed");
            Debug.LogError(
                $"[Refactor Migration] Stage {state.stageId} failed. Rollback is available. {message}\n" +
                report.ToDisplayText());
        }

        private static void WritePendingState(PendingMigrationState state)
        {
            RefactorMigrationPaths.EnsureDirectories();
            RefactorMigrationJson.Write(RefactorMigrationPaths.PendingStatePath, state);
        }

        private static string CreateReportPath(string stageId)
        {
            RefactorMigrationPaths.EnsureDirectories();
            return Path.Combine(
                RefactorMigrationPaths.ReportsRoot,
                $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{RefactorMigrationPaths.SanitizeFileName(stageId)}_{Guid.NewGuid():N}.json");
        }

        private static void SaveReport(MigrationReport report)
        {
            string path = CreateReportPath(report.stageId);
            SaveReportToPath(report, path, report.status);
        }

        private static void SaveReportToPath(MigrationReport report, string path, string status)
        {
            if (report == null)
                return;
            report.status = status;
            report.entries = report.entries ?? Array.Empty<MigrationReportEntry>();
            RefactorMigrationJson.Write(path, report);
            File.WriteAllText(RefactorMigrationPaths.LastReportPointerPath, path, new UTF8Encoding(false));
        }

        private static void TryDeleteDirectory(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return;
            try
            {
                Directory.Delete(path, true);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Refactor Migration] Cannot remove package cache '{path}': {exception.Message}");
            }
        }
    }
}
#endif