#if UNITY_EDITOR

using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace RefactorMigration.Editor
{
    internal sealed class RefactorMigrationStageWindow : EditorWindow
    {
        [SerializeField] private string _stageSpecPath = string.Empty;
        [SerializeField] private string _output = "Select or export a .stage.json authoring spec.";
        private Vector2 _scroll;

        [MenuItem("Tools/Refactor Migration/Stage Authoring Builder")]
        private static void OpenWindow()
        {
            RefactorMigrationStageWindow window = GetWindow<RefactorMigrationStageWindow>("Stage Builder");
            window.minSize = new Vector2(720f, 420f);
        }

        [MenuItem("Tools/Refactor Migration/Export Stage Authoring Template")]
        private static void ExportTemplateMenu()
        {
            string path = EditorUtility.SaveFilePanel(
                "Export Stage Authoring Template",
                RefactorMigrationPaths.ProjectRoot,
                "stage_template.stage.json",
                "json");
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                RefactorMigrationStageBuilder.ExportTemplate(path);
                EditorUtility.RevealInFinder(path);
            }
            catch (Exception exception)
            {
                EditorUtility.DisplayDialog(
                    "Stage Authoring",
                    "Stage template export failed:\n" + exception.Message,
                    "OK");
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("Migration Stage Authoring", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                ".stage.json is an authoring format only. The builder validates it, packages local payload files, " +
                "captures SHA-256 preconditions, compiles declarative C# operations into the generic migration handler, " +
                "emits a normal .zip package and runs the existing Dry Run.",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                _stageSpecPath = EditorGUILayout.TextField("Stage spec", _stageSpecPath);
                if (GUILayout.Button("Browse", GUILayout.Width(80f)))
                {
                    string selected = EditorUtility.OpenFilePanel(
                        "Select Stage Spec",
                        ResolveBrowseDirectory(),
                        "json");
                    if (!string.IsNullOrEmpty(selected))
                        _stageSpecPath = selected;
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Export Template"))
                    ExportTemplate();
                if (GUILayout.Button("Source Helper Self-Test"))
                    RunSourceHelperSelfTest();
                if (GUILayout.Button("C# Ops Self-Test"))
                    RunCSharpOperationsSelfTest();
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_stageSpecPath) || !File.Exists(_stageSpecPath)))
                {
                    if (GUILayout.Button("Inspect"))
                        Inspect();
                    if (GUILayout.Button("Build .zip"))
                        Build();
                }
            }

            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("Report", EditorStyles.boldLabel);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.TextArea(_output ?? string.Empty, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }

        private void ExportTemplate()
        {
            try
            {
                string path = EditorUtility.SaveFilePanel(
                    "Export Stage Authoring Template",
                    ResolveBrowseDirectory(),
                    "stage_template.stage.json",
                    "json");
                if (string.IsNullOrEmpty(path))
                    return;

                _output = RefactorMigrationStageBuilder.ExportTemplate(path);
                _stageSpecPath = path;
                EditorUtility.RevealInFinder(path);
            }
            catch (Exception exception)
            {
                _output = exception.ToString();
            }
        }

        private void RunSourceHelperSelfTest()
        {
            try
            {
                _output = RefactorMigrationCSharpSource.RunSelfTest();
            }
            catch (Exception exception)
            {
                _output = exception.ToString();
            }
        }

        private void RunCSharpOperationsSelfTest()
        {
            try
            {
                _output = RefactorMigrationCSharpOperationsHandler.RunSelfTest();
            }
            catch (Exception exception)
            {
                _output = exception.ToString();
            }
        }

        private void Inspect()
        {
            try
            {
                _output = RefactorMigrationStageBuilder.Inspect(_stageSpecPath);
            }
            catch (Exception exception)
            {
                _output = exception.ToString();
            }
        }

        private void Build()
        {
            try
            {
                string defaultName = Path.GetFileNameWithoutExtension(_stageSpecPath);
                if (defaultName.EndsWith(".stage", StringComparison.OrdinalIgnoreCase))
                    defaultName = defaultName.Substring(0, defaultName.Length - ".stage".Length);
                if (string.IsNullOrWhiteSpace(defaultName))
                    defaultName = "stage";

                string outputPath = EditorUtility.SaveFilePanel(
                    "Build Migration Package",
                    ResolveBrowseDirectory(),
                    defaultName + ".zip",
                    "zip");
                if (string.IsNullOrEmpty(outputPath))
                    return;

                _output = RefactorMigrationStageBuilder.BuildDisplayText(_stageSpecPath, outputPath);
                EditorUtility.RevealInFinder(outputPath);
            }
            catch (Exception exception)
            {
                _output = exception.ToString();
            }
        }

        private string ResolveBrowseDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_stageSpecPath))
            {
                string directory = Path.GetDirectoryName(_stageSpecPath);
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    return directory;
            }
            return RefactorMigrationPaths.ProjectRoot;
        }
    }
}
#endif
