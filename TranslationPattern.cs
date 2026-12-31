using System;
using System.Collections.Generic;
using System.Text;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Defines which translation method to use.
    /// </summary>
    public enum TranslationMode
    {
        /// <summary>
        /// Pattern matching with {0}, {1}, and similar placeholders.
        /// </summary>
        FsmPattern,

        /// <summary>
        /// Use a custom handler for more complex translation logic.
        /// </summary>
        CustomHandler,

        /// <summary>
        /// Pattern matching with placeholders plus translation of extracted parameters.
        /// </summary>
        FsmPatternWithTranslation
    }

    /// <summary>
    /// Represents a translation pattern with extraction and formatting logic
    /// Supports placeholders and custom handlers
    /// </summary>
    public class TranslationPattern
    {
        public TranslationMode Mode { get; private set; }
        public string OriginalPattern { get; private set; }
        public string TranslatedTemplate { get; private set; }
        
        // For path-based matching
        public Func<string, bool> PathMatcher { get; set; }
        public Func<string, bool> TextMatcher { get; set; }
        
        private const int MaxPlaceholders = 20;
        private string[] originalParts;
        private string[] templateParts;
        private int[] templateSlots;
        internal int LiteralLength { get; private set; }
        internal int LineNumber { get; set; }
        internal string ValidationError { get; private set; }

        // BuildString only sees individual literals, never the assembled value.
        internal bool HasSingleSlot => originalParts?.Length == 2 && templateSlots?.Length == 1;
        internal string SourcePiece(int side) => originalParts[side].Trim();
        internal string TargetPiece(int side) => templateParts[side].Trim();

        // For CustomHandler mode
        public Func<string, string, TranslationDictionary, CustomHandlerResult> CustomHandler { get; set; }
        
        // Result struct for custom handlers (NET35 compatible)
        public struct CustomHandlerResult
        {
            public bool Success;
            public string Result;
            
            public CustomHandlerResult(bool success, string result)
            {
                Success = success;
                Result = result;
            }
        }

        public TranslationPattern(string name, TranslationMode mode, string originalPattern, string translatedTemplate)
        {
            Mode = mode;
            OriginalPattern = originalPattern;
            TranslatedTemplate = translatedTemplate;
            if (mode == TranslationMode.CustomHandler) return;

            ValidationError = SplitPattern(originalPattern, -1, out originalParts, out _);
            if (ValidationError != null) return;
            foreach (string part in originalParts)
                LiteralLength += part.Length;
            ValidationError = SplitPattern(translatedTemplate, originalParts.Length - 1,
                out templateParts, out templateSlots);
            if (ValidationError == null && templateSlots.Length == 0)
                Mode = TranslationMode.FsmPattern;
        }

        // The source defines sequential captures. The destination can omit,
        // repeat or reorder them. Compile both once, using the same syntax.
        private static string SplitPattern(string pattern, int sourceCount, out string[] parts, out int[] slots)
        {
            parts = null;
            slots = null;
            bool source = sourceCount < 0;
            if (pattern == null) return "Padrão ausente.";
            var literals = new List<string>();
            var indices = source ? null : new List<int>();
            int start = 0;
            for (int i = 0; i < pattern.Length; i++)
            {
                if (pattern[i] == '}') return "Chave '}' sem abertura.";
                if (pattern[i] != '{') continue;

                int open = i;
                int index = 0;
                while (++i < pattern.Length && pattern[i] >= '0' && pattern[i] <= '9')
                {
                    index = index * 10 + pattern[i] - '0';
                    if (index >= MaxPlaceholders)
                        return "Índice de parâmetro fora do intervalo {0} a {19}.";
                }
                if (i >= pattern.Length || pattern[i] != '}' || i == open + 1
                    || (i > open + 2 && pattern[open + 1] == '0'))
                    return "Parâmetro inválido. Use {0}, {1}, …, {19}.";

                if (source)
                {
                    if (index != literals.Count)
                        return "Parâmetros da origem fora de sequência. Esperado {" + literals.Count + "}.";
                    if (index > 0 && open == start)
                        return "Parâmetros consecutivos na origem precisam de texto separador.";
                }
                else
                {
                    if (index >= sourceCount)
                        return "O parâmetro {" + index + "} da tradução não existe na origem.";
                    indices.Add(index);
                }
                literals.Add(pattern.Substring(start, open - start));
                start = i + 1;
            }
            if (source && literals.Count == 0)
                return "A tradução usa parâmetros, mas a origem não possui {0}.";
            literals.Add(pattern.Substring(start));
            parts = literals.ToArray();
            if (!source) slots = indices.ToArray();
            return null;
        }

        public bool TryGetSingleSlotPieceTranslation(string sourceLeft, string sourceRight, out string translationLeft, out string translationRight)
        {
            translationLeft = translationRight = null;
            if (!HasSingleSlot || string.IsNullOrEmpty(sourceLeft) || string.IsNullOrEmpty(sourceRight)
                || LocalizationUtils.FormatUpperKey(sourceLeft) != LocalizationUtils.FormatUpperKey(SourcePiece(0))
                || LocalizationUtils.FormatUpperKey(sourceRight) != LocalizationUtils.FormatUpperKey(SourcePiece(1)))
                return false;
            translationLeft = TargetPiece(0);
            translationRight = TargetPiece(1);
            return true;
        }

        // Keep non-ASCII starts and leading placeholders in every bucket.
        internal char Initial
        {
            get
            {
                if (originalParts == null || originalParts.Length == 0 || originalParts[0].Length == 0)
                    return '\0';
                char c = originalParts[0][0];
                return c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' ? c : '\0';
            }
        }

        public bool Matches(string text, string path)
        {
            return TryMatch(text, path, false, out _);
        }

        private bool TryMatch(string text, string path, bool capture, out string[] values)
        {
            values = null;
            if (ValidationError != null || text == null) return false;
            if (PathMatcher != null && !PathMatcher(path)) return false;
            if (TextMatcher != null && !TextMatcher(text)) return false;
            if (Mode == TranslationMode.CustomHandler) return CustomHandler != null;

            // Reject mismatched ends before allocating captures. Leading slots
            // are candidates on every lookup, including unsuccessful ones.
            string prefix = originalParts[0];
            string suffix = originalParts[originalParts.Length - 1];
            if (text.Length < LiteralLength || !text.StartsWith(prefix, StringComparison.Ordinal)
                || !text.EndsWith(suffix, StringComparison.Ordinal))
                return false;

            if (capture && templateSlots.Length != 0)
                values = new string[originalParts.Length - 1];
            int start = prefix.Length;
            int end = text.Length - suffix.Length;
            for (int i = 1; i < originalParts.Length - 1; i++)
            {
                string separator = originalParts[i];
                int split = text.IndexOf(separator, start, end - start, StringComparison.Ordinal);
                if (split < 0) return false;
                if (values != null) values[i - 1] = text.Substring(start, split - start);
                start = split + separator.Length;
            }

            // Empty values are significant (e.g. optional reputation stars).
            if (values != null) values[values.Length - 1] = text.Substring(start, end - start);
            return true;
        }

        public string TryTranslate(string text, string path, TranslationDictionary translations)
        {
            if (!TryMatch(text, path, true, out var values)) return null;
            if (Mode == TranslationMode.CustomHandler)
            {
                var handled = CustomHandler(text, path, translations);
                return handled.Success ? handled.Result : null;
            }

            if (templateSlots.Length == 0) return TranslatedTemplate;
            if (Mode == TranslationMode.FsmPatternWithTranslation && translations != null)
            {
                for (int i = 0; i < values.Length; i++)
                    if (translations.TryGetExact(values[i], out string translated))
                        values[i] = translated;
            }

            // Append actual values directly so braces in one capture cannot be
            // reinterpreted as a subsequent placeholder.
            if (templateSlots.Length == 1)
                return templateParts[0] + values[templateSlots[0]] + templateParts[1];

            var result = new StringBuilder(TranslatedTemplate.Length + text.Length - LiteralLength);
            result.Append(templateParts[0]);
            for (int i = 0; i < templateSlots.Length; i++)
                result.Append(values[templateSlots[i]]).Append(templateParts[i + 1]);
            return result.ToString();
        }
    }
}
