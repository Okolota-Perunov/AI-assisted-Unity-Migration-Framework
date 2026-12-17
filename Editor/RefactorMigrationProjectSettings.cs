#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace RefactorMigration.Editor
{
    // Deliberately narrow API surface: do not accept arbitrary PlayerSettings YAML or reflection.
    internal static class RefactorMigrationProjectSettings
    {
        internal const string Player = "ProjectSettings/ProjectSettings.asset";
        internal const string Editor = "ProjectSettings/EditorSettings.asset";
        internal static bool IsSupportedPath(string path) => path == Player || path == Editor;

        internal static SerializedValueSpec Read(ExtendedOperation o)
        {
            if (o.targetPath == Player)
            {
                switch (o.propertyPath)
                {
                    case "orientation": return Int((int)PlayerSettings.defaultInterfaceOrientation);
                    case "androidApplicationIdentifier": return Str(PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android));
                    case "iosApplicationIdentifier": return Str(PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.iOS));
                }
            }
            if (o.targetPath == Editor)
            {
                switch (o.propertyPath)
                {
                    case "enterPlayModeOptionsEnabled": return Bool(EditorSettings.enterPlayModeOptionsEnabled);
                    case "enterPlayModeOptions": return Int((int)EditorSettings.enterPlayModeOptions);
                }
            }
            throw new InvalidOperationException("Unsupported project setting: " + o.targetPath + " / " + o.propertyPath);
        }
        static SerializedValueSpec Int(int value) => new SerializedValueSpec { kind = "int", intValue = value };
        static SerializedValueSpec Str(string value) => new SerializedValueSpec { kind = "string", stringValue = value };
        static SerializedValueSpec Bool(bool value) => new SerializedValueSpec { kind = "bool", boolValue = value };

        internal static void Preview(ExtendedOperation o)
        {
            var current = Read(o);
            if (o.value == null || o.value.kind != current.kind)
                throw new InvalidOperationException("Project setting requires kind: " + current.kind);
            if (o.propertyPath == "orientation" && !Enum.IsDefined(typeof(UIOrientation), o.value.intValue))
                throw new InvalidOperationException("Invalid UIOrientation.");
            if (o.propertyPath == "enterPlayModeOptions" &&
                (o.value.intValue < 0 || (o.value.intValue & ~(int)(EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload)) != 0))
                throw new InvalidOperationException("Unsupported EnterPlayModeOptions flags.");
            if (current.kind == "string" && !System.Text.RegularExpressions.Regex.IsMatch(o.value.stringValue ?? "", @"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$"))
                throw new InvalidOperationException("Invalid application identifier.");
        }

        internal static ExtendedOperation Snapshot(ExtendedOperation o) => new ExtendedOperation
        { operation = "set_project_setting", targetPath = o.targetPath, propertyPath = o.propertyPath, value = Read(o) };

        internal static void Apply(ExtendedOperation o)
        {
            // Validate new values in Preview; restore captured values without the new-value policy.
            Read(o);
            var v = o.value;
            switch (o.propertyPath)
            {
                case "orientation": PlayerSettings.defaultInterfaceOrientation = (UIOrientation)v.intValue; break;
                case "androidApplicationIdentifier": PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, v.stringValue); break;
                case "iosApplicationIdentifier": PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.iOS, v.stringValue); break;
                case "enterPlayModeOptionsEnabled": EditorSettings.enterPlayModeOptionsEnabled = v.boolValue; break;
                case "enterPlayModeOptions": EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)v.intValue; break;
            }
            Validate(o);
        }

        internal static void Validate(ExtendedOperation o)
        {
            var a = Read(o); var b = o.value;
            if (b == null || a.kind != b.kind || (a.kind == "int" && a.intValue != b.intValue) ||
                (a.kind == "bool" && a.boolValue != b.boolValue) ||
                (a.kind == "string" && a.stringValue != b.stringValue))
                throw new InvalidOperationException("Project setting does not match expected value: " + o.propertyPath);
        }
    }
}
#endif
