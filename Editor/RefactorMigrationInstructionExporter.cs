#if UNITY_EDITOR
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationInstructionExporter
    {
        public static string Export()
        {
            string path = EditorUtility.SaveFilePanel("Export AI Instructions", RefactorMigrationPaths.ProjectRoot, "migration-context.md", "md");
            if (string.IsNullOrEmpty(path)) return "Export cancelled.";
            try
            {
                File.WriteAllText(path, Protocol + "\n## Current editor context\n\nProject: " + Application.productName + "\nUnity: " + Application.unityVersion + "\n", new UTF8Encoding(false));
                return "AI instructions exported: " + path;
            }
            catch (System.Exception exception) { return "Export failed: " + exception.Message; }
        }
        private const string Protocol = @"# Refactor Migration — AI package protocol v1

Use the supplied project dumps as the source of truth. Do not invent asset paths, GUIDs, serialized property names, types or hashes. Ask for missing context. Return a standard ZIP with manifest.json at its root, not inside an enclosing directory. UTF-8 JSON, no comments. Paths are relative, use forward slashes. Never use absolute paths or traversal. Review the plan before applying.

## Minimal manifest.json
```json
{""formatVersion"":1,""stageId"":""example-stage"",""stageVersion"":""1.0.0"",""description"":""Describe the change"",""requiredFiles"":[],""requiredTypes"":[],""installFiles"":[],""assetOperations"":[],""prefabOperations"":[],""handlers"":[],""deleteAfterCompile"":[],""finalValidation"":{}}
```
Optional projectId is descriptive; unityVersionPrefix is checked against the running editor. requiredFiles entries: path, sha256 (use actual current file hash). installFiles entries: sourcePath (e.g. Files/New.cs), destinationPath (e.g. Assets/Scripts/New.cs). Include payload files at their sourcePath inside the ZIP. Preserve existing asset metadata and GUIDs. deleteAfterCompile contains project paths to delete; do not delete unrelated assets.

## Serialized operations
assetOperations entries: targetPath, propertyPath, operation (set or clear), value. Value fields: kind, stringValue, intValue, longValue, floatValue, boolValue, x, y, z, w, objectReference (guid, path, fileId). Supported kinds: string, bool, int, long, float, double, enum, color, vector2, vector3, vector4, object_reference, null. prefabOperations entries: prefabPath, childPath (empty for root), operation (add_component, remove_component, set_property), componentType, componentIndex, propertyPath, value. Use exact serialized paths from dumps.

## C# changes
Prefer the Stage Authoring Builder for source edits. Supply a .stage.json file and any referenced local payloads. Its root fields: formatVersion (1), manifest (as above, installFiles must be empty), files, csharpOperations, includeSourceSpecInPackage, runDryRunAfterBuild. files entries: sourcePath, packagePath, destinationPath, requireDestinationSha256. csharpOperations entries: targetPath, operation, typeName, methodName, anchor, occurrence, content or contentSourcePath, beforeContains, beforeNotContains, afterContains, afterNotContains. Supported operations: replace_method, remove_method, add_member, replace_block, remove_block. Use exact anchors and pre/postconditions. Builder emits a ZIP and can run Dry Run. Alternatively a ZIP can include Migration/csharp-operations.json with formatVersion:1 and operations array (inline content only), and manifest.handlers entry {""id"":""migration.csharp.operations.v1"",""inputPath"":""Migration/csharp-operations.json""}. Custom handlers implement IRefactorMigrationHandler in namespace RefactorMigration.Editor; Preview, Apply and Validate must be implemented. Treat custom C# and installed scripts as executable code requiring human review; Dry Run is not a security sandbox.

## RC extended operations and dependencies
Optional dependencies entries: stageId, minimumVersion (numeric System.Version). History must record the dependency as completed; older installations may lack receipts. Optional requiredPackageIds, requiredScriptingDefines, requiredBuildTarget enforce compatibility. Extended operations are in extendedOperations, executed in array order after install compilation, before legacy assetOperations/prefabOperations and handlers. Each uses operation, targetPath, childPath, parentPath, name, componentType, componentIndex, propertyPath, index, value. Creation: create_prefab (name optional), create_scene, create_scriptable_object (componentType required). Targets must be absent. Hierarchy: create_game_object (parentPath/name), delete_game_object (childPath), clone_game_object (childPath/parentPath/name), move_game_object (childPath/parentPath), add_component/remove_component/set_property (childPath/componentType/componentIndex/propertyPath/value as applicable). Paths are relative to prefab root; empty selects root. Scene paths start at root GameObject name, empty parentPath means scene root. Sibling names must be unique for resolution. Close target scenes before Apply. add_build_scene uses targetPath of existing or earlier-created scene, updates global EditorBuildSettings. add_array_element/remove_array_element use propertyPath/index and value for insertion; for prefab/scene component use childPath/componentType/componentIndex too. Only supported typed serialized values, not arbitrary struct construction. For newly created assets use extended operations rather than legacy preview operations that require existing assets. Dry Run checks extended operation shapes and ordering, not full hierarchy simulation. Custom handlers must already be installed and expose GetAffectedProjectPaths(RefactorMigrationContext, string) returning IEnumerable<string>; all writes must be declared. Folder deletion is prohibited. Interrupted mutation phases require rollback. Compilation diagnostics and tracked-file receipts can be exported from history. Save unrelated work and review report content before sharing.

## Validation and workflow
finalValidation fields: requiredPaths, forbiddenPaths, requiredTypes, forbiddenTypes, missingScriptCheckPrefabs. Run Dry Run, inspect report, then Apply only after approval. Compilation may resume the migration automatically. Inspect final report and use Rollback Last Backup if needed. Keep version control and independent backups; arbitrary custom handler side effects may not be tracked. Never assume successful compilation or validation without editor feedback.
";
    }
}
#endif
