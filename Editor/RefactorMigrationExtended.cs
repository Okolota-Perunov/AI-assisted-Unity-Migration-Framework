#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationExtended
    {
        const string BuildSettings = "ProjectSettings/EditorBuildSettings.asset";
        static ExtendedOperation[] Ops(RefactorMigrationManifest m) => m.extendedOperations ?? Array.Empty<ExtendedOperation>();
        public static IEnumerable<string> AffectedPaths(RefactorMigrationManifest m) => Ops(m).Where(o => o != null).Select(o => IsBuildOp(o.operation) ? BuildSettings : o.targetPath);
        internal static bool IsBuildOp(string operation) => operation == "add_build_scene" || operation == "remove_build_scene" || operation == "set_build_scenes";
        internal static BuildSceneSpec[] ReadBuildScenes() => EditorBuildSettings.scenes.Select(s => new BuildSceneSpec { path = s.path, enabled = s.enabled }).ToArray();
        internal static void SetBuildScenes(BuildSceneSpec[] scenes) => EditorBuildSettings.scenes = scenes.Select(s => new EditorBuildSettingsScene(s.path, s.enabled)).ToArray();
        internal static void ValidateBuildScenes(BuildSceneSpec[] expected)
        {
            var actual = ReadBuildScenes();
            if (expected == null || actual.Length != expected.Length || actual.Where((s,i) => expected[i] == null || s.path != expected[i].path || s.enabled != expected[i].enabled).Any())
                throw new InvalidOperationException("Build scene order or enabled flags differ.");
        }
        static bool ValidScenePath(string path) => RefactorMigrationPaths.IsSafeAssetPath(path) && path.StartsWith("Assets/", StringComparison.Ordinal) && Path.GetExtension(path) == ".unity";
        public static void Preview(RefactorMigrationManifest m, MigrationReportBuilder r)
        {
            var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buildScenes = ReadBuildScenes().ToList();
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Ops(m))
            {
                try
                {
                    if (o == null || !RefactorMigrationPaths.IsSafeAssetPath(o.targetPath)) throw new InvalidDataException("Invalid extended target.");
                    if (o.operation == "set_project_setting")
                    {
                        RefactorMigrationProjectSettings.Preview(o);
                        if (!(m.requiredFiles ?? Array.Empty<RequiredFileSpec>()).Any(f => f != null && f.path == o.targetPath && System.Text.RegularExpressions.Regex.IsMatch(f.sha256 ?? "", "^[a-fA-F0-9]{64}$")))
                            throw new InvalidDataException("Project setting mutation requires a SHA-256 precondition for its settings file.");
                        r.Change("Settings preview", o.propertyPath + " (typed API)", o.targetPath); continue;
                    }
                    if (o.operation == "set_build_scenes")
                    {
                        if (o.targetPath != BuildSettings || o.scenes == null) throw new InvalidDataException("Explicit build settings path and scenes array required.");
                        if (o.scenes.Length == 0 && !o.allowEmptyBuildScenes) throw new InvalidDataException("Explicit allowEmptyBuildScenes required to clear the list.");
                        RequireBuildSettingsHash(m);
                        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var s in o.scenes)
                            if (s == null || !ValidScenePath(s.path) || !unique.Add(s.path) ||
                                (folders.Contains(s.path) || (!File.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(s.path)) && !created.Contains(s.path))))
                                throw new InvalidDataException("Invalid, duplicate or missing build scene.");
                        buildScenes = o.scenes.ToList();
                        r.Change("Extended preview", "Replace global build scene list", o.targetPath); continue;
                    }
                    if (!o.targetPath.StartsWith("Assets/", StringComparison.Ordinal)) throw new InvalidDataException("Invalid extended target.");
                    string full = RefactorMigrationPaths.ToAbsoluteProjectPath(o.targetPath);
                    bool exists = File.Exists(full) || created.Contains(o.targetPath);
                    switch (o.operation)
                    {
                        case "create_folder":
                            if (exists || Directory.Exists(full) || File.Exists(full + ".meta")) throw new InvalidDataException("Folder target must be absent.");
                            string parent = Path.GetDirectoryName(o.targetPath).Replace('\\', '/');
                            if (parent != "Assets" && !Directory.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(parent)) && !folders.Contains(parent))
                                throw new InvalidDataException("Create parent folder first.");
                            if ((m.installFiles ?? Array.Empty<InstallFileSpec>()).Any(f => f != null && (string.Equals(f.destinationPath, o.targetPath, StringComparison.OrdinalIgnoreCase) || string.Equals(f.destinationPath, o.targetPath + ".meta", StringComparison.OrdinalIgnoreCase) || (f.destinationPath ?? "").StartsWith(o.targetPath + "/", StringComparison.OrdinalIgnoreCase))))
                                throw new InvalidDataException("Install already creates this directory; omit explicit create_folder.");
                            folders.Add(o.targetPath); created.Add(o.targetPath); break;
                        case "create_prefab": case "create_scene": case "create_scriptable_object":
                            string ext = o.operation == "create_prefab" ? ".prefab" : o.operation == "create_scene" ? ".unity" : ".asset";
                            if (exists || Directory.Exists(full) || File.Exists(full + ".meta") || Path.GetExtension(full) != ext) throw new InvalidDataException("Create requires an absent target and correct extension.");
                            if (o.operation == "create_scriptable_object" && string.IsNullOrWhiteSpace(o.componentType)) throw new InvalidDataException("ScriptableObject type required.");
                            if (o.operation == "create_prefab" && !string.IsNullOrEmpty(o.name) && o.name.Contains("/")) throw new InvalidDataException("Invalid prefab root name.");
                            created.Add(o.targetPath); break;
                        case "add_build_scene":
                            if (!exists || folders.Contains(o.targetPath) || !ValidScenePath(o.targetPath) || buildScenes.Any(s => s.path == o.targetPath)) throw new InvalidDataException("Build scene must exist and not already be registered.");
                            buildScenes.Add(new BuildSceneSpec { path = o.targetPath, enabled = true }); break;
                        case "remove_build_scene":
                            RequireBuildSettingsHash(m);
                            if (!ValidScenePath(o.targetPath) || !buildScenes.Any(s => s.path == o.targetPath)) throw new InvalidDataException("Build scene must be registered before removal.");
                            buildScenes.RemoveAll(s => s.path == o.targetPath); break;
                        case "create_game_object": case "delete_game_object": case "clone_game_object": case "move_game_object":
                        case "add_component": case "remove_component":
                            if (!exists || folders.Contains(o.targetPath) || (Path.GetExtension(full) != ".prefab" && Path.GetExtension(full) != ".unity")) throw new InvalidDataException("Hierarchy operation requires a prefab or scene.");
                            if ((o.operation == "create_game_object" || o.operation == "clone_game_object") && (string.IsNullOrWhiteSpace(o.name) || o.name.Contains("/"))) throw new InvalidDataException("A unique simple object name is required.");
                            break;
                        case "set_property":
                            if (!exists || folders.Contains(o.targetPath) || string.IsNullOrWhiteSpace(o.propertyPath)) throw new InvalidDataException("Property target and path required."); break;
                        case "add_array_element": case "remove_array_element":
                            if (!exists || folders.Contains(o.targetPath) || string.IsNullOrWhiteSpace(o.propertyPath) || o.index < 0) throw new InvalidDataException("Array target, property and nonnegative index required."); break;
                        default: throw new InvalidDataException("Unknown extended operation: " + o.operation);
                    }
                    r.Change("Extended preview", o.operation + " (shape/order only; hierarchy checked at Apply)", o.targetPath);
                }
                catch (Exception ex) { r.Error("Extended preview", ex.Message, o?.targetPath); }
            }
        }
        static void RequireBuildSettingsHash(RefactorMigrationManifest manifest)
        {
            if (File.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(BuildSettings)) &&
                !(manifest.requiredFiles ?? Array.Empty<RequiredFileSpec>()).Any(f => f != null && f.path == BuildSettings &&
                    System.Text.RegularExpressions.Regex.IsMatch(f.sha256 ?? "", "^[a-fA-F0-9]{64}$")))
                throw new InvalidDataException("Replacing/removing build scenes requires a SHA-256 precondition for global Build Settings.");
        }
        public static void Apply(RefactorMigrationManifest m, MigrationReportBuilder r)
        {
            foreach (var o in Ops(m))
            {
                try { Execute(o, r); if (r.HasErrors) return; r.Change("Extended", o.operation, o.targetPath); }
                catch (Exception ex) { r.Error("Extended", ex.ToString(), o?.targetPath); return; }
            }
        }
        static void Execute(ExtendedOperation o, MigrationReportBuilder r)
        {
            string path = o.targetPath;
            string full = RefactorMigrationPaths.ToAbsoluteProjectPath(path);
            if (o.operation == "set_project_setting") { RefactorMigrationProjectSettings.Apply(o); return; }
            if (o.operation == "create_folder")
            {
                if (Directory.Exists(full) || File.Exists(full) || File.Exists(full + ".meta")) throw new IOException("Folder already exists.");
                string parent = Path.GetDirectoryName(path).Replace('\\', '/');
                if (!AssetDatabase.IsValidFolder(parent)) throw new IOException("Parent folder missing.");
                string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
                if (string.IsNullOrEmpty(guid) || AssetDatabase.GUIDToAssetPath(guid) != path) throw new IOException("Folder creation failed.");
                return;
            }
            if (o.operation == "set_build_scenes")
            {
                foreach (var s in o.scenes) if (AssetDatabase.LoadAssetAtPath<SceneAsset>(s.path) == null) throw new InvalidOperationException("Scene missing: " + s.path);
                SetBuildScenes(o.scenes); ValidateBuildScenes(o.scenes); return;
            }
            if (o.operation == "remove_build_scene")
            {
                var scenes = ReadBuildScenes();
                if (!scenes.Any(s => s.path == path)) throw new InvalidOperationException("Scene is not registered.");
                SetBuildScenes(scenes.Where(s => s.path != path).ToArray()); return;
            }
            if (o.operation.StartsWith("create_", StringComparison.Ordinal) && (o.operation == "create_prefab" || o.operation == "create_scene" || o.operation == "create_scriptable_object"))
            {
                if (File.Exists(full) || File.Exists(full + ".meta") || Directory.Exists(full)) throw new IOException("Target already exists.");
                Directory.CreateDirectory(Path.GetDirectoryName(full)); AssetDatabase.Refresh();
                if (o.operation == "create_scriptable_object")
                {
                    Type t = RefactorMigrationTypeResolver.Resolve(o.componentType);
                    if (t == null || t.IsAbstract || !typeof(ScriptableObject).IsAssignableFrom(t)) throw new InvalidOperationException("Invalid ScriptableObject type.");
                    AssetDatabase.CreateAsset(ScriptableObject.CreateInstance(t), path); return;
                }
                if (o.operation == "create_prefab")
                {
                    var preview = EditorSceneManager.NewPreviewScene();
                    GameObject go = null;
                    try
                    {
                        go = new GameObject(string.IsNullOrEmpty(o.name) ? Path.GetFileNameWithoutExtension(path) : o.name);
                        SceneManager.MoveGameObjectToScene(go, preview);
                        PrefabUtility.SaveAsPrefabAsset(go, path, out bool ok); if (!ok) throw new IOException("Prefab save failed.");
                    }
                    finally { if (go != null) Object.DestroyImmediate(go); EditorSceneManager.ClosePreviewScene(preview); } return;
                }
                Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                try { if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException("Scene save failed."); }
                finally { EditorSceneManager.CloseScene(scene, true); } return;
            }
            if (o.operation == "add_build_scene")
            {
                if (AssetDatabase.LoadAssetAtPath<SceneAsset>(path) == null) throw new InvalidOperationException("Scene missing.");
                var scenes = EditorBuildSettings.scenes.ToList();
                if (scenes.Any(x => x.path == path)) throw new InvalidOperationException("Scene already registered.");
                scenes.Add(new EditorBuildSettingsScene(path, true)); EditorBuildSettings.scenes = scenes.ToArray(); return;
            }
            if (Path.GetExtension(path) == ".prefab")
            {
                var root = PrefabUtility.LoadPrefabContents(path);
                try { Edit(o, root, default, r); if (!r.HasErrors) { PrefabUtility.SaveAsPrefabAsset(root, path, out bool ok); if (!ok) throw new IOException("Prefab save failed."); } }
                finally { PrefabUtility.UnloadPrefabContents(root); } return;
            }
            if (Path.GetExtension(path) == ".unity")
            {
                if (SceneManager.GetSceneByPath(path).isLoaded) throw new InvalidOperationException("Close target scene before migration.");
                var active = SceneManager.GetActiveScene();
                var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                try { Edit(o, null, scene, r); if (!r.HasErrors && !EditorSceneManager.SaveScene(scene)) throw new IOException("Scene save failed."); }
                finally { EditorSceneManager.CloseScene(scene, true); if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active); } return;
            }
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null) throw new InvalidOperationException("Asset missing.");
            EditProperty(o, asset, r);
        }
        internal static Transform Resolve(GameObject root, Scene scene, string path)
        {
            if (string.IsNullOrEmpty(path)) return root == null ? null : root.transform;
            var parts = path.Split('/');
            if (parts.Any(string.IsNullOrWhiteSpace)) throw new InvalidOperationException("Invalid hierarchy path.");
            Transform current = root == null ? null : root.transform;
            int i = 0;
            if (root == null)
            {
                current = scene.GetRootGameObjects().Where(x => x.name == parts[0]).Select(x => x.transform).Single(); i = 1;
            }
            for (; i < parts.Length; i++) current = Enumerable.Range(0, current.childCount).Select(current.GetChild).Where(x => x.name == parts[i]).Single();
            return current;
        }
        static void EnsureName(Transform parent, Scene scene, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains("/")) throw new InvalidOperationException("Invalid object name.");
            bool exists = parent == null ? scene.GetRootGameObjects().Any(x => x.name == name) : Enumerable.Range(0,parent.childCount).Any(i => parent.GetChild(i).name == name);
            if (exists) throw new InvalidOperationException("Duplicate sibling name: " + name);
        }
        static void Edit(ExtendedOperation o, GameObject root, Scene scene, MigrationReportBuilder r)
        {
            if (o.operation == "create_game_object")
            {
                var parent = Resolve(root, scene, o.parentPath); EnsureName(parent, scene, o.name);
                var go = new GameObject(o.name);
                if (parent != null) go.transform.SetParent(parent, false); else SceneManager.MoveGameObjectToScene(go, scene);
                return;
            }
            var target = Resolve(root, scene, o.childPath);
            if (target == null) throw new InvalidOperationException("Object path required.");
            if (o.operation == "delete_game_object")
            { if (root != null && target == root.transform) throw new InvalidOperationException("Cannot delete prefab root."); Object.DestroyImmediate(target.gameObject); return; }
            if (o.operation == "move_game_object" || o.operation == "clone_game_object")
            {
                if (root != null && target == root.transform) throw new InvalidOperationException("Cannot move or clone prefab root.");
                var parent = Resolve(root, scene, o.parentPath);
                if (parent == target || (parent != null && parent.IsChildOf(target))) throw new InvalidOperationException("Hierarchy cycle.");
                string name = o.operation == "clone_game_object" ? o.name : target.name;
                if (o.operation == "move_game_object" && parent == target.parent) return;
                EnsureName(parent, scene, name);
                if (o.operation == "clone_game_object")
                {
                    var clone = Object.Instantiate(target.gameObject); clone.name = name;
                    if (parent != null) clone.transform.SetParent(parent, false); else SceneManager.MoveGameObjectToScene(clone, scene);
                }
                else target.SetParent(parent, false);
                return;
            }
            Type type = RefactorMigrationTypeResolver.Resolve(o.componentType);
            if (type == null || !typeof(Component).IsAssignableFrom(type)) throw new InvalidOperationException("Component type missing.");
            if (o.operation == "add_component") { if (target.gameObject.AddComponent(type) == null) throw new InvalidOperationException("Add component failed."); return; }
            var components = target.GetComponents(type);
            if (o.componentIndex < 0 || o.componentIndex >= components.Length) throw new IndexOutOfRangeException("Component index invalid.");
            var component = components[o.componentIndex];
            if (o.operation == "remove_component") { if (component is Transform) throw new InvalidOperationException("Cannot remove Transform."); Object.DestroyImmediate(component); return; }
            EditProperty(o, component, r);
        }
        static void EditProperty(ExtendedOperation o, Object target, MigrationReportBuilder r)
        {
            var so = new SerializedObject(target); var prop = so.FindProperty(o.propertyPath);
            if (prop == null) throw new InvalidOperationException("Property missing: " + o.propertyPath);
            if (o.operation == "add_array_element" || o.operation == "remove_array_element")
            {
                if (!prop.isArray || prop.propertyType == SerializedPropertyType.String) throw new InvalidOperationException("Not an array.");
                if (o.operation == "add_array_element")
                {
                    if (o.index > prop.arraySize || o.value == null) throw new InvalidOperationException("Array insert requires valid index and value.");
                    prop.InsertArrayElementAtIndex(o.index);
                    if (!RefactorMigrationOperations.TryApplyValue(prop.GetArrayElementAtIndex(o.index), "set", o.value, r, o.targetPath)) return;
                }
                else
                {
                    if (o.index >= prop.arraySize) throw new IndexOutOfRangeException();
                    int size = prop.arraySize; prop.DeleteArrayElementAtIndex(o.index);
                    if (prop.arraySize == size) prop.DeleteArrayElementAtIndex(o.index);
                    if (prop.arraySize != size - 1) throw new InvalidOperationException("Array removal failed.");
                }
            }
            else if (!RefactorMigrationOperations.TryApplyValue(prop, "set", o.value, r, o.targetPath)) return;
            so.ApplyModifiedPropertiesWithoutUndo(); EditorUtility.SetDirty(target);
        }
    }
}
#endif
