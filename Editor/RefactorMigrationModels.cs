#if UNITY_EDITOR
using System;

namespace RefactorMigration.Editor
{
    [Serializable]
    public sealed class RefactorMigrationManifest
    {
        public int formatVersion = 1;
        public string stageId;
        public string stageVersion;
        public string description;
        public string projectId;
        public string unityVersionPrefix;

        public string[] requiredPackageIds = Array.Empty<string>();
        public string[] requiredScriptingDefines = Array.Empty<string>();
        public string requiredBuildTarget;
        public bool autoRollbackOnFailure;
        public MigrationDependency[] dependencies = Array.Empty<MigrationDependency>();
        public ExtendedOperation[] extendedOperations = Array.Empty<ExtendedOperation>();
        public RequiredFileSpec[] requiredFiles = Array.Empty<RequiredFileSpec>();
        public string[] requiredTypes = Array.Empty<string>();
        public InstallFileSpec[] installFiles = Array.Empty<InstallFileSpec>();
        public SerializedPropertyOperation[] assetOperations = Array.Empty<SerializedPropertyOperation>();
        public PrefabOperation[] prefabOperations = Array.Empty<PrefabOperation>();
        public MigrationHandlerSpec[] handlers = Array.Empty<MigrationHandlerSpec>();
        public string[] deleteAfterCompile = Array.Empty<string>();
        public FinalValidationSpec finalValidation = new FinalValidationSpec();
    }

    [Serializable]
    public sealed class MigrationDependency
    {
        public string stageId;
        public string minimumVersion;
    }

    [Serializable]
    public sealed class ExtendedOperation
    {
        public string operation;
        public string targetPath;
        public string childPath;
        public string parentPath;
        public string name;
        public string componentType;
        public int componentIndex;
        public string propertyPath;
        public int index;
        public SerializedValueSpec value;
        public BuildSceneSpec[] scenes;
        public bool allowEmptyBuildScenes;
    }

    [Serializable]
    public sealed class BuildSceneSpec
    {
        public string path;
        public bool enabled = true;
    }

    [Serializable]
    public sealed class RequiredFileSpec
    {
        public string path;
        public string sha256;
    }

    [Serializable]
    public sealed class InstallFileSpec
    {
        public string sourcePath;
        public string destinationPath;
    }

    [Serializable]
    public sealed class AssetReferenceSpec
    {
        public string guid;
        public string path;
        public long fileId;
    }

    [Serializable]
    public sealed class SerializedValueSpec
    {
        public string kind;
        public string stringValue;
        public int intValue;
        public long longValue;
        public float floatValue;
        public bool boolValue;
        public float x;
        public float y;
        public float z;
        public float w;
        public AssetReferenceSpec objectReference;
    }

    [Serializable]
    public sealed class SerializedPropertyOperation
    {
        public string targetPath;
        public string propertyPath;
        public string operation = "set";
        public SerializedValueSpec value = new SerializedValueSpec();
    }

    [Serializable]
    public sealed class PrefabOperation
    {
        public string prefabPath;
        public string childPath;
        public string operation;
        public string componentType;
        public int componentIndex;
        public string propertyPath;
        public SerializedValueSpec value = new SerializedValueSpec();
    }

    [Serializable]
    public sealed class MigrationHandlerSpec
    {
        public string id;
        public string inputPath;
    }

    [Serializable]
    public sealed class FinalValidationSpec
    {
        public string[] requiredPaths = Array.Empty<string>();
        public string[] forbiddenPaths = Array.Empty<string>();
        public string[] requiredTypes = Array.Empty<string>();
        public string[] forbiddenTypes = Array.Empty<string>();
        public string[] missingScriptCheckPrefabs = Array.Empty<string>();
        public string[] missingScriptCheckScenes = Array.Empty<string>();
        public string[] requiredFolders = Array.Empty<string>();
        public ExtendedOperation[] expectedProperties = Array.Empty<ExtendedOperation>();
        public bool validateBuildScenes;
        public BuildSceneSpec[] expectedBuildScenes;
    }

    [Serializable]
    internal sealed class PendingMigrationState
    {
        public string stageId;
        public string stageVersion;
        public string phase;
        public string extractedPackageRoot;
        public string originalPackagePath;
        public string backupZipPath;
        public string reportPath;
        public string startedAtUtc;
        public string lastMessage;
        public bool compileFinished;
        public bool autoRollbackOnFailure;
    }

    [Serializable]
    internal sealed class BackupIndex
    {
        public BackupIndexEntry[] entries = Array.Empty<BackupIndexEntry>();
        public string stageId;
        public string createdAtUtc;
        public string[] newDirectories = Array.Empty<string>();
        public ExtendedOperation[] settingsBefore = Array.Empty<ExtendedOperation>();
        public bool hasBuildScenesSnapshot;
        public BuildSceneSpec[] buildScenesBefore;
    }

    [Serializable]
    internal sealed class BackupIndexEntry
    {
        public string projectPath;
        public bool existed;
        public bool metaExisted;
    }

    [Serializable]
    public sealed class MigrationReport
    {
        public string stageId;
        public string stageVersion;
        public string status;
        public string startedAtUtc;
        public string finishedAtUtc;
        public string backupZipPath;
        public string manifestJson;
        public string unityVersion;
        public FileReceipt[] files = Array.Empty<FileReceipt>();
        public int infoCount;
        public int changeCount;
        public int warningCount;
        public int errorCount;
        public MigrationReportEntry[] entries = Array.Empty<MigrationReportEntry>();
    }

    [Serializable]
    public sealed class FileReceipt
    {
        public string path;
        public string beforeSha256;
        public string afterSha256;
        public string change;
    }

    [Serializable]
    public sealed class MigrationReportEntry
    {
        public string severity;
        public string category;
        public string message;
        public string path;
    }
}
#endif
