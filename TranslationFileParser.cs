using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MSC_Localization_Core
{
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
                return File.ReadAllLines(filePath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                CoreConsole.Error($"[TranslationFileParser] Falha ao ler {filePath}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Parse KEY=VALUE translation file (simple format)
        /// Supports escaped equals (\=) and preserves intentional spacing
        /// </summary>
        public static Dictionary<string, string> ParseKeyValueFile(string filePath, bool normalizeKeys = true, bool overwriteExisting = false)
        {
            return ParseKeyValueLines(ReadLines(filePath), normalizeKeys, overwriteExisting);
        }

        internal static Dictionary<string, string> ParseKeyValueLines(string[] lines, bool normalizeKeys, bool overwriteExisting)
        {
            var result = new Dictionary<string, string>();
            if (lines == null) return result;

            try
            {
                foreach (string line in lines)
                {
                    if (string.IsNullOrEmpty(line) || line.TrimStart().StartsWith("#"))
                        continue;

                    // Find the first UNESCAPED '=' character
                    int separatorIndex = FindKeyValueSeparatorIndex(line);
                    if (separatorIndex <= 0)
                        continue;

                    // Extract key and value, unescape authoring escapes.
                    string key = UnescapeString(line.Substring(0, separatorIndex).Trim());
                    // Preserve intentional leading AND trailing spaces in translation values.
                    // Spaces are needed for proper formatting in concatenated strings
                    string value = line.Substring(separatorIndex + 1).Replace("\\=", "=");

                    // Common authoring style is: "key = value".
                    // In that specific case, drop only the single separator space.
                    if (line.Length > separatorIndex + 1 && line[separatorIndex + 1] == ' ')
                    {
                        bool hasSecondSpace = (line.Length > separatorIndex + 2 && line[separatorIndex + 2] == ' ');
                        if (!hasSecondSpace && value.Length > 0 && value[0] == ' ')
                            value = value.Substring(1);
                    }

                    if (string.IsNullOrEmpty(key))
                        continue;

                    if (normalizeKeys)
                        key = LocalizationUtils.FormatUpperKey(key);

                    string processedValue = value.Replace("\\n", "\n");

                    if (overwriteExisting || !result.ContainsKey(key))
                        result[key] = processedValue;
                }
            }
            catch (Exception ex)
            {
                CoreConsole.Error($"[TranslationFileParser] Erro ao analisar arquivo KEY=VALUE: {ex.Message}");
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
        /// Parse INI-style category-based file with [categoryName] sections
        /// Used for teletext translations with category-based + index-based lookups
        /// Returns both dictionary-based and list-based (index-based) translations
        /// </summary>
        public static void ParseCategoryBasedFile(
            string filePath,
            out Dictionary<string, Dictionary<string, string>> categoryTranslations,
            out Dictionary<string, List<string>> indexBasedTranslations)
        {
            ParseCategoryLines(ReadLines(filePath), out categoryTranslations, out indexBasedTranslations);
        }

        internal static void ParseCategoryLines(string[] lines,
            out Dictionary<string, Dictionary<string, string>> categoryTranslations,
            out Dictionary<string, List<string>> indexBasedTranslations)
        {
            categoryTranslations = new Dictionary<string, Dictionary<string, string>>();
            indexBasedTranslations = new Dictionary<string, List<string>>();
            if (lines == null) return;

            try
            {
                string currentCategory = null;
                Dictionary<string, string> currentDict = null;
                List<string> currentIndexList = null;
                int loadedCount = 0;

                List<string> keyLines = new List<string>();
                List<string> valueLines = new List<string>();
                bool readingValue = false;

                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    string trimmed = line.Trim();

                    // Skip comments
                    if (trimmed.StartsWith("#"))
                        continue;

                    // Check for category header [categoryName]
                    if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                    {
                        // Save previous entry if exists
                        if (keyLines.Count > 0 && currentDict != null)
                        {
                            SaveEntry(currentDict, currentIndexList, keyLines, valueLines, ref loadedCount);
                        }

                        keyLines.Clear();
                        valueLines.Clear();
                        readingValue = false;

                        currentCategory = trimmed.Substring(1, trimmed.Length - 2);

                        if (!categoryTranslations.ContainsKey(currentCategory))
                            categoryTranslations[currentCategory] = new Dictionary<string, string>();

                        if (!indexBasedTranslations.ContainsKey(currentCategory))
                            indexBasedTranslations[currentCategory] = new List<string>();

                        currentDict = categoryTranslations[currentCategory];
                        currentIndexList = indexBasedTranslations[currentCategory];
                        continue;
                    }

                    // Skip empty lines outside of key/value context
                    if (string.IsNullOrEmpty(trimmed))
                    {
                        // Empty line between entries - save current entry
                        if (keyLines.Count > 0 && currentDict != null)
                        {
                            SaveEntry(currentDict, currentIndexList, keyLines, valueLines, ref loadedCount);
                            keyLines.Clear();
                            valueLines.Clear();
                            readingValue = false;
                        }
                        continue;
                    }

                    // Check if this line is just "=" (separator)
                    if (trimmed == "=")
                    {
                        readingValue = true;
                        continue;
                    }

                    // Check if line contains unescaped "=" (single-line format)
                    int equalsIndex = FindKeyValueSeparatorIndex(line);
                    if (equalsIndex > 0 && !readingValue)
                    {
                        // Single-line teletext entries do not carry meaningful boundary
                        // whitespace. Normalize keys the same way runtime lookups do.
                        string key = NormalizeMultiLineKey(UnescapeString(line.Substring(0, equalsIndex)));
                        string value = UnescapeString(line.Substring(equalsIndex + 1)).Trim();

                        if (!string.IsNullOrEmpty(key) && currentDict != null)
                        {
                            currentDict[key] = value;
                            currentIndexList.Add(value); // Add to index list in order
                            loadedCount++;
                        }
                        continue;
                    }

                    // Accumulate lines for multi-line key or value
                    if (currentDict != null)
                    {
                        if (readingValue)
                        {
                            valueLines.Add(line);
                        }
                        else
                        {
                            keyLines.Add(line);
                        }
                    }
                }

                // Save last entry if exists
                if (keyLines.Count > 0 && currentDict != null)
                {
                    SaveEntry(currentDict, currentIndexList, keyLines, valueLines, ref loadedCount);
                }

                CoreConsole.Print($"[TranslationFileParser] Carregou {loadedCount} traduções por categoria de {categoryTranslations.Count} categorias");
            }
            catch (Exception ex)
            {
                CoreConsole.Error($"[TranslationFileParser] Erro ao analisar arquivo por categoria: {ex.Message}");
            }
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

        // Normalize a possibly multi-line teletext key for matching: trim each
        // line, drop empty spacer lines, and rejoin with '\n'. This makes authored
        // keys resilient to positioning spaces and trailing whitespace in runtime
        // strings while preserving the index fallback order separately.
        public static string NormalizeMultiLineKey(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            if (input.IndexOf('\n') < 0)
                return input.Trim();

            string[] parts = input.Split('\n');
            StringBuilder builder = new StringBuilder(input.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (trimmed.Length == 0)
                    continue;

                if (builder.Length > 0)
                    builder.Append('\n');
                builder.Append(trimmed);
            }

            return builder.ToString();
        }

        /// <summary>
        /// Helper method to save a multi-line entry
        /// </summary>
        private static void SaveEntry(Dictionary<string, string> dict, List<string> indexList, List<string> keyLines, List<string> valueLines, ref int count)
        {
            if (keyLines.Count == 0) return;

            // Join lines with newlines, preserving original formatting
            string key = string.Join("\n", keyLines.ToArray());
            string value = valueLines.Count > 0 ? string.Join("\n", valueLines.ToArray()) : "";

            // Keys get per-line normalization so multi-line runtime strings match even
            // when the game adds positioning whitespace. Values keep authored line
            // breaks with only outer whitespace stripped.
            key = NormalizeMultiLineKey(UnescapeString(key));
            value = UnescapeString(value).Trim();

            if (!string.IsNullOrEmpty(key))
            {
                dict[key] = value;
                indexList.Add(value); // Add to index list in order
                count++;
            }
        }

    }
}
