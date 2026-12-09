#if UNITY_EDITOR
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEditor;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationTemplateExporter
    {
        public static string ExportTemplate()
        {
            string output = EditorUtility.SaveFilePanel(
                "Export Migration Template",
                RefactorMigrationPaths.ProjectRoot,
                "stage_template.zip",
                "zip");

            if (string.IsNullOrEmpty(output))
                return "Template export cancelled.";

            var manifest = new RefactorMigrationManifest
            {
                stageId = "example-stage",
                stageVersion = "1.0.0",
                description = "Replace with a real migration description.",
                projectId = UnityEngine.Application.productName,
                unityVersionPrefix = UnityEngine.Application.unityVersion,
                requiredFiles = Array.Empty<RequiredFileSpec>(),
                requiredTypes = Array.Empty<string>(),
                installFiles = Array.Empty<InstallFileSpec>(),
                assetOperations = Array.Empty<SerializedPropertyOperation>(),
                prefabOperations = Array.Empty<PrefabOperation>(),
                handlers = Array.Empty<MigrationHandlerSpec>(),
                deleteAfterCompile = Array.Empty<string>(),
                finalValidation = new FinalValidationSpec()
            };

            using (var file = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create, false))
            {
                WriteText(archive, "manifest.json", UnityEngine.JsonUtility.ToJson(manifest, true));
                WriteText(archive, "README.txt",
                    "Refactor Migration package\n\n" +
                    "- manifest.json controls install, asset/prefab operations, handlers and deletion.\n" +
                    "- Put installable files inside Files/ and reference them through installFiles[].sourcePath.\n" +
                    "- Stage-specific handlers may be installed by the package, executed after compilation, and deleted through deleteAfterCompile.\n");
                archive.CreateEntry("Files/");
                archive.CreateEntry("Migration/");
            }

            return $"Template exported: {output}";
        }

        private static void WriteText(ZipArchive archive, string path, string text)
        {
            ZipArchiveEntry entry = archive.CreateEntry(path, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                writer.Write(text);
        }
    }
}
#endif
