#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RefactorMigration.Editor
{
    /// <summary>
    /// Permanent data-driven C# migration handler used by .stage authoring specs.
    /// Operations are structural and guarded by explicit final-state assertions.
    /// </summary>
    internal sealed class RefactorMigrationCSharpOperationsHandler : IRefactorMigrationHandler
    {
        public const string HandlerId = "migration.csharp.operations.v1";
        private const int SupportedFormatVersion = 1;

        public string Id => HandlerId;

        public static string RunSelfTest()
        {
            const string sample =
                "public sealed class Sample\n" +
                "{\n" +
                "    private int GetValue()\n" +
                "    {\n" +
                "        return 1;\n" +
                "    }\n" +
                "}\n";

            var replace = new RefactorMigrationCSharpOperationSpec
            {
                targetPath = "Assets/Test.cs",
                operation = "replace_method",
                typeName = "Sample",
                methodName = "GetValue",
                content =
                    "    private int GetValue()\n" +
                    "    {\n" +
                    "        return 2;\n" +
                    "    }",
                beforeContains = new[] { "return 1;" },
                afterContains = new[] { "return 2;" },
                afterNotContains = new[] { "return 1;" }
            };

            if (!MatchesPreconditions(sample, replace, out string preconditionFailure))
                throw new InvalidOperationException("C# operations self-test precondition failed: " + preconditionFailure);
            if (!TryApplyOperation(sample, replace, out string replaced, out string replaceError))
                throw new InvalidOperationException("C# operations self-test replace failed: " + replaceError);
            if (!MatchesFinalState(replaced, replace, out string replaceFinalFailure))
                throw new InvalidOperationException("C# operations self-test replace final state failed: " + replaceFinalFailure);

            var addMember = new RefactorMigrationCSharpOperationSpec
            {
                targetPath = "Assets/Test.cs",
                operation = "add_member",
                typeName = "Sample",
                content = "    private int _value;",
                afterContains = new[] { "private int _value;" }
            };
            if (!TryApplyOperation(replaced, addMember, out string withMember, out string addError))
                throw new InvalidOperationException("C# operations self-test add_member failed: " + addError);
            if (!MatchesFinalState(withMember, addMember, out string addFinalFailure))
                throw new InvalidOperationException("C# operations self-test add_member final state failed: " + addFinalFailure);

            var remove = new RefactorMigrationCSharpOperationSpec
            {
                targetPath = "Assets/Test.cs",
                operation = "remove_method",
                typeName = "Sample",
                methodName = "GetValue",
                afterNotContains = new[] { "GetValue()" }
            };
            if (!TryApplyOperation(withMember, remove, out string removed, out string removeError))
                throw new InvalidOperationException("C# operations self-test remove failed: " + removeError);
            if (!MatchesFinalState(removed, remove, out string removeFinalFailure))
                throw new InvalidOperationException("C# operations self-test remove final state failed: " + removeFinalFailure);

            return "Declarative C# operations self-test passed.";
        }

        public IEnumerable<string> GetAffectedProjectPaths(RefactorMigrationContext context, string inputPath)
        {
            if (!TryReadDocument(context, inputPath, out RefactorMigrationCSharpOperationsDocument document))
                return Array.Empty<string>();

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            RefactorMigrationCSharpOperationSpec[] operations = document.operations ?? Array.Empty<RefactorMigrationCSharpOperationSpec>();
            for (int i = 0; i < operations.Length; i++)
            {
                RefactorMigrationCSharpOperationSpec operation = operations[i];
                if (operation == null)
                    continue;

                string path = RefactorMigrationPaths.NormalizeProjectPath(operation.targetPath);
                if (!string.IsNullOrEmpty(path) && seen.Add(path))
                    result.Add(path);
            }

            return result;
        }

        public void Preview(RefactorMigrationContext context, string inputPath)
        {
            if (!TryReadDocument(context, inputPath, out RefactorMigrationCSharpOperationsDocument document))
                return;

            Process(context, document, false);
        }

        public void Apply(RefactorMigrationContext context, string inputPath)
        {
            if (!TryReadDocument(context, inputPath, out RefactorMigrationCSharpOperationsDocument document))
                return;

            Process(context, document, true);
        }

        public void Validate(RefactorMigrationContext context, string inputPath)
        {
            if (!TryReadDocument(context, inputPath, out RefactorMigrationCSharpOperationsDocument document))
                return;

            RefactorMigrationCSharpOperationSpec[] operations = document.operations ?? Array.Empty<RefactorMigrationCSharpOperationSpec>();
            var sourceByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < operations.Length; i++)
            {
                RefactorMigrationCSharpOperationSpec operation = operations[i];
                if (!TryValidateOperationShape(context, operation, i, out string targetPath))
                    continue;

                if (!sourceByPath.TryGetValue(targetPath, out string source))
                {
                    string absolutePath = RefactorMigrationPaths.ToAbsoluteProjectPath(targetPath);
                    if (!File.Exists(absolutePath))
                    {
                        context.Error("C# validation target is missing.", targetPath);
                        continue;
                    }

                    source = File.ReadAllText(absolutePath);
                    sourceByPath[targetPath] = source;
                }

                if (!MatchesFinalState(source, operation, out string failure))
                    context.Error($"C# operation [{i}] final-state validation failed: {failure}", targetPath);
                else
                    context.Info($"C# operation [{i}] final state validated.", targetPath);
            }
        }

        private static void Process(
            RefactorMigrationContext context,
            RefactorMigrationCSharpOperationsDocument document,
            bool apply)
        {
            RefactorMigrationCSharpOperationSpec[] operations = document.operations ?? Array.Empty<RefactorMigrationCSharpOperationSpec>();
            var orderedPaths = new List<string>();
            var operationsByPath = new Dictionary<string, List<IndexedOperation>>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < operations.Length; i++)
            {
                RefactorMigrationCSharpOperationSpec operation = operations[i];
                if (!TryValidateOperationShape(context, operation, i, out string targetPath))
                    continue;

                if (!operationsByPath.TryGetValue(targetPath, out List<IndexedOperation> list))
                {
                    list = new List<IndexedOperation>();
                    operationsByPath.Add(targetPath, list);
                    orderedPaths.Add(targetPath);
                }

                list.Add(new IndexedOperation(i, operation));
            }

            for (int pathIndex = 0; pathIndex < orderedPaths.Count; pathIndex++)
            {
                string targetPath = orderedPaths[pathIndex];
                string absolutePath = RefactorMigrationPaths.ToAbsoluteProjectPath(targetPath);
                if (!File.Exists(absolutePath))
                {
                    context.Error("C# patch target is missing.", targetPath);
                    continue;
                }

                SourceFileData fileData;
                try
                {
                    fileData = ReadSourceFile(absolutePath);
                }
                catch (Exception exception)
                {
                    context.Error("Failed to read C# patch target: " + exception.Message, targetPath);
                    continue;
                }

                string working = fileData.Text;
                bool changed = false;
                bool blocked = false;
                List<IndexedOperation> fileOperations = operationsByPath[targetPath];

                for (int i = 0; i < fileOperations.Count; i++)
                {
                    IndexedOperation indexed = fileOperations[i];
                    RefactorMigrationCSharpOperationSpec operation = indexed.Operation;

                    if (MatchesFinalState(working, operation, out _))
                    {
                        context.Info($"C# operation [{indexed.Index}] is already in its final state.", targetPath);
                        continue;
                    }

                    if (!MatchesPreconditions(working, operation, out string preconditionFailure))
                    {
                        context.Error(
                            $"C# operation [{indexed.Index}] precondition failed: {preconditionFailure}",
                            targetPath);
                        blocked = true;
                        break;
                    }

                    if (!TryApplyOperation(working, operation, out string patched, out string error))
                    {
                        context.Error($"C# operation [{indexed.Index}] cannot be applied: {error}", targetPath);
                        blocked = true;
                        break;
                    }

                    if (!MatchesFinalState(patched, operation, out string finalFailure))
                    {
                        context.Error(
                            $"C# operation [{indexed.Index}] did not reach its declared final state: {finalFailure}",
                            targetPath);
                        blocked = true;
                        break;
                    }

                    working = patched;
                    changed = true;
                    context.Change(
                        apply
                            ? $"Applied declarative C# operation [{indexed.Index}] '{operation.operation}'."
                            : $"Will apply declarative C# operation [{indexed.Index}] '{operation.operation}'.",
                        targetPath);
                }

                if (!apply || blocked || !changed)
                    continue;

                try
                {
                    WriteSourceFile(absolutePath, working, fileData.Encoding);
                }
                catch (Exception exception)
                {
                    context.Error("Failed to write C# patch target: " + exception.Message, targetPath);
                }
            }
        }

        private static bool TryReadDocument(
            RefactorMigrationContext context,
            string inputPath,
            out RefactorMigrationCSharpOperationsDocument document)
        {
            document = null;
            try
            {
                string path = context.ResolvePackageFile(inputPath);
                document = RefactorMigrationJson.Read<RefactorMigrationCSharpOperationsDocument>(path);
                if (document == null)
                {
                    context.Error("C# operations document cannot be parsed.", inputPath);
                    return false;
                }

                if (document.formatVersion != SupportedFormatVersion)
                {
                    context.Error("Unsupported C# operations formatVersion: " + document.formatVersion, inputPath);
                    return false;
                }

                return true;
            }
            catch (Exception exception)
            {
                context.Error("Failed to load C# operations document: " + exception.Message, inputPath);
                return false;
            }
        }

        private static bool TryValidateOperationShape(
            RefactorMigrationContext context,
            RefactorMigrationCSharpOperationSpec operation,
            int index,
            out string targetPath)
        {
            targetPath = string.Empty;
            if (operation == null)
            {
                context.Error($"C# operation [{index}] is null.");
                return false;
            }

            targetPath = RefactorMigrationPaths.NormalizeProjectPath(operation.targetPath);
            if (!RefactorMigrationPaths.IsSafeAssetPath(targetPath) ||
                !targetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                context.Error($"C# operation [{index}] has an unsafe or non-C# target path.", operation.targetPath);
                return false;
            }

            if (operation.occurrence < 0)
            {
                context.Error($"C# operation [{index}] occurrence must be >= 0.", targetPath);
                return false;
            }

            if (!HasAssertions(operation.afterContains) && !HasAssertions(operation.afterNotContains))
            {
                context.Error(
                    $"C# operation [{index}] must declare afterContains and/or afterNotContains for idempotency and semantic validation.",
                    targetPath);
                return false;
            }

            string kind = NormalizeOperation(operation.operation);
            switch (kind)
            {
                case "replace_method":
                    if (string.IsNullOrWhiteSpace(operation.typeName) || string.IsNullOrWhiteSpace(operation.methodName))
                    {
                        context.Error($"C# operation [{index}] replace_method requires typeName and methodName.", targetPath);
                        return false;
                    }
                    if (!HasAssertions(operation.afterContains))
                    {
                        context.Error($"C# operation [{index}] replace_method requires afterContains.", targetPath);
                        return false;
                    }
                    if (string.IsNullOrWhiteSpace(operation.content))
                    {
                        context.Error($"C# operation [{index}] replace_method requires content.", targetPath);
                        return false;
                    }
                    break;

                case "remove_method":
                    if (string.IsNullOrWhiteSpace(operation.typeName) || string.IsNullOrWhiteSpace(operation.methodName))
                    {
                        context.Error($"C# operation [{index}] remove_method requires typeName and methodName.", targetPath);
                        return false;
                    }
                    if (!HasAssertions(operation.afterNotContains))
                    {
                        context.Error($"C# operation [{index}] remove_method requires afterNotContains.", targetPath);
                        return false;
                    }
                    break;

                case "add_member":
                    if (string.IsNullOrWhiteSpace(operation.typeName) || string.IsNullOrWhiteSpace(operation.content))
                    {
                        context.Error($"C# operation [{index}] add_member requires typeName and content.", targetPath);
                        return false;
                    }
                    if (!HasAssertions(operation.afterContains))
                    {
                        context.Error($"C# operation [{index}] add_member requires afterContains.", targetPath);
                        return false;
                    }
                    break;

                case "replace_block":
                    if (string.IsNullOrWhiteSpace(operation.anchor) || string.IsNullOrWhiteSpace(operation.content))
                    {
                        context.Error($"C# operation [{index}] replace_block requires anchor and content.", targetPath);
                        return false;
                    }
                    if (!HasAssertions(operation.afterContains))
                    {
                        context.Error($"C# operation [{index}] replace_block requires afterContains.", targetPath);
                        return false;
                    }
                    break;

                case "remove_block":
                    if (string.IsNullOrWhiteSpace(operation.anchor))
                    {
                        context.Error($"C# operation [{index}] remove_block requires anchor.", targetPath);
                        return false;
                    }
                    if (!HasAssertions(operation.afterNotContains))
                    {
                        context.Error($"C# operation [{index}] remove_block requires afterNotContains.", targetPath);
                        return false;
                    }
                    break;

                default:
                    context.Error($"C# operation [{index}] uses unsupported operation '{operation.operation}'.", targetPath);
                    return false;
            }

            if (!string.IsNullOrWhiteSpace(operation.contentSourcePath))
            {
                context.Error(
                    $"C# operation [{index}] contains unresolved contentSourcePath. The .stage builder must inline it before packaging.",
                    targetPath);
                return false;
            }

            return true;
        }

        private static bool MatchesPreconditions(
            string source,
            RefactorMigrationCSharpOperationSpec operation,
            out string failure)
        {
            return MatchesAssertions(
                source,
                operation.beforeContains,
                operation.beforeNotContains,
                "beforeContains",
                "beforeNotContains",
                out failure);
        }

        private static bool MatchesFinalState(
            string source,
            RefactorMigrationCSharpOperationSpec operation,
            out string failure)
        {
            return MatchesAssertions(
                source,
                operation.afterContains,
                operation.afterNotContains,
                "afterContains",
                "afterNotContains",
                out failure);
        }

        private static bool MatchesAssertions(
            string source,
            string[] contains,
            string[] notContains,
            string containsLabel,
            string notContainsLabel,
            out string failure)
        {
            if (contains != null)
            {
                for (int i = 0; i < contains.Length; i++)
                {
                    string value = contains[i];
                    if (string.IsNullOrEmpty(value))
                        continue;
                    if (source.IndexOf(value, StringComparison.Ordinal) < 0)
                    {
                        failure = $"{containsLabel}[{i}] was not found: {Compact(value)}";
                        return false;
                    }
                }
            }

            if (notContains != null)
            {
                for (int i = 0; i < notContains.Length; i++)
                {
                    string value = notContains[i];
                    if (string.IsNullOrEmpty(value))
                        continue;
                    if (source.IndexOf(value, StringComparison.Ordinal) >= 0)
                    {
                        failure = $"{notContainsLabel}[{i}] is still present: {Compact(value)}";
                        return false;
                    }
                }
            }

            failure = null;
            return true;
        }

        private static bool TryApplyOperation(
            string source,
            RefactorMigrationCSharpOperationSpec operation,
            out string result,
            out string error)
        {
            result = source;
            error = null;
            string kind = NormalizeOperation(operation.operation);

            switch (kind)
            {
                case "replace_method":
                    if (!RefactorMigrationCSharpSource.TryFindMethodBlock(
                            source,
                            operation.typeName,
                            operation.methodName,
                            out RefactorMigrationCSharpSource.SourceBlock methodBlock,
                            operation.occurrence))
                    {
                        error = $"Method not found: {operation.typeName}.{operation.methodName}, occurrence={operation.occurrence}.";
                        return false;
                    }
                    result = RefactorMigrationCSharpSource.ReplaceBlock(source, methodBlock, operation.content);
                    return true;

                case "remove_method":
                    if (!RefactorMigrationCSharpSource.TryFindMethodBlock(
                            source,
                            operation.typeName,
                            operation.methodName,
                            out RefactorMigrationCSharpSource.SourceBlock removeMethodBlock,
                            operation.occurrence))
                    {
                        error = $"Method not found: {operation.typeName}.{operation.methodName}, occurrence={operation.occurrence}.";
                        return false;
                    }
                    result = RefactorMigrationCSharpSource.RemoveBlock(source, removeMethodBlock);
                    return true;

                case "add_member":
                    if (!RefactorMigrationCSharpSource.TryFindTypeBlock(
                            source,
                            operation.typeName,
                            out RefactorMigrationCSharpSource.SourceBlock _))
                    {
                        error = "Type not found: " + operation.typeName;
                        return false;
                    }
                    result = RefactorMigrationCSharpSource.InsertBeforeTypeClosingBrace(source, operation.typeName, operation.content);
                    return true;

                case "replace_block":
                    if (!TryFindAnchorBlock(source, operation.anchor, operation.occurrence, out RefactorMigrationCSharpSource.SourceBlock replaceBlock))
                    {
                        error = $"Block anchor not found: '{operation.anchor}', occurrence={operation.occurrence}.";
                        return false;
                    }
                    result = RefactorMigrationCSharpSource.ReplaceBlock(source, replaceBlock, operation.content);
                    return true;

                case "remove_block":
                    if (!TryFindAnchorBlock(source, operation.anchor, operation.occurrence, out RefactorMigrationCSharpSource.SourceBlock removeBlock))
                    {
                        error = $"Block anchor not found: '{operation.anchor}', occurrence={operation.occurrence}.";
                        return false;
                    }
                    result = RefactorMigrationCSharpSource.RemoveBlock(source, removeBlock);
                    return true;

                default:
                    error = "Unsupported operation: " + operation.operation;
                    return false;
            }
        }

        private static bool TryFindAnchorBlock(
            string source,
            string anchor,
            int occurrence,
            out RefactorMigrationCSharpSource.SourceBlock block)
        {
            block = default;
            int searchIndex = 0;
            for (int i = 0; i <= occurrence; i++)
            {
                int anchorIndex = RefactorMigrationCSharpSource.IndexOfCode(source, anchor, searchIndex);
                if (anchorIndex < 0)
                    return false;

                if (i == occurrence)
                    return RefactorMigrationCSharpSource.TryFindBlockFromAnchor(source, anchor, out block, anchorIndex);

                searchIndex = anchorIndex + Math.Max(1, anchor.Length);
            }

            return false;
        }

        private static bool HasAssertions(string[] values)
        {
            if (values == null)
                return false;
            for (int i = 0; i < values.Length; i++)
            {
                if (!string.IsNullOrEmpty(values[i]))
                    return true;
            }
            return false;
        }

        private static string NormalizeOperation(string value)
        {
            return (value ?? string.Empty).Trim().ToLowerInvariant();
        }

        private static string Compact(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "<empty>";
            string compact = value.Replace("\r", " ").Replace("\n", " ").Trim();
            return compact.Length <= 120 ? compact : compact.Substring(0, 117) + "...";
        }

        private static SourceFileData ReadSourceFile(string absolutePath)
        {
            using (var reader = new StreamReader(absolutePath, Encoding.UTF8, true))
            {
                string text = reader.ReadToEnd();
                return new SourceFileData(text, reader.CurrentEncoding);
            }
        }

        private static void WriteSourceFile(string absolutePath, string text, Encoding encoding)
        {
            string directory = Path.GetDirectoryName(absolutePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var writer = new StreamWriter(absolutePath, false, encoding ?? new UTF8Encoding(false)))
                writer.Write(text ?? string.Empty);
        }

        private readonly struct IndexedOperation
        {
            public IndexedOperation(int index, RefactorMigrationCSharpOperationSpec operation)
            {
                Index = index;
                Operation = operation;
            }

            public int Index { get; }
            public RefactorMigrationCSharpOperationSpec Operation { get; }
        }

        private readonly struct SourceFileData
        {
            public SourceFileData(string text, Encoding encoding)
            {
                Text = text;
                Encoding = encoding;
            }

            public string Text { get; }
            public Encoding Encoding { get; }
        }
    }
}
#endif
