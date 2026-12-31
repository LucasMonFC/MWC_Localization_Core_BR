using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MSC_Localization_Core
{
    // A load is synchronous on the Unity main thread. Only the current summary is retained.
    internal static class TranslationDiagnostics
    {
        internal static int Errors { get; private set; }
        internal static int Warnings { get; private set; }
        internal static string FirstError { get; private set; }

        internal static void Begin()
        {
            Errors = Warnings = 0;
            FirstError = null;
        }

        private static string Format(string filePath, int line, string message)
        {
            string file = string.IsNullOrEmpty(filePath) ? "traduções" : Path.GetFileName(filePath);
            return file + (line > 0 ? ":" + line : "") + " — " + message;
        }

        internal static void Warn(string filePath, int line, string message)
        {
            Warnings++;
            CoreConsole.Warning(Format(filePath, line, message));
        }

        internal static void Error(string filePath, int line, string message)
        {
            Errors++;
            string detail = Format(filePath, line, message);
            if (FirstError == null) FirstError = detail;
            CoreConsole.Error(detail);
        }
    }

    /// <summary>
    /// Unified translation file parser - eliminates code duplication
    /// Supports both simple KEY=VALUE files and category-based INI-style files
    /// </summary>
    public static class TranslationFileParser
    {
        internal static string[] ReadLines(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            try
            {
                return File.ReadAllLines(filePath, new UTF8Encoding(false, true));
            }
            catch (Exception ex)
            {
                TranslationDiagnostics.Error(filePath, 0, "Falha na leitura. " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Parse KEY=VALUE translation file (simple format)
        /// Supports escaped equals (\=) and preserves intentional spacing
        /// </summary>
        public static Dictionary<string, string> ParseKeyValueFile(string filePath, bool normalizeKeys = true, bool overwriteExisting = false)
        {
            return ParseKeyValueLines(ReadLines(filePath), normalizeKeys, overwriteExisting, filePath);
        }

        internal static Dictionary<string, string> ParseKeyValueLines(string[] lines, bool normalizeKeys, bool overwriteExisting, string filePath = null)
        {
            var result = new Dictionary<string, string>();
            if (lines == null) return result;

            var origins = new Dictionary<string, int>();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                string start = line.TrimStart();
                if (start.Length == 0 || start.StartsWith("#", StringComparison.Ordinal)
                    || start.StartsWith("//", StringComparison.Ordinal)) continue;

                int separator = FindKeyValueSeparatorIndex(line);
                if (separator < 0)
                {
                    TranslationDiagnostics.Error(filePath, i + 1, "Falta o separador '='.");
                    continue;
                }

                string rawKey = UnescapeString(line.Substring(0, separator).Trim());
                string key = normalizeKeys ? LocalizationUtils.FormatUpperKey(rawKey) : rawKey;
                if (key.Length == 0)
                {
                    TranslationDiagnostics.Error(filePath, i + 1, "Chave vazia.");
                    continue;
                }

                // Drop the one space in "key = value". Preserve two or more spaces
                // and trailing whitespace, which can be part of a BuildString.
                int begin = separator + 1;
                if (begin < line.Length && line[begin] == ' '
                    && (begin + 1 == line.Length || line[begin + 1] != ' ')) begin++;
                string value = UnescapeString(line.Substring(begin));
                if (value.Length == 0)
                    TranslationDiagnostics.Warn(filePath, i + 1, "Tradução vazia para " + rawKey);
                if (origins.TryGetValue(key, out int previous))
                {
                    if (result[key] != value)
                        TranslationDiagnostics.Warn(filePath, i + 1, "Chave repetida com valor diferente na linha "
                            + previous + ". Prevalece a linha " + (overwriteExisting ? i + 1 : previous) + ".");
                    if (!overwriteExisting) continue;
                }
                origins[key] = i + 1;
                result[key] = value;
            }

            return result;
        }

        /// <summary>
        /// Find the index of the first unescaped '=' character
        /// Public utility for other components that need to parse KEY=VALUE format
        /// Returns -1 if no unescaped '=' is found or if line is null/empty
        /// </summary>
        public static int FindKeyValueSeparator(string line)
        {
            if (string.IsNullOrEmpty(line))
                return -1;
                
            return FindKeyValueSeparatorIndex(line);
        }

        /// <summary>
        /// Unescape special characters: \= -> =, \n -> newline
        /// Public utility for other components
        /// </summary>
        public static string UnescapeValue(string input)
        {
            return UnescapeString(input);
        }

        /// <summary>
        /// Find the index of the first unescaped '=' character
        /// Returns -1 if no unescaped '=' is found
        /// </summary>
        private static int FindKeyValueSeparatorIndex(string line)
        {
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] != '=')
                    continue;

                int backslashCount = 0;
                for (int j = i - 1; j >= 0 && line[j] == '\\'; j--)
                {
                    backslashCount++;
                }

                bool isEscaped = (backslashCount % 2) == 1;
                if (!isEscaped)
                    return i;
            }

            return -1;
        }

        /// <summary>
        /// Parse INI-style category-based file with [categoryName] sections.
        /// Multi-line keys/values are normalized via NormalizeMultiLineKey so that
        /// per-line trailing whitespace authored in the file does not break exact-match
        /// lookups against the game's runtime strings.
        /// </summary>
        public static void ParseCategoryBasedFile(
            string filePath,
            out Dictionary<string, Dictionary<string, string>> categoryTranslations,
            out Dictionary<string, List<string>> indexBasedTranslations)
        {
            indexBasedTranslations = new Dictionary<string, List<string>>();
            ParseCategoryLines(ReadLines(filePath), out categoryTranslations, filePath, indexBasedTranslations);
        }

        internal static void ParseCategoryLines(string[] lines,
            out Dictionary<string, Dictionary<string, string>> categoryTranslations,
            string filePath = null, Dictionary<string, List<string>> indexed = null)
        {
            categoryTranslations = new Dictionary<string, Dictionary<string, string>>();
            if (lines == null) return;

            Dictionary<string, string> current = null;
            List<string> currentIndex = null;
            var keys = new List<string>();
            var values = new List<string>();
            var origins = new Dictionary<string, int>();
            int firstLine = 0;
            bool readingValue = false;

            // The extra empty line flushes a final multi-line entry without a trailing newline.
            for (int i = 0; i <= lines.Length; i++)
            {
                string line = i < lines.Length ? lines[i] : "";
                string trimmed = line.Trim();
                if (trimmed.StartsWith("#", StringComparison.Ordinal)
                    || trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                bool header = trimmed.StartsWith("[", StringComparison.Ordinal)
                    && trimmed.EndsWith("]", StringComparison.Ordinal);
                if (header || trimmed.Length == 0)
                {
                    if (keys.Count > 0)
                    {
                        if (!readingValue)
                            TranslationDiagnostics.Error(filePath, firstLine, "Falta uma linha com '=' no bloco de teletexto.");
                        else
                            StoreCategoryEntry(current, currentIndex, string.Join("\n", keys.ToArray()),
                                string.Join("\n", values.ToArray()), origins, filePath, firstLine);
                        keys.Clear();
                        values.Clear();
                        readingValue = false;
                    }
                    if (header)
                    {
                        string category = trimmed.Substring(1, trimmed.Length - 2).Trim();
                        if (category.Length == 0)
                            TranslationDiagnostics.Error(filePath, i + 1, "Categoria vazia.");
                        if (!categoryTranslations.TryGetValue(category, out current))
                            categoryTranslations[category] = current = new Dictionary<string, string>();
                        if (indexed != null && !indexed.TryGetValue(category, out currentIndex))
                            indexed[category] = currentIndex = new List<string>();
                    }
                    continue;
                }

                if (current == null)
                {
                    TranslationDiagnostics.Error(filePath, i + 1, "Falta a categoria do teletexto.");
                    continue;
                }
                if (readingValue)
                {
                    values.Add(line);
                    continue;
                }
                if (trimmed == "=")
                {
                    if (keys.Count == 0) TranslationDiagnostics.Error(filePath, i + 1, "Bloco sem chave.");
                    else readingValue = true;
                    continue;
                }
                int separator = FindKeyValueSeparatorIndex(line);
                if (separator >= 0 && keys.Count == 0)
                {
                    StoreCategoryEntry(current, currentIndex, line.Substring(0, separator), line.Substring(separator + 1),
                        origins, filePath, i + 1);
                    continue;
                }
                if (keys.Count == 0) firstLine = i + 1;
                keys.Add(line);
            }
        }

        private static void StoreCategoryEntry(Dictionary<string, string> current, List<string> index, string key, string value,
            Dictionary<string, int> origins, string filePath, int line)
        {
            key = NormalizeMultiLineKey(UnescapeString(key));
            value = UnescapeString(value).Trim();
            if (key.Length == 0)
            {
                TranslationDiagnostics.Error(filePath, line, "Chave vazia no teletexto.");
                return;
            }
            if (value.Length == 0) TranslationDiagnostics.Warn(filePath, line, "Tradução vazia no teletexto.");
            if (origins.TryGetValue(key, out int previous))
                TranslationDiagnostics.Warn(filePath, line, "Chave de teletexto repetida da linha " + previous + ".");
            origins[key] = line;
            current[key] = value;
            index?.Add(value);
        }

        /// <summary>
        /// Unescape special characters: \= -> =, \n -> newline
        /// </summary>
        public static string UnescapeString(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            // Replace escape sequences
            return input.Replace("\\=", "=").Replace("\\n", "\n");
        }

        // Normalize a (possibly multi-line) key for matching: trim each line, drop
        // whitespace-only lines, rejoin with '\n'. This lets multi-line authored keys
        // match the game's runtime strings even when the game adds positioning tabs/
        // leading spaces (e.g. ajatus poems) or stray inner-line trailing whitespace
        // (e.g. ulkomaat news pages).
        public static string NormalizeMultiLineKey(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;
            if (input.IndexOf('\n') < 0)
                return input.Trim();
            string[] parts = input.Split('\n');
            StringBuilder sb = new StringBuilder(input.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (trimmed.Length == 0)
                    continue;
                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append(trimmed);
            }
            return sb.ToString();
        }
    }
}
