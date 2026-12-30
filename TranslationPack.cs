using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MWC_Localization_Core
{
    // Load into independent objects before touching the ones referenced by injected actions.
    internal sealed class TranslationPack
    {
        private static readonly string[] MainFiles = { "translate_msc.txt", "translate.txt", "translate_mod.txt" };
        private static readonly string[] MagazineScopePathPrefixes =
        {
            "CARPARTS/PARTSYSTEM/PostSystem/", "Sheets/YellowPagesMagazine/"
        };

        internal readonly LocalizationConfig Config = new LocalizationConfig();
        internal readonly TranslationDictionary Translations = new TranslationDictionary();
        internal readonly Dictionary<string, string> Teletext = new Dictionary<string, string>();
        internal readonly HashSet<string> LoadedFiles = new HashSet<string>();
        internal SubtitleData Subtitles;
        internal int Errors { get; private set; }
        internal int Warnings { get; private set; }
        internal string FirstError { get; private set; }

        internal static TranslationPack Load(string folder, HashSet<string> previousFiles, bool loadAudio,
            Action<LocalizationConfig> loadFonts = null)
        {
            TranslationDiagnostics.Begin();
            var pack = new TranslationPack();
            try
            {
                pack.Config.LoadConfig(Path.Combine(folder, "config.txt"));
                loadFonts?.Invoke(pack.Config);
                foreach (string name in MainFiles)
                {
                    string path = Path.Combine(folder, name);
                    var lines = Read(path, previousFiles, name == "translate.txt");
                    if (lines == null) continue;
                    var entries = TranslationFileParser.ParseKeyValueLines(lines, true, true, path);
                    if (entries.Count == 0) TranslationDiagnostics.Error(path, 0, "Arquivo sem traduções.");
                    else pack.LoadedFiles.Add(name);
                    // The main pack overrides MSC. Mods can add keys and more
                    // specific patterns, but must keep the game's translations.
                    bool overwriteExisting = name != "translate_mod.txt";
                    pack.Translations.AddAll(entries, overwriteExisting);
                    pack.Translations.LoadPatterns(path, lines, overwriteExisting);
                    CoreConsole.Print($"[MWC_Localization_Core] Carregou {entries.Count} traduções de {name} ({pack.Translations.Count} no total)");
                }

                string magazine = Path.Combine(folder, "translate_magazine.txt");
                var magazineLines = Read(magazine, previousFiles);
                var keywords = TranslationFileParser.ParseKeyValueLines(magazineLines, true, true, magazine);
                if (magazineLines != null && keywords.Count == 0)
                    TranslationDiagnostics.Error(magazine, 0, "Arquivo sem palavras-chave.");
                if (keywords.Count > 0) pack.LoadedFiles.Add(Path.GetFileName(magazine));
                if (!keywords.TryGetValue("PHONE", out string phone) || string.IsNullOrEmpty(phone)) phone = "PHONE";
                pack.Translations.AddScoped("magazine", MagazineScopePathPrefixes, keywords);
                pack.Translations.AddScopedEntry("magazine", "h.", string.Empty);
                pack.Translations.AddScopedEntry("magazine", ",- puh.", " MK, " + phone + " -");
                if (magazineLines != null)
                    CoreConsole.Print($"[MWC_Localization_Core] Carregou {keywords.Count} traduções de revista de translate_magazine.txt (com escopo)");

                string teletext = Path.Combine(folder, "translate_teletext.txt");
                var pages = Read(teletext, previousFiles);
                if (pages != null)
                {
                    TranslationFileParser.ParseCategoryLines(pages, out var categories, teletext);
                    foreach (var category in categories.Values)
                        foreach (var entry in category)
                            pack.Teletext[entry.Key] = entry.Value;
                    if (pack.Teletext.Count == 0) TranslationDiagnostics.Error(teletext, 0, "Teletexto vazio.");
                    else pack.LoadedFiles.Add(Path.GetFileName(teletext));
                    pack.Translations.LoadPatterns(teletext, pages);
                }

                if (loadAudio)
                {
                    string path = Path.Combine(folder, SubtitleData.FileName);
                    var lines = Read(path, previousFiles);
                    pack.Subtitles = SubtitleData.Parse(path, lines);
                    if (pack.Subtitles.HasData) pack.LoadedFiles.Add(SubtitleData.FileName);
                }
            }
            catch (Exception ex)
            {
                TranslationDiagnostics.Error(folder, 0, "Falha ao preparar traduções. " + ex.Message);
            }
            pack.Errors = TranslationDiagnostics.Errors;
            pack.Warnings = TranslationDiagnostics.Warnings;
            pack.FirstError = TranslationDiagnostics.FirstError;
            return pack;
        }

        private static string[] Read(string path, HashSet<string> previousFiles, bool required = false)
        {
            string name = Path.GetFileName(path);
            int errors = TranslationDiagnostics.Errors;
            var lines = TranslationFileParser.ReadLines(path);
            if (lines == null && TranslationDiagnostics.Errors == errors
                && (required || (previousFiles != null && previousFiles.Contains(name))))
                TranslationDiagnostics.Error(path, 0, "Arquivo ausente ou inacessível.");
            return lines;
        }
    }

    internal sealed class SubtitleSegment
    {
        internal float Timestamp;
        internal float Duration;
        internal string Text;
    }

    internal sealed class SubtitleData
    {
        internal const string FileName = "expanded_subtitles.txt";
        private static readonly char[] Separator = { '|' };
        internal readonly Dictionary<string, List<SubtitleSegment>> Clips =
            new Dictionary<string, List<SubtitleSegment>>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, List<SubtitleSegment>> Objects =
            new Dictionary<string, List<SubtitleSegment>>(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> OverheadClips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> OverheadObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal bool HasData => Clips.Count != 0 || Objects.Count != 0;

        internal static SubtitleData Parse(string path, string[] lines)
        {
            var data = new SubtitleData();
            if (lines == null) return data;
            int count = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimStart();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)
                    || line.StartsWith("//", StringComparison.Ordinal)) continue;
                bool overhead = line.StartsWith("OVERHEAD|", StringComparison.Ordinal);
                string[] fields = line.Split(Separator, overhead ? 3 : 5);
                if (fields.Length != (overhead ? 3 : 5))
                {
                    TranslationDiagnostics.Error(path, i + 1, "Quantidade de campos inválida na legenda.");
                    continue;
                }
                string type = fields[overhead ? 1 : 0].Trim();
                string target = fields[overhead ? 2 : 1].Trim();
                if ((type != "CLIP" && type != "OBJECT") || target.Length == 0)
                {
                    TranslationDiagnostics.Error(path, i + 1, "Tipo ou nome de legenda inválido.");
                    continue;
                }
                if (overhead)
                {
                    (type == "CLIP" ? data.OverheadClips : data.OverheadObjects).Add(target);
                    continue;
                }
                if (!ReadTime(fields[2], out float timestamp) || !ReadTime(fields[3], out float duration)
                    || fields[4].Trim().Length == 0)
                {
                    TranslationDiagnostics.Error(path, i + 1, "Tempo, duração ou texto inválido na legenda.");
                    continue;
                }
                var destination = type == "CLIP" ? data.Clips : data.Objects;
                if (!destination.TryGetValue(target, out var script))
                    destination[target] = script = new List<SubtitleSegment>();
                script.Add(new SubtitleSegment { Timestamp = timestamp, Duration = duration, Text = fields[4] });
                count++;
            }
            if (count == 0) TranslationDiagnostics.Error(path, 0, "Arquivo sem legendas.");
            foreach (var script in data.Clips.Values) script.Sort(CompareTime);
            foreach (var script in data.Objects.Values) script.Sort(CompareTime);
            if (count > 0)
                CoreConsole.Print($"[ExpandedAudioSubtitleSurface] Carregou {data.Clips.Count + data.Objects.Count} roteiros de áudio e {count} trechos");
            return data;
        }

        private static int CompareTime(SubtitleSegment a, SubtitleSegment b) => a.Timestamp.CompareTo(b.Timestamp);

        private static bool ReadTime(string input, out float time)
        {
            return float.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out time)
                && time >= 0f && !float.IsInfinity(time);
        }
    }
}
