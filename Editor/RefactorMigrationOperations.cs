#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RefactorMigration.Editor
{
    internal static class RefactorMigrationOperations
    {
        public static void PreviewAssets(RefactorMigrationManifest manifest, MigrationReportBuilder report)
        {
            if (manifest.assetOperations == null)
                return;

            foreach (SerializedPropertyOperation operation in manifest.assetOperations)
                PreviewAssetOperation(operation, report);
        }

        public static void ApplyAssets(RefactorMigrationManifest manifest, MigrationReportBuilder report)
        {
            if (manifest.assetOperations == null)
                return;

            foreach (SerializedPropertyOperation operation in manifest.assetOperations)
                ApplyAssetOperation(operation, report);
        }

        public static void PreviewPrefabs(RefactorMigrationManifest manifest, MigrationReportBuilder report)
        {
            if (manifest.prefabOperations == null)
                return;

            foreach (PrefabOperation operation in manifest.prefabOperations)
            {
                if (operation == null)
                    continue;

                string path = RefactorMigrationPaths.NormalizeProjectPath(operation.prefabPath);
                if (!RefactorMigrationPaths.IsSafeAssetPath(path))
                {
                    report.Error("Prefab", "Unsafe prefab path.", operation.prefabPath);
                    continue;
                }

                if (!System.IO.File.Exists(RefactorMigrationPaths.ToAbsoluteProjectPath(path)))
                    report.Error("Prefab", "Prefab does not exist.", path);
                else
                    report.Change("Prefab preview", Describe(operation), path);
            }
        }

        public static void ApplyPrefabs(RefactorMigrationManifest manifest, MigrationReportBuilder report)
        {
            if (manifest.prefabOperations == null || manifest.prefabOperations.Length == 0)
                return;

            foreach (IGrouping<string, PrefabOperation> group in manifest.prefabOperations
                         .Where(operation => operation != null)
                         .GroupBy(operation => RefactorMigrationPaths.NormalizeProjectPath(operation.prefabPath),
                             StringComparer.OrdinalIgnoreCase))
            {
                string prefabPath = group.Key;
                if (!RefactorMigrationPaths.IsSafeAssetPath(prefabPath))
                {
                    report.Error("Prefab", "Unsafe prefab path.", prefabPath);
                    continue;
                }

                GameObject root = null;
                try
                {
                    root = PrefabUtility.LoadPrefabContents(prefabPath);
                    if (root == null)
                    {
                        report.Error("Prefab", "Failed to load prefab contents.", prefabPath);
                        continue;
                    }

                    bool changed = false;
                    foreach (PrefabOperation operation in group)
                        changed |= ApplyPrefabOperation(root, operation, report);

                    if (changed)
                    {
                        PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
                        report.Change("Prefab", "Saved migrated prefab.", prefabPath);
                    }
                }
                catch (Exception exception)
                {
                    report.Error("Prefab", exception.ToString(), prefabPath);
                }
                finally
                {
                    if (root != null)
                        PrefabUtility.UnloadPrefabContents(root);
                }
            }
        }

        private static void PreviewAssetOperation(SerializedPropertyOperation operation, MigrationReportBuilder report)
        {
            if (operation == null)
                return;

            string path = RefactorMigrationPaths.NormalizeProjectPath(operation.targetPath);
            if (!RefactorMigrationPaths.IsSafeAssetPath(path))
            {
                report.Error("Asset", "Unsafe asset path.", operation.targetPath);
                return;
            }

            Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
            {
                report.Error("Asset", "Asset cannot be loaded.", path);
                return;
            }

            var serialized = new SerializedObject(asset);
            SerializedProperty property = serialized.FindProperty(operation.propertyPath);
            if (property == null)
            {
                report.Error("Asset", $"Serialized property not found: {operation.propertyPath}", path);
                return;
            }

            report.Change("Asset preview", $"{operation.propertyPath}: {DescribeCurrent(property)} -> {DescribeRequested(operation)}", path);
        }

        private static void ApplyAssetOperation(SerializedPropertyOperation operation, MigrationReportBuilder report)
        {
            if (operation == null)
                return;

            string path = RefactorMigrationPaths.NormalizeProjectPath(operation.targetPath);
            if (!RefactorMigrationPaths.IsSafeAssetPath(path))
            {
                report.Error("Asset", "Unsafe asset path.", operation.targetPath);
                return;
            }

            Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
            {
                report.Error("Asset", "Asset cannot be loaded.", path);
                return;
            }

            var serialized = new SerializedObject(asset);
            SerializedProperty property = serialized.FindProperty(operation.propertyPath);
            if (property == null)
            {
                report.Error("Asset", $"Serialized property not found: {operation.propertyPath}", path);
                return;
            }

            string before = DescribeCurrent(property);
            if (!TryApplyValue(property, operation.operation, operation.value, report, path))
                return;

            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
            report.Change("Asset", $"{operation.propertyPath}: {before} -> {DescribeCurrent(property)}", path);
        }

        private static bool ApplyPrefabOperation(GameObject root, PrefabOperation operation, MigrationReportBuilder report)
        {
            Transform targetTransform = string.IsNullOrWhiteSpace(operation.childPath)
                ? root.transform
                : root.transform.Find(operation.childPath);

            if (targetTransform == null)
            {
                report.Error("Prefab", $"Child path not found: {operation.childPath}", operation.prefabPath);
                return false;
            }

            Type componentType = RefactorMigrationTypeResolver.Resolve(operation.componentType);
            if (componentType == null || !typeof(Component).IsAssignableFrom(componentType))
            {
                report.Error("Prefab", $"Component type cannot be resolved: {operation.componentType}", operation.prefabPath);
                return false;
            }

            string operationName = (operation.operation ?? string.Empty).Trim().ToLowerInvariant();
            switch (operationName)
            {
                case "add_component":
                {
                    if (targetTransform.GetComponent(componentType) != null)
                    {
                        report.Info("Prefab", $"Component already exists: {componentType.FullName}", operation.prefabPath);
                        return false;
                    }

                    targetTransform.gameObject.AddComponent(componentType);
                    report.Change("Prefab", $"Added component {componentType.FullName} at '{operation.childPath}'.", operation.prefabPath);
                    return true;
                }

                case "remove_component":
                {
                    Component component = GetComponent(targetTransform.gameObject, componentType, operation.componentIndex);
                    if (component == null)
                    {
                        report.Warning("Prefab", $"Component not found for removal: {componentType.FullName}", operation.prefabPath);
                        return false;
                    }

                    Object.DestroyImmediate(component, true);
                    report.Change("Prefab", $"Removed component {componentType.FullName} at '{operation.childPath}'.", operation.prefabPath);
                    return true;
                }

                case "set_property":
                {
                    Component component = GetComponent(targetTransform.gameObject, componentType, operation.componentIndex);
                    if (component == null)
                    {
                        report.Error("Prefab", $"Component not found: {componentType.FullName}", operation.prefabPath);
                        return false;
                    }

                    var serialized = new SerializedObject(component);
                    SerializedProperty property = serialized.FindProperty(operation.propertyPath);
                    if (property == null)
                    {
                        report.Error("Prefab", $"Property not found: {operation.propertyPath}", operation.prefabPath);
                        return false;
                    }

                    string before = DescribeCurrent(property);
                    if (!TryApplyValue(property, "set", operation.value, report, operation.prefabPath))
                        return false;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    report.Change("Prefab", $"{componentType.Name}.{operation.propertyPath}: {before} -> {DescribeCurrent(property)}", operation.prefabPath);
                    return true;
                }

                default:
                    report.Error("Prefab", $"Unknown prefab operation: {operation.operation}", operation.prefabPath);
                    return false;
            }
        }

        private static Component GetComponent(GameObject gameObject, Type type, int index)
        {
            Component[] components = gameObject.GetComponents(type);
            if (components == null || components.Length == 0)
                return null;
            int safeIndex = Mathf.Clamp(index, 0, components.Length - 1);
            return components[safeIndex];
        }

        internal static bool TryApplyValue(
            SerializedProperty property,
            string operation,
            SerializedValueSpec value,
            MigrationReportBuilder report,
            string path)
        {
            string op = (operation ?? "set").Trim().ToLowerInvariant();
            if (op == "clear")
            {
                switch (property.propertyType)
                {
                    case SerializedPropertyType.ObjectReference: property.objectReferenceValue = null; return true;
                    case SerializedPropertyType.String: property.stringValue = string.Empty; return true;
                    case SerializedPropertyType.Boolean: property.boolValue = false; return true;
                    case SerializedPropertyType.Integer: property.longValue = 0L; return true;
                    case SerializedPropertyType.Float: property.doubleValue = 0d; return true;
                    default:
                        report.Error("Serialized value", $"Clear is unsupported for {property.propertyType}.", path);
                        return false;
                }
            }

            if (op != "set")
            {
                report.Error("Serialized value", $"Unknown operation: {operation}", path);
                return false;
            }

            if (value == null)
            {
                report.Error("Serialized value", "Value is missing.", path);
                return false;
            }

            string kind = (value.kind ?? string.Empty).Trim().ToLowerInvariant();
            try
            {
                switch (kind)
                {
                    case "string": property.stringValue = value.stringValue ?? string.Empty; return true;
                    case "bool": property.boolValue = value.boolValue; return true;
                    case "int": property.intValue = value.intValue; return true;
                    case "long": property.longValue = value.longValue; return true;
                    case "float": property.floatValue = value.floatValue; return true;
                    case "double": property.doubleValue = value.floatValue; return true;
                    case "enum": return SetEnum(property, value.stringValue, value.intValue, report, path);
                    case "color": property.colorValue = new Color(value.x, value.y, value.z, value.w); return true;
                    case "vector2": property.vector2Value = new Vector2(value.x, value.y); return true;
                    case "vector3": property.vector3Value = new Vector3(value.x, value.y, value.z); return true;
                    case "vector4": property.vector4Value = new Vector4(value.x, value.y, value.z, value.w); return true;
                    case "object_reference": return SetObjectReference(property, value.objectReference, report, path);
                    case "null": property.objectReferenceValue = null; return true;
                    default:
                        report.Error("Serialized value", $"Unsupported value kind: {value.kind}", path);
                        return false;
                }
            }
            catch (Exception exception)
            {
                report.Error("Serialized value", $"Failed to set property '{property.propertyPath}': {exception.Message}", path);
                return false;
            }
        }

        private static bool SetEnum(
            SerializedProperty property,
            string enumName,
            int enumValue,
            MigrationReportBuilder report,
            string path)
        {
            if (property.propertyType != SerializedPropertyType.Enum)
            {
                report.Error("Serialized value", $"Property is not an enum: {property.propertyPath}", path);
                return false;
            }

            if (!string.IsNullOrEmpty(enumName))
            {
                for (int i = 0; i < property.enumNames.Length; i++)
                {
                    if (string.Equals(property.enumNames[i], enumName, StringComparison.OrdinalIgnoreCase))
                    {
                        property.enumValueIndex = i;
                        return true;
                    }
                }

                report.Error("Serialized value", $"Enum value '{enumName}' not found for {property.propertyPath}.", path);
                return false;
            }

            property.enumValueIndex = Mathf.Clamp(enumValue, 0, Math.Max(0, property.enumNames.Length - 1));
            return true;
        }

        private static bool SetObjectReference(
            SerializedProperty property,
            AssetReferenceSpec reference,
            MigrationReportBuilder report,
            string path)
        {
            if (property.propertyType != SerializedPropertyType.ObjectReference)
            {
                report.Error("Serialized value", $"Property is not an object reference: {property.propertyPath}", path);
                return false;
            }

            try
            {
                var expected = ResolveReference(reference);
                property.objectReferenceValue = expected;
                if (property.objectReferenceValue != expected || (expected == null && !HasEmptyReferenceId(property)))
                    throw new InvalidOperationException("Object reference assignment rejected.");
                return true;
            }
            catch (Exception ex) { report.Error("Serialized value", ex.Message, path); return false; }
        }

        internal static Object ResolveReference(AssetReferenceSpec reference)
        {
            if (reference == null || (string.IsNullOrEmpty(reference.guid) && string.IsNullOrEmpty(reference.path)))
            {
                if (reference != null && reference.fileId != 0) throw new InvalidOperationException("fileId requires path or GUID.");
                return null;
            }
            string assetPath = !string.IsNullOrEmpty(reference.guid)
                ? AssetDatabase.GUIDToAssetPath(reference.guid) : reference.path;
            if (string.IsNullOrEmpty(assetPath) || (!string.IsNullOrEmpty(reference.path) && assetPath != reference.path))
                throw new InvalidOperationException("Object reference GUID/path mismatch or missing target.");
            Object loaded = reference.fileId == 0 ? AssetDatabase.LoadMainAssetAtPath(assetPath) :
                AssetDatabase.LoadAllAssetsAtPath(assetPath).SingleOrDefault(obj => obj != null &&
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long id) && id == reference.fileId &&
                    (string.IsNullOrEmpty(reference.guid) || guid == reference.guid));
            if (loaded == null) throw new InvalidOperationException("Object reference not found: " + assetPath + " / " + reference.fileId);
            return loaded;
        }

        private static string Describe(PrefabOperation operation)
        {
            return $"{operation.operation} {operation.componentType} child='{operation.childPath}' property='{operation.propertyPath}'";
        }

        private static string DescribeRequested(SerializedPropertyOperation operation)
        {
            if (string.Equals(operation.operation, "clear", StringComparison.OrdinalIgnoreCase))
                return "<clear>";
            SerializedValueSpec value = operation.value;
            if (value == null)
                return "<missing>";
            switch ((value.kind ?? string.Empty).ToLowerInvariant())
            {
                case "string": return value.stringValue ?? string.Empty;
                case "bool": return value.boolValue.ToString();
                case "int": return value.intValue.ToString();
                case "long": return value.longValue.ToString();
                case "float": return value.floatValue.ToString("G9");
                case "enum": return !string.IsNullOrEmpty(value.stringValue) ? value.stringValue : value.intValue.ToString();
                case "object_reference": return value.objectReference?.guid ?? value.objectReference?.path ?? "null";
                default: return value.kind ?? "unknown";
            }
        }

        private static string DescribeCurrent(SerializedProperty property)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.String: return property.stringValue;
                case SerializedPropertyType.Boolean: return property.boolValue.ToString();
                case SerializedPropertyType.Integer: return property.longValue.ToString();
                case SerializedPropertyType.Float: return property.doubleValue.ToString("G9");
                case SerializedPropertyType.Enum:
                    return property.enumValueIndex >= 0 && property.enumValueIndex < property.enumDisplayNames.Length
                        ? property.enumDisplayNames[property.enumValueIndex]
                        : property.enumValueIndex.ToString();
                case SerializedPropertyType.ObjectReference:
                    return property.objectReferenceValue == null
                        ? "null"
                        : AssetDatabase.GetAssetPath(property.objectReferenceValue);
                case SerializedPropertyType.Color: return property.colorValue.ToString();
                case SerializedPropertyType.Vector2: return property.vector2Value.ToString();
                case SerializedPropertyType.Vector3: return property.vector3Value.ToString();
                case SerializedPropertyType.Vector4: return property.vector4Value.ToString();
                default: return property.propertyType.ToString();
            }
        }
        // Unity 6.6 removes the legacy instance-ID accessor at compile time.
        internal static bool HasEmptyReferenceId(SerializedProperty property)
        {
            var type = typeof(SerializedProperty);
            var accessor = type.GetProperty("objectReferenceEntityIdValue")
                ?? type.GetProperty("objectReferenceInstanceIDValue");
            if (accessor == null)
                throw new System.NotSupportedException("No supported serialized reference ID accessor.");
            var value = accessor.GetValue(property, null);
            var empty = System.Activator.CreateInstance(accessor.PropertyType);
            return object.Equals(value, empty);
        }

    }
}
#endif
