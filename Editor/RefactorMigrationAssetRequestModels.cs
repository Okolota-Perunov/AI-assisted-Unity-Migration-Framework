#if UNITY_EDITOR
using System;

namespace RefactorMigration.Editor
{
    [Serializable]
    internal sealed class RefactorMigrationAssetRequestDocument
    {
        public int formatVersion = 1;
        public string requestId;
        public string projectId;
        public string description;
        public long maxTotalBytes = 314572800L;
        public RefactorMigrationAssetRequestItem[] items = Array.Empty<RefactorMigrationAssetRequestItem>();
    }

    [Serializable]
    internal sealed class RefactorMigrationAssetRequestItem
    {
        public string id;
        public string path;
        public string guid;
        public string purpose;
        public bool optional;
        public bool includeDependencies = true;
        public bool includeMetaFiles = true;
        public bool includePreview = true;
        public string[] dependencyExtensions = Array.Empty<string>();
        public RefactorMigrationAssetTargetBinding[] targetBindings = Array.Empty<RefactorMigrationAssetTargetBinding>();
    }

    [Serializable]
    internal sealed class RefactorMigrationAssetTargetBinding
    {
        public string targetAssetPath;
        public string propertyPath;
        public string expectedAssetRole;
    }

    [Serializable]
    internal sealed class RefactorMigrationAssetResponseDocument
    {
        public int formatVersion = 1;
        public string requestId;
        public string projectId;
        public string createdAtUtc;
        public string unityVersion;
        public string productName;
        public long totalPayloadBytes;
        public RefactorMigrationAssetResponseItem[] items = Array.Empty<RefactorMigrationAssetResponseItem>();
        public RefactorMigrationAssetPayloadRecord[] payloads = Array.Empty<RefactorMigrationAssetPayloadRecord>();
        public string[] warnings = Array.Empty<string>();
    }

    [Serializable]
    internal sealed class RefactorMigrationAssetResponseItem
    {
        public string id;
        public string purpose;
        public string requestedPath;
        public string requestedGuid;
        public string resolvedPath;
        public string resolvedGuid;
        public bool found;
        public bool optional;
        public string[] dependencyPaths = Array.Empty<string>();
        public RefactorMigrationAssetSubAssetRecord[] subAssets = Array.Empty<RefactorMigrationAssetSubAssetRecord>();
        public RefactorMigrationAssetTargetBinding[] targetBindings = Array.Empty<RefactorMigrationAssetTargetBinding>();
    }

    [Serializable]
    internal sealed class RefactorMigrationAssetPayloadRecord
    {
        public string sourcePath;
        public string sourceGuid;
        public string archivePath;
        public string kind;
        public long sizeBytes;
        public string sha256;
        public string[] requestedBy = Array.Empty<string>();
    }

    [Serializable]
    internal sealed class RefactorMigrationAssetSubAssetRecord
    {
        public string name;
        public string type;
        public string guid;
        public long fileId;
    }
}
#endif
