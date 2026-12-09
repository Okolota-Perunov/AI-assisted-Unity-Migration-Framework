#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;

namespace RefactorMigration.Editor
{
    public sealed class RefactorMigrationContext
    {
        internal RefactorMigrationContext(
            RefactorMigrationPackage package,
            MigrationReportBuilder report,
            bool dryRun)
        {
            Package = package;
            Report = report;
            DryRun = dryRun;
        }

        internal RefactorMigrationPackage Package { get; }
        internal MigrationReportBuilder Report { get; }
        public bool DryRun { get; }
        public RefactorMigrationManifest Manifest => Package.Manifest;
        public string PackageRoot => Package.ExtractedRoot;

        public string ResolvePackageFile(string relativePath) => Package.ResolvePackageFile(relativePath);
        public void Info(string message, string path = null) => Report.Info("Handler", message, path);
        public void Change(string message, string path = null) => Report.Change("Handler", message, path);
        public void Warning(string message, string path = null) => Report.Warning("Handler", message, path);
        public void Error(string message, string path = null) => Report.Error("Handler", message, path);
    }

    public interface IRefactorMigrationHandler
    {
        string Id { get; }
        void Preview(RefactorMigrationContext context, string inputPath);
        void Apply(RefactorMigrationContext context, string inputPath);
        void Validate(RefactorMigrationContext context, string inputPath);
    }

    internal static class RefactorMigrationHandlerRegistry
    {
        public static IRefactorMigrationHandler Resolve(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return null;

            foreach (Type type in TypeCache.GetTypesDerivedFrom<IRefactorMigrationHandler>()
                         .Where(type => !type.IsAbstract && !type.IsInterface))
            {
                IRefactorMigrationHandler handler;
                try
                {
                    handler = Activator.CreateInstance(type) as IRefactorMigrationHandler;
                }
                catch
                {
                    continue;
                }

                if (handler != null && string.Equals(handler.Id, id, StringComparison.OrdinalIgnoreCase))
                    return handler;
            }

            return null;
        }
    }
}
#endif
