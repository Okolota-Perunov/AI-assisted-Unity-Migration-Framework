#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationAssetRequestExporter
    {
        private static readonly string[] DefaultDependencyExtensions =
        {
            ".prefab", ".asset", ".png", ".psd", ".jpg", ".jpeg", ".tga", ".tif", ".tiff",
            ".mat", ".anim", ".controller", ".overridecontroller", ".spriteatlas", ".spriteatlasv2",
            ".shader", ".shadergraph", ".compute", ".fbx", ".obj", ".wav", ".mp3", ".ogg"
        };

        public static string Inspect(string requestPath)
        {
            RefactorMigrationAssetRequestDocument request = ReadRequest(requestPath);
            var builder = new StringBuilder();
            builder.AppendLine($"Request: {request.requestId}");
            builder.AppendLine($"Project: {request.projectId}");
            builder.AppendLine($"Items: {request.items?.Length ?? 0}");
            builder.AppendLine($"Max payload: {FormatBytes(ResolveMaxBytes(request))}");
            builder.AppendLine();

            int errors = 0;
            int warnings = 0;
            if (request.items != null)
            {
                for (int i = 0; i < request.items.Length; i++)
                {
                    RefactorMigrationAssetRequestItem item = request.items[i];
                    if (item == null)
                        continue;

                    string resolved = ResolveAssetPath(item, out string problem);
                    if (string.IsNullOrEmpty(resolved))
                    {
                        if (item.optional)
                        {
                            warnings++;
                            builder.AppendLine($"[OPTIONAL MISSING] {item.id}: {problem}");
                        }
                        else
                        {
                            errors++;
                            builder.AppendLine($"[ERROR] {item.id}: {problem}");
                        }
                        continue;
                    }

                    string[] dependencies = CollectDependencies(item, resolved);
                    builder.AppendLine($"[OK] {item.id}: {resolved} ({dependencies.Length} payload asset path(s))");
                }
            }

            builder.AppendLine();
            builder.AppendLine($"Errors: {errors}, Warnings: {warnings}");
            return builder.ToString();
        }

        public static string Export(string requestPath, string outputPath)
        {
            RefactorMigrationAssetRequestDocument request = ReadRequest(requestPath);
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new InvalidOperationException("Output path is empty.");

            string outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            var responseItems = new List<RefactorMigrationAssetResponseItem>();
            var warnings = new List<string>();
            var requestedByPath = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var includeMetaByPath = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var includePreviewByRoot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            RefactorMigrationAssetRequestItem[] items = request.items ?? Array.Empty<RefactorMigrationAssetRequestItem>();
            for (int i = 0; i < items.Length; i++)
            {
                RefactorMigrationAssetRequestItem item = items[i];
                if (item == null)
                    continue;

                string resolved = ResolveAssetPath(item, out string problem);
                if (string.IsNullOrEmpty(resolved))
                {
                    if (!item.optional)
                        throw new InvalidDataException($"Request item '{item.id}' cannot be resolved: {problem}");

                    warnings.Add($"Optional item '{item.id}' was not found: {problem}");
                    responseItems.Add(new RefactorMigrationAssetResponseItem
                    {
                        id = item.id,
                        purpose = item.purpose,
                        requestedPath = item.path,
                        requestedGuid = item.guid,
                        found = false,
                        optional = true,
                        targetBindings = item.targetBindings ?? Array.Empty<RefactorMigrationAssetTargetBinding>()
                    });
                    continue;
                }

                string[] dependencies = CollectDependencies(item, resolved);
                for (int dependencyIndex = 0; dependencyIndex < dependencies.Length; dependencyIndex++)
                {
                    string dependency = dependencies[dependencyIndex];
                    if (!requestedByPath.TryGetValue(dependency, out HashSet<string> owners))
                    {
                        owners = new HashSet<string>(StringComparer.Ordinal);
                        requestedByPath.Add(dependency, owners);
                    }

                    owners.Add(string.IsNullOrWhiteSpace(item.id) ? $"item-{i + 1}" : item.id);
                    includeMetaByPath[dependency] = item.includeMetaFiles ||
                                                    (includeMetaByPath.TryGetValue(dependency, out bool existingMeta) && existingMeta);
                }

                if (item.includePreview)
                    includePreviewByRoot[resolved] = string.IsNullOrWhiteSpace(item.id) ? $"item-{i + 1}" : item.id;

                responseItems.Add(new RefactorMigrationAssetResponseItem
                {
                    id = item.id,
                    purpose = item.purpose,
                    requestedPath = item.path,
                    requestedGuid = item.guid,
                    resolvedPath = resolved,
                    resolvedGuid = AssetDatabase.AssetPathToGUID(resolved),
                    found = true,
                    optional = item.optional,
                    dependencyPaths = dependencies,
                    subAssets = CollectSubAssets(resolved),
                    targetBindings = item.targetBindings ?? Array.Empty<RefactorMigrationAssetTargetBinding>()
                });
            }

            long maxBytes = ResolveMaxBytes(request);
            long totalBytes = 0L;
            var payloads = new List<RefactorMigrationAssetPayloadRecord>();

            using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, false))
            {
                foreach (string assetPath in requestedByPath.Keys.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
                {
                    string absolute = ToAbsoluteAssetPath(assetPath);
                    if (!File.Exists(absolute))
                    {
                        warnings.Add($"Asset file is missing on disk and was skipped: {assetPath}");
                        continue;
                    }

                    AddPayloadFile(
                        archive,
                        absolute,
                        "Original/" + assetPath,
                        assetPath,
                        AssetDatabase.AssetPathToGUID(assetPath),
                        "asset",
                        requestedByPath[assetPath],
                        maxBytes,
                        ref totalBytes,
                        payloads);

                    if (includeMetaByPath.TryGetValue(assetPath, out bool includeMeta) && includeMeta)
                    {
                        string meta = absolute + ".meta";
                        if (File.Exists(meta))
                        {
                            AddPayloadFile(
                                archive,
                                meta,
                                "Original/" + assetPath + ".meta",
                                assetPath + ".meta",
                                AssetDatabase.AssetPathToGUID(assetPath),
                                "meta",
                                requestedByPath[assetPath],
                                maxBytes,
                                ref totalBytes,
                                payloads);
                        }
                    }
                }

                foreach (KeyValuePair<string, string> preview in includePreviewByRoot.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                    TryWritePreview(archive, preview.Key, preview.Value, warnings, maxBytes, ref totalBytes, payloads);

                var response = new RefactorMigrationAssetResponseDocument
                {
                    requestId = request.requestId,
                    projectId = request.projectId,
                    createdAtUtc = DateTime.UtcNow.ToString("O"),
                    unityVersion = Application.unityVersion,
                    productName = Application.productName,
                    totalPayloadBytes = totalBytes,
                    items = responseItems.ToArray(),
                    payloads = payloads.ToArray(),
                    warnings = warnings.ToArray()
                };

                WriteText(archive, "response.json", JsonUtility.ToJson(response, true));
                WriteText(archive, "README.txt", BuildReadme(request, response));
            }

            return $"Asset response exported: {outputPath}\n" +
                   $"Items: {responseItems.Count}, files: {payloads.Count}, payload: {FormatBytes(totalBytes)}, warnings: {warnings.Count}";
        }

        private static RefactorMigrationAssetRequestDocument ReadRequest(string requestPath)
        {
            if (string.IsNullOrWhiteSpace(requestPath) || !File.Exists(requestPath))
                throw new FileNotFoundException("Asset request file not found.", requestPath);

            RefactorMigrationAssetRequestDocument request =
                JsonUtility.FromJson<RefactorMigrationAssetRequestDocument>(File.ReadAllText(requestPath, Encoding.UTF8));
            if (request == null)
                throw new InvalidDataException("Asset request JSON cannot be parsed.");
            if (request.formatVersion != 1)
                throw new InvalidDataException($"Unsupported asset request format: {request.formatVersion}");
            if (string.IsNullOrWhiteSpace(request.requestId))
                throw new InvalidDataException("requestId is required.");
            return request;
        }

        private static string ResolveAssetPath(RefactorMigrationAssetRequestItem item, out string problem)
        {
            problem = string.Empty;
            string byGuid = string.IsNullOrWhiteSpace(item.guid) ? string.Empty : AssetDatabase.GUIDToAssetPath(item.guid.Trim());
            string byPath = RefactorMigrationPaths.NormalizeProjectPath(item.path);

            if (!string.IsNullOrEmpty(byGuid) && !string.IsNullOrEmpty(byPath) &&
                !string.Equals(byGuid, byPath, StringComparison.OrdinalIgnoreCase))
            {
                problem = $"GUID resolves to '{byGuid}', but request path is '{byPath}'.";
                return string.Empty;
            }

            string resolved = !string.IsNullOrEmpty(byGuid) ? byGuid : byPath;
            if (!RefactorMigrationPaths.IsSafeAssetPath(resolved))
            {
                problem = "Resolved path is empty or outside Assets/.";
                return string.Empty;
            }

            if (AssetDatabase.LoadMainAssetAtPath(resolved) == null)
            {
                problem = $"Asset cannot be loaded: {resolved}";
                return string.Empty;
            }

            return resolved;
        }

        private static string[] CollectDependencies(RefactorMigrationAssetRequestItem item, string resolvedPath)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { resolvedPath };
            if (!item.includeDependencies)
                return paths.ToArray();

            string[] extensions = item.dependencyExtensions != null && item.dependencyExtensions.Length > 0
                ? item.dependencyExtensions
                : DefaultDependencyExtensions;
            var allowed = new HashSet<string>(
                extensions.Select(NormalizeExtension).Where(value => !string.IsNullOrEmpty(value)),
                StringComparer.OrdinalIgnoreCase);

            string[] dependencies = AssetDatabase.GetDependencies(resolvedPath, true);
            for (int i = 0; i < dependencies.Length; i++)
            {
                string dependency = RefactorMigrationPaths.NormalizeProjectPath(dependencies[i]);
                if (!RefactorMigrationPaths.IsSafeAssetPath(dependency))
                    continue;
                if (string.Equals(dependency, resolvedPath, StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(dependency);
                    continue;
                }

                string extension = Path.GetExtension(dependency);
                if (allowed.Contains(extension))
                    paths.Add(dependency);
            }

            return paths.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static RefactorMigrationAssetSubAssetRecord[] CollectSubAssets(string assetPath)
        {
            Object[] assets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            if (assets == null || assets.Length == 0)
                return Array.Empty<RefactorMigrationAssetSubAssetRecord>();

            var records = new List<RefactorMigrationAssetSubAssetRecord>(assets.Length);
            for (int i = 0; i < assets.Length; i++)
            {
                Object asset = assets[i];
                if (asset == null)
                    continue;

                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long fileId);
                records.Add(new RefactorMigrationAssetSubAssetRecord
                {
                    name = asset.name,
                    type = asset.GetType().FullName,
                    guid = guid,
                    fileId = fileId
                });
            }

            return records.ToArray();
        }

        private static void AddPayloadFile(
            ZipArchive archive,
            string absolutePath,
            string archivePath,
            string sourcePath,
            string sourceGuid,
            string kind,
            IEnumerable<string> requestedBy,
            long maxBytes,
            ref long totalBytes,
            List<RefactorMigrationAssetPayloadRecord> payloads)
        {
            long size = new FileInfo(absolutePath).Length;
            if (totalBytes + size > maxBytes)
                throw new InvalidDataException($"Asset response exceeds maxTotalBytes ({FormatBytes(maxBytes)}) at '{sourcePath}'.");

            ZipArchiveEntry entry = archive.CreateEntry(archivePath.Replace('\\', '/'), System.IO.Compression.CompressionLevel.Optimal);
            using (Stream input = File.OpenRead(absolutePath))
            using (Stream destination = entry.Open())
                input.CopyTo(destination);

            totalBytes += size;
            payloads.Add(new RefactorMigrationAssetPayloadRecord
            {
                sourcePath = sourcePath,
                sourceGuid = sourceGuid,
                archivePath = archivePath.Replace('\\', '/'),
                kind = kind,
                sizeBytes = size,
                sha256 = RefactorMigrationHash.ComputeSha256(absolutePath),
                requestedBy = requestedBy.OrderBy(value => value, StringComparer.Ordinal).ToArray()
            });
        }

        private static void TryWritePreview(
            ZipArchive archive,
            string assetPath,
            string itemId,
            List<string> warnings,
            long maxBytes,
            ref long totalBytes,
            List<RefactorMigrationAssetPayloadRecord> payloads)
        {
            try
            {
                Object asset = AssetDatabase.LoadMainAssetAtPath(assetPath);
                if (asset == null)
                    return;

                Texture2D preview = AssetPreview.GetAssetPreview(asset);
                if (preview == null)
                    preview = AssetPreview.GetMiniThumbnail(asset);
                if (preview == null)
                {
                    warnings.Add($"Preview was unavailable for {assetPath}.");
                    return;
                }

                byte[] png = preview.EncodeToPNG();
                if (png == null || png.Length == 0)
                {
                    warnings.Add($"Preview encoding returned no data for {assetPath}.");
                    return;
                }

                if (totalBytes + png.LongLength > maxBytes)
                    throw new InvalidDataException($"Asset response exceeds maxTotalBytes while writing preview for '{assetPath}'.");

                string safeId = RefactorMigrationPaths.SanitizeFileName(itemId);
                string archivePath = "Previews/" + safeId + ".png";
                ZipArchiveEntry entry = archive.CreateEntry(archivePath, System.IO.Compression.CompressionLevel.Optimal);
                using (Stream destination = entry.Open())
                    destination.Write(png, 0, png.Length);

                totalBytes += png.LongLength;
                payloads.Add(new RefactorMigrationAssetPayloadRecord
                {
                    sourcePath = assetPath,
                    sourceGuid = AssetDatabase.AssetPathToGUID(assetPath),
                    archivePath = archivePath,
                    kind = "preview",
                    sizeBytes = png.LongLength,
                    sha256 = ComputeSha256(png),
                    requestedBy = new[] { itemId }
                });
            }
            catch (Exception exception)
            {
                warnings.Add($"Preview export failed for {assetPath}: {exception.Message}");
            }
        }

        private static string ToAbsoluteAssetPath(string assetPath)
        {
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName
                                 ?? throw new InvalidOperationException("Project root cannot be resolved.");
            string full = Path.GetFullPath(Path.Combine(projectRoot, assetPath));
            string assetsRoot = Path.GetFullPath(Application.dataPath) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(assetsRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Asset path escapes Assets: {assetPath}");
            return full;
        }

        private static string NormalizeExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
                return string.Empty;
            string value = extension.Trim();
            return value.StartsWith(".", StringComparison.Ordinal) ? value : "." + value;
        }

        private static long ResolveMaxBytes(RefactorMigrationAssetRequestDocument request)
        {
            return request.maxTotalBytes > 0L ? request.maxTotalBytes : 314572800L;
        }

        private static void WriteText(ZipArchive archive, string path, string text)
        {
            ZipArchiveEntry entry = archive.CreateEntry(path, System.IO.Compression.CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                writer.Write(text ?? string.Empty);
        }

        private static string BuildReadme(
            RefactorMigrationAssetRequestDocument request,
            RefactorMigrationAssetResponseDocument response)
        {
            var builder = new StringBuilder();
            builder.AppendLine("Asset Request Response");
            builder.AppendLine();
            builder.AppendLine($"Request: {request.requestId}");
            builder.AppendLine($"Created: {response.createdAtUtc}");
            builder.AppendLine($"Unity: {response.unityVersion}");
            builder.AppendLine($"Payload: {FormatBytes(response.totalPayloadBytes)}");
            builder.AppendLine();
            builder.AppendLine("Original/ contains project source files and optional .meta files.");
            builder.AppendLine("Previews/ contains non-authoritative thumbnails when Unity could render them.");
            builder.AppendLine("response.json contains GUIDs, file IDs, dependency paths, hashes and target bindings.");
            builder.AppendLine("Do not import this response archive directly into the project; it is an analysis handoff bundle.");
            return builder.ToString();
        }

        private static string ComputeSha256(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                return string.Concat(hash.Select(value => value.ToString("x2")));
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L * 1024L)
                return (bytes / (1024d * 1024d * 1024d)).ToString("0.##") + " GB";
            if (bytes >= 1024L * 1024L)
                return (bytes / (1024d * 1024d)).ToString("0.##") + " MB";
            if (bytes >= 1024L)
                return (bytes / 1024d).ToString("0.##") + " KB";
            return bytes + " B";
        }
    }
}
#endif
