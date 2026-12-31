using System.Collections.Generic;
using UnityEngine;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Handles TextMesh translation, mapped font application, and position adjustments.
    /// </summary>
    public class TextMeshTranslator
    {
        private readonly TranslationDictionary translations;
        private readonly Dictionary<string, Font> customFonts;
        private readonly LocalizationConfig config;

        // The game can rewrite labels between the early pass, PostLoad and F8.
        // Only reuse a source while the label still holds our last output.
        private struct AppliedText
        {
            public string Source, Output, Path;
            public int Revision;
        }

        private struct AppliedFont
        {
            public Font Source, Output;
            public int OriginalSize;
            public FontStyle OriginalStyle;
            public MeshRenderer Renderer;
            public Texture OriginalAtlas, AppliedAtlas;
        }

        private readonly Dictionary<TextMesh, AppliedText> appliedTexts = new Dictionary<TextMesh, AppliedText>();
        private readonly Dictionary<TextMesh, AppliedFont> appliedFonts = new Dictionary<TextMesh, AppliedFont>();
        private readonly HashSet<Font> mappedAssets = new HashSet<Font>();

        private static readonly string[] ExcludedPath = new string[]
        {
            "GUI/HUD/FPS"
        };

        public TextMeshTranslator(
            TranslationDictionary translations,
            Dictionary<string, Font> customFonts,
            LocalizationConfig config
        )
        {
            this.translations = translations;
            this.customFonts = customFonts;
            this.config = config;

            RebuildFontLookup();
        }

        internal void RebuildFontLookup()
        {
            mappedAssets.Clear();
            if (customFonts != null) mappedAssets.UnionWith(customFonts.Values);
        }

        /// <summary>
        /// Translate a TextMesh, or otherwise handle it, and apply mapped font adjustments.
        /// </summary>
        /// <returns>True if the text was translated, already localized, or handled by a specialized path.</returns>
        public bool TranslateAndApplyFont(TextMesh textMesh, string path)
        {
            return ApplySceneText(textMesh, path, translate: true, reapplyFonts: false, out _);
        }

        internal bool ApplySceneText(TextMesh textMesh, string path, bool translate, bool reapplyFonts, out bool fontOnly)
        {
            fontOnly = false;
            if (textMesh == null || IsExcluded(path)) return false;
            string text = textMesh.text;
            if (translate && ApplyTranslation(textMesh, path, text, false, includePatterns: true))
                return true;

            // Empty dynamic labels need their font before the first PlayMaker write.
            if (!(reapplyFonts && (!string.IsNullOrEmpty(text) || appliedFonts.ContainsKey(textMesh)))
                && !LocalizationConfig.IsForcedFontPath(path))
                return false;
            ApplyFontAndAdjustments(textMesh, path);
            fontOnly = true;
            return true;
        }

        private static bool IsExcluded(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (string excluded in ExcludedPath)
                if (path.StartsWith(excluded, System.StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// Apply a mapped custom font and its matching position adjustment to a TextMesh.
        /// </summary>
        public void ApplyCustomFont(TextMesh textMesh, string path)
        {
            if (textMesh != null && !IsExcluded(path))
                ApplyFontAndAdjustments(textMesh, path);
        }

        private void ApplyFontAndAdjustments(TextMesh textMesh, string path)
        {
            Font current = textMesh.font;
            bool tracked = appliedFonts.TryGetValue(textMesh, out var previous);
            bool owned = tracked && previous.Output == current;
            Font source = owned ? previous.Source : current;
            Font mapped = GetCustomFont(source);
            if (mapped == null && !owned)
            {
                if (tracked) appliedFonts.Remove(textMesh);
            }
            else
            {
                // Retain the original mapping key even when multiple game fonts use one asset.
                Font target = mapped != null ? mapped : source;
                var next = new AppliedFont
                {
                    Source = source,
                    Output = target,
                    OriginalSize = owned ? previous.OriginalSize : textMesh.fontSize,
                    OriginalStyle = owned ? previous.OriginalStyle : textMesh.fontStyle,
                    Renderer = textMesh.GetComponent<MeshRenderer>()
                };
                if (current != target)
                {
                    // Unity 5 rejects size/style overrides on a bitmap font. Keep
                    // the original settings so removing the mapping is reversible.
                    if (mapped != null && !mapped.dynamic)
                    {
                        // Detach the old bitmap while clearing two incompatible overrides.
                        if (textMesh.fontSize != 0 && textMesh.fontStyle != FontStyle.Normal)
                            textMesh.font = null;
                        if (textMesh.fontSize != 0) textMesh.fontSize = 0;
                        if (textMesh.fontStyle != FontStyle.Normal) textMesh.fontStyle = FontStyle.Normal;
                    }
                    textMesh.font = target;
                    if (owned && (mapped == null || mapped.dynamic))
                    {
                        if (textMesh.fontSize != next.OriginalSize) textMesh.fontSize = next.OriginalSize;
                        if (textMesh.fontStyle != next.OriginalStyle) textMesh.fontStyle = next.OriginalStyle;
                    }
                }
                ApplyAtlas(ref next, mapped, owned ? previous : default);
                if (source != target || next.AppliedAtlas != next.OriginalAtlas)
                    appliedFonts[textMesh] = next;
                else if (tracked)
                    appliedFonts.Remove(textMesh);
            }

            config.ApplyTextAdjustment(textMesh, path);
        }

        private static void ApplyAtlas(ref AppliedFont next, Font mapped, AppliedFont previous)
        {
            if (next.Renderer == null) return;
            Material shared = next.Renderer.sharedMaterial;
            if (shared == null) return;

            Texture active = shared.mainTexture;
            bool owned = previous.Renderer == next.Renderer && previous.AppliedAtlas == active;
            next.OriginalAtlas = owned ? previous.OriginalAtlas : active;
            Material material = mapped != null ? mapped.material : null;
            Texture atlas = material != null ? material.mainTexture : null;
            next.AppliedAtlas = atlas != null ? atlas : next.OriginalAtlas;
            // Reading renderer.material can clone it. Only request it for a changed atlas.
            if (next.AppliedAtlas == active) return;
            Material instance = next.Renderer.material;
            if (instance != null) instance.mainTexture = next.AppliedAtlas;
        }

        /// <summary>
        /// Apply standard translation to TextMesh
        /// </summary>
        /// <param name="forceUpdate">Apply the translation even when the current text already equals the localized value.</param>
        public bool ApplyTranslation(TextMesh textMesh, string path, bool forceUpdate = false)
        {
            if (textMesh == null || IsExcluded(path)) return false;
            return ApplyTranslation(textMesh, path, textMesh.text, forceUpdate, includePatterns: false);
        }

        private bool ApplyTranslation(TextMesh textMesh, string path, string currentText, bool forceUpdate, bool includePatterns)
        {
            string source = currentText;
            if (appliedTexts.TryGetValue(textMesh, out var previous))
            {
                if (currentText == previous.Output)
                {
                    source = previous.Source;
                    if (!forceUpdate && previous.Revision == translations.Revision && previous.Path == path)
                    {
                        ApplyFontAndAdjustments(textMesh, path);
                        return true;
                    }
                }
                else
                    appliedTexts.Remove(textMesh);
            }
            if (string.IsNullOrEmpty(source)) return false;

            if (!translations.TryGetExact(source, out string translation))
            {
                // Match the full message before a line such as "201 MK" can
                // consume just part of a multi-line prompt.
                if (includePatterns) translation = translations.TryMatchPattern(source, path);
                if (translation == null && source.IndexOf('\n') >= 0)
                {
                    string byLine = TranslateTextByLines(source);
                    if (byLine != source) translation = byLine;
                }
                if (translation == null)
                {
                    if (currentText == source) return false;
                    translation = source; // A mapping disappeared during F8.
                }
            }

            ApplyFontAndAdjustments(textMesh, path);
            if (forceUpdate || currentText != translation) textMesh.text = translation;
            if (source != translation)
                appliedTexts[textMesh] = new AppliedText
                {
                    Source = source, Output = translation, Path = path, Revision = translations.Revision
                };
            else if (source != currentText)
                appliedTexts.Remove(textMesh);
            return true;
        }

        private string TranslateTextByLines(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            string[] lines = text.Split('\n');
            bool changed = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string translatedLine = TranslateLinePreservingPrefix(lines[i]);
                if (translatedLine != lines[i])
                {
                    lines[i] = translatedLine;
                    changed = true;
                }
            }

            if (!changed)
                return text;

            return string.Join("\n", lines);
        }

        private string TranslateLinePreservingPrefix(string line)
        {
            if (string.IsNullOrEmpty(line))
                return line;

            string lineNoCr = line.Replace("\r", string.Empty);
            string translated;
            if (translations.TryGetExact(lineNoCr, out translated))
                return translated;

            int textStart = FindTextStartAfterNumericPrefix(lineNoCr);
            if (textStart <= 0 || textStart >= lineNoCr.Length)
                return line;

            string suffix = lineNoCr.Substring(textStart);
            if (!translations.TryGetExact(suffix, out translated))
                return line;

            return lineNoCr.Substring(0, textStart) + translated;
        }

        private int FindTextStartAfterNumericPrefix(string line)
        {
            int i = 0;
            while (i < line.Length && (char.IsDigit(line[i]) || line[i] == '.' || line[i] == ':' || line[i] == ',' || char.IsWhiteSpace(line[i])))
                i++;

            return i;
        }

        private Font GetCustomFont(Font source)
        {
            if (source == null || customFonts == null) return null;
            if (customFonts.TryGetValue(source.name, out var font)) return font;

            // A cloned mesh may already use the bundle asset. An original game
            // font with the same name must still be restorable independently.
            return mappedAssets.Contains(source) ? source : null;
        }

        /// <summary>
        /// Apply custom font without translating text (for teletext display)
        /// </summary>
        public bool ApplyFontOnly(TextMesh textMesh, string path)
        {
            if (textMesh == null || IsExcluded(path)) return false;
            Font before = textMesh.font;
            ApplyFontAndAdjustments(textMesh, path);
            return before != textMesh.font;
        }
        
        /// <summary>
        /// Load FSM patterns from translation file (delegates to TranslationDictionary).
        /// </summary>
        public void LoadFsmPatterns(string filePath)
        {
            translations.LoadPatternsFromFile(filePath);
        }

        /// <summary>
        /// Reset the loaded pattern registry for a clean reload.
        /// </summary>
        public void ResetPatterns()
        {
            translations.ResetPatterns();
        }

        /// <summary>
        /// Retain sources on F8 so the new dictionary can retranslate existing labels.
        /// </summary>
        internal void PrepareForReload()
        {
            PruneDestroyed(appliedTexts);
            PruneDestroyed(appliedFonts);
        }

        private static void PruneDestroyed<T>(Dictionary<TextMesh, T> cache)
        {
            List<TextMesh> stale = null;
            foreach (TextMesh mesh in cache.Keys)
            {
                if (mesh != null) continue;
                if (stale == null) stale = new List<TextMesh>();
                stale.Add(mesh);
            }
            if (stale != null)
                foreach (TextMesh mesh in stale) cache.Remove(mesh);
        }

        /// <summary>
        /// Discard source text and font ownership on scene changes.
        /// </summary>
        public void ClearRuntimeCaches()
        {
            appliedTexts.Clear();
            appliedFonts.Clear();
        }
    }
}
