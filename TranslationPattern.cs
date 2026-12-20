using System;
using System.Collections.Generic;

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
        
        // For FsmPattern mode
        private string[] originalParts;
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
            
            Initialize();
        }

        private void Initialize()
        {
            switch (Mode)
            {
                case TranslationMode.FsmPattern:
                case TranslationMode.FsmPatternWithTranslation:
                    InitializeFsmPattern();
                    break;
            }
        }

        private void InitializeFsmPattern()
        {
            // Split patterns by placeholders to get static parts
            // Example: "pakkasta {0} astetta" -> ["pakkasta ", " astetta"]
            originalParts = SplitPattern(OriginalPattern);
        }

        private string[] SplitPattern(string pattern)
        {
            List<string> parts = new List<string>();
            int lastIndex = 0;
            
            // Find sequential placeholders {0}, {1}, {2}, ... in the pattern.
            // more than ten values. Keep a generous cap while avoiding unbounded
            // placeholder probing for malformed translation entries.
            for (int i = 0; i < 20; i++)
            {
                string placeholder = "{" + i + "}";
                int index = pattern.IndexOf(placeholder, lastIndex);
                
                if (index >= 0)
                {
                    // Add text before this placeholder
                    parts.Add(pattern.Substring(lastIndex, index - lastIndex));
                    lastIndex = index + placeholder.Length;
                }
                else
                {
                    // No more placeholders found - break early
                    break;
                }
            }
            
            // Add remaining text after last placeholder
            if (lastIndex < pattern.Length)
            {
                parts.Add(pattern.Substring(lastIndex));
            }
            else if (lastIndex == pattern.Length && parts.Count > 0)
            {
                // Pattern ends with a placeholder - add empty string
                parts.Add("");
            }
            
            return parts.ToArray();
        }

        public bool TryGetSingleSlotPieceTranslation(string sourceLeft, string sourceRight, out string translationLeft, out string translationRight)
        {
            translationLeft = null;
            translationRight = null;

            if (Mode != TranslationMode.FsmPattern && Mode != TranslationMode.FsmPatternWithTranslation)
                return false;

            if (originalParts == null || originalParts.Length != 2)
                return false;

            if (CountOccurrences(OriginalPattern, "{0}") != 1 || CountOccurrences(TranslatedTemplate, "{0}") != 1)
                return false;

            if (OriginalPattern.IndexOf("{1}", System.StringComparison.Ordinal) >= 0
                || OriginalPattern.IndexOf("{2}", System.StringComparison.Ordinal) >= 0
                || TranslatedTemplate.IndexOf("{1}", System.StringComparison.Ordinal) >= 0
                || TranslatedTemplate.IndexOf("{2}", System.StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            if (!PieceMatches(sourceLeft, originalParts[0]) || !PieceMatches(sourceRight, originalParts[1]))
                return false;

            int translationSlot = TranslatedTemplate.IndexOf("{0}", System.StringComparison.Ordinal);
            translationLeft = TranslatedTemplate.Substring(0, translationSlot).Trim();
            translationRight = TranslatedTemplate.Substring(translationSlot + 3).Trim();
            return true;
        }

        private static bool PieceMatches(string source, string patternPart)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(patternPart))
                return false;

            return LocalizationUtils.FormatUpperKey(source.Trim())
                == LocalizationUtils.FormatUpperKey(patternPart.Trim());
        }

        private static int CountOccurrences(string haystack, string needle)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle))
                return 0;

            int count = 0;
            int index = 0;
            while ((index = haystack.IndexOf(needle, index, System.StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }

            return count;
        }

        // Keep culture-sensitive starts and leading placeholders in every bucket.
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
            return TryMatch(text, path, out _);
        }

        private bool TryMatch(string text, string path, out string[] values)
        {
            values = null;
            if (PathMatcher != null && !PathMatcher(path)) return false;
            if (TextMatcher != null && !TextMatcher(text)) return false;
            if (Mode == TranslationMode.CustomHandler) return CustomHandler != null;
            values = TryExtractFsmValues(text);
            return values != null;
        }

        public string TryTranslate(string text, string path, TranslationDictionary translations)
        {
            if (!TryMatch(text, path, out var values)) return null;
            if (Mode == TranslationMode.CustomHandler)
            {
                var handled = CustomHandler(text, path, translations);
                return handled.Success ? handled.Result : null;
            }

            string result = TranslatedTemplate;
            for (int i = 0; i < values.Length; i++)
            {
                string value = values[i];
                if (Mode == TranslationMode.FsmPatternWithTranslation && translations != null
                    && translations.TryGetByNormalizedKey(LocalizationUtils.FormatUpperKey(value), out string translated))
                    value = translated;

                result = result.Replace("{" + i + "}", value);
            }
            return result;
        }

        private string[] TryExtractFsmValues(string input)
        {
            if (originalParts == null || originalParts.Length == 0)
                return null;

            // originalParts holds the static text before {0}, between every
            // placeholder, and after the final one. Extract one value for every
            // separator, even if that value is empty: dynamic HUD strings can have
            // optional segments (for example, reputation stars between "mk" and a
            // newline). Omitting an empty segment shifts all later placeholders.
            string firstPart = originalParts[0];
            // A leading placeholder is a candidate for every initial. Reject a
            // mismatched suffix before allocating a capture array for each miss.
            if (originalParts.Length == 2 && firstPart.Length == 0)
            {
                string suffix = originalParts[1];
                if (!input.EndsWith(suffix)) return null;
                return new[] { input.Substring(0, input.Length - suffix.Length) };
            }

            if (!input.StartsWith(firstPart))
                return null;

            string[] values = new string[originalParts.Length - 1];
            string remaining = input.Substring(firstPart.Length);

            for (int i = 1; i < originalParts.Length; i++)
            {
                string part = originalParts[i];

                if (i == originalParts.Length - 1)
                {
                    if (!remaining.EndsWith(part))
                        return null;
                    values[i - 1] = remaining.Substring(0, remaining.Length - part.Length);
                }
                else
                {
                    int idx = remaining.IndexOf(part);
                    if (idx < 0)
                        return null;
                    values[i - 1] = remaining.Substring(0, idx);
                    remaining = remaining.Substring(idx + part.Length);
                }
            }

            return values;
        }
    }
}
