using System;
using System.Collections.Generic;
using System.IO;

namespace MWC_Localization_Core
{
    /// <summary>
    /// Translation lookup with normalized keys, a bounded recent-lookups cache,
    /// and a folded-in placeholder pattern engine.
    /// </summary>
    public sealed class TranslationDictionary
    {
        private readonly Dictionary<string, string> entries = new Dictionary<string, string>();

        // Keep a single budget across the global and scoped caches. Each uses
        // the raw source directly, avoiding a concatenation on every scoped hit.
        private const int MaxRecentLookups = 128;
        private readonly Dictionary<string, string> recentLookups = new Dictionary<string, string>(MaxRecentLookups);
        private int recentCount;

        private readonly List<TranslationPattern> patterns = new List<TranslationPattern>();
        private readonly Dictionary<char, List<TranslationPattern>> patternsByInitial =
            new Dictionary<char, List<TranslationPattern>>();
        private readonly Dictionary<string, string> buildStringPieces = new Dictionary<string, string>();

        // Path-scoped entry sets. Entries here are visible only when the lookup's
        // path starts with one of the scope's prefixes; otherwise they are invisible
        // even to global lookups. See AddScoped / TryGetExact.
        private sealed class TranslationScope
        {
            public readonly string Id;
            public readonly string[] Prefixes;
            public readonly Dictionary<string, string> Entries;
            public readonly Dictionary<string, string> Recent = new Dictionary<string, string>();

            public TranslationScope(string id, string[] prefixes)
            {
                Id = id;
                Prefixes = prefixes ?? new string[0];
                Entries = new Dictionary<string, string>();
            }
        }

        private readonly List<TranslationScope> scopes = new List<TranslationScope>();
        private readonly Dictionary<string, TranslationScope> scopesById = new Dictionary<string, TranslationScope>();

        // Injected HUD actions survive F8. Invalidate their last result on any data change,
        // independently of eviction from the bounded lookup cache.
        internal int Revision { get; private set; }

        private void ClearRecent()
        {
            recentLookups.Clear();
            foreach (var scope in scopes) scope.Recent.Clear();
            recentCount = 0;
        }

        private void InvalidateLookups()
        {
            ClearRecent();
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
            scopes.Clear();
            scopesById.Clear();
            foreach (var scope in staged.scopes)
                RegisterScope(scope.Id, scope.Prefixes, scope.Entries);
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
            scopes.Clear();
            scopesById.Clear();
            InvalidateLookups();
        }

        /// <summary>
        /// Register (or re-register) a path-scoped entry set. Entries are visible
        /// only when a lookup's path starts with one of the given prefixes;
        /// off-scope lookups will never see them. Re-calling with the same scopeId
        /// replaces both prefixes and entries (used by F8 reload).
        /// </summary>
        public void AddScoped(string scopeId, IList<string> pathPrefixes, Dictionary<string, string> normalizedEntries)
        {
            if (string.IsNullOrEmpty(scopeId)) return;
            RegisterScope(scopeId, pathPrefixes, normalizedEntries);
            InvalidateLookups();
        }

        private void RegisterScope(string scopeId, IList<string> pathPrefixes, Dictionary<string, string> normalizedEntries)
        {
            string[] prefixes;
            if (pathPrefixes == null || pathPrefixes.Count == 0)
                prefixes = new string[0];
            else
            {
                prefixes = new string[pathPrefixes.Count];
                for (int i = 0; i < pathPrefixes.Count; i++)
                    prefixes[i] = pathPrefixes[i];
            }

            TranslationScope existing;
            if (scopesById.TryGetValue(scopeId, out existing))
            {
                scopes.Remove(existing);
                scopesById.Remove(scopeId);
            }

            TranslationScope scope = new TranslationScope(scopeId, prefixes);
            scopesById[scopeId] = scope;
            scopes.Add(scope);

            if (normalizedEntries != null)
            {
                foreach (KeyValuePair<string, string> pair in normalizedEntries)
                    scope.Entries[pair.Key] = pair.Value;
            }
        }

        /// <summary>
        /// Add a single entry to an existing scope, normalizing the raw key.
        /// No-op if the scope has not been registered via <see cref="AddScoped"/>.
        /// </summary>
        public void AddScopedEntry(string scopeId, string rawKey, string value)
        {
            if (string.IsNullOrEmpty(scopeId) || string.IsNullOrEmpty(rawKey)) return;
            TranslationScope scope;
            if (!scopesById.TryGetValue(scopeId, out scope)) return;
            scope.Entries[LocalizationUtils.FormatUpperKey(rawKey)] = value;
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
        /// <param name="path">
        /// Caller's object/GameObject path. When it starts with a registered scope's
        /// prefix, that scope's entries are consulted first and only the global
        /// dictionary as fallback. When null/empty or off-scope, scoped entries are
        /// invisible.
        /// </param>
        public bool TryGetExact(string source, string path, out string result)
        {
            result = null;
            if (string.IsNullOrEmpty(source))
                return false;

            TranslationScope matched = (scopes.Count == 0 || string.IsNullOrEmpty(path))
                ? null
                : FindMatchingScope(path);

            var cache = matched == null ? recentLookups : matched.Recent;

            string cached;
            if (cache.TryGetValue(source, out cached))
            {
                result = cached;
                return cached != null;
            }

            string key = IsAlreadyNormalized(source) ? source : LocalizationUtils.FormatUpperKey(source);

            if (matched != null && matched.Entries.TryGetValue(key, out result))
            {
                Remember(cache, source, result);
                return true;
            }

            if (entries.TryGetValue(key, out result))
            {
                Remember(cache, source, result);
                return true;
            }

            Remember(cache, source, null);
            result = null;
            return false;
        }

        private TranslationScope FindMatchingScope(string path)
        {
            for (int i = 0; i < scopes.Count; i++)
            {
                string[] prefixes = scopes[i].Prefixes;
                for (int j = 0; j < prefixes.Length; j++)
                {
                    if (path.StartsWith(prefixes[j], StringComparison.Ordinal))
                        return scopes[i];
                }
            }
            return null;
        }

        /// <summary>
        /// Compatibility lookup for normalized global keys only.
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
            if (TryGetExact(source, path, out result))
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

        // Resolve both rules in one pass while registering a target. Scoped
        // entries (e.g. magazine tokens) take precedence in both contexts.
        internal bool TryGetBuildStringPiece(string source, string path, out string piece, out string exact)
        {
            piece = exact = null;
            if (string.IsNullOrEmpty(source)) return false;
            string key = IsAlreadyNormalized(source) ? source : LocalizationUtils.FormatUpperKey(source);
            var scope = string.IsNullOrEmpty(path) ? null : FindMatchingScope(path);
            if (scope != null && scope.Entries.TryGetValue(key, out exact))
                piece = exact;
            else
            {
                entries.TryGetValue(key, out exact);
                if (!buildStringPieces.TryGetValue(key, out piece)) piece = exact;
            }
            return piece != null;
        }

        private void Remember(Dictionary<string, string> cache, string source, string result)
        {
            if (recentCount >= MaxRecentLookups)
                ClearRecent();
            cache[source] = result;
            recentCount++;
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
