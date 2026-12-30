using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace MWC_Localization_Core
{
    /// <summary>
    /// Loads and manages localization configuration from config.txt
    /// Supports language metadata, font mappings, and text adjustment rules.
    /// </summary>
    public class LocalizationConfig
    {
        /// <summary>
        /// Path prefixes that always get the localized font applied, regardless of whether
        /// the displayed text is in the translation dictionary. Used for teletext, computer
        /// POS, TV graphics, etc., where the original text stays in-game but the font must
        /// be swapped so non-ASCII glyphs render correctly.
        /// </summary>
        public static readonly string[] ForcedFontPathPrefixes = new string[]
        {
            // Computer
            "COMPUTER/SYSTEM/POS",
            // GUI
            "GUI/Indicators/Partname",
            "GUI/Indicators/Interaction",
            "GUI/Indicators/RallyCountdown",
            "GUI/Indicators/Gear",
            "GUI/Indicators/Subtitles",
            "GUI/Indicators/TaxiGUI",
            // Sheets
            "Sheets/RallyRegistration/Functions/Class",
            "Sheets/ServicePayment",
            "Sheets/TrafficTicket",
            "Sheets/UnemployPaper",
            "Sheets/YellowPagesMagazine",
            // TV / Teletext
            "Systems/TV/TVGraphics/CHAT",
            "Systems/TV/TVGraphics/GFXTanaanWeek/Text",
            "Systems/TV/TVGraphics/GFXTanaanSat1/Text",
            "Systems/TV/TVGraphics/GFXTanaanSat2/Text",
            "Systems/TV/TVGraphics/GFXTanaanSun1/Text",
            "Systems/TV/TVGraphics/GFXTanaanSun2/Text",
            "Systems/TV/Teletext/VKTekstiTV/PAGES",
            "Systems/TV/Teletext/VKTekstiTV/HEADER",
        };

        public static bool IsForcedFontPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            for (int i = 0; i < ForcedFontPathPrefixes.Length; i++)
            {
                if (path.StartsWith(ForcedFontPathPrefixes[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public string LanguageName { get; private set; } = "Unknown";
        public string LanguageCode { get; private set; } = "en-US";
        public Dictionary<string, string> FontMappings { get; private set; } = new Dictionary<string, string>();
        public List<TextAdjustment> TextAdjustments { get; private set; } = new List<TextAdjustment>();
        public List<TextAdjustment> GameObjectAdjustments { get; private set; } = new List<TextAdjustment>();
        private Dictionary<string, int> fontLines = new Dictionary<string, int>();
        private static readonly string[] AdjustmentFields = { "X", "Y", "Z", "FontSize", "LineSpacing", "WidthScale" };

        private enum Section { Metadata, Fonts, Adjustments, Unknown }

        internal int FontLine(string fontName)
        {
            return fontLines.TryGetValue(fontName, out int line) ? line : 0;
        }

        // Keep the instance held by the translator and surfaces. The caller restores
        // adjustments before transferring ownership of the validated F8 data.
        internal void ReplaceWith(LocalizationConfig loaded)
        {
            LanguageName = loaded.LanguageName;
            LanguageCode = loaded.LanguageCode;
            FontMappings = loaded.FontMappings;
            fontLines = loaded.fontLines;
            TextAdjustments = loaded.TextAdjustments;
            GameObjectAdjustments = loaded.GameObjectAdjustments;
        }

        /// <summary>
        /// Keep valid entries for initial startup. A false return prevents an F8
        /// candidate with read or syntax errors from replacing a working configuration.
        /// </summary>
        public bool LoadConfig(string configPath)
        {
            FontMappings.Clear();
            fontLines.Clear();
            TextAdjustments.Clear();
            GameObjectAdjustments.Clear();
            LanguageName = "Unknown";
            LanguageCode = "en-US";

            int errors = TranslationDiagnostics.Errors;
            string[] lines = TranslationFileParser.ReadLines(configPath);
            if (lines == null)
            {
                if (TranslationDiagnostics.Errors == errors)
                    TranslationDiagnostics.Error(configPath, 0, "Configuração ausente ou inacessível.");
                return false;
            }

            var metadataLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var adjustmentLines = new Dictionary<string, int>();
            Section section = Section.Metadata;
            for (int i = 0; i < lines.Length; i++)
            {
                int number = i + 1;
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#' || line.StartsWith("//", StringComparison.Ordinal))
                    continue;

                if (line[0] == '[')
                {
                    if (line.Equals("[FONTS]", StringComparison.OrdinalIgnoreCase))
                        section = Section.Fonts;
                    else if (line.Equals("[POSITION_ADJUSTMENTS]", StringComparison.OrdinalIgnoreCase))
                        section = Section.Adjustments;
                    else
                    {
                        TranslationDiagnostics.Error(configPath, number, $"Seção desconhecida '{line}'.");
                        section = Section.Unknown;
                    }
                    continue;
                }
                if (section == Section.Unknown) continue;

                int separator = line.IndexOf('=');
                if (separator <= 0 || separator == line.Length - 1)
                {
                    TranslationDiagnostics.Error(configPath, number, "Esperado um nome e um valor separados por '='.");
                    continue;
                }

                string key = line.Substring(0, separator).TrimEnd();
                string value = line.Substring(separator + 1).TrimStart();
                if (section == Section.Adjustments)
                {
                    if (!TryParseAdjustment(configPath, number, key, value, out var adjustment)) continue;
                    if (adjustmentLines.TryGetValue(key, out int first))
                    {
                        TranslationDiagnostics.Warn(configPath, number, $"Ajuste repetido. Mantida a regra da linha {first}.");
                        continue;
                    }
                    adjustmentLines.Add(key, number);
                    if (adjustment.TargetsGameObject)
                        GameObjectAdjustments.Add(adjustment);
                    else
                        TextAdjustments.Add(adjustment);
                    continue;
                }

                if (section == Section.Fonts)
                    FontMappings[key] = value;
                else if (key.Equals("LANGUAGE_NAME", StringComparison.OrdinalIgnoreCase))
                    LanguageName = value;
                else if (key.Equals("LANGUAGE_CODE", StringComparison.OrdinalIgnoreCase))
                    LanguageCode = value;
                else
                {
                    TranslationDiagnostics.Warn(configPath, number, $"Campo desconhecido '{key}' ignorado.");
                    continue;
                }

                var previousLines = section == Section.Fonts ? fontLines : metadataLines;
                if (previousLines.TryGetValue(key, out int previous))
                    TranslationDiagnostics.Warn(configPath, number, $"'{key}' substitui a definição da linha {previous}.");
                previousLines[key] = number;
            }

            if (TranslationDiagnostics.Errors == errors && metadataLines.Count == 0
                && FontMappings.Count == 0 && adjustmentLines.Count == 0)
            {
                TranslationDiagnostics.Error(configPath, 0, "Configuração vazia ou sem entradas válidas.");
                return false;
            }

            CoreConsole.Print($"[LocalizationConfig] Configuração carregada: {LanguageName} ({LanguageCode})");
            CoreConsole.Print($"[LocalizationConfig] Mapeamentos de fonte: {FontMappings.Count}");
            CoreConsole.Print($"[LocalizationConfig] Ajustes de posição: {TextAdjustments.Count} TextMesh, {GameObjectAdjustments.Count} GameObject");
            return TranslationDiagnostics.Errors == errors;
        }

        private static bool TryParseAdjustment(string path, int line, string conditions, string value,
            out TextAdjustment adjustment)
        {
            adjustment = null;
            string[] parts = value.Split(',');
            if (parts.Length < 3 || parts.Length > AdjustmentFields.Length)
            {
                TranslationDiagnostics.Error(path, line, "Esperado X,Y,Z[,FontSize,LineSpacing,WidthScale]. Use ponto decimal.");
                return false;
            }

            // Commas separate fields in every locale. Never accept them or dots as thousands separators.
            var numbers = new float?[AdjustmentFields.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string token = parts[i].Trim();
                if (token.Length == 0 && i >= 3) continue;
                if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float number)
                    || float.IsNaN(number) || float.IsInfinity(number))
                {
                    TranslationDiagnostics.Error(path, line, $"Valor inválido para {AdjustmentFields[i]} '{token}'. Use ponto decimal.");
                    return false;
                }
                numbers[i] = number;
            }

            var offset = new Vector3(numbers[0].Value, numbers[1].Value, numbers[2].Value);
            adjustment = new TextAdjustment(conditions, offset, numbers[3], numbers[4], numbers[5]);
            if (adjustment.Conditions.Count == 0)
            {
                TranslationDiagnostics.Error(path, line, $"Condição de ajuste inválida em '{conditions}'. Regra inteira ignorada.");
                return false;
            }
            if (adjustment.TargetsGameObject && (numbers[3].HasValue || numbers[4].HasValue || numbers[5].HasValue))
                TranslationDiagnostics.Warn(path, line, "GameObjectEquals aplica apenas os deslocamentos X,Y,Z.");
            return true;
        }

        /// <summary>
        /// Apply position adjustment to TextMesh based on path matching
        /// </summary>
        /// <returns>True if adjustment was applied, false if no match or already adjusted</returns>
        public bool ApplyTextAdjustment(TextMesh textMesh, string path)
        {
            if (textMesh == null || string.IsNullOrEmpty(path))
                return false;

            TextAdjustment match = null;
            foreach (TextAdjustment adjustment in TextAdjustments)
            {
                if (!adjustment.Matches(path)) continue;
                match = adjustment;
                break;
            }

            if (path.Contains("GUI/Indicators/Subtitles"))
            {
                textMesh.alignment = TextAlignment.Center;
                textMesh.anchor = TextAnchor.LowerCenter;
                // Do not reset the baseline over a configured Y offset on repeated passes.
                if (!path.Contains("/Shadow") && (match == null || !match.IsApplied(textMesh)))
                {
                    var transform = textMesh.transform;
                    var position = transform.localPosition;
                    position.y = -1.0f;
                    transform.localPosition = position;
                }
            }
            return match != null && match.ApplyAdjustment(textMesh);
        }

        /// <summary>
        /// Find each GameObjectEquals adjustment's target and apply its offset.
        /// Call after TranslateScene / InitialPass on each scene load and F8 reload.
        /// </summary>
        public void ApplyGameObjectAdjustments()
        {
            for (int i = 0; i < GameObjectAdjustments.Count; i++)
            {
                TextAdjustment adj = GameObjectAdjustments[i];
                for (int j = 0; j < adj.Conditions.Count; j++)
                {
                    PathCondition cond = adj.Conditions[j];
                    if (cond.Type != ConditionType.GameObjectEquals || cond.Negate)
                        continue;

                    if (!adj.Matches(cond.Value)) continue;
                    GameObject go = LocalizationUtils.FindGameObjectIncludingInactive(cond.Value);
                    if (go == null)
                    {
                        CoreConsole.Print($"[LocalizationConfig] GameObjectEquals: '{cond.Value}' não está presente nesta cena, pulando");
                        continue;
                    }

                    adj.ApplyToGameObject(go);
                    break; // one lookup per rule is sufficient
                }
            }
        }

        /// <summary>
        /// Clear all position adjustment caches.
        /// Useful for F8 reload functionality to reapply adjustments.
        /// </summary>
        public void ClearTextAdjustmentCaches()
        {
            foreach (TextAdjustment adjustment in TextAdjustments)
                adjustment.ClearCache();

            foreach (TextAdjustment adjustment in GameObjectAdjustments)
                adjustment.ClearCache();
        }
    }
}
