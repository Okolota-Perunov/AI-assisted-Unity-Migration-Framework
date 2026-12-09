#if UNITY_EDITOR

using System;

namespace RefactorMigration.Editor
{
    [Serializable]
    internal sealed class RefactorMigrationStageDocument
    {
        public int formatVersion = 1;
        public RefactorMigrationManifest manifest = new RefactorMigrationManifest();
        public RefactorMigrationStageFileSpec[] files = Array.Empty<RefactorMigrationStageFileSpec>();
        public RefactorMigrationCSharpOperationSpec[] csharpOperations = Array.Empty<RefactorMigrationCSharpOperationSpec>();
        public bool includeSourceSpecInPackage = true;
        public bool runDryRunAfterBuild = true;
    }

    [Serializable]
    internal sealed class RefactorMigrationStageFileSpec
    {
        public string sourcePath;
        public string packagePath;
        public string destinationPath;
        public bool requireDestinationSha256;
    }

    [Serializable]
    internal sealed class RefactorMigrationCSharpOperationsDocument
    {
        public int formatVersion = 1;
        public RefactorMigrationCSharpOperationSpec[] operations = Array.Empty<RefactorMigrationCSharpOperationSpec>();
    }

    [Serializable]
    internal sealed class RefactorMigrationCSharpOperationSpec
    {
        public string targetPath;
        public string operation;
        public string typeName;
        public string methodName;
        public string anchor;
        public int occurrence;
        public string content;
        public string contentSourcePath;
        public string[] beforeContains = Array.Empty<string>();
        public string[] beforeNotContains = Array.Empty<string>();
        public string[] afterContains = Array.Empty<string>();
        public string[] afterNotContains = Array.Empty<string>();
    }

    internal sealed class RefactorMigrationStageBuildResult
    {
        public string StageId { get; set; }
        public string StageVersion { get; set; }
        public string OutputPath { get; set; }
        public string PackageSha256 { get; set; }
        public int PackageFileCount { get; set; }
        public int InstallFileCount { get; set; }
        public int CSharpOperationCount { get; set; }
        public int AutoRequiredFileCount { get; set; }
        public string DryRunReport { get; set; }
    }
}
#endif
