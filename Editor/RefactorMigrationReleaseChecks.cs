#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationReleaseChecks
    {
        internal static IEnumerable<(string path, MigrationReport report)> History()
        {
            RefactorMigrationPaths.EnsureDirectories();
            foreach (var path in Directory.GetFiles(RefactorMigrationPaths.ReportsRoot, "*.json").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                MigrationReport r = null;
                try { r = RefactorMigrationJson.Read<MigrationReport>(path); } catch { }
                if (r != null) yield return (path, r);
            }
        }
        internal static void MarkRolledBack(string backup)
        {
            if (string.IsNullOrEmpty(backup)) return;
            foreach (var item in History().Where(x => x.report.backupZipPath == backup && x.report.status == "completed").ToArray())
            { item.report.status = "rolled_back"; RefactorMigrationJson.Write(item.path, item.report); }
        }
        internal static void Preflight(RefactorMigrationPackage package, MigrationReportBuilder r)
        {
            var m = package.Manifest;
            var history = History().Select(x => x.report).Where(x => x.status == "completed").ToArray();
            if (history.Any(x => x.stageId == m.stageId && x.stageVersion == m.stageVersion)) r.Error("History", "This stage/version is already recorded as completed. Use a new version for a follow-up.");
            foreach (var dep in m.dependencies ?? Array.Empty<MigrationDependency>())
            {
                if (dep == null || string.IsNullOrWhiteSpace(dep.stageId) || !Version.TryParse(dep.minimumVersion, out Version min) || !history.Any(x => x.stageId == dep.stageId && Version.TryParse(x.stageVersion, out Version actual) && actual.CompareTo(min) >= 0))
                    r.Error("Dependency", "Missing completed stage/version: " + dep?.stageId + " >= " + dep?.minimumVersion);
            }
            if (!string.IsNullOrEmpty(m.requiredBuildTarget) && m.requiredBuildTarget != EditorUserBuildSettings.activeBuildTarget.ToString()) r.Error("Compatibility", "Required build target: " + m.requiredBuildTarget);
            var installed = new HashSet<string>(UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Select(x => x.name));
            foreach (string id in m.requiredPackageIds ?? Array.Empty<string>()) if (!installed.Contains(id)) r.Error("Compatibility", "Required package missing: " + id);
            var target = UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            var defines = PlayerSettings.GetScriptingDefineSymbols(target).Split(';');
            foreach (string define in m.requiredScriptingDefines ?? Array.Empty<string>()) if (!defines.Contains(define)) r.Error("Compatibility", "Required scripting define missing: " + define);
            foreach (var o in m.extendedOperations ?? Array.Empty<ExtendedOperation>())
                if (o != null && o.targetPath != null && o.targetPath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && o.operation != "add_build_scene" && o.operation != "remove_build_scene" && UnityEngine.SceneManagement.SceneManager.GetSceneByPath(o.targetPath).isLoaded)
                    r.Error("Preflight", "Close the target scene before editing it.", o.targetPath);
            foreach (var op in m.assetOperations ?? Array.Empty<SerializedPropertyOperation>())
                if (op != null && !(op.targetPath ?? "").StartsWith("Assets/", StringComparison.Ordinal))
                    r.Error("Preflight", "Legacy asset operations require Assets paths.", op.targetPath);
            foreach (var op in m.prefabOperations ?? Array.Empty<PrefabOperation>())
                if (op != null && !(op.prefabPath ?? "").StartsWith("Assets/", StringComparison.Ordinal))
                    r.Error("Preflight", "Prefab operations require Assets paths.", op.prefabPath);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long payloadBytes = 0;
            foreach (var i in m.installFiles ?? Array.Empty<InstallFileSpec>())
            {
                if (i == null || !RefactorMigrationPaths.IsSafeAssetPath(i.destinationPath)) { r.Error("Preflight", "Invalid install destination."); continue; }
                if (!paths.Add(i.destinationPath)) r.Error("Preflight", "Duplicate install destination.", i.destinationPath);
                if (i.destinationPath.StartsWith("ProjectSettings/", StringComparison.Ordinal)) r.Error("Preflight", "Use typed extended operations instead of raw ProjectSettings replacement.");
                var src = package.ResolvePackageFile(i.sourcePath);
                if (!File.Exists(src)) continue;
                payloadBytes += new FileInfo(src).Length;
                if (i.destinationPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) CheckApi(File.ReadAllText(src), i.destinationPath, r);
                if (i.destinationPath.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var asm = JsonUtility.FromJson<AssemblyShape>(File.ReadAllText(src));
                        if (asm == null || string.IsNullOrWhiteSpace(asm.name)) r.Error("Compatibility", "Assembly definition has no name.", i.destinationPath);
                        else foreach (string reference in asm.references ?? Array.Empty<string>())
                            if (reference.StartsWith("GUID:", StringComparison.Ordinal) && string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(reference.Substring(5))))
                                r.Warning("Compatibility", "Assembly GUID not currently resolved (may be supplied by package): " + reference, i.destinationPath);
                    }
                    catch(Exception ex) { r.Error("Compatibility", "Invalid asmdef: " + ex.Message, i.destinationPath); }
                }
                if (i.destinationPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) && File.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(i.destinationPath)))
                {
                    var old = Regex.Match(File.ReadAllText(RefactorMigrationPaths.ToAbsoluteProjectPath(i.destinationPath)), @"(?m)^guid:\s*(\w+)");
                    var next = Regex.Match(File.ReadAllText(src), @"(?m)^guid:\s*(\w+)");
                    if (!old.Success || !next.Success || old.Groups[1].Value != next.Groups[1].Value) r.Error("Preflight", "Existing meta GUID must not change.", i.destinationPath);
                }
            }
            foreach (var h in m.handlers ?? Array.Empty<MigrationHandlerSpec>())
                if (h != null && h.id == "migration.csharp.operations.v1")
                {
                    var src = package.ResolvePackageFile(h.inputPath);
                    if (File.Exists(src)) CheckApi(File.ReadAllText(src), h.inputPath, r);
                }
            foreach (var raw in m.deleteAfterCompile ?? Array.Empty<string>())
            {
                if (!RefactorMigrationPaths.IsSafeAssetPath(raw) || !raw.StartsWith("Assets/", StringComparison.Ordinal) || raw.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || Directory.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(raw))) r.Error("Preflight", "Delete requires a single Assets file, not a folder or meta.", raw);
                else if (raw.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && UnityEngine.SceneManagement.SceneManager.GetSceneByPath(raw).isLoaded) r.Error("Preflight", "Close the scene before deletion.", raw);
            }
            var drive = new DriveInfo(Path.GetPathRoot(RefactorMigrationPaths.ProjectRoot));
            if (drive.AvailableFreeSpace < payloadBytes * 2 + 32L * 1024 * 1024) r.Error("Preflight", "Insufficient free disk space for installation reserve.");
            r.Info("Compatibility", "Unity " + Application.unityVersion + "; active target " + EditorUserBuildSettings.activeBuildTarget + ". API heuristics are warnings; Unity compilation remains authoritative.");
        }
        [Serializable] sealed class AssemblyShape { public string name; public string[] references; }
        static void CheckApi(string source, string path, MigrationReportBuilder r)
        {
            if (Application.unityVersion.StartsWith("6000.6", StringComparison.Ordinal) && Regex.IsMatch(source, @"\bGetInstanceID\s*\("))
                r.Warning("Compatibility", "Potential CS0619: GetInstanceID is obsolete in Unity 6000.6; review GetEntityId or avoid identity dependence.", path);
        }
        internal static void CaptureReceipt(MigrationReport r)
        {
            var files = new List<FileReceipt>();
            if (string.IsNullOrEmpty(r.backupZipPath) || !File.Exists(r.backupZipPath)) return;
            using (var input = File.OpenRead(r.backupZipPath))
            using (var zip = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read))
            {
                var idx = zip.GetEntry("backup_index.json");
                if (idx == null) throw new InvalidDataException("Backup index missing.");
                BackupIndex index;
                using (var reader = new StreamReader(idx.Open())) index = JsonUtility.FromJson<BackupIndex>(reader.ReadToEnd());
                foreach (var e in index.entries ?? Array.Empty<BackupIndexEntry>())
                foreach (var file in new[] {e.projectPath, e.projectPath + ".meta"})
                {
                    var entry = zip.GetEntry("files/" + file); string before = "";
                    if (entry != null) using (var stream = entry.Open()) using (var sha = System.Security.Cryptography.SHA256.Create()) before = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    var absolute = RefactorMigrationPaths.ToAbsoluteProjectPath(e.projectPath) + (file == e.projectPath ? "" : ".meta");
                    string after = File.Exists(absolute) ? RefactorMigrationHash.ComputeSha256(absolute) : "";
                    files.Add(new FileReceipt {path = file, beforeSha256 = before, afterSha256 = after, change = before == after ? "unchanged" : before == "" ? "added" : after == "" ? "deleted" : "modified"});
                }
            }
            r.files = files.ToArray();
        }
        internal static string ExportReport(MigrationReport r)
        {
            if (r == null) return "No report available.";
            string path = EditorUtility.SaveFilePanel("Export AI Report", RefactorMigrationPaths.ProjectRoot, "migration-report-" + RefactorMigrationPaths.SanitizeFileName(r.stageId) + ".md", "md");
            if (string.IsNullOrEmpty(path)) return "Export cancelled.";
            var b = new StringBuilder();
            b.AppendLine("# Refactor Migration — AI report").AppendLine("- Unity: " + r.unityVersion).AppendLine("- Migrator: 1.0.0-rc.2").AppendLine("- Stage: " + r.stageId + " " + r.stageVersion).AppendLine("- Status: " + r.status).AppendLine("- Started UTC: " + r.startedAtUtc).AppendLine("- Finished UTC: " + r.finishedAtUtc).AppendLine("- Backup exists: " + (!string.IsNullOrEmpty(r.backupZipPath) && File.Exists(r.backupZipPath))).AppendLine();
            b.AppendLine("## Diagnostics");
            foreach (var e in r.entries ?? Array.Empty<MigrationReportEntry>()) b.AppendLine($"- [{e.severity}] {e.category}: {e.message} — {e.path}");
            b.AppendLine("\n## Manifest\n```json").AppendLine(r.manifestJson ?? "(unavailable for older reports)").AppendLine("```");
            b.AppendLine("\n## File receipt (captured at transaction end, if available)");
            foreach (var f in r.files ?? Array.Empty<FileReceipt>()) b.AppendLine($"- {f.change}: {f.path}: {f.beforeSha256} -> {f.afterSha256}");
            b.AppendLine("\n## Machine-readable receipt\n```json").AppendLine(JsonUtility.ToJson(r, true)).AppendLine("```");
            b.AppendLine("\n## Compiler source context (current file, review for secrets)");
            foreach (var e in (r.entries ?? Array.Empty<MigrationReportEntry>()).Where(x => x.category == "Compiler" && x.severity == "error").Take(30))
            {
                try
                {
                    string file = e.path.Replace('\\','/');
                    if (!RefactorMigrationPaths.IsSafeAssetPath(file) || !file.EndsWith(".cs")) continue;
                    var match = Regex.Match(e.message, @":(\d+):(\d+):");
                    if (!match.Success) continue;
                    int line = int.Parse(match.Groups[1].Value); var lines = File.ReadAllLines(RefactorMigrationPaths.ToAbsoluteProjectPath(file));
                    b.AppendLine("\n" + file + "\n````csharp");
                    for (int i = Math.Max(0, line - 5); i < Math.Min(lines.Length, line + 4); i++) b.AppendLine((i+1) + ": " + lines[i]);
                    b.AppendLine("````");
                } catch (Exception ex) { b.AppendLine("Context unavailable: " + ex.Message); }
            }
            File.WriteAllText(path, b.ToString(), new UTF8Encoding(false)); return "AI report exported: " + path;
        }
    }
    public sealed class RefactorMigrationHistoryWindow : EditorWindow
    {
        Vector2 scroll;
        [MenuItem("Tools/Refactor Migration/History")]
        public static void Open() => GetWindow<RefactorMigrationHistoryWindow>("Migration History");
        void OnGUI()
        {
            if (GUILayout.Button("Refresh")) Repaint();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (var item in RefactorMigrationReleaseChecks.History().Take(200))
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField(item.report.stageId + " " + item.report.stageVersion, EditorStyles.boldLabel);
                    EditorGUILayout.LabelField(item.report.status + " | " + item.report.startedAtUtc);
                    if (GUILayout.Button("Export AI Report (.md)")) { try { Debug.Log(RefactorMigrationReleaseChecks.ExportReport(item.report)); } catch(Exception ex) { Debug.LogException(ex); } }
                }
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
#endif
