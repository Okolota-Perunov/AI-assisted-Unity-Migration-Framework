#if UNITY_EDITOR
using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace RefactorMigration.Editor
{
    internal sealed class RefactorMigrationPackage : IDisposable
    {
        public string OriginalPath { get; private set; }
        public string ExtractedRoot { get; private set; }
        public RefactorMigrationManifest Manifest { get; private set; }
        public bool OwnsExtractedRoot { get; private set; }

        public static RefactorMigrationPackage Open(string packagePath, bool keepExtracted)
        {
            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
                throw new FileNotFoundException("Migration package not found.", packagePath);

            RefactorMigrationPaths.EnsureDirectories();
            // Keep the extraction root deliberately short. On Windows/Mono, deeply nested
            // package entries can otherwise cross the classic MAX_PATH boundary and surface
            // as DirectoryNotFoundException from FileStream even when parent folders exist.
            string extracted = RefactorMigrationPaths.CreateShortUniqueDirectory(
                RefactorMigrationPaths.PackagesRoot,
                "pkg");

            try
            {
                ExtractZipSafely(packagePath, extracted);
                var package = OpenExtracted(extracted, packagePath);
                package.OwnsExtractedRoot = !keepExtracted;
                return package;
            }
            catch
            {
                TryDeleteDirectory(extracted);
                throw;
            }
        }

        public static RefactorMigrationPackage OpenExtracted(string extractedRoot, string originalPath = null)
        {
            string manifestPath = Path.Combine(extractedRoot, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new InvalidDataException("manifest.json is missing from migration package.");

            RefactorMigrationManifest manifest = RefactorMigrationJson.Read<RefactorMigrationManifest>(manifestPath);
            if (manifest == null)
                throw new InvalidDataException("manifest.json cannot be parsed.");

            return new RefactorMigrationPackage
            {
                OriginalPath = originalPath ?? extractedRoot,
                ExtractedRoot = extractedRoot,
                Manifest = manifest,
                OwnsExtractedRoot = false
            };
        }

        public string ResolvePackageFile(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new InvalidOperationException("Package-relative path is empty.");

            if (!RefactorMigrationPaths.IsSafeRelativePath(relativePath)) throw new InvalidDataException("Unsafe package path: " + relativePath);
            string normalized = relativePath;
            if (normalized.Contains("../", StringComparison.Ordinal) || normalized.EndsWith("/..", StringComparison.Ordinal))
                throw new InvalidOperationException($"Unsafe package path: {relativePath}");

            string full = Path.GetFullPath(Path.Combine(ExtractedRoot, normalized));
            string root = Path.GetFullPath(ExtractedRoot) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Package path escapes extraction root: {relativePath}");

            return full;
        }

        public void Dispose()
        {
            if (!OwnsExtractedRoot || string.IsNullOrEmpty(ExtractedRoot) || !Directory.Exists(ExtractedRoot))
                return;

            try
            {
                Directory.Delete(ExtractedRoot, true);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Refactor Migration] Failed to remove temporary package directory: {exception.Message}");
            }
        }

        private static void ExtractZipSafely(string zipPath, string destination)
        {
            Directory.CreateDirectory(destination);

            string destinationFullPath = Path.GetFullPath(destination);
            string destinationRoot = destinationFullPath.TrimEnd(
                                         Path.DirectorySeparatorChar,
                                         Path.AltDirectorySeparatorChar) +
                                     Path.DirectorySeparatorChar;

            using (var file = File.OpenRead(zipPath))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read, false))
            {
                if (archive.Entries.Count > 100000) throw new InvalidDataException("Too many ZIP entries.");
                long total = 0;
                var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string normalizedEntryName = entry.FullName ?? string.Empty;
                    if (!RefactorMigrationPaths.IsSafeRelativePath(normalizedEntryName.TrimEnd('/')) || !names.Add(normalizedEntryName.TrimEnd('/')))
                        throw new InvalidDataException("Unsafe or duplicate ZIP entry: " + entry.FullName);
                    total = checked(total + entry.Length);
                    if (total > 4L * 1024 * 1024 * 1024) throw new InvalidDataException("ZIP exceeds 4 GiB uncompressed limit.");

                    if (string.IsNullOrEmpty(normalizedEntryName))
                        continue;

                    if (normalizedEntryName.Contains("../", StringComparison.Ordinal) ||
                        normalizedEntryName.EndsWith("/..", StringComparison.Ordinal) ||
                        Path.IsPathRooted(normalizedEntryName))
                    {
                        throw new InvalidDataException($"Unsafe ZIP entry: {entry.FullName}");
                    }

                    string outputPath = Path.GetFullPath(Path.Combine(
                        destinationFullPath,
                        normalizedEntryName.Replace('/', Path.DirectorySeparatorChar)));

                    if (!outputPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Unsafe ZIP entry: {entry.FullName}");

                    bool isDirectory = string.IsNullOrEmpty(entry.Name) ||
                                       normalizedEntryName.EndsWith("/", StringComparison.Ordinal);
                    if (isDirectory)
                    {
                        Directory.CreateDirectory(outputPath);
                        continue;
                    }

                    string directory = Path.GetDirectoryName(outputPath);
                    if (string.IsNullOrEmpty(directory))
                        throw new InvalidDataException($"ZIP entry has no parent directory: {entry.FullName}");

                    Directory.CreateDirectory(directory);

                    if (Application.platform == RuntimePlatform.WindowsEditor && outputPath.Length >= 260)
                    {
                        throw new PathTooLongException(
                            $"Extracted package path is {outputPath.Length} characters and exceeds the supported " +
                            $"Windows path length. Entry: {entry.FullName}. Project root: {RefactorMigrationPaths.ProjectRoot}");
                    }

                    using (Stream input = entry.Open())
                    using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);
                }
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            try
            {
                Directory.Delete(path, true);
            }
            catch (Exception exception)
            {
                Debug.LogWarning(
                    $"[Refactor Migration] Failed to clean incomplete package directory '{path}': " +
                    exception.Message);
            }
        }
    }
}
#endif
