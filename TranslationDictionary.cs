using System;
using System.Collections.Generic;
using System.IO;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Translation lookup with normalized keys, a bounded recent-lookups cache,
    /// and a folded-in placeholder pattern engine.
    /// </summary>
    public sealed class TranslationDictionary
    {
        private readonly Dictionary<string, string> entries = new Dictionary<string, string>();

        // Bounded recent-lookups cache keyed on raw source. Absorbs the per-frame
        // repeated lookups from HUD monitors etc. Stores nulls so misses also short-circuit.
        private readonly Dictionary<string, string> recentLookups = new Dictionary<string, string>(128);
        private const int MaxRecentLookups = 128;

        private readonly List<TranslationPattern> patterns = new List<TranslationPattern>();
        private readonly Dictionary<char, List<TranslationPattern>> patternsByInitial =
            new Dictionary<char, List<TranslationPattern>>();
        private readonly Dictionary<string, string> buildStringPieces = new Dictionary<string, string>();

        // Injected HUD actions survive F8 and cache both matches and misses.
        internal int Revision { get; private set; }

        private void InvalidateLookups()
        {
            recentLookups.Clear();
            Revision++;
        }

        // HUD actions and Harmony hooks retain the live dictionary across F8.
        // Copy only validated data, excluding transient caches.
        internal void ReplaceWith(TranslationDictionary staged)
        {
            if (staged == null) throw new ArgumentNullException("staged");
            if (ReferenceEquals(this, staged)) return;
            entries.Clear();
            foreach (var pair in staged.entries) entries.Add(pair.Key, pair.Value);
            patterns.Clear();
            patterns.AddRange(staged.patterns);
            patternsByInitial.Clear();
            buildStringPieces.Clear();
            foreach (var pair in staged.buildStringPieces) buildStringPieces.Add(pair.Key, pair.Value);
            InvalidateLookups();
        }

        public int Count { get { return entries.Count; } }
        public int PatternCount { get { return patterns.Count; } }

        public IEnumerable<KeyValuePair<string, string>> NormalizedEntries { get { return entries; } }

        /// <summary>Add an entry, normalizing the key. Use for one-off additions.</summary>
        public void Add(string rawKey, string value)
        {
            if (string.IsNullOrEmpty(rawKey)) return;
            entries[LocalizationUtils.FormatUpperKey(rawKey)] = value;
            InvalidateLookups();
        }

        /// <summary>Bulk-import entries whose keys have already been normalized (e.g., from TranslationFileParser).</summary>
        public void AddAll(Dictionary<string, string> normalizedEntries)
        {
            AddAll(normalizedEntries, true);
        }

        internal void AddAll(Dictionary<string, string> normalizedEntries, bool overwriteExisting)
        {
            if (normalizedEntries == null) return;
            foreach (KeyValuePair<string, string> pair in normalizedEntries)
                if (overwriteExisting || !entries.ContainsKey(pair.Key))
                    entries[pair.Key] = pair.Value;
            InvalidateLookups();
        }

        public void Clear()
        {
            entries.Clear();
            buildStringPieces.Clear();
            InvalidateLookups();
        }

        public void ResetPatterns()
        {
            patterns.Clear();
            patternsByInitial.Clear();
            buildStringPieces.Clear();
            InvalidateLookups();
        }

        /// <summary>
        /// Dictionary-only lookup with a bounded cache and an already-normalized fast path.
        /// Most callers want this; combine with TryMatchPattern for pattern fallback.
        /// </summary>
        public bool TryGetExact(string source, out string result)
        {
            result = null;
            if (string.IsNullOrEmpty(source))
                return false;

            string cached;
            if (recentLookups.TryGetValue(source, out cached))
            {
                result = cached;
                return cached != null;
            }

            string key = IsAlreadyNormalized(source) ? source : LocalizationUtils.FormatUpperKey(source);
            if (entries.TryGetValue(key, out result))
            {
                Remember(source, result);
                return true;
            }

            Remember(source, null);
            result = null;
            return false;
        }

        /// <summary>
        /// Direct access to the normalized-key dictionary. Used by TranslationPattern's
        /// inner-parameter translation; do not call from hot paths without normalizing first.
        /// </summary>
        public bool TryGetByNormalizedKey(string normalizedKey, out string value)
        {
            if (string.IsNullOrEmpty(normalizedKey))
            {
                value = null;
                return false;
            }
            return entries.TryGetValue(normalizedKey, out value);
        }

        public bool TryGetPatternPieceTranslation(string sourceLeft, string sourceRight, out string translationLeft, out string translationRight)
        {
            translationLeft = null;
            translationRight = null;

            if (string.IsNullOrEmpty(sourceLeft) || string.IsNullOrEmpty(sourceRight))
                return false;

            for (int i = 0; i < patterns.Count; i++)
            {
                if (patterns[i].TryGetSingleSlotPieceTranslation(sourceLeft, sourceRight, out translationLeft, out translationRight))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Pattern-only lookup. Returns null on miss.
        /// </summary>
        public string TryMatchPattern(string source, string path)
        {
            if (string.IsNullOrEmpty(source) || patterns.Count == 0)
                return null;

            string upperText = source.ToUpperInvariant();
            var candidates = GetCandidates(upperText[0]);
            for (int i = 0; i < candidates.Count; i++)
            {
                TranslationPattern pattern = candidates[i];
                string result = pattern.TryTranslate(
                    pattern.Mode == TranslationMode.CustomHandler ? source : upperText, path, this);
                if (result != null)
                    return result;
            }

            return null;
        }

        private List<TranslationPattern> GetCandidates(char initial)
        {
            // Bound the number of candidate lists even for arbitrary Unicode input.
            if (initial < ' ' || initial > '~') return patterns;
            if (patternsByInitial.TryGetValue(initial, out var candidates)) return candidates;

            candidates = new List<TranslationPattern>();
            foreach (TranslationPattern pattern in patterns)
            {
                char c = pattern.Initial;
                if (c == '\0' || c == initial) candidates.Add(pattern);
            }
            patternsByInitial.Add(initial, candidates);
            return candidates;
        }

        /// <summary>
        /// Dictionary first, then pattern fallback. Convenience for callers that want both.
        /// </summary>
        public bool TryTranslate(string source, string path, out string result)
        {
            if (TryGetExact(source, out result))
                return true;

            result = TryMatchPattern(source, path);
            return result != null;
        }

        public void LoadPatternsFromFile(string filePath)
        {
            LoadPatterns(filePath, TranslationFileParser.ReadLines(filePath));
        }

        internal void LoadPatterns(string filePath, string[] lines, bool overwriteExisting = true)
        {
            if (lines == null) return;
            var loaded = new Dictionary<string, TranslationPattern>();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line) || (line.IndexOf('{') < 0 && line.IndexOf('}') < 0))
                    continue;
                line = line.Trim();
                if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal)
                    || (line[0] == '[' && line[line.Length - 1] == ']'))
                    continue;

                int separator = TranslationFileParser.FindKeyValueSeparator(line);
                if (separator <= 0) continue; // The file parser diagnoses missing separators.
                string source = TranslationFileParser.UnescapeString(line.Substring(0, separator).Trim()).ToUpperInvariant();
                string template = TranslationFileParser.UnescapeString(line.Substring(separator + 1).Trim());

                // Empty translations still validate the source and override lower-priority patterns.
                var pattern = new TranslationPattern(null, TranslationMode.FsmPatternWithTranslation, source, template)
                {
                    LineNumber = i + 1
                };
                if (pattern.ValidationError != null)
                {
                    TranslationDiagnostics.Error(filePath, i + 1, pattern.ValidationError);
                    continue;
                }
                if (pattern.LiteralLength == 0)
                {
                    TranslationDiagnostics.Warn(filePath, i + 1, "Padrão sem texto fixo aceita qualquer entrada.");
                }
                if (loaded.TryGetValue(source, out var previous))
                    TranslationDiagnostics.Warn(filePath, i + 1, $"O padrão da linha {previous.LineNumber} foi substituído.");
                loaded[source] = pattern;
            }

            // Resolve identical templates separately from overlapping ones. For example,
            // a mod's "Rear Axle {0} - {1}" still needs both captures before "Rear Axle {0}".
            if (!overwriteExisting)
                foreach (var existing in patterns) loaded.Remove(existing.OriginalPattern);
            if (loaded.Count == 0) return;
            // Within each file prefer more literal text, then the last declared rule.
            var batch = new List<TranslationPattern>(loaded.Values);
            batch.Sort((a, b) =>
            {
                int length = b.LiteralLength.CompareTo(a.LiteralLength);
                return length != 0 ? length : b.LineNumber.CompareTo(a.LineNumber);
            });
            WarnOverlappingPatterns(filePath, batch);

            if (overwriteExisting) patterns.RemoveAll(p => loaded.ContainsKey(p.OriginalPattern));
            patterns.InsertRange(0, batch);
            patternsByInitial.Clear();
            buildStringPieces.Clear();
            var warned = new HashSet<string>();
            for (int i = patterns.Count - 1; i >= 0; i--)
                DerivePieceEntries(patterns[i], filePath, i < batch.Count ? warned : null);
            Revision++;
            CoreConsole.Print($"[TranslationDictionary] Carregou {batch.Count} padrões de {Path.GetFileName(filePath)}");
        }

        private static void WarnOverlappingPatterns(string filePath, List<TranslationPattern> batch)
        {
            // Check for later, more general rules that would swallow an earlier
            // template under last-line-wins ordering. Matching here allocates no captures.
            for (int i = 1; i < batch.Count; i++)
            {
                var general = batch[i];
                for (int j = 0; j < i; j++)
                {
                    var specific = batch[j];
                    if (general.LineNumber <= specific.LineNumber || general.LiteralLength == specific.LiteralLength
                        || (general.Initial != '\0' && general.Initial != specific.Initial)
                        || !general.Matches(specific.OriginalPattern, null))
                        continue;
                    TranslationDiagnostics.Warn(filePath, general.LineNumber,
                        $"Padrões sobrepostos. A regra mais específica da linha {specific.LineNumber} tem prioridade.");
                    break;
                }
            }
        }

        // Single-slot patterns can supply BuildString literals. Keep them out
        // of exact lookups, particularly short pieces such as "left" and "mm".
        private void DerivePieceEntries(TranslationPattern pattern, string filePath, HashSet<string> warned)
        {
            if (!pattern.HasSingleSlot) return;
            for (int i = 0; i < 2; i++)
            {
                string source = pattern.SourcePiece(i);
                if (source.Length == 0) continue;
                string key = LocalizationUtils.FormatUpperKey(source);
                string piece = pattern.TargetPiece(i);
                if (warned != null)
                {
                    if (entries.TryGetValue(key, out string original) && original != piece && warned.Add(key))
                        TranslationDiagnostics.Warn(filePath, pattern.LineNumber,
                            $"Fragmento '{source}' difere da tradução explícita. Uso restrito ao BuildString.");
                    if (buildStringPieces.TryGetValue(key, out string previous) && previous != piece && warned.Add(key))
                        TranslationDiagnostics.Warn(filePath, pattern.LineNumber,
                            $"Fragmento '{source}' possui traduções diferentes em padrões de BuildString.");
                }
                buildStringPieces[key] = piece;
            }
        }

        // BuildString uses derived fragments, while other actions require an exact entry.
        internal bool TryGetBuildStringPiece(string source, out string piece, out string exact)
        {
            piece = exact = null;
            if (string.IsNullOrEmpty(source)) return false;
            string key = IsAlreadyNormalized(source) ? source : LocalizationUtils.FormatUpperKey(source);
            entries.TryGetValue(key, out exact);
            if (!buildStringPieces.TryGetValue(key, out piece)) piece = exact;
            return piece != null;
        }

        private void Remember(string source, string result)
        {
            if (recentLookups.Count >= MaxRecentLookups)
                recentLookups.Clear();
            recentLookups[source] = result;
        }

        /// <summary>
        /// True when the string has no whitespace and no ASCII lowercase letters and no non-ASCII chars.
        /// In that case FormatUpperKey would return the same string, so we can skip the allocation.
        /// Conservative: any non-ASCII char forces the FormatUpperKey path because char.ToUpperInvariant
        /// may rewrite it (e.g. Finnish lowercase a-umlaut).
        /// </summary>
        private static bool IsAlreadyNormalized(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ' ' || c == '\n' || c == '\r' || c == '\t')
                    return false;
                if (c >= 'a' && c <= 'z')
                    return false;
                if (c >= 128)
                    return false;
            }
            return true;
        }
    }
}
