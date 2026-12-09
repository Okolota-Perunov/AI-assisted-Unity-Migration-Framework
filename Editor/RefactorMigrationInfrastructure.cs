#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationPaths
    {
        public static string ProjectRoot => Directory.GetParent(Application.dataPath)?.FullName
                                            ?? throw new InvalidOperationException("Cannot resolve Unity project root.");

        public static string WorkRoot => Path.Combine(ProjectRoot, "Library", "RefactorMigration");
        public static string PackagesRoot => Path.Combine(WorkRoot, "Packages");
        public static string BackupsRoot => Path.Combine(WorkRoot, "Backups");
        public static string ReportsRoot => Path.Combine(WorkRoot, "Reports");
        public static string PendingStatePath => Path.Combine(WorkRoot, "PendingMigration.json");
        public static string LastBackupPointerPath => Path.Combine(WorkRoot, "LastBackup.txt");
        public static string LastReportPointerPath => Path.Combine(WorkRoot, "LastReport.txt");

        public static void EnsureDirectories()
        {
            Directory.CreateDirectory(WorkRoot);
            Directory.CreateDirectory(PackagesRoot);
            Directory.CreateDirectory(BackupsRoot);
            Directory.CreateDirectory(ReportsRoot);
        }

        public static string NormalizeProjectPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            string normalized = path.Replace('\\', '/').TrimStart('/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
                normalized = normalized.Substring(2);

            return normalized;
        }

        public static bool IsSafeAssetPath(string path)
        {

            string normalized = NormalizeProjectPath(path);
            bool isAssetsPath = normalized.StartsWith("Assets/", StringComparison.Ordinal);
            bool isAllowedPackageConfig =
                string.Equals(normalized, "Packages/manifest.json", StringComparison.Ordinal) ||
                string.Equals(normalized, "Packages/packages-lock.json", StringComparison.Ordinal);

            return (isAssetsPath || isAllowedPackageConfig) &&
                   !normalized.Contains("../", StringComparison.Ordinal) &&
                   !normalized.EndsWith("/..", StringComparison.Ordinal);
        }

        public static string ToAbsoluteProjectPath(string projectPath)
        {

            string normalized = NormalizeProjectPath(projectPath);
            if (!IsSafeAssetPath(normalized))
                throw new InvalidOperationException($"Unsafe or unsupported project path: {projectPath}");

            string full = Path.GetFullPath(Path.Combine(ProjectRoot, normalized));
            string projectRoot = Path.GetFullPath(ProjectRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Path escapes project root: {projectPath}");

            return full;
        }

        public static string CreateUniqueDirectory(string root, string name)
        {
            EnsureDirectories();
            string safeName = SanitizeFileName(name);
            string directory = Path.Combine(root, $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{safeName}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            return directory;
        }

        public static string CreateShortUniqueDirectory(string root, string prefix)
        {
            EnsureDirectories();

            string safePrefix = SanitizeFileName(prefix);
            if (safePrefix.Length > 8)
                safePrefix = safePrefix.Substring(0, 8);

            string token = Guid.NewGuid().ToString("N").Substring(0, 8);
            string directory = Path.Combine(
                root,
                $"{safePrefix}_{DateTime.UtcNow:yyyyMMddHHmmss}_{token}");

            Directory.CreateDirectory(directory);
            return directory;
        }

        public static string SanitizeFileName(string value)
        {
            string result = string.IsNullOrWhiteSpace(value) ? "migration" : value;
            foreach (char invalid in Path.GetInvalidFileNameChars())
                result = result.Replace(invalid, '_');
            return result;
        }
    }

    internal sealed class MigrationReportBuilder
    {
        private readonly List<MigrationReportEntry> _entries = new List<MigrationReportEntry>();
        private readonly MigrationReport _report;

        public MigrationReportBuilder(string stageId, string stageVersion, string startedAtUtc = null)
        {
            _report = new MigrationReport
            {
                stageId = stageId ?? string.Empty,
                stageVersion = stageVersion ?? string.Empty,
                status = "running",
                startedAtUtc = string.IsNullOrEmpty(startedAtUtc) ? DateTime.UtcNow.ToString("O") : startedAtUtc
            };
        }

        public MigrationReport Report => _report;
        public bool HasErrors => _report.errorCount > 0;

        public void Info(string category, string message, string path = null) => Add("info", category, message, path);
        public void Change(string category, string message, string path = null) => Add("change", category, message, path);
        public void Warning(string category, string message, string path = null) => Add("warning", category, message, path);
        public void Error(string category, string message, string path = null) => Add("error", category, message, path);

        private void Add(string severity, string category, string message, string path)
        {
            _entries.Add(new MigrationReportEntry
            {
                severity = severity,
                category = category ?? string.Empty,
                message = message ?? string.Empty,
                path = path ?? string.Empty
            });

            switch (severity)
            {
                case "change": _report.changeCount++; break;
                case "warning": _report.warningCount++; break;
                case "error": _report.errorCount++; break;
                default: _report.infoCount++; break;
            }
        }

        public MigrationReport Snapshot(string status, bool finished = false)
        {
            _report.status = status;
            if (finished)
                _report.finishedAtUtc = DateTime.UtcNow.ToString("O");
            _report.entries = _entries.ToArray();
            return _report;
        }

        public MigrationReport Complete(string status) => Snapshot(status, true);

        public string ToDisplayText()
        {
            var builder = new StringBuilder();
            builder.AppendLine($"Stage: {_report.stageId} {_report.stageVersion}");
            builder.AppendLine($"Status: {_report.status}");
            builder.AppendLine($"Info: {_report.infoCount}, Changes: {_report.changeCount}, Warnings: {_report.warningCount}, Errors: {_report.errorCount}");
            builder.AppendLine();

            foreach (MigrationReportEntry entry in _entries)
            {
                builder.Append('[').Append(entry.severity.ToUpperInvariant()).Append("] ");
                if (!string.IsNullOrEmpty(entry.category))
                    builder.Append(entry.category).Append(": ");
                builder.Append(entry.message);
                if (!string.IsNullOrEmpty(entry.path))
                    builder.Append(" — ").Append(entry.path);
                builder.AppendLine();
            }

            return builder.ToString();
        }
    }

    internal static class RefactorMigrationJson
    {
        public static T Read<T>(string path) where T : class
        {
            if (!File.Exists(path))
                return null;
            return JsonUtility.FromJson<T>(File.ReadAllText(path, Encoding.UTF8));
        }

        public static void Write<T>(string path, T value, bool pretty = true)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonUtility.ToJson(value, pretty), new UTF8Encoding(false));
        }
    }

    internal static class RefactorMigrationHash
    {
        public static string ComputeSha256(string absolutePath)
        {
            using (var stream = File.OpenRead(absolutePath))
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                return string.Concat(hash.Select(value => value.ToString("x2")));
            }
        }
    }

    internal static class RefactorMigrationTypeResolver
    {
        public static Type Resolve(string typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
                return null;

            Type direct = Type.GetType(typeName, false);
            if (direct != null)
                return direct;

            foreach (var assembly in UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies())
            {
                Type type = assembly.GetType(typeName, false);
                if (type != null)
                    return type;
            }

            foreach (var assembly in UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies())
            {
                Type type;
                try
                {
                    type = assembly.GetTypes().FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, typeName, StringComparison.Ordinal) ||
                        string.Equals(candidate.FullName, typeName, StringComparison.Ordinal));
                }
                catch (ReflectionTypeLoadException ex)
                {
                    type = ex.Types.FirstOrDefault(candidate => candidate != null &&
                        (string.Equals(candidate.Name, typeName, StringComparison.Ordinal) ||
                         string.Equals(candidate.FullName, typeName, StringComparison.Ordinal)));
                }

                if (type != null)
                    return type;
            }

            return null;
        }
    }
}
#endif
