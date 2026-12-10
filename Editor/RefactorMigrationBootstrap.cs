#if UNITY_EDITOR
using UnityEditor;

namespace RefactorMigration.Editor
{
    [InitializeOnLoad]
    internal static class RefactorMigrationBootstrap
    {
        static RefactorMigrationBootstrap()
        {
            UnityEditor.Compilation.CompilationPipeline.assemblyCompilationFinished += RefactorMigrationRunner.RecordCompilerMessages;
            UnityEditor.Compilation.CompilationPipeline.compilationFinished += RefactorMigrationRunner.MarkCompilationFinished;
            EditorApplication.delayCall += RefactorMigrationRunner.RecoverAfterReload;
        }
    }
}
#endif
