#if UNITY_EDITOR
using UnityEditor;

namespace RefactorMigration.Editor
{
    [InitializeOnLoad]
    internal static class RefactorMigrationBootstrap
    {
        static RefactorMigrationBootstrap()
        {
            EditorApplication.delayCall += RefactorMigrationRunner.ResumePendingIfPossible;
        }
    }
}
#endif
