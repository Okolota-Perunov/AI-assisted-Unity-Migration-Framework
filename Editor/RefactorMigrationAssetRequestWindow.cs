#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace RefactorMigration.Editor
{
    internal sealed class RefactorMigrationAssetRequestWindow : EditorWindow
    {
        [SerializeField] private string _requestPath = string.Empty;
        [SerializeField] private string _output = "Select a .json file.";
        private Vector2 _scroll;


        [MenuItem("Tools/Refactor Migration/Asset Request Exchange")]
        private static void OpenWindow()
        {
            GetWindow<RefactorMigrationAssetRequestWindow>("Asset Exchange");
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("Asset Request Exchange", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Consumes a .json JSON file and exports a .zip ZIP with original Assets files, metadata, dependencies, hashes and optional previews.",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                _requestPath = EditorGUILayout.TextField("Request", _requestPath);
                if (GUILayout.Button("Browse", GUILayout.Width(80f)))
                {
                    string selected = EditorUtility.OpenFilePanel(
                        "Select Asset Request",
                        string.IsNullOrWhiteSpace(_requestPath) ? RefactorMigrationPaths.ProjectRoot : Path.GetDirectoryName(_requestPath),
                        "json");
                    if (!string.IsNullOrEmpty(selected))
                        _requestPath = selected;
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Inspect"))
                    ExecuteInspect();
                if (GUILayout.Button("Export Response"))
                    ExecuteExport();
            }

            EditorGUILayout.Space();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.TextArea(_output ?? string.Empty, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }

        private void ExecuteInspect()
        {
            try
            {
                _output = RefactorMigrationAssetRequestExporter.Inspect(_requestPath);
            }
            catch (Exception exception)
            {
                _output = exception.ToString();
            }
        }

        private void ExecuteExport()
        {
            try
            {
                string defaultDirectory = Path.Combine(RefactorMigrationPaths.ProjectRoot, "_AssetResponses");
                Directory.CreateDirectory(defaultDirectory);
                string defaultName = Path.GetFileNameWithoutExtension(_requestPath);
                if (string.IsNullOrWhiteSpace(defaultName))
                    defaultName = "asset-response";

                string outputPath = EditorUtility.SaveFilePanel(
                    "Export Asset Response",
                    defaultDirectory,
                    defaultName + "-response.zip",
                    "zip");
                if (string.IsNullOrEmpty(outputPath))
                    return;

                _output = RefactorMigrationAssetRequestExporter.Export(_requestPath, outputPath);
                EditorUtility.RevealInFinder(outputPath);
            }
            catch (Exception exception)
            {
                _output = exception.ToString();
            }
        }
    }
}
#endif
