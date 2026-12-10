#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

namespace RefactorMigration.Editor
{
    public sealed class RefactorMigrationWindow : EditorWindow
    {
        [SerializeField] private string _packagePath;
        [SerializeField] private string _output = "Select a .zip package and run Dry Run before Apply.";
        [SerializeField] private Vector2 _migrationScroll;

        [MenuItem("Tools/Refactor Migration/Open")]
        public static void Open()
        {
            RefactorMigrationWindow window = GetWindow<RefactorMigrationWindow>("Migration");
            window.minSize = new Vector2(620f, 520f);
        }

        private void OnEnable()
        {

            string lastReport = RefactorMigrationRunner.ReadLastReportText();
            if (!string.IsNullOrWhiteSpace(lastReport))
                _output = lastReport;
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Migration Tool", EditorStyles.boldLabel);
            DrawMigrationTab();
        }

        private void DrawMigrationTab()
        {
            EditorGUILayout.HelpBox(
                "Use Dry Run first. Apply creates a backup, installs package files, resumes after script compilation, migrates assets/prefabs, deletes legacy assets through AssetDatabase and validates the final state.",
                MessageType.Info);

            DrawPendingState();

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("Package");
                EditorGUILayout.SelectableLabel(
                    _packagePath ?? string.Empty,
                    EditorStyles.textField,
                    GUILayout.Height(EditorGUIUtility.singleLineHeight));
                if (GUILayout.Button("Select", GUILayout.Width(80)))
                    SelectPackage();
            }

            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_packagePath) || !File.Exists(_packagePath)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Dry Run", GUILayout.Height(28)))
                        _output = RefactorMigrationRunner.DryRun(_packagePath);

                    if (GUILayout.Button("Apply", GUILayout.Height(28)))
                    {
                        if (EditorUtility.DisplayDialog(
                                "Apply migration",
                                "The tool will create a backup and modify project files/assets. Continue?",
                                "Apply",
                                "Cancel"))
                            _output = RefactorMigrationRunner.BeginApply(_packagePath);
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Refresh Status"))
                {
                    RefactorMigrationRunner.ResumePendingIfPossible();
                    _output = RefactorMigrationRunner.ReadLastReportText();
                }

                if (GUILayout.Button("Retry Compile / Resume"))
                {
                    RefactorMigrationRunner.RecoverAfterReload();
                    _output = RefactorMigrationRunner.ReadLastReportText();
                }

                if (GUILayout.Button("Rollback Last Backup"))
                {
                    if (EditorUtility.DisplayDialog(
                            "Rollback last migration",
                            "Restore every tracked file from the last migration backup?",
                            "Rollback",
                            "Cancel"))
                        _output = RefactorMigrationRunner.RollbackLast();
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Export Empty Package Template"))
                    _output = RefactorMigrationTemplateExporter.ExportTemplate();

                if (GUILayout.Button("Export AI Instructions (.md)"))
                    _output = RefactorMigrationInstructionExporter.Export();

                if (GUILayout.Button("Open Work Folder"))
                {
                    RefactorMigrationPaths.EnsureDirectories();
                    EditorUtility.RevealInFinder(RefactorMigrationPaths.WorkRoot);
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Export AI Report (.md)"))
                {
                    try
                    {
                        string pointer = RefactorMigrationPaths.LastReportPointerPath;
                        _output = RefactorMigrationReleaseChecks.ExportReport(File.Exists(pointer) ? RefactorMigrationJson.Read<MigrationReport>(File.ReadAllText(pointer).Trim()) : null);
                    }
                    catch (System.Exception ex) { _output = ex.ToString(); }
                }
                if (GUILayout.Button("Migration History")) RefactorMigrationHistoryWindow.Open();
            }
            DrawOutputArea(true);
        }


        private void DrawOutputArea(bool expand)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Report / Preview", EditorStyles.boldLabel);
            _migrationScroll = EditorGUILayout.BeginScrollView(
                _migrationScroll,
                GUILayout.ExpandHeight(expand),
                GUILayout.MinHeight(expand ? 120f : 90f),
                GUILayout.MaxHeight(expand ? 10000f : 150f));
            EditorGUILayout.TextArea(_output ?? string.Empty, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }

        private void DrawPendingState()
        {
            PendingMigrationState state = RefactorMigrationRunner.LoadPendingState();
            if (state == null)
            {
                EditorGUILayout.HelpBox("No pending migration.", MessageType.None);
                return;
            }

            MessageType type = state.phase == "failed" ? MessageType.Error : MessageType.Warning;
            EditorGUILayout.HelpBox(
                $"Pending stage: {state.stageId} {state.stageVersion}\n" +
                $"Phase: {state.phase}\n" +
                state.lastMessage,
                type);
        }

        private void SelectPackage()
        {
            string selected = EditorUtility.OpenFilePanel(
                "Select Migration Package",
                string.IsNullOrEmpty(_packagePath) ? RefactorMigrationPaths.ProjectRoot : Path.GetDirectoryName(_packagePath),
                "zip");

            if (!string.IsNullOrEmpty(selected))
            {
                _packagePath = selected;
                _output = $"Selected package:\n{selected}";
            }
        }
    }
}
#endif
