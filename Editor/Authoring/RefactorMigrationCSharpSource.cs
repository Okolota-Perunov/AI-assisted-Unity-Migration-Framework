#if UNITY_EDITOR

using System;
using System.Text;

namespace RefactorMigration.Editor
{
    /// <summary>
    /// Shared editor-only structural helpers for migration source patches.
    /// The scanner ignores comments and string/char literals while locating C# blocks,
    /// so stage handlers do not need to duplicate fragile brace-matching code.
    /// </summary>
    internal static class RefactorMigrationCSharpSource
    {
        internal readonly struct SourceBlock
        {
            public SourceBlock(int start, int endExclusive, int bodyOpenBrace, int bodyCloseBrace)
            {
                Start = start;
                EndExclusive = endExclusive;
                BodyOpenBrace = bodyOpenBrace;
                BodyCloseBrace = bodyCloseBrace;
            }

            public int Start { get; }
            public int EndExclusive { get; }
            public int BodyOpenBrace { get; }
            public int BodyCloseBrace { get; }
            public int Length => EndExclusive - Start;
        }

        private enum LexState
        {
            Code,
            LineComment,
            BlockComment,
            String,
            VerbatimString,
            Character
        }

        public static string RunSelfTest()
        {
            const string sample =
                "public class Sample\n" +
                "{\n" +
                "    // ignored brace }\n" +
                "    private void Run(int value)\n" +
                "    {\n" +
                "        string text = \"}\";\n" +
                "        if (value > 0) { value--; }\n" +
                "    }\n" +
                "}\n";

            if (!TryFindTypeBlock(sample, "Sample", out SourceBlock typeBlock) || typeBlock.BodyCloseBrace <= typeBlock.BodyOpenBrace)
                throw new InvalidOperationException("C# source self-test failed to locate the type block.");
            if (!TryFindMethodBlock(sample, "Sample", "Run", out SourceBlock methodBlock))
                throw new InvalidOperationException("C# source self-test failed to locate the method block.");

            string removed = RemoveBlock(sample, methodBlock);
            if (IndexOfCode(removed, "Run(") >= 0)
                throw new InvalidOperationException("C# source self-test failed to remove the method block.");

            string inserted = InsertBeforeTypeClosingBrace(removed, "Sample", "    private int _value;");
            if (!ContainsOrdinal(inserted, "private int _value;"))
                throw new InvalidOperationException("C# source self-test failed to insert a member.");

            return "C# structural source helper self-test passed.";
        }

        public static bool ContainsOrdinal(string source, string value)
        {
            return !string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(value) &&
                   source.IndexOf(value, StringComparison.Ordinal) >= 0;
        }

        public static string DetectNewLine(string source)
        {
            if (!string.IsNullOrEmpty(source) && source.IndexOf("\r\n", StringComparison.Ordinal) >= 0)
                return "\r\n";
            return "\n";
        }

        public static string NormalizeNewLines(string value, string newLine)
        {
            if (value == null)
                return string.Empty;
            string normalized = value.Replace("\r\n", "\n").Replace('\r', '\n');
            return string.Equals(newLine, "\r\n", StringComparison.Ordinal)
                ? normalized.Replace("\n", "\r\n")
                : normalized;
        }

        public static int IndexOfCode(string source, string value, int startIndex = 0)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(value))
                return -1;

            int start = Math.Max(0, startIndex);
            LexState state = LexState.Code;
            bool escaped = false;

            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';

                switch (state)
                {
                    case LexState.LineComment:
                        if (c == '\n')
                            state = LexState.Code;
                        continue;

                    case LexState.BlockComment:
                        if (c == '*' && next == '/')
                        {
                            state = LexState.Code;
                            i++;
                        }
                        continue;

                    case LexState.String:
                        if (escaped)
                        {
                            escaped = false;
                            continue;
                        }
                        if (c == '\\')
                        {
                            escaped = true;
                            continue;
                        }
                        if (c == '"')
                            state = LexState.Code;
                        continue;

                    case LexState.VerbatimString:
                        if (c == '"')
                        {
                            if (next == '"')
                            {
                                i++;
                                continue;
                            }
                            state = LexState.Code;
                        }
                        continue;

                    case LexState.Character:
                        if (escaped)
                        {
                            escaped = false;
                            continue;
                        }
                        if (c == '\\')
                        {
                            escaped = true;
                            continue;
                        }
                        if (c == '\'')
                            state = LexState.Code;
                        continue;
                }

                if (c == '/' && next == '/')
                {
                    state = LexState.LineComment;
                    i++;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    state = LexState.BlockComment;
                    i++;
                    continue;
                }
                if (c == '"')
                {
                    state = IsVerbatimStringStart(source, i) ? LexState.VerbatimString : LexState.String;
                    escaped = false;
                    continue;
                }
                if (c == '\'')
                {
                    state = LexState.Character;
                    escaped = false;
                    continue;
                }

                if (i >= start && MatchesAt(source, value, i))
                    return i;
            }

            return -1;
        }

        public static bool TryFindTypeBlock(string source, string typeName, out SourceBlock block)
        {
            block = default;
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(typeName))
                return false;

            string[] declarations =
            {
                "class " + typeName,
                "struct " + typeName,
                "interface " + typeName,
                "record " + typeName
            };

            int best = -1;
            for (int i = 0; i < declarations.Length; i++)
            {
                int candidate = IndexOfCode(source, declarations[i]);
                while (candidate >= 0)
                {
                    int after = candidate + declarations[i].Length;
                    if (after >= source.Length || !IsIdentifierPart(source[after]))
                    {
                        if (best < 0 || candidate < best)
                            best = candidate;
                        break;
                    }
                    candidate = IndexOfCode(source, declarations[i], candidate + 1);
                }
            }

            if (best < 0)
                return false;

            return TryFindBlockFromAnchor(source, best, out block);
        }

        public static bool TryFindMethodBlock(
            string source,
            string typeName,
            string methodName,
            out SourceBlock block,
            int occurrence = 0)
        {
            block = default;
            if (occurrence < 0 || string.IsNullOrWhiteSpace(methodName))
                return false;
            if (!TryFindTypeBlock(source, typeName, out SourceBlock typeBlock))
                return false;

            int typeDepth = 1;
            int currentDepth = 0;
            int found = 0;
            LexState state = LexState.Code;
            bool escaped = false;

            for (int i = typeBlock.BodyOpenBrace + 1; i < typeBlock.BodyCloseBrace; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';

                if (!AdvanceLexState(source, ref i, c, next, ref state, ref escaped))
                    continue;

                c = source[i];
                if (c == '{')
                {
                    currentDepth++;
                    continue;
                }
                if (c == '}')
                {
                    currentDepth--;
                    continue;
                }

                if (currentDepth != typeDepth - 1 || !IsIdentifierStart(c))
                    continue;

                int identifierStart = i;
                int identifierEnd = i + 1;
                while (identifierEnd < source.Length && IsIdentifierPart(source[identifierEnd]))
                    identifierEnd++;

                int length = identifierEnd - identifierStart;
                if (length != methodName.Length ||
                    string.CompareOrdinal(source, identifierStart, methodName, 0, methodName.Length) != 0)
                {
                    i = identifierEnd - 1;
                    continue;
                }

                int cursor = SkipTrivia(source, identifierEnd, typeBlock.BodyCloseBrace);
                if (cursor >= typeBlock.BodyCloseBrace || source[cursor] != '(')
                {
                    i = identifierEnd - 1;
                    continue;
                }

                int closeParen = FindMatchingPair(source, cursor, '(', ')', typeBlock.BodyCloseBrace);
                if (closeParen < 0)
                    return false;

                int afterSignature = SkipTrivia(source, closeParen + 1, typeBlock.BodyCloseBrace);
                if (!LooksLikeMethodDeclarationTail(source, afterSignature, typeBlock.BodyCloseBrace))
                {
                    i = closeParen;
                    continue;
                }

                if (found++ != occurrence)
                {
                    i = closeParen;
                    continue;
                }

                int declarationStart = FindDeclarationStart(source, identifierStart, typeBlock.BodyOpenBrace + 1);
                int terminator = FindDeclarationTerminator(source, afterSignature, typeBlock.BodyCloseBrace);
                if (terminator < 0)
                    return false;

                if (source[terminator] == '{')
                {
                    int closeBrace = FindMatchingPair(source, terminator, '{', '}', typeBlock.BodyCloseBrace + 1);
                    if (closeBrace < 0)
                        return false;
                    block = new SourceBlock(declarationStart, closeBrace + 1, terminator, closeBrace);
                    return true;
                }

                int end = terminator + 1;
                block = new SourceBlock(declarationStart, end, -1, -1);
                return true;
            }

            return false;
        }

        public static bool TryFindBlockFromAnchor(string source, string anchor, out SourceBlock block, int startIndex = 0)
        {
            block = default;
            int anchorIndex = IndexOfCode(source, anchor, startIndex);
            return anchorIndex >= 0 && TryFindBlockFromAnchor(source, anchorIndex, out block);
        }

        public static string ReplaceBlock(string source, SourceBlock block, string replacement)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            if (block.Start < 0 || block.EndExclusive < block.Start || block.EndExclusive > source.Length)
                throw new ArgumentOutOfRangeException(nameof(block));

            string newLine = DetectNewLine(source);
            string normalizedReplacement = NormalizeNewLines(replacement ?? string.Empty, newLine);
            return source.Substring(0, block.Start) + normalizedReplacement + source.Substring(block.EndExclusive);
        }

        public static string RemoveBlock(string source, SourceBlock block)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            int end = block.EndExclusive;
            if (end < source.Length && source[end] == '\r')
                end++;
            if (end < source.Length && source[end] == '\n')
                end++;
            return source.Remove(block.Start, end - block.Start);
        }

        public static string InsertBeforeTypeClosingBrace(string source, string typeName, string memberText)
        {
            if (!TryFindTypeBlock(source, typeName, out SourceBlock typeBlock))
                throw new InvalidOperationException("Type block not found: " + typeName);

            string newLine = DetectNewLine(source);
            string normalized = NormalizeNewLines(memberText ?? string.Empty, newLine).TrimEnd('\r', '\n');
            if (normalized.Length == 0)
                return source;

            string insertion = newLine + normalized + newLine;
            return source.Insert(typeBlock.BodyCloseBrace, insertion);
        }

        private static bool TryFindBlockFromAnchor(string source, int anchorIndex, out SourceBlock block)
        {
            block = default;
            int openBrace = FindNextCodeChar(source, anchorIndex, '{', ';');
            if (openBrace < 0)
                return false;

            int start = FindLineStart(source, anchorIndex);
            if (source[openBrace] == ';')
            {
                block = new SourceBlock(start, openBrace + 1, -1, -1);
                return true;
            }

            int closeBrace = FindMatchingPair(source, openBrace, '{', '}', source.Length);
            if (closeBrace < 0)
                return false;

            block = new SourceBlock(start, closeBrace + 1, openBrace, closeBrace);
            return true;
        }

        private static bool AdvanceLexState(
            string source,
            ref int index,
            char c,
            char next,
            ref LexState state,
            ref bool escaped)
        {
            switch (state)
            {
                case LexState.LineComment:
                    if (c == '\n')
                        state = LexState.Code;
                    return false;
                case LexState.BlockComment:
                    if (c == '*' && next == '/')
                    {
                        state = LexState.Code;
                        index++;
                    }
                    return false;
                case LexState.String:
                    if (escaped)
                    {
                        escaped = false;
                        return false;
                    }
                    if (c == '\\')
                    {
                        escaped = true;
                        return false;
                    }
                    if (c == '"')
                        state = LexState.Code;
                    return false;
                case LexState.VerbatimString:
                    if (c == '"')
                    {
                        if (next == '"')
                            index++;
                        else
                            state = LexState.Code;
                    }
                    return false;
                case LexState.Character:
                    if (escaped)
                    {
                        escaped = false;
                        return false;
                    }
                    if (c == '\\')
                    {
                        escaped = true;
                        return false;
                    }
                    if (c == '\'')
                        state = LexState.Code;
                    return false;
            }

            if (c == '/' && next == '/')
            {
                state = LexState.LineComment;
                index++;
                return false;
            }
            if (c == '/' && next == '*')
            {
                state = LexState.BlockComment;
                index++;
                return false;
            }
            if (c == '"')
            {
                state = IsVerbatimStringStart(source, index) ? LexState.VerbatimString : LexState.String;
                escaped = false;
                return false;
            }
            if (c == '\'')
            {
                state = LexState.Character;
                escaped = false;
                return false;
            }

            return true;
        }

        private static int FindNextCodeChar(string source, int startIndex, char first, char second)
        {
            LexState state = LexState.Code;
            bool escaped = false;
            for (int i = Math.Max(0, startIndex); i < source.Length; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';
                if (!AdvanceLexState(source, ref i, c, next, ref state, ref escaped))
                    continue;
                c = source[i];
                if (c == first || c == second)
                    return i;
            }
            return -1;
        }

        private static int FindMatchingPair(string source, int openIndex, char open, char close, int endExclusive)
        {
            int depth = 0;
            LexState state = LexState.Code;
            bool escaped = false;
            int end = Math.Min(source.Length, endExclusive);

            for (int i = openIndex; i < end; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';
                if (!AdvanceLexState(source, ref i, c, next, ref state, ref escaped))
                    continue;
                c = source[i];
                if (c == open)
                    depth++;
                else if (c == close && --depth == 0)
                    return i;
            }

            return -1;
        }

        private static int SkipTrivia(string source, int index, int endExclusive)
        {
            int cursor = index;
            while (cursor < endExclusive)
            {
                char c = source[cursor];
                if (char.IsWhiteSpace(c))
                {
                    cursor++;
                    continue;
                }
                if (c == '/' && cursor + 1 < endExclusive && source[cursor + 1] == '/')
                {
                    cursor += 2;
                    while (cursor < endExclusive && source[cursor] != '\n')
                        cursor++;
                    continue;
                }
                if (c == '/' && cursor + 1 < endExclusive && source[cursor + 1] == '*')
                {
                    int end = source.IndexOf("*/", cursor + 2, StringComparison.Ordinal);
                    if (end < 0 || end >= endExclusive)
                        return endExclusive;
                    cursor = end + 2;
                    continue;
                }
                break;
            }
            return cursor;
        }

        private static bool LooksLikeMethodDeclarationTail(string source, int index, int endExclusive)
        {
            if (index >= endExclusive)
                return false;
            char c = source[index];
            if (c == '{' || c == ';')
                return true;
            if (c == '=' && index + 1 < endExclusive && source[index + 1] == '>')
                return true;
            return StartsWithWord(source, index, "where");
        }

        private static int FindDeclarationTerminator(string source, int index, int endExclusive)
        {
            LexState state = LexState.Code;
            bool escaped = false;
            int parenDepth = 0;
            int bracketDepth = 0;
            for (int i = index; i < endExclusive; i++)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';
                if (!AdvanceLexState(source, ref i, c, next, ref state, ref escaped))
                    continue;
                c = source[i];
                if (c == '(') parenDepth++;
                else if (c == ')') parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']') bracketDepth--;
                else if (parenDepth == 0 && bracketDepth == 0 && (c == '{' || c == ';'))
                    return i;
                else if (parenDepth == 0 && bracketDepth == 0 && c == '=' && next == '>')
                {
                    int semicolon = FindNextCodeChar(source, i + 2, ';', ';');
                    return semicolon;
                }
            }
            return -1;
        }

        private static int FindDeclarationStart(string source, int identifierStart, int minimum)
        {
            int lineStart = FindLineStart(source, identifierStart);
            int cursor = lineStart;
            while (cursor > minimum)
            {
                int previousEnd = cursor - 1;
                if (previousEnd >= 0 && source[previousEnd] == '\n')
                    previousEnd--;
                if (previousEnd >= 0 && source[previousEnd] == '\r')
                    previousEnd--;
                if (previousEnd < minimum)
                    break;

                int previousStart = FindLineStart(source, previousEnd);
                string trimmed = source.Substring(previousStart, previousEnd - previousStart + 1).Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("[", StringComparison.Ordinal))
                {
                    cursor = previousStart;
                    continue;
                }
                break;
            }
            return cursor;
        }

        private static int FindLineStart(string source, int index)
        {
            int i = Math.Min(Math.Max(index, 0), source.Length);
            while (i > 0 && source[i - 1] != '\n')
                i--;
            return i;
        }

        private static bool MatchesAt(string source, string value, int index)
        {
            if (index < 0 || index + value.Length > source.Length)
                return false;
            return string.CompareOrdinal(source, index, value, 0, value.Length) == 0;
        }

        private static bool StartsWithWord(string source, int index, string value)
        {
            if (!MatchesAt(source, value, index))
                return false;
            int before = index - 1;
            int after = index + value.Length;
            return (before < 0 || !IsIdentifierPart(source[before])) &&
                   (after >= source.Length || !IsIdentifierPart(source[after]));
        }

        private static bool IsVerbatimStringStart(string source, int quoteIndex)
        {
            int previous = quoteIndex - 1;
            if (previous >= 0 && source[previous] == '@')
                return true;
            return previous >= 1 && source[previous] == '$' && source[previous - 1] == '@' ||
                   previous >= 1 && source[previous] == '@' && source[previous - 1] == '$';
        }

        private static bool IsIdentifierStart(char value)
        {
            return value == '_' || char.IsLetter(value);
        }

        private static bool IsIdentifierPart(char value)
        {
            return value == '_' || char.IsLetterOrDigit(value);
        }
    }
}
#endif
