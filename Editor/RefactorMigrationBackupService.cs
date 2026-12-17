#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEditor;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationBackupService
    {
        private const string IndexEntryName = "backup_index.json";
        private const string FilesPrefix = "files/";

        public static string CreateBackup(RefactorMigrationManifest manifest, MigrationReportBuilder report)
        {
            RefactorMigrationPaths.EnsureDirectories();
            string stageName = RefactorMigrationPaths.SanitizeFileName(manifest.stageId);
            string backupPath = Path.Combine(
                RefactorMigrationPaths.BackupsRoot,
                $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{stageName}_{Guid.NewGuid():N}.zip");

            List<string> paths = CollectAffectedPaths(manifest);
            var entries = new List<BackupIndexEntry>(paths.Count);
            var newDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var op in manifest.extendedOperations ?? Array.Empty<ExtendedOperation>())
            {
                if (op == null || op.operation != "create_folder") continue;
                string path = RefactorMigrationPaths.ToAbsoluteProjectPath(op.targetPath);
                if (Directory.Exists(path) || File.Exists(path) || File.Exists(path + ".meta"))
                    throw new InvalidOperationException("Folder target already exists: " + op.targetPath);
                newDirectories.Add(op.targetPath);
            }
            long bytes = 0;
            foreach (string path in paths)
            {
                string absolute = RefactorMigrationPaths.ToAbsoluteProjectPath(path);
                if (Directory.Exists(absolute)) throw new InvalidOperationException("Directory operations are not supported: " + path);
                if (File.Exists(absolute)) bytes += new FileInfo(absolute).Length;
                if (File.Exists(absolute + ".meta")) bytes += new FileInfo(absolute + ".meta").Length;
                for (string dir = Path.GetDirectoryName(path)?.Replace('\\', '/'); !string.IsNullOrEmpty(dir) && dir.StartsWith("Assets/", StringComparison.Ordinal); dir = Path.GetDirectoryName(dir)?.Replace('\\', '/'))
                    if (!Directory.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(dir))) newDirectories.Add(dir);
            }
            foreach (var dir in newDirectories)
            {
                string full = RefactorMigrationPaths.ToAbsoluteProjectPath(dir);
                if (File.Exists(full) || File.Exists(full + ".meta"))
                    throw new InvalidOperationException("New directory conflicts with existing file or orphan metadata: " + dir);
            }
            var drive = new DriveInfo(Path.GetPathRoot(backupPath));
            if (drive.AvailableFreeSpace < bytes * 2 + 32L * 1024 * 1024)
                throw new IOException("Insufficient free disk space for backup and rollback reserve.");

            using (var file = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create, false))
            {
                foreach (string projectPath in paths)
                {
                    string absolute = RefactorMigrationPaths.ToAbsoluteProjectPath(projectPath);
                    string metaAbsolute = absolute + ".meta";
                    bool existed = File.Exists(absolute);
                    bool metaExisted = File.Exists(metaAbsolute);

                    entries.Add(new BackupIndexEntry
                    {
                        projectPath = projectPath,
                        existed = existed,
                        metaExisted = metaExisted
                    });

                    if (existed)
                        AddFile(archive, absolute, FilesPrefix + projectPath);
                    if (metaExisted)
                        AddFile(archive, metaAbsolute, FilesPrefix + projectPath + ".meta");
                }

                var index = new BackupIndex
                {
                    entries = entries.ToArray(),
                    newDirectories = newDirectories.OrderByDescending(x => x.Length).ToArray(),
                    settingsBefore = (manifest.extendedOperations ?? Array.Empty<ExtendedOperation>())
                        .Where(o => o != null && o.operation == "set_project_setting")
                        .GroupBy(o => o.targetPath + ":" + o.propertyPath).Select(g => RefactorMigrationProjectSettings.Snapshot(g.First())).ToArray(),
                    hasBuildScenesSnapshot = paths.Contains("ProjectSettings/EditorBuildSettings.asset"),
                    buildScenesBefore = paths.Contains("ProjectSettings/EditorBuildSettings.asset") ? RefactorMigrationExtended.ReadBuildScenes() : null,
                    stageId = manifest.stageId,
                    createdAtUtc = DateTime.UtcNow.ToString("O")
                };

                ZipArchiveEntry indexEntry = archive.CreateEntry(IndexEntryName, CompressionLevel.Optimal);
                using (var writer = new StreamWriter(indexEntry.Open(), new UTF8Encoding(false)))
                    writer.Write(UnityEngine.JsonUtility.ToJson(index, true));
            }

            ValidateCreatedBackup(backupPath, entries);
            report.Info("Backup", $"Backup created and verified with {entries.Count} tracked project paths.", backupPath);
            return backupPath;
        }

        public static bool RollbackLast(MigrationReportBuilder report)
        {
            if (!File.Exists(RefactorMigrationPaths.LastBackupPointerPath))
            {
                report.Error("Rollback", "No last backup pointer exists.");
                return false;
            }

            string backupPath = File.ReadAllText(RefactorMigrationPaths.LastBackupPointerPath).Trim();
            return Rollback(backupPath, report);
        }

        public static bool Rollback(string backupPath, MigrationReportBuilder report)
        {
            if (string.IsNullOrEmpty(backupPath) || !File.Exists(backupPath))
            {
                report.Error("Rollback", "Backup archive does not exist.", backupPath);
                return false;
            }

            BackupIndex index;
            int failedPathCount = 0;
            int trackedStateCount = 0;

            try
            {
                using (var file = new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(file, ZipArchiveMode.Read, false))
                {
                    ZipArchiveEntry indexEntry = archive.GetEntry(IndexEntryName);
                    if (indexEntry == null)
                    {
                        report.Error("Rollback", "Backup index is missing.", backupPath);
                        return false;
                    }

                    using (var reader = new StreamReader(indexEntry.Open(), Encoding.UTF8))
                        index = UnityEngine.JsonUtility.FromJson<BackupIndex>(reader.ReadToEnd());

                    if (index == null || index.entries == null)
                    {
                        report.Error("Rollback", "Backup index is invalid.", backupPath);
                        return false;
                    }

                    // Reapply live settings before restoring exact file bytes; Unity caches these values.
                    foreach (var setting in index.settingsBefore ?? Array.Empty<ExtendedOperation>())
                        RefactorMigrationProjectSettings.Apply(setting);
                    if ((index.settingsBefore ?? Array.Empty<ExtendedOperation>()).Length > 0) AssetDatabase.SaveAssets();

                    AssetDatabase.StartAssetEditing();
                    try
                    {
                        foreach (BackupIndexEntry entry in index.entries)
                        {
                            if (entry == null || string.IsNullOrWhiteSpace(entry.projectPath))
                            {
                                failedPathCount++;
                                report.Error("Rollback", "Backup contains an invalid tracked path.", backupPath);
                                continue;
                            }

                            trackedStateCount += 2;
                            if (!TryRestoreFileState(archive, entry.projectPath, entry.existed, report))
                                failedPathCount++;
                            if (!(index.newDirectories ?? Array.Empty<string>()).Contains(entry.projectPath, StringComparer.OrdinalIgnoreCase) &&
                                !TryRestoreFileState(archive, entry.projectPath + ".meta", entry.metaExisted, report))
                                failedPathCount++;
                        }
                        foreach (string dir in index.newDirectories ?? Array.Empty<string>())
                        {
                            if (!dir.StartsWith("Assets/", StringComparison.Ordinal)) throw new InvalidDataException("Unsafe backup directory.");
                            string absolute = RefactorMigrationPaths.ToAbsoluteProjectPath(dir);
                            if (Directory.Exists(absolute))
                            {
                                if (Directory.EnumerateFileSystemEntries(absolute).Any())
                                { failedPathCount++; report.Error("Rollback", "New directory contains untracked files; retained.", dir); continue; }
                                Directory.Delete(absolute);
                            }
                            if (File.Exists(absolute + ".meta")) File.Delete(absolute + ".meta");
                        }
                    }
                    finally
                    {
                        AssetDatabase.StopAssetEditing();
                    }
                }
            }
            catch (Exception exception)
            {
                report.Error("Rollback", "Rollback archive could not be processed: " + exception.Message, backupPath);
                return false;
            }

            try
            {
                AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
                foreach (var setting in index.settingsBefore ?? Array.Empty<ExtendedOperation>())
                    RefactorMigrationProjectSettings.Validate(setting);
                if (index.hasBuildScenesSnapshot)
                {
                    try { RefactorMigrationExtended.ValidateBuildScenes(index.buildScenesBefore); }
                    catch (InvalidOperationException)
                    {
                        RefactorMigrationExtended.SetBuildScenes(index.buildScenesBefore);
                        RefactorMigrationExtended.ValidateBuildScenes(index.buildScenesBefore);
                    }
                }
                // Recheck the persisted settings after Refresh (not only the bytes immediately after copying).
                using (var file = File.OpenRead(backupPath))
                using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
                    foreach (var entry in index.entries.Where(e => e.projectPath.StartsWith("ProjectSettings/", StringComparison.Ordinal)))
                    {
                        string current = RefactorMigrationPaths.ToAbsoluteProjectPath(entry.projectPath);
                        if (entry.existed ? !FileMatchesBackup(archive.GetEntry(FilesPrefix + entry.projectPath), current) : File.Exists(current))
                            throw new IOException("Project settings changed during refresh; restart Unity and retry rollback: " + entry.projectPath);
                    }
            }
            catch (Exception exception)
            {
                report.Error("Rollback", "Project files were processed but AssetDatabase.Refresh failed: " + exception.Message);
                return false;
            }

            if (failedPathCount > 0)
            {
                report.Error(
                    "Rollback",
                    $"Rollback is incomplete: {failedPathCount} of {trackedStateCount} tracked file/meta states could not be restored. The backup and pending migration state were kept so rollback can be retried.",
                    backupPath);
                return false;
            }

            report.Change("Rollback", $"Restored and verified backup for stage {index.stageId}.", backupPath);
            return true;
        }

        private static List<string> CollectAffectedPaths(RefactorMigrationManifest manifest)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (manifest.assetOperations != null)
                foreach (SerializedPropertyOperation operation in manifest.assetOperations)
                    AddSafe(paths, operation?.targetPath);

            if (manifest.prefabOperations != null)
                foreach (PrefabOperation operation in manifest.prefabOperations)
                    AddSafe(paths, operation?.prefabPath);

            if (manifest.installFiles != null)
                foreach (InstallFileSpec file in manifest.installFiles)
                    AddSafe(paths, file?.destinationPath);

            if (manifest.deleteAfterCompile != null)
                foreach (string path in manifest.deleteAfterCompile)
                    AddSafe(paths, path);

            return paths.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void AddSafe(HashSet<string> paths, string value)
        {
            string normalized = RefactorMigrationPaths.NormalizeProjectPath(value);
            if (string.IsNullOrEmpty(normalized))
                return;
            if (!RefactorMigrationPaths.IsSafeAssetPath(normalized))
                throw new InvalidOperationException($"Unsafe affected path in manifest: {value}");
            if (normalized.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) normalized = normalized.Substring(0, normalized.Length - 5);
            paths.Add(normalized);
        }

        private static void AddFile(ZipArchive archive, string absolutePath, string entryName)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName.Replace('\\', '/'), CompressionLevel.Optimal);
            using (Stream input = File.OpenRead(absolutePath))
            using (Stream output = entry.Open())
                input.CopyTo(output);
        }

        private static bool TryRestoreFileState(
            ZipArchive archive,
            string projectPath,
            bool shouldExist,
            MigrationReportBuilder report)
        {
            string normalizedPath = RefactorMigrationPaths.NormalizeProjectPath(projectPath);
            bool isMeta = normalizedPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
            string assetPath = isMeta
                ? normalizedPath.Substring(0, normalizedPath.Length - 5)
                : normalizedPath;

            if (!RefactorMigrationPaths.IsSafeAssetPath(assetPath))
            {
                report.Error("Rollback", "Backup contains an unsafe project path.", projectPath);
                return false;
            }

            string absolute = RefactorMigrationPaths.ToAbsoluteProjectPath(assetPath);
            if (isMeta)
                absolute += ".meta";

            if (!shouldExist)
            {
                if (!File.Exists(absolute))
                {
                    report.Info("Rollback", "File is already absent as required by the backup.", normalizedPath);
                    return true;
                }

                return TryDeleteFileWithRetry(absolute, normalizedPath, report);
            }

            ZipArchiveEntry zipEntry = archive.GetEntry((FilesPrefix + normalizedPath).Replace('\\', '/'));
            if (zipEntry == null)
            {
                report.Error("Rollback", "Expected backup entry is missing.", normalizedPath);
                return false;
            }

            if (File.Exists(absolute))
            {
                try
                {
                    if (FileMatchesBackup(zipEntry, absolute))
                    {
                        report.Info("Rollback", "File already matches the backup; write skipped.", normalizedPath);
                        return true;
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // Continue into the writable restore path; read-only/ACL handling happens there.
                }
                catch (IOException)
                {
                    // A transient reader/writer lock is handled by the retrying restore path below.
                }
            }

            string directory = Path.GetDirectoryName(absolute);
            if (!string.IsNullOrEmpty(directory))
            {
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception exception)
                {
                    report.Error("Rollback", "Failed to create destination directory: " + exception.Message, normalizedPath);
                    return false;
                }
            }

            string tempPath = absolute + ".migrationrollback." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (Stream input = zipEntry.Open())
                using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);

                Exception lastException = null;
                for (int attempt = 0; attempt < RestoreAttemptCount; attempt++)
                {
                    try
                    {
                        ClearReadOnlyAttribute(absolute);
                        File.Copy(tempPath, absolute, true);

                        if (!FileMatchesBackup(zipEntry, absolute))
                            throw new InvalidDataException("Restored file verification failed.");

                        report.Change("Rollback", "Restored and verified file.", normalizedPath);
                        return true;
                    }
                    catch (UnauthorizedAccessException exception)
                    {
                        lastException = exception;
                    }
                    catch (IOException exception)
                    {
                        lastException = exception;
                    }

                    if (attempt + 1 < RestoreAttemptCount)
                        System.Threading.Thread.Sleep(RestoreRetryDelayMs[Math.Min(attempt, RestoreRetryDelayMs.Length - 1)]);
                }

                report.Error(
                    "Rollback",
                    "Failed to restore file after retries. " + DescribeException(lastException),
                    normalizedPath);
                return false;
            }
            catch (Exception exception)
            {
                report.Error("Rollback", "Failed to stage backup file for restore: " + exception.Message, normalizedPath);
                return false;
            }
            finally
            {
                TryDeleteTemporaryFile(tempPath);
            }
        }

        private const int RestoreAttemptCount = 5;
        private static readonly int[] RestoreRetryDelayMs = { 50, 100, 250, 500 };

        private static bool TryDeleteFileWithRetry(
            string absolutePath,
            string projectPath,
            MigrationReportBuilder report)
        {
            Exception lastException = null;
            for (int attempt = 0; attempt < RestoreAttemptCount; attempt++)
            {
                try
                {
                    ClearReadOnlyAttribute(absolutePath);
                    File.Delete(absolutePath);
                    if (!File.Exists(absolutePath))
                    {
                        report.Change("Rollback", "Removed file that did not exist before migration.", projectPath);
                        return true;
                    }
                }
                catch (UnauthorizedAccessException exception)
                {
                    lastException = exception;
                }
                catch (IOException exception)
                {
                    lastException = exception;
                }

                if (attempt + 1 < RestoreAttemptCount)
                    System.Threading.Thread.Sleep(RestoreRetryDelayMs[Math.Min(attempt, RestoreRetryDelayMs.Length - 1)]);
            }

            report.Error(
                "Rollback",
                "Failed to remove migration-created file after retries. " + DescribeException(lastException),
                projectPath);
            return false;
        }

        private static void ClearReadOnlyAttribute(string absolutePath)
        {
            if (!File.Exists(absolutePath))
                return;

            FileAttributes attributes = File.GetAttributes(absolutePath);
            if ((attributes & FileAttributes.ReadOnly) == 0)
                return;

            File.SetAttributes(absolutePath, attributes & ~FileAttributes.ReadOnly);
        }

        private static bool FileMatchesBackup(ZipArchiveEntry zipEntry, string absolutePath)
        {
            if (zipEntry == null || !File.Exists(absolutePath))
                return false;

            var fileInfo = new FileInfo(absolutePath);
            if (fileInfo.Length != zipEntry.Length)
                return false;

            const int bufferSize = 64 * 1024;
            byte[] backupBuffer = new byte[bufferSize];
            byte[] fileBuffer = new byte[bufferSize];

            using (Stream backup = zipEntry.Open())
            using (Stream current = new FileStream(absolutePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                while (true)
                {
                    int backupRead = backup.Read(backupBuffer, 0, backupBuffer.Length);
                    int fileRead = current.Read(fileBuffer, 0, fileBuffer.Length);
                    if (backupRead != fileRead)
                        return false;
                    if (backupRead == 0)
                        return true;

                    for (int i = 0; i < backupRead; i++)
                    {
                        if (backupBuffer[i] != fileBuffer[i])
                            return false;
                    }
                }
            }
        }

        private static void ValidateCreatedBackup(string backupPath, IReadOnlyList<BackupIndexEntry> entries)
        {
            using (var file = new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read, false))
            {
                if (archive.GetEntry(IndexEntryName) == null)
                    throw new InvalidDataException("Created migration backup is missing its index.");

                foreach (BackupIndexEntry entry in entries)
                {
                    ValidateCreatedBackupEntry(archive, entry.projectPath, entry.existed);
                    ValidateCreatedBackupEntry(archive, entry.projectPath + ".meta", entry.metaExisted);
                }
            }
        }

        private static void ValidateCreatedBackupEntry(
            ZipArchive archive,
            string projectPath,
            bool shouldExist)
        {
            if (!shouldExist)
                return;

            bool isMeta = projectPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
            string assetPath = isMeta ? projectPath.Substring(0, projectPath.Length - 5) : projectPath;
            string absolute = RefactorMigrationPaths.ToAbsoluteProjectPath(assetPath);
            if (isMeta)
                absolute += ".meta";

            ZipArchiveEntry zipEntry = archive.GetEntry((FilesPrefix + projectPath).Replace('\\', '/'));
            if (zipEntry == null)
                throw new InvalidDataException("Created migration backup is missing entry: " + projectPath);
            if (!FileMatchesBackup(zipEntry, absolute))
                throw new InvalidDataException("Created migration backup failed verification: " + projectPath);
        }

        private static void TryDeleteTemporaryFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return;

            try
            {
                ClearReadOnlyAttribute(path);
                File.Delete(path);
            }
            catch
            {
                // A stale temp file is non-authoritative. The verified backup remains available for retry.
            }
        }

        private static string DescribeException(Exception exception)
        {
            return exception == null
                ? "No exception details were captured."
                : exception.GetType().Name + ": " + exception.Message;
        }
}
}
#endif
