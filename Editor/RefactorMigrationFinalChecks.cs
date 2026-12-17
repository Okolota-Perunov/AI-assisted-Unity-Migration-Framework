#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationFinalChecks
    {
        internal static void Preview(FinalValidationSpec v, MigrationReportBuilder r)
        {
            if (v == null) return;
            foreach (var o in v.expectedProperties ?? Array.Empty<ExtendedOperation>())
            {
                if (o == null || !RefactorMigrationPaths.IsSafeAssetPath(o.targetPath) || string.IsNullOrEmpty(o.propertyPath) ||
                    o.value == null || !new[] {"string","bool","int","long","float","double","enum","color","vector2","vector3","vector4","null","object_reference"}.Contains(o.value.kind))
                    r.Error("Final validation preview", "Invalid expected property assertion.", o?.targetPath);
                else if (o.operation == "set_project_setting")
                {
                    try { RefactorMigrationProjectSettings.Preview(o); }
                    catch (Exception ex) { r.Error("Final validation preview", ex.Message, o.targetPath); }
                }
                else if (!o.targetPath.StartsWith("Assets/", StringComparison.Ordinal))
                    r.Error("Final validation preview", "Unsupported property assertion target.", o.targetPath);
            }
            if (v.validateBuildScenes && v.expectedBuildScenes == null)
                r.Error("Final validation preview", "Expected build scene array required.");
            foreach (var folder in v.requiredFolders ?? Array.Empty<string>())
                if (!RefactorMigrationPaths.IsSafeAssetPath(folder) || !folder.StartsWith("Assets/", StringComparison.Ordinal))
                    r.Error("Final validation preview", "Invalid required folder.", folder);
            foreach (var path in v.missingScriptCheckScenes ?? Array.Empty<string>())
                if (!RefactorMigrationPaths.IsSafeAssetPath(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) || Path.GetExtension(path) != ".unity" || SceneManager.GetSceneByPath(path).isLoaded)
                    r.Error("Final validation preview", "Invalid or open validation scene.", path);
        }

        internal static void Validate(FinalValidationSpec v, MigrationReportBuilder r)
        {
            foreach (string folder in v.requiredFolders ?? Array.Empty<string>())
                Check(r, folder, () => {
                    if (!RefactorMigrationPaths.IsSafeAssetPath(folder) || !folder.StartsWith("Assets/", StringComparison.Ordinal) || !AssetDatabase.IsValidFolder(folder))
                        throw new InvalidOperationException("Required folder missing or invalid.");
                });
            foreach (var o in v.expectedProperties ?? Array.Empty<ExtendedOperation>())
                Check(r, o?.targetPath, () => ValidateProperty(o));
            foreach (string path in v.missingScriptCheckScenes ?? Array.Empty<string>())
                Check(r, path, () => WithScene(path, scene => {
                    if (scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<Transform>(true))
                        .Any(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) != 0))
                        throw new InvalidOperationException("Scene contains missing scripts.");
                }));
            if (v.validateBuildScenes)
                Check(r, "ProjectSettings/EditorBuildSettings.asset", () => {
                    RefactorMigrationExtended.ValidateBuildScenes(v.expectedBuildScenes);
                    foreach (var s in v.expectedBuildScenes)
                        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(s.path) == null) throw new InvalidOperationException("Missing build scene: " + s.path);
                });
        }

        static void Check(MigrationReportBuilder r, string path, Action action)
        {
            try { action(); r.Info("Final validation", "Assertion passed.", path); }
            catch (Exception ex) { r.Error("Final validation", ex.Message, path); }
        }

        static void ValidateProperty(ExtendedOperation o)
        {
            if (o == null || !RefactorMigrationPaths.IsSafeAssetPath(o.targetPath) || o.value == null ||
                string.IsNullOrEmpty(o.propertyPath)) throw new InvalidOperationException("Invalid property assertion.");
            if (o.operation == "set_project_setting") { RefactorMigrationProjectSettings.Validate(o); return; }
            if (!o.targetPath.StartsWith("Assets/", StringComparison.Ordinal)) throw new InvalidOperationException("Expected an Assets path.");
            if (Path.GetExtension(o.targetPath) == ".unity")
            {
                WithScene(o.targetPath, scene => Compare(ComponentAt(RefactorMigrationExtended.Resolve(null, scene, o.childPath), o), o));
            }
            else if (Path.GetExtension(o.targetPath) == ".prefab" && !string.IsNullOrEmpty(o.componentType))
            {
                var root = PrefabUtility.LoadPrefabContents(o.targetPath);
                try { Compare(ComponentAt(RefactorMigrationExtended.Resolve(root, default, o.childPath), o), o); }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }
            else Compare(AssetDatabase.LoadMainAssetAtPath(o.targetPath), o);
        }

        static Component ComponentAt(Transform t, ExtendedOperation o)
        {
            Type type = RefactorMigrationTypeResolver.Resolve(o.componentType);
            if (t == null || type == null || !typeof(Component).IsAssignableFrom(type)) throw new InvalidOperationException("Component target not resolved.");
            var list = t.GetComponents(type);
            if (o.componentIndex < 0 || o.componentIndex >= list.Length) throw new InvalidOperationException("Component index out of range.");
            return list[o.componentIndex];
        }

        static void WithScene(string path, Action<Scene> action)
        {
            if (!RefactorMigrationPaths.IsSafeAssetPath(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                Path.GetExtension(path) != ".unity" || AssetDatabase.LoadAssetAtPath<SceneAsset>(path) == null)
                throw new InvalidOperationException("Invalid scene path.");
            var scene = SceneManager.GetSceneByPath(path);
            if (scene.isLoaded) throw new InvalidOperationException("Close scene before final validation: " + path);
            var active = SceneManager.GetActiveScene();
            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try { action(scene); }
            finally { EditorSceneManager.CloseScene(scene, true); if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active); }
        }

        static void Compare(Object target, ExtendedOperation o)
        {
            if (target == null) throw new InvalidOperationException("Missing property target.");
            var so = new SerializedObject(target);
            var p = so.FindProperty(o.propertyPath);
            if (p == null) throw new InvalidOperationException("Property not found: " + o.propertyPath);
            var v = o.value; bool ok;
            switch (v.kind)
            {
                case "string": ok = p.propertyType == SerializedPropertyType.String && p.stringValue == (v.stringValue ?? ""); break;
                case "bool": ok = p.propertyType == SerializedPropertyType.Boolean && p.boolValue == v.boolValue; break;
                case "int": ok = p.propertyType == SerializedPropertyType.Integer && p.longValue == v.intValue; break;
                case "long": ok = p.propertyType == SerializedPropertyType.Integer && p.longValue == v.longValue; break;
                case "float": case "double": ok = p.propertyType == SerializedPropertyType.Float && Math.Abs(p.doubleValue - v.floatValue) <= 1e-6 * Math.Max(1, Math.Abs(v.floatValue)); break;
                case "enum": ok = p.propertyType == SerializedPropertyType.Enum && (string.IsNullOrEmpty(v.stringValue) ? p.enumValueIndex == v.intValue :
                    p.enumValueIndex >= 0 && p.enumValueIndex < p.enumNames.Length && string.Equals(p.enumNames[p.enumValueIndex], v.stringValue, StringComparison.OrdinalIgnoreCase)); break;
                case "color": ok = p.propertyType == SerializedPropertyType.Color && p.colorValue == new Color(v.x,v.y,v.z,v.w); break;
                case "vector2": ok = p.propertyType == SerializedPropertyType.Vector2 && p.vector2Value == new Vector2(v.x,v.y); break;
                case "vector3": ok = p.propertyType == SerializedPropertyType.Vector3 && p.vector3Value == new Vector3(v.x,v.y,v.z); break;
                case "vector4": ok = p.propertyType == SerializedPropertyType.Vector4 && p.vector4Value == new Vector4(v.x,v.y,v.z,v.w); break;
                case "null": case "object_reference":
                    var expected = v.kind == "null" ? null : RefactorMigrationOperations.ResolveReference(v.objectReference);
                    ok = p.propertyType == SerializedPropertyType.ObjectReference && p.objectReferenceValue == expected &&
                         (expected != null || RefactorMigrationOperations.HasEmptyReferenceId(p)); break;
                default: throw new InvalidOperationException("Unsupported assertion kind: " + v.kind);
            }
            if (!ok) throw new InvalidOperationException("Serialized property mismatch: " + o.propertyPath + " (" + v.kind + ")");
        }
    }
}
#endif
